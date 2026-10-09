# Asgard Documents

Current, bilingual documentation for Asgard, Heimdall and Asgard Skills. The site is rebuilt from the active graphite/coral design in `asgardDocument.pen` and uses plain Markdown as its content source.

## Development

Node.js 22.13+ and npm:

```sh
npm ci
npm run dev
npm run verify
```

`npm run build` creates a fully static site in `out/`. Serve that directory with any static web server with directory index support. No Worker, database, API key or AI backend is required.

The build also normalizes Next.js segment-cache filenames produced on Windows so static navigation and prefetch requests resolve on the production server. Publish the complete `out/` directory, including its `__next.*.txt` files.

## Authoring

Write matching Markdown files in `content/zh/{product}/` and `content/en/{product}/`, using the same filename. Frontmatter fields: `title`, `description`, `section`, `order`. Canonical URL: `/{locale}/{product}/docs/{slug}/`. Keep code, package versions, default values and security claims grounded in current source. Source links are included in each guide; private repository links need GitHub access.

Development regenerates discovery assets when Markdown changes; refresh the page to read updated content.

Navigation, search, Markdown companions, `llms.txt`, `llms-full.txt` and sitemap are generated from those files. Use fenced Mermaid for source-verified diagrams and standard `> [!NOTE]`, `> [!WARNING]`, `> [!DANGER]`, or `> [!PREVIEW]` blocks for labeled callouts. Numbered guide headings become procedure steps, and Agent workflow/source sections receive consistent article treatments.

No historical version registry or documentation migration layer is maintained. Update the current product version in `lib/products.json` when changing the current documentation.

Search works locally over the generated content index. Agent context is assembled and copied locally, including the selected guide and optional task. It does not submit tasks to an AI service.

## Verification

`npm run verify` runs lint, TypeScript, content tests, static build and internal link/asset validation. `npm run test:browser` starts a local preview and tests Chromium (run `npx playwright install chromium` if needed). Browser checks cover both locales, all product surfaces, mobile overflow, search, copy and context-panel navigation. Never treat local export validation as proof of a public deployment.

## Design and source provenance

The active BRAND / NEW / DOCS frames in `asgardDocument.pen` define the visual system. Archived frames are not implementation requirements. Technical guide content follows the current source repositories linked from each article.

The original realm artwork in `generated-2.png` is preserved. Its cleaned derivative removes the baked-in coordinate labels and borders; the editable PNG and generation provenance are in `assets/asgard-realm.png` and `assets/asgard-realm.json`. The site uses `public/asgard-realm.webp` as one fixed background across landing pages and dark documentation readers. The original JPEG is still copied to `public/generated-2.jpg` during builds for archival continuity. The Norse-inspired vector mark in `public/asgard-mark.svg` and the matching favicon follow the active Pen branding with the `Asgard` wordmark.

Repository publication and hosting deployment are separate actions. The static build does not deploy or modify the production server.
