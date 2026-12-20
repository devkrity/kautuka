# Edit PPTX

```python
from pptx import Presentation
deck = Presentation("Deck.pptx")
shape = deck.slides[0].shapes[0]
shape.text_frame.paragraphs[0].runs[0].text = "Overview"
deck.save("Edited.pptx")
```

Inspect the source before choosing the target. The example uses the sample file from create.md.

Use Python with `from pptx import Presentation` and `deck = Presentation(path)`. Slides use zero-based indexes. Inspect the target's shapes and text runs, then change only the requested runs. Replacing a whole text frame discards run formatting. Preserve the other slides, notes, charts and media. Save with `deck.save(new_path)` and reopen to check the exact count and target text. For low-level changes use zipfile and lxml, preserving untouched parts. The bundled scripts are under `os.environ['SKILLS_DIR'] + '/pptx/scripts'`. If needed and available, convert a copy with soffice --headless --convert-to pdf in a temporary directory and rasterize with pdf2image.
