# Image and text layout

Frame boxes use percentages in left, top, width, height order. Use an existing image filename and provide one frame per component.

```json
{"filename":"Photo.pdf","operations":[{"op":"page","title":"Farm","asset":"Farm.png","frames":[{"part":"title","box":[8,6,80,15]},{"part":"image","box":[8,25,80,60]}]}]}
```
