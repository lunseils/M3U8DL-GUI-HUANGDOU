// 2048 脚本「清单直取」真站调试：验证点「开始爬取」后不再逐集等 pre-roll 广告。
// 跑法：node debug-2048-playlist.js
const { chromium } = require('playwright');
const fs = require('fs');
const path = require('path');

const URL = process.env.URL || 'https://2048ai.vip/media/short-dramas/36/episodes/1';
const SCRIPT = path.resolve(__dirname, '../browser-extension/config/2048短剧.js');
const source = fs.readFileSync(SCRIPT, 'utf8');

(async () => {
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  const ctx = await browser.newContext({ viewport: { width: 1280, height: 900 } });
  const page = await ctx.newPage();
  page.on('pageerror', e => console.log('[pageerror]', String(e.message).slice(0, 200)));
  page.on('console', m => {
    const t = m.text();
    if (t.startsWith('[2048ai]')) console.log('[script]', t.slice(0, 220));
  });

  await page.addInitScript({ content: `
    window.GM_getValue = function (k, d) { try { const v = localStorage.getItem('gm:' + k); return v == null ? d : JSON.parse(v); } catch (e) { return d; } };
    window.GM_setValue = function (k, v) { try { localStorage.setItem('gm:' + k, JSON.stringify(v)); } catch (e) {} };
    window.GM_registerMenuCommand = function () {};
    window.GM_info = { scriptHandler: 'debug', version: '0' };
    window.GM_xmlhttpRequest = function (o) {
      fetch(o.url, { method: o.method || 'GET' })
        .then(r => r.text().then(t => ({ status: r.status, responseText: t })))
        .then(r => typeof o.onload === 'function' && o.onload(r))
        .catch(e => typeof o.onerror === 'function' && o.onerror(e));
    };
    ${source}
  ` });

  await page.goto(URL, { waitUntil: 'domcontentloaded', timeout: 45000 });
  await page.waitForTimeout(4000);

  const before = await page.evaluate(() => ({
    panel: !!document.querySelector('#duanju-panel'),
    start: !!document.querySelector('#duanju-start'),
    eps: document.querySelectorAll('[data-testid^="episode-"]').length,
    status: (document.querySelector('#duanju-summary') || {}).textContent || '',
  }));
  console.log('页面状态:', JSON.stringify(before));

  if (!before.start) { console.log('FAIL 面板没画出来'); await browser.close(); process.exitCode = 1; return; }

  let perEpWait = 0;
  page.on('console', m => { if (/\[2048ai\] (?:⏳|✅ 第|⚠️ 第)/.test(m.text())) perEpWait++; });

  const t0 = Date.now();
  await page.click('#duanju-start');
  // 清单直取只发一次接口请求，正常 2 秒内完成；留 12 秒上限给慢网
  for (let i = 0; i < 24; i++) {
    await page.waitForTimeout(500);
    const s = await page.evaluate(() => (document.querySelector('#duanju-summary') || {}).textContent || '');
    if (/清单直取完成|集抓到/.test(s)) break;
  }
  const elapsed = ((Date.now() - t0) / 1000).toFixed(1);

  const after = await page.evaluate(() => ({
    status: (document.querySelector('#duanju-summary') || {}).textContent || '',
    rows: document.querySelectorAll('#duanju-list .duanju-video-row[data-video-url]').length,
    urls: Array.from(document.querySelectorAll('#duanju-list .duanju-video-row[data-video-url]'))
      .map(e => e.getAttribute('data-video-url')),
  }));
  console.log(`耗时 ${elapsed}s`);
  console.log('结果:', JSON.stringify(after, null, 1));

  const allAbsolute = after.urls.every(u => /^https?:\/\//i.test(u));
  const ok = /集抓到/.test(after.status) && after.rows > 0 && Number(elapsed) < 12 &&
             perEpWait === 0 && allAbsolute;
  console.log(`逐集等待日志条数: ${perEpWait} | 全部为绝对地址: ${allAbsolute}`);
  console.log('最后一条:', after.urls[after.urls.length - 1]);
  console.log(ok ? 'PASS 清单直取生效，未逐集等广告' : 'FAIL 未走清单直取');
  await browser.close();
  if (!ok) process.exitCode = 1;
})();
