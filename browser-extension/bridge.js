// 页面 → 后台的中继（ISOLATED world，document_start，all_frames）
//
// MAIN world 拿不到 chrome.runtime，只能 window.postMessage；content script 能调扩展 API，
// 所以中间必须有这么一层。现在它转两种消息：
//
//   ① __m3u8dl    —— page-hook.js 嗅到的播放地址，交给后台入库（原有行为）；
//   ② __m3u8dl_gm —— 注入的油猴脚本调 GM_xmlhttpRequest，交给后台 fetch 再回传。
//                    后台带 host_permissions，能跨域、能带 Referer，MAIN world 里做不到。
//
// 校验：消息必须来自本窗口（event.source === window）、带我们的命名空间。
// 页面理论上能伪造这条消息，但它能塞的只是「自己的播放地址」—— 和它自己网页上的
// m3u8 没有区别；程序侧仍要用户确认/程序自己判重，不构成越权。

(function () {
  'use strict';

  window.addEventListener('message', function (ev) {
    if (ev.source !== window) return;
    var d = ev.data;
    if (!d) return;

    // ② 油猴脚本的跨域请求
    if (d.__m3u8dl_gm === 1 && d.req) {
      var id = d.id;
      var post = function (res) {
        try { window.postMessage({ __m3u8dl_gm_res: 1, id: id, res: res }, '*'); } catch (_) { }
      };
      try {
        chrome.runtime.sendMessage({ cmd: 'gmFetch', req: d.req }, function (res) {
          var err = chrome.runtime.lastError;   // 后台可能在重启，读一下吞掉报错
          if (err) { post({ ok: false, error: String(err.message || err) }); return; }
          post(res || { ok: false, error: '后台没有响应' });
        });
      } catch (e) {
        post({ ok: false, error: String((e && e.message) || e) });
      }
      return;
    }

    // ① 播放地址入库
    if (d.__m3u8dl !== 1 || typeof d.url !== 'string' || !d.url) return;
    try {
      chrome.runtime.sendMessage({
        cmd: 'pageHit',
        kind: d.kind || 'hook',
        url: d.url,
        from: d.from || '',
        pageUrl: d.pageUrl || '',
        ts: d.ts || 0,
      }, function () { void chrome.runtime.lastError; });
    } catch (_) {
      // 扩展更新后旧页面里的 content script 会失效，忽略即可
    }
  }, false);
})();
