# Check PDF

```python
from pdf2image import convert_from_path
import os
page = convert_from_path("Edited.pdf", first_page=1, last_page=1, size=800)[0]
page.save(os.environ["OFFICE_PREVIEW"])
```

Reopen the saved file with PdfReader, check page count and extract the expected text. For raster checks use `pypdfium2.PdfDocument(path)` and `pdf[0].render(scale=1).to_pil()`. Inspect each page as needed. Distinguish extracting text from verifying appearance.



ReportLab, pypdf, pdfplumber, pypdfium2 and Pillow are available. Use their Python APIs directly. For scans without a text layer, when available use pdf2image (Poppler) then run tesseract on a temporary PNG with subprocess.run(["tesseract", path, "stdout", "-l", "eng"], check=True, capture_output=True, text=True).
