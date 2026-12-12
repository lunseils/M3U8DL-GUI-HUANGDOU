// 验证：eden_play_* 凭证 Cookie 是否能解开 /media/.../master.m3u8 的 403。
const { chromium } = require('playwright');

const PAGE = process.argv[2] || 'https://yzdju.cc/dramas/zhang-ruonan-and-her-sisters/season-1/episode-13/';

(async () => {
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  const ctx = await browser.newContext();
  const page = await ctx.newPage();
  await page.goto(PAGE, { waitUntil: 'domcontentloaded', timeout: 60000 });
  await page.waitForTimeout(1200);
  const vid = await page.evaluate(() => document.querySelector('#player[data-video]').getAttribute('data-video'));

  const before = await ctx.cookies();
  console.log('播放前 eden_play 凭证:', before.filter(c => c.name.startsWith('eden_play')).length);

  await page.evaluate(async (v) => {
    await fetch(`/api/playback/${v}?mode=mse&startup=1`, {
      method: 'POST', headers: { 'Content-Type': 'application/json' }, body: '{}', credentials: 'same-origin',
    });
  }, vid);

  const all = await ctx.cookies();
  const play = all.filter(c => c.name.startsWith('eden_play'));
  console.log('播放后 eden 凭证:');
  for (const c of play) console.log(`  ${c.domain}${c.path} ${c.name} httpOnly=${c.httpOnly} expires=${new Date(c.expires * 1000).toISOString()} len=${c.value.length}`);

  const cookieHeader = play.filter(c => c.name.includes(vid)).map(c => `${c.name}=${c.value}`).join('; ');
  const url = `https://yzdju.cc/media/${vid}/${(await page.evaluate(() => document.querySelector('#player[data-version]').getAttribute('data-version')))}/master.m3u8`;

  for (const [label, ck] of [['无凭证', ''], ['带 eden_play', cookieHeader]]) {
    const res = await ctx.request.get(url, { headers: { Referer: PAGE, Cookie: ck }, timeout: 30000 })
      .catch(e => ({ status: () => 'ERR ' + e.message, text: async () => '' }));
    const body = await res.text().catch(() => '');
    console.log(`${label} → ${res.status()} ${body.slice(0, 80).replace(/\n/g, ' | ')}`);
  }

  // 只带 eden_play 的 name 部分（不带值）对照，确认不是"随便带个 cookie 就行"
  const junk = play.filter(c => c.name.includes(vid)).map(c => `${c.name}=x`).join('; ');
  const r3 = await ctx.request.get(url, { headers: { Referer: PAGE, Cookie: junk }, timeout: 30000 }).catch(e => null);
  console.log('假值 →', r3 ? r3.status() : 'ERR');

  await browser.close();
})().catch(e => { console.error('FATAL', e); process.exit(1); });
