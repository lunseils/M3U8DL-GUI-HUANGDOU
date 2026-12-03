// 「扩展重新加载后，已开着的页面还能不能用」的取证。
//
// 复现的是用户最容易撞上的现场：更新插件 → 在 edge://extensions 点「重新加载」→
// 回到那个早就开着的播放页点「一键抓取全部」。
// 这时 Chrome 不会给老页面补内容脚本（只在页面加载时注入），页面代理是缺的：
//   · 旧行为：识别退化成通用推断 → 集数错 / 按钮灰 / 抓的是推荐位；
//   · 现在：后台探活发现没代理，按需把同一套脚本注入进去，识别与抓取照常。
//
// 跑法：node e2e-inject.js
const { chromium } = require('playwright');
const { spawn } = require('child_process');
const fs = require('fs');
const os = require('os');
const path = require('path');
const { createBridge } = require('./fake-bridge');

const EXT = path.resolve(__dirname, '../browser-extension');
const TOTAL = 8;
const SITE_PORT = 18151;
const BRIDGE_PORT = 18992;
const SITE = `http://127.0.0.1:${SITE_PORT}`;
const PAGE = `${SITE}/video/7/1/?m3u8dl_site=huangdou`;

let pass = 0, fail = 0;
const ok = (name, cond, extra) => {
  if (cond) { pass++; console.log('  OK   ', name); }
  else { fail++; console.log('  FAIL ', name, extra === undefined ? '' : `（${JSON.stringify(extra)}）`); }
};
const eq = (name, got, want) => ok(name, JSON.stringify(got) === JSON.stringify(want), { got, want });
const log = (...a) => console.log('·', ...a);

function startSite() {
  return new Promise((resolve, reject) => {
    const p = spawn(process.execPath, [path.join(__dirname, 'fake-site.js')], {
      env: { ...process.env, ADAPTER: 'huangdou', PORT: String(SITE_PORT), TOTAL: String(TOTAL) },
      stdio: ['ignore', 'pipe', 'pipe'],
    });
    let buf = '';
    const to = setTimeout(() => reject(new Error('假站点没起来：' + buf)), 8000);
    p.stdout.on('data', d => { buf += d.toString(); if (buf.includes('fake site on')) { clearTimeout(to); resolve(p); } });
    p.stderr.on('data', d => { buf += d.toString(); });
  });
}

(async () => {
  const site = await startSite();
  const bridge = createBridge(BRIDGE_PORT);
  const port = await bridge.start();

  const profile = fs.mkdtempSync(path.join(os.tmpdir(), 'm3u8dl-inject-'));
  const ctx = await chromium.launchPersistentContext(profile, {
    channel: 'msedge',
    headless: false,
    viewport: { width: 1200, height: 800 },
    args: [
      `--disable-extensions-except=${EXT}`,
      `--load-extension=${EXT}`,
      '--no-first-run', '--no-default-browser-check',
    ],
  });

  let bad = false;
  try {
    let sw = ctx.serviceWorkers()[0] || await ctx.waitForEvent('serviceworker', { timeout: 20000 });
    await sw.evaluate(p => chrome.storage.local.set({ portBase: p, port: p }), port);

    const page = await ctx.newPage();
    await page.goto(PAGE, { waitUntil: 'domcontentloaded' });
    await page.waitForTimeout(1500);
    const tab = (await sw.evaluate(() => chrome.tabs.query({}).then(ts => ts.map(t => ({ id: t.id, url: t.url })))))
      .find(t => t.url && t.url.includes('/video/'));

    console.log('\n[1] 重载前');
    const p1 = await sw.evaluate(id => scanTab(id), tab.id);
    eq('识别到 8 集', p1.total, TOTAL);
    eq('走黄豆适配器', p1.adapterId, 'huangdou');

    console.log('\n[2] 重新加载扩展（页面不刷新）');
    const nextSw = ctx.waitForEvent('serviceworker', { timeout: 20000 });
    await sw.evaluate(() => chrome.runtime.reload()).catch(() => { });
    sw = await nextSw;
    await sw.evaluate(p => chrome.storage.local.set({ portBase: p, port: p }), port);
    await page.waitForTimeout(1200);

    const raw = await sw.evaluate(
      id => chrome.tabs.sendMessage(id, { cmd: 'agentPlan' }, { frameId: 0 }).catch(() => null),
      tab.id,
    );
    ok('老页面确实没有页面代理（这就是旧逻辑退化的前提）', raw === null, raw === null ? 'null' : '有响应');

    console.log('\n[3] 重新识别：应当自愈');
    const p2 = await sw.evaluate(id => scanTab(id), tab.id);
    log('识别 =', JSON.stringify({ ok: p2.ok, total: p2.total, adapter: p2.adapterId, source: p2.source }));
    eq('仍然识别到 8 集', p2.total, TOTAL);
    eq('仍然是黄豆适配器（没有退化成通用推断）', p2.adapterId, 'huangdou');
    eq('识别成功', p2.ok, true);

    console.log('\n[4] 重载后照常抓完（按钮走的就是这条链路）');
    bridge.lines.length = 0;
    const started = await sw.evaluate(c => startBatch(c), {
      title: p2.title || '演示短剧',
      template: p2.template,
      epUrls: p2.episodes,
      streams: p2.streams,
      anchor: p2.curSrc ? { n: p2.curEp, url: p2.curSrc } : null,
      from: 1, to: TOTAL,
      conc: 2, static: true,
    });
    ok('批量启动', !!(started && started.ok), started);

    let st = null;
    const t0 = Date.now();
    while (Date.now() - t0 < 90000) {
      st = await sw.evaluate(() => batchStatus());
      if (st && !st.running && st.done >= st.total) break;
      await page.waitForTimeout(500);
    }
    log('结果 =', st && st.summary);
    eq('八集都成功', st && st.ok, TOTAL);
    eq('推了 8 条', bridge.lines.length, TOTAL);
    eq('一集都没开页面（清单直取）', st && st.viaTab, 0);
  } catch (e) {
    bad = true;
    fail++;
    console.log('\n!! 测试中断:', (e && e.stack) || e);
  } finally {
    console.log(`\n==== 通过 ${pass}/${pass + fail} ====`);
    await ctx.close().catch(() => { });
    await bridge.stop().catch(() => { });
    site.kill();
  }
  process.exit(fail || bad ? 1 : 0);
})();
