# Contents, bookmarks and citations

Use a registered source tag for citations and a bookmark tag for internal references. Replace the sample details with actual source information. Update fields in Word for final pagination.

```json
{"filename":"Study.docx","operations":[{"op":"heading","text":"Findings"},
  {"op":"paragraph","text":"See results"},
  {"op":"bookmark","index":0,"tag":"Start"},
  {"op":"cross_reference","index":1,"tag":"Start","text":"Findings"},
  {"op":"register_source","tag":"Lab","author":"Example Lab","title":"Sample","year":"2025"},
  {"op":"citation","index":1,"tag":"Lab","text":"(Lab)"},
  {"op":"bibliography"},
  {"op":"table_of_contents"}]}
```
