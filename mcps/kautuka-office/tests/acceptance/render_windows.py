"""Render local acceptance downloads using desktop Office and PDFium. Read-only input."""

import argparse
from pathlib import Path
import shutil

import pypdfium2 as pdfium
import pythoncom
from win32com.client import DispatchEx, GetActiveObject


def private_office(prog_id):
    # PowerPoint can return an existing application even through DispatchEx.
    # Leave an interactive user's documents and session untouched.
    try:
        GetActiveObject(prog_id)
    except pythoncom.com_error as exc:
        if exc.hresult != -2147221021:  # MK_E_UNAVAILABLE
            raise
    else:
        raise RuntimeError(f"Close the test reader or defer rendering while {prog_id} is open")
    return DispatchEx(prog_id)


def render(source, directory):
    source = source.resolve(strict=True)
    directory.mkdir(parents=True, exist_ok=True)
    pdf = directory / "render.pdf"
    ext = source.suffix.lower()
    if ext == ".pdf":
        shutil.copyfile(source, pdf)
    elif ext == ".docx":
        app = private_office("Word.Application")
        try:
            app.Visible = False
            app.DisplayAlerts = 0
            app.AutomationSecurity = 3
            doc = app.Documents.Open(str(source), ReadOnly=True, AddToRecentFiles=False)
            try:
                doc.ExportAsFixedFormat(str(pdf.resolve()), 17)
            finally:
                doc.Close(False)
        finally:
            app.Quit()
    elif ext == ".pptx":
        app = private_office("PowerPoint.Application")
        try:
            app.AutomationSecurity = 3
            deck = app.Presentations.Open(str(source), ReadOnly=True, WithWindow=False)
            try:
                deck.SaveAs(str(pdf.resolve()), 32)
            finally:
                deck.Close()
        finally:
            app.Quit()
    elif ext == ".xlsx":
        app = private_office("Excel.Application")
        try:
            app.Visible = False
            app.DisplayAlerts = False
            app.AutomationSecurity = 3
            book = app.Workbooks.Open(str(source), UpdateLinks=0, ReadOnly=True)
            try:
                book.ExportAsFixedFormat(0, str(pdf.resolve()))
            finally:
                book.Close(False)
        finally:
            app.Quit()
    else:
        raise ValueError("Use a Word, PowerPoint, Excel or PDF file")
    with pdfium.PdfDocument(pdf) as document:
        document.init_forms()
        for i in range(len(document)):
            page = document[i]
            bitmap = page.render(scale=1.5)
            bitmap.to_pil().save(directory / f"page-{i+1:03d}.png")
            page.close()
    print(f"{source.name} rendered to {directory}", flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("destination", type=Path)
    parser.add_argument("sources", type=Path, nargs="+")
    args = parser.parse_args()
    for path in args.sources:
        render(path, args.destination / path.name)
