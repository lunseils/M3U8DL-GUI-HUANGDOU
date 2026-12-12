// 2048 脚本广告调试：在真站页面上注入当前 userscript，列出广告节点及隐藏状态。
// 只读取 DOM 类名与 computed style，不保存任何页面图像内容。
// 跑法：node debug-2048-ads.js
const { chromium } = require('playwright');
const fs = require('fs');
const path = require('path');

const SITE = process.env.SITE || 'https://2048ai.vip/';
const SCRIPT = path.resolve(__dirname, '../browser-extension/config/2048短剧.js');
const SELECTORS = [
  '.v32-banner',
  '.v32-feed-slot',
  '.v32-list-footer',
  '.sandboxed-ad-html',
  '.short-drama-home__between-ad',
  '.return-home-top-ad',
  '.app-download-backdrop',
  '[class*="app-download-prompt"]',
  '[class*="countdown-ad"]',
  '.v32-placement',
  '[class*="home-bottom-popup"]',
  '[class*="return-home-modal"]',
  '.ad-item',
  '.ad-icon',
];

const probe = selectors => {
  const out = [];
  for (const sel of selectors) {
    let nodes = [];
    try { nodes = Array.from(document.querySelectorAll(sel)); } catch (e) { }
    for (const el of nodes) {
      out.push({
        sel,
        tag: el.tagName.toLowerCase(),
        cls: String(el.className || '').slice(0, 90),
        aria: el.getAttribute('aria-label') || '',
        hidden: el.classList.contains('duanju-ad-hidden'),
        display: getComputedStyle(el).display,
      });
    }
  }
  return out;
};

(async () => {
  const source = fs.readFileSync(SCRIPT, 'utf8');
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  const results = {};

  for (const mode of ['raw', 'script']) {
    const ctx = await browser.newContext({ viewport: { width: 1280, height: 900 } });
    const page = await ctx.newPage();
    page.on('pageerror', e => console.log(`[${mode} pageerror] ${String(e.message).slice(0, 160)}`));
    if (mode === 'script') {
      await page.addInitScript({ content: `
        window.GM_setValue = function () {};
        window.GM_getValue = function () { return null; };
        window.GM_xmlhttpRequest = function () {};
        window.GM_registerMenuCommand = function () {};
        window.GM_info = { scriptHandler: 'debug', version: '0' };
        ${source}
      ` });
    }
    try {
      await page.goto(SITE, { waitUntil: 'domcontentloaded', timeout: 45000 });
      await page.waitForTimeout(6000);
      results[mode] = await page.evaluate(probe, SELECTORS);
    } catch (e) {
      results[mode] = [{ error: String(e.message).slice(0, 200) }];
    }
    await ctx.close();
  }
  await browser.close();

  let fail = 0;
  for (const mode of ['raw', 'script']) {
    console.log(`\n===== ${mode} =====`);
    const rows = results[mode];
    if (!rows.length) { console.log('(none)'); continue; }
    if (mode === 'script') {
      for (const r of rows) {
        if (!r.hidden && r.display !== 'none') {
          fail++;
          console.log(`  FAIL 仍可见：${r.sel} ${r.tag} .${r.cls}`);
        }
      }
    }
    const bySel = {};
    for (const r of rows) (bySel[r.sel] ||= []).push(r);
    for (const [sel, group] of Object.entries(bySel)) {
      const hidden = group.filter(r => r.hidden || r.display === 'none').length;
      console.log(`${sel.padEnd(38)} total=${group.length} hidden=${hidden}`);
      for (const r of group.slice(0, 3)) {
        console.log(`   ${r.tag} display=${r.display} hidden=${r.hidden} aria=${r.aria || '-'} cls=${r.cls}`);
      }
    }
  }
  console.log(`\n注入脚本后仍可见的广告节点：${fail}`);
  if (fail) process.exitCode = 1;
})();
