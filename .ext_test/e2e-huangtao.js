// 黄桃短剧（aihuangdou.com）脚本 e2e：
//   1) 详情页 /drama/{id}/ 与播放页 /video/{id}/{ep}/ 都能解析出剧名与总集数
//   2) 点「开始」后逐集直读播放接口，8 集全部拿到带 auth_key 的 m3u8
//   3) 每行的 referer 指向该集播放页（不是统一回落到详情页）
//   依赖真站网络；脚本以页面注入方式运行（与插件注入等价，只是少了 GM 垫片）。
const { chromium } = require('playwright');
const fs = require('fs');
const path = require('path');

const SRC = fs.readFileSync(path.join(__dirname, '../browser-extension/config/黄桃短剧.js'), 'utf8');
const DRAMA = 'https://aihuangdou.com/drama/37962/';
const VIDEO = 'https://aihuangdou.com/video/37962/3/';

let pass = 0, fail = 0;
function check(name, ok, extra) {
  if (ok) { pass++; console.log('  ✓ ' + name); }
  else { fail++; console.log('  ✗ ' + name + (extra ? ' — ' + extra : '')); }
}

async function crawl(page, url) {
  await page.goto(url, { waitUntil: 'domcontentloaded', timeout: 60000 });
  await page.waitForTimeout(1200);
  await page.evaluate(SRC);
  await page.waitForTimeout(400);
  const ready = await page.evaluate(() => (document.getElementById('duanju-status') || {}).textContent || '');
  await page.click('#duanju-start');
  await page.waitForFunction(
    () => document.querySelectorAll('.duanju-video-row').length > 0 &&
      !document.getElementById('duanju-start').disabled,
    null, { timeout: 60000 }
  );
  const rows = await page.evaluate(() => [...document.querySelectorAll('.duanju-video-row')].map(r => ({
    name: r.getAttribute('data-video-name') || '',
    url: r.getAttribute('data-video-url') || '',
    ref: r.getAttribute('data-video-referer') || '',
  })));
  const summary = await page.evaluate(() => (document.getElementById('duanju-summary') || {}).textContent || '');
  return { ready, rows, summary };
}

(async () => {
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  const ctx = await browser.newContext({ locale: 'zh-CN', viewport: { width: 1440, height: 900 } });
  const page = await ctx.newPage();

  console.log('[详情页] ' + DRAMA);
  const d = await crawl(page, DRAMA);
  check('面板报出剧名与集数', /圣女承欢录/.test(d.ready) && /8 集/.test(d.ready), d.ready);
  check('抓到 8 集', d.rows.length === 8, '实际 ' + d.rows.length);
  check('名称形如「剧名 第NN集」', d.rows.every(r => /^圣女承欢录 第\d{2}集$/.test(r.name)), d.rows.map(r => r.name).join(','));
  check('清单地址带 auth_key', d.rows.length > 0 && d.rows.every(r => /^https:\/\/[^/]+\/.*\.m3u8\?auth_key=/.test(r.url)));
  check('第 1 集 referer 为 /video/{id}/', /\/video\/37962\/$/.test(d.rows[0].ref), d.rows[0].ref);
  check('第 8 集 referer 为 /video/{id}/8/', /\/video\/37962\/8\/$/.test(d.rows[7].ref), d.rows[7].ref);
  check('无重复地址', new Set(d.rows.map(r => r.url)).size === d.rows.length);
  check('摘要 8/0', /✓ 8 \/ ✗ 0/.test(d.summary.replace(/\s+/g, ' ')), d.summary.slice(0, 80));

  console.log('[播放页] ' + VIDEO);
  const v = await crawl(page, VIDEO);
  check('播放页同样解析出 8 集', v.rows.length === 8, '实际 ' + v.rows.length);
  check('播放页第 3 集 referer 正确', /\/video\/37962\/3\/$/.test(v.rows[2].ref), v.rows[2].ref);
  check('两页第 3 集清单一致', v.rows[2].url.replace(/\?.*$/, '') === d.rows[2].url.replace(/\?.*$/, ''));

  // 分块选集：本剧 35 集，播放页 #nineEpisodes[data-total=35][data-chunk=30] 只渲染 1-30 的 chip
  const CHUNKED = 'https://aihuangdou.com/video/3848/';
  console.log('[分块选集] ' + CHUNKED);
  const c = await crawl(page, CHUNKED);
  check('集数取自 data-total=35（不是 DOM 里 30 个 chip）', /35 集/.test(c.ready), c.ready);
  check('抓到 35 集', c.rows.length === 35, '实际 ' + c.rows.length);
  check('第 35 集 referer 为 /video/3848/35/', /\/video\/3848\/35\/$/.test((c.rows[34] || {}).ref || ''), (c.rows[34] || {}).ref);
  check('每集地址都带 auth_key', c.rows.length === 35 && c.rows.every(r => /auth_key=/.test(r.url)));
  check('名称形如「我的岳母苏沛真 第NN集」', c.rows.length === 35 && c.rows.every(r => /^我的岳母苏沛真 第\d{2}集$/.test(r.name)), c.rows.slice(-2).map(r => r.name).join(','));

  await browser.close();
  console.log(`\n结果: ${pass} 通过 / ${fail} 失败`);
  process.exit(fail ? 1 : 0);
})().catch(e => { console.error('e2e 异常:', e.message); process.exit(1); });
