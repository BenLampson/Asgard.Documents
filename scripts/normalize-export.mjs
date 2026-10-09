import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

// Next's static-export filename conversion only replaces forward slashes.
// On Windows, nested segment-cache files therefore need their URL filenames.
export function normalizeExport(root = "out") {
  let copied = 0;
  function walk(directory) {
    for (const entry of fs.readdirSync(directory, { withFileTypes: true })) {
      if (!entry.isDirectory()) continue;
      const child = path.join(directory, entry.name);
      if (!entry.name.startsWith("__next.")) {
        walk(child);
        continue;
      }
      function copySegments(segmentDirectory) {
        for (const segment of fs.readdirSync(segmentDirectory, {
          withFileTypes: true,
        })) {
          const source = path.join(segmentDirectory, segment.name);
          if (segment.isDirectory()) copySegments(source);
          else if (segment.isFile() && segment.name.endsWith(".txt")) {
            const filename = path
              .relative(directory, source)
              .split(path.sep)
              .join(".");
            const destination = path.join(directory, filename);
            if (fs.existsSync(destination)) {
              if (!fs.readFileSync(source).equals(fs.readFileSync(destination)))
                throw new Error(
                  `Conflicting segment-cache file: ${destination}`,
                );
            } else {
              fs.copyFileSync(source, destination);
              copied++;
            }
          }
        }
      }
      copySegments(child);
    }
  }
  walk(root);
  return copied;
}

if (
  process.argv[1] &&
  path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)
)
  console.log(`Static segment-cache files normalized: ${normalizeExport()}`);
