# Insert, move or remove slides

Indices follow the current order after each operation. Insert before the slide at index 1, then move the new slide to index 2. Omit insert_at to append.

```json
{"source":"Market.pptx","operations":[{"op":"slide","insert_at":1,"title":"Plan","body":["Meet at noon"]},
  {"op":"move_slide","slide":1,"to":2}]}
```

Remove the second slide. Keep at least one slide.

```json
{"source":"Market.pptx","operations":[{"op":"remove_slide","slide":1}]}
```
