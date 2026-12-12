// 后台是否真的拿到了 trimTabItems（sniff.js 在 SW 里是顺次 importScripts 的）
const { chromium } = require('playwright');
const fs = require('fs'), os = require('os'), path = require('path');
const EXT = path.resolve(__dirname, '..', 'browser-extension');
(async () => {
  const profile = fs.mkdtempSync(path.join(os.tmpdir(), 'm3u8dl-sw-'));
  const ctx = await chromium.launchPersistentContext(profile, {
    channel: 'msedge', headless: false, viewport: { width: 1000, height: 700 },
    args: [`--disable-extensions-except=${EXT}`, `--load-extension=${EXT}`, '--no-first-run', '--no-default-browser-check'],
  });
  let sw = ctx.serviceWorkers()[0] || await ctx.waitForEvent('serviceworker', { timeout: 20000 });
  console.log('SW:', sw.url().split('/').pop());
  const r = await sw.evaluate(() => ({
    trim: typeof trimTabItems,
    sniffMax: typeof MAX_PER_TAB === 'number' ? MAX_PER_TAB : 'n/a',
    scriptMax: typeof MAX_SCRIPT_PER_TAB === 'number' ? MAX_SCRIPT_PER_TAB : 'n/a',
    demo: (() => {
      if (typeof trimTabItems !== 'function') return null;
      const items = Array.from({ length: 56 }, (_, i) => ({ ep: 56 - i, fromScript: true }));
      return trimTabItems(items, 40, 600).length;
    })(),
  }));
  console.log(JSON.stringify(r));
  await ctx.close();
  process.exit(r.trim === 'function' && r.demo === 56 && r.scriptMax === 600 ? 0 : 1);
})().catch(e => { console.error('失败:', e.message); process.exit(1); });
