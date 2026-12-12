// 页面内 Hook（MAIN world，document_start，all_frames）
//
// 这里是「油猴脚本能、扩展只能靠 webRequest 的那部分」的补丁。webRequest 能拿到
// 浏览器真正发出的请求头（所以 Cookie / x-cdn-auth 一直是它更准），但它有两只瞎眼：
//
//   ① 看不见响应体：接口返回 {"data":{"playUrl":"/hls/1.m3u8"}} 时，脚本能读到，
//      扩展看不到 —— 而这类站点的播放器往往等你点播放才去请求，于是永远抓不到。
//   ② 看不见页面变量：window.__NUXT__ / ninePlayData / playerConfig 这些只活在 JS 里的
//      数据，SSR 直接内联进 HTML 的能扫到，但「进页面后异步填充」的那种只有脚本能读。
//
// 所以这里在页面里挂三处只读观察点：fetch / XHR 的响应体、DOM 上没被请求过的 src。
// 一律 clone 后再读，不消费原响应、不改任何行为 —— 脚本作者也是这么干的。
//
// 抓到的东西没法直接调 chrome.*（MAIN world 没有扩展 API），交给 bridge.js 转发。

(function () {
  'use strict';
  if (window.__m3u8dlHooked) return;
  window.__m3u8dlHooked = true;

  var MAX_MSG = 150;            // 单个 frame 最多汇报多少条，防止长页面刷爆
  var MAX_TEXT = 4 * 1024 * 1024;
  var sent = 0;
  var seen = Object.create(null);

  // content-length 是 CORS 安全列表内的响应头，所以跨域也能读。
  // 在 clone/stringify **之前**用它排除超大响应：那些 2~4MB 的 JS bundle、接口分页，
  // 读出来再 indexOf 排除的代价是 clone 一整份 body（内存翻倍）+ 全文解码，
  // 而里面出现 m3u8 的概率接近零（真出现也会被 webRequest / DOM 扫描兜住）。
  function tooBig(n) {
    return typeof n === 'number' && isFinite(n) && n > MAX_TEXT;
  }
  function lenOf(v) {
    var n = parseInt(v, 10);
    return isNaN(n) ? -1 : n;
  }

  // 只认 m3u8（mpd 一并收，程序侧也支持）
  var RE = /(?:https?:\/\/|\/\/|\/)[^\s"'`<>\\]{1,1200}?\.(?:m3u8|mpd)(?:\?[^\s"'`<>\\]*)?/gi;

  function post(kind, url, from) {
    if (!url || sent >= MAX_MSG) return;
    if (seen[url]) return;
    seen[url] = 1;
    sent++;
    try {
      window.postMessage({
        __m3u8dl: 1,
        kind: kind,                       // net / body / dom
        url: url,
        from: from || '',
        pageUrl: location.href,
        ts: Date.now(),
      }, '*');
    } catch (_) { /* 消息发不出去就算了，别影响页面 */ }
  }

  function abs(u) {
    try { return new URL(u, location.href).href; } catch (_) { return ''; }
  }

  function isMedia(u) {
    return /\.(?:m3u8|mpd)(?:\?|$)/i.test(u);
  }

  /** 请求地址本身带 .m3u8（脚本里 feedM3u8 做的就是这个；webRequest 多数情况已经覆盖，这里补 worker/怪 iframe） */
  function scanUrl(u, kind) {
    var s = String(u || '');
    if (s.indexOf('.m3u8') < 0 && s.indexOf('.mpd') < 0) return;
    var a = abs(s);
    if (a && isMedia(a)) post(kind || 'net', a, '');
  }

  /** 响应体：先 indexOf 快速排除，再正则捞。JSON 里的 \/ 与 \u002F 由 sniff.js 那一侧统一还原 */
  function scanText(text, from) {
    if (!text || text.length > MAX_TEXT) return;
    if (text.indexOf('.m3u8') < 0 && text.indexOf('.mpd') < 0) return;
    var m, n = 0;
    RE.lastIndex = 0;
    while ((m = RE.exec(text)) && n < 30) {
      var raw = String(m[0]).replace(/[,;)}\]]+$/, '');
      var a = abs(raw);
      if (a && isMedia(a)) { post('body', a, from); n++; }
    }
  }

  // ---- fetch：只观察，返回原 promise；读 body 用 clone() ----
  try {
    var _fetch = window.fetch;
    if (typeof _fetch === 'function') {
      window.fetch = function (input) {
        var p = _fetch.apply(this, arguments);
        try {
          var url = typeof input === 'string' ? input : (input && input.url) || '';
          if (url) scanUrl(url, 'net');
          var req = arguments[1] && arguments[1].method;
          if (!req || String(req).toUpperCase() === 'GET' || /json|post/i.test(String(req))) {
            p.then(function (res) {
              try {
                if (!res || res.type === 'opaque') return;
                var ct = String(res.headers.get('content-type') || '').toLowerCase();
                if (ct && !/json|text|javascript|xml/.test(ct)) return;
                // 超大的先排除，避免 clone 一整份 body
                if (tooBig(lenOf(res.headers.get('content-length')))) return;
                res.clone().text().then(function (t) { scanText(t, url); }).catch(function () { });
              } catch (_) { }
            }).catch(function () { });
          }
        } catch (_) { }
        return p;
      };
    }
  } catch (_) { }

  // ---- XHR：open 记地址，load 读响应体 ----
  try {
    var XO = XMLHttpRequest.prototype.open;
    var XS = XMLHttpRequest.prototype.send;
    XMLHttpRequest.prototype.open = function (method, url) {
      try { this.__m3u8dlUrl = String(url || ''); if (this.__m3u8dlUrl) scanUrl(this.__m3u8dlUrl, 'net'); } catch (_) { }
      return XO.apply(this, arguments);
    };
    XMLHttpRequest.prototype.send = function () {
      try {
        var self = this;
        self.addEventListener('load', function () {
          try {
            // 先看 Content-Length 再决定要不要碰 body：下面是同步路径，
            // 对几 MB 的 json 对象做 JSON.stringify 会把主线程卡住几十毫秒。
            if (tooBig(lenOf(self.getResponseHeader('Content-Length')))) return;
            var rt = self.responseType;
            if (rt === '' || rt === 'text') {
              var t = self.responseText;
              if (t && t.length > MAX_TEXT) return;
              scanText(t, self.__m3u8dlUrl);
            } else if (rt === 'json' && self.response) {
              scanText(JSON.stringify(self.response), self.__m3u8dlUrl);
            }
          } catch (_) { }
        });
      } catch (_) { }
      return XS.apply(this, arguments);
    };
  } catch (_) { }

  // ---- DOM：没被请求过的 src（懒加载 / 点了才播的那些）----
  // full=true 时顺带扫全站链接（只在页面稳定后跑两次）；点一下只复查 video，
  // 免得在链接多的站上每次点击都全量扫一遍。
  function scanDom(full) {
    try {
      var sel = full ? 'video[src], video source[src], a[href]' : 'video[src], video source[src]';
      var nodes = document.querySelectorAll(sel);
      for (var i = 0; i < nodes.length && i < 2000; i++) {
        var v = nodes[i].src || nodes[i].href || '';
        if (v) scanUrl(v, 'dom');
      }
      var vids = document.querySelectorAll('video');
      for (var j = 0; j < vids.length; j++) {
        if (vids[j] && vids[j].currentSrc) scanUrl(vids[j].currentSrc, 'dom');
      }
    } catch (_) { }
  }

  function scheduleDomScan() {
    setTimeout(function () { scanDom(true); }, 1200);
    setTimeout(function () { scanDom(true); }, 3500);
    try {
      document.addEventListener('click', function () { setTimeout(function () { scanDom(false); }, 1500); }, true);
    } catch (_) { }
  }

  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', scheduleDomScan, { once: true });
  } else {
    scheduleDomScan();
  }
})();
