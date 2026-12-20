# Check XLSX

```python
from openpyxl import load_workbook
from tempfile import TemporaryDirectory
import subprocess
with TemporaryDirectory() as out:
    subprocess.run(["soffice", "--headless", "--convert-to", "xlsx",
                    "--outdir", out, "Edited.xlsx"], check=True)
    print(load_workbook(out + "/Edited.xlsx", data_only=True).active["C2"].value)
```

Use numbers for numeric inputs. Keep formulas live and set recalculation on open. Reopen the saved file with data_only=False. Check sheet names, cell types, formulas and affected references. Independently check expected values with Python where practical. openpyxl stores formulas but cannot calculate them. To check computed values when soffice is available, convert a temporary copy to xlsx in a separate temporary output directory using headless LibreOffice. Read that copy with data_only=True. Keep the original formula workbook. Report any unverified calculation.
