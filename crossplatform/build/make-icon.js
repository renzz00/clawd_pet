// Draws build/icon.png (1024x1024) from Clawd's own sprite, the same voxel look as on screen. npm run icon
'use strict';
const fs = require('fs');
const path = require('path');
const zlib = require('zlib');
const Sprite = require('../src/core/sprite');

const N = 1024, px = Buffer.alloc(N * N * 4); // transparent RGBA
const fill = (c, x, y, w, h) => {
  for (let j = Math.max(0, y); j < Math.min(N, y + h); j++)
    for (let i = Math.max(0, x); i < Math.min(N, x + w); i++) {
      const o = (j * N + i) * 4; px[o] = (c >> 16) & 255; px[o + 1] = (c >> 8) & 255; px[o + 2] = c & 255; px[o + 3] = 255;
    }
};
// Sprite.draw paints through a canvas-like context; this one fills the buffer.
const ctx = { fillStyle: 0, fillRect(x, y, w, h) { fill(parseInt(this.fillStyle.slice(1), 16), x, y, w, h); } };
const cs = 52, cells = Sprite.body(Sprite.pose({ Facing: 0 }), Sprite.Clawd); // 17 x 10 cells, facing you
Sprite.draw(ctx, cells, Math.round((N - 17 * cs) / 2), Math.round((N - 10 * cs) / 2), cs, false);

// PNG: signature, IHDR, one IDAT of filter-0 rows, IEND
const crcTable = Array.from({ length: 256 }, (_, n) => { let c = n; for (let k = 0; k < 8; k++) c = c & 1 ? 0xedb88320 ^ (c >>> 1) : c >>> 1; return c >>> 0; });
const crc = b => { let c = 0xffffffff; for (const v of b) c = crcTable[(c ^ v) & 255] ^ (c >>> 8); return (c ^ 0xffffffff) >>> 0; };
const chunk = (type, data) => {
  const len = Buffer.alloc(4); len.writeUInt32BE(data.length);
  const td = Buffer.concat([Buffer.from(type), data]), c = Buffer.alloc(4); c.writeUInt32BE(crc(td));
  return Buffer.concat([len, td, c]);
};
const ihdr = Buffer.alloc(13); ihdr.writeUInt32BE(N, 0); ihdr.writeUInt32BE(N, 4); ihdr[8] = 8; ihdr[9] = 6; // 8-bit RGBA
const raw = Buffer.alloc(N * (N * 4 + 1));
for (let y = 0; y < N; y++) px.copy(raw, y * (N * 4 + 1) + 1, y * N * 4, (y + 1) * N * 4);
const png = Buffer.concat([Buffer.from([137, 80, 78, 71, 13, 10, 26, 10]), chunk('IHDR', ihdr), chunk('IDAT', zlib.deflateSync(raw, { level: 9 })), chunk('IEND', Buffer.alloc(0))]);
fs.writeFileSync(path.join(__dirname, 'icon.png'), png);
console.log('build/icon.png written');
