# workshop — image prompt template (gpt-image-1, 1024×1024, quality low)

Build the prompt by inserting `imagePrompt` from the elf-reader into `{GIFT}`:

```
Product photograph of a single toy: {GIFT}. Centered, three-quarter view, slightly from above.
Seamless deep forest green studio backdrop, color #1F5B3A, smooth and matte, no pattern, no fabric, no texture.
Soft diffused studio lighting from the upper left, gentle natural shadow under the object.
Toy-like, child-friendly, realistic materials. No text, no people, nothing else in frame. Square 1:1.
```

Notes
- The backdrop is named twice (studio backdrop + hex + "no pattern…") because the model tends to ignore a single negation.
- Fixed camera angle and light direction make the gallery read as one series.
- Do not append any "ugly sweater" styling — the knit lives on the page, the gift must look like a clean product shot.
- Content filter rejection → status `defect` with detail `content_filter`, re-queue once with the generic gift "a wrapped present with a red bow"; second rejection → `coal`.
- 429 / 5xx → exponential backoff 2, 4, 8, 16, 32 s, then let the message retry via Service Bus (counts toward max delivery 5).

Pool mode (synthetic letters): pick `letters-synthetic/{hash(giftTitle) mod 200}.png`; the pool is generated once with the same template from `data/pool-gifts.json` (200 gift descriptions).
