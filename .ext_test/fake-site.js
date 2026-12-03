// 端到端验证用假站点。
//
// 默认形态：/play/demo/N 延迟 300ms 请求 /hls/N.m3u8，模拟真实播放器
// （请求带 Referer，扩展靠 webRequest 就能抓到）。
//
// 环境变量（挑一个用，别混）：
//   TOTAL=8          共几集
//   BROKEN=3,6       这几集「要手动点播放才出流」：payload 里不给 src，页面也不请求
//   SAME=5:4         第 5 集返回第 4 集的流（测跨集判重）
//   PAYLOAD=none     不输出内嵌 JSON（逼扩展走标签页嗅探）
//   HOOK=1           地址只在接口响应体里：页面请求 /api/ep/N，拿到 JSON 后什么都不做，
//                    页面 HTML 与 DOM 里都没有完整 m3u8 —— 只有「页面内 Hook」能发现
//   STATE=1          地址只活在 JS 变量里：window.playerConfig 由脚本拼出来，从没被请求过 ——
//                    只有「读页面变量」能发现
//   SERIES=1         payload 里带整部剧的「集号 → 流」对照表，验证「清单直取」用 1 次抓取跑完
//   ADAPTER=huangdou 额外开一条「黄豆形态」的路径 /video/{id}/{n}/：ninePlayData 里带整部剧地址表，
//                    页面自己不请求任何 m3u8 —— 验证「站点适配器 + 清单直取」不需要开页面也不碰网络
//
// 统计接口：GET /__stat -> { pages, hls, api }（跑完用它断言「到底开了几次页面」）
const http = require('http');

const PORT = Number(process.env.PORT || 18080);
const TOTAL = Number(process.env.TOTAL || 8);
const BROKEN = new Set(String(process.env.BROKEN || '').split(',').filter(Boolean).map(Number));
const PAYLOAD = String(process.env.PAYLOAD || '') !== 'none';
const HOOK = !!process.env.HOOK && process.env.HOOK !== '0';
const STATE = !!process.env.STATE && process.env.STATE !== '0';
const SERIES = !!process.env.SERIES && process.env.SERIES !== '0';
const ADAPTER = String(process.env.ADAPTER || '');
const SAME = new Map(String(process.env.SAME || '').split(',').filter(Boolean)
  .map(s => s.split(':').map(Number)).filter(p => p.length === 2));

const stat = { pages: 0, nav: 0, hls: 0, api: 0 };

const srcFor = n => `/hls/${SAME.has(n) ? SAME.get(n) : n}.m3u8`;
const sameNote = n => (SAME.has(n) ? `（实际指向第 ${SAME.get(n)} 集）` : '');

const page = n => {
  const broken = BROKEN.has(n);
  const src = broken ? '' : srcFor(n);

  // 内嵌 payload：真站常见做法（黄豆 ninePlayData 那一类）
  let payload = '';
  if (SERIES) {
    payload = `<script id="ninePlayData" type="application/json">${JSON.stringify({
      title: '演示短剧',
      epTotal: TOTAL,
      current: { n, src },
      // 整部剧的地址表：只有它能被「清单直取」认出来
      eps: Array.from({ length: TOTAL }, (_, i) => ({
        n: i + 1,
        src: BROKEN.has(i + 1) ? '' : srcFor(i + 1),
      })),
    })}</script>`;
  } else if (PAYLOAD && !HOOK && !STATE) {
    payload = `<script id="ninePlayData" type="application/json">${JSON.stringify({
      title: '演示短剧',
      epTotal: TOTAL,
      current: broken ? { n, src: '' } : { n, src },
      eps: Array.from({ length: TOTAL }, (_, i) => ({ n: i + 1, title: `第${i + 1}集` })),
    })}</script>`;
  }

  // 页面自己的行为，按模式分开：
  //   默认 → 拼出地址去请求（标签页嗅探能抓到）
  //   HOOK → 请求接口，地址只在响应体里，页面拿到后不用
  //   STATE → 地址只在 JS 变量里，从没被请求过
  //   SERIES → 什么都不干，等静态抓取从 payload 里读整表
  let boot = '';
  if (!broken) {
    if (HOOK) {
      boot = `setTimeout(() => { fetch('/api/ep/${n}').catch(function () { }); }, 250);`;
    } else if (STATE) {
      boot = `window.playerConfig = { code: 0, data: { playUrl: '/hls/' + ${SAME.get(n) || n} + '.m3u8' } };`;
    } else if (!SERIES) {
      boot = `setTimeout(() => { fetch('/hls/' + ${SAME.get(n) || n} + '.m3u8', { credentials: 'include' }).catch(function () { }); }, 300);`;
    }
  }

  return `<!DOCTYPE html><html lang="zh-CN"><head><meta charset="utf-8">
<title>演示短剧 第${n}集 - 在线观看 - 假站点</title></head>
<body>
<h1>演示短剧</h1>
<p>共 ${TOTAL} 集</p>
<div class="episode-list">
${Array.from({ length: TOTAL }, (_, i) => `<a href="/play/demo/${i + 1}">第${i + 1}集${sameNote(i + 1)}</a>`).join('\n')}
</div>
<video id="v" controls></video>
${payload}
<script>
  ${boot}
</script>
</body></html>`;
};

// 「黄豆形态」的播放页：/video/{id}/{n}/
// payload 里带整部剧的「集号 → 流」表，页面自己一条 m3u8 都不请求。
// 配合 ?m3u8dl_site=huangdou 强制指定适配器，就能验证「适配器 + 清单直取」这条路。
const adapterPage = (id, n) => {
  const data = {
    title: '演示短剧',
    epTotal: TOTAL,
    current: { n, src: BROKEN.has(n) ? '' : srcFor(n) },
    eps: Array.from({ length: TOTAL }, (_, i) => ({
      n: i + 1,
      src: BROKEN.has(i + 1) ? '' : srcFor(i + 1),
    })),
  };
  return `<!DOCTYPE html><html lang="zh-CN" data-m3u8dl-site="huangdou"><head><meta charset="utf-8">
<title>演示短剧 第${n}集 - 在线观看</title></head>
<body>
<h1>演示短剧</h1><p>共 ${TOTAL} 集</p>
<div class="episode-list">
${Array.from({ length: TOTAL }, (_, i) => `<a href="/video/${id}/${i + 1}/">第${i + 1}集</a>`).join('\n')}
</div>
<script id="ninePlayData" type="application/json">${JSON.stringify(data)}</script>
</body></html>`;
};

// 「装了油猴脚本」的页面：面板结构与 8 个真实脚本一致（#duanju-panel / #duanju-start /
// .duanju-video-row[data-video-url] / #duanju-summary）。插件只要点一下开始、读结果行即可。
const panelPage = () => `<!DOCTYPE html><html lang="zh-CN"><head><meta charset="utf-8">
<title>演示短剧 第1集 - 在线观看</title></head>
<body>
<h1>演示短剧</h1><p>共 ${TOTAL} 集</p>
<div id="duanju-panel">
  <button id="duanju-start">开始抓取</button>
  <div id="duanju-progress" style="display:none"><i id="duanju-progress-bar"></i></div>
  <div id="duanju-summary">共 ${TOTAL} 集</div>
  <div id="duanju-list"></div>
</div>
<script>
  var started = false;
  document.getElementById('duanju-start').onclick = function () {
    if (started) return;
    started = true;
    var list = document.getElementById('duanju-list');
    var sum = document.getElementById('duanju-summary');
    document.getElementById('duanju-progress').style.display = 'block';
    var n = 0;
    var t = setInterval(function () {
      n++;
      if (n > ${TOTAL}) {
        clearInterval(t);
        document.getElementById('duanju-progress').style.display = 'none';
        sum.textContent = '✓ ${TOTAL} / ✗ 0 · 共 ${TOTAL} 集';
        return;
      }
      var d = document.createElement('div');
      d.className = 'duanju-video-row';
      d.setAttribute('data-video-url', '/hls/' + n + '.m3u8?from=script');
      d.setAttribute('data-video-name', '演示短剧 第' + n + '集');
      d.setAttribute('data-video-referer', location.href);
      list.appendChild(d);
      sum.textContent = '✓ ' + n + ' / ✗ 0 · 共 ${TOTAL} 集';
    }, 120);
  };
</script>
</body></html>`;

const pl = n => `#EXTM3U
#EXT-X-VERSION:3
#EXT-X-TARGETDURATION:4
#EXT-X-MEDIA-SEQUENCE:0
#EXTINF:4.0,
/seg/${n}/1.ts
#EXTINF:4.0,
/seg/${n}/2.ts
#EXT-X-ENDLIST
`;

http.createServer((req, res) => {
  const u = new URL(req.url, 'http://127.0.0.1');

  // 测试用：把「这集不出流」的毛病治好（模拟用户手动点过播放），重抓就靠它
  if (u.pathname === '/__fix') {
    BROKEN.clear();
    res.writeHead(200, { 'Content-Type': 'application/json' });
    return res.end(JSON.stringify({ ok: true, broken: [] }));
  }
  if (u.pathname === '/__stat') {
    res.writeHead(200, { 'Content-Type': 'application/json' });
    return res.end(JSON.stringify(stat));
  }
  if (u.pathname === '/panel') {
    stat.pages++;
    if (String(req.headers['sec-fetch-mode'] || '') === 'navigate') stat.nav++;
    res.writeHead(200, { 'Content-Type': 'text/html; charset=utf-8' });
    return res.end(panelPage());
  }

  // 只把地址放在响应体里的接口：模拟「播放器点了才去请求」的站
  const a = u.pathname.match(/^\/api\/ep\/(\d+)$/);
  if (a) {
    stat.api++;
    res.writeHead(200, { 'Content-Type': 'application/json' });
    return res.end(JSON.stringify({ code: 0, data: { playUrl: srcFor(Number(a[1])) } }));
  }

  const m = u.pathname.match(/^\/play\/demo\/(\d+)$/);
  if (m) {
    stat.pages++;
    // 导航请求（sec-fetch-mode: navigate）才代表「真的开了一次页面」；
    // 扩展的静态抓取也会 GET 同一个地址，但那是 fetch，不算开页面。
    if (String(req.headers['sec-fetch-mode'] || '') === 'navigate') stat.nav++;
    res.writeHead(200, { 'Content-Type': 'text/html; charset=utf-8' });
    return res.end(page(Number(m[1])));
  }

  // 黄豆形态：/video/{id}/ 是第 1 集，/video/{id}/{n}/ 是第 n 集
  const v = u.pathname.match(/^\/video\/(\d+)(?:\/(\d+))?\/?$/);
  if (v && ADAPTER) {
    stat.pages++;
    if (String(req.headers['sec-fetch-mode'] || '') === 'navigate') stat.nav++;
    res.writeHead(200, { 'Content-Type': 'text/html; charset=utf-8' });
    return res.end(adapterPage(Number(v[1]), Number(v[2] || 1)));
  }

  const h = u.pathname.match(/^\/hls\/(\d+)\.m3u8$/);
  if (h) {
    stat.hls++;
    res.writeHead(200, { 'Content-Type': 'application/vnd.apple.mpegurl' });
    return res.end(pl(h[1]));
  }
  if (/^\/seg\/\d+\/\d+\.ts$/.test(u.pathname)) {
    res.writeHead(200, { 'Content-Type': 'video/mp2t' });
    return res.end(Buffer.alloc(188));
  }
  res.writeHead(404).end('not found');
}).listen(PORT, '127.0.0.1', () => {
  const mode = SERIES ? 'SERIES' : HOOK ? 'HOOK' : STATE ? 'STATE' : PAYLOAD ? 'PAYLOAD' : 'TAB';
  console.log(`fake site on http://127.0.0.1:${PORT}/play/demo/1 (${TOTAL} 集 · ${mode})`);
});
