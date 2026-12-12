// 油猴 API 兼容层（MAIN world，由后台在注入 config/*.js 之前先注入）
//
// 为什么要它：config/ 里的脚本是给 Tampermonkey 写的，开头就用 GM_getValue / GM_setValue
// 读配置、用 GM_xmlhttpRequest 抓页面。Chrome 扩展里没有这些全局，脚本会在第一行就抛错，
// 面板根本不会出现。这里补一套最小实现，脚本一个字都不用改。
//
// 分工：
//   · GM_getValue / GM_setValue —— 直接落到本页 localStorage（按脚本名分命名空间）。
//   · GM_registerMenuCommand   —— 桩函数。脚本用它挂「清除缓存」这类菜单，扩展里没有菜单栏，
//                                 记下来不执行即可（脚本不依赖返回值）。
//   · GM_xmlhttpRequest        —— 必须跨域，且要带 Referer：MAIN world 的 fetch 会被 CORS 挡死，
//                                 所以转成 window.postMessage → bridge.js（ISOLATED）→ 后台 fetch。
//
// 这条链路只传「脚本自己本来就要抓的地址」，和页面自己发请求没有区别，不扩大权限。

(function () {
  'use strict';
  if (window.__m3u8dlGmShim) return;
  window.__m3u8dlGmShim = true;

  const NS = 'm3u8dl_gm:';
  const sid = String(window.__m3u8dlScriptId || 'default');

  function keyOf(k) { return NS + sid + ':' + String(k); }

  function readRaw(k) {
    try { return localStorage.getItem(keyOf(k)); } catch (_) { return null; }
  }

  function parse(raw, dflt) {
    if (raw == null) return dflt;
    try { return JSON.parse(raw); } catch (_) { return raw; }
  }

  window.GM_getValue = function (k, dflt) {
    return parse(readRaw(k), dflt);
  };

  window.GM_setValue = function (k, v) {
    try { localStorage.setItem(keyOf(k), JSON.stringify(v)); } catch (_) { }
  };

  window.GM_deleteValue = function (k) {
    try { localStorage.removeItem(keyOf(k)); } catch (_) { }
  };

  window.GM_listValues = function () {
    const out = [];
    try {
      for (let i = 0; i < localStorage.length; i++) {
        const k = localStorage.key(i);
        if (k && k.indexOf(NS + sid + ':') === 0) out.push(k.slice((NS + sid + ':').length));
      }
    } catch (_) { }
    return out;
  };

  // 扩展里没有油猴的菜单栏：登记下来但不提供入口
  window.GM_registerMenuCommand = function (name, fn) {
    (window.__m3u8dlGmMenus = window.__m3u8dlGmMenus || []).push({ name, fn });
    return (window.__m3u8dlGmMenus.length);
  };

  window.GM_info = { scriptHandler: 'M3U8DL 推送器', version: '3.3.6', script: { name: sid } };

  // ---------------------------------------------------------------- GM_xmlhttpRequest

  let seq = 0;
  const pending = new Map();

  window.addEventListener('message', function (ev) {
    if (ev.source !== window) return;
    const d = ev.data;
    if (!d || d.__m3u8dl_gm_res !== 1) return;
    const slot = pending.get(d.id);
    if (!slot) return;
    pending.delete(d.id);
    clearTimeout(slot.timer);

    const res = d.res || {};
    if (!res.ok) {
      const err = new Error(res.error || 'GM_xmlhttpRequest 失败');
      err.status = res.status || 0;
      if (typeof slot.opts.onerror === 'function') slot.opts.onerror(err);
      return;
    }
    const out = {
      status: res.status,
      statusText: res.statusText || '',
      responseText: res.text || '',
      response: res.text || '',
      responseHeaders: res.headers || '',
      finalUrl: res.finalUrl || slot.opts.url,
      readyState: 4,
    };
    if (typeof slot.opts.onload === 'function') slot.opts.onload(out);
    if (typeof slot.opts.onloadend === 'function') slot.opts.onloadend(out);
  }, false);

  window.GM_xmlhttpRequest = function (opts) {
    opts = opts || {};
    const ms = Math.max(1000, Number(opts.timeout) || 20000);
    const url = String(opts.url || '');

    // 同源请求就地发：页面上下文自带 Cookie 和 Referer，比绕后台更接近油猴的行为
    let sameOrigin = false;
    try { sameOrigin = new URL(url, location.href).origin === location.origin; } catch (_) { }

    if (sameOrigin) {
      const ctl = new AbortController();
      const timer = setTimeout(() => ctl.abort(), ms);
      const headers = {};
      for (const [k, v] of Object.entries(opts.headers || {})) {
        if (v == null) continue;
        const key = String(k).toLowerCase();
        // 这几个浏览器不许脚本改，设了也是被丢掉，干脆不设
        if (key === 'user-agent' || key === 'referer' || key === 'cookie' || key === 'host') continue;
        headers[k] = String(v);
      }
      const init = {
        method: String(opts.method || 'GET').toUpperCase(),
        headers,
        signal: ctl.signal,
        credentials: opts.anonymous ? 'omit' : 'include',
      };
      if (init.method !== 'GET' && init.method !== 'HEAD' && opts.data != null) init.body = String(opts.data);

      fetch(url, init)
        .then(res => res.text().then(text => ({ res, text })))
        .then(({ res, text }) => {
          clearTimeout(timer);
          const out = {
            status: res.status, statusText: res.statusText,
            responseText: text, response: text,
            responseHeaders: '', finalUrl: res.url, readyState: 4,
          };
          if (typeof opts.onload === 'function') opts.onload(out);
          if (typeof opts.onloadend === 'function') opts.onloadend(out);
        })
        .catch(err => {
          clearTimeout(timer);
          // 和跨域那条走一样的出口：有 ontimeout 就先给超时，别统一塞成 onerror
          if (err && err.name === 'AbortError') {
            const e = new Error('GM_xmlhttpRequest 超时');
            if (typeof opts.ontimeout === 'function') opts.ontimeout(e);
            else if (typeof opts.onerror === 'function') opts.onerror(e);
            return;
          }
          if (typeof opts.onerror === 'function') opts.onerror(err);
        });
      return;
    }

    const id = 'gm' + (++seq) + '_' + Math.random().toString(36).slice(2, 8);

    const timer = setTimeout(() => {
      const slot = pending.get(id);
      if (!slot) return;
      pending.delete(id);
      const err = new Error('GM_xmlhttpRequest 超时');
      err.status = 0;
      if (typeof opts.ontimeout === 'function') opts.ontimeout(err);
      else if (typeof opts.onerror === 'function') opts.onerror(err);
    }, ms);

    pending.set(id, { opts, timer });

    try {
      window.postMessage({
        __m3u8dl_gm: 1,
        id,
        req: {
          method: opts.method || 'GET',
          url,
          headers: opts.headers || null,
          data: opts.data == null ? '' : String(opts.data),
          timeout: ms,
          anonymous: !!opts.anonymous,
        },
      }, '*');
    } catch (e) {
      pending.delete(id);
      clearTimeout(timer);
      if (typeof opts.onerror === 'function') opts.onerror(e);
    }
  };
})();
