// From the repo root: npm install --prefix artifacts/icon-tools --ignore-scripts @resvg/resvg-js@2.6.2
// node tools/build-icon.cjs
const fs = require('node:fs');
const { Resvg } = require('../artifacts/icon-tools/node_modules/@resvg/resvg-js');
const base = 'src/Assets/HDRPeakLock';
const svg = fs.readFileSync(base + '.svg', 'utf8');
const sizes = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256];
const header = Buffer.alloc(6 + 16 * sizes.length);
header.writeUInt16LE(1, 2);
header.writeUInt16LE(sizes.length, 4);
let offset = header.length;
const frames = sizes.map((size, i) => {
  const png = new Resvg(svg, {fitTo: {mode: 'width', value: size}}).render().asPng();
  const pos = 6 + 16 * i;
  header[pos] = header[pos + 1] = size % 256;
  header.writeUInt16LE(1, pos + 4);
  header.writeUInt16LE(32, pos + 6);
  header.writeUInt32LE(png.length, pos + 8);
  header.writeUInt32LE(offset, pos + 12);
  offset += png.length;
  fs.writeFileSync('artifacts/icon-tools/' + size + '.png', png);
  return png;
});
fs.writeFileSync(base + '.ico', Buffer.concat([header, ...frames]));
