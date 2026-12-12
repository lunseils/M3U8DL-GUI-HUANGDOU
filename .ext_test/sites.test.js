// 站点适配器单测 —— 每个适配器用「对应脚本真实吃的那份 HTML/DOM」喂进去，看能不能认出来。
//
// 这里不测「流程」（流程在 background 的批量里，靠 e2e 覆盖），只测「判断」：
//   域名 → 选中哪个适配器
//   页面 → 一共几集、每集地址、这一集的流在哪
//
// ctx 是接口而不是具体 DOM，所以 DOM 那一侧用假对象喂（比引 jsdom 轻，也更贴近真实用法）。

const S = require('../browser-extension/sites.js');

let pass = 0, fail = 0;
const ok = (name, cond, extra) => {
  if (cond) { pass++; console.log(`  OK   ${name}`); }
  else { fail++; console.log(`  FAIL ${name}${extra ? ' — ' + extra : ''}`); }
};
const eq = (name, got, want) => ok(name, JSON.stringify(got) === JSON.stringify(want), `got=${JSON.stringify(got)} want=${JSON.stringify(want)}`);

const O = 'https://example.com';
const html = s => s;

// 假 DOM 上下文：只实现 sites.js 用到的那几个方法
function fakeCtx(url, opt) {
  const o = opt || {};
  const scripts = o.scripts || {};
  const ld = o.ld || [];
  const bodyAttr = o.bodyAttr || {};
  return {
    url,
    kind: 'dom',
    doc: null,
    script: id => scripts[id] || '',
    scripts: () => o.allScripts || Object.values(scripts),
    ldJson: () => ld,
    bodyData: attr => bodyAttr[attr] || '',
    anchors: () => o.anchors || [],
    text: () => o.text || '',
    title: () => o.title || '',
    elements: sel => (o.elements && o.elements[sel]) || [],
    attrOf: (el, name) => (el && el.attrs && el.attrs[name]) || '',
  };
}

const el = (attrs) => ({ attrs: attrs || {} });

// ---------------------------------------------------------------- 域名匹配

console.log('\n[1] 域名 → 适配器');
eq('黄豆', S.matchAdapter('https://aihuangdou.com/video/7/').id, 'huangdou');
eq('黄豆 www', S.matchAdapter('https://www.aihuangdou.com/video/7/').id, 'huangdou');
eq('黄果 huangguoai', S.matchAdapter('https://huangguoai.com/video/9/').id, 'huangguo');
eq('黄果镜像', S.matchAdapter('https://ys8y.qxeylvrkf.cc/video/9/ep-2/').id, 'huangguo');
eq('黄瓜', S.matchAdapter('https://a.hgaihub.com/video/924/ep-2/').id, 'huanggua');
eq('橙果', S.matchAdapter('https://chengguodj.com/play/abc/3').id, 'chengguo');
eq('橙果镜像', S.matchAdapter('https://x.vraufytk.cc/play/abc/3').id, 'chengguo');
eq('荔枝', S.matchAdapter('https://liz07.com/drama/12/ep-3/').id, 'lizhi');
eq('野果', S.matchAdapter('https://a.yeguodj.com/drama/video/5/ep-2/').id, 'yeguo');
eq('2048', S.matchAdapter('https://2048ai.vip/short-dramas/9/episodes/3').id, 'duanju2048');
eq('57duanju', S.matchAdapter('https://www.57duanju.net/play/9').id, '57duanju');
eq('陌站 → 通用', S.matchAdapter('https://unknown-site.tv/play/1').id, 'generic');
eq('坏地址 → 通用', S.matchAdapter('').id, 'generic');

// ---------------------------------------------------------------- 黄豆

console.log('\n[2] 黄豆短剧：ninePlayData + /video/{id}/{n}/');
{
  const body = JSON.stringify({
    title: '示例短剧',
    epTotal: 8,
    current: { n: 3, src: '/hls/3.m3u8?token=aaa' },
    eps: Array.from({ length: 8 }, (_, i) => ({ n: i + 1, src: `/hls/${i + 1}.m3u8?token=aaa` })),
  });
  const page = html(`<html><head><title>示例短剧 第3集 - 在线观看</title></head>
<body><h1>示例短剧</h1><script id="ninePlayData" type="application/json">${body}</script></body></html>`);
  const url = 'https://aihuangdou.com/video/7/3/';
  const p = S.plan(S.matchAdapter(url), S.htmlCtx(page, url));

  eq('总集数', p.total, 8);
  eq('剧名来自 payload', p.title, '示例短剧');
  eq('识别成功', p.ok, true);
  eq('第 1 集地址（特例：不带集号）', p.episodes[0].url, 'https://aihuangdou.com/video/7/');
  eq('第 2 集地址', p.episodes[1].url, 'https://aihuangdou.com/video/7/2/');
  eq('当前集号', p.curEp, 3);
  eq('来源标成适配器', p.source, 'adapter:huangdou');
  // payload 里的 eps[].src 是「流」，不是「集页」：它进 streams（清单直取），不能混进 episodes
  eq('整剧流表', p.streams[3], 'https://aihuangdou.com/hls/3.m3u8?token=aaa');
  eq('集页地址里没有 m3u8', p.episodes.every(e => !/\.m3u8/i.test(e.url)), true);

  const s = S.stream(S.matchAdapter(url), S.htmlCtx(page, url), 3);
  eq('当前集流地址', s.url, 'https://aihuangdou.com/hls/3.m3u8?token=aaa');
  eq('走的是 payload', s.via, 'json');

  // payload 里 current 是第 3 集，问第 5 集时不能拿它糊弄
  const s5 = S.stream(S.matchAdapter(url), S.htmlCtx(page, url), 5);
  eq('集号对不上就不认 payload', s5.url, 'https://aihuangdou.com/hls/5.m3u8?token=aaa');
  eq('改走整剧清单', s5.via, 'series');

  // 回归：真实页面底部有「推荐位」，一堆别的剧的 /video/{id}/ 链接。
  // 通用正则会把 /video/2639/ 里的 2639 当成「第 2639 集」，整部剧就被认成 2639 集
  // （线上实测就是这样，play() 报 total=2639 而真实只有 3 集），必须按站点路径模板
  // 取出「剧 id」再和当前页比对，别的剧一律不算本剧的集。
  const ctxReco = fakeCtx(url, {
    scripts: { ninePlayData: JSON.stringify({ title: '门后的秘密', epTotal: 3, current: { n: 3 } }) },
    elements: {
      'a[href*="/video/"]': [
        { attrs: { href: '/video/7/2/' } },
        { attrs: { href: '/video/7/' } },
        { attrs: { href: '/video/7/3/' } },
        { attrs: { href: '/video/2639/' } },    // 推荐位：别的剧
        { attrs: { href: '/video/10836/' } },   // 推荐位：别的剧
      ],
    },
  });
  const pReco = S.plan(S.matchAdapter(url), ctxReco);
  eq('推荐位里别的剧不算本剧的集 → 总集数仍是 3', pReco.total, 3);
  eq('只认本剧的 3 集', pReco.episodes.length, 3);
  eq('最大集号是 3 而不是 2639', Math.max.apply(null, pReco.episodes.map(e => e.n)), 3);
}

// ---------------------------------------------------------------- 黄果

console.log('\n[3] 黄果短剧：videoInitialData + /video/{id}/ep-{n}/');
{
  const body = JSON.stringify({
    id: 9,
    title: '黄果示例',
    episode: 12,
    trackingEpisodes: { 1: '/hls/g1.m3u8', 2: '/hls/g2.m3u8' },
  });
  const page = html(`<html><body>
<h1>黄果示例</h1>
<script id="videoInitialData">${body}</script>
<div class="hg-play__ep-item" data-ep-id="1"></div>
<div class="hg-play__ep-item" data-ep-id="2"></div>
</body></html>`);
  const url = 'https://huangguoai.com/video/9/ep-2/';
  const p = S.plan(S.matchAdapter(url), S.htmlCtx(page, url));
  eq('总集数（episode 字段）', p.total, 12);
  eq('集页模板', p.template, 'https://huangguoai.com/video/9/ep-{ep}/');
  eq('第 1 集特例', p.episodes[0].url, 'https://huangguoai.com/video/9/');
  eq('第 3 集', p.episodes[2].url, 'https://huangguoai.com/video/9/ep-3/');
  eq('当前集号', p.curEp, 2);

  // 新版 SPA：没有 videoInitialData，只有 ld+json
  const spa = html(`<html><body><h1>黄果新版</h1>
<script type="application/ld+json">{"@type":"TVSeries","name":"黄果新版","numberOfEpisodes":20}</script>
</body></html>`);
  const p2 = S.plan(S.matchAdapter(url), S.htmlCtx(spa, 'https://huangguoai.com/video/31/'));
  eq('ld+json 出的集数', p2.total, 20);
  eq('ld+json 出的剧名', p2.title, '黄果新版');
}

// ---------------------------------------------------------------- 黄瓜

console.log('\n[4] 黄瓜短剧：body[data-history]');
{
  const hist = JSON.stringify({ title: '黄瓜示例', total: 15, ep: 4 });
  const page = html(`<html><body data-history='${hist.replace(/'/g, '&#39;')}'>
<h1>黄瓜示例</h1><div data-web-play-ep-grid></div></body></html>`);
  const url = 'https://a.hgaihub.com/video/924/ep-4/';
  const p = S.plan(S.matchAdapter(url), S.htmlCtx(page, url));
  eq('总集数来自 body 属性', p.total, 15);
  eq('剧名', p.title, '黄瓜示例');
  eq('第 4 集地址', p.episodes[3].url, 'https://a.hgaihub.com/video/924/ep-4/');
}

// ---------------------------------------------------------------- 橙果

console.log('\n[5] 橙果短剧：__NUXT_DATA__ 原始文本 + /play/{slug}/{n}');
{
  const nuxt = `[{"title":"橙果示例","__m3u8":"https://cdn.example.com/p/3/index.m3u8"},1,2]`;
  const page = html(`<html><body><h1>橙果示例</h1><p>共 6 集</p>
<script id="__NUXT_DATA__" type="application/json">${nuxt}</script></body></html>`);
  const url = 'https://chengguodj.com/play/abc/3';
  const p = S.plan(S.matchAdapter(url), S.htmlCtx(page, url));
  eq('集数取正文', p.total, 6);
  eq('集页模板', p.template, 'https://chengguodj.com/play/abc/{ep}');
  eq('第 6 集', p.episodes[5].url, 'https://chengguodj.com/play/abc/6');
  eq('当前集号', p.curEp, 3);

  const s = S.stream(S.matchAdapter(url), S.htmlCtx(page, url), 3);
  eq('流地址从 nuxt 文本里捞到', s.url, 'https://cdn.example.com/p/3/index.m3u8');
}

// ---------------------------------------------------------------- 荔枝（DOM）

console.log('\n[6] 荔枝短剧：.play-ep-grid 选集（DOM 侧）');
{
  const url = 'https://liz07.com/drama/12/ep-3/';
  const ctx = fakeCtx(url, {
    text: '荔枝示例 共 5 集',
    title: '荔枝示例 第3集',
    elements: {
      '.play-ep-grid a.play-ep': [
        el({ href: '/drama/12/ep-1/', 'data-ep': '1' }),
        el({ href: '/drama/12/ep-2/', 'data-ep': '2' }),
        el({ href: '/drama/12/ep-3/', 'data-ep': '3' }),
        el({ href: '/drama/12/ep-4/', 'data-ep': '4' }),
        el({ href: '/drama/12/ep-5/', 'data-ep': '5' }),
      ],
    },
    scripts: {},
  });
  const p = S.plan(S.matchAdapter(url), ctx);
  eq('集数来自选集元素', p.total, 5);
  eq('第 2 集地址用元素里的真链接', p.episodes[1].url, 'https://liz07.com/drama/12/ep-2/');
  eq('第 5 集地址', p.episodes[4].url, 'https://liz07.com/drama/12/ep-5/');
}

// ---------------------------------------------------------------- 2048

console.log('\n[7] 2048短剧：集号在地址里');
{
  const url = 'https://2048ai.vip/short-dramas/9/episodes/7';
  const ctx = fakeCtx(url, {
    text: '2048示例 共 30 集',
    elements: {
      '[data-testid^="episode-"]': Array.from({ length: 30 }, (_, i) => el({ 'data-testid': `episode-${i + 1}` })),
    },
  });
  const p = S.plan(S.matchAdapter(url), ctx);
  eq('集数来自按钮', p.total, 30);
  eq('当前集号', p.curEp, 7);
  eq('第 8 集地址', p.episodes[7].url, 'https://2048ai.vip/short-dramas/9/episodes/8');
}

// ---------------------------------------------------------------- 通用

console.log('\n[8] 陌站：通用识别（路径模板 + 正文集数）');
{
  const url = 'http://127.0.0.1:18080/play/demo/1';
  const page = html(`<html><head><title>演示短剧 第1集 - 在线观看</title></head><body>
<h1>演示短剧</h1><p>共 8 集</p>
<div class="episode-list">
${Array.from({ length: 8 }, (_, i) => `<a href="/play/demo/${i + 1}">第${i + 1}集</a>`).join('\n')}
</div></body></html>`);
  const p = S.plan(S.matchAdapter(url), S.htmlCtx(page, url));
  eq('总集数', p.total, 8);
  eq('模板', p.template, 'http://127.0.0.1:18080/play/demo/{ep}');
  eq('识别成功', p.ok, true);
  eq('第 8 集', p.episodes[7].url, 'http://127.0.0.1:18080/play/demo/8');
  eq('adapterId', p.adapterId, 'generic');
}

// ---------------------------------------------------------------- 深嗅探

console.log('\n[9] 深嗅探：整剧地址表只在脚本里');
{
  const url = 'https://unknown-site.tv/play/1';
  const scripts = {
    // 页面把整部剧的对照表塞在一个不常见的变量里
    '': `var CONF = { eps: [{"n":1,"u":"/hls/1.m3u8"},{"n":2,"u":"/hls/2.m3u8"},{"n":3,"u":"/hls/3.m3u8"}] };`,
  };
  const ctx = fakeCtx(url, { scripts, allScripts: [scripts['']] });
  const d = S.deepScan(ctx);
  eq('认出 3 集', d.series.length, 3);
  eq('集号顺序', d.series.map(x => x.n), [1, 2, 3]);
  eq('第 2 集地址', d.series[1].url, 'https://unknown-site.tv/hls/2.m3u8');
}

// ---------------------------------------------------------------- 黄果新版（真实页面）

console.log('\n[10] 黄果新版：payload 的 episode 是「当前集」，不是总集数');
{
  // 这份夹具是 2026-12 从 https://huangguoai.com/video/17409/ep-2/ 真页面裁下来的关键部分：
  //   · videoInitialData 里 episode=2（当前集）、tracking.total_episode=3（总集数）
  //   · 正文里没有「共 N 集」，选集靠 [data-ep-id]
  //   · 推荐位挂着 19 部**别的**作品（/video/{别的id}/）—— 通用推断会把它们当成 19 集
  const url = 'https://huangguoai.com/video/17409/ep-2/';
  const payload = {
    id: '17409', ep: 2, title: '魔兽世界之马库斯传奇',
    videoSrc: '', epPlaySrcs: {},           // 新版的地址由加密协商下发，这里恒为空
    tracking: { episode: 2, total_episode: 3, drama_id: '17409' },
    trackingEpisodes: {
      1: { episode: 1, video_id: '26322' },
      2: { episode: 2, video_id: '26378' },
      3: { episode: 3, video_id: '26379' },
    },
    cdnAuthKey: 'x-cdn-auth', cdnAuthValue: '4aae16c3b20ec822f87518504478bb35',
  };
  const others = Array.from({ length: 19 }, (_, i) => `<a class="video-card" href="/video/${15000 + i}/">别的剧 ${i}</a>`).join('');
  const page = `<html><head><title>魔兽世界之马库斯传奇 - 短剧视频在线观看 | 黄果短剧</title>
<script type="application/ld+json">{"@context":"https://schema.org","@graph":[{"@type":"TVSeries","name":"魔兽世界之马库斯传奇","numberOfEpisodes":3}]}</script>
</head><body class="base-layout hg-layout">
<h1>魔兽世界之马库斯传奇</h1>
<main><div data-play-page>
<div class="hg-play__ep-list">${[1, 2, 3].map(n => `<a class="hg-play__ep-item" data-ep-id="${n}">第${n}集</a>`).join('')}</div>
</div></main>
${others}
<script id="videoInitialData" type="application/json">${JSON.stringify(payload)}</script>
</body></html>`;
  const a = S.matchAdapter(url);
  eq('选中黄果适配器', a.id, 'huangguo');

  const p = S.plan(a, S.htmlCtx(page, url));
  eq('总集数取 tracking.total_episode', p.total, 3);
  eq('当前集从地址读（ep-2）', p.curEp, 2);
  eq('剧名不用 document.title', p.title, '魔兽世界之马库斯传奇');
  eq('集页模板', p.template, 'https://huangguoai.com/video/17409/ep-{ep}/');
  eq('第 1 集是不带集号的地址', p.episodes[0].url, 'https://huangguoai.com/video/17409/');
  eq('第 3 集地址', p.episodes[2].url, 'https://huangguoai.com/video/17409/ep-3/');
  eq('作品 id', p.siteId, '17409');
  ok('声明了页面内取址服务', !!(p.playback && p.playback.module === 'services/playback'));
  eq('取址出来的地址字段', p.playback.urlPath, 'streams.main');
  eq('识别成功', p.ok, true);

  // 第 1 集页面上 episode=1：这是最容易误判成「只有 1 集」的那一页
  const first = Object.assign({}, payload, { ep: 1, tracking: { episode: 1, total_episode: 3 } });
  const page1 = page.replace(JSON.stringify(payload), JSON.stringify(first));
  const p1 = S.plan(a, S.htmlCtx(page1, 'https://huangguoai.com/video/17409/'));
  eq('第 1 集页也认得出 3 集', p1.total, 3);
  eq('第 1 集页当前集', p1.curEp, 1);

  // 老站没有 tracking.total_episode，只有 episode（那里它确实是总集数）—— 别把老站弄坏
  const old = { id: '7', episode: 8, title: '老站作品', videoSrc: 'https://cdn.example.com/1.m3u8' };
  const pageOld = `<html><body><h1>老站作品</h1><script id="videoInitialData" type="application/json">${JSON.stringify(old)}</script></body></html>`;
  const pOld = S.plan(a, S.htmlCtx(pageOld, 'https://huangguoai.com/video/7/'));
  eq('老站仍按 episode 当总集数', pOld.total, 8);
}

console.log(`\n==== 通过 ${pass}/${pass + fail} ====`);
process.exit(fail ? 1 : 0);
