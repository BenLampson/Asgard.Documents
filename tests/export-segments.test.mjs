import test from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { normalizeExport } from "../scripts/normalize-export.mjs";

test("Windows segment exports serve the filenames requested by the Next client", () => {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), "asgard-segments-"));
  try {
    const route = path.join(root, "zh/asgard/docs/quick-start");
    const nested = path.join(
      route,
      "__next.$d$locale",
      "$d$product",
      "docs",
      "$d$slug",
    );
    fs.mkdirSync(nested, { recursive: true });
    const bytes = Buffer.from('1:["$","div",null,{"children":"中文"}]\n');
    fs.writeFileSync(path.join(nested, "__PAGE__.txt"), bytes);
    fs.writeFileSync(path.join(route, "__next._tree.txt"), "tree");
    assert.equal(normalizeExport(root), 1);
    assert.deepEqual(
      fs.readFileSync(
        path.join(
          route,
          "__next.$d$locale.$d$product.docs.$d$slug.__PAGE__.txt",
        ),
      ),
      bytes,
    );
    assert.equal(normalizeExport(root), 0);
    fs.writeFileSync(path.join(nested, "__PAGE__.txt"), "conflict");
    assert.throws(
      () => normalizeExport(root),
      /Conflicting segment-cache file/,
    );
  } finally {
    fs.rmSync(root, { recursive: true, force: true });
  }
});
