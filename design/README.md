# Design reference

Four artboards exported from the design canvas ("Santa Observable Factory — design").
They use a custom `<x-dc>` authoring format: read them for structure, copy, CSS tokens and
animations, then re-implement in Razor Pages. Everything inside `<x-dc>…</x-dc>` is plain
HTML/CSS; ignore `<helmet>`, `{{…}}` holes and the `data-dc-script` block.

- Main.dc.html      → `/`           write a letter
- Tracking.dc.html  → `/track/{id}` letter timeline
- Gallery.dc.html   → `/gifts`      all delivered gifts
- Ops.dc.html       → `/ops`        North Pole Ops

`assets/` holds the generated illustrations (hero, Fair Isle band with lights, workshop) and
seven example gift images on the green studio backdrop — use them as the first entries of the
synthetic image pool and as fixtures in tests. Fonts: Pixelify Sans (headings), Nunito (body),
both from Google Fonts.
