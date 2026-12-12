// 站点适配器层 —— 把本机油猴脚本的「抓取内核」搬进插件。
//
// 为什么要有这一层：
//   10 个短剧脚本抓 m3u8 的套路只有三段，但每段都是站点专属的（选择器、内联 JSON 的
//   字段名、集页的 URL 形状）。扩展不装油猴也能跑，就必须把这三段按站点固化下来，
//   否则只能靠「正则碰运气」，站点一改版就抓瞎。
//
// 每个适配器只描述「这个站长什么样」，不写流程：
//   hosts      域名
//   json       内联 JSON 数据源（<script id="ninePlayData"> 这一类）
//   bodyData   body[data-xxx] 上的 JSON（黄瓜的 data-history）
//   ldJson     schema.org 的 TVSeries（黄果新版 SPA）
//   dom        选集元素与标题（DOM 兜底，也是「按页面元素识别集数」的来源）
//   epUrl      集页地址形状：{id} 剧号、{n} 集号；first 用于第 1 集有特例的站
//   mark       站点专属的样式/属性标记（class 片段），用于「换了域名也能认出是哪套脚本」
//
// 同一份描述有两个解释器：
//   plan(ctx)   认出「共几集 + 每集地址 + 剧名」
//   stream(ctx) 认出「当前页这一集的 m3u8」
// ctx 由调用方提供，可以是「一段 HTML 文本」（后台静态抓取）或「一个 document」
// （页面代理读 DOM），所以后台和页面里跑的是同一套判断，不会出现两边结论打架。
//
// 纯函数、无 chrome API：SW 里 importScripts、内容脚本里顺次加载、Node 里 require 都能用。

(function (global) {
  'use strict';

  // ---------------------------------------------------------------- 延迟依赖
  // episodes.js / sniff.js 与本文件同处一个全局作用域（SW 和内容脚本都是顺次加载），
  // Node 里则按需 require —— 这样单测不用手工塞全局变量。

  let _sniff = null;
  function sniffApi() {
    if (_sniff) return _sniff;
    if (typeof extractM3u8 === 'function' && typeof collectEpisodeUrls === 'function') {
      _sniff = { extractM3u8, collectEpisodeUrls, signature, pickPlayable, episodeNumberNear };
      return _sniff;
    }
    try { _sniff = require('./sniff.js'); } catch (_) { _sniff = null; }
    return _sniff || {};
  }

  function inferPlan(raw) {
    if (typeof inferEpisodePlan === 'function') return inferEpisodePlan(raw);
    try { return require('./episodes.js').inferEpisodePlan(raw); } catch (_) {
      return { ok: false, total: 0, template: '', title: '', found: 0, missing: [], source: '', note: '', numbers: [] };
    }
  }

  function textTotalOf(text) {
    try { return require('./episodes.js').totalFromText(text); } catch (_) { return 0; }
  }

  // ---------------------------------------------------------------- 小工具

  const MAX_EP = 3000;

  function parseJson(raw) {
    const s = String(raw || '').trim();
    if (!s || s.length > 8 * 1024 * 1024) return null;
    try { return JSON.parse(s); } catch (_) { return null; }
  }

  /** 取 obj 的 a.b.c；支持 a[0].b 这种下标写法。 */
  function getPath(obj, path) {
    if (!path) return undefined;
    let cur = obj;
    for (const seg of String(path).split('.')) {
      if (cur == null) return undefined;
      const m = seg.match(/^(.+?)\[(\d+)\]$/);
      if (m) { cur = cur[m[1]]; if (cur == null) return undefined; cur = cur[Number(m[2])]; }
      else cur = cur[seg];
    }
    return cur;
  }

  /** total 字段可能是数字、数字串、数组、{total:n} 的对象 —— 统一成数字。 */
  function asTotal(v) {
    if (v == null) return 0;
    if (typeof v === 'number') return Number.isFinite(v) ? Math.max(0, Math.floor(v)) : 0;
    if (typeof v === 'string') {
      const m = v.match(/\d{1,4}/);
      return m ? Number(m[0]) : 0;
    }
    if (Array.isArray(v)) return v.length;
    if (typeof v === 'object') {
      for (const k of ['total', 'count', 'length', 'epTotal', 'numberOfEpisodes', 'num']) {
        if (v[k] != null) { const n = asTotal(v[k]); if (n) return n; }
      }
      return Object.keys(v).length;
    }
    return 0;
  }

  function absolute(u, base) {
    if (!u) return '';
    const s = String(u).trim().replace(/^["'(\[]+/, '').replace(/[,;)}\]]+$/, '');
    try {
      const abs = new URL(s, base).href;
      return /^https?:/i.test(abs) ? abs : '';
    } catch (_) { return ''; }
  }

  /**
   * 按一组候选路径取总集数，取其中最大值。
   * 为什么是「一组路径 + 取最大」：同一个适配器要同时兼容老站和新站，而字段含义会变
   * （黄果的 `episode` 在老站是总集数、在新站是当前集）。多写几个候选、取最大，
   * 老的照旧对，新的也不会被「当前集」骗成 1。
   */
  function totalAt(obj, paths) {
    let best = 0;
    for (const p of [].concat(paths || [])) {
      const n = asTotal(getPath(obj, p));
      if (n > best) best = n;
    }
    return best;
  }

  function isM3u8(u) {
    return /\.m3u8(?:$|[?#])/i.test(String(u || ''));
  }

  /** 一个数组/对象映射 → [{n, url}]，只留能看出集号的项。 */
  function listToEpisodes(list, src, base) {
    const out = [];
    const nKey = (src && src.listN) || 'n';
    const uKey = (src && src.listUrl) || 'src';
    const push = (n, url) => {
      const k = Number(n);
      if (!Number.isFinite(k) || k < 1 || k > MAX_EP) return;
      out.push({ n: k, url: absolute(url, base) || '' });
    };
    if (Array.isArray(list)) {
      list.forEach((it, i) => {
        if (it == null) return;
        if (typeof it === 'string' || typeof it === 'number') { push(i + 1, it); return; }
        const n = getPath(it, nKey);
        let u = getPath(it, uKey);
        if (!u) {
          for (const alt of ['url', 'src', 'playUrl', 'm3u8', 'video', 'link', 'path']) {
            if (it[alt]) { u = it[alt]; break; }
          }
        }
        push(n == null ? i + 1 : n, u);
      });
      return out;
    }
    if (list && typeof list === 'object') {
      // { "1": "https://...", "2": {...} } 这种以集号为键的映射
      for (const [k, v] of Object.entries(list)) {
        const n = Number(k);
        if (!Number.isFinite(n)) continue;
        if (v == null) { push(n, ''); continue; }
        if (typeof v === 'string' || typeof v === 'number') { push(n, v); continue; }
        let u = v[uKey];
        if (!u) for (const alt of ['url', 'src', 'playUrl', 'm3u8', 'video', 'link', 'path']) {
          if (v[alt]) { u = v[alt]; break; }
        }
        push(n, u);
      }
    }
    return out;
  }

  // ---------------------------------------------------------------- 适配器

  // 说明：所有规则的依据都是 .tm_dump/scripts 下对应脚本里的原始代码，
  // 注释里标了「照搬哪一段」，改版时对着脚本改这里就行。

  const ADAPTERS = [
    {
      // 黄豆短剧 M3U8 爬取器.js —— ninePlayData + /video/{id}/{n}/
      id: 'huangdou',
      name: '黄豆短剧',
      source: '黄豆短剧 M3U8 爬取器.js',
      // 只放完整站名（「黄豆」这种两字简称在菜谱/农业页面上太常见，标题一命中就直接定案了）
      aliases: ['黄豆短剧', 'aihuangdou', 'nineplay'],
      hosts: [/^(?:www\.)?aihuangdou\.com$/i],
      idPath: /\/video\/(\d+)/,
      epPath: /\/video\/(\d+)(?:\/(\d+))?\/?$/,
      epUrl: { first: '/video/{id}/', nth: '/video/{id}/{n}/' },
      json: [{
        id: 'ninePlayData',
        title: 'title',
        total: 'epTotal',
        list: 'eps',
        listN: 'n',
        listUrl: 'src',
        curN: 'current.n',
        curSrc: 'current.src',
      }],
      // 'ep-grid' 这种 class 片段在别的站也常见（会被当成黄果/黄瓜的自定义网格），
      // 黄豆的识别只靠 ninePlayData 这个 id 与域名，不掺弱信号
      dom: { title: 'main h1, section h1, h1', eps: 'a[href*="/video/"]' },
    },

    {
      // 黄果短剧爬取器 v20.4 / v19.1 —— #videoInitialData + /video/{id}/ep-{n}/
      id: 'huangguo',
      name: '黄果短剧',
      source: '黄果短剧爬取器（Pro v20.4）+（Pro v19.1）',
      aliases: ['黄果短剧', 'huangguo'],
      hosts: [/^(?:www\.)?huangguoai\.com$/i, /^(?:www\.)?huangguoac\.com$/i, /^ys8y\.qxeylvrkf\.cc$/i],
      idPath: /\/video\/(\d+)/,
      epPath: /\/video\/(\d+)(?:\/ep-(\d+))?\/?$/,
      epUrl: { first: '/video/{id}/', nth: '/video/{id}/ep-{n}/' },
      json: [{
        id: 'videoInitialData',
        title: 'title',
        // ⚠ 这里的 episode 是「当前第几集」，不是总集数。曾经照抄成 episode，
        // 于是整站都只识别出 1 集（第 3 集页面上写 3、第 1 集页面上写 1），批量按钮永远灰着。
        // 总集数在 tracking.total_episode；老站没有这个字段时下面还有 episode 与 ld+json 兜底。
        total: ['tracking.total_episode', 'total_episode', 'episode'],
        curN: 'ep',
        // 新版的 videoSrc / epPlaySrcs 恒为空（地址由 /api/playback/request 端到端加密协商下发），
        // 所以不声明 curSrc —— 声明了只会白读一遍。
        list: 'trackingEpisodes',
      }],
      ldJson: { total: 'numberOfEpisodes', title: 'name', type: 'TVSeries' },
      // 只留黄果专属的 hg-play__：黄瓜的 hg-web-play__ 里也含 'play__'，但 'hg-play__' 不会误中
      mark: ['hg-play__'],
      dom: { title: '.hg-play__title, h1', eps: '[data-ep-id], .hg-play__ep-item, .hg-web-play__ep', epAttr: 'data-ep-id' },
      // 页面内取址服务：这是这个站唯一稳的抓流方式。
      // 新版把 m3u8 藏进 ECDH 协商的加密响应里（kid=v2026xxxx），HTML 里一条 m3u8 都没有，
      // 静态 GET、读页面变量都拿不到；页面的 requirejs 模块 services/playback 才是正主。
      playback: {
        module: 'services/playback',
        method: 'video',            // playback.video(id, ep) -> { streams: { main }, cdn: { authKey, authValue } }
        urlPath: 'streams.main',
        hevcPath: 'streams.hevc',
        cdnKeyPath: 'cdn.authKey',
        cdnValPath: 'cdn.authValue',
      },
    },

    {
      // 黄瓜短剧爬取器 v1.0 —— body[data-history] + 选集网格 + /video/{id}/ep-{n}/
      id: 'huanggua',
      name: '黄瓜短剧',
      source: '黄瓜短剧爬取器（Pro v1.0）',
      aliases: ['黄瓜短剧', 'hgaihub'],
      hosts: [/^(?:[a-z0-9-]+\.)?hgaihub\.com$/i],
      idPath: /\/video\/(\d+)/,
      epPath: /\/video\/(\d+)(?:\/ep-(\d+))?\/?$/,
      epUrl: { first: '/video/{id}/', nth: '/video/{id}/ep-{n}/' },
      bodyData: { attr: 'data-history', title: 'title', total: 'total', curN: 'ep' },
      // 不写 data-history（bodyData 已经算过一次）与 hg-web-play__（黄果页也有）
      mark: ['data-web-play-ep-grid'],
      dom: { title: '.hg-web-play__title, h1', eps: '[data-web-play-ep-grid] a[data-ep-id]', epAttr: 'data-ep-id' },
    },

    {
      // 橙果短剧爬取器 v21.2 —— __NUXT_DATA__ + /play/{slug}/{n}
      id: 'chengguo',
      name: '橙果短剧',
      source: '橙果短剧爬取器（Pro v21.2）',
      aliases: ['橙果短剧', 'chengguo', 'vraufytk'],
      hosts: [/^(?:[a-z0-9-]+\.)?chengguodj\.com$/i, /^(?:[a-z0-9-]+\.)?vraufytk\.cc$/i],
      idPath: /\/play\/([^/]+)/,
      epPath: /\/play\/([^/]+)\/(\d+)/,
      epUrl: { first: '/play/{id}/1', nth: '/play/{id}/{n}' },
      // __NUXT_DATA__ 是 devalue 序列化数组，字段名不可靠：只当「原始文本」扫地址，
      // 集数交给 DOM 选集网格 / 正文「共 N 集」，这也是脚本里「payload 精确 + Hook 兜底」的拆法
      raw: [{ id: '__NUXT_DATA__' }],
      mark: ['episode-list'],
      dom: { title: 'h1', eps: '.episode-list a[href], a[href*="/play/"]' },
    },

    {
      // 荔枝短剧 M3U8 爬取器 v20.6 —— .play-ep-grid 选集 + /drama/{id}/ep-{n}/
      id: 'lizhi',
      name: '荔枝短剧',
      source: '荔枝短剧 M3U8 爬取器（Pro v20.6）',
      // liz 开头的域名（liz05.com / liz88.com…）也在 hosts 里，这里给站名与脚本名
      aliases: ['荔枝短剧', 'lizhi'],
      hosts: [/^liz\d{2}\.com$/i],
      idPath: /\/drama\/(\d+)/,
      epPath: /\/drama\/(\d+)(?:-[^/]+)?\/ep-(\d+)/,
      epUrl: { first: '/drama/{id}/ep-1/', nth: '/drama/{id}/ep-{n}/' },
      mark: ['play-ep-grid', 'play-rail'],
      dom: { title: '.play-rail__title-row h1, .play-rail h1, h1', eps: '.play-ep-grid a.play-ep', epHref: /\/ep-(\d+)/ },
    },

    {
      // 野果短剧 M3U8 爬取器 v18.5 —— .episode-list + /drama/video/{id}/ep-{n}/
      id: 'yeguo',
      name: '野果短剧',
      source: '野果短剧 M3U8 爬取器（SPA 导航版 v18.5）',
      aliases: ['野果短剧', 'yeguo', 'yeguodj'],
      hosts: [/^(?:[a-z0-9-]+\.)?yeguodj\.com$/i, /^(?:[a-z0-9-]+\.)?agvibdto\.cc$/i, /^(?:[a-z0-9-]+\.)?jtzatly\.cn$/i],
      idPath: /\/drama\/video\/(\d+)/,
      epPath: /\/drama\/video\/(\d+)(?:\/ep-(\d+))?\/?/,
      epUrl: { first: '/drama/video/{id}/', nth: '/drama/video/{id}/ep-{n}/' },
      mark: ['episode-list', 'duanju-video-row'],
      dom: { title: 'h1', eps: '.episode-list a[href]' },
    },

    {
      // 2048短剧 v17.12 —— SPA，集号在地址里：/short-dramas/{id}/episodes/{n}
      id: 'duanju2048',
      name: '2048短剧',
      source: '2048短剧v17.12.js',
      // 不写裸「2048」：年份、集数里都会出现，标题一撞就直接定案了
      aliases: ['2048短剧', '2048ai', 'duanju2048'],
      hosts: [/^(?:[a-z0-9-]+\.)?2048ai\.vip$/i],
      idPath: /\/short-dramas\/(\d+)/,
      epPath: /\/short-dramas\/\d+\/episodes\/(\d+)/,
      epGroup: 1,        // 这条路径里没有剧号，集号就是第一个捕获组
      epUrl: { first: '/short-dramas/{id}/episodes/1', nth: '/short-dramas/{id}/episodes/{n}' },
      mark: ['short-drama', 'episode-'],
      dom: { title: '.short-drama-player-view__titlebar, h1', eps: '[data-testid^="episode-"]', epAttr: 'data-testid', epAttrRe: /episode-(\d+)/ },
    },

    {
      // 57duanju.net / 57cg9.com 爬取 —— 没有固定内联数据，靠逐节点扫描
      // id 与脚本名一致（57duanju）：`?m3u8dl_site=57duanju` 能直接点名这套脚本
      id: '57duanju',
      name: '57短剧',
      source: '57duanju.net _ 57cg9.com 爬取.js',
      // 站名、脚本名、旧 id（duanju57，兼容以前存的强制指定参数）
      aliases: ['57短剧', '57duanju', '57cg9', 'duanju57'],
      hosts: [/^(?:www\.)?57duanju\.net$/i, /^(?:www\.)?57cg9\.com$/i],
      mark: ['detail-title', 'video-title'],
      dom: { title: 'h1, .detail-title, .video-title', eps: 'a[href*="/play/"], a[href*="/ep"], .episode-list a[href]' },
    },
  ];

  const GENERIC = {
    id: 'generic',
    name: '通用识别',
    source: '路径模板 + 正文「共 N 集」',
    hosts: [],
  };

  /**
   * 按 id 取适配器。除了正式 id，也认站点名与脚本名 —— `?m3u8dl_site=57短剧`
   * 或 `?m3u8dl_site=57duanju` 都能点到同一套规则，改名后老的 duanju57 也不会失效。
   */
  function adapterById(id) {
    if (!id) return null;
    const key = String(id).trim().toLowerCase();
    if (key === 'generic') return GENERIC;
    return ADAPTERS.find(a => a.id.toLowerCase() === key ||
      (a.aliases || []).some(x => String(x).trim().toLowerCase() === key)) || null;
  }

  function hostOf(url) {
    try { return new URL(url).hostname; } catch (_) { return ''; }
  }

  /** 按域名选适配器；选不到就是通用识别。 */
  function matchAdapter(url) {
    const host = hostOf(url);
    if (!host) return GENERIC;
    for (const a of ADAPTERS) {
      if (a.hosts.some(re => re.test(host))) return a;
    }
    return GENERIC;
  }

  // ---------------------------------------------------------------- 站点指纹识别
  //
  // 为什么不能只靠域名：这些站换镜像域名的频率比改版还高（黄果就换过
  // huangguoac.com / ys8y.qxeylvrkf.cc，野果有三个 .cc/.cn 备胎）。域名不在表里时
  // 退回「通用识别」是最差的选择 —— 通用路只能猜选集链接，既可能把推荐位当成剧集，
  // 也推不出集页地址模板，批量抓全剧直接失效。
  //
  // 所以再加一层指纹：拿每个适配器对页面自己的能力问一遍，按「证据强度」打分，
  // 分数够高就用它的规则。这和「读所有脚本后集成在一个脚本」是一回事 ——
  // 8 套脚本的识别逻辑都在这里，选哪套不再由域名硬编码决定。

  // 8 个适配器要各自问一遍「标题/正文里有没有我的站名」，而 text() 在 DOM 上要序列化整页、
  // 在 HTML 上要去一遍标签，每个适配器都算一次就是 8 倍开销。缓存到 ctx 上，只算一次。
  function lowerTitle(ctx) {
    if (ctx.__title == null) ctx.__title = String(ctx.title ? ctx.title() : '').toLowerCase();
    return ctx.__title;
  }
  function lowerText(ctx) {
    if (ctx.__text == null) ctx.__text = String(ctx.text ? ctx.text() : '').toLowerCase();
    return ctx.__text;
  }

  /**
   * 给一个适配器对本页面打分。
   * 权重按「这条证据有多不容易在别的站上出现」定：域名 100、站点自称的名字 90/60，
   * 专属 JSON id 45，框架通用容器（__NUXT_DATA__ / __NEXT_DATA__）只给 8 分，凑不出结论。
   */
  function detect(adapter, ctx) {
    const hits = [];
    let score = 0;
    if (!adapter || adapter.id === 'generic' || !ctx) return { score: 0, hits };

    // name 本身就是最该被匹配的站名，不用每个适配器再抄一遍
    const aliases = [adapter.name].concat(adapter.aliases || []).filter(Boolean);
    const aliasIn = hay => aliases.find(a => String(a).trim().length >= 2 &&
      String(hay).includes(String(a).trim().toLowerCase()));

    const url = ctx.url || '';
    const host = hostOf(url);
    const hostKnown = (adapter.hosts || []).some(re => re.test(host));
    if (hostKnown) {
      score += 100;
      hits.push('域名 ' + host);
    } else {
      // 没登记的镜像域名：主机名里带着脚本关键字（57duanju.cc、huangguo.xyz）也能认。
      // 站换域名是常事，但域名主体基本都是同一个词；90 分仅次于精确域名。
      const key = aliases.find(a => /^[a-z0-9][a-z0-9-]{3,}$/i.test(a) && host.includes(String(a).toLowerCase()));
      if (key) { score += 90; hits.push('域名含 ' + key); }
    }

    // 站点自称的名字。<title> 里出现「57短剧」基本就是它，60 分一条即过阈值（45）；
    // 正文里的站名（页脚版权 / 备案号）只给 25 —— 转载站与推荐位也会提到别人的站名，
    // 单独不够定案，得配合路径形状或选集元素。
    const byTitle = aliasIn(lowerTitle(ctx));
    if (byTitle) {
      score += 60;
      hits.push('站名 ' + byTitle);
    } else {
      const byBody = aliasIn(lowerText(ctx));
      if (byBody) { score += 25; hits.push('正文站名 ' + byBody); }
    }

    // URL 形状：/video/123/ep-4/ 这类路径本身就是站点契约的一部分
    if (adapter.idPath) {
      let ok = false;
      try { ok = adapter.idPath.test(new URL(url).pathname); } catch (_) { }
      if (ok) { score += 30; hits.push('路径形状'); }
    }

    // 内联 JSON：id 是站点自己起的名字，几乎不会重名
    for (const src of adapter.json || []) {
      const raw = ctx.script ? ctx.script(src.id) : '';
      if (!raw) continue;
      if (/^__(?:NUXT|NEXT|INITIAL|PRELOADED)_/.test(src.id)) {
        score += 8;
        hits.push('框架数据 ' + src.id);
      } else {
        score += 45;
        hits.push('内联数据 ' + src.id);
      }
    }

    // body 上的 JSON（黄瓜的 data-history）
    if (adapter.bodyData) {
      const raw = ctx.bodyData ? ctx.bodyData(adapter.bodyData.attr) : '';
      if (raw) { score += 35; hits.push('body[data-' + adapter.bodyData.attr.replace(/^data-/, '') + ']'); }
    }

    // 站点专属 class / 属性标记：一票 15 分，两条就够过阈值
    for (const token of adapter.mark || []) {
      if (ctx.hasClass && ctx.hasClass(token)) { score += 15; hits.push('标记 ' + token); }
    }

    // 选集元素：也是「页面上真能点的集」的来源
    if (adapter.dom && adapter.dom.eps && ctx.elements) {
      const n = ctx.elements(adapter.dom.eps).length;
      if (n >= 2) { score += 20; hits.push('选集元素 ' + n); }
    }

    return { score, hits };
  }

  /**
   * 认站点：域名命中直接认；域名不认识就按指纹挑。
   * @returns {{adapter:object, via:'host'|'detect'|'generic', score:number, hits:string[]}}
   * 阈值 45 = 一条专属证据（内联 JSON / body 数据），或两条中等着证据。
   * 宁可不认（走通用识别 + 深嗅探），也不乱认：认错站会把别的剧的集号模板套上去。
   */
  function resolveAdapter(ctx) {
    const host = hostOf((ctx && ctx.url) || '');
    for (const a of ADAPTERS) {
      if (a.hosts.some(re => re.test(host)))
        return { adapter: a, via: 'host', score: 100, hits: ['域名 ' + host] };
    }

    let best = { adapter: GENERIC, via: 'generic', score: 0, hits: [] };
    for (const a of ADAPTERS) {
      const r = detect(a, ctx);
      if (r.score > best.score) best = { adapter: a, via: 'detect', score: r.score, hits: r.hits };
    }
    if (best.via === 'detect' && best.score >= 45) return best;
    return { adapter: GENERIC, via: 'generic', score: best.score, hits: best.hits };
  }

  /**
   * 所有适配器的得分排序（诊断用）。
   * 认错站时靠这张表定位：为什么这个页面更像「荔枝」而不是「野果」。
   */
  function detectAll(ctx) {
    return ADAPTERS.map(a => {
      const r = detect(a, ctx);
      return { id: a.id, name: a.name, source: a.source || '', score: r.score, hits: r.hits };
    }).sort((a, b) => b.score - a.score);
  }

  // ---------------------------------------------------------------- 上下文

  function stripTags(html) {
    return String(html || '')
      .replace(/<script[\s\S]*?<\/script>/gi, ' ')
      .replace(/<style[\s\S]*?<\/style>/gi, ' ')
      .replace(/<[^>]+>/g, ' ')
      .replace(/&nbsp;/gi, ' ')
      .replace(/&lt;/gi, '<').replace(/&gt;/gi, '>').replace(/&amp;/gi, '&')
      .replace(/\s+/g, ' ');
  }

  function scriptBody(html, id) {
    if (!id) return '';
    const esc = String(id).replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
    const re = new RegExp('<script[^>]*\\bid\\s*=\\s*["\']' + esc + '["\'][^>]*>([\\s\\S]*?)<\\/script>', 'i');
    const m = String(html || '').match(re);
    return m ? m[1] : '';
  }

  function ldJsonBodies(html) {
    const out = [];
    const re = /<script[^>]*type\s*=\s*["']application\/ld\+json["'][^>]*>([\s\S]*?)<\/script>/gi;
    let m;
    while ((m = re.exec(String(html || '')))) out.push(m[1]);
    return out;
  }

  function htmlTitle(html) {
    const m = String(html || '').match(/<title[^>]*>([\s\S]*?)<\/title>/i);
    return m ? stripTags(m[1]).trim() : '';
  }

  function htmlHrefs(html) {
    const out = [];
    const re = /<a\b[^>]*\bhref\s*=\s*["']([^"']+)["']/gi;
    let m;
    while ((m = re.exec(String(html || ''))) && out.length < 4000) out.push(m[1]);
    return out;
  }

  function htmlHeading(html) {
    const m = String(html || '').match(/<h1[^>]*>([\s\S]{0,300}?)<\/h1>/i);
    return m ? stripTags(m[1]).trim() : '';
  }

  /** HTML 字符串上下文：后台静态抓取用（不渲染、不开页面）。 */
  function htmlCtx(html, pageUrl) {
    // html 是字符串快照，内容不会变；下面几个方法全是「从同一份 HTML 里提取」，
    // 反复调用只是把同一个正则重扫一遍（text() 还要把整页标签剥一次）。
    // detect / plan / deepScan 会各取好几遍，所以这里按需算一次就存住。
    let cScripts = null, cLd = null, cAnchors = null, cText = null;
    return {
      url: pageUrl,
      kind: 'html',
      doc: null,
      script: id => scriptBody(html, id),
      scripts: () => {
        if (cScripts) return cScripts;
        const out = [];
        let budget = 2 * 1024 * 1024;      // 整页脚本总量给个上限：正则扫 8MB 会明显卡
        const re = /<script[^>]*>([\s\S]*?)<\/script>/gi;
        let m;
        while ((m = re.exec(String(html || ''))) && out.length < 40 && budget > 0) {
          const t = m[1];
          if (!t || t.length < 20) continue;
          const slice = t.slice(0, 200000);
          out.push(slice);
          budget -= slice.length;
        }
        return (cScripts = out);
      },
      ldJson: () => (cLd || (cLd = ldJsonBodies(html))),
      bodyData: attr => {
        // 属性值里的 JSON 一定带双引号，所以不能用 [^"']*：得先记住开引号，再匹配到同一个引号
        const name = String(attr).replace(/^data-/, '').replace(/[^\w-]/g, '');
        const re = new RegExp('<body[^>]*\\bdata-' + name + '\\s*=\\s*(["\'])([\\s\\S]*?)\\1', 'i');
        const m = String(html || '').match(re);
        return m ? m[2].replace(/&quot;/g, '"').replace(/&#39;/g, "'").replace(/&amp;/g, '&') : '';
      },
      anchors: () => (cAnchors || (cAnchors = htmlHrefs(html))),
      text: () => (cText !== null ? cText : (cText = stripTags(html).slice(0, 30000))),
      title: () => htmlTitle(html),
      // 剧名要取 h1，不能直接拿 document.title：后者常带「第3集 - 在线观看 - 站点」，
      // 拼进任务名会变成「剧名 第3集 - 在线观看 第03集」
      heading: () => htmlHeading(html),
      elements: () => [],
      attrOf: () => '',
      // 静态 HTML 没有 DOM：按「文本里有没有这个 class / 属性名片段」判断。
      // 站点改版时 class 会变，但只在指纹评分里占一票，不会单独决定结论。
      hasClass: token => {
        const t = String(token || '');
        return !!t && String(html || '').includes(t);
      },
    };
  }

  /** DOM 上下文：页面代理用（能看渲染后的选集、能读 <script> 内联 JSON）。 */
  function domCtx(doc, pageUrl) {
    const d = doc;
    return {
      url: pageUrl,
      kind: 'dom',
      doc: d,
      script: id => {
        if (!d) return '';
        let el = null;
        try { el = d.getElementById(id); } catch (_) { }
        if (!el) { try { el = d.querySelector('script[id="' + String(id).replace(/"/g, '\\"') + '"]'); } catch (_) { } }
        return el ? (el.textContent || '') : '';
      },
      scripts: () => {
        const out = [];
        if (!d) return out;
        let list = [];
        try { list = d.querySelectorAll('script'); } catch (_) { return out; }
        let budget = 2 * 1024 * 1024;      // 同上：别把整页 JS 全喂给正则
        for (const el of list) {
          if (out.length >= 40 || budget <= 0) break;
          const t = el.textContent || '';
          if (t.length < 20) continue;
          const slice = t.slice(0, 200000);
          out.push(slice);
          budget -= slice.length;
        }
        return out;
      },
      ldJson: () => {
        const out = [];
        if (!d) return out;
        let list = [];
        try { list = d.querySelectorAll('script[type="application/ld+json"]'); } catch (_) { return out; }
        for (const el of list) out.push(el.textContent || '');
        return out;
      },
      bodyData: attr => {
        try {
          const name = String(attr).replace(/^data-/, '');
          return (d && d.body && d.body.getAttribute('data-' + name)) || '';
        } catch (_) { return ''; }
      },
      anchors: () => {
        const out = [];
        if (!d) return out;
        let list = [];
        try { list = d.querySelectorAll('a[href]'); } catch (_) { return out; }
        for (const a of list) { out.push(a.getAttribute('href') || ''); if (out.length >= 4000) break; }
        return out;
      },
      text: () => {
        try { return ((d && d.body && d.body.innerText) || '').slice(0, 30000); } catch (_) { return ''; }
      },
      title: () => { try { return d.title || ''; } catch (_) { return ''; } },
      heading: () => {
        if (!d) return '';
        try {
          const el = d.querySelector('main h1, section h1, h1');
          return el ? (el.textContent || '').trim() : '';
        } catch (_) { return ''; }
      },
      elements: sel => {
        if (!d || !sel) return [];
        try { return [...d.querySelectorAll(sel)]; } catch (_) { return []; }
      },
      attrOf: (el, name) => { try { return el.getAttribute(name) || ''; } catch (_) { return ''; } },
      // class 片段（也认属性名）：[class*="x"] 覆盖 class 拼在一串里的情况，
      // data-history 这类标记走 [data-history]。不扫 innerHTML —— 整页序列化一次就够卡了。
      hasClass: token => {
        if (!d || !token) return false;
        const t = String(token).replace(/["\\]/g, '');
        try { if (d.querySelector('[class*="' + t + '"]')) return true; } catch (_) { }
        try { if (/^[\w-]+$/.test(t) && d.querySelector('[' + t + ']')) return true; } catch (_) { }
        return false;
      },
    };
  }

  // ---------------------------------------------------------------- 解析

  function idOf(adapter, url) {
    if (!adapter || !adapter.idPath) return '';
    try {
      const m = new URL(url).pathname.match(adapter.idPath);
      return m ? (m[1] || '') : '';
    } catch (_) { return ''; }
  }

  function curEpOf(adapter, url) {
    if (!adapter) return 0;
    try {
      const u = new URL(url);
      const m = adapter.epPath ? u.pathname.match(adapter.epPath) : null;
      const gi = adapter.epGroup || 2;
      if (m && m[gi]) return Number(m[gi]) || 0;
      // 约定：epPath 的第 2 组是集号，没有第 2 组说明这条地址就是第 1 集
      if (m && gi === 2) return 1;
      for (const k of ['ep', 'episode', 'n', 'from']) {
        const v = u.searchParams.get(k);
        if (v && /^\d+$/.test(v)) return Number(v) || 0;
      }
    } catch (_) { }
    return 0;
  }

  function epUrlFor(adapter, url, n) {
    if (!adapter || !adapter.epUrl) return '';
    const id = idOf(adapter, url);
    if (!id) return '';
    const spec = adapter.epUrl;
    const tpl = (Number(n) === 1 && spec.first) ? spec.first : spec.nth;
    if (!tpl) return '';
    let origin = '';
    try { origin = new URL(url).origin; } catch (_) { return ''; }
    return origin + tpl.replace(/\{id\}/g, id).replace(/\{n\}/g, String(n));
  }

  function templateOf(adapter, url) {
    if (!adapter || !adapter.epUrl) return '';
    const id = idOf(adapter, url);
    if (!id) return '';
    const spec = adapter.epUrl;
    const tpl = spec.nth || spec.first;
    let origin = '';
    try { origin = new URL(url).origin; } catch (_) { return ''; }
    return origin + tpl.replace(/\{id\}/g, id).replace(/\{n\}/g, '{ep}');
  }

  /** 从 DOM 选集元素里抠集号：优先属性（data-ep-id / data-testid），其次 href。 */
  /** 当前页属于哪部剧（站点路径模板里的 id）。取不到返回空串。 */
  function currentDramaId(adapter, pageUrl) {
    const re = adapter && (adapter.idPath || adapter.epPath);
    if (!re) return '';
    try {
      const m = new URL(String(pageUrl || '')).pathname.match(re);
      return m && m[1] ? m[1] : '';
    } catch (_) { return ''; }
  }

  function epFromElement(adapter, ctx, el) {
    if (!adapter || !adapter.dom) return { n: 0, url: '' };
    const d = adapter.dom;
    if (d.epAttr) {
      const v = ctx.attrOf(el, d.epAttr);
      const re = d.epAttrRe || /(\d{1,4})/;
      const m = v && String(v).match(re);
      if (m) return { n: Number(m[1]) || 0, url: absolute(ctx.attrOf(el, 'href'), ctx.url) };
    }
    const href = ctx.attrOf(el, 'href') || '';
    if (!href) return { n: 0, url: '' };
    const abs = absolute(href, ctx.url);

    // 站点给了路径模板（epPath / idPath）就按它解析，因为它同时给出「剧 id」和「集号」——
    // 这是唯一能区分「本剧第 N 集」与「推荐位里别的剧」的办法。
    // 走下面的通用正则会出大错：/video/2639/ 里的 2639 是**另一部剧的 id**，
    // 通用正则会把它当成「第 2639 集」，于是整部剧被认成 2639 集（实测黄豆站就是这样）。
    if (adapter.epPath || adapter.idPath) {
      const re = adapter.epPath || adapter.idPath;
      let m = null;
      try { m = new URL(abs || href, ctx.url || undefined).pathname.match(re); }
      catch (_) { m = (abs || href).match(re); }
      if (!m) return { n: 0, url: abs };
      const curId = currentDramaId(adapter, ctx.url);
      if (curId && m[1] && m[1] !== curId) return { n: 0, url: abs };   // 别的剧，不算本剧的集
      return { n: m[2] ? (Number(m[2]) || 0) : 1, url: abs };
    }

    const re = d.epHref || /(?:^|[/_=-])(\d{1,4})(?:[/_.-]|$)/;
    const m = (abs || href).match(re);
    return { n: m ? Number(m[1]) || 0 : 0, url: abs };
  }

  function readLdJson(ctx, adapter) {
    const out = { total: 0, title: '' };
    if (!adapter || !adapter.ldJson) return out;
    const want = adapter.ldJson.type || '';
    for (const raw of ctx.ldJson()) {
      const j = parseJson(raw);
      if (!j) continue;
      const nodes = Array.isArray(j) ? j : (j['@graph'] || [j]);
      for (const node of nodes) {
        if (!node || typeof node !== 'object') continue;
        if (want && node['@type'] && node['@type'] !== want) continue;
        const t = asTotal(getPath(node, adapter.ldJson.total));
        if (t) out.total = Math.max(out.total, t);
        if (!out.title && adapter.ldJson.title) out.title = String(getPath(node, adapter.ldJson.title) || '');
        if (out.total) return out;
      }
    }
    return out;
  }

  /**
   * 识别整部剧。
   * @returns {{ok:boolean,total:number,title:string,template:string,episodes:{n:number,url:string}[],
   *            curEp:number,curSrc:string,adapterId:string,siteName:string,source:string,note:string,
   *            found:number,missing:number[]}}
   */
  function plan(adapter, ctx, meta) {
    const a = adapter || GENERIC;
    const url = ctx.url;
    const out = {
      ok: false, total: 0, title: '', template: '', episodes: [],
      curEp: 0, curSrc: '', adapterId: a.id, siteName: a.name,
      source: a.id === 'generic' ? 'generic' : 'adapter:' + a.id,
      note: '', found: 0, missing: [],
    };

    let episodes = [];
    let total = 0;
    let curSrc = '';

    // ① 内联 JSON（脚本的第一优先：一次拿到整部剧）
    for (const src of a.json || []) {
      const data = parseJson(ctx.script(src.id));
      if (!data) continue;
      if (!out.title && src.title) out.title = String(getPath(data, src.title) || '').trim();
      if (src.total) total = Math.max(total, totalAt(data, src.total));
      if (src.list) {
        const list = getPath(data, src.list);
        if (list) {
          const got = listToEpisodes(list, src, url);
          // 同一个 n 只留第一条有地址的
          const map = new Map();
          for (const it of got) {
            const had = map.get(it.n);
            if (!had || (!had.url && it.url)) map.set(it.n, it);
          }
          episodes = [...map.values()].sort((x, y) => x.n - y.n);
          if (!total) total = episodes.length ? episodes[episodes.length - 1].n : 0;
        }
      }
      if (src.curSrc) {
        const s = getPath(data, src.curSrc);
        if (s) curSrc = absolute(s, url);
      }
    }

    // ② body[data-xxx] 上的 JSON（黄瓜）
    if (a.bodyData) {
      const data = parseJson(ctx.bodyData(a.bodyData.attr));
      if (data) {
        if (!out.title && a.bodyData.title) out.title = String(getPath(data, a.bodyData.title) || '');
        if (a.bodyData.total) total = Math.max(total, totalAt(data, a.bodyData.total));
      }
    }

    // ③ schema.org TVSeries（黄果新版 SPA）
    const ld = readLdJson(ctx, a);
    if (ld.total > total) total = ld.total;
    if (!out.title && ld.title) out.title = ld.title;

    // ④ 选集元素：既是集数来源，也是「按页面元素识别」的正解
    if (a.dom && a.dom.eps) {
      const seen = new Map();
      for (const el of ctx.elements(a.dom.eps)) {
        const { n, url: eu } = epFromElement(a, ctx, el);
        if (!n || n > MAX_EP) continue;
        const had = seen.get(n);
        if (!had || (!had.url && eu)) seen.set(n, { n, url: eu });
      }
      if (seen.size >= 2) {
        const domEps = [...seen.values()].sort((x, y) => x.n - y.n);
        // DOM 选集通常比 payload 更贴近「页面上真能点的集」，有就以它为准补地址
        const byN = new Map(episodes.map(e => [e.n, e]));
        for (const e of domEps) {
          const had = byN.get(e.n);
          if (!had || (!had.url && e.url)) byN.set(e.n, e);
        }
        episodes = [...byN.values()].sort((x, y) => x.n - y.n);
        total = Math.max(total, domEps[domEps.length - 1].n);
      }
    }

    // ⑤ 通用推断兜底：正文「共 N 集」+ 同源选集链接的路径模板
    const generic = inferPlan({
      url,
      hrefs: ctx.anchors(),
      text: ctx.text(),
      title: ctx.title(),
      h1: ctx.heading ? ctx.heading() : '',
    });
    if (!out.title) out.title = generic.title || '';
    // 通用推断只在「适配器一个数都没认出来」时兜底 —— 它是猜的，会看错。
    // 真实翻车现场：黄果播放页的推荐位挂着 19 部别的作品（/video/{别的id}/），
    // 通用推断把这 19 个不同作品的地址当成「同一部剧的 19 集」，于是 3 集的剧被说成 19 集，
    // 批量去开 19 个不存在的分集页。适配器既然按站点规则算出了总数，就不许被猜出来的数盖掉。
    if (total < 2 && generic.total > total) total = generic.total;
    const textTotal = textTotalOf(ctx.text());
    if (total < 2 && textTotal > total) total = textTotal;

    // ⑥ 集页地址：适配器模板 > DOM 里真链接 > 通用模板
    //
    // 注意区分两种地址：episodes 里的必须是「集页」地址（批量要拿它去加载页面），
    // payload 里那些 /hls/3.m3u8 是「流」地址，混进来的话批量会直接去下载流、拿不到 Cookie。
    // 流单独放在 streams 里：它就是脚本里「整部剧清单直取」的那张表。
    let template = templateOf(a, url);
    if (!template && generic.template) template = generic.template;

    const streams = {};
    const listed = new Map();
    for (const e of episodes) {
      if (!e.url) continue;
      if (isM3u8(e.url)) streams[e.n] = e.url;
      else listed.set(e.n, e.url);
    }

    if (template || listed.size) {
      const filled = [];
      for (let n = 1; n <= total; n++) {
        const page = listed.get(n) || epUrlFor(a, url, n) || (template ? template.replace(/\{ep\}/g, String(n)) : '');
        if (page) filled.push({ n, url: page });
      }
      if (filled.length) episodes = filled;
      else episodes = [];
    }

    out.curEp = curEpOf(a, url);
    out.curSrc = curSrc;
    out.total = total;
    out.template = template;
    out.episodes = episodes;
    out.streams = streams;
    // 作品 id（17409 这种）与「页面内取址服务」的声明一起带出去：
    // 后台要拿它在页面里逐集取址，这是黄果这类「地址加密下发」的站唯一稳的路子。
    out.siteId = idOf(a, url);
    out.playback = a.playback || null;
    out.found = episodes.filter(e => e.url).length;
    out.ok = total >= 2 && (!!template || out.found >= 2);

    if (!out.ok) {
      if (total < 2) out.note = '这个页面看着只有一集（没找到选集列表，正文也没有「共 N 集」）';
      else out.note = '认出了集数但没认出集页地址规律，换一套脚本再扫一次';
    } else if (a.id !== 'generic' && a.source) {
      // 手动指定的要说明「这是你选的」，别让用户以为识别出错了
      if (meta && meta.via === 'forced') out.note = `按手动指定的「${a.name}」规则识别`;
      // 域名不认识、靠站名/指纹认出来的，要让用户看见依据：换镜像域名后第一次打开就是这种情况
      else if (meta && meta.via === 'detect')
        out.note = `域名未登记，按站名认出是「${a.name}」（依据：${(meta.hits || []).slice(0, 2).join('、')}）`;
      else out.note = `按「${a.source}」的规则识别`;
    }
    out.via = (meta && meta.via) || (a.id === 'generic' ? 'generic' : 'host');
    out.detectHits = (meta && meta.hits) || [];
    return out;
  }

  /**
   * 认出「某一集的 m3u8」。
   * @returns {{url:string,referer:string,series:{n:number,url:string}[],via:string}}
   */
  function stream(adapter, ctx, ep) {
    const a = adapter || GENERIC;
    const url = ctx.url;
    const sniff = sniffApi();
    const want = Number(ep) || curEpOf(a, url) || 0;
    let series = [];

    // ① 内联 JSON 的 current.src —— 脚本里最准的一条，绝不会串集
    if (a.curSrc !== false) {
      for (const src of a.json || []) {
        if (!src.curSrc) continue;
        const data = parseJson(ctx.script(src.id));
        if (!data) continue;
        const n = Number(getPath(data, src.curN)) || 0;
        const s = getPath(data, src.curSrc);
        if (!s) continue;
        if (n && want && n !== want) continue;      // payload 是别的集的，别用
        const abs = absolute(s, url);
        if (abs) return { url: abs, referer: url, series: [], via: 'json' };
      }
    }

    // ② 整部剧对照表里挑当前集（脚本里「清单直取」的同一件事）
    const collect = (text) => {
      if (!text || !sniff.collectEpisodeUrls) return;
      const list = sniff.collectEpisodeUrls(text, url);
      if (list.length > series.length) series = list;
    };
    for (const src of a.raw || []) collect(ctx.script(src.id));
    for (const t of ctx.scripts()) collect(t);
    collect(ctx.text());
    collect(ctx.anchors().join('\n'));

    if (want && series.length) {
      const hit = series.find(x => x.n === want);
      if (hit && isM3u8(hit.url)) return { url: hit.url, referer: url, series, via: 'series' };
    }

    // ③ 元素上的直给地址（video[src] / data-m3u8 / data-play-url …）
    const ATTRS = ['data-m3u8', 'data-play-url', 'data-video-url', 'data-src', 'data-url', 'data-video', 'src'];
    const sels = ['video[src]', 'video source[src]', '[data-m3u8]', '[data-play-url]', '[data-video-url]', '[data-src]', '[data-url]'];
    for (const sel of (a.dom && a.dom.stream ? a.dom.stream : sels)) {
      for (const el of ctx.elements(sel)) {
        for (const at of ATTRS) {
          const v = ctx.attrOf(el, at);
          if (!v) continue;
          const abs = absolute(v, url);
          if (abs && isM3u8(abs)) return { url: abs, referer: url, series, via: 'element' };
        }
      }
    }

    // ④ 页面里所有 script 文本：接口响应、SSR 数据、拼出来的地址都在里面
    for (const t of ctx.scripts()) {
      if (!t) continue;
      if (sniff.collectEpisodeUrls) {
        const list = sniff.collectEpisodeUrls(t, url);
        if (list.length > series.length) series = list;
        if (want) {
          const hit = list.find(x => x.n === want);
          if (hit && isM3u8(hit.url)) return { url: hit.url, referer: url, series, via: 'script' };
        }
      }
      if (sniff.extractM3u8) {
        const urls = sniff.extractM3u8(t, url);
        if (urls.length) {
          const pick = sniff.pickPlayable ? sniff.pickPlayable(urls) : urls[0];
          if (pick) return { url: pick, referer: url, series, via: 'script' };
        }
      }
    }

    return { url: '', referer: url, series, via: '' };
  }

  /** 只做全量「深嗅探」：把页面上所有能看出集号的地址都捞回来。 */
  function deepScan(ctx) {
    const sniff = sniffApi();
    const seen = new Map();
    const put = (list) => {
      for (const it of list || []) {
        if (!it || !it.url) continue;
        const had = seen.get(it.n);
        if (!had) seen.set(it.n, it);
      }
    };
    if (sniff.collectEpisodeUrls) {
      for (const t of ctx.scripts()) put(sniff.collectEpisodeUrls(t, ctx.url));
      put(sniff.collectEpisodeUrls(ctx.text(), ctx.url));
    }
    const urls = [];
    if (sniff.extractM3u8) {
      for (const t of ctx.scripts()) {
        for (const u of sniff.extractM3u8(t, ctx.url)) urls.push(u);
      }
    }
    return {
      series: [...seen.values()].sort((a, b) => a.n - b.n),
      loose: [...new Set(urls)],
    };
  }

  const API = {
    ADAPTERS, GENERIC, adapterById, matchAdapter, resolveAdapter, detect, detectAll,
    htmlCtx, domCtx, plan, stream, deepScan,
    epUrlFor, templateOf, idOf, curEpOf, listToEpisodes, asTotal, getPath,
  };

  global.M3U8DL_SITES = API;
  if (typeof module !== 'undefined' && module.exports) module.exports = API;
})(typeof self !== 'undefined' ? self : globalThis);
