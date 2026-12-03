// 弹窗「一键抓取全部 N 集」按钮的行为取证（本地假站点，不碰真实任务队列）。
//
// 钉三件事，都是按钮上真出过 / 容易出的问题：
//   1) 正常路径：识别 6 集 → 点按钮 → 抓完 6 集 → 按钮恢复成「一键抓取全部 6 集」且能再点；
//   2) 抓取中途关掉弹窗再打开：里面没有识别结果，跑完后按钮不能变成灰的「全部抓取」；
//   3) 程序没开时点按钮：要给出明确提示，并把按钮文案/可用状态原样还回去。
//
// 跑法：node e2e-popup.js
const { chromium } = require('playwright');
const { spawn } = require('child_process');
const fs = require('fs');
const os = require('os');
const path = require('path');
const { createBridge } = require('./fake-bridge');

const EXT = path.resolve(__dirname, '../browser-extension');
const OUT = path.join(__dirname, 'e2e');
const TOTAL = 10;
const SITE_PORT = 18131;
const BRIDGE_PORT = 18981;
const SITE = `http://127.0.0.1:${SITE_PORT}`;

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
      // PAYLOAD=none：逼它走标签页嗅探，每集要真加载页面，才有时间在中途关弹窗
      env: { ...process.env, PAYLOAD: 'none', PORT: String(SITE_PORT), TOTAL: String(TOTAL) },
      stdio: ['ignore', 'pipe', 'pipe'],
    });
    let buf = '';
    const to = setTimeout(() => reject(new Error('假站点没起来：' + buf)), 8000);
    p.stdout.on('data', d => { buf += d.toString(); if (buf.includes('fake site on')) { clearTimeout(to); resolve(p); } });
    p.stderr.on('data', d => { buf += d.toString(); });
  });
}

(async () => {
  fs.mkdirSync(OUT, { recursive: true });
  const site = await startSite();
  const bridge = createBridge(BRIDGE_PORT);
  const port = await bridge.start();

  const profile = fs.mkdtempSync(path.join(os.tmpdir(), 'm3u8dl-popup-'));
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
    const extId = new URL(sw.url()).host;
    await sw.evaluate(p => chrome.storage.local.set({ portBase: p, port: p }), port);

    const page = await ctx.newPage();
    await page.goto(`${SITE}/play/demo/1`, { waitUntil: 'domcontentloaded' });
    await page.waitForTimeout(1500);

    const siteTab = (await sw.evaluate(() => chrome.tabs.query({}).then(ts => ts.map(t => ({ id: t.id, url: t.url })))))
      .find(t => t.url && t.url.includes('/play/demo/'));

    const openPopup = async () => {
      const pop = await ctx.newPage();
      await pop.setViewportSize({ width: 392, height: 820 });
      await pop.addInitScript(info => {
        const orig = chrome.tabs.query.bind(chrome.tabs);
        chrome.tabs.query = function (q) {
          return (q && q.active && q.currentWindow) ? Promise.resolve([info]) : orig(q);
        };
      }, { id: siteTab.id, url: siteTab.url, title: '演示短剧', windowId: 1, active: true });
      await pop.goto(`chrome-extension://${extId}/popup.html`);
      await pop.waitForTimeout(2800);
      return pop;
    };
    const btnState = pop => pop.evaluate(() => {
      const b = document.querySelector('#batchStart');
      return { text: (b.textContent || '').trim(), disabled: !!b.disabled, hidden: !!b.hidden };
    });
    const waitDone = async (pop, ms = 90000) => {
      const t0 = Date.now();
      let st = null;
      while (Date.now() - t0 < ms) {
        st = await sw.evaluate(() => batchStatus());
        if (st && !st.running && st.done >= st.total) break;
        await pop.waitForTimeout(600);
      }
      return st;
    };

    // ------------------------------------------------------------ 1) 正常点一次
    console.log('\n[1] 正常路径');
    let pop = await openPopup();
    eq('按钮文案', (await btnState(pop)).text, `一键抓取全部 ${TOTAL} 集`);
    eq('按钮可用', (await btnState(pop)).disabled, false);

    // 每次重跑都清掉程序端记账，才能按「这一批推了几条」断言
    bridge.lines.length = 0;
    await pop.click('#batchStart');
    let st = await waitDone(pop);
    log('结果 =', st && st.summary);
    eq('十集都成功', st && st.ok, TOTAL);
    eq('推了 10 条', bridge.lines.length, TOTAL);
    await pop.waitForTimeout(1200);
    eq('跑完按钮文案恢复', (await btnState(pop)).text, `一键抓取全部 ${TOTAL} 集`);
    eq('跑完按钮仍可点', (await btnState(pop)).disabled, false);

    // 抓取结果必须落在列表里：以前只推进程序，弹窗里还是那条「页面自动嗅到的当前页地址」，
    // 看着就像一键抓取没生效（用户报的就是这个）。
    console.log('\n[1.5] 抓到的 10 集回填到列表');
    await pop.waitForTimeout(1600);
    const rows = await pop.evaluate(() => [...document.querySelectorAll('#list .item')].map(r => ({
      name: (r.querySelector('.nm') || {}).textContent || '',
      ep: ((r.querySelector('.tag.ep') || {}).textContent || '').replace(/\s+/g, ''),
      batch: !!r.querySelector('.tag.ep.from-batch'),
      url: (r.querySelector('.url') || {}).textContent || '',
    })));
    log('列表 =', rows.map(r => `${r.ep}${r.batch ? '*' : ''}`).join(' '));
    eq('列表里正好 10 条（不含重复的页面嗅探条）', rows.length, TOTAL);
    eq('每条都标了集号', rows.map(r => r.ep), Array.from({ length: TOTAL }, (_, i) => `第${i + 1}集`));
    ok('都标成来自一键抓取', rows.every(r => r.batch), rows.map(r => r.batch));
    ok('地址是抓回来的 m3u8（不是当前页地址）', rows.every(r => /\.m3u8/i.test(r.url)), rows[0] && rows[0].url);
    const scroll = await pop.evaluate(() => {
      const l = document.querySelector('#list');
      return { sh: l.scrollHeight, ch: l.clientHeight, oy: getComputedStyle(l).overflowY };
    });
    ok('列表区自己滚动（10 条装不下）', scroll.sh > scroll.ch && scroll.oy === 'auto', scroll);
    await pop.screenshot({ path: path.join(OUT, 'popup-batch-rows.png') });

    // ------------------------------------------------------------ 2) 中途关弹窗再打开
    console.log('\n[2] 抓取中重开弹窗');
    bridge.lines.length = 0;
    await pop.click('#batchStart');
    await pop.waitForTimeout(900);
    await pop.close();

    pop = await openPopup();
    const during = await pop.evaluate(() => ({
      progHidden: document.querySelector('#batchProg').hidden,
      btnHidden: document.querySelector('#batchStart').hidden,
    }));
    ok('重开后能看到进度', during.progHidden === false, during);
    ok('抓取中主按钮不抢位置', during.btnHidden === true, during);

    st = await waitDone(pop);
    await pop.waitForTimeout(1200);
    eq('这批也抓完 10 集', st && st.ok, TOTAL);
    eq('重开弹窗后按钮不变成灰的「全部抓取」', (await btnState(pop)).text, `一键抓取全部 ${TOTAL} 集`);
    eq('重开弹窗后按钮仍可点', (await btnState(pop)).disabled, false);
    await pop.screenshot({ path: path.join(OUT, 'popup-button-recovered.png') });

    // 真再点一次，证明不是「看起来能点、实际起不来」
    await pop.click('#batchStart');
    await pop.waitForTimeout(1800);
    const again = await sw.evaluate(() => batchStatus());
    ok('再点一次能真起新的一批', !!(again && again.running), {
      running: again && again.running, done: again && again.done,
    });
    await sw.evaluate(() => stopBatch());
    await pop.waitForTimeout(1200);

    // ------------------------------------------------------------ 3) 程序没开：抓取照常，推送才提示
    console.log('\n[3] 程序未连接：抓取不受限，推送才提示');
    await bridge.stop();
    await pop.waitForTimeout(400);
    bridge.lines.length = 0;

    eq('离线时按钮仍是「一键抓取全部」', (await btnState(pop)).text, `一键抓取全部 ${TOTAL} 集`);
    eq('离线时按钮仍可点', (await btnState(pop)).disabled, false);

    await pop.click('#batchStart');
    st = await waitDone(pop);
    log('离线批次结果 =', st && st.summary);
    eq('程序没开也抓完 10 集', st && st.ok, TOTAL);
    eq('一条都没推出去', st && st.pushed, 0);
    eq('10 条都留在待推队列里', st && st.pending, TOTAL);

    await pop.waitForTimeout(1200);
    const off = await pop.evaluate(() => ({
      wakeHidden: document.querySelector('#wakeBar').hidden,
      wakeText: document.querySelector('#wakeText').textContent.trim(),
      status: document.querySelector('#statusText').textContent.trim(),
      toast: document.querySelector('#toast').hidden ? '' : document.querySelector('#toast').textContent,
    }));
    log('提示条 =', JSON.stringify(off.wakeText), '/ 状态 =', JSON.stringify(off.status));
    ok('提示条出现', off.wakeHidden === false, off);
    ok('说的不是「抓取失败」，而是「程序未启动」', /程序未启动/.test(off.wakeText), off.wakeText);
    eq('标题栏同步说「程序未连接」（不能还写着已连接）', off.status, '程序未连接');
    eq('不再用红色 toast 报错', off.toast, '');
    eq('抓完按钮仍可再抓', (await btnState(pop)).disabled, false);
    await pop.screenshot({ path: path.join(OUT, 'popup-offline.png') });

    // 程序起来后点提示条上的按钮：走「唤醒 + 补推」这条路
    // （这里 ping 直接通，所以不会真去触发系统协议；协议那条路由 e2e-real 覆盖）
    await bridge.start();
    await pop.waitForTimeout(300);
    await pop.click('#wakeBtn');
    await pop.waitForTimeout(2500);

    eq('补推后程序收到 10 条', bridge.lines.length, TOTAL);
    const order = bridge.lines
      .map(l => ((l.split('|')[0] || '').match(/第\s*0*(\d+)\s*集/) || [])[1])
      .join(',');
    eq('补推顺序是 1..10', order, Array.from({ length: TOTAL }, (_, i) => i + 1).join(','));
    eq('提示条收起', await pop.evaluate(() => document.querySelector('#wakeBar').hidden), true);
    eq('后台也不再有待推行', (await sw.evaluate(() => batchStatus())).pending, 0);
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
