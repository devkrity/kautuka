---
name: slides-create
description: Design and create editable PowerPoint decks, including visual storytelling and supplied brand styles.
metadata:
  kautuka-tools: "create_presentation presentation_style preview_presentation"
---

For visual work use elements on a blank 16:9 canvas. Give each slide a focal point. Use dramatic scale, asymmetry and negative space. Make each headline say something specific. Keep text clear of busy images. Carry the same palette through chart fills. Move detail into notes. If given a reference deck, use presentation_style and reuse its colours and fonts.

Each box is [left,top,width,height] in percentages, back to front. With elements, title is metadata. Put visible words in text elements. Colours are hex and sizes are points. Images use existing PNG/JPEG filenames and crop to fill unless fit is contain.

`{"title":"Results","background":"102236","elements":[{"text":"68%","box":[6,22,52,39],"size":108,"bold":true,"color":"90F5BF"},{"text":"of trips were by rail","box":[6,62,75,12],"size":28}]}`

Place data inside its element, e.g. `{"kind":"chart","fill":"1957A5","box":[6,25,88,65],"chart":[{"label":"May","value":24},{"label":"Jun","value":39}]}`. Tables use rows including headers. Simple slides can use title with bullets or a single visual instead of elements. Review the returned preview for fit and legibility. Fonts are approximate.
