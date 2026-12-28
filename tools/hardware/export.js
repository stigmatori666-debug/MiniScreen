// Выгружает белые детали железа из рисунка на холсте в src/Widgets/Art: node export.js
const { chromium } = require('playwright');
const { writeFileSync } = require('fs');
const { join } = require('path');

(async () => {
  const browser = await chromium.launch();
  const page = await browser.newPage();
  await page.goto('file://' + join(__dirname, 'index.html?frames=1&scale=1'));
  const parts = await page.evaluate(() => Object.fromEntries(Object.entries({
    'cooler-shell': coolerShell, 'card-shell': cardShell,
    'cooler-blades': FANS.cooler.sprite, 'card-blades': FANS.card.sprite,
    'cooler-hub': FANS.cooler.hub, 'card-hub': FANS.card.hub,
  }).map(([name, art]) => [name, art.toDataURL('image/png').split(',')[1]])));
  for (const [name, data] of Object.entries(parts))
    writeFileSync(join(__dirname, '../../src/Widgets/Art', name + '.png'), Buffer.from(data, 'base64'));
  await browser.close();
})();
