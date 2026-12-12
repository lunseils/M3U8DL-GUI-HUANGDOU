// ==UserScript==
// @name         2048短剧v17.15
// @namespace    http://tampermonkey.net/
// @version      17.15
// @description  2048ai.vip 短剧：抓 m3u8 + 自动去广告（v17.15：CDN 裸地址改写成解码代理地址，修复推送后清单 403 无法下载）
// @author       You
// @match        *://2048ai.vip/*
// @match        *://*.2048ai.vip/*
// @grant        GM_xmlhttpRequest
// @grant        GM_setValue
// @grant        GM_getValue
// @grant        GM_registerMenuCommand
// @connect      2048ai.vip
// @run-at       document-start
// ==/UserScript==

(function () {
    'use strict';

    const IS_IFRAME = (function () {
        try { return window.top !== window.self; } catch (e) { return true; }
    })();
    if (IS_IFRAME) return;

    // ★v17.12 保存一份原生定时器：既防止"广告加速"把自己的轮询也加速成 30ms，
    // 也保证脚本内部轮询节奏稳定。
    const nativeSetTimeout = window.setTimeout.bind(window);
    const nativeSetInterval = window.setInterval.bind(window);
    const nativeClearInterval = window.clearInterval.bind(window);

    // ==================== 配置 ====================
    const CONFIG = {
        EPISODE_WAIT_MS: 20000,        // 无广告时单集最长等待
        EPISODE_WAIT_AD_MS: 26000,     // 有 pre-roll 广告时单集最长等待
        EPISODE_POLL_MS: 60,
        SETTLE_MS: 800,                // 抓到首个 m3u8 后再等多久，收集同集其它清晰度
        SETTLE_MAX_MS: 2600,           // settle 的硬上限
        HIDE_PREROLL_AFTER: 3000,      // 广告 3s 还没自己消失 → CSS 隐藏（不删节点）
        RETRY_ON_TIMEOUT: 1,           // 单集失败重试次数（0 = 不重试）
        SEGMENT_TIMEOUT_MS: 1500,
        SEGMENT_POLL_MS: 30,
        POPUP_AD_INTERVAL: 500,
        POPUP_AD_THROTTLE: 200,
        SKIP_CLICK_INTERVAL_MS: 180,   // 反复点"跳过广告"的节流
        // ★v17.14 清单直取：详情接口一次返回整部剧的 m3u8，不必逐集点播放等 pre-roll
        API_BASE: 'https://mdaiapi.2346dv1m.work/api/v1',
        API_TIMEOUT_MS: 12000,
        // ★v17.15 CDN 裸地址（/jpd/xxx.m3u8）没有鉴权参数，直连必 403；
        // 站点播放器会先过「解码代理」换来带 auth_key 的清单，这里照抄同一规则。
        REWRITE_PROXY: true,
        M3U8_PROXY: 'https://gwbe.jw5cqzrc.work/api/resource-pool/m3u8/decode/by/path',
        M3U8_PREVIEW_PROXY: 'https://mdaiapi.2346dv1m.work/api/v1/m3u8/proxy',
        RENDER_EVERY_N: 3,
        RESTORE_ORIGINAL_EP: true,
        ACCEL_AD_TIMER: true,
        ACCEL_TIMER_MIN: 500,
        ACCEL_TIMER_MAX: 1500,
        ACCEL_TIMER_FAST: 30,

        TXT_NAMING: 'title-ep',
        M3U8_TXT_FORMAT: 'fluent',
        M3U8_FIELDS: ['name', 'url', 'full-request'],
        M3U8_FIELD_SEP: '#',
        OUTPUT_EXT: '.txt',
        M3U8_OUTPUT_SUFFIX: '_m3u8',
        PAD_WIDTH: 2,
        SAVE_DIR: 'E:/Downloads',
        EMBED_REFERER: true,
        EMBED_USER_AGENT: true,
        USER_AGENT: navigator.userAgent || 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/154.0.0.0 Safari/537.36',
        EMBED_COOKIE: true,
        EMBED_ORIGIN: true,
        EMBED_CDN_AUTH: false,
    };

    let isRunning = false;
    const state = { shouldStop: false, currentEp: 0, currentCrawlEp: 0 };

    // ==================== 基础工具 ====================
    const sleep = ms => new Promise(r => nativeSetTimeout(r, ms));

    function escapeHtml(s) {
        return String(s == null ? '' : s).replace(/[&<>"']/g, c => ({
            '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;'
        }[c]));
    }
    function escapeCmdArg(s) { return String(s == null ? '' : s).replace(/"/g, '\\"'); }
    function pad(n) { return String(n).padStart(CONFIG.PAD_WIDTH, '0'); }

    function sanitizeFilename(name) {
        if (!name) return 'untitled';
        let s = String(name).replace(/[<>:"/\\|?*\x00-\x1F]/g, '_').replace(/\s+/g, ' ')
            .replace(/^[\s.]+|[\s.]+$/g, '').trim();
        if (/^(CON|PRN|AUX|NUL|COM\d|LPT\d)$/i.test(s)) s = '_' + s;
        if (s.length > 80) s = s.slice(0, 80).trim();
        return s || 'untitled';
    }
    function isM3u8Url(url) { return /\.m3u8(?:\?|#|$)/i.test(url || ''); }

    function detectQuality(url, index) {
        if (!url) return '';
        const m1 = url.match(/(\d{3,4})[pP](?:\.m3u8|\?|\/|$)/);
        if (m1) return m1[1] + 'p';
        const m2 = url.match(/[_\-/](1080|720|540|480|360)(?:[_\-/.]|$)/);
        if (m2) return m2[1] + 'p';
        // ★v17.12 补上常见码率命名，如 1000k / 2000kbps
        const m3 = url.match(/[_\-/](\d{3,4})k(?:bps)?(?:[_\-/.]|$)/i);
        if (m3) return m3[1] + 'k';
        return index > 0 ? ('v' + (index + 1)) : '';
    }

    function copyToClipboard(text) {
        if (navigator.clipboard?.writeText) return navigator.clipboard.writeText(text);
        return new Promise((resolve, reject) => {
            const ta = document.createElement('textarea');
            ta.value = text;
            ta.style.cssText = 'position:fixed;top:-1000px;left:-1000px;opacity:0;';
            document.body.appendChild(ta); ta.select();
            try { document.execCommand('copy'); resolve(); } catch (e) { reject(e); }
            document.body.removeChild(ta);
        });
    }

    function getCurrentCookies() { try { return document.cookie || ''; } catch { return ''; } }
    function getCurrentOrigin() { return location.origin; }
    function getCdnAuthFieldValue() { return ''; }
    // ★ 完整请求：请求行 + 全部请求头（供 Fluent-M3U8 第 6 列使用）
    function getFullRequest(url, referer) {
        const parts = [];
        let u = null;
        try { u = new URL(url || location.href, location.href); } catch (e) {}
        parts.push('GET ' + (u ? u.href : (url || '')) + ' HTTP/1.1');
        if (u) parts.push('Host: ' + u.host);
        parts.push('Referer: ' + (referer || location.href));
        try { parts.push('User-Agent: ' + (CONFIG.USER_AGENT || navigator.userAgent || '')); } catch (e) {}
        try { const ck = document.cookie || ''; if (ck) parts.push('Cookie: ' + ck); } catch (e) {}
        try { parts.push('Origin: ' + location.origin); } catch (e) {}
        // 浏览器指纹头（荔枝/柚子具备）
        try {
            if (typeof getFingerprintHeaders === 'function') {
                const fp = getFingerprintHeaders(url);
                for (const k in fp) { if (fp[k] != null && fp[k] !== '') parts.push(k + ': ' + fp[k]); }
            }
        } catch (e) {}
        // CDN 认证头（橙果/黄瓜/黄果具备）
        try {
            if (typeof getCdnAuth === 'function') {
                const a = getCdnAuth();
                if (a && a.key && a.value) parts.push(a.key + ': ' + a.value);
            }
        } catch (e) {}
        return parts.join('; ');
    }



    function buildM3u8Line(name, url, referer) {
        const fieldMap = {
            name: name || 'video', url,
            referer: CONFIG.EMBED_REFERER ? (referer || location.href) : '',
            ua: CONFIG.EMBED_USER_AGENT ? CONFIG.USER_AGENT : '',
            cookie: CONFIG.EMBED_COOKIE ? getCurrentCookies() : '',
            'full-request': getFullRequest(url, referer),
        };
        return (CONFIG.M3U8_FIELDS || ['name', 'url'])
            .map(k => fieldMap[k] != null ? String(fieldMap[k]) : '')
            .join(CONFIG.M3U8_FIELD_SEP || '#');
    }

    // ==================== URL / 路由解析 ====================
    const EPISODE_RE = /\/short-dramas\/(\d+)\/episodes\/(\d+)/;

    function parseEpisodeInfo(href) {
        if (!href) return null;
        const m = String(href).match(EPISODE_RE);
        if (!m) return null;
        return { dramaId: m[1], episode: parseInt(m[2], 10) };
    }
    function getCurrentDramaId() { const i = parseEpisodeInfo(location.pathname); return i ? i.dramaId : null; }
    function getCurrentEpisode() { const i = parseEpisodeInfo(location.pathname); return i ? i.episode : 0; }
    function getUrlPrefix() {
        const m = location.pathname.match(/^(.*?)\/short-dramas\/\d+\/episodes\/\d+/);
        return m ? m[1] : '/media';
    }
    function buildEpisodeUrl(dramaId, ep) {
        return location.origin + getUrlPrefix() + '/short-dramas/' + dramaId + '/episodes/' + ep;
    }

    // ==================== 播放地址改写（★v17.15） ====================
    // 详情接口给的是 CDN 裸地址（…/jpd/2026…/xxx.m3u8）。这类地址不带任何鉴权参数，
    // 直接请求必得 403（实测：UA / Referer / Origin 任意组合、甚至真实浏览器顶层导航均 403，
    // 同域图片却是 200 —— 说明不是防盗链，而是该路径只能经解码代理取）。
    // 站点播放器（assets/videoPlayback-*.js）的做法是改写成：
    //   /api/resource-pool/m3u8/decode/by/path?path=<去掉前导斜杠的路径>
    // 代理返回的清单里分片已带 auth_key，落到签名 CDN，可直连下载。
    function toPlayableUrl(raw) {
        if (!raw || typeof raw !== 'string') return raw;
        if (!CONFIG.REWRITE_PROXY) return raw;

        const viaProxy = p => (/^short-drama-preview\//i.test(p)
            ? CONFIG.M3U8_PREVIEW_PROXY
            : CONFIG.M3U8_PROXY) + '?path=' + encodeURIComponent(p);

        // 接口偶尔直接给相对路径（jpe/…）。这种情况绝不能拿去和播放页碰成
        // /media/short-dramas/355/jpe/… —— 拼出来的地址连前缀规则都对不上。
        const bare = raw.replace(/^\/+/, '');
        if (/^(?:jp[a-z]|short-drama-preview)\/[^\s?]*\.m3u8$/i.test(bare)) return viaProxy(bare);

        let u;
        try { u = new URL(raw, location.href); } catch (e) { return raw; }

        const p = u.pathname || '';
        if (/\/api\/v1\/m3u8\/proxy$/i.test(p)) return raw;       // 已经是预览代理地址
        if (/\/m3u8\/decode\/by\/path$/i.test(p)) return raw;     // 已经是解码代理地址

        const path = p.replace(/^\/+/, '');
        if (!path || !/\.m3u8$/i.test(path)) return raw;
        if (/^short-drama-preview\//i.test(path)) return viaProxy(path);

        // 与站点判定一致：媒体路径（jpd/jpe/jpf/jpg）且本身不带 query 的裸地址才需要改写
        if (!/^jp[a-z]\//i.test(path) || u.search) return raw;
        return viaProxy(path);
    }

    // ==================== ★v17.14 清单直取 ====================
    // 站点详情接口一次返回整部剧的 videoUrl；走它就不用逐集点播放、不必等 pre-roll 广告。
    // 油猴用原生 GM_xmlhttpRequest；扩展里 gm-shim 会转成后台 fetch（不受 CORS 限制）。
    function gmGetText(url, timeoutMs) {
        return new Promise((resolve, reject) => {
            let done = false;
            const finish = (ok, value) => { if (done) return; done = true; ok ? resolve(value) : reject(value); };
            try {
                GM_xmlhttpRequest({
                    method: 'GET', url, timeout: timeoutMs || CONFIG.API_TIMEOUT_MS,
                    onload: r => {
                        const st = r && Number(r.status);
                        if (st >= 200 && st < 300) finish(true, String((r && r.responseText) || ''));
                        else finish(false, new Error('接口 HTTP ' + st));
                    },
                    onerror: e => finish(false, new Error((e && e.error) || (e && e.message) || '接口请求失败')),
                    ontimeout: () => finish(false, new Error('接口请求超时')),
                });
            } catch (e) { finish(false, e); }
        });
    }

    async function fetchPlaylist(dramaId) {
        if (!dramaId) return null;
        const api = CONFIG.API_BASE + '/short-dramas/' + encodeURIComponent(dramaId) + '?productId=1';
        let json;
        try {
            const text = await gmGetText(api);
            json = JSON.parse(text);
            if (!json || json.code !== 200 || !json.data) throw new Error('返回格式异常');
        } catch (e) {
            console.log('[2048ai] 清单接口不可用，回退逐集抓取：' + ((e && e.message) || e));
            return null;
        }

        const episodes = Array.isArray(json.data.episodes) ? json.data.episodes : [];
        // 接口里偶发相对地址（如 jpf/2026.../x.m3u8）。用同剧任意一条绝对地址取媒体域名，
        // 否则相对地址会被插件按「当前播放页」解析，推出一条根本打不开的链接。
        let mediaBase = '';
        for (const e of episodes) {
            try {
                const u = new URL(String((e && e.videoUrl) || ''));
                if (u.protocol === 'https:' || u.protocol === 'http:') { mediaBase = u.origin + '/'; break; }
            } catch (_) { }
        }
        const seen = new Set();
        const results = [];
        for (const e of episodes) {
            const ep = Number(e && e.episodeNo);
            let videoUrl = String((e && e.videoUrl) || '');
            if (videoUrl && mediaBase && !/^https?:\/\//i.test(videoUrl)) {
                try { videoUrl = new URL(videoUrl, mediaBase).href; } catch (_) { }
            }
            if (!Number.isInteger(ep) || ep <= 0 || seen.has(ep) || !isM3u8Url(videoUrl)) continue;
            seen.add(ep);
            results.push({
                url: buildEpisodeUrl(dramaId, ep),
                title: '第' + ep + '集',
                dateText: '', timestamp: ep,
                epInfo: { start: ep, end: ep },
                baseTitle: cleanDramaTitle(json.data.title || '') || ('短剧' + dramaId),
                videos: [toPlayableUrl(videoUrl)],
            });
        }
        if (!results.length) {
            console.log('[2048ai] 清单接口没有可用 m3u8，回退逐集抓取');
            return null;
        }
        results.sort((a, b) => a.epInfo.start - b.epInfo.start);
        return results;
    }

    // ==================== m3u8 收集器 ====================
    const TRACKER = { byEp: new Map(), onChange: null, dramaId: null };

    function trackerCheckDrama() {
        const cur = getCurrentDramaId();
        if (cur && cur !== TRACKER.dramaId) {
            TRACKER.byEp.clear();
            TRACKER.dramaId = cur;
        }
        return cur;
    }

    function trackerAddByEpisode(ep, rawUrl) {
        if (!ep || !rawUrl || typeof rawUrl !== 'string') return;
        if (/^blob:|^data:|^about:|^chrome/i.test(rawUrl)) return;
        if (!/\.m3u8(\?|#|$)/i.test(rawUrl)) return;

        trackerCheckDrama();

        let abs = rawUrl;
        try { abs = new URL(rawUrl, location.href).href; } catch (e) {}
        abs = toPlayableUrl(abs);
        // ★v17.12 去掉纯 #片段，避免同一条地址因 fragment 不同被算两条
        const key = abs.split('#')[0];

        let set = TRACKER.byEp.get(ep);
        if (!set) { set = new Set(); TRACKER.byEp.set(ep, set); }
        for (const u of set) { if (u.split('#')[0] === key) return; }

        set.add(key);
        console.log('[2048ai] ✚ 第' + ep + '集 m3u8:', key);
        if (TRACKER.onChange) TRACKER.onChange();
    }

    // ==================== Hook ====================
    (function installHooks() {
        const onUrl = (url) => {
            if (!url || typeof url !== 'string') return;
            if (!/\.m3u8/i.test(url)) return;
            let ep = state.currentCrawlEp;
            if (!ep) {
                const info = parseEpisodeInfo(location.pathname);
                ep = info ? info.episode : 0;
            }
            if (ep) trackerAddByEpisode(ep, url);
        };

        try {
            const _fetch = window.fetch;
            if (typeof _fetch === 'function') {
                const _str = _fetch.toString();
                const wrapped = function () {
                    try {
                        const a0 = arguments[0];
                        const u = typeof a0 === 'string' ? a0 : (a0 && a0.url);
                        if (u) onUrl(u);
                    } catch (e) {}
                    return _fetch.apply(this, arguments);
                };
                try { wrapped.toString = () => _str; } catch (e) {}
                try { Object.defineProperty(wrapped, 'name', { value: 'fetch', configurable: true }); } catch (e) {}
                window.fetch = wrapped;
            }
        } catch (e) {}

        try {
            const _open = XMLHttpRequest.prototype.open;
            const _str = _open.toString();
            const wrapped = function (m, url) {
                try { if (url) onUrl(url); } catch (e) {}
                return _open.apply(this, arguments);
            };
            try { wrapped.toString = () => _str; } catch (e) {}
            XMLHttpRequest.prototype.open = wrapped;
        } catch (e) {}

        try {
            const desc = Object.getOwnPropertyDescriptor(HTMLMediaElement.prototype, 'src');
            if (desc && desc.set && desc.configurable) {
                const _set = desc.set;
                Object.defineProperty(HTMLMediaElement.prototype, 'src', {
                    configurable: true, enumerable: desc.enumerable, get: desc.get,
                    set: function (v) { try { if (v) onUrl(v); } catch (e) {} return _set.call(this, v); }
                });
            }
        } catch (e) {}

        try {
            const desc = Object.getOwnPropertyDescriptor(HTMLSourceElement.prototype, 'src');
            if (desc && desc.set && desc.configurable) {
                const _set = desc.set;
                Object.defineProperty(HTMLSourceElement.prototype, 'src', {
                    configurable: true, enumerable: desc.enumerable, get: desc.get,
                    set: function (v) { try { if (v) onUrl(v); } catch (e) {} return _set.call(this, v); }
                });
            }
        } catch (e) {}

        try {
            const _setAttr = Element.prototype.setAttribute;
            const _str = _setAttr.toString();
            const wrapped = function (name, value) {
                try {
                    if ((name === 'src' || name === 'data-src') && typeof value === 'string' && /\.m3u8/i.test(value)) onUrl(value);
                } catch (e) {}
                return _setAttr.apply(this, arguments);
            };
            try { wrapped.toString = () => _str; } catch (e) {}
            Element.prototype.setAttribute = wrapped;
        } catch (e) {}

        try {
            const _play = HTMLMediaElement.prototype.play;
            HTMLMediaElement.prototype.play = function () {
                try { if (this.src) onUrl(this.src); if (this.currentSrc) onUrl(this.currentSrc); } catch (e) {}
                return _play.apply(this, arguments);
            };
        } catch (e) {}

        window.__duanjuScanMedia = function () {
            try {
                document.querySelectorAll('video, source').forEach(el => {
                    const src = el.src || el.getAttribute('src') || el.getAttribute('data-src');
                    if (src) onUrl(src);
                });
            } catch (e) {}
        };

        console.log('[2048ai] ✅ Hook 已安装 (v17.14)');
    })();

    // ==================== 广告倒计时加速 ====================
    (function installAdTimerAccel() {
        if (!CONFIG.ACCEL_AD_TIMER) return;
        const _st = window.setTimeout;
        const _si = window.setInterval;
        const _str_st = _st.toString();
        const _str_si = _si.toString();

        // ★v17.12 不再要求 isRunning：pre-roll 一出现就加速，否则页面初次加载的
        // 那一轮广告倒计时完全不受影响（这是"广告一直跳过不掉"的另一半原因）。
        function isAdActive() {
            try { return !!document.querySelector('.v32-preroll'); } catch (e) { return false; }
        }
        function shouldAccel(delay) {
            return typeof delay === 'number' &&
                delay >= CONFIG.ACCEL_TIMER_MIN &&
                delay <= CONFIG.ACCEL_TIMER_MAX;
        }

        const wSt = function (fn, delay) {
            try {
                if (shouldAccel(delay) && isAdActive()) {
                    return _st.call(this, fn, CONFIG.ACCEL_TIMER_FAST);
                }
            } catch (e) {}
            return _st.apply(this, arguments);
        };
        try { wSt.toString = () => _str_st; } catch (e) {}
        window.setTimeout = wSt;

        const wSi = function (fn, delay) {
            try {
                if (shouldAccel(delay) && isAdActive()) {
                    return _si.call(this, fn, CONFIG.ACCEL_TIMER_FAST);
                }
            } catch (e) {}
            return _si.apply(this, arguments);
        };
        try { wSi.toString = () => _str_si; } catch (e) {}
        window.setInterval = wSi;

        console.log('[2048ai] ⏩ 广告倒计时加速已启用 (v17.14)');
    })();

    // ==================== ★v17.12 广告统一用 CSS 隐藏 ====================
    // 为什么要改：站点是 Vue 3 应用，.v32-preroll / 各种 ad 容器都在 Vue 的
    // vdom 里。用 el.remove() 删掉后 Vue 仍持有该节点，下一次 patch 会执行
    // insertBefore/removeChild 指向已脱离文档的节点 → 抛错 → 组件渲染链断掉
    // → 播放器里的 <video>(v-if) 永远不挂载 → 不请求 m3u8 → 每集都超时。
    // 所以：只 display:none!important，节点留在 DOM 里给 Vue 用。
    const HIDDEN_CLASS = 'duanju-ad-hidden';

    function ensureAdStyle() {
        if (document.getElementById('duanju-ad-style')) return;
        try {
            const st = document.createElement('style');
            st.id = 'duanju-ad-style';
            st.textContent = '.' + HIDDEN_CLASS +
                '{display:none!important;visibility:hidden!important;pointer-events:none!important;}';
            (document.head || document.documentElement).appendChild(st);
        } catch (e) {}
    }

    function safeHide(el, tag) {
        if (!el || el.nodeType !== 1) return false;
        try { if (el.classList.contains(HIDDEN_CLASS)) return false; } catch (e) { return false; }
        ensureAdStyle();
        try { el.classList.add(HIDDEN_CLASS); } catch (e) { return false; }
        try { el.setAttribute('data-duanju-hidden', tag || 'ad'); } catch (e) {}
        return true;
    }

    function simulateClick(el) {
        if (!el) return;
        const opt = { bubbles: true, cancelable: true, view: window };
        try { el.dispatchEvent(new PointerEvent('pointerdown', opt)); } catch (e) {}
        try { el.dispatchEvent(new MouseEvent('mousedown', opt)); } catch (e) {}
        try { el.dispatchEvent(new PointerEvent('pointerup', opt)); } catch (e) {}
        try { el.dispatchEvent(new MouseEvent('mouseup', opt)); } catch (e) {}
        try { el.click(); } catch (e) {}
    }

    function forceClickSkip(el) {
        if (!el) return false;
        try { el.removeAttribute('disabled'); } catch (e) {}
        try { el.disabled = false; } catch (e) {}
        try { el.style.pointerEvents = 'auto'; } catch (e) {}
        try { el.classList.remove('disabled', 'is-disabled'); } catch (e) {}

        let cx = 0, cy = 0;
        try {
            const r = el.getBoundingClientRect();
            cx = r.left + r.width / 2;
            cy = r.top + r.height / 2;
        } catch (e) {}
        const baseOpt = { bubbles: true, cancelable: true, view: window, clientX: cx, clientY: cy, screenX: cx, screenY: cy };

        try {
            if (typeof Touch !== 'undefined') {
                const touch = new Touch({ identifier: Date.now(), target: el, clientX: cx, clientY: cy, pageX: cx, pageY: cy, screenX: cx, screenY: cy });
                el.dispatchEvent(new TouchEvent('touchstart', { bubbles: true, cancelable: true, touches: [touch], targetTouches: [touch], changedTouches: [touch] }));
                el.dispatchEvent(new TouchEvent('touchend', { bubbles: true, cancelable: true, touches: [], targetTouches: [], changedTouches: [touch] }));
            }
        } catch (e) {}

        try { el.dispatchEvent(new PointerEvent('pointerdown', { ...baseOpt, pointerId: 1, pointerType: 'touch', isPrimary: true, button: 0, buttons: 1 })); } catch (e) {}
        try { el.dispatchEvent(new PointerEvent('pointerup',   { ...baseOpt, pointerId: 1, pointerType: 'touch', isPrimary: true, button: 0, buttons: 0 })); } catch (e) {}
        try { el.dispatchEvent(new MouseEvent('mousedown', { ...baseOpt, button: 0, buttons: 1 })); } catch (e) {}
        try { el.dispatchEvent(new MouseEvent('mouseup',   { ...baseOpt, button: 0, buttons: 0 })); } catch (e) {}
        try { el.dispatchEvent(new MouseEvent('click',     { ...baseOpt, button: 0, buttons: 0 })); } catch (e) {}
        try { el.click(); } catch (e) {}
        try { if (typeof el.onclick === 'function') el.onclick(new MouseEvent('click', { ...baseOpt, button: 0 })); } catch (e) {}
        return true;
    }

    const _vueSkipCache = new WeakSet();

    function tryVueSkipPreroll() {
        const pre = document.querySelector('.v32-preroll');
        if (!pre) return false;
        let success = false;
        const candidates = [pre];
        try { pre.querySelectorAll('*').forEach(el => candidates.push(el)); } catch (e) {}
        // ★v17.12 顺手把播放器容器也纳入（showPreroll 可能挂在父组件上）
        try {
            const player = document.querySelector('.portrait-video-player');
            if (player) candidates.push(player);
        } catch (e) {}

        for (const el of candidates) {
            let vue = null;
            try { vue = el.__vueParentComponent || el.__vue__ || null; } catch (e) {}
            if (!vue) continue;
            if (_vueSkipCache.has(vue)) continue;

            const states = [];
            try { if (vue.setupState) states.push(['setup', vue.setupState]); } catch (e) {}
            try { if (vue.ctx)        states.push(['ctx',   vue.ctx]); } catch (e) {}
            try { if (vue.proxy)      states.push(['proxy', vue.proxy]); } catch (e) {}

            for (const [label, st] of states) {
                let keys = [];
                try { keys = Object.keys(st); } catch (e) { continue; }
                for (const k of keys) {
                    if (typeof k !== 'string' || k.startsWith('_')) continue;
                    let v;
                    try { v = st[k]; } catch (e) { continue; }
                    if (typeof v === 'function') continue;
                    if (/preroll/i.test(k) && v !== false) {
                        try { st[k] = false; success = true; } catch (e) {}
                    }
                }
            }

            try {
                const methods = (vue.$options && vue.$options.methods) || {};
                for (const k of Object.keys(methods)) {
                    if (/skip.*ad|close.*ad|hide.*ad|dismiss|finish.*ad|skipPreroll|closePreroll/i.test(k)) {
                        try { methods[k].call(vue.proxy || vue); success = true; } catch (e) {}
                    }
                }
            } catch (e) {}

            if (success) _vueSkipCache.add(vue);
        }
        return success;
    }

    // ★v17.12 原 hardRemovePreroll() 的替代品：绝不删节点，只隐藏
    function dismissPreroll(alsoHide) {
        const pre = document.querySelector('.v32-preroll');
        if (!pre) return false;

        // 1) 真点"跳过广告"（display:none 的元素 .click() 依然有效）
        try {
            const skipBtn = pre.querySelector('.v32-preroll__skip, [class*="preroll"] [class*="skip"]');
            if (skipBtn) forceClickSkip(skipBtn);
        } catch (e) {}
        try { tryVueSkipPreroll(); } catch (e) {}

        if (!alsoHide) return false;

        // 2) 视觉隐藏，保留节点
        const changed = safeHide(pre, 'preroll');

        // 3) 把 is-media-hidden 摘掉，video 一挂载就能看见
        try {
            document.querySelectorAll('.portrait-video-player.is-media-hidden').forEach(el => {
                try { el.classList.remove('is-media-hidden'); } catch (e) {}
            });
        } catch (e) {}

        // 4) 已有 video 就直接播
        try {
            document.querySelectorAll('video').forEach(v => {
                try {
                    if (v.paused && (v.src || v.currentSrc)) {
                        const p = v.play();
                        if (p && p.catch) p.catch(() => {});
                    }
                } catch (e) {}
            });
        } catch (e) {}

        if (changed) console.log('[2048ai] 🙈 pre-roll 已 CSS 隐藏（节点保留，Vue 不会崩）');
        return changed;
    }

    // ==================== 弹窗类广告（同样是隐藏，不是删除） ====================
    const HARD_AD_SELECTORS = [
        '[data-testid="short-drama-countdown-ad"]',
        '[data-testid*="countdown-ad"]',
        '[class*="countdown-ad"]',
        '[class*="floating-icon-ad"]',
        '[class*="home-bottom-popup"]',
        '[class*="return-home-modal"]',
        'aside[aria-label*="推广"]',
        'aside[aria-label*="广告"]',
        '[aria-label*="推广入口"]',
        '[aria-label*="广告入口"]',
        '[class*="v32-placement"]',
        // ★v17.13 恢复 v32-list-footer：从站点前端包 AdV32ListFooter 组件确认，
        // 它只渲染 R10 banner + R09 icon 两个广告位，没有"加载更多集数"逻辑
        // （那个是 .short-drama-home__load-more，不受影响）。v17.12 的移除是误判。
        '[class*="v32-list-footer"]',
        // ★v17.13 真站开发者调试补齐：以下节点在首页/播放页可见，旧规则一条都没命中，
        // 只写 CSS 隐藏、节点留在 DOM 里给 Vue 用（v17.12 的教训）。
        'section[aria-label*="Banner 广告"]',
        '[class*="v32-banner"]',
        '[class*="v32-feed-slot"]',
        '[class*="sandboxed-ad-html"]',   // 广告 iframe（srcdoc）
        '[class*="between-ad"]',
        '[class*="return-home-top-ad"]',
        '[class*="app-download-backdrop"]',
        '[class*="app-download-prompt"]',
    ];
    const SOFT_AD_SELECTORS = [
        '[class*="popup-ad"]', '[class*="ad-popup"]', '[class*="ad-modal"]',
        '[class*="ad-overlay"]', '[class*="ad-banner"]', '[class*="ad-wrapper"]',
        '[id*="ad-popup"]', '[id*="ad-modal"]', '[id*="ad-overlay"]',
        '[data-testid*="ad-modal"]', '[data-testid*="ad-popup"]', '[data-testid*="ad-overlay"]',
    ];
    const PROTECT_SELECTORS = [
        '#duanju-panel', '#duanju-ctxmenu',
        '.video-js', '.portrait-video-player',
        '.short-drama-player-view__titlebar', '.episode-selector',
        'header', 'nav', 'footer',
        '.v32-preroll',
    ];

    function isProtected(el) {
        if (!el) return true;
        for (const sel of PROTECT_SELECTORS) {
            try { if (el.closest(sel)) return true; } catch (e) {}
        }
        return false;
    }

    function hidePopupAds() {
        let hidden = 0;
        const tryHide = (el) => {
            if (!el) return;
            try { if (el.closest('.v32-preroll')) return; } catch (e) {}
            if (isProtected(el)) return;
            if (safeHide(el, 'popup')) hidden++;
        };
        for (const sel of HARD_AD_SELECTORS) {
            try { document.querySelectorAll(sel).forEach(tryHide); } catch (e) {}
        }
        for (const sel of SOFT_AD_SELECTORS) {
            try { document.querySelectorAll(sel).forEach(tryHide); } catch (e) {}
        }
        if (hidden > 0) console.log('[2048ai] 🧹 隐藏 ' + hidden + ' 个弹窗广告元素');
        return hidden;
    }

    let _popupAdTimer = null;
    let _popupAdObserver = null;
    let _popupAdScanScheduled = false;

    function schedulePopupAdScan() {
        if (_popupAdScanScheduled) return;
        _popupAdScanScheduled = true;
        nativeSetTimeout(() => {
            _popupAdScanScheduled = false;
            hidePopupAds();
        }, CONFIG.POPUP_AD_THROTTLE || 200);
    }

    function startPopupAdWatcher() {
        hidePopupAds();
        if (!_popupAdTimer) {
            _popupAdTimer = nativeSetInterval(hidePopupAds, CONFIG.POPUP_AD_INTERVAL || 500);
        }
        if (!_popupAdObserver) {
            try {
                _popupAdObserver = new MutationObserver((mutations) => {
                    for (const m of mutations) {
                        if (m.addedNodes && m.addedNodes.length > 0) {
                            schedulePopupAdScan();
                            return;
                        }
                    }
                });
                _popupAdObserver.observe(document.documentElement || document.body, {
                    childList: true, subtree: true,
                });
            } catch (e) {}
        }
        console.log('[2048ai] 🛡️ 弹窗广告监控已启动（CSS 隐藏模式）');
    }

    // ==================== 剧集标题提取（★v17.12 修正） ====================
    // 站点标题形如：
    //   2048原创巨作 - 金麟岂是池中物 · 第21集 金麟岂是池中物：第二十一集
    //   episode 按钮 title="金麟岂是池中物：第一集"（中文数字，原正则 \d+ 匹配不到）
    //   related alt="2048原创短剧  - blg牛逼"（注意是双空格）
    const EP_MARK_RE = /[\s·\-–—|（(]*第\s*[0-9零〇一二三四五六七八九十百千]+\s*[集话期]/u;

    function cleanDramaTitle(raw) {
        let t = String(raw || '').replace(/\s+/g, ' ').trim();
        if (!t) return '';
        // 站名前缀
        t = t.replace(/^2048\s*(?:原创)?\s*(?:短剧|巨作|剧场|ai)?\s*[-–—:：|]\s*/i, '');
        // 残留的集数尾巴（含中文数字）
        t = t.replace(/[\s·\-–—|:：]*第\s*[0-9零〇一二三四五六七八九十百千]+\s*[集话期][\s\S]*$/u, '');
        // 结尾标点
        t = t.replace(/[\s·\-–—|:：,，。.、]+$/u, '').trim();
        return t;
    }

    function extractDramaTitle() {
        try {
            const h1 = document.querySelector('[data-testid="player-title"]');
            if (h1 && h1.textContent) {
                const t = cleanDramaTitle(h1.textContent.split(EP_MARK_RE)[0]);
                if (t) return t;
            }
        } catch (e) {}
        try {
            const btn = document.querySelector('[data-testid^="episode-"]');
            if (btn && btn.title) {
                const t = cleanDramaTitle(btn.title.split(EP_MARK_RE)[0]);
                if (t) return t;
            }
        } catch (e) {}
        try {
            return cleanDramaTitle((document.title || '')
                .replace(/\s*[-|_·—]\s*2048ai[\s\S]*$/i, ''));
        } catch (e) { return ''; }
    }

    function collectEpisodeNumbersFromGrid() {
        const eps = new Set();
        try {
            document.querySelectorAll('[data-testid^="episode-"]').forEach(btn => {
                const m = (btn.getAttribute('data-testid') || '').match(/episode-(\d+)/);
                if (m) eps.add(parseInt(m[1], 10));
            });
        } catch (e) {}
        return eps;
    }
    function getSegmentButtons() {
        try { return Array.from(document.querySelectorAll('[data-testid^="segment-"]')); }
        catch (e) { return []; }
    }
    function getSegmentRange(testid) {
        const m = String(testid || '').match(/segment-(\d+)-(\d+)/);
        return m ? { start: parseInt(m[1], 10), end: parseInt(m[2], 10) } : null;
    }
    function findEpisodeButton(ep) {
        return document.querySelector(`[data-testid="episode-${ep}"]`);
    }

    async function extractAllEpisodeNumbers() {
        const eps = new Set();
        collectEpisodeNumbersFromGrid().forEach(n => eps.add(n));
        const segs = getSegmentButtons();
        if (segs.length <= 1) return Array.from(eps).sort((a, b) => a - b);

        console.log('[2048ai] 检测到 ' + segs.length + ' 个分段，开始遍历');
        for (const segBtn of segs) {
            if (state.shouldStop) break;
            const info = getSegmentRange(segBtn.getAttribute('data-testid'));
            if (!info) continue;
            let allHave = true;
            for (let i = info.start; i <= info.end; i++) {
                if (!eps.has(i)) { allHave = false; break; }
            }
            if (allHave) continue;

            // ★v17.12 用 .active 判断当前分段，不再依赖易失的 _currentSegmentInfo
            if (!segBtn.classList.contains('active')) simulateClick(segBtn);

            const deadline = Date.now() + CONFIG.SEGMENT_TIMEOUT_MS;
            while (Date.now() < deadline) {
                if (state.shouldStop) break;
                const now = collectEpisodeNumbersFromGrid();
                if (now.has(info.start)) { now.forEach(n => eps.add(n)); break; }
                await sleep(CONFIG.SEGMENT_POLL_MS);
            }
        }
        return Array.from(eps).sort((a, b) => a - b);
    }

    async function ensureEpisodeButtonVisible(ep) {
        let btn = findEpisodeButton(ep);
        if (btn) return btn;

        const segs = getSegmentButtons();
        for (const segBtn of segs) {
            const info = getSegmentRange(segBtn.getAttribute('data-testid'));
            if (!info || ep < info.start || ep > info.end) continue;

            // ★v17.12 原实现遇到 _currentSegmentInfo 命中就直接 sleep 30ms 返回，
            // 按钮没渲染出来就当"不存在"跳过了整集。现在统一轮询到超时。
            if (!segBtn.classList.contains('active')) simulateClick(segBtn);

            const deadline = Date.now() + CONFIG.SEGMENT_TIMEOUT_MS;
            while (Date.now() < deadline) {
                if (state.shouldStop) return null;
                btn = findEpisodeButton(ep);
                if (btn) return btn;
                await sleep(CONFIG.SEGMENT_POLL_MS);
            }
        }
        return null;
    }

    function isSpaReady() {
        try {
            return !!(document.querySelector('[data-testid^="episode-"]') ||
                      document.querySelector('[data-testid="player-title"]'));
        } catch (e) { return false; }
    }

    // ==================== 等 m3u8（★v17.12 重写） ====================
    async function waitForEpisodeM3u8(ep, timeoutMs) {
        const start = Date.now();
        const deadline = start + timeoutMs;
        const hideAt = start + CONFIG.HIDE_PREROLL_AFTER;
        let hideDone = false;
        let firstSeenAt = 0;
        let lastCount = 0;
        let lastChangeAt = 0;
        let lastSkipAt = 0;

        while (Date.now() < deadline) {
            if (state.shouldStop) return false;

            try { if (window.__duanjuScanMedia) window.__duanjuScanMedia(); } catch (e) {}

            const set = TRACKER.byEp.get(ep);
            const cnt = set ? set.size : 0;

            if (cnt > 0) {
                const now = Date.now();
                if (!firstSeenAt) { firstSeenAt = now; lastCount = cnt; lastChangeAt = now; }
                if (cnt !== lastCount) { lastCount = cnt; lastChangeAt = now; }
                // 首个 m3u8 到达后等一小段静默，把同一集的其它清晰度一起收走，
                // 避免"只抓到一条 master、variant 落到下一集"
                if ((now - lastChangeAt >= CONFIG.SETTLE_MS) || (now - firstSeenAt >= CONFIG.SETTLE_MAX_MS)) {
                    dismissPreroll(true);
                    return true;
                }
            }

            const t = Date.now();
            if (t - lastSkipAt >= CONFIG.SKIP_CLICK_INTERVAL_MS) {
                lastSkipAt = t;
                try {
                    const b = document.querySelector('.v32-preroll__skip');
                    if (b) forceClickSkip(b);
                } catch (e) {}
                try { tryVueSkipPreroll(); } catch (e) {}
            }

            if (!hideDone && Date.now() >= hideAt) {
                hideDone = true;
                if (document.querySelector('.v32-preroll')) {
                    console.log('[2048ai] ⏳ 第' + ep + '集广告 ' + (CONFIG.HIDE_PREROLL_AFTER / 1000) +
                        's 未消失 → CSS 隐藏（保留节点，继续点跳过）');
                    dismissPreroll(true);
                }
            }

            await sleep(CONFIG.EPISODE_POLL_MS);
        }

        // 超时诊断
        try {
            const pre = document.querySelector('.v32-preroll');
            const hasVideo = !!document.querySelector('video');
            const hiddenPlayer = !!document.querySelector('.portrait-video-player.is-media-hidden');
            const v = document.querySelector('video');
            const vSrc = v ? (v.src || v.currentSrc || '') : '';
            console.log('[2048ai] ⏱ 第' + ep + '集超时 | pre=' + !!pre +
                ' preHidden=' + (pre ? pre.classList.contains(HIDDEN_CLASS) : '-') +
                ' video=' + hasVideo + ' mediaHidden=' + hiddenPlayer +
                ' src=' + (vSrc ? vSrc.slice(0, 80) : '(无)'));
        } catch (e) {}
        return false;
    }

    // ==================== 命令构造 ====================
    function buildNM3u8dlreCommand(url, name, referer) {
        const saveDir = CONFIG.SAVE_DIR ? CONFIG.SAVE_DIR.replace(/\\/g, '/') : '';
        const parts = [`N_m3u8DL-RE "${escapeCmdArg(url)}"`];
        parts.push(`--save-name "${escapeCmdArg(name || 'video')}"`);
        if (saveDir) parts.push(`--save-dir "${escapeCmdArg(saveDir)}"`);
        if (CONFIG.EMBED_REFERER) parts.push(`--referer "${escapeCmdArg(referer || location.href)}"`);
        if (CONFIG.EMBED_USER_AGENT) parts.push(`-H "User-Agent: ${escapeCmdArg(CONFIG.USER_AGENT)}"`);
        if (CONFIG.EMBED_COOKIE) { const ck = getCurrentCookies(); if (ck) parts.push(`-H "Cookie: ${escapeCmdArg(ck)}"`); }
        if (CONFIG.EMBED_ORIGIN) parts.push(`-H "Origin: ${escapeCmdArg(getCurrentOrigin())}"`);
        return parts.join(' ');
    }

    // ==================== 右键菜单 ====================
    function ensureContextMenu() {
        let menu = document.getElementById('duanju-ctxmenu');
        if (menu) return menu;
        menu = document.createElement('div');
        menu.id = 'duanju-ctxmenu';
        menu.style.cssText = `position:fixed;z-index:2147483647;background:#27272a;color:#e4e4e7;border:1px solid #3f3f46;border-radius:6px;padding:4px 0;min-width:240px;box-shadow:0 10px 30px rgba(0,0,0,0.65);font:12px/1.5 ui-monospace,SFMono-Regular,Menlo,monospace;display:none;user-select:none;`;
        document.body.appendChild(menu);
        document.addEventListener('click', () => { menu.style.display = 'none'; }, true);
        document.addEventListener('contextmenu', (e) => { if (!e.target.closest('#duanju-ctxmenu')) menu.style.display = 'none'; }, true);
        document.addEventListener('scroll', () => { menu.style.display = 'none'; }, true);
        window.addEventListener('blur', () => { menu.style.display = 'none'; });
        document.addEventListener('keydown', (e) => { if (e.key === 'Escape') menu.style.display = 'none'; });
        return menu;
    }

    function showContextMenu(x, y, items) {
        const menu = ensureContextMenu();
        menu.innerHTML = items.map((it, i) => `<div class="duanju-ctx-item" data-idx="${i}" style="padding:6px 14px;cursor:pointer;white-space:nowrap;">${escapeHtml(it.label)}</div>`).join('');
        menu.style.display = 'block'; menu.style.left = '0px'; menu.style.top = '0px';
        const rect = menu.getBoundingClientRect();
        let left = x, top = y;
        if (left + rect.width > window.innerWidth - 4) left = window.innerWidth - rect.width - 8;
        if (top + rect.height > window.innerHeight - 4) top = window.innerHeight - rect.height - 8;
        if (left < 4) left = 4;
        if (top < 4) top = 4;
        menu.style.left = left + 'px'; menu.style.top = top + 'px';
        menu.querySelectorAll('.duanju-ctx-item').forEach(el => {
            el.onmouseenter = () => el.style.background = '#3f3f46';
            el.onmouseleave = () => el.style.background = 'transparent';
            el.onclick = (ev) => {
                ev.stopPropagation();
                const idx = +el.dataset.idx;
                try { items[idx].onClick(); } catch (e) { console.error(e); }
                menu.style.display = 'none';
            };
        });
    }

    function buildContextItemsForUrl(url, name, referer) {
        const filename = name + '.ts';
        return [
            { label: '📋 复制 m3u8 地址', onClick: () => copyToClipboard(url).then(() => setStatus('✅ 已复制 m3u8 地址')) },
            { label: '📋 复制文件名', onClick: () => copyToClipboard(filename).then(() => setStatus('✅ 已复制文件名')) },
            { label: '📋 复制「文件名|地址」', onClick: () => copyToClipboard(`${filename}|${url}`).then(() => setStatus('✅ 已复制')) },
            { label: '📋 复制 Fluent-M3U8 条目', onClick: () => copyToClipboard(buildM3u8Line(name, url, referer)).then(() => setStatus('✅ 已复制')) },
            { label: '📋 复制 N_m3u8DL-RE 命令', onClick: () => copyToClipboard(buildNM3u8dlreCommand(url, name, referer)).then(() => setStatus('✅ 已复制')) },
            { label: '🌐 在新标签页打开', onClick: () => { window.open(url, '_blank'); } },
        ];
    }

    function bindListContextMenu(listEl) {
        if (!listEl || listEl.__duanjuCtxBound) return;
        listEl.__duanjuCtxBound = true;
        listEl.addEventListener('contextmenu', (e) => {
            const row = e.target.closest('.duanju-video-row');
            if (!row) return;
            e.preventDefault();
            e.stopPropagation();
            const url = row.dataset.videoUrl || '';
            const name = row.dataset.videoName || 'video';
            const referer = row.dataset.videoReferer || location.href;
            if (!url) return;
            showContextMenu(e.clientX, e.clientY, buildContextItemsForUrl(url, name, referer));
        });
    }

    // ==================== 存储节流 ====================
    let _lastResultsCache = [];
    let _saveTimer = null;

    function getCachedResults() { return _lastResultsCache; }

    function persistResults(results, immediate) {
        _lastResultsCache = results || [];
        if (immediate) {
            if (_saveTimer) { clearTimeout(_saveTimer); _saveTimer = null; }
            try { GM_setValue('2048ai_current', JSON.stringify(_lastResultsCache)); } catch (e) {}
            return;
        }
        if (_saveTimer) return;
        _saveTimer = nativeSetTimeout(() => {
            _saveTimer = null;
            try { GM_setValue('2048ai_current', JSON.stringify(_lastResultsCache)); } catch (e) {}
        }, 800);
    }

    // ==================== UI 面板 ====================
    let renderPending = false, pendingResults = null;

    function scheduleRender(results) {
        pendingResults = results;
        if (renderPending) return;
        renderPending = true;
        requestAnimationFrame(() => {
            renderPending = false;
            if (pendingResults) renderResults(pendingResults);
        });
    }

    function ensurePanel() {
        let panel = document.getElementById('duanju-panel');
        if (panel) return panel;
        panel = document.createElement('div');
        panel.id = 'duanju-panel';
        panel.style.cssText = `position:fixed;top:12px;right:12px;z-index:2147483646;width:780px;max-width:94vw;max-height:90vh;overflow:auto;background:#18181b;color:#e4e4e7;font:12px/1.55 ui-monospace,Menlo,monospace;padding:14px;border-radius:10px;box-shadow:0 12px 48px rgba(0,0,0,0.75);border:1px solid #3f3f46;`;
        panel.innerHTML = `
            <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:10px;">
                <b style="color:#fff;font-size:13px;">⚡ 2048短剧 · Fluent-M3U8 三字段</b>
                <button id="duanju-close" style="padding:3px 10px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:4px;">✕</button>
            </div>
            <div style="margin-bottom:10px;display:flex;align-items:center;flex-wrap:wrap;gap:8px;">
                <button id="duanju-start" style="padding:8px 18px;cursor:pointer;background:#2563eb;color:#fff;border:none;border-radius:6px;font-weight:bold;font-size:13px;">🚀 开始爬取</button>
                <button id="duanju-current" style="padding:8px 18px;cursor:pointer;background:#7c3aed;color:#fff;border:none;border-radius:6px;font-weight:bold;font-size:13px;">🎬 抓取当前页</button>
                <button id="duanju-stop" style="padding:8px 12px;cursor:pointer;background:#dc2626;color:#fff;border:none;border-radius:6px;font-weight:bold;font-size:13px;display:none;">⏹ 停止</button>
                <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-referer" type="checkbox" ${CONFIG.EMBED_REFERER ? 'checked' : ''}> Referer</label>
                <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-cdnauth" type="checkbox" ${CONFIG.EMBED_CDN_AUTH ? 'checked' : ''}> x-cdn-auth</label>
                <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-ua" type="checkbox" ${CONFIG.EMBED_USER_AGENT ? 'checked' : ''}> UA</label>
                <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-cookie" type="checkbox" ${CONFIG.EMBED_COOKIE ? 'checked' : ''}> Cookie</label>
                <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-origin" type="checkbox" ${CONFIG.EMBED_ORIGIN ? 'checked' : ''}> Origin</label>
                <span id="duanju-start-hint" style="color:#71717a;font-size:11px;flex-basis:100%;">就绪，等待开始</span>
            </div>
            <div style="margin-bottom:10px;display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
                <label style="color:#a1a1aa;font-size:11px;display:flex;align-items:center;gap:4px;flex:1;min-width:280px;">保存目录:
                    <input id="duanju-savedir" type="text" value="${CONFIG.SAVE_DIR}" style="flex:1;background:#27272a;border:1px solid #3f3f46;color:#e4e4e7;border-radius:4px;padding:4px 8px;font:inherit;">
                </label>
                <label style="color:#a1a1aa;font-size:11px;">M3U8 格式:
                    <select id="duanju-m3u8-format" style="background:#27272a;border:1px solid #3f3f46;color:#e4e4e7;border-radius:4px;padding:3px 6px;font:inherit;">
                        <option value="fluent" ${CONFIG.M3U8_TXT_FORMAT === 'fluent' ? 'selected' : ''}>Fluent-M3U8</option>
                        <option value="n-m3u8dl-re" ${CONFIG.M3U8_TXT_FORMAT === 'n-m3u8dl-re' ? 'selected' : ''}>N_m3u8DL-RE</option>
                        <option value="url-only" ${CONFIG.M3U8_TXT_FORMAT === 'url-only' ? 'selected' : ''}>仅 URL</option>
                    </select>
                </label>
            </div>
            <div style="display:flex;gap:6px;flex-wrap:wrap;margin-bottom:10px;">
                <button id="duanju-copy-m3u8" style="padding:6px 16px;cursor:pointer;background:#0891b2;color:#fff;border:none;border-radius:5px;font-weight:bold;font-size:12px;">📋 复制 m3u8</button>
                <button id="duanju-preview" style="padding:5px 12px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:5px;">预览</button>
            </div>
            <div id="duanju-status" style="color:#a1a1aa;margin-bottom:6px;">就绪，等待开始</div>
            <div id="duanju-progress" style="display:none;margin-bottom:10px;">
                <div style="height:6px;background:#27272a;border-radius:3px;overflow:hidden;">
                    <div id="duanju-progress-bar" style="height:100%;width:0%;background:linear-gradient(90deg,#2563eb,#16a34a);transition:width 0.15s;"></div>
                </div>
            </div>
            <div id="duanju-summary" style="margin-bottom:10px;color:#a1a1aa;"></div>
            <div id="duanju-list"></div>
            <pre id="duanju-preview-box" style="display:none;margin-top:12px;padding:10px;background:#0a0a0a;border-radius:6px;max-height:300px;overflow:auto;color:#4ade80;font-size:11px;white-space:pre-wrap;word-break:break-all;"></pre>
        `;
        document.body.appendChild(panel);
        bindListContextMenu(panel.querySelector('#duanju-list'));
        // ★ 统一为黄果格式：固定 Fluent 三字段，隐藏格式切换
        CONFIG.M3U8_TXT_FORMAT = 'fluent';
        try {
            const fmtSel = panel.querySelector('#duanju-m3u8-format');
            if (fmtSel) {
                const fmtLabel = fmtSel.closest('label');
                if (fmtLabel) fmtLabel.style.display = 'none';
                else fmtSel.style.display = 'none';
            }
        } catch (e) {}
        hideProgress();

        panel.querySelector('#duanju-close').onclick = () => panel.remove();
        panel.querySelector('#duanju-start').onclick = () => startCrawl();
        panel.querySelector('#duanju-stop').onclick = () => {
            state.shouldStop = true;
            setStatus('⏹ 已请求停止，等待当前集完成...');
        };
        panel.querySelector('#duanju-current').onclick = () => {
            nativeSetTimeout(() => { try { crawlCurrentPageOnly(); } catch (e) { setStatus('❌ ' + e.message); } }, 0);
        };
        panel.querySelector('#duanju-referer').onchange = (e) => { CONFIG.EMBED_REFERER = e.target.checked; };
        panel.querySelector('#duanju-ua').onchange = (e) => { CONFIG.EMBED_USER_AGENT = e.target.checked; };
        panel.querySelector('#duanju-cookie').onchange = (e) => { CONFIG.EMBED_COOKIE = e.target.checked; };
        panel.querySelector('#duanju-origin').onchange = (e) => { CONFIG.EMBED_ORIGIN = e.target.checked;
        panel.querySelector('#duanju-cdnauth').onchange = (e) => { CONFIG.EMBED_CDN_AUTH = e.target.checked; }; };
        panel.querySelector('#duanju-savedir').oninput = (e) => { CONFIG.SAVE_DIR = e.target.value.trim(); };
        panel.querySelector('#duanju-m3u8-format').onchange = (e) => {
            CONFIG.M3U8_TXT_FORMAT = e.target.value;
            setStatus('✅ 格式已切换: ' + CONFIG.M3U8_TXT_FORMAT);
        };
        panel.querySelector('#duanju-copy-m3u8').onclick = () => {
            const results = getCachedResults();
            if (!results.length) { alert('还没有爬取结果'); return; }
            const entries = generateM3u8Entries(results);
            if (!entries.length) { alert('没有可导出的 m3u8 地址'); return; }
            copyToClipboard(buildM3u8TxtContent(entries)).then(() => setStatus('✅ 已复制'));
        };
        panel.querySelector('#duanju-preview').onclick = () => {
            const box = panel.querySelector('#duanju-preview-box');
            if (box.style.display === 'block') { box.style.display = 'none'; return; }
            const results = getCachedResults();
            const m3u8Name = buildTxtFilename(results, CONFIG.M3U8_OUTPUT_SUFFIX);
            const m3u8Content = buildM3u8TxtContent(generateM3u8Entries(results));
            box.textContent = `[保存目录] ${CONFIG.SAVE_DIR}\n[M3U8 格式] ${CONFIG.M3U8_TXT_FORMAT}\n\n━━━ ${m3u8Name} ━━━\n\n` + (m3u8Content || '(空)');
            box.style.display = 'block';
        };
        return panel;
    }

    function setStatus(text) {
        const s = document.getElementById('duanju-status');
        if (s) s.textContent = text;
    }
    function setProgress(done, total) {
        const wrap = document.getElementById('duanju-progress');
        const bar = document.getElementById('duanju-progress-bar');
        if (!wrap || !bar) return;
        wrap.style.display = 'block';
        bar.style.width = (total > 0 ? Math.round(done * 100 / total) : 0) + '%';
    }
    function hideProgress() {
        const w = document.getElementById('duanju-progress');
        if (w) w.style.display = 'none';
    }
    function setStartButtonState(running) {
        const btn = document.getElementById('duanju-start');
        const cur = document.getElementById('duanju-current');
        const stp = document.getElementById('duanju-stop');
        const hint = document.getElementById('duanju-start-hint');
        if (!btn) return;
        if (running) {
            btn.disabled = true; btn.textContent = '⏳ 爬取中...'; btn.style.background = '#525252';
            if (cur) { cur.disabled = true; cur.style.opacity = '0.5'; }
            if (stp) stp.style.display = 'inline-block';
            if (hint) hint.textContent = '自动切换集数中，页面会跟随刷新，请勿手动操作';
        } else {
            btn.disabled = false; btn.textContent = '🚀 开始爬取'; btn.style.background = '#2563eb';
            if (cur) { cur.disabled = false; cur.style.opacity = '1'; }
            if (stp) stp.style.display = 'none';
            if (hint) hint.textContent = '点击按钮开始扫描当前列表页';
            hideProgress();
        }
    }

    // ==================== 条目 / 文件名 / 内容 ====================
    function deriveDramaTitle(results) {
        const titles = results.map(r => (r.baseTitle || '').trim()).filter(Boolean);
        if (!titles.length) return '2048ai短剧';
        let common = titles[0];
        for (let i = 1; i < titles.length; i++) {
            let j = 0;
            while (j < common.length && j < titles[i].length && common[j] === titles[i][j]) j++;
            common = common.slice(0, j).trim();
            if (!common) break;
        }
        common = common.replace(/[\s\-_·,，。.、:：]+$/, '');
        if (common && common.length >= 2) return common;
        return titles[0];
    }
    function buildTxtFilename(results, suffix = '') {
        const drama = sanitizeFilename(deriveDramaTitle(results));
        return drama + (suffix || '') + CONFIG.OUTPUT_EXT;
    }
    function composeName(entry) {
        const base = entry.baseTitle || '';
        const seqName = `第${pad(entry.seq)}集`;
        const epPart = entry.original || seqName;
        return base ? `${base} ${epPart}` : epPart;
    }
    function generateM3u8Entries(results) {
        const entries = [];
        const seen = new Set();
        for (const r of results) {
            const urls = (r.videos || []).filter(isM3u8Url);
            if (!urls.length) continue;
            const pageReferer = r.url || location.href;
            const { start = 0, end = 0 } = r.epInfo || {};
            const hasRange = start > 0 && end >= start;
            const sameEp = hasRange && start === end;
            const baseTitle = r.baseTitle || '';
            for (let i = 0; i < urls.length; i++) {
                let ep = 0, qSuffix = '';
                if (sameEp && urls.length > 1) {
                    ep = start;
                    qSuffix = detectQuality(urls[i], i);
                    if (qSuffix) qSuffix = '_' + qSuffix;
                } else if (hasRange) { ep = start + i; }
                const original = ep > 0 ? `第${pad(ep)}集${qSuffix}` : '';
                const entry = { url: urls[i], seq: ep > 0 ? ep : (i + 1), original, baseTitle, referer: pageReferer, name: '' };
                entry.name = composeName(entry);
                const k = entry.url + '#' + entry.name;
                if (seen.has(k)) continue;
                seen.add(k);
                entries.push(entry);
            }
        }
        return entries;
    }
    function buildM3u8TxtContent(entries) {
        const saveDir = CONFIG.SAVE_DIR ? CONFIG.SAVE_DIR.replace(/\\/g, '/') : '';
        const fallbackReferer = location.href;
        return entries.map(e => {
            const name = e.name || 'video';
            const referer = e.referer || fallbackReferer;
            switch (CONFIG.M3U8_TXT_FORMAT) {
                case 'n-m3u8dl-re': {
                    const parts = [e.url];
                    parts.push(`--save-name "${escapeCmdArg(name)}"`);
                    if (saveDir) parts.push(`--save-dir "${escapeCmdArg(saveDir)}"`);
                    if (CONFIG.EMBED_REFERER) parts.push(`--referer "${escapeCmdArg(referer)}"`);
                    if (CONFIG.EMBED_USER_AGENT) parts.push(`-H "User-Agent: ${escapeCmdArg(CONFIG.USER_AGENT)}"`);
                    if (CONFIG.EMBED_COOKIE) { const ck = getCurrentCookies(); if (ck) parts.push(`-H "Cookie: ${escapeCmdArg(ck)}"`); }
                    if (CONFIG.EMBED_ORIGIN) parts.push(`-H "Origin: ${escapeCmdArg(getCurrentOrigin())}"`);
                    return parts.join(' ');
                }
                case 'url-only': return e.url;
                default: return buildM3u8Line(name, e.url, referer);
            }
        }).join('\n');
    }

    // ==================== 渲染 ====================
    function renderResults(results) {
        const list = document.getElementById('duanju-list');
        const summary = document.getElementById('duanju-summary');
        if (!list) return;
        const allEntries = generateM3u8Entries(results);
        const nameMap = new Map();
        allEntries.forEach(e => { if (!nameMap.has(e.url)) nameMap.set(e.url, e); });
        const m3u8Filename = results.length ? buildTxtFilename(results, CONFIG.M3U8_OUTPUT_SUFFIX) : '—';

        let html = '';
        results.forEach((r, i) => {
            html += `<div style="margin-bottom:12px;padding-bottom:10px;border-bottom:1px solid #27272a;">`;
            const urls = (r.videos || []).filter(isM3u8Url);
            const names = urls.map(u => nameMap.get(u)?.name || '').filter(Boolean);
            const displayName = names[0] || r.title;
            const okMark = urls.length ? '✅' : '⏳';
            html += `<div style="color:#fbbf24;font-weight:bold;">${okMark} [${i + 1}] ${escapeHtml(displayName)}</div>`;
            const renderRow = (v) => {
                const entry = nameMap.get(v);
                const nm = entry ? entry.name + '.ts' : 'video.ts';
                const referer = (entry && entry.referer) || r.url || location.href;
                return `<div class="duanju-video-row" data-video-url="${escapeHtml(v)}" data-video-name="${escapeHtml(entry ? entry.name : 'video')}" data-video-referer="${escapeHtml(referer)}" style="margin-left:6px;word-break:break-all;cursor:context-menu;padding:2px 4px;">
                    <span style="color:#22d3ee;font-weight:bold;">${escapeHtml(nm)}</span>
                    <div style="color:#4ade80;margin-left:6px;">${escapeHtml(v)}</div>
                </div>`;
            };
            if (urls.length) urls.forEach(v => { html += renderRow(v); });
            else html += `<div style="color:#71717a;margin-left:6px;font-size:11px;">等待抓取…</div>`;
            html += `</div>`;
        });
        list.innerHTML = html;

        const m3u8Count = results.reduce((s, r) => s + (r.videos || []).filter(isM3u8Url).length, 0);
        const doneEps = results.filter(r => (r.videos || []).filter(isM3u8Url).length > 0).length;
        const m3u8Entries = generateM3u8Entries(results);
        summary.innerHTML = `
            <span style="color:#4ade80;">✓ ${doneEps}/${results.length}</span> 集抓到 ·
            <span style="color:#22d3ee;">${m3u8Count}</span> 条<br>
            <span style="color:#e4e4e7;">📄 文件名: </span><span style="color:#22d3ee;">${escapeHtml(m3u8Filename)}</span>
            <span style="color:#71717a;">(${m3u8Entries.length} 行 · ${escapeHtml(CONFIG.M3U8_TXT_FORMAT)})</span>
        `;
        // ★v17.12 渲染不再顺手持久化：否则"浏览时单集渲染"会把整部剧的缓存冲成一条。
        // 这里只同步内存缓存（供复制/预览用），落盘由调用方显式决定。
        _lastResultsCache = Array.isArray(results) ? results : [];
    }

    // ==================== 增量进度更新 ====================
    function updateProgress(done, total, resultsMap, tStart) {
        setProgress(done, total);
        const shouldRender = (done % CONFIG.RENDER_EVERY_N === 0) || (done > total - 3);
        let m3u8n = 0;
        if (shouldRender) {
            const currentResults = Array.from(resultsMap.values()).map(r => {
                const set = TRACKER.byEp.get(r.epInfo.start);
                return { ...r, videos: set ? Array.from(set) : [] };
            });
            m3u8n = currentResults.reduce((s, r) => s + r.videos.length, 0);
            scheduleRender(currentResults);
        } else {
            for (const r of resultsMap.values()) {
                const set = TRACKER.byEp.get(r.epInfo.start);
                if (set) m3u8n += set.size;
            }
        }
        const elapsed = ((performance.now() - tStart) / 1000).toFixed(1);
        const avg = done > 0 ? (elapsed / done).toFixed(2) : '0';
        setStatus(`⚡ ${done}/${total} · M3U8=${m3u8n} · ${elapsed}s (${avg}s/集)`);
    }

    // ==================== 单集抓取（含重试） ====================
    async function grabOneEpisode(ep, btn) {
        state.currentCrawlEp = ep;
        simulateClick(btn);
        const hasAd = !!document.querySelector('.v32-preroll');
        const timeout = hasAd ? CONFIG.EPISODE_WAIT_AD_MS : CONFIG.EPISODE_WAIT_MS;
        const ok = await waitForEpisodeM3u8(ep, timeout);
        state.currentCrawlEp = 0;
        return ok;
    }

    // ==================== 主流程 ====================
    /* 对外入口：实现体改名 startCrawlImpl，异常由这里兜住 —— 主流程任何一步抛出来
       都不能把 isRunning 留在 true，否则按钮永久变灰、只能刷页面才能再点。 */
    function startCrawl() {
        return Promise.resolve().then(startCrawlImpl).catch(err => {
            try { console.error('[startCrawl] 中断:', err); } catch (e) {}
            isRunning = false;
            try { if (typeof state !== 'undefined') state.shouldStop = false; } catch (e) {}
            try { setStartButtonState(false); } catch (e) {}
            try { setStatus('❌ 爬取中断：' + ((err && err.message) || err) + '（可重试）'); } catch (e) {}
        });
    }

    async function startCrawlImpl() {
        if (isRunning) return;
        ensurePanel();

        const dramaId = getCurrentDramaId();
        if (!dramaId) { setStatus('❌ 当前页面不是剧集页'); return; }

        // ★v17.14 清单直取：一次请求拿整部剧的 m3u8，不点集数按钮、不等 pre-roll 广告。
        // 接口不可用/没地址时才走原来的逐集抓取，保证老行为仍在。
        isRunning = true;
        state.shouldStop = false;
        setStartButtonState(true);
        setStatus('正在读取整部剧清单...');
        const direct = await fetchPlaylist(dramaId);
        if (state.shouldStop) {
            isRunning = false;
            setStartButtonState(false);
            return;
        }
        if (direct && direct.length) {
            TRACKER.byEp.clear();
            TRACKER.dramaId = dramaId;
            renderResults(direct);
            persistResults(direct, true);
            try { GM_setValue('2048ai_last_result', JSON.stringify(direct)); } catch (e) {}
            const n = direct.reduce((s, r) => s + r.videos.length, 0);
            console.log('[2048ai] ⚡ 清单直取 ' + direct.length + ' 集 / ' + n + ' 条 m3u8，跳过逐集广告等待');
            setStatus(`✅ 清单直取完成 · ${direct.length} 集 · M3U8=${n} · 未等待广告`);
            isRunning = false;
            setStartButtonState(false);
            return;
        }

        setStatus('正在采集全部集数...');
        const eps = await extractAllEpisodeNumbers();
        if (!eps.length) { setStatus('❌ 未找到剧集列表'); return; }

        const dramaTitle = extractDramaTitle() || ('短剧' + dramaId);
        const originalEp = getCurrentEpisode();

        isRunning = true;
        state.shouldStop = false;
        setStartButtonState(true);
        console.log('[2048ai] 🚀 启动 SPA 导航模式 | ' + dramaTitle + ' | ID=' + dramaId + ' | ' + eps.length + ' 集');

        TRACKER.byEp.clear();
        TRACKER.dramaId = dramaId;
        const list = document.getElementById('duanju-list');
        if (list) list.innerHTML = '';
        const summary = document.getElementById('duanju-summary');
        if (summary) summary.innerHTML = '';
        const previewBox = document.getElementById('duanju-preview-box');
        if (previewBox) { previewBox.style.display = 'none'; previewBox.textContent = ''; }

        setProgress(0, eps.length);
        const tStart = performance.now();

        const resultsMap = new Map();
        eps.forEach(ep => {
            resultsMap.set(ep, {
                url: buildEpisodeUrl(dramaId, ep),
                title: `第${ep}集`,
                dateText: '', timestamp: ep,
                epInfo: { start: ep, end: ep },
                baseTitle: dramaTitle,
                videos: [],
            });
        });

        for (let i = 0; i < eps.length; i++) {
            const ep = eps[i];
            if (state.shouldStop) {
                console.log('[2048ai] ⏹ 已停止，中断于第' + ep + '集');
                break;
            }
            const tEp = performance.now();

            const existing = TRACKER.byEp.get(ep);
            if (existing && existing.size > 0) {
                console.log('[2048ai] 第' + ep + '集已有，跳过');
                updateProgress(i + 1, eps.length, resultsMap, tStart);
                continue;
            }

            let btn = await ensureEpisodeButtonVisible(ep);
            if (!btn) {
                console.log('[2048ai] ⚠️ 未找到第' + ep + '集按钮');
                updateProgress(i + 1, eps.length, resultsMap, tStart);
                continue;
            }

            let got = await grabOneEpisode(ep, btn);

            // ★v17.12 失败重试：很多超时是广告刚好接管了那一次点击，重来一次就过
            for (let r = 0; !got && r < CONFIG.RETRY_ON_TIMEOUT && !state.shouldStop; r++) {
                console.log('[2048ai] 🔁 第' + ep + '集重试 (' + (r + 1) + '/' + CONFIG.RETRY_ON_TIMEOUT + ')');
                await sleep(500);
                btn = findEpisodeButton(ep) || await ensureEpisodeButtonVisible(ep);
                if (!btn) break;
                got = await grabOneEpisode(ep, btn);
            }

            const dt = ((performance.now() - tEp) / 1000).toFixed(2);
            if (got) {
                const cnt = (TRACKER.byEp.get(ep) || new Set()).size;
                console.log('[2048ai] ✅ 第' + ep + '集 (' + cnt + ' 个, ' + dt + 's)');
            } else {
                console.log('[2048ai] ⚠️ 第' + ep + '集超时 (' + dt + 's)');
            }
            updateProgress(i + 1, eps.length, resultsMap, tStart);
        }

        const finalResults = Array.from(resultsMap.values()).map(r => {
            const set = TRACKER.byEp.get(r.epInfo.start);
            return { ...r, videos: set ? Array.from(set) : [] };
        });

        renderResults(finalResults);
        persistResults(finalResults, true);
        try { GM_setValue('2048ai_last_result', JSON.stringify(finalResults)); } catch (e) {}

        if (CONFIG.RESTORE_ORIGINAL_EP && !state.shouldStop && originalEp) {
            const backBtn = await ensureEpisodeButtonVisible(originalEp);
            if (backBtn) {
                console.log('[2048ai] ↩ 切回原集第 ' + originalEp + ' 集');
                simulateClick(backBtn);
            }
        }

        state.currentCrawlEp = 0;

        const m3u8n = finalResults.reduce((s, r) => s + r.videos.length, 0);
        const emptyEps = finalResults.filter(r => r.videos.length === 0).map(r => r.epInfo.start);
        const elapsed = ((performance.now() - tStart) / 1000).toFixed(1);
        const avg = (elapsed / eps.length).toFixed(2);
        let statusMsg;
        if (state.shouldStop) {
            statusMsg = `⏹ 已停止 · ${finalResults.length - emptyEps.length}/${finalResults.length} 集 · M3U8=${m3u8n} · ${elapsed}s (${avg}s/集)`;
        } else {
            statusMsg = `✅ 完成 · ${finalResults.length - emptyEps.length}/${finalResults.length} 集 · M3U8=${m3u8n} · 用时 ${elapsed}s (${avg}s/集)`;
            if (emptyEps.length) statusMsg += ` · 未捕获: ${emptyEps.join(',')}`;
        }
        setStatus(statusMsg);

        isRunning = false;
        setStartButtonState(false);
        state.shouldStop = false;
    }

    async function crawlCurrentPageOnly() {
        ensurePanel();
        const info = parseEpisodeInfo(location.pathname);
        if (!info) { alert('当前页面不是剧集页'); return; }
        trackerCheckDrama();
        const ep = info.episode;
        const dramaId = info.dramaId;
        const playlist = await fetchPlaylist(dramaId);
        const direct = playlist && playlist.find(r => r.epInfo.start === ep);
        const set = TRACKER.byEp.get(ep);
        const videos = direct ? direct.videos : (set ? Array.from(set) : []);
        const result = {
            url: location.href,
            title: `第${ep}集`,
            dateText: '', timestamp: ep,
            epInfo: { start: ep, end: ep },
            baseTitle: (direct && direct.baseTitle) || extractDramaTitle() || ('短剧' + dramaId),
            videos,
        };
        renderResults([result]);
        persistResults([result], true);
        if (!videos.length) {
            setStatus(`⚠️ 第${ep}集暂无 m3u8，请等待视频加载或手动点一下集数按钮`);
        } else {
            setStatus(`✅ 当前页提取完成 · 第${ep}集 · ${videos.length} 个${direct ? '（清单直取）' : ''}`);
        }
    }

    // ==================== 启动 ====================
    function init() {
        if (!document.body) { nativeSetTimeout(init, 100); return; }
        try { _lastResultsCache = JSON.parse(GM_getValue('2048ai_current', '[]')) || []; }
        catch (e) { _lastResultsCache = []; }

        ensurePanel();
        startPopupAdWatcher();
        setStatus('就绪，等待页面加载...');

        TRACKER.onChange = () => {
            if (isRunning) return;
            const info = parseEpisodeInfo(location.pathname);
            if (!info) return;
            const set = TRACKER.byEp.get(info.episode);
            if (!set || !set.size) return;
            const videos = Array.from(set);
            const single = {
                url: location.href,
                title: `第${info.episode}集`,
                dateText: '', timestamp: info.episode,
                epInfo: { start: info.episode, end: info.episode },
                baseTitle: extractDramaTitle() || ('短剧' + info.dramaId),
                videos,
            };
            scheduleRender([single]);

            // ★v17.12 原实现会 persistResults([single], true) 把整部剧的缓存冲掉；
            // 现在如果缓存里是多集结果，就把这一集合并回去再存。
            const cache = getCachedResults();
            const isMulti = cache.length > 1 &&
                cache.some(r => r.epInfo && r.epInfo.start !== info.episode);
            if (isMulti) {
                const merged = cache.map(r =>
                    (r.epInfo && r.epInfo.start === info.episode)
                        ? { ...r, url: location.href, videos }
                        : r
                );
                persistResults(merged, true);
            }
        };

        let tries = 0;
        const timer = nativeSetInterval(() => {
            tries++;
            if (isSpaReady()) {
                nativeClearInterval(timer);
                const dramaId = getCurrentDramaId();
                const title = extractDramaTitle();
                const visibleEps = Array.from(collectEpisodeNumbersFromGrid()).sort((a, b) => a - b);
                const segs = getSegmentButtons();
                console.log('[2048ai] SPA 就绪 | ' + (title || '(未知)') + ' | ID=' + (dramaId || '-') +
                    ' | ' + visibleEps.length + ' 集' + (segs.length > 1 ? '（共 ' + segs.length + ' 个分段）' : ''));
                if (dramaId && visibleEps.length) {
                    let msg = `就绪 · ${title || '短剧' + dramaId} · 共 `;
                    if (segs.length > 1) {
                        let total = 0;
                        segs.forEach(s => {
                            const info2 = getSegmentRange(s.getAttribute('data-testid'));
                            if (info2) total = Math.max(total, info2.end);
                        });
                        msg += `${total} 集（${segs.length} 个分段）`;
                    } else { msg += `${visibleEps.length} 集`; }
                    setStatus(msg);
                    const hint = document.getElementById('duanju-start-hint');
                    if (hint) hint.textContent = `点击「开始爬取」自动展开所有分段并逐集抓取`;
                }
            } else if (tries > 120) {
                nativeClearInterval(timer);
                setStatus('⚠️ 页面加载超时，仍可手动点击「开始爬取」');
            }
        }, 500);
    }

    GM_registerMenuCommand('🎬 抓取当前页视频', () => { ensurePanel(); try { crawlCurrentPageOnly(); } catch (e) { alert('失败: ' + e.message); } });
    GM_registerMenuCommand('🚀 打开面板 / 自动切换爬取', () => { ensurePanel(); startCrawl(); });

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', init);
    } else {
        init();
    }
})();
