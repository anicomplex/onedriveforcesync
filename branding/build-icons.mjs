// Renders icon.svg / icon-small.svg into PNGs, a multi-size Windows .ico and a macOS iconset.
// Usage: node build-icons.mjs   (needs Playwright + Chromium; outputs are committed, so building the app does not need this)
import { createRequire } from 'node:module';
const { chromium } = createRequire(import.meta.url)('playwright');
import { readFileSync, writeFileSync, mkdirSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const big = readFileSync(join(here, 'icon.svg'), 'utf8');
const small = readFileSync(join(here, 'icon-small.svg'), 'utf8');
const browser = await chromium.launch();
const page = await browser.newPage();

async function render(svg, size) {
  await page.setViewportSize({ width: size, height: size });
  await page.setContent(`<html><body style="margin:0;background:transparent">
    <img src="data:image/svg+xml;base64,${Buffer.from(svg).toString('base64')}" width="${size}" height="${size}" style="display:block"></body></html>`);
  await page.waitForFunction(() => document.images[0].complete);
  return page.screenshot({ omitBackground: true, clip: { x: 0, y: 0, width: size, height: size } });
}
const pick = (s) => (s <= 32 ? small : big);

mkdirSync(join(here, 'png'), { recursive: true });
const icoSizes = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256];
const icoImages = [];
for (const s of icoSizes) {
  const png = await render(pick(s), s);
  writeFileSync(join(here, 'png', `icon-${s}.png`), png);
  icoImages.push({ s, png });
}
for (const s of [512, 1024]) writeFileSync(join(here, 'png', `icon-${s}.png`), await render(big, s));

// ICO: classic 32-bit BMP frames up to 128 px (read by every Windows / .NET Icon API), PNG frame for 256 px.
async function rgba(svg, size) {
  return page.evaluate(async ({ src, size }) => {
    const img = new Image();
    img.src = src;
    await img.decode();
    const c = document.createElement('canvas');
    c.width = c.height = size;
    const g = c.getContext('2d');
    g.drawImage(img, 0, 0, size, size);
    return Array.from(g.getImageData(0, 0, size, size).data);
  }, { src: 'data:image/svg+xml;base64,' + Buffer.from(svg).toString('base64'), size });
}
function bmpFrame(size, px) {
  const header = Buffer.alloc(40);
  header.writeUInt32LE(40, 0); header.writeInt32LE(size, 4); header.writeInt32LE(size * 2, 8);
  header.writeUInt16LE(1, 12); header.writeUInt16LE(32, 14);
  const xor = Buffer.alloc(size * size * 4);
  for (let y = 0; y < size; y++) for (let x = 0; x < size; x++) {
    const s = (y * size + x) * 4, d = ((size - 1 - y) * size + x) * 4; // bottom-up, BGRA
    xor[d] = px[s + 2]; xor[d + 1] = px[s + 1]; xor[d + 2] = px[s]; xor[d + 3] = px[s + 3];
  }
  const maskRow = Math.ceil(size / 32) * 4;
  return Buffer.concat([header, xor, Buffer.alloc(maskRow * size)]);
}
const frames = [];
for (const { s, png } of icoImages) frames.push({ s, data: s >= 256 ? png : bmpFrame(s, await rgba(pick(s), s)) });
const header = Buffer.alloc(6); header.writeUInt16LE(0, 0); header.writeUInt16LE(1, 2); header.writeUInt16LE(frames.length, 4);
const dir = Buffer.alloc(16 * frames.length);
let offset = 6 + dir.length;
frames.forEach(({ s, data }, i) => {
  const o = i * 16;
  dir.writeUInt8(s >= 256 ? 0 : s, o); dir.writeUInt8(s >= 256 ? 0 : s, o + 1);
  dir.writeUInt16LE(1, o + 4); dir.writeUInt16LE(32, o + 6);
  dir.writeUInt32LE(data.length, o + 8); dir.writeUInt32LE(offset, o + 12);
  offset += data.length;
});
writeFileSync(join(here, 'app.ico'), Buffer.concat([header, dir, ...frames.map((f) => f.data)]));

// macOS iconset (consumed by macos/build.sh through iconutil).
const iconset = join(here, '..', 'macos', 'Assets', 'AppIcon.iconset');
mkdirSync(iconset, { recursive: true });
for (const s of [16, 32, 128, 256, 512]) {
  writeFileSync(join(iconset, `icon_${s}x${s}.png`), await render(s <= 16 ? small : big, s));
  writeFileSync(join(iconset, `icon_${s}x${s}@2x.png`), await render(big, s * 2));
}
await browser.close();
console.log('icons written');
