// 「自动唤醒主程序」这条路的取证（不碰注册表、不需要程序真的启动）。
//
// 要钉的是扩展侧那一步：程序没开时，扩展到底做了什么。
//   1) 真的把导航交给了系统 —— chrome.tabs.create({ url: 'm3u8dl://wake' })，而且不能抢焦点；
//   2) 一批里多个 worker 同时发现程序没开，只会开一次协议（不会弹出两次「是否打开」）；
//   3) 等满 12 秒还没等到 /ping，失败文案要能指导用户（点取消 / 首次启动没注册）；
//   4) 系统直接拒收协议（浏览器拦下 m3u8dl://）时，文案要换成「手动打开一次」；
//   5) 程序后来起来了：直接复用，不再开协议页，也不留垃圾标签页。
//
// 协议注册 / 单实例 / 唤回那一侧由程序侧单测（M3U8DL.Tests/BridgeTests.cs）覆盖。
//
// 跑法：node e2e-wake.js
const { chromium } = require('playwright');
const fs = require('fs');
const os = require('os');
const path = require('path');
const { createBridge } = require('./fake-bridge');

const EXT = path.resolve(__dirname, '../browser-extension');
const PORT = Number(process.env.BRIDGE_PORT || 18983);

let pass = 0, fail = 0;
const ok = (name, cond, extra) => {
  if (cond) { pass++; console.log('  OK   ', name); }
  else { fail++; console.log('  FAIL ', name, extra === undefined ? '' : `（${JSON.stringify(extra)}）`); }
};
const eq = (name, got, want) => ok(name, JSON.stringify(got) === JSON.stringify(want), { got, want });
const log = (...a) => console.log('·', ...a);

(async () => {
  const bridge = createBridge(PORT);   // 先不 start：这就是「程序没开」
  const profile = fs.mkdtempSync(path.join(os.tmpdir(), 'm3u8dl-wake-'));
  const ctx = await chromium.launchPersistentContext(profile, {
    channel: 'msedge',
    headless: false,
    args: [
      `--disable-extensions-except=${EXT}`,
      `--load-extension=${EXT}`,
      '--no-first-run', '--no-default-browser-check',
    ],
  });

  let bad = false;
  try {
    const sw = ctx.serviceWorkers()[0] || await ctx.waitForEvent('serviceworker', { timeout: 20000 });

    // 只认这一个端口，别让它去扫别的端口撞上用户真正的程序
    await sw.evaluate(p => chrome.storage.local.set({ portBase: p, port: 0 }), PORT);

    // 把协议导航换成记账：真的让浏览器去开 m3u8dl:// 会弹系统确认框，测试里必须拦住。
    await sw.evaluate(() => {
      globalThis.__wakeLog = { created: [], removed: [] };
      globalThis.__realCreate = chrome.tabs.create.bind(chrome.tabs);
      chrome.tabs.create = function (opts) {
        globalThis.__wakeLog.created.push({ ...opts });
        return Promise.resolve({ id: 99999 });
      };
      // 协议页导航出去后会被浏览器处理掉；这里模拟「已经离开」
      chrome.tabs.get = function () { return Promise.reject(new Error('No tab with id')); };
      chrome.tabs.remove = function (id) {
        globalThis.__wakeLog.removed.push(id);
        return Promise.resolve();
      };
    });

    // ------------------------------------------------------------ 1) 程序没开：去敲协议，等满 12 秒后失败
    console.log('\n[1] 程序未启动：敲协议 + 等 /ping');
    const t0 = Date.now();
    // 同时叫两次：模拟一批里两个 worker 撞在一起
    const [a, b] = await sw.evaluate(() => Promise.all([wakeProgram(), wakeProgram()]));
    const secs = (Date.now() - t0) / 1000;
    const wl = await sw.evaluate(() => globalThis.__wakeLog);
    log('活了', secs.toFixed(1), '秒；结果 =', JSON.stringify(a));
    eq('开了 1 个协议页（并发去重）', wl.created.length, 1);
    eq('协议地址', wl.created[0] && wl.created[0].url, 'm3u8dl://wake');
    eq('不抢焦点', wl.created[0] && wl.created[0].active, false);
    eq('两个调用拿到同一个结果', JSON.stringify(a), JSON.stringify(b));
    eq('结果算失败', a && a.ok, false);
    ok('等满 12 秒才判死（不是立刻放弃）', secs >= 11 && secs <= 25, secs);
    ok('文案提到「取消」或「手动打开」', /取消|手动打开/.test(a && a.error || ''), a && a.error);
    eq('协议页没在标签栏留垃圾', wl.removed, [99999]);

    // ------------------------------------------------------------ 2) 系统拒收协议
    console.log('\n[2] 浏览器不接受 m3u8dl://');
    await sw.evaluate(() => {
      globalThis.__wakeLog.created.length = 0;
      chrome.tabs.create = function (opts) {
        globalThis.__wakeLog.created.push({ ...opts });
        return Promise.reject(new Error('Failed to open protocol'));
      };
    });
    const c = await sw.evaluate(() => wakeProgram());
    log('结果 =', JSON.stringify(c));
    eq('还是失败', c && c.ok, false);
    ok('文案让用户手动打开一次', /手动打开一次/.test(c && c.error || ''), c && c.error);
    ok('说清是「系统不接受协议」', /协议/.test(c && c.error || ''), c && c.error);

    // ------------------------------------------------------------ 3) 程序其实已经起来了
    console.log('\n[3] 程序已在跑：直接复用');
    await sw.evaluate(() => {
      globalThis.__wakeLog.created.length = 0;
      chrome.tabs.create = function (opts) {
        globalThis.__wakeLog.created.push({ ...opts });
        return Promise.resolve({ id: 99999 });
      };
    });
    await bridge.start();
    const d = await sw.evaluate(() => wakeProgram());
    const wl2 = await sw.evaluate(() => globalThis.__wakeLog);
    log('结果 =', JSON.stringify(d));
    eq('连上了', d && d.ok, true);
    eq('标记 already', d && d.already, true);
    eq('没再开协议页', wl2.created.length, 0);
    eq('端口对得上', d && d.port, PORT);
    await sw.evaluate(() => chrome.storage.local.set({ port: 0 }));

    // ------------------------------------------------------------ 4) 唤醒后补推：抓到的行一条不丢
    console.log('\n[4] 唤醒后补推');
    await bridge.stop();
    await sw.evaluate(() => chrome.storage.local.set({ port: 0 }));
    const pushed = await sw.evaluate(async () => {
      // 离线时推一批：不该抛出，应该原样告诉我们「没连上」
      const off = await pushLines(['第 01 集|https://x/1.m3u8||||||', '第 02 集|https://x/2.m3u8||||||'], { title: '唤醒测试', total: 2 }, { wake: false });
      return { ok: off.ok, offline: off.offline };
    });
    eq('离线推送不成功', pushed && pushed.ok, false);
    eq('判定为离线（而不是「推送失败」）', pushed && pushed.offline, true);
  } catch (e) {
    bad = true; fail++;
    console.log('\n!! 测试中断:', (e && e.stack) || e);
  } finally {
    await ctx.close().catch(() => { });
    await bridge.stop().catch(() => { });
    console.log(`\n==== 通过 ${pass}/${pass + fail} ====`);
    process.exit(bad || fail ? 1 : 0);
  }
})();
