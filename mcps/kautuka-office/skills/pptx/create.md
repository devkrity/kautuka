# Create PPTX

```js
const Pptx = require("pptxgenjs");
const deck = new Pptx();
deck.addSlide().addText("Summary", {x:1, y:1, w:6, h:1, fontSize:28});
deck.writeFile({fileName:"Deck.pptx"});
```

Use a consistent palette and layout across the deck. Prefer editable shapes, lines, native charts and typography. Use only supplied images. Decorative icons are optional. The Office image includes react, react-dom/server, react-icons and sharp for local icon rendering. Use native shapes if unavailable. If a master is necessary, define it with a unique `title`. Count calls to addSlide and check the saved slide count. Leave enough space for wrapped titles, table rows and chart labels. Keep every object within 13.33 by 7.5 inches for wide slides.

- **Set `pres.layout` before adding slides.** The default canvas is `LAYOUT_16x9` = **10" × 5.625"**, not 13.3" wide. Coordinates past the edge are written, not clamped — the shape just isn't on the slide. (`LAYOUT_WIDE` is 13.3" × 7.5".)
- **Hex colors: never `#`, never 8 digits.** `color: "FF0000"`. Both `"#FF0000"` and alpha baked into the hex (`"00000020"`) **corrupt the file**. For translucency: `transparency: 0-100` on fills and images, `opacity: 0.0-1.0` on shadows — each is silently ignored on the other.
- **pptxgenjs mutates option objects in place** (converts values to EMU on first use). Never share one `shadow`/options object across two `add*` calls — build a fresh object each time.
- **Shadow `offset` must be ≥ 0** — a negative offset corrupts the file. To cast a shadow upward, use `angle: 270` with a positive offset.
- **`letterSpacing` is silently ignored** — the real option is `charSpacing`.
- **Lists:** Pass a string or objects like {text: "Clean", options: {bullet: true}} to addText. Never pass an array of plain strings. `bullet: true` on each item, never a literal `•` (renders double bullets). Set `breakLine: true` on every array item except the last. Space bulleted paragraphs with `paraSpaceAfter`, not `lineSpacing` (huge gaps).
- **One `new pptxgen()` per output file** — never reuse an instance.
- **Every `addText` call without a `placeholder` needs `isTextBox: true`** — without it the shape lacks `txBox="1"`, so screen readers announce the text as a "graphic" instead of a text box. No visual change.
- **Text boxes have built-in internal padding** — set `margin: 0` whenever text must align with a shape, line, or icon at the same x.
- **Speaker notes go in `slide.addNotes("...")`** (plain text, once per slide), never in a text box on the slide.

## Deck content and flow

- **One message per slide.** A deck goes theme by theme, message by message.
- **Match the structure to the size of the deck.** A short deck might not need an introduction and a conclusion; a long deck might need dividers between topics.
