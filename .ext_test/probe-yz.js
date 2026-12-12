// 柚子短剧（yzdju.cc）凭证探针：
// 真浏览器里打开播放页 → 页面上下文 POST /api/playback/{vid}?mode=mse&startup=1
// → 打印返回 JSON / Set-Cookie / 再试 contentUrl 与返回的 url 是否 200。
const { chromium } = require('playwright');

const PAGE = process.argv[2] || 'https://yzdju.cc/dramas/zhang-ruonan-and-her-sisters/season-1/episode-13/';

(async () => {
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  const ctx = await browser.newContext();
  const page = await ctx.newPage();
  const nets = [];
  page.on('response', async (r) => {
    const u = r.url();
    if (/m3u8|playback/.test(u)) nets.push({ status: r.status(), url: u, ct: r.headers()['content-type'] || '' });
  });
  await page.goto(PAGE, { waitUntil: 'domcontentloaded', timeout: 60000 });
  await page.waitForTimeout(1500);

  const info = await page.evaluate(() => {
    const p = document.querySelector('#player[data-video][data-version]');
    const ld = [...document.querySelectorAll('script[type="application/ld+json"]')]
      .map(s => { try { return JSON.parse(s.textContent); } catch { return null; } }).filter(Boolean);
    const cu = [];
    for (const o of ld) {
      const arr = Array.isArray(o) ? o : [o];
      for (const x of arr) if (x && x.contentUrl) cu.push(x.contentUrl);
    }
    return {
      vid: p && p.getAttribute('data-video'),
      ver: p && p.getAttribute('data-version'),
      price: p && p.getAttribute('data-price'),
      contentUrl: cu,
      cookie: document.cookie,
    };
  });
  console.log('页面信息:', JSON.stringify(info, null, 2));

  // 模拟播放器取凭证
  const pb = await page.evaluate(async (vid) => {
    const r = await fetch(`/api/playback/${vid}?mode=mse&startup=1`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: '{}',
      credentials: 'same-origin',
    });
    const text = await r.text();
    return { status: r.status, text, cookieNow: document.cookie };
  }, info.vid);
  console.log('playback POST:', pb.status);
  console.log(pb.text.slice(0, 3000));
  console.log('cookie after:', pb.cookieNow);

  const cookies = await ctx.cookies();
  console.log('浏览器 Cookie:', cookies.map(c => `${c.domain} ${c.name}=${c.value.slice(0, 20)}...`).join('\n  '));

  let token = null;
  try { token = JSON.parse(pb.text); } catch {}
  const url = token && (token.url || (token.token && token.token.url) || (token.stream && token.stream.url));
  console.log('token.url:', url);

  for (const u of [info.contentUrl[0], url].filter(Boolean)) {
    const res = await ctx.request.get(u, {
      headers: { Referer: PAGE, Origin: 'https://yzdju.cc' },
      timeout: 30000,
    }).catch(e => ({ status: () => 'ERR ' + e.message, text: async () => '' }));
    console.log(`GET ${u.slice(0, 110)} → ${res.status()} ${(await res.text().catch(() => '')).slice(0, 120).replace(/\n/g, ' ')}`);
  }

  // 播放一下，看真实 m3u8 请求
  try {
    await page.click('#player-start', { timeout: 3000 });
    await page.waitForTimeout(6000);
  } catch {}
  console.log('网络中的 m3u8 / playback:');
  for (const n of nets) console.log(' ', n.status, n.url.slice(0, 150));

  await browser.close();
})().catch(e => { console.error('FATAL', e); process.exit(1); });
