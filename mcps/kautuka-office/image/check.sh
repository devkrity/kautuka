#!/bin/sh
set -eu
export HOME="$(mktemp -d)"
cd "$HOME"
export NODE_PATH=/opt/office/node_modules
node <<'JS'
const React = require('react');
const { renderToStaticMarkup } = require('react-dom/server');
const { FaShip } = require('react-icons/fa');
const sharp = require('sharp');
const svg = renderToStaticMarkup(React.createElement(FaShip, {size: 128}));
sharp(Buffer.from(svg)).png().toFile('icon.png').then(info => {
  if (info.width !== 128) throw Error('unexpected icon size');
});
JS
printf 'HARBOUR CLEANUP\n' > brief.txt
printf 'Item,Cost\nGloves,20\nBags,30\n' > costs.csv
soffice --headless --convert-to xlsx costs.csv
soffice --headless --convert-to pdf brief.txt
test -s costs.xlsx
test -s icon.png
pdftoppm -singlefile -r 200 -png brief.pdf page
tesseract page.png stdout -l eng | grep -i 'HARBOUR CLEANUP'
