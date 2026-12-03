// 真机验证：加载扩展 → 打开假播放页 → 走后台的 scan / batchStart → 查程序里的任务
const { chromium } = require('playwright');
const fs = require('fs');
const os = require('os');
const path = require('path');

const EXT = path.resolve(__dirname, '..', 'browser-extension');
const SITE = process.env.SITE || 'http://127.0.0.1:18080';
const OUT = path.join(__dirname, 'e2e');

function log(...a) { console.log(...a); }

(async () => {
  fs.mkdirSync(OUT, { recursive: true });
  const profile = fs.mkdtempSync(path.join(os.tmpdir(), 'm3u8dl-ext-'));

  const ctx = await chromium.launchPersistentContext(profile, {
    channel: 'msedge',
    headless: false,
    viewport: { width: 1200, height: 800 },
    args: [
      `--disable-extensions-except=${EXT}`,
      `--load-extension=${EXT}`,
      '--no-first-run',
      '--no-default-browser-check',
      '--autoplay-policy=no-user-gesture-required',
    ],
  });

  let sw = ctx.serviceWorkers()[0];
  if (!sw) sw = await ctx.waitForEvent('serviceworker', { timeout: 20000 });
  const extId = new URL(sw.url()).host;
  log('扩展已加载，id =', extId);

  // ---- 后台是否认识这个页面 ----
  const page = await ctx.newPage();
  await page.goto(`${SITE}/play/demo/1`, { waitUntil: 'domcontentloaded' });
  await page.waitForTimeout(1200);

  const tabs = await sw.evaluate(() => chrome.tabs.query({}).then(ts =>
    ts.map(t => ({ id: t.id, url: t.url }))));
  const siteTab = tabs.find(t => t.url && t.url.includes('/play/demo/'));
  log('页面标签页 =', JSON.stringify(siteTab));
  if (!siteTab) throw new Error('没找到假站点标签页');

  const plan = await sw.evaluate(id => scanTab(id), siteTab.id);
  log('scan 结果 =', JSON.stringify(plan, null, 2));
  if (!plan.ok) throw new Error('选集识别失败：' + (plan.note || plan.error));

  // popup 截图：在普通标签页里打开 popup.html 时 activeTab 是它自己，
  // 用 addInitScript 把 tabs.query 改成「指向假站点页」，其余 API 照旧透传。
  async function shoot(name) {
    const pop = await ctx.newPage();
    await pop.setViewportSize({ width: 392, height: 520 });
    await pop.addInitScript(info => {
      const orig = chrome.tabs.query.bind(chrome.tabs);
      chrome.tabs.query = function (q) {
        if (q && q.active && q.currentWindow) return Promise.resolve([info]);
        return orig(q);
      };
    }, { id: siteTab.id, url: siteTab.url, title: '演示短剧 第1集 - 在线观看 - 假站点', windowId: 1, active: true });
    await pop.goto(`chrome-extension://${extId}/popup.html`);
    await pop.waitForTimeout(1800);
    await pop.screenshot({ path: path.join(OUT, name) });
    log('已截图', name);
    await pop.close();
  }

  await shoot('popup-idle.png');

  // ---- 启动批量 ----
  const started = await sw.evaluate(cfg => startBatch(cfg), {
    title: plan.title || '演示短剧',
    template: plan.template,
    from: 1,
    to: plan.total,
    conc: 2,
  });
  log('batchStart =', JSON.stringify(started));
  if (!started.ok) throw new Error('启动失败：' + started.error);

  // ---- 等结束 ----
  let shotRunning = false;
  const t0 = Date.now();
  let st = null;
  while (Date.now() - t0 < 120000) {
    st = await sw.evaluate(() => batchStatus());
    process.stdout.write(`\r  ${st.done}/${st.total} 成功 ${st.ok} 失败 ${st.fail} 已推 ${st.pushed}`);
    if (st.running && st.done >= 2 && !shotRunning) {
      shotRunning = true;
      await shoot('popup-running.png');
    }
    if (!st.running) break;
    await new Promise(r => setTimeout(r, 700));
  }
  log('\nbatchStatus =', JSON.stringify(st, null, 2));
  await shoot('popup-done.png');

  // ---- 再抓一遍：程序侧应全部判重（added 0 / skipped N），不该堆出重复任务 ----
  log('\n第二轮（验证去重）…');
  const again = await sw.evaluate(cfg => startBatch(cfg), {
    title: plan.title || '演示短剧',
    template: plan.template,
    from: 1,
    to: plan.total,
    conc: 2,
  });
  if (!again.ok) throw new Error('第二轮启动失败：' + again.error);
  let st2 = null;
  const t1 = Date.now();
  while (Date.now() - t1 < 120000) {
    st2 = await sw.evaluate(() => batchStatus());
    if (!st2.running) break;
    await new Promise(r => setTimeout(r, 700));
  }
  log('第二轮 =', JSON.stringify({ ok: st2.ok, fail: st2.fail, pushed: st2.pushed, skipped: st2.skipped }));

  await ctx.close();
  fs.rmSync(profile, { recursive: true, force: true });

  const pass = st && st.ok === plan.total && st.fail === 0 && st.pushed === plan.total
    && st2 && st2.pushed === 0 && st2.skipped === plan.total;
  log(pass ? '\n==== 批量抓取通过 ====' : '\n==== 有事没通过 ====');
  process.exit(pass ? 0 : 1);
})().catch(e => {
  console.error('FAILED:', e && e.stack || e);
  process.exit(1);
});
