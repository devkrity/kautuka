# Themes, images and custom layouts

Use a cover for the opening question, a photo for a concrete example and a comparison for two alternatives. Theme belongs beside filename. The cover reverses foreground and background. Choose contrasting colours. Check the rendered text fits.

```json
{"filename":"Visit.pptx","theme":{"background":"103970","foreground":"FFFFFF","accent":"409EFF","font":"Aptos"},"operations":[{"op":"slide","layout":"cover","title":"Where does food come from?","notes":"Ask for a show of hands."},
  {"op":"slide","layout":"image","asset":"Farm.png","title":"From the farm"}]}
```

Custom frames use percentages of the canvas in left, top, width, height order. Use frames instead of layout. Body indices start at zero.

```json
{"filename":"Compare.pptx","operations":[{"op":"slide","title":"Two routes","body":["Direct sales","Market stall"],"frames":[{"part":"title","box":[6,6,88,18]},{"part":"body:0","box":[6,32,40,56]},{"part":"body:1","box":[54,32,40,56]}]}]}
```
