// 这一轮新增的四条行为，逐条取证（Playwright + 本地假站点 + 假程序端）：
//   1) 页面刷新 → 插件列表跟着重置（不是越攒越多）
//   2) 每一行都能单独删
//   3) 同一集的不同 token 版本静默合并，列表里不出现「重复」
//   4) 页面上有油猴脚本时，点一下就用它抓完整部剧（插件只负责收结果、推程序）

const { chromium } = require('playwright');
const { spawn } = require('child_process');
const fs = require('fs');
const os = require('os');
const path = require('path');
const { createBridge } = require('./fake-bridge');

const EXT = path.resolve(__dirname, '..', 'browser-extension');
const OUT = path.join(__dirname, 'e2e');
const TOTAL = 4;
const SITE_PORT = 18099;
const BRIDGE_PORT = 18949;
const SITE = `http://127.0.0.1:${SITE_PORT}`;

const log = (...a) => console.log(...a);
const sleep = ms => new Promise(r => setTimeout(r, ms));

function startSite() {
  return new Promise((resolve, reject) => {
    const p = spawn(process.execPath, [path.join(__dirname, 'fake-site.js')], {
      env: { ...process.env, PORT: String(SITE_PORT), TOTAL: String(TOTAL) },
      stdio: ['ignore', 'pipe', 'pipe'],
    });
    let buf = '';
    const to = setTimeout(() => reject(new Error('假站点没起来：' + buf)), 8000);
    p.stdout.on('data', d => {
      buf += d.toString();
      if (buf.includes('fake site on')) { clearTimeout(to); resolve(p); }
    });
    p.stderr.on('data', d => { buf += d.toString(); });
    p.on('exit', c => { if (c) reject(new Error('假站点退出：' + buf)); });
  });
}

let pass = 0, fail = 0;
const check = (name, got, want) => {
  const okv = JSON.stringify(got) === JSON.stringify(want);
  if (okv) { pass++; log(`  OK   ${name}`); }
  else { fail++; log(`  FAIL ${name}: ${JSON.stringify(got)} ≠ ${JSON.stringify(want)}`); }
  return okv;
};

(async () => {
  fs.mkdirSync(OUT, { recursive: true });
  const site = await startSite();
  const bridge = createBridge(BRIDGE_PORT);
  const port = await bridge.start();
  log(`假站点 ${SITE} · ${TOTAL} 集 · 假程序端 ${port}`);

  const profile = fs.mkdtempSync(path.join(os.tmpdir(), 'm3u8dl-sync-'));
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

  let failed = false;
  try {
    let sw = ctx.serviceWorkers()[0];
    if (!sw) sw = await ctx.waitForEvent('serviceworker', { timeout: 20000 });
    const extId = new URL(sw.url()).host;
    await sw.evaluate(p => chrome.storage.local.set({ portBase: p, port: p }), port);

    const page = await ctx.newPage();
    await page.goto(`${SITE}/play/demo/2`, { waitUntil: 'domcontentloaded' });
    await page.waitForTimeout(1500);

    const tabs = await sw.evaluate(() => chrome.tabs.query({}).then(ts => ts.map(t => ({ id: t.id, url: t.url }))));
    const siteTab = tabs.find(t => t.url && t.url.includes('/play/demo/'));
    if (!siteTab) throw new Error('没找到假站点标签页');

    // 弹窗开成一个独立标签页，把「当前标签页」伪装成假站点那一页
    const pop = await ctx.newPage();
    await pop.setViewportSize({ width: 392, height: 700 });
    await pop.addInitScript(info => {
      const orig = chrome.tabs.query.bind(chrome.tabs);
      chrome.tabs.query = function (q) {
        if (q && q.active && q.currentWindow) return Promise.resolve([info]);
        return orig(q);
      };
    }, { id: siteTab.id, url: siteTab.url, title: '演示短剧', windowId: 1, active: true });
    await pop.goto(`chrome-extension://${extId}/popup.html`);
    await pop.waitForTimeout(2000);

    const rows = () => pop.evaluate(() => document.querySelectorAll('#list .item').length);
    const delBtn = () => pop.evaluate(() => !!document.querySelector('#list .item .del'));

    // ---- 3) 静默去重 ----
    log('\n[1] 同一集的两个 token 版本 → 只留一条');
    await page.evaluate(() => Promise.all([
      fetch('/hls/2.m3u8?token=aaa', { credentials: 'include' }).catch(() => { }),
      fetch('/hls/2.m3u8?token=bbb', { credentials: 'include' }).catch(() => { }),
    ]));
    await pop.waitForTimeout(1500);
    check('列表条数', await rows(), 1);
    check('没有「重复」字样', await pop.evaluate(() => !/重复/.test(document.querySelector('#list').textContent)), true);
    check('每行都有删除按钮', await delBtn(), true);

    // ---- 2) 单条删除 ----
    log('\n[2] 删掉这条 → 再嗅到同一个流也不复活');
    await pop.click('#list .item .del');
    await pop.waitForTimeout(800);
    check('删完为空', await rows(), 0);
    await page.evaluate(() => fetch('/hls/2.m3u8?token=ccc', { credentials: 'include' }).catch(() => { }));
    await pop.waitForTimeout(1500);
    check('同一条流没有复活', await rows(), 0);

    // ---- 1) 刷新同步 ----
    log('\n[3] 刷新页面 → 列表重置并按新页面重新识别');
    await page.reload({ waitUntil: 'domcontentloaded' });
    await pop.waitForTimeout(3500);
    check('刷新后又出现本页的流', await rows(), 1);
    const sub = await pop.evaluate(() => document.querySelector('#pageSub').textContent);
    log('  副标题 =', sub);

    // ---- 3.5) 手动点下一集：地址是「加进来」的，不是把上一集顶掉 ----
    log('\n[3.5] 点第 3 集 → 上一集留着，新一集加进来');
    const epTags = () => pop.evaluate(() => [...document.querySelectorAll('#list .item')].map(x => {
      const t = x.querySelector('.tag.ep');
      return t ? t.textContent.replace(/\s+/g, '') : '';
    }));
    check('当前这一集标了集号', (await epTags())[0], '第2集');
    await page.goto(`${SITE}/play/demo/3`, { waitUntil: 'domcontentloaded' });
    await pop.waitForTimeout(2500);
    check('两集都在（不是只剩当前页）', await rows(), 2);
    check('集号按 2、3 排好', await epTags(), ['第2集', '第3集']);

    // ---- 4) 调用页面上的油猴脚本 ----
    log('\n[4] 页面有油猴脚本 → 点一下让它抓完整部剧');
    await page.goto(`${SITE}/panel`, { waitUntil: 'domcontentloaded' });
    await pop.waitForTimeout(3000);
    const btnVisible = await pop.evaluate(() => {
      const b = document.querySelector('#userscriptStart');
      return !!b && !b.hidden;
    });
    check('出现「用页面脚本抓全部」', btnVisible, true);
    if (btnVisible) {
      await pop.click('#userscriptStart');
      let dump = null;
      for (let i = 0; i < 40; i++) {
        await sleep(500);
        dump = await (await fetch(`http://127.0.0.1:${port}/__dump`)).json();
        if (dump.lines.length >= TOTAL) break;
      }
      const eps = dump.lines.map(l => Number((l.split('|')[0].match(/第(\d+)集/) || [])[1] || 0));
      check('脚本跑出的条数', dump.lines.length, TOTAL);
      check('集号齐全', eps, Array.from({ length: TOTAL }, (_, i) => i + 1));
      check('每行 7 字段', [...new Set(dump.lines.map(l => l.split('|').length))], [7]);
      check('地址来自脚本面板', dump.lines.every(l => l.includes('from=script')), true);
      const txt = await pop.evaluate(() => document.querySelector('#batchText').textContent);
      log('  进度行 =', txt);
    }

    await pop.screenshot({ path: path.join(OUT, 'sync-popup.png') });

    failed = fail > 0;
    log('');
    log(failed ? `==== 同步/去重/删除/脚本接管 有 ${fail} 项没通过 ====` : '==== 同步/去重/删除/脚本接管 全部通过 ====');
  } catch (e) {
    failed = true;
    console.error('FAILED:', (e && e.stack) || e);
  } finally {
    await ctx.close();
    fs.rmSync(profile, { recursive: true, force: true });
    await bridge.stop();
    site.kill();
  }
  process.exit(failed ? 1 : 0);
})();
