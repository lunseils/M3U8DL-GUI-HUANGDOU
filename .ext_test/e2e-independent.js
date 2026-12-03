// 「插件能独立抓完」的证据链（Playwright + 本地假站点 + 假程序端，不碰真实任务队列）。
//
// 每个模式对应一种「油猴脚本能做、扩展光靠 webRequest 做不到」的场景：
//   MODE=tab       地址只在播放器真发请求里         → webRequest 嗅探
//   MODE=payload   地址在内联 JSON payload 里       → 静态抓取
//   MODE=hook      地址只在接口响应体里             → 页面内 Hook（读 fetch/XHR 响应）
//   MODE=state     地址只在 window.playerConfig 里  → 读页面变量（MAIN world 注入）
//   MODE=series    payload 带整剧地址表             → 清单直取（1 次抓取跑完全剧）
//
// 浏览器用全新临时配置，只加载本扩展 —— 没有 Tampermonkey，也不需要它。
const { chromium } = require('playwright');
const { spawn } = require('child_process');
const fs = require('fs');
const os = require('os');
const path = require('path');
const { createBridge } = require('./fake-bridge');

const EXT = path.resolve(__dirname, '..', 'browser-extension');
const OUT = path.join(__dirname, 'e2e');
const TOTAL = 8;
const MODE = String(process.env.MODE || 'payload');

const MODES = {
  tab: { site: { PAYLOAD: 'none' }, chan: { viaTab: TOTAL }, stat: { nav: TOTAL + 1, hls: TOTAL + 1 }, note: 'webRequest 嗅探' },
  payload: { site: {}, chan: { viaStatic: TOTAL }, stat: { nav: 1, hls: 1 }, note: '静态 payload' },
  hook: { site: { HOOK: '1' }, chan: { viaHook: TOTAL }, stat: { nav: TOTAL + 1, hls: 0 }, note: '页面内 Hook（响应体）' },
  state: { site: { STATE: '1' }, chan: { viaHook: TOTAL }, stat: { nav: TOTAL + 1, hls: 0 }, note: '页面变量' },
  // 清单直取：并发起跑时前两集可能同时各抓一次，所以不钉死 1 次，只要求「全集都来自静态+清单」
  series: { site: { SERIES: '1' }, chan: {}, stat: { nav: 1, hls: 0 }, note: '整剧清单直取' },
  // 站点适配器：页面上带 ninePlayData 的整剧地址表，页面自己一条 m3u8 都不请求。
  // 期望「一次都不用开页面」就抓完 —— 这就是脚本内核 + 清单直取的效果。
  adapter: {
    site: { ADAPTER: 'huangdou' },
    path: '/video/7/1/?m3u8dl_site=huangdou',
    chan: { viaSeries: TOTAL },
    stat: { nav: 1, hls: 0 },
    note: '站点适配器 + 清单直取',
    adapterId: 'huangdou',
  },
};
const cfg = MODES[MODE];
if (!cfg) { console.error('未知 MODE：' + MODE); process.exit(2); }

const SITE_PORT = 18090 + Object.keys(MODES).indexOf(MODE);
const BRIDGE_PORT = 18940 + Object.keys(MODES).indexOf(MODE);
const SITE = `http://127.0.0.1:${SITE_PORT}`;

const log = (...a) => console.log(...a);
const sleep = ms => new Promise(r => setTimeout(r, ms));

function startSite() {
  return new Promise((resolve, reject) => {
    const p = spawn(process.execPath, [path.join(__dirname, 'fake-site.js')], {
      env: { ...process.env, ...cfg.site, PORT: String(SITE_PORT), TOTAL: String(TOTAL) },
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

const epOf = line => {
  const hits = [...String(line).split('|')[0].matchAll(/第(\d+)集/g)];
  return hits.length ? Number(hits[hits.length - 1][1]) : 0;
};

(async () => {
  fs.mkdirSync(OUT, { recursive: true });
  const site = await startSite();
  const bridge = createBridge(BRIDGE_PORT);
  const port = await bridge.start();
  log(`模式 ${MODE}（${cfg.note}）· 假站点 ${SITE} · ${TOTAL} 集 · 假程序端 ${port}`);

  const profile = fs.mkdtempSync(path.join(os.tmpdir(), 'm3u8dl-ind-'));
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
    // 干净配置：只加载了本扩展（没有油猴，也没有别的嗅探扩展）
    log('扩展 id =', extId, '· 本会话只加载了本扩展');

    await sw.evaluate(p => chrome.storage.local.set({ portBase: p, port: p }), port);

    const page = await ctx.newPage();
    await page.goto(`${SITE}${cfg.path || '/play/demo/1'}`, { waitUntil: 'domcontentloaded' });
    await page.waitForTimeout(1200);

    const tabs = await sw.evaluate(() => chrome.tabs.query({}).then(ts => ts.map(t => ({ id: t.id, url: t.url }))));
    const siteTab = tabs.find(t => t.url && (t.url.includes('/play/demo/') || t.url.includes('/video/')));
    if (!siteTab) throw new Error('没找到假站点标签页');

    const plan = await sw.evaluate(id => scanTab(id), siteTab.id);
    log('选集识别 =', JSON.stringify({
      ok: plan.ok, total: plan.total, template: plan.template, source: plan.source,
      adapterId: plan.adapterId, found: plan.found, streams: Object.keys(plan.streams || {}).length,
    }));
    if (!plan.ok) throw new Error('选集识别失败：' + (plan.note || plan.error));

    const started = await sw.evaluate(c => startBatch(c), {
      title: plan.title || '演示短剧',
      template: plan.template,
      epUrls: plan.episodes,
      streams: plan.streams,
      anchor: plan.curSrc ? { n: plan.curEp, url: plan.curSrc } : null,
      from: 1, to: plan.total,
      conc: 2,
      static: MODE !== 'tab',
    });
    log('启动 =', JSON.stringify(started));
    if (!started.ok) throw new Error('启动失败：' + started.error);

    let st = null;
    const t0 = Date.now();
    while (Date.now() - t0 < 240000) {
      st = await sw.evaluate(() => batchStatus());
      process.stdout.write(`\r  ${st.done}/${st.total} 成功 ${st.ok} 失败 ${st.fail} 静态 ${st.viaStatic} 页面内 ${st.viaHook} 标签页 ${st.viaTab} 清单 ${st.viaSeries}   `);
      if (!st.running) break;
      await sleep(500);
    }
    const secs = Math.round((Date.now() - t0) / 1000);
    log(`\n结果 = ${JSON.stringify({
      ok: st.ok, fail: st.fail, pushed: st.pushed,
      viaStatic: st.viaStatic, viaHook: st.viaHook, viaTab: st.viaTab, viaSeries: st.viaSeries,
      summary: st.summary,
    })}（${secs}s）`);

    await sleep(500);
    const dump = await (await fetch(`http://127.0.0.1:${port}/__dump`)).json();
    const stat = await (await fetch(`${SITE}/__stat`)).json();
    const eps = dump.lines.map(epOf);
    log('程序端集号 =', JSON.stringify(eps), '· 站点统计 =', JSON.stringify(stat));

    const checks = [];
    const eq = (name, got, want) => checks.push({ name, got, want, ok: JSON.stringify(got) === JSON.stringify(want) });

    eq('成功集数', st.ok, TOTAL);
    eq('失败集数', st.fail, 0);
    eq('已推送条数', st.pushed, TOTAL);
    eq('程序端行数', dump.lines.length, TOTAL);
    eq('集号顺序', eps, Array.from({ length: TOTAL }, (_, i) => i + 1));
    eq('每行 7 字段', [...new Set(dump.lines.map(l => l.split('|').length))], [7]);
    // 关键：走的是「该走的那条路」，不是碰巧靠别的路兜底
    for (const [k, want] of Object.entries(cfg.chan)) eq(`来源 ${k}`, st[k], want);
    for (const [k, want] of Object.entries(cfg.stat || {})) eq(`站点统计 ${k}`, stat[k], want);
    // 任务名带集号补零，且带剧名
    eq('任务名格式', [...new Set(dump.lines.map(l => l.split('|')[0].replace(/第\d+集$/, '')))], ['演示短剧 ']);
    eq('集号补零两位', dump.lines.map(l => l.split('|')[0].match(/第(\d+)集/)[1]).slice(0, 2), ['01', '02']);
    if (MODE === 'series') {
      eq('全集都来自静态+清单', st.viaStatic + st.viaSeries, TOTAL);
      eq('清单省下了大半抓取', st.viaSeries >= TOTAL - 2, true);
    }
    if (cfg.adapterId) {
      eq('选中了站点适配器', plan.adapterId, cfg.adapterId);
      eq('第 1 集地址是集页（不是 m3u8）', /\/video\/\d+\/$/.test(plan.episodes[0].url), true);
      eq('整剧流表条数', Object.keys(plan.streams || {}).length, TOTAL);
      eq('一集都没开页面', stat.nav, 1);      // 只有最开始用户自己打开的那一次
    }

    await page.screenshot({ path: path.join(OUT, `ind-${MODE}.png`) });

    // 弹窗结束态：看批量状态那一行报的是哪条路（顺便留张图便于人工比对）
    const pop = await ctx.newPage();
    await pop.setViewportSize({ width: 392, height: 640 });
    await pop.addInitScript(info => {
      const orig = chrome.tabs.query.bind(chrome.tabs);
      chrome.tabs.query = function (q) {
        if (q && q.active && q.currentWindow) return Promise.resolve([info]);
        return orig(q);
      };
    }, { id: siteTab.id, url: siteTab.url, title: plan.tabTitle || '演示短剧', windowId: 1, active: true });
    await pop.goto(`chrome-extension://${extId}/popup.html`);
    await pop.waitForTimeout(1800);
    await pop.screenshot({ path: path.join(OUT, `ind-popup-${MODE}.png`) });
    log('弹窗批量行 =', JSON.stringify(await pop.evaluate(() => document.querySelector('#batchText').textContent)));
    await pop.close();

    log('');
    for (const c of checks) {
      log(`${c.ok ? '  OK  ' : '  FAIL'} ${c.name}: ${JSON.stringify(c.got)}${c.ok ? '' : ' ≠ ' + JSON.stringify(c.want)}`);
    }
    failed = checks.some(c => !c.ok);
    log(failed ? `\n==== ${MODE} 没通过 ====` : `\n==== ${MODE}（${cfg.note}）通过 ====`);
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
