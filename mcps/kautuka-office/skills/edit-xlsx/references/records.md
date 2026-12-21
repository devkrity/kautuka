# Append, update and remove table rows

Use the inspected worksheet, table name and exact column headers. A unique key identifies one row.

```json
{"source":"Sales.xlsx","operations":[{"op":"update_record","sheet":"Sales","table":"Data1","key":"Item","equals":"Pen","column":"Units","value":5}]}
```

Append rows in column order.

```json
{"source":"Sales.xlsx","operations":[{"op":"append_rows","sheet":"Sales","table":"Data1","rows":[["Ink",4],["Paper",6]]}]}
```

The following alternatives use a three-row table. Choose by unique key, one-based data index or count from the end.

```json
{"source":"Stock.xlsx","operations":[{"op":"remove_record","sheet":"Sales","table":"Data1","key":"Item","equals":"Pen"}]}
```

```json
{"source":"Stock.xlsx","operations":[{"op":"remove_rows","sheet":"Sales","table":"Data1","index":2,"count":1}]}
```

```json
{"source":"Stock.xlsx","operations":[{"op":"remove_last_rows","sheet":"Sales","table":"Data1","count":1}]}
```
