// 批量抓取的端到端验证（Playwright + 本地假站点 + 假程序端，不碰用户真实任务队列）：
//   · 顺序：某集慢/失败不能让后面的集乱序进程序
//   · 失败不阻塞：单集抓不到只算它自己，其余照抓
//   · 只重抓失败集：补完后能把缺的集补齐
//   · 判重：同一集被站点指到别的集的流时，只推一条
//   · 两条抓取路线都要能跑通：静态 payload 优先 / 关掉后走标签页嗅探
//
// 用法：
//   node e2e-broken.js                   第 3、6 集不出流（静态路线）
//   BROKEN= node e2e-broken.js           全部正常，当常规回归
//   PAYLOAD=none node e2e-broken.js      不输出内嵌 payload，逼走标签页嗅探
//   SAME=5:4 BROKEN= node e2e-broken.js  第 5 集拿到第 4 集的流，验证判重
const { chromium } = require('playwright');
const { spawn } = require('child_process');
const fs = require('fs');
const os = require('os');
const path = require('path');
const { createBridge } = require('./fake-bridge');

const EXT = path.resolve(__dirname, '..', 'browser-extension');
const OUT = path.join(__dirname, 'e2e');
const SITE_PORT = 18082;
const BRIDGE_PORT = 18933;
const TOTAL = 8;

const BROKEN = String(process.env.BROKEN == null ? '3,6' : process.env.BROKEN)
  .split(',').filter(Boolean).map(Number);
const SAME = new Map(String(process.env.SAME || '').split(',').filter(Boolean)
  .map(s => s.split(':').map(Number)).filter(p => p.length === 2));
const PAYLOAD = String(process.env.PAYLOAD || '') !== 'none';
const SITE = `http://127.0.0.1:${SITE_PORT}`;

function log(...a) { console.log(...a); }
const sleep = ms => new Promise(r => setTimeout(r, ms));

function startSite() {
  return new Promise((resolve, reject) => {
    const p = spawn(process.execPath, [path.join(__dirname, 'fake-site.js')], {
      env: {
        ...process.env,
        PORT: String(SITE_PORT),
        TOTAL: String(TOTAL),
        BROKEN: BROKEN.join(','),
        SAME: [...SAME.entries()].map(([a, b]) => `${a}:${b}`).join(','),
        PAYLOAD: PAYLOAD ? '' : 'none',
      },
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
  // 名字形如「演示短剧 第03集」；取最后一处「第N集」，避免被页面标题里的「第1集」骗到
  const hits = [...String(line).split('|')[0].matchAll(/第(\d+)集/g)];
  return hits.length ? Number(hits[hits.length - 1][1]) : 0;
};

(async () => {
  fs.mkdirSync(OUT, { recursive: true });
  const site = await startSite();
  const bridge = createBridge(BRIDGE_PORT);
  const port = await bridge.start();

  const wantEps = [];
  for (let e = 1; e <= TOTAL; e++) if (!BROKEN.includes(e) && !SAME.has(e)) wantEps.push(e);
  log(`假站点 ${SITE} · ${TOTAL} 集${BROKEN.length ? ` · 第 ${BROKEN.join('、')} 集不出流` : ''}` +
      `${SAME.size ? ` · 第 ${[...SAME.keys()].join('、')} 集指向别的集` : ''}` +
      ` · 路线=${PAYLOAD ? '静态优先' : '标签页嗅探'} · 假程序端 ${port}`);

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
    ],
  });

  let failed = false;
  try {
    let sw = ctx.serviceWorkers()[0];
    if (!sw) sw = await ctx.waitForEvent('serviceworker', { timeout: 20000 });
    const extId = new URL(sw.url()).host;
    log('扩展 id =', extId);

    // 让插件认准假程序端，别去 18923 摸真程序
    await sw.evaluate(p => chrome.storage.local.set({ portBase: p, port: p }), port);

    const page = await ctx.newPage();
    await page.goto(`${SITE}/play/demo/1`, { waitUntil: 'domcontentloaded' });
    await page.waitForTimeout(800);

    const tabs = await sw.evaluate(() => chrome.tabs.query({}).then(ts => ts.map(t => ({ id: t.id, url: t.url }))));
    const siteTab = tabs.find(t => t.url && t.url.includes('/play/demo/'));
    if (!siteTab) throw new Error('没找到假站点标签页');

    const plan = await sw.evaluate(id => scanTab(id), siteTab.id);
    log('选集识别 =', JSON.stringify({ ok: plan.ok, total: plan.total, template: plan.template, source: plan.source }));
    if (!plan.ok) throw new Error('选集识别失败：' + (plan.note || plan.error));

    const started = await sw.evaluate(cfg => startBatch(cfg), {
      title: plan.title || '演示短剧',
      template: plan.template,
      from: 1,
      to: plan.total,
      conc: 2,
      static: PAYLOAD,
    });
    log('启动 =', JSON.stringify(started));
    if (!started.ok) throw new Error('启动失败：' + started.error);

    let st = null;
    const t0 = Date.now();
    while (Date.now() - t0 < 180000) {
      st = await sw.evaluate(() => batchStatus());
      process.stdout.write(`\r  ${st.done}/${st.total} 成功 ${st.ok} 失败 ${st.fail} 判重 ${st.dupes} 已推 ${st.pushed}   `);
      if (!st.running) break;
      await sleep(600);
    }
    log('\nbatchStatus =', JSON.stringify({
      total: st.total, ok: st.ok, fail: st.fail, dupes: st.dupes,
      pushed: st.pushed, viaStatic: st.viaStatic, viaTab: st.viaTab,
      failEps: st.failEps, summary: st.summary,
    }, null, 2));

    await sleep(600);
    const dump = await (await fetch(`http://127.0.0.1:${port}/__dump`)).json();
    const eps = dump.lines.map(epOf);
    log('程序端收到的集号 =', JSON.stringify(eps), '· 批次数 =', JSON.stringify(dump.posts));

    // 弹窗结束态截图（顺带看失败提示/判重标记）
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
    await pop.waitForTimeout(2200);
    await pop.screenshot({ path: path.join(OUT, 'popup-partial-fail.png') });
    log('已截图 popup-partial-fail.png');

    const checks = [];
    const eq = (name, got, want) => checks.push({ name, got, want, ok: JSON.stringify(got) === JSON.stringify(want) });

    eq('成功集数', st.ok, wantEps.length);
    eq('失败集数', st.fail, BROKEN.length);
    eq('判重集数', st.dupes, SAME.size);
    eq('已推送条数', st.pushed, wantEps.length);
    eq('跑满集数', st.done, TOTAL);
    eq('程序端行数', dump.lines.length, wantEps.length);
    eq('推送集号顺序', eps, wantEps);
    eq('失败集号', (st.failEps || []).slice().sort((a, b) => a - b), [...BROKEN].sort((a, b) => a - b));
    eq('每行 7 字段', [...new Set(dump.lines.map(l => l.split('|').length))], [7]);
    // 两条路线分别验证：静态优先时不该开标签页去嗅探，反之亦然。
    // 注意统计口径是「抓到流的集数」，判重掉的也在里面（抓到了才知道重复）。
    const crawled = TOTAL - BROKEN.length;
    eq('抓取来源分布', [st.viaStatic, st.viaTab], PAYLOAD ? [crawled, 0] : [0, crawled]);

    // ---- 重抓失败的集：站点「治好」后点弹窗上的按钮（判重场景另测，不混在一起）----
    if (BROKEN.length && !SAME.size) {
      log('\n重抓阶段：把第 ' + BROKEN.join('、') + ' 集修好，点弹窗上的「重抓这 ' + BROKEN.length + ' 集」…');
      await fetch(`${SITE}/__fix`);

      const retryBtn = pop.locator('#batchRetry');
      eq('重抓按钮文案', ((await retryBtn.textContent()) || '').trim(), `重抓这 ${BROKEN.length} 集`);
      eq('重开弹窗后区间',
        await pop.evaluate(() => [document.querySelector('#epFrom').value, document.querySelector('#epTo').value]),
        ['1', String(TOTAL)]);
      eq('重开弹窗后仍可整批重抓',
        await pop.evaluate(() => [!document.querySelector('#batchStart').disabled,
          document.querySelector('#batchStart').textContent.trim()]),
        [true, `一键抓取全部 ${TOTAL} 集`]);
      await retryBtn.click();

      let st2 = null;
      const t2 = Date.now();
      while (Date.now() - t2 < 15000) {
        st2 = await sw.evaluate(() => batchStatus());
        if (st2.total === BROKEN.length) break;
        await sleep(200);
      }
      if (st2.total !== BROKEN.length) {
        const t = await pop.evaluate(() => {
          const el = document.querySelector('#toast');
          return el && !el.hidden ? el.textContent : '';
        });
        log('重抓没接手，弹窗提示 =', JSON.stringify(t));
      }
      while (Date.now() - t2 < 120000) {
        st2 = await sw.evaluate(() => batchStatus());
        process.stdout.write(`\r  重抓 ${st2.done}/${st2.total} 成功 ${st2.ok} 失败 ${st2.fail} 已推 ${st2.pushed}   `);
        if (!st2.running) break;
        await sleep(600);
      }
      log('\n重抓 batchStatus =', JSON.stringify({
        total: st2.total, ok: st2.ok, fail: st2.fail, pushed: st2.pushed, viaStatic: st2.viaStatic,
      }));

      await sleep(600);
      const dump2 = await (await fetch(`http://127.0.0.1:${port}/__dump`)).json();
      const eps2 = dump2.lines.map(epOf);
      log('程序端累计集号 =', JSON.stringify(eps2));
      await pop.waitForTimeout(1200);
      await pop.screenshot({ path: path.join(OUT, 'popup-retry-done.png') });
      log('已截图 popup-retry-done.png');

      eq('重抓成功集数', st2.ok, BROKEN.length);
      eq('重抓失败集数', st2.fail, 0);
      eq('重抓只抓这几集', st2.total, BROKEN.length);
      eq('重抓后失败清单清空', st2.failEps || [], []);
      eq('程序端累计行数', dump2.lines.length, TOTAL);
      eq('补上的集号', eps2.slice(wantEps.length), BROKEN);
      eq('全剧集号齐全', [...eps2].sort((a, b) => a - b), Array.from({ length: TOTAL }, (_, i) => i + 1));
    } else {
      eq('无失败时不该有重抓按钮', await pop.evaluate(() => document.querySelector('#batchRetry').hidden), true);
    }
    await pop.close();

    log('');
    for (const c of checks) {
      log(`${c.ok ? '  OK  ' : '  FAIL'} ${c.name}: ${JSON.stringify(c.got)}${c.ok ? '' : ' ≠ ' + JSON.stringify(c.want)}`);
    }
    failed = checks.some(c => !c.ok);
    log(failed ? '\n==== 没通过 ====' : `\n==== 通过（${PAYLOAD ? '静态路线' : '标签页路线'}）====`);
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
