# Check PPTX

```python
from pptx import Presentation
for number, slide in enumerate(Presentation("Edited.pptx").slides, 1):
    print(number, [s.text for s in slide.shapes if s.has_text_frame])
```

Check the saved slide count and text. Use LibreOffice to export a copy as PDF for layout inspection.
