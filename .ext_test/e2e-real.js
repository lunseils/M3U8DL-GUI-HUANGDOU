// 真实站点端到端：拿真页面取证，不用假站点。
//
// 现在钉的是一个具体的翻车现场 —— https://huangguoai.com/video/17409/ （3 集）：
//   · 集数：payload 里的 `episode` 是「当前第几集」，不是总集数。照抄成总集数，
//     第 1 集页面就说「共 1 集」，批量按钮永远是灰的。
//   · 抓流：新版把 m3u8 藏进端到端加密的协商响应（POST /api/playback/request），
//     HTML 里一条 m3u8 都没有 —— 静态 GET、读 window.videoSrc 都拿不到。
//     只有页面自己的 requirejs 模块 services/playback 能换出地址。
//
// 所以这里断两件事：
//   1) scanTab 认得出「3 集」和「/video/17409/ep-{ep}/」；
//   2) 批量抓完 3 集，每条都是真 m3u8、都带 x-cdn-auth，且站内一次页面都没多开。
//
// 需要外网。跑法：node e2e-real.js

const fs = require('fs');
const os = require('os');
const path = require('path');
const { chromium } = require('playwright');
const { createBridge } = require('./fake-bridge');

const EXT = path.resolve(__dirname, '../browser-extension');
const OUT = path.resolve(__dirname, 'e2e');
const PAGE_URL = process.env.URL || 'https://huangguoai.com/video/17409/';
const WANT_TOTAL = Number(process.env.WANT_TOTAL || 3);
const BRIDGE_PORT = 18960;

let pass = 0, fail = 0;
const eq = (name, got, want) => {
  const ok = JSON.stringify(got) === JSON.stringify(want);
  if (ok) { pass++; console.log('  OK   ', name); }
  else { fail++; console.log('  FAIL ', name, `\n         实际=${JSON.stringify(got)}\n         期望=${JSON.stringify(want)}`); }
};
const ok = (name, cond, extra) => {
  if (cond) { pass++; console.log('  OK   ', name); }
  else { fail++; console.log('  FAIL ', name, extra === undefined ? '' : `（${JSON.stringify(extra)}）`); }
};
const log = (...a) => console.log('·', ...a);

(async () => {
  fs.mkdirSync(OUT, { recursive: true });
  const bridge = createBridge(BRIDGE_PORT);
  const port = await bridge.start();

  const profile = fs.mkdtempSync(path.join(os.tmpdir(), 'm3u8dl-real-'));
  const ctx = await chromium.launchPersistentContext(profile, {
    channel: 'msedge',
    headless: false,
    viewport: { width: 1280, height: 860 },
    args: [
      `--disable-extensions-except=${EXT}`,
      `--load-extension=${EXT}`,
      '--no-first-run', '--no-default-browser-check',
    ],
  });

  let bad = false;
  try {
    let sw = ctx.serviceWorkers()[0];
    if (!sw) sw = await ctx.waitForEvent('serviceworker', { timeout: 20000 });
    await sw.evaluate(p => chrome.storage.local.set({ portBase: p, port: p }), port);

    const page = await ctx.newPage();
    log('打开', PAGE_URL);
    await page.goto(PAGE_URL, { waitUntil: 'domcontentloaded', timeout: 60000 });
    // 等页面把 requirejs / services/playback 装好（取址要靠它）
    await page.waitForTimeout(4000);

    const tabs = await sw.evaluate(() => chrome.tabs.query({}).then(ts => ts.map(t => ({ id: t.id, url: t.url }))));
    const siteTab = tabs.find(t => t.url && t.url.includes('/video/'));
    if (!siteTab) throw new Error('没找到短剧标签页');

    // ---------------------------------------------------------------- 识别
    console.log('\n[1] 选集识别');
    const plan = await sw.evaluate(id => scanTab(id), siteTab.id);
    log('识别结果 =', JSON.stringify({
      ok: plan.ok, total: plan.total, curEp: plan.curEp,
      siteId: plan.siteId, adapter: plan.adapterId, source: plan.source,
      template: plan.template, playback: !!plan.playback, note: plan.note,
    }));
    ok('识别成功', plan.ok === true, plan.note);
    eq('总集数', plan.total, WANT_TOTAL);
    ok('集页模板带 {ep}', /\/video\/\d+\/ep-\{ep\}\//.test(plan.template || ''), plan.template);
    eq('作品 id', String(plan.siteId), '17409');
    ok('带上了页面取址服务声明', !!(plan.playback && plan.playback.module === 'services/playback'), plan.playback);
    eq('第 1 集地址是特例（不带集号）', (plan.episodes[0] || {}).url, 'https://huangguoai.com/video/17409/');
    eq('第 2 集地址', (plan.episodes[1] || {}).url, 'https://huangguoai.com/video/17409/ep-2/');

    // ---------------------------------------------------------------- 抓流
    console.log('\n[2] 整剧抓取（页面内取址）');
    await page.waitForTimeout(1200);   // 让页面自己把播放器初始化完，免得抢着协商
    const started = await sw.evaluate(c => startBatch(c), {
      title: plan.title || '魔兽世界之马库斯传奇',
      template: plan.template,
      epUrls: plan.episodes,
      siteId: plan.siteId,
      playback: plan.playback,
      tabId: siteTab.id,
      from: 1, to: WANT_TOTAL,
      conc: 2,
      static: true,
    });
    ok('批量已启动', !!(started && started.ok), started);
    if (!started || !started.ok) throw new Error('批量没起来：' + JSON.stringify(started));

    let st = null;
    const deadline = Date.now() + 120000;
    while (Date.now() < deadline) {
      st = await sw.evaluate(() => batchStatus());
      if (st && !st.running && st.done >= st.total) break;
      await page.waitForTimeout(700);
    }
    log('统计 =', JSON.stringify({
      done: st.done, ok: st.ok, fail: st.fail, dupes: st.dupes,
      viaPlayback: st.viaPlayback, viaStatic: st.viaStatic, viaSeries: st.viaSeries,
      viaTab: st.viaTab, viaHook: st.viaHook, pbError: st.pbError,
      summary: st.summary,
    }));

    eq('三集都成功', st.ok, WANT_TOTAL);
    eq('一集都没失败', st.fail, 0);
    eq('三集全是页面内取址（不掺别的路线）', st.viaPlayback, WANT_TOTAL);
    ok('没有退回开标签页嗅探', st.viaTab === 0, st.viaTab);
    ok('没有退回去跑静态抓取', st.viaStatic === 0, st.viaStatic);

    // ---------------------------------------------------------------- 任务行
    console.log('\n[3] 推给程序的任务行');
    eq('推了 3 条', bridge.lines.length, WANT_TOTAL);
    const rows = bridge.lines.map(l => l.split('|'));
    for (let i = 0; i < rows.length; i++) {
      const f = rows[i];
      ok(`第 ${i + 1} 行是 m3u8`, /\.m3u8/.test(f[1] || ''), (f[1] || '').slice(0, 90));
      ok(`第 ${i + 1} 行带 x-cdn-auth`, !!(f[6] || '').trim(), f[6]);
      ok(`第 ${i + 1} 行 Referer 对得上集号`,
        i === 0 ? /\/video\/17409\/$/.test(f[2] || '') : new RegExp(`/video/17409/ep-${i + 1}/$`).test(f[2] || ''),
        f[2]);
      ok(`第 ${i + 1} 行名字带集号`, new RegExp(`0*${i + 1}`).test(f[0] || ''), f[0]);
    }
    // 顺序必须是 1、2、3
    eq('推送顺序', rows.map(f => ((f[0] || '').match(/第\s*0*(\d+)\s*集/) || [])[1]).join(','), '1,2,3');

    // ---------------------------------------------------------------- 真能下吗
    // 只证明「抓到了地址」还不够：这站的 m3u8 由 CDN 用 auth_key + x-cdn-auth 卡着，
    // 7 字段写错了（Referer 用了当前页、丢了 x-cdn-auth）照样 403。所以真去 GET 一次。
    console.log('\n[4] 任务行能不能真下到');
    for (let i = 0; i < rows.length; i++) {
      const [, url, referer, , , , cdn] = rows[i];
      const headers = { Referer: referer || '', 'User-Agent': 'Mozilla/5.0' };
      if (cdn) headers['x-cdn-auth'] = cdn;
      let code = 0, head = '';
      try {
        const res = await fetch(url, { headers, redirect: 'follow' });
        code = res.status;
        head = (await res.text()).slice(0, 40);
      } catch (e) {
        head = 'ERR ' + (e && e.message);
      }
      ok(`第 ${i + 1} 集 m3u8 可取（${code}）`, code === 200 && /^#EXTM3U/.test(head), head);
    }

    await page.screenshot({ path: path.join(OUT, 'real-page.png'), fullPage: false });

    // ---------------------------------------------------------------- 界面
    // 后台对了不代表用户看得见：弹窗顶部要说清「哪个站 · 几集」，主按钮要能点。
    console.log('\n[5] 弹窗界面');
    const extId = new URL(sw.url()).host;
    const pop = await ctx.newPage();
    await pop.setViewportSize({ width: 392, height: 780 });
    await pop.addInitScript(info => {
      const orig = chrome.tabs.query.bind(chrome.tabs);
      chrome.tabs.query = function (q) {
        if (q && q.active && q.currentWindow) return Promise.resolve([info]);
        return orig(q);
      };
    }, { id: siteTab.id, url: siteTab.url, title: '魔兽世界之马库斯传奇', windowId: 1, active: true });
    await pop.goto(`chrome-extension://${extId}/popup.html`);
    await pop.waitForTimeout(2600);
    const sub = await pop.evaluate(() => (document.querySelector('#pageSub') || {}).textContent || '');
    const btn = await pop.evaluate(() => {
      const b = document.querySelector('#batchStart');
      return b ? { text: (b.textContent || '').trim(), disabled: !!b.disabled } : null;
    });
    log('顶部 =', JSON.stringify(sub), '· 主按钮 =', JSON.stringify(btn));
    ok('顶部写明站点', /黄果/.test(sub), sub);
    ok('顶部写明识别到 3 集', /3\s*集/.test(sub), sub);
    ok('主按钮可用', !!(btn && !btn.disabled), btn);
    ok('主按钮写明集数', !!(btn && /3/.test(btn.text)), btn);

    // 一键抓取的结果必须落在列表里：这是用户能「看见」抓取成功的唯一证据。
    // 以前列表只显示页面自己嗅到的那一条当前页地址，看着像没抓。
    const listRows = await pop.evaluate(() => [...document.querySelectorAll('#list .item')].map(r => ({
      name: (r.querySelector('.nm') || {}).textContent || '',
      ep: ((r.querySelector('.tag.ep') || {}).textContent || '').replace(/\s+/g, ''),
      batch: !!r.querySelector('.tag.ep.from-batch'),
    })));
    log('列表 =', JSON.stringify(listRows.map(r => `${r.ep}${r.batch ? '*' : ''}`)));
    eq('列表显示 3 条抓取结果', listRows.length, WANT_TOTAL);
    eq('每条都标了集号', listRows.map(r => r.ep), ['第1集', '第2集', '第3集']);
    ok('都标成来自一键抓取', listRows.every(r => r.batch), listRows.map(r => r.batch));
    await pop.screenshot({ path: path.join(OUT, 'real-popup.png') });
  } catch (e) {
    bad = true;
    fail++;
    console.log('\n!! 测试中断:', (e && e.stack) || e);
  } finally {
    console.log(`\n==== 通过 ${pass}/${pass + fail} ====`);
    await ctx.close().catch(() => { });
    await bridge.stop();
  }
  process.exit(fail ? 1 : 0);
})();
