---
name: pptx
description: "Create, read or edit PowerPoint presentations, slides and .pptx templates."
license: Complete terms in LICENSE.txt
---

# PPTX in Kautuka Office

Adapted from Anthropic's document skill for Kautuka's container.

Use `office_run_code` with complete code. The working directory is Agent Files. Chat uploads are under `attachments/` and read-only. Use the supplied relative path. Save a new file for edits and keep the source intact. Work with the included libraries. Skip package installation, network downloads and shell setup.

## Create a deck

Use JavaScript (CommonJS) and the bundled PptxGenJS. Start directly with this pattern. Replace the sample content. Count the title slide within the requested total.

```js
const pptxgen = require('pptxgenjs');
const pres = new pptxgen();
pres.layout = 'LAYOUT_WIDE';
const slide = pres.addSlide();
slide.addText('Title', {x:0.7,y:0.6,w:12,h:0.8,fontSize:32,bold:true,color:'15465A',isTextBox:true});
const fileName = 'Deck.pptx';
pres.writeFile({fileName}).then(() => require('jszip').loadAsync(require('fs').readFileSync(fileName)).then(z => console.log(fileName, z.file(/^ppt\/slides\/slide\d+\.xml$/).length, 'slides')));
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

## Read, edit and verify

Use Python with `from pptx import Presentation` and `deck = Presentation(path)`. Slides use zero-based indexes. Inspect the target's shapes and text runs, then change only the requested runs. Replacing a whole text frame discards run formatting. Preserve the other slides, notes, charts and media. Save with `deck.save(new_path)` and reopen to check the exact count and target text. For low-level changes use zipfile and lxml, preserving untouched parts. The bundled scripts are under `os.environ['SKILLS_DIR'] + '/pptx/scripts'`. If needed and available, convert a copy with soffice --headless --convert-to pdf in a temporary directory and rasterize with pdf2image.

## Finish

Verify the saved file in the same call where practical. Print its exact relative filename and a short check result. Wait for a successful result before sharing. Never send in parallel with saving. Once verified, use `send_file_to_chat` if available for delivery and finish. A saved working file is not an incoming attachment. Do not search the chat attachment list for it. Report any failed checks accurately.
