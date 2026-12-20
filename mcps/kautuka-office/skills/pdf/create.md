# Create PDF

```python
from reportlab.pdfgen.canvas import Canvas
pdf = Canvas("Guide.pdf")
pdf.drawString(72, 750, "Overview")
pdf.save()
```

Use ReportLab Platypus for flowing text, tables and multi-page documents. Use Paragraph styles with appropriate leading and margins. Escape XML metacharacters in user text. Repeat the header row for long tables. Use explicit PageBreak objects only between sections that should start a page. For fixed graphics use canvas.Canvas, draw within page bounds and call save(). Check font coverage before using special characters.
