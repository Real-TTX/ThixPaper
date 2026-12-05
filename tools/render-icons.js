// Renders the ThixPaper logo (branding/*.svg) into every file the apps need – with resvg (no browser: an installed Edge started by a
// script with a fresh profile counts as a failed Windows logon).
//
//   cd tools && npm install && node render-icons.js
//
// Detail levels (see branding/README.md):
//   16-32 px   logo-small.svg  (one large sheet, two thick lines)
//   48+ px     logo-icon.svg   (two sheets, the lines, the seal)
//   tray       logo-tray.svg   (one colour; macOS template image)
//   cloud      logo-cloud.svg  (full-bleed tile with a cloud badge: home screen icons, maskable)
// Output:
//   branding/png/*                         every size as PNG (the macOS packaging script builds the .icns from them)
//   src/ThixPaper/Assets/thixpaper.ico       Windows program and window icon (16-256)
//   src/ThixPaper/Assets/*.png              window logo, tray icons
'use strict';

const fs = require('fs');
const path = require('path');
const { Resvg } = require('@resvg/resvg-js');

const root = path.resolve(__dirname, '..');
const branding = path.join(root, 'branding');
const pngDir = path.join(branding, 'png');
const appAssets = path.join(root, 'src', 'ThixPaper', 'Assets');

const svg = (name) => fs.readFileSync(path.join(branding, name), 'utf8');

// An SVG drawn at a size, optionally scaled inside the canvas (macOS icons keep a margin around the tile).
function render(source, size, scale = 1) {
  const inner = size * scale;
  const offset = (size - inner) / 2;
  const nested = source
    .replace(/<svg([^>]*?)\swidth="[^"]*"/, '<svg$1')
    .replace(/<svg([^>]*?)\sheight="[^"]*"/, '<svg$1')
    .replace('<svg', `<svg x="${offset}" y="${offset}" width="${inner}" height="${inner}"`);
  const outer = `<svg xmlns="http://www.w3.org/2000/svg" width="${size}" height="${size}" viewBox="0 0 ${size} ${size}">${nested}</svg>`;
  return new Resvg(outer, { fitTo: { mode: 'original' }, font: { loadSystemFonts: true } }).render().asPng();
}

// ICO with PNG entries (Windows Vista and later).
function ico(images) {
  const header = Buffer.alloc(6 + 16 * images.length);
  header.writeUInt16LE(0, 0);
  header.writeUInt16LE(1, 2);
  header.writeUInt16LE(images.length, 4);
  let offset = header.length;
  images.forEach(({ size, bytes }, i) => {
    const at = 6 + 16 * i;
    header.writeUInt8(size >= 256 ? 0 : size, at);
    header.writeUInt8(size >= 256 ? 0 : size, at + 1);
    header.writeUInt8(0, at + 2);
    header.writeUInt8(0, at + 3);
    header.writeUInt16LE(1, at + 4);
    header.writeUInt16LE(32, at + 6);
    header.writeUInt32LE(bytes.length, at + 8);
    header.writeUInt32LE(offset, at + 12);
    offset += bytes.length;
  });
  return Buffer.concat([header, ...images.map((image) => image.bytes)]);
}

(() => {
  for (const dir of [pngDir, appAssets]) fs.mkdirSync(dir, { recursive: true });
  {
    const small = svg('logo-small.svg');
    const icon = svg('logo-icon.svg');
    const tray = svg('logo-tray.svg');
    const cloud = svg('logo-cloud.svg');
    const forSize = (size) => (size <= 32 ? small : icon);

    // App icon in every size.
    const sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256, 512, 1024];
    const bySize = {};
    for (const size of sizes) {
      bySize[size] = render(forSize(size), size);
      fs.writeFileSync(path.join(pngDir, `thixpaper-${size}.png`), bySize[size]);
    }

    // macOS app icon: the tile keeps Apple's margin (824 of 1024).
    for (const size of [16, 32, 64, 128, 256, 512, 1024]) {
      const bytes = render(forSize(size), size, 0.92);
      fs.writeFileSync(path.join(pngDir, `thixpaper-mac-${size}.png`), bytes);
    }

    // Windows program icon.
    const icoSizes = [16, 20, 24, 32, 40, 48, 64, 128, 256];
    fs.writeFileSync(path.join(appAssets, 'thixpaper.ico'), ico(icoSizes.map((size) => ({ size, bytes: bySize[size] }))));
    fs.writeFileSync(path.join(appAssets, 'logo-256.png'), bySize[256]);
    fs.writeFileSync(path.join(appAssets, 'logo-64.png'), bySize[64]);

    // Tray: Windows uses the small colour icon (light and dark task bars), macOS the template glyph (22 pt menu bar).
    fs.writeFileSync(path.join(appAssets, 'tray-windows.ico'), ico([16, 20, 24, 32].map((size) => ({ size, bytes: bySize[size] }))));
    fs.writeFileSync(path.join(appAssets, 'tray-macos.png'), render(tray, 44, 0.82));
    fs.writeFileSync(path.join(pngDir, 'thixpaper-tray-44.png'), render(tray, 44, 0.82));

    // The full-bleed tile with the cloud (home screen icons, maskable), as PNG in branding/png.
    for (const size of [180, 192, 512]) {
      fs.writeFileSync(path.join(pngDir, `thixpaper-cloud-${size}.png`), render(cloud, size));
    }
    fs.writeFileSync(path.join(pngDir, 'thixpaper-full.png'),
      new Resvg(svg('logo-full.svg'), { fitTo: { mode: 'original' }, font: { loadSystemFonts: true, defaultFontFamily: 'Segoe UI' } }).render().asPng());

    console.log('Icons written to', pngDir, appAssets);
  }
})();

