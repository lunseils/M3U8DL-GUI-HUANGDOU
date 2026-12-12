// 页面代理（ISOLATED world，所有帧）
//
// 这一版只干一件事：读 config/ 里那些油猴脚本在页面上画出来的面板。
//
// 为什么不再认站点：脚本里有站点规则（@match、选集选择器、内联 JSON 路径），插件没有理由
// 再复制一份 —— 复制一份就得跟着站点改版一起改，改慢了就两套规则打架。
// 现在插件只认「面板契约」，config/ 里的脚本都是同一份面板模板：
//
//   容器 #duanju-panel · 行 .duanju-video-row[data-video-url|data-video-name|data-video-referer]
//   按钮 #duanju-start / #duanju-stop · 摘要 #duanju-summary
//
// 面板是脚本自己画的，脚本怎么爬、怎么去广告、怎么补 Referer 全都不归插件管。
// 插件只做两件脚本不做的事：把面板藏起来（用户看弹窗，不用在页面上顶一块 720px 的浮层），
// 以及把行里的地址洗干净（脚本写进 data-* 时是转义过的，直接拿去下载会因为 &amp; 掉签名）。

(function () {
  'use strict';
  if (window.__m3u8dlAgent) return;           // 同一个帧只装一次
  window.__m3u8dlAgent = true;

  const PANEL_SEL = '#duanju-panel';
  const ROW_SEL = '.duanju-video-row[data-video-url]';
  const START_SEL = '#duanju-start';
  const STOP_SEL = '#duanju-stop';
  const SUMMARY_SEL = '#duanju-summary';
  const CURRENT_SEL = '#duanju-current';
  const HIDE_STYLE_ID = 'm3u8dl-panel-hidden';

  // 路由标记：这一帧属于哪个文档、文档里换过几次页。
  //
  // 为什么要报给后台：SPA 站换剧不重新加载文档，脚本面板和它画出来的行都还留在 DOM 上，
  // 后台若无条件把面板里的行当成「当前这一页的结果」，就会把上一部剧的链接收进新剧的列表
  // （用户看到的就是「清空记录后，新剧页跑出来的还是上一部的集」）。
  //
  // pushState 的钩子只在隔离世界里生效，页面自己（MAIN world）调 pushState 我们看不到，
  // 所以在每次被查询时比一次 href：变了就把代次 +1。查询发生在「运行脚本抓取」与每拍收行时，
  // 足够覆盖换剧这个动作。
  const DOC_ID = Math.random().toString(36).slice(2, 10);
  let routeGen = 0;
  let routeHref = location.href;

  function routeState() {
    const href = location.href;
    if (href !== routeHref) { routeHref = href; routeGen += 1; }
    return { doc: DOC_ID, gen: routeGen, href };
  }

  // 只收播放列表：面板偶尔混进 mp4 / 封面图，推过去只会变成一条必然失败的任务
  const MEDIA_RE = /\.(?:m3u8|mpd)(?:$|[?#])/i;

  // 每次刷新都会变、或只跟本次会话有关的查询参数。判重时无视，否则同一集换个 token
  // 就会被当成「另一集」，程序队列里出现两条同名任务。
  const VOLATILE = new Set([
    'token', 'tk', 'auth', 'authorization', 'auth_key', 'authkey', 'sign', 'sig', 'signature',
    'expire', 'expires', 'exp', 'e', 't', 'ts', 'time', 'timestamp', 'nonce', 'rand', 'random',
    'r', 'k', 'key', 'secret', 'uk', 'uid', 'sid', 'session', 'hash', 'h', 'vkey', 'playid',
    'wssecret', 'wstime', 'txsecret', 'txtime', 'st', 'sk', 'cdn', 'domain', 'client_id',
  ]);

  /** data-* 里的值是 HTML 转义过的；脚本也可能把 \/ 、\u002F 原样留下来。 */
  function decodeText(s) {
    return String(s == null ? '' : s)
      .replace(/&(?:amp|#0*38|#x0*26);/gi, '&')
      .replace(/&quot;|&#0*34;|&#x0*22;/gi, '"')
      .replace(/&apos;|&#0*39;|&#x0*27;/gi, "'")
      .replace(/&lt;/gi, '<')
      .replace(/&gt;/gi, '>')
      .replace(/\\u002[fF]/g, '/')
      .replace(/\\\//g, '/');
  }

  /**
   * 面板上的地址 → 能直接拿去下载的绝对地址。
   *
   * 三件事必须做：还原 HTML 实体（`&amp;` 留着就等于把 `&` 之后的参数全丢了，
   * 带签名的 CDN 会直接 403）、相对地址按当前页补全、剪掉复制时粘上的引号/中文标点。
   * 不是 http(s) 或不是播放列表的返回空串，由调用方丢掉。
   */
  function cleanUrl(raw, base) {
    const s = pageUrl(raw, base);
    return s && MEDIA_RE.test(s) ? s : '';
  }

  /**
   * 页面地址（不是媒体地址）的清洗：还原实体、去掉粘贴带上的引号、按当前页补全。
   *
   * 行的 `data-video-referer` 写的就是「这一集所在的页面」，不是 m3u8 —— 以前这里套用了
   * cleanUrl，媒体后缀那道过滤会把页面地址整条拒掉，于是每行的 referer 都退化成「当前页」：
   * 在列表页整部剧一次抓完时，所有任务带的都是列表页，而不是各自那一集的地址。
   */
  function pageUrl(raw, base) {
    let s = decodeText(raw).trim();
    if (!s) return '';
    s = s.replace(/^[\s"'`(<\[【]+/, '').replace(/[\s"'`)>\]】，,。；;、]+$/, '');
    if (!s) return '';
    try {
      const u = new URL(s, base || location.href);
      if (u.protocol !== 'http:' && u.protocol !== 'https:') return '';
      return u.href;
    } catch (_) {
      return '';
    }
  }

  /** 流指纹：与后台 / 程序侧同一套规则（忽略易变参数、参数顺序无关）。 */
  function streamKey(url) {
    try {
      const u = new URL(url);
      const keep = [];
      for (const [k, v] of u.searchParams) {
        if (!VOLATILE.has(k.toLowerCase())) keep.push(k + '=' + v);
      }
      keep.sort();
      return u.host.toLowerCase() + u.pathname + (keep.length ? '?' + keep.join('&') : '');
    } catch (_) {
      return String(url || '');
    }
  }

  /**
   * 行标题：脚本给的名字已经带了「剧名 第01集」，这里只做清洗。
   * 末尾的 .ts / .mp4 是脚本自己的展示后缀，带进任务名会被程序再拼一次扩展名。
   *
   * 属性缺失时退到行里显示的文字：面板行第一个 span 就是脚本自己渲染的名字
   * （`剧名 第01集.ts`）。不这么兜底的话，插件会一路退回页面标题，
   * 于是「插件抓到的名字」和「脚本上看到的名字」对不上。
   */
  function cleanName(raw) {
    return decodeText(raw).replace(/\s+/g, ' ').trim().replace(/\.(?:ts|mp4|mkv)$/i, '').slice(0, 200);
  }

  function rowName(el) {
    const attr = cleanName(el.getAttribute('data-video-name'));
    if (attr) return attr;
    const head = el.querySelector('span');
    return head ? cleanName(head.textContent) : '';
  }

  /**
   * 脚本已经跑出来的结果。
   *
   * 去重按「流指纹」而不是地址原文：同一个面板里，一集可能出现两条（主列表 + 码率变体、
   * 或同一条被渲染了两次），指纹一样就是同一条流，只留第一条 —— 少一条重复就少一次
   * 白推、少一条程序里必然被跳过的任务。
   */
  function rows() {
    const out = [];
    const seen = new Set();
    for (const el of document.querySelectorAll(ROW_SEL)) {
      const url = cleanUrl(el.getAttribute('data-video-url'), location.href);
      if (!url) continue;
      const key = streamKey(url);
      if (seen.has(key)) continue;
      seen.add(key);
      // 行自己写的参考页（脚本逐集抓的时候就是那一集的地址）；没写时才兜底到本文档。
      // refFrom 让调用方分得清这两种情况：兜底的地址不能拿来证明「这一行属于当前这部剧」。
      const rawRef = pageUrl(el.getAttribute('data-video-referer'), location.href);
      out.push({
        url,
        name: rowName(el),
        referer: rawRef || location.href,
        refFrom: rawRef ? 'row' : 'page',
      });
    }
    return out;
  }

  function num(re, text) {
    const m = String(text || '').match(re);
    return m ? Number(m[1]) || 0 : 0;
  }

  // ---------------------------------------------------------------- 面板显隐
  //
  // 用 visibility 而不是 display:none：
  //   · display:none 会让 offsetParent 变成 null，脚本自己判断「面板是否可见」的逻辑会失灵；
  //   · visibility:hidden 仍然保留布局与 DOM 尺寸，脚本怎么读都还是原样，只是用户看不见。
  // 再叠一个 pointer-events:none，隐藏期间不至于挡住页面点击。

  function panelHidden() {
    return !!document.getElementById(HIDE_STYLE_ID);
  }

  function setPanelHidden(hide) {
    const old = document.getElementById(HIDE_STYLE_ID);
    if (!hide) {
      if (old) old.remove();
      return false;
    }
    if (!old) {
      const st = document.createElement('style');
      st.id = HIDE_STYLE_ID;
      st.textContent = '#duanju-panel{visibility:hidden !important;opacity:0 !important;pointer-events:none !important;}';
      (document.head || document.documentElement).appendChild(st);
    }
    return true;
  }

  function panelState() {
    const p = document.querySelector(PANEL_SEL);
    if (!p) return { present: false, rows: 0, hidden: panelHidden() };
    const list = rows();
    const summary = (document.querySelector(SUMMARY_SEL) || {}).textContent || '';
    const start = document.querySelector(START_SEL);
    const stop = document.querySelector(STOP_SEL);
    const stopVisible = !!(stop && stop.style.display !== 'none' && stop.offsetParent !== null);
    return {
      present: true,
      rows: list.length,
      // 面板自带「✓ 5 / ✗ 0 · 共 8 集」，用它判断脚本是否跑完，比自己数更准
      done: num(/✓\s*(\d+)/, summary),
      total: num(/共\s*(\d+)\s*集/, summary) || num(/共\s*(\d+)\s*条/, summary),
      summary: summary.replace(/\s+/g, ' ').trim().slice(0, 240),
      running: stopVisible || !!(start && start.disabled),
      hasStart: !!start,
      hasStop: !!stop,
      startDisabled: !!(start && start.disabled),
      hidden: panelHidden(),
    };
  }

  const ACTIONS = {
    /** 探活：后台据此判断「这一帧有没有装代理」，没装就按需注入 */
    agentPing() {
      return { ok: true, agent: 1, href: location.href };
    },

    /** 这一页现在什么情况：标题、面板在不在、跑到哪一步了 */
    agentPanel() {
      return {
        ok: true,
        href: location.href,
        route: routeState(),
        title: document.title || '',
        panel: panelState(),
      };
    },

    /** 脚本已经跑出来的结果 */
    agentRows() {
      return { ok: true, rows: rows(), panel: panelState(), href: location.href, route: routeState() };
    },

    /** 显示 / 隐藏脚本面板：插件运行时默认藏起来，用户想在页面上看时再放出来 */
    agentPanelShow(msg) {
      const hide = msg && msg.show === false;
      setPanelHidden(hide);
      return { ok: true, hidden: hide, panel: panelState() };
    },

    /** 替用户点脚本的「开始」—— 这就是「运行脚本抓取」 */
    agentStart() {
      const start = document.querySelector(START_SEL);
      if (!start) return { ok: false, error: '这个页面没有脚本面板' };
      // clicked 要在点之前判断：脚本的 click 处理器会立刻把按钮置灰，
      // 点完再读 start.disabled 永远是 true，于是「明明点了」却回报没点。
      const clicked = !start.disabled;
      if (clicked) {
        try { start.click(); } catch (e) { return { ok: false, error: String(e && e.message || e) }; }
      }
      return { ok: true, clicked, panel: panelState() };
    },

    /** 点「停止」：脚本自己收尾，已抓到的行留在面板里，插件照收 */
    agentStop() {
      const stop = document.querySelector(STOP_SEL);
      if (!stop) return { ok: false, error: '这个脚本没有停止按钮' };
      try { stop.click(); } catch (e) { return { ok: false, error: String(e && e.message || e) }; }
      return { ok: true, panel: panelState() };
    },

    /** 只抓当前页（脚本里的第二个按钮，有的站整部剧要登录，单集不需要） */
    agentCurrent() {
      const btn = document.querySelector(CURRENT_SEL);
      if (!btn) return { ok: false, error: '这个脚本没有「抓取当前页」' };
      try { btn.click(); } catch (e) { return { ok: false, error: String(e && e.message || e) }; }
      return { ok: true, panel: panelState() };
    },
  };

  chrome.runtime.onMessage.addListener((msg, sender, respond) => {
    const fn = msg && ACTIONS[msg.cmd];
    if (!fn) return;                 // 不是给页面代理的（background/pageHit 之类），不拦
    try {
      respond(fn(msg));
    } catch (e) {
      respond({ ok: false, error: String((e && e.message) || e) });
    }
    return false;                    // 同步响应
  });
})();
