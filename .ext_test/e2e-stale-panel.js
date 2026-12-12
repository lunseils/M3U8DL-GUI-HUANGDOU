// 「换剧之后跑一遍脚本，列表里还是上一部剧的链接」的取证。
//
// 复现的是真站上的现场：SPA 站从 A 剧换到 B 剧不重新加载文档，脚本画的那块面板
// （以及上一部剧的结果行）原样留在 DOM 上。旧行为里 driveStart 只要看到面板里有行，
// 就当成「用户已经跑过了」直接收下、连「开始」都不点 —— 于是 B 剧的列表里躺着 A 剧的地址，
// 用户点「清空本页记录」也没用（清的只是插件列表，面板还在）。
//
// 现在的规则：面板里的行必须能证明是「当前这一页」的（行的参考页同属这部剧，或收行时的
// 路由代次没变），否则判为上一页的残留 —— 一条都不收，并替用户点一次「开始」让脚本重画。
//
// 跑法：node e2e-stale-panel.js
const { chromium } = require('playwright');
const http = require('http');
const fs = require('fs');
const os = require('os');
const path = require('path');

const EXT = path.resolve(__dirname, '../browser-extension');
const PORT = Number(process.env.PORT || 18170);
const SITE = `http://127.0.0.1:${PORT}`;

let pass = 0, fail = 0;
const ok = (name, cond, extra) => {
  if (cond) { pass++; console.log('  OK   ', name); }
  else { fail++; console.log('  FAIL ', name, extra === undefined ? '' : `（${JSON.stringify(extra)}）`); }
};
const log = (...a) => console.log('·', ...a);

// 假页面：自带一块「脚本面板」和两集结果行，换剧用 pushState（不重新加载文档）。
// 面板里的行只在「点开始」之后才重画 —— 和 config/ 里那批脚本的行为一致。
const PAGE = `<!DOCTYPE html><html lang="zh-CN"><head><meta charset="utf-8"><title>假短剧</title></head>
<body>
<h1 id="h">假短剧</h1>
<div id="duanju-panel">
  <button id="duanju-start">开始爬取</button>
  <div id="duanju-list"></div>
  <div id="duanju-summary">✓ 0 / ✗ 0 · 共 2 集</div>
</div>
<script>
(function () {
  // 计数落在 localStorage：刷新页面（换文档）之后还要接着数，window 上的会被重置
  if (!localStorage.getItem('clicks')) localStorage.setItem('clicks', '0');
  window.__clicks = 0;
  function dramaOf() {
    var m = location.pathname.match(/\\/drama\\/([A-Za-z0-9]+)\\//);
    return m ? m[1] : 'X';
  }
  function row(drama, ep) {
    var host = location.origin;
    var el = document.createElement('div');
    el.className = 'duanju-video-row';
    el.setAttribute('data-video-url', host + '/hls/' + drama + '/' + ep + '.m3u8?token=' + drama + ep);
    el.setAttribute('data-video-name', drama + ' 第0' + ep + '集');
    el.setAttribute('data-video-referer', host + '/drama/' + drama + '/' + ep + '/');
    el.textContent = drama + ' 第0' + ep + '集';
    return el;
  }
  function render(drama) {
    var list = document.getElementById('duanju-list');
    list.innerHTML = '';
    for (var ep = 1; ep <= 2; ep++) list.appendChild(row(drama, ep));
    document.getElementById('duanju-summary').textContent = '✓ 2 / ✗ 0 · 共 2 集';
  }
  window.__render = render;
  document.getElementById('duanju-start').addEventListener('click', function () {
    window.__clicks++;
    localStorage.setItem('clicks', String(Number(localStorage.getItem('clicks') || '0') + 1));
    var d = dramaOf();
    document.getElementById('duanju-list').innerHTML = '';
    // 真脚本点开始时会连摘要一起清空；不清的话「✓ 2 / 共 2」会让后台以为一开跑就完事了
    document.getElementById('duanju-summary').textContent = '';
    setTimeout(function () { render(d); }, 150);
  });
  render(dramaOf());
})();
</script>
</body></html>`;

function startSite() {
  return new Promise((resolve, reject) => {
    const srv = http.createServer((req, res) => {
      if (req.url === '/__stat') {
        res.writeHead(200, { 'content-type': 'application/json' });
        res.end('{"ok":true}');
        return;
      }
      res.writeHead(200, { 'content-type': 'text/html; charset=utf-8' });
      res.end(PAGE);
    });
    srv.on('error', reject);
    srv.listen(PORT, '127.0.0.1', () => {
      log('假站点已起：' + SITE);
      resolve(srv);
    });
  });
}

(async () => {
  const site = await startSite();
  const profile = fs.mkdtempSync(path.join(os.tmpdir(), 'm3u8dl-stale-'));
  const ctx = await chromium.launchPersistentContext(profile, {
    // 内建 chromium 没装（本机只有 Edge），扩展也要非 headless-shell 的浏览器才能加载
    channel: 'msedge',
    headless: true,
    viewport: { width: 1200, height: 800 },
    args: [
      `--disable-extensions-except=${EXT}`,
      `--load-extension=${EXT}`,
      '--no-first-run', '--no-default-browser-check',
    ],
  });

  let sw = ctx.serviceWorkers()[0];
  if (!sw) sw = await ctx.waitForEvent('serviceworker', { timeout: 20000 });
  log('扩展已加载');

  const page = await ctx.newPage();
  await page.goto(`${SITE}/drama/A/1/`, { waitUntil: 'domcontentloaded' });
  await page.waitForTimeout(1200);

  const tabs = await sw.evaluate(() => chrome.tabs.query({}).then(ts => ts.map(t => ({ id: t.id, url: t.url }))));
  const tab = tabs.find(t => t.url && t.url.includes('/drama/A/'));
  if (!tab) throw new Error('没找到假站点标签页');
  const tabId = tab.id;

  const items = () => sw.evaluate(id => (book.get(id)?.items || []).map(x => x.url), tabId);
  const clicks = () => page.evaluate(() => Number(localStorage.getItem('clicks') || 0));
  const stop = () => sw.evaluate(id => { resetDrive(id); return true; }, tabId);

  // ---- 1. 第一次跑：面板里是 A 剧的结果，没有归属记账 → 沿用「先收下已有结果」，不点开始
  const r1 = await sw.evaluate(id => driveStart(id, true), tabId);
  const a = await items();
  ok('第一次运行成功', r1 && r1.ok, r1);
  ok('A 剧的行被收下（2 条）', a.length === 2, a);
  ok('A 剧的地址在列表里', a.every(u => u.includes('/hls/A/')), a);
  ok('第一次运行没有点「开始」', (await clicks()) === 0, await clicks());
  await stop();

  // ---- 2. SPA 换到 B 剧（不重新加载文档，面板里仍是 A 的行），清空记录后再跑
  await page.evaluate(() => history.pushState({}, '', '/drama/B/1/'));
  await page.waitForTimeout(300);
  await sw.evaluate(id => { clearTab(id); return true; }, tabId);
  await page.waitForTimeout(1500);   // 让 prune / 存储回调走完
  ok('清空后列表为空', (await items()).length === 0, await items());

  const r2 = await sw.evaluate(id => driveStart(id, true), tabId);
  await page.waitForTimeout(900);
  const b = await items();
  ok('换剧后运行成功', r2 && r2.ok, r2);
  ok('替用户点了「开始」', (await clicks()) === 1, await clicks());
  ok('列表里只剩 B 剧的行', b.length === 2 && b.every(u => u.includes('/hls/B/')), b);
  ok('A 剧的地址没有被带过来', !b.some(u => u.includes('/hls/A/')), b);
  await stop();

  // ---- 3. 不清空、直接再换一部剧：靠「路由代次」判定残留，同样不许带上一部的结果
  await page.evaluate(() => history.pushState({}, '', '/drama/C/1/'));
  await page.waitForTimeout(300);
  const r3 = await sw.evaluate(id => driveStart(id, true), tabId);
  await page.waitForTimeout(900);
  const c = await items();
  ok('换到 C 剧后运行成功', r3 && r3.ok, r3);
  ok('又一次点了「开始」', (await clicks()) === 2, await clicks());
  ok('C 剧的地址进了列表', c.length === 2 && c.every(u => u.includes('/hls/C/')), c);
  ok('B 剧的地址没有被当成 C 剧收进来', !c.some(u => u.includes('/hls/B/')), c);
  await stop();

  // ---- 4. 同一页再跑一次：路由没变，应当继续沿用「面板里已有结果先收下」，不重复点开始
  const r4 = await sw.evaluate(id => driveStart(id, true), tabId);
  await page.waitForTimeout(500);
  ok('同一页重跑成功', r4 && r4.ok, r4);
  ok('同一页重跑没有重复点「开始」', (await clicks()) === 2, await clicks());
  await stop();

  // ---- 5. 同一页「清空」后再跑：面板里那批行刚被清掉，不许再收；必须重新点开始
  await sw.evaluate(id => { clearTab(id); return true; }, tabId);
  const r5 = await sw.evaluate(id => driveStart(id, true), tabId);
  await page.waitForTimeout(900);
  const d = await items();
  ok('清空后同页重跑成功', r5 && r5.ok, r5);
  ok('清空后重跑会重新点「开始」', (await clicks()) === 3, await clicks());
  ok('清空后重跑得到的是重画后的行', d.length === 2 && d.every(u => u.includes('/hls/C/')), d);
  await stop();

  // ---- 6. 真刷新（新文档）后第一次跑：面板是新的，理应沿用「已有结果先收下」，不再点开始
  const before = await clicks();
  await page.reload({ waitUntil: 'domcontentloaded' });
  await page.waitForTimeout(1200);
  const r6 = await sw.evaluate(id => driveStart(id, true), tabId);
  await page.waitForTimeout(600);
  const e = await items();
  ok('刷新后运行成功', r6 && r6.ok, r6);
  ok('新文档不再重复点「开始」', (await clicks()) === before, { before, after: await clicks() });
  ok('新文档收下当前页的行', e.length === 2 && e.every(u => u.includes('/hls/C/')), e);
  // 不 resetDrive：下一步就用这个仍在跑的 drive 验证收尾状态

  // ---- 7. 完成态：收尾摘要要留在后台，SW 被回收（drive 丢失）后弹窗还能拿到
  const finished = await sw.evaluate(async id => await driveStop(), tabId);
  ok('停止后进入完成态', finished && finished.running === false, finished);
  const live = await sw.evaluate(id => scriptStatusOf(id), tabId);
  ok('完成态带摘要与集数', live && live.summary && live.rows === 2, live);

  // service worker 回收：内存里的 drive 没了，只剩 session 里的收尾记录
  await sw.evaluate(() => { drive = null; return true; });
  const restored = await sw.evaluate(id => scriptStatusOf(id), tabId);
  ok('SW 回收后仍能拿到完成态', restored && restored.finished === true && restored.rows === 2, restored);
  ok('回收后的摘要未丢', !!(restored && restored.summary), restored && restored.summary);

  await sw.evaluate(id => { clearTab(id); return true; }, tabId);
  const afterClear = await sw.evaluate(id => scriptStatusOf(id), tabId);
  ok('清空后完成态消失', afterClear && afterClear.idle === true, afterClear);

  console.log(`\n通过 ${pass} · 失败 ${fail}`);
  await ctx.close();
  site.close();
  process.exit(fail ? 1 : 0);
})().catch(e => {
  console.error('\n崩了：', e);
  process.exit(2);
});
