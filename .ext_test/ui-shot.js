// 完成态弹窗的界面取证：不加载扩展，给 popup.js 喂一份「脚本刚跑完」的假后台响应。
// 用来看新增的「推送 N 条 / 重新抓取」按钮排版，以及完成摘要、列表、底部操作是否挤在一起。
const fs = require('fs');
const path = require('path');
const { chromium } = require('playwright');

const ROOT = path.resolve(__dirname, '../browser-extension');
const OUT = path.join(__dirname, 'e2e');

const STUB = `
window.chrome = {
  tabs: { query: async () => [{ id: 1, url: 'https://x.test/drama/A/1/', title: '演示短剧 第1集' }] },
  runtime: {
    lastError: null,
    onMessage: { addListener() {} },
    sendMessage: async msg => {
      if (msg.cmd === 'ping') return { ok: true, port: 18923 };
      if (msg.cmd === 'scripts') return {
        ok: true, host: 'x.test', picked: 'auto', panelShown: false,
        list: [{ file: 'x.js', name: '演示短剧' }],
        auto: { file: 'x.js', name: '演示短剧', score: 100, why: '域名 x.test' },
        file: 'x.js', name: '演示短剧',
      };
      if (msg.cmd === 'get') return {
        ok: true, rev: 0, armed: false, title: '演示短剧 第1集', pageUrl: 'https://x.test/drama/A/1/',
        items: [1, 2, 3, 4, 5, 6, 7, 8].map(n => ({
          url: 'https://cdn.x.test/hls/demo/' + n + '/index.m3u8?token=t' + n,
          name: '演示短剧 第' + n + '集', kind: 'm3u8', ep: n, ts: Date.now() - n * 1000,
          quality: '1080p', hasCookie: n === 1, hasCdnAuth: false,
          referer: 'https://x.test/drama/A/' + n + '/', pushedBefore: false,
        })),
      };
      if (msg.cmd === 'scriptStatus') return {
        ok: true, running: false, idle: false, finished: true, rows: 8, total: 8, done: 8,
        summary: '脚本爬完 8 集 · 已收 8 集，请在弹窗核对后手动推送',
        error: '', panelShown: false,
      };
      return { ok: true };
    },
  },
  storage: {
    local: { get: async () => ({}), set: async () => {}, onChanged: { addListener() {} } },
    session: { get: async () => ({}), set: async () => {} },
  },
};
`;

(async () => {
  const css = fs.readFileSync(path.join(ROOT, 'popup.css'), 'utf8');
  const js = fs.readFileSync(path.join(ROOT, 'popup.js'), 'utf8');
  let html = fs.readFileSync(path.join(ROOT, 'popup.html'), 'utf8');
  html = html
    .replace('<link rel="stylesheet" href="popup.css">', `<style>${css}</style>`)
    .replace('<script src="popup.js"></script>', `<script>${STUB}</script><script>${js}</script>`);

  fs.mkdirSync(OUT, { recursive: true });
  const ctx = await chromium.launch({ channel: 'msedge', headless: true });
  const page = await ctx.newPage({ viewport: { width: 392, height: 760 } });
  await page.setContent(html, { waitUntil: 'load' });
  await page.waitForTimeout(900);

  const state = await page.evaluate(() => ({
    runText: document.querySelector('#scriptRun').textContent,
    runHidden: document.querySelector('#scriptRun').hidden,
    pushHidden: document.querySelector('#scriptPush').hidden,
    pushText: document.querySelector('#scriptPush').textContent,
    pushDisabled: document.querySelector('#scriptPush').disabled,
    progHidden: document.querySelector('#scriptProg').hidden,
    summary: document.querySelector('#scriptText').textContent,
    sub: document.querySelector('#pageSub').textContent,
    overflow: document.documentElement.scrollWidth > document.documentElement.clientWidth,
  }));
  console.log(JSON.stringify(state, null, 2));
  await page.screenshot({ path: path.join(OUT, 'completion-ui.png') });
  console.log('已截图 e2e/completion-ui.png');

  let fail = 0;
  const ok = (name, cond) => { console.log((cond ? '  OK   ' : '  FAIL ') + name); if (!cond) fail++; };
  ok('完成态把「运行」降级为「重新抓取」', state.runText === '重新抓取' && !state.runHidden);
  ok('完成态出现快捷推送', !state.pushHidden && /推送 8 条/.test(state.pushText) && !state.pushDisabled);
  ok('完成摘要可见', !state.progHidden && /脚本爬完 8 集/.test(state.summary));
  ok('副标题不再重复脚本名', /^已获取 8 条$/.test(state.sub));
  ok('弹窗没有横向溢出', !state.overflow);

  await ctx.close();
  process.exit(fail ? 1 : 0);
})().catch(e => { console.error(e); process.exit(2); });
