const { chromium } = require('playwright');
const PAGE = 'https://yzdju.cc/dramas/zhang-ruonan-and-her-sisters/season-1/episode-13/';
(async () => {
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  const ctx = await browser.newContext();
  const page = await ctx.newPage();
  await page.goto(PAGE, { waitUntil: 'domcontentloaded', timeout: 90000 });
  await page.waitForTimeout(1200);
  const vid = await page.evaluate(() => document.querySelector('#player[data-video]').getAttribute('data-video'));
  await page.evaluate(async (v) => {
    await fetch(`/api/playback/${v}?mode=mse&startup=1`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: '{}', credentials: 'same-origin' });
  }, vid);
  const all = (await ctx.cookies()).filter(c => c.domain.endsWith('yzdju.cc'));
  console.log('全部同站 Cookie:');
  for (const c of all) console.log(` ${c.name} len=${c.value.length} path=${c.path} httpOnly=${c.httpOnly}`);

  const mk = (pred) => all.filter(pred).map(c => `${c.name}=${c.value}`).join('; ');
  const url = `https://yzdju.cc/media/${vid}/${await page.evaluate(() => document.querySelector('#player[data-version]').getAttribute('data-version'))}/master.m3u8`;
  const cases = [
    ['全部同站', mk(() => true)],
    ['eden_play+free', mk(c => c.name.startsWith('eden_play') || c.name.startsWith('eden_free_play'))],
    ['free only', mk(c => c.name.startsWith('eden_free_play'))],
    ['play only', mk(c => c.name.startsWith('eden_play'))],
    ['账号+play+free', mk(c => /eden_(play|free_play|account)/.test(c.name))],
  ];
  for (const [label, ck] of cases) {
    const res = await ctx.request.get(url, { headers: { Referer: PAGE, Cookie: ck }, timeout: 30000 }).catch(e => null);
    console.log(label, '→', res ? res.status() : 'ERR', res ? (await res.text()).slice(0, 60).replace(/\n/g, ' ') : '');
  }
  // 输出可复用 header 供 curl 复测
  require('fs').writeFileSync(__dirname + '/_yz_cookie.txt', mk(() => true));
  require('fs').writeFileSync(__dirname + '/_yz_url.txt', url);
  await browser.close();
})().catch(e => { console.error('FATAL', e.message); process.exit(1); });
