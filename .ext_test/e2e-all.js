// 通用真站取链探针：node e2e-all.js <脚本文件名> <剧集页URL> [抓取超时ms]
// 输出 JSON：{ url, rows:[{name,url,referer,headers}], status, summary }
// 只验证「脚本实际交出的地址」，不连本机程序。
const { chromium } = require('playwright');
const fs = require('fs');
const path = require('path');

const SCRIPT = process.argv[2];
const PAGE = process.argv[3];
const TIMEOUT = Number(process.argv[4] || 120000);
const SHIM = fs.readFileSync(path.join(__dirname, '../browser-extension/gm-shim.js'), 'utf8');
const SRC = fs.readFileSync(path.join(__dirname, '../browser-extension/config', SCRIPT), 'utf8');
const NOAD = process.argv[5] === 'noad';
const NOAD_SRC = NOAD ? fs.readFileSync(path.join(__dirname, '../userscripts/短剧站去广告.user.js'), 'utf8') : '';

(async () => {
  // 黄瓜短剧：本机 DNS 把域名劫持到 198.18.0.19，且 HTTP/2 握手会被 CF 断。
  // 实测 http1.1 + 真实 IP + 桌面 UA 能拿到 200，这里给浏览器同样的条件。
  const HG = /hgaihub\.com/.test(PAGE);
  const browser = await chromium.launch({
    channel: 'msedge', headless: true,
    args: HG ? ['--host-resolver-rules=MAP hgaihub.com 3.173.219.34, MAP www.hgaihub.com 3.173.219.34', '--disable-http2'] : [],
  });
  const ctx = await browser.newContext({
    ignoreHTTPSErrors: true,
    userAgent: HG ? 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/158.0.0.0 Safari/537.36 Edg/158.0.0.0' : undefined,
  });
  const page = await ctx.newPage();
  const errs = [];
  page.on('pageerror', e => errs.push(String(e.message).slice(0, 120)));

  await page.goto(PAGE, { waitUntil: 'domcontentloaded', timeout: 90000 });
  await page.waitForTimeout(4000);
  // 站点 CSP 会拦 addScriptTag（柚子就是），page.evaluate 走 DevTools 通道不受 CSP 约束
  if (NOAD) await page.evaluate(NOAD_SRC).catch(e => errs.push('去广告注入失败:' + e.message.slice(0, 80)));
  await page.evaluate(SHIM).catch(() => {});
  await page.evaluate(SRC).catch(e => errs.push('注入失败:' + e.message.slice(0, 100)));
  await page.waitForTimeout(800);

  const hasStart = await page.locator('#duanju-start').count();
  if (!hasStart) {
    console.log(JSON.stringify({ url: PAGE, status: 'NO_PANEL', errs, body: (await page.locator('body').innerText()).slice(0, 200) }));
    await browser.close();
    return;
  }

  await page.click('#duanju-start').catch(e => errs.push('点击失败:' + e.message.slice(0, 80)));
  try {
    await page.waitForFunction(
      () => document.querySelectorAll('.duanju-video-row').length > 0 &&
            !document.getElementById('duanju-start').disabled,
      null, { timeout: TIMEOUT }
    );
  } catch { /* 超时也读已有行 */ }

  const rows = await page.evaluate(() => [...document.querySelectorAll('.duanju-video-row')].slice(0, 3).map(r => ({
    name: r.getAttribute('data-video-name') || '',
    url: r.getAttribute('data-video-url') || '',
    referer: r.getAttribute('data-video-referer') || '',
    req: r.getAttribute('data-video-request') || '',
  })));
  const summary = await page.evaluate(() => (document.getElementById('duanju-summary') || {}).textContent || '');

  // 取回的链接必须真的能下载：用浏览器上下文的 Cookie + 该集 Referer 请求第一条，
  // 校验状态码与 HLS 正文。只看「面板有行」不够 —— 合成地址/过期签名也会画出行。
  const check = [];
  for (const row of rows.slice(0, 2)) {
    if (!/^https?:\/\//i.test(row.url)) { check.push({ status: 'BAD_URL', url: row.url }); continue; }
    try {
      const cookies = (await ctx.cookies()).filter(c => new URL(row.url).hostname.endsWith(c.domain.replace(/^\./, '')))
        .map(c => `${c.name}=${c.value}`).join('; ');
      const res = await ctx.request.get(row.url, {
        headers: { Referer: row.referer || PAGE, Cookie: cookies }, timeout: 30000,
      });
      const body = (await res.text()).slice(0, 80).replace(/\s+/g, ' ');
      check.push({ status: res.status(), hls: body.startsWith('#EXTM3U'), body: body.slice(0, 60) });
    } catch (e) { check.push({ status: 'ERR', error: String(e.message).slice(0, 100) }); }
  }
  console.log(JSON.stringify({ url: PAGE, noad: NOAD, status: rows.length ? 'OK' : 'EMPTY', rows, check, summary: summary.slice(0, 200), errs }));
  await browser.close();
})().catch(e => {
  console.log(JSON.stringify({ url: PAGE, status: 'FATAL', error: String(e.message).slice(0, 300) }));
  process.exit(0);
});
