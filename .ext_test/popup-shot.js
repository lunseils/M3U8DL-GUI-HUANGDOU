// 只为看界面：往后台注入几条「有重复、有已推送」的条目，截 popup 图。
// 不参与断言，跑完自己看 e2e/popup-list.png。
const { chromium } = require('playwright');
const fs = require('fs');
const os = require('os');
const path = require('path');

const EXT = path.resolve(__dirname, '..', 'browser-extension');
const OUT = path.join(__dirname, 'e2e');

(async () => {
  fs.mkdirSync(OUT, { recursive: true });
  const profile = fs.mkdtempSync(path.join(os.tmpdir(), 'm3u8dl-shot-'));
  const ctx = await chromium.launchPersistentContext(profile, {
    channel: 'msedge',
    headless: false,
    viewport: { width: 1200, height: 800 },
    args: [`--disable-extensions-except=${EXT}`, `--load-extension=${EXT}`, '--no-first-run'],
  });

  let sw = ctx.serviceWorkers()[0];
  if (!sw) sw = await ctx.waitForEvent('serviceworker', { timeout: 20000 });
  const extId = new URL(sw.url()).host;

  const tab = await ctx.newPage();
  await tab.goto('https://example.com/', { waitUntil: 'domcontentloaded' });
  const tabId = await sw.evaluate(url => chrome.tabs.query({}).then(ts => {
    const t = ts.find(x => x.url === url);
    return t ? t.id : -1;
  }), 'https://example.com/');

  const items = [
    { url: 'https://v.cdn.com/hls/demo/ep01/index.m3u8?token=aaa&t=1', name: '演示短剧 第01集', kind: 'm3u8' },
    { url: 'https://v.cdn.com/hls/demo/ep01/index.m3u8?token=bbb&t=2', name: '演示短剧 第01集 2', kind: 'm3u8' },
    { url: 'https://v.cdn.com/hls/demo/ep02/index.m3u8', name: '演示短剧 第02集', kind: 'm3u8' },
    { url: 'https://ad.cdn.com/preroll.m3u8', name: '广告', kind: 'm3u8' },
  ];

  await sw.evaluate(({ tabId, items }) => {
    book.set(tabId, {
      title: '演示短剧',
      pageUrl: 'https://example.com/play/demo/1',
      items: items.map((x, i) => ({
        url: x.url, name: x.name, kind: x.kind, ts: Date.now() - i * 1000,
        referer: 'https://example.com/play/demo/1',
        ua: navigator.userAgent,
        cookie: i === 0 ? 'sid=abc' : '',
        cdnAuth: i === 0 ? 'xyz' : '',
      })),
    });
    scheduleFlush();
  }, { tabId, items });

  // 把第 2 条标成「已推送过」
  await sw.evaluate(sig => chrome.storage.local.set({ pushedSigs: { [sig]: Date.now() } }),
    'v.cdn.com/hls/demo/ep02/index.m3u8');

  const pop = await ctx.newPage();
  await pop.setViewportSize({ width: 392, height: 700 });
  await pop.addInitScript(info => {
    const orig = chrome.tabs.query.bind(chrome.tabs);
    chrome.tabs.query = function (q) {
      if (q && q.active && q.currentWindow) return Promise.resolve([info]);
      return orig(q);
    };
  }, { id: tabId, url: 'https://example.com/play/demo/1', title: '演示短剧 第1集 - 在线观看', windowId: 1, active: true });
  await pop.goto(`chrome-extension://${extId}/popup.html`);
  await pop.waitForTimeout(2000);
  await pop.screenshot({ path: path.join(OUT, 'popup-list.png') });
  console.log('已截图 e2e/popup-list.png');

  // 展开设置，看新增的三个开关（自动抓全剧 / 静态优先 / 自动推送）排版
  await pop.click('.settings summary');
  await pop.waitForTimeout(500);
  await pop.screenshot({ path: path.join(OUT, 'popup-settings.png') });
  console.log('已截图 e2e/popup-settings.png');

  await ctx.close();
  fs.rmSync(profile, { recursive: true, force: true });
})();
