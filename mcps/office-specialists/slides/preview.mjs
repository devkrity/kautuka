import { readFileSync, writeFileSync } from "node:fs";
import { fileURLToPath } from "node:url";
import { convertPptxToPng } from "pptx-glimpse";

const report = await convertPptxToPng(readFileSync(0), {
  slides: process.argv.slice(2).map(Number),
  skipSystemFonts: true,
  fontMapping: { Aptos: "DejaVu Sans", "Aptos Display": "DejaVu Sans", Calibri: "DejaVu Sans", Arial: "DejaVu Sans" },
  fontDirs: [fileURLToPath(new URL("./node_modules/dejavu-fonts-ttf/ttf/", import.meta.url))],
});
for (const slide of report.slides) {
  writeFileSync(slide.slideNumber + ".png", slide.png);
}
