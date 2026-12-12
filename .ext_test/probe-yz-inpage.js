const { chromium } = require('playwright');
const PAGE = 'https://yzdju.cc/dramas/zhang-ruonan-and-her-sisters/season-1/episode-13/';
(async () => {
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  const ctx = await browser.newContext();
  const page = await ctx.newPage();
  await page.goto(PAGE, { waitUntil: 'domcontentloaded', timeout: 90000 });
  await page.waitForTimeout(1500);
  const vid = await page.evaluate(() => document.querySelector('#player[data-video]').getAttribute('data-video'));
  const r = await page.evaluate(async (v) => {
    const p = await fetch(`/api/playback/${v}?mode=mse&startup=1`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: '{}', credentials: 'same-origin' });
    const j = await p.json();
    const ver = document.querySelector('#player[data-version]').getAttribute('data-version');
    const base = `/media/${v}/${ver}/`;
    const out = { pbStatus: p.status, keys: Object.keys(j), startupUrls: (j.startup || []).map(s => s.url) };
    out.gets = [];
    for (const path of ['master.m3u8', '1280/playlist.m3u8', '1280/seg00000.m4s']) {
      const g = await fetch(base + path, { credentials: 'same-origin' });
      out.gets.push({ path, status: g.status, body: (await g.text()).slice(0, 90).replace(/\n/g, ' ') });
    }
    return out;
  }, vid);
  console.log(JSON.stringify(r, null, 2));
  await browser.close();
})().catch(e => { console.error('FATAL', e.message); process.exit(1); });
