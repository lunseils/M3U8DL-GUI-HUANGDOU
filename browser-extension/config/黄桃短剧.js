// ==UserScript==
// @name         黄桃短剧爬取器（Pro v1.1 - Fluent 3 字段）
// @namespace    http://tampermonkey.net/
// @version      1.1
// @description  黄桃短剧(aihuangdou.com)：/api/edge/request → /api/videos/{id}/episodes/{ep}/playback 逐集直读签名 m3u8，详情页与播放页都可用（v1.1：集数改按 data-total 判定，修分块选集只抓前 30 集）
// @author       You
// @match        https://aihuangdou.com/*
// @match        https://*.aihuangdou.com/*
// @grant        GM_xmlhttpRequest
// @grant        GM_setValue
// @grant        GM_getValue
// @grant        GM_registerMenuCommand
// @connect      *
// @run-at       document-start
// ==/UserScript==

(function () {
    'use strict';

    const IS_TOP = (() => {
        try { return window.top === window.self; } catch (e) { return false; }
    })();

    // ==================== URL 解析 ====================
    // /drama/37962/         → 详情页，第1集起
    // /video/37962/         → 第1集
    // /video/37962/2/       → 第2集
    // /video/37962/ep-2/    → 第2集（老式写法兜底）
    function parseVideoPath(pathname) {
        const p = pathname || location.pathname;
        let m = p.match(/^\/video\/(\d+)(?:\/(?:ep-)?(\d+))?\/?$/);
        if (m) return { id: m[1], ep: m[2] ? parseInt(m[2], 10) : 1 };
        m = p.match(/^\/drama\/(\d+)\/?$/);
        if (m) return { id: m[1], ep: 1 };
        return null;
    }
    function buildEpUrl(id, ep) {
        return ep <= 1
            ? location.origin + '/video/' + id + '/'
            : location.origin + '/video/' + id + '/' + ep + '/';
    }

    // ==================== m3u8 提取（从 SSR video source） ====================
    // 黄桃播放器走 MSE，<video> 是 blob 地址，这里只作老式 SSR 页面的兜底。
    function extractM3u8FromDoc(doc) {
        if (!doc) return null;
        try {
            const sources = doc.querySelectorAll('video source[src]');
            for (let i = 0; i < sources.length; i++) {
                const src = sources[i].getAttribute('src') || '';
                if (src && /^https?:\/\//i.test(src) && /\.m3u8/i.test(src)) return src;
            }
            const vids = doc.querySelectorAll('video[src]');
            for (let i = 0; i < vids.length; i++) {
                const src = vids[i].getAttribute('src') || '';
                if (src && /^https?:\/\//i.test(src) && /\.m3u8/i.test(src)) return src;
            }
        } catch (e) {}
        return null;
    }

    // ==================== 全局 m3u8 Hook（所有 frame，仅作兜底） ====================
    (function installHook() {
        const HOOK_FLAG = '__huangtao_hook_v1__';
        if (window[HOOK_FLAG]) return;
        window[HOOK_FLAG] = true;

        function isM3u8Url(url) {
            if (!url) return false;
            const s = String(url);
            return /^https?:\/\//i.test(s) && /\.m3u8(?:[?#]|$)/i.test(s);
        }
        function getEpHere() {
            const p = parseVideoPath(location.pathname);
            return p ? p.ep : 1;
        }
        function emit(url, source) {
            try {
                if (!isM3u8Url(url)) return;
                const u = String(url);
                window.__huangtao_captured = window.__huangtao_captured || [];
                if (window.__huangtao_captured.some(r => r.url === u)) return;
                const rec = { url: u, ts: Date.now(), ep: getEpHere(), source: source || 'unknown', _sent: false };
                window.__huangtao_captured.push(rec);
                if (!IS_TOP) {
                    try {
                        window.top.postMessage({ __huangtao_m3u8_capture__: rec }, '*');
                        rec._sent = true;
                    } catch (e) {}
                    return;
                }
                try {
                    window.dispatchEvent(new CustomEvent('huangtao:hook', { detail: rec }));
                } catch (e) {}
            } catch (e) {}
        }

        try {
            const XHR = window.XMLHttpRequest;
            if (XHR && XHR.prototype) {
                const origOpen = XHR.prototype.open;
                XHR.prototype.open = function (method, url) {
                    try { this.__hg_req_url = String(url || ''); } catch (e) {}
                    return origOpen.apply(this, arguments);
                };
                const origSend = XHR.prototype.send;
                XHR.prototype.send = function () {
                    try {
                        this.addEventListener('loadend', function () {
                            try {
                                const ct = (this.getResponseHeader && this.getResponseHeader('Content-Type') || '').toLowerCase();
                                const u = this.__hg_req_url || '';
                                if (isM3u8Url(u) || /mpegurl|m3u8/.test(ct)) emit(u, 'xhr');
                            } catch (e) {}
                        });
                    } catch (e) {}
                    return origSend.apply(this, arguments);
                };
            }
        } catch (e) {}

        try {
            if (typeof window.fetch === 'function') {
                const origFetch = window.fetch;
                window.fetch = function (input, init) {
                    let url = '';
                    try { url = typeof input === 'string' ? input : (input && input.url) || ''; } catch (e) {}
                    const p = origFetch.apply(this, arguments);
                    try {
                        p.then(function (resp) {
                            try {
                                const ct = (resp.headers && resp.headers.get('Content-Type') || '').toLowerCase();
                                if (isM3u8Url(url) || /mpegurl|m3u8/.test(ct)) emit(url, 'fetch');
                            } catch (e) {}
                            return resp;
                        }).catch(function () {});
                    } catch (e) {}
                    return p;
                };
            }
        } catch (e) {}
    })();

    if (!IS_TOP) {
        // 子帧仅回传 Hook 结果，不构建 UI
        setInterval(function () {
            const arr = window.__huangtao_captured;
            if (!arr) return;
            for (let i = 0; i < arr.length; i++) {
                const r = arr[i];
                if (!r._sent) {
                    try {
                        window.top.postMessage({ __huangtao_m3u8_capture__: r }, '*');
                        r._sent = true;
                    } catch (e) {}
                }
            }
        }, 1000);
        return;
    }

    // ==================== 顶层 CONFIG ====================
    const CONFIG = {
        IFRAME_CONCURRENCY: 3,
        IFRAME_TIMEOUT_MS: 10000,
        IFRAME_SETTLE_MS: 200,
        PLAY_TIMEOUT_MS: 9000,
        PLAY_API_RETRY: 3,

        SAVE_DIR: 'E:/Downloads',
        OUTPUT_EXT: '.txt',
        M3U8_OUTPUT_SUFFIX: '_m3u8',
        PAD_WIDTH: 2,

        M3U8_FIELDS: ['name', 'url', 'full-request'],
        M3U8_FIELD_SEP: '#',

        EMBED_REFERER: true,
        EMBED_USER_AGENT: true,
        EMBED_COOKIE: true,
        EMBED_ORIGIN: true,
        EMBED_CDN_AUTH: true,
        USER_AGENT: navigator.userAgent || 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/154.0.0.0 Safari/537.36',

        LOG_MAX_MEM: 2000,
        LOG_MAX_PERSIST: 500,
    };

    let isRunning = false;
    let _crawlCurrentBusy = false;
    const state = { shouldStop: false };

    // ==================== 基础工具 ====================
    const sleep = ms => new Promise(r => setTimeout(r, ms));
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
    function isM3u8Url(url) {
        if (!url) return false;
        const s = String(url);
        return /^https?:\/\//i.test(s) && /\.m3u8(?:[?#]|$)/i.test(s);
    }
    function copyToClipboard(text) {
        if (navigator.clipboard && navigator.clipboard.writeText) return navigator.clipboard.writeText(text);
        return new Promise((resolve, reject) => {
            const ta = document.createElement('textarea');
            ta.value = text;
            ta.style.cssText = 'position:fixed;top:-1000px;left:-1000px;opacity:0;';
            document.body.appendChild(ta); ta.select();
            try { document.execCommand('copy'); resolve(); } catch (e) { reject(e); }
            document.body.removeChild(ta);
        });
    }
    function sanitizeField(v) {
        if (v == null) return '';
        return String(v).replace(/\|/g, '%7C').replace(/\r?\n/g, ' ');
    }
    function getCurrentCookies() {
        try { return sanitizeField(document.cookie || ''); } catch (e) { return ''; }
    }
    function getCurrentOrigin() { return location.origin; }

    // ==================== 播放接口直读（2026-12 改版） ====================
    // 旧版靠 SSR <video><source src="...m3u8">，现在页面 videoSrc 恒为空、没有
    // <video> 标签；m3u8 由播放器调 POST /api/edge/request → GET /api/videos/{id}/play
    // 返回（data.video_url，带 auth_key 签名），所以 Hook XHR/fetch 也看不到地址。
    // 这里直接按官方同一条接口逐集取址，比开 iframe 等页面播放更快也更准。
    // 旧版靠 SSR <video><source src="...m3u8">，现在页面 video 是 blob（MSE），没有地址；
    // m3u8 由播放器 POST /api/edge/request → /api/videos/{id}/episodes/{ep}/playback 返回
    // （data.streams.main，带 auth_key 签名），Hook XHR/fetch 拿不到明文。
    // 这里直接按同一条接口逐集取址，比开 iframe 等页面播放更快也更准。
    const PLAY_API = '/api/edge/request';
    const cdnAuthByUrl = new Map();

    function playPayload(id, ep) {
        return {
            method: 'POST',
            path: '/api/videos/' + encodeURIComponent(id) + '/episodes/' + ep + '/playback',
            body: btoa('{}'),            // 站点自己的写法：空 JSON 的 base64
            content_type: 'application/json',
        };
    }

    function parsePlayResponse(text) {
        if (!text) return null;
        let j = null;
        try { j = JSON.parse(text); } catch (e) { return null; }
        // 站点网关返回 {status:1,data:{streams:{main},cdn:{authKey,authValue,...}}}
        const d = (j && j.data && typeof j.data === 'object') ? j.data : j;
        if (!d || (j && j.status != null && Number(j.status) !== 1 && Number(j.code) !== 200)) return null;
        const streams = d.streams || {};
        const raw = streams.main || d.src || d.video_url || d.videoSrc || d.m3u8 || '';
        let url = '';
        try { url = new URL(String(raw), location.href).href; } catch (e) {}
        if (!isM3u8Url(url)) return null;
        const cdn = d.cdn || d.video_cdn_header || {};
        const auth = (cdn.authKey && cdn.authValue)
            ? { key: String(cdn.authKey), value: String(cdn.authValue), app: String(cdn.app || '') }
            : null;
        return { url, ep: Number(d.ep_num) || Number(d.n) || 0, auth, duration: Number(d.duration) || 0 };
    }

    function requestPlaybackViaFetch(id, ep, timeoutMs) {
        return new Promise((resolve, reject) => {
            let done = false;
            const finish = (err, val) => { if (done) return; done = true; err ? reject(err) : resolve(val); };
            const timer = setTimeout(() => finish(new Error('播放接口超时')), timeoutMs);
            try {
                // 同源请求：浏览器自动带 Cookie；站点 edge runtime 会自行补 x-spread-device。
                fetch(PLAY_API, {
                    method: 'POST',
                    headers: { 'Content-Type': 'application/json' },
                    body: JSON.stringify(playPayload(id, ep)),
                    credentials: 'same-origin',
                }).then(r => r.text()).then(t => {
                    clearTimeout(timer);
                    const got = parsePlayResponse(t);
                    got ? finish(null, got) : finish(new Error('播放接口未返回 m3u8'));
                }).catch(e => { clearTimeout(timer); finish(e); });
            } catch (e) { clearTimeout(timer); finish(e); }
        });
    }

    function requestPlaybackViaGM(id, ep, timeoutMs) {
        return new Promise((resolve, reject) => {
            if (typeof GM_xmlhttpRequest !== 'function') return reject(new Error('GM_xmlhttpRequest 不可用'));
            let done = false;
            const finish = (err, val) => { if (done) return; done = true; err ? reject(err) : resolve(val); };
            const timer = setTimeout(() => finish(new Error('GM 播放接口超时')), timeoutMs);
            try {
                GM_xmlhttpRequest({
                    method: 'POST',
                    url: new URL(PLAY_API, location.href).href,
                    headers: { 'Content-Type': 'application/json', Referer: location.href, Origin: location.origin },
                    data: JSON.stringify(playPayload(id, ep)),
                    timeout: timeoutMs,
                    onload: r => {
                        clearTimeout(timer);
                        const got = parsePlayResponse(r && r.responseText);
                        got ? finish(null, got) : finish(new Error('GM 播放接口未返回 m3u8'));
                    },
                    onerror: r => { clearTimeout(timer); finish(new Error('GM 播放接口请求失败')); },
                    ontimeout: () => { clearTimeout(timer); finish(new Error('GM 播放接口超时')); },
                });
            } catch (e) { clearTimeout(timer); finish(e); }
        });
    }

    // 站点偶发 CloudFront 502/504：一次失败就换通道重试，别把整集判成"未发布"
    async function requestPlaybackUrl(id, ep) {
        let lastErr = null;
        for (let attempt = 1; attempt <= CONFIG.PLAY_API_RETRY; attempt++) {
            for (const fn of [requestPlaybackViaFetch, requestPlaybackViaGM]) {
                try {
                    const got = await fn(id, ep, CONFIG.PLAY_TIMEOUT_MS);
                    if (got && isM3u8Url(got.url)) {
                        if (got.auth) cdnAuthByUrl.set(got.url, got.auth);
                        else cdnAuthByUrl.delete(got.url);
                        return got;
                    }
                } catch (e) { lastErr = e; }
            }
            if (attempt < CONFIG.PLAY_API_RETRY) await sleep(500 * attempt);
        }
        throw lastErr || new Error('播放接口不可用');
    }

    function getCdnAuth(url) {
        if (url && cdnAuthByUrl.has(url)) return cdnAuthByUrl.get(url) || null;
        // 兜底：老页面 SSR 里可能还带着 cdnAuthKey/cdnAuthValue
        try {
            const el = document.getElementById('videoInitialData');
            if (el) {
                const d = JSON.parse(el.textContent || '{}');
                if (d.cdnAuthKey && d.cdnAuthValue) {
                    return { key: d.cdnAuthKey, value: d.cdnAuthValue, app: d.cdnApp || '' };
                }
            }
        } catch (e) {}
        return null;
    }

    // ==================== 日志 ====================
    const LOG_COLORS = { INFO: '#93c5fd', OK: '#4ade80', WARN: '#fbbf24', ERROR: '#f87171', DEBUG: '#a1a1aa' };
    const CrawlLog = {
        entries: [], debugEnabled: false, autoScroll: true, _saveTimer: null,
        _fmt(ts) {
            const d = new Date(ts), p = n => String(n).padStart(2, '0');
            return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())} ${p(d.getHours())}:${p(d.getMinutes())}:${p(d.getSeconds())}`;
        },
        add(level, msg) {
            if (level === 'DEBUG' && !this.debugEnabled) return;
            this.entries.push({ ts: Date.now(), level, msg: String(msg) });
            if (this.entries.length > CONFIG.LOG_MAX_MEM) this.entries.splice(0, this.entries.length - CONFIG.LOG_MAX_MEM);
            console.log(`[黄桃] [${String(level || 'INFO').padEnd(5)}] ${msg}`);
            scheduleLogRender();
            this._scheduleSave();
        },
        info(m) { this.add('INFO', m); },
        ok(m) { this.add('OK', m); },
        warn(m) { this.add('WARN', m); },
        error(m) { this.add('ERROR', m); },
        debug(m) { this.add('DEBUG', m); },
        setDebug(on) {
            this.debugEnabled = !!on;
            try { GM_setValue('huangtao_debug', !!on); } catch (e) {}
            this.add('INFO', `Debug 模式已 ${on ? '开启' : '关闭'}`);
            scheduleLogRender();
        },
        setAutoScroll(on) {
            this.autoScroll = !!on;
            try { GM_setValue('huangtao_autoscroll', !!on); } catch (e) {}
        },
        _scheduleSave() {
            if (this._saveTimer) return;
            this._saveTimer = setTimeout(() => { this._saveTimer = null; this.save(); }, 1500);
        },
        save() {
            try { GM_setValue('huangtao_logs', JSON.stringify(this.entries.slice(-CONFIG.LOG_MAX_PERSIST))); } catch (e) {}
        },
        load() {
            try {
                const arr = JSON.parse(GM_getValue('huangtao_logs', '[]'));
                if (Array.isArray(arr)) this.entries = arr.filter(e => e && e.ts && typeof e.msg === 'string');
            } catch (e) { this.entries = []; }
            try { this.debugEnabled = !!GM_getValue('huangtao_debug', false); } catch (e) {}
            try { this.autoScroll = GM_getValue('huangtao_autoscroll', true) !== false; } catch (e) {}
        },
        clear() {
            this.entries = [];
            try { GM_setValue('huangtao_logs', '[]'); } catch (e) {}
            scheduleLogRender();
        },
        toText() {
            return this.entries.map(e => `[${this._fmt(e.ts)}] [${String(e.level || 'INFO').padEnd(5)}] ${e.msg}`).join('\n');
        },
        count() { return this.entries.length; },
        stats() {
            const s = { INFO: 0, OK: 0, WARN: 0, ERROR: 0, DEBUG: 0 };
            for (const e of this.entries) if (s[e.level] != null) s[e.level]++;
            return s;
        },
    };

    let _logRenderPending = false;
    function scheduleLogRender() {
        if (_logRenderPending) return;
        _logRenderPending = true;
        requestAnimationFrame(() => { _logRenderPending = false; renderLogBox(); updateLogStatsLabel(); });
    }
    function renderLogBox() {
        const box = document.getElementById('duanju-log-box');
        if (!box || box.style.display === 'none') return;
        if (!CrawlLog.entries.length) { box.innerHTML = '<span style="color:#71717a;">(暂无日志)</span>'; return; }
        box.innerHTML = CrawlLog.entries.map(e => {
            const c = LOG_COLORS[e.level] || '#e4e4e7';
            return `<span style="color:#525252;">[${CrawlLog._fmt(e.ts)}]</span> <span style="color:${c};">[${String(e.level || 'INFO').padEnd(5)}]</span> <span style="color:#e4e4e7;">${escapeHtml(e.msg)}</span>`;
        }).join('\n');
        if (CrawlLog.autoScroll) box.scrollTop = box.scrollHeight;
    }
    function updateLogStatsLabel() {
        const el = document.getElementById('duanju-log-count');
        if (!el) return;
        const s = CrawlLog.stats();
        el.innerHTML = `共 ${CrawlLog.count()} 条 · ` +
            `<span style="color:${LOG_COLORS.INFO};">I:${s.INFO}</span> ` +
            `<span style="color:${LOG_COLORS.OK};">O:${s.OK}</span> ` +
            `<span style="color:${LOG_COLORS.WARN};">W:${s.WARN}</span> ` +
            `<span style="color:${LOG_COLORS.ERROR};">E:${s.ERROR}</span> ` +
            `<span style="color:${LOG_COLORS.DEBUG};">D:${s.DEBUG}</span>`;
    }

    // ==================== 捕获管理 ====================
    const capturedByEp = new Map();
    const _loggedEp = new Set();
    const preciseEps = new Set(); // 已通过 SSR source / 播放接口精确捕获的 ep，Hook 不再写入

    function recordCapture(rec) {
        if (!rec || !rec.url) return;
        const ep = rec.ep || 1;
        if (preciseEps.has(ep)) {
            CrawlLog.debug(`第${pad(ep)}集 已有精确结果，忽略 Hook: ${String(rec.url).slice(0, 60)}…`);
            return;
        }
        if (!capturedByEp.has(ep)) capturedByEp.set(ep, []);
        const arr = capturedByEp.get(ep);
        if (arr.indexOf(rec.url) >= 0) return;
        arr.push(rec.url);
        if (!_loggedEp.has(ep)) {
            _loggedEp.add(ep);
            CrawlLog.ok(`🎯 第${pad(ep)}集 捕获 m3u8 (${rec.source || '?'})`);
        } else {
            CrawlLog.debug(`第${pad(ep)}集 追加 m3u8 (${rec.source || '?'})`);
        }
        try {
            window.dispatchEvent(new CustomEvent('huangtao:m3u8', { detail: { ep, url: rec.url } }));
        } catch (e) {}
    }

    // 精确结果统一入账：SSR source / 播放接口都走这里，Hook 不再覆盖
    function markPreciseCapture(ep, url, label) {
        if (!ep || !url || !isM3u8Url(url)) return false;
        const had = capturedByEp.has(ep) && capturedByEp.get(ep).length > 0;
        preciseEps.add(ep);
        capturedByEp.set(ep, [url]);
        _loggedEp.add(ep);
        if (had) CrawlLog.ok(`第${pad(ep)}集 ★ ${label || '精确结果'} 覆盖旧结果`);
        else CrawlLog.ok(`🎯 第${pad(ep)}集 ${label || '精确结果'} 精确捕获`);
        try {
            window.dispatchEvent(new CustomEvent('huangtao:m3u8', { detail: { ep, url } }));
        } catch (e) {}
        return true;
    }

    // 从指定 document 提取当前集 SSR m3u8（老页面兜底）
    function refineEpFromDocument(doc, ep, label) {
        if (!doc || !ep) return false;
        const url = extractM3u8FromDoc(doc);
        if (!url) return false;
        return markPreciseCapture(ep, url, label === 'main' ? 'SSR source(main)' : 'SSR source(' + (label || 'doc') + ')');
    }

    window.addEventListener('huangtao:hook', e => recordCapture(e.detail));
    window.addEventListener('message', e => {
        const d = e.data;
        if (!d || !d.__huangtao_m3u8_capture__) return;
        recordCapture(d.__huangtao_m3u8_capture__);
    });
    setTimeout(() => {
        if (window.__huangtao_captured) window.__huangtao_captured.forEach(recordCapture);
    }, 100);

    // ==================== 状态框 ====================
    let _statusTimer = null;
    function renderStatusBox() {
        const box = document.getElementById('duanju-status-box');
        if (!box || box.style.display === 'none') return;
        const meta = getMetaFromPage();
        const lines = [
            `URL          : ${location.href}`,
            `isRunning    : ${isRunning}`,
            `shouldStop   : ${state.shouldStop}`,
            `meta         : ${meta ? '✅ 已解析' : '❌ 未找到'}`,
        ];
        if (meta) lines.push(`  id=${meta.id} | total=${meta.total} | ep=${meta.currentEp}`);
        lines.push(`捕获集数     : ${capturedByEp.size}`);
        lines.push(`精确集数     : ${preciseEps.size}`);
        lines.push(`--- 取址通道 ---`);
        lines.push(`播放接口 : ✅   SSR source : ✅   Hook : ✅`);
        lines.push(`XHR : ✅   fetch : ✅`);
        if (capturedByEp.size) {
            lines.push(`--- 已捕获 ---`);
            Array.from(capturedByEp.keys()).sort((a, b) => a - b).forEach(ep => {
                const mark = preciseEps.has(ep) ? '★' : ' ';
                lines.push(` ${mark}第${pad(ep)}集: ${capturedByEp.get(ep).length} 个`);
            });
        }
        box.textContent = lines.join('\n');
    }
    function startStatusTimer() { if (!_statusTimer) _statusTimer = setInterval(renderStatusBox, 500); }

    // ==================== 页面解析 ====================
    // 剧名来源优先级：body[data-history] → <h1> → <title>
    // 播放页 h1 形如「《圣女承欢录》第 2 集在线观看」，要剥掉书名号与集号后缀；
    // 详情页 h1 就是干净剧名（圣女承欢录）。
    function cleanDramaName(raw) {
        let s = String(raw || '').trim();
        const wrapped = s.match(/^《([^》]+)》/);
        if (wrapped) s = wrapped[1];
        s = s.replace(/[【\[]?第\s*\d+\s*集.*$/g, '')
            .replace(/在线观看|高清完整版|全集.*$/g, '')
            .replace(/^[《【\[]|[》】\]]$/g, '')
            .trim();
        return s;
    }

    // 集数判定必须先读容器的 data-total，不能数 DOM 里的选集节点：
    // 播放页的选集是分块渲染的 —— #nineEpisodes[data-total="35"][data-chunk="30"]
    // 只渲染当前块（1-30）的 chip，直接数 .episode-chip 会得到 30，丢掉 31-35 集。
    // 详情页则是 #nineEpisodeGrid[data-total="35"] 全量渲染。
    function readTotalFromDom() {
        for (const id of ['nineEpisodes', 'nineEpisodeGrid']) {
            const el = document.getElementById(id);
            if (!el || !el.dataset) continue;
            const n = parseInt(el.dataset.total, 10);
            if (n > 0) return n;
        }
        const holder = document.querySelector('[data-total]');
        if (holder && holder.dataset) {
            const n = parseInt(holder.dataset.total, 10);
            if (n > 0) return n;
        }

        let max = 0;
        // 分块分页按钮 data-range="31-35"
        document.querySelectorAll('[data-range]').forEach(b => {
            const m = String((b.dataset && b.dataset.range) || '').match(/(\d+)\s*-\s*(\d+)/);
            if (m) max = Math.max(max, parseInt(m[2], 10));
        });
        // 「已更新至 35 集」文案
        try {
            const head = document.querySelector('#nineEpisodes .detail-section-head');
            const m = head && String(head.textContent || '').match(/已更新(?:至|到)\s*(\d+)\s*集/);
            if (m) max = Math.max(max, parseInt(m[1], 10));
        } catch (e) {}
        // 选集链接里的最大集号（比节点个数可靠）
        document.querySelectorAll('a[href*="/video/"]').forEach(a => {
            const m = String(a.getAttribute('href') || '').match(/\/video\/\d+\/(\d+)\/?$/);
            if (m) max = Math.max(max, parseInt(m[1], 10));
        });
        return Math.max(max, document.querySelectorAll('.episode-chip').length);
    }

    function getMetaFromPage() {
        const p = parseVideoPath();
        if (!p) return null;

        let total = 0, name = '', currentEp = p.ep;

        // 1. 首选：body[data-history] JSON（部分模板带）
        try {
            const raw = (document.body && (document.body.dataset.history || document.body.getAttribute('data-history'))) || '';
            if (raw) {
                const h = JSON.parse(raw);
                if (h.title) name = String(h.title);
                if (h.total) total = parseInt(h.total, 10) || 0;
                if (h.ep) currentEp = parseInt(h.ep, 10) || currentEp;
            }
        } catch (e) {}

        // 2. 选集容器
        if (!total) total = readTotalFromDom();

        // 3. 标题
        if (!name) {
            const h1 = document.querySelector('h1');
            if (h1) name = cleanDramaName(h1.textContent);
        }
        if (!name) {
            const t = String(document.title || '').split(/\s*[-_|]\s*/)[0];
            name = cleanDramaName(t);
        }

        if (!total) total = currentEp;
        return { id: p.id, total, currentEp, name };
    }

    // ==================== 存储 ====================
    let _lastResultsCache = [];
    let _saveTimer = null;
    function getCachedResults() { return _lastResultsCache; }
    function persistResults(results, immediate) {
        _lastResultsCache = results || [];
        if (immediate) {
            if (_saveTimer) { clearTimeout(_saveTimer); _saveTimer = null; }
            try { GM_setValue('huangtao_current', JSON.stringify(_lastResultsCache)); } catch (e) {}
            return;
        }
        if (_saveTimer) return;
        _saveTimer = setTimeout(() => {
            _saveTimer = null;
            try { GM_setValue('huangtao_current', JSON.stringify(_lastResultsCache)); } catch (e) {}
        }, 800);
    }

    // ==================== 结果适配 ====================
    function adaptToPanelResults(rawResults, meta) {
        return rawResults.map(r => {
            const pageUrl = buildEpUrl(meta.id, r.ep);
            const videos = (r.urls && r.urls.length) ? r.urls.slice() : (r.url ? [r.url] : []);
            return {
                url: pageUrl,
                title: `第${pad(r.ep)}集`,
                timestamp: r.ep,
                epInfo: { start: r.ep, end: r.ep },
                baseTitle: meta.name,
                videos: videos,
                _error: r.error || (videos.length ? null : '未捕获'),
            };
        });
    }

    // ==================== 右键菜单 ====================
    function ensureContextMenu() {
        let menu = document.getElementById('duanju-ctxmenu');
        if (menu) return menu;
        menu = document.createElement('div');
        menu.id = 'duanju-ctxmenu';
        menu.style.cssText = `position:fixed;z-index:2147483647;background:#27272a;color:#e4e4e7;border:1px solid #3f3f46;border-radius:6px;padding:4px 0;min-width:240px;box-shadow:0 10px 30px rgba(0,0,0,0.65);font:12px/1.5 ui-monospace,Menlo,monospace;display:none;user-select:none;`;
        document.body.appendChild(menu);
        document.addEventListener('click', () => { menu.style.display = 'none'; }, true);
        document.addEventListener('contextmenu', e => { if (!e.target.closest('#duanju-ctxmenu')) menu.style.display = 'none'; }, true);
        document.addEventListener('scroll', () => { menu.style.display = 'none'; }, true);
        window.addEventListener('blur', () => { menu.style.display = 'none'; });
        document.addEventListener('keydown', e => { if (e.key === 'Escape') menu.style.display = 'none'; });
        return menu;
    }
    function showContextMenu(x, y, items) {
        const menu = ensureContextMenu();
        menu.innerHTML = items.map((it, i) =>
            `<div class="duanju-ctx-item" data-idx="${i}" style="padding:6px 14px;cursor:pointer;white-space:nowrap;">${escapeHtml(it.label)}</div>`
        ).join('');
        menu.style.display = 'block'; menu.style.left = '0px'; menu.style.top = '0px';
        const rect = menu.getBoundingClientRect();
        let left = x, top = y;
        if (left + rect.width > window.innerWidth - 4) left = window.innerWidth - rect.width - 8;
        if (top + rect.height > window.innerHeight - 4) top = window.innerHeight - rect.height - 8;
        if (left < 4) left = 4; if (top < 4) top = 4;
        menu.style.left = left + 'px'; menu.style.top = top + 'px';
        menu.querySelectorAll('.duanju-ctx-item').forEach(el => {
            el.onmouseenter = () => el.style.background = '#3f3f46';
            el.onmouseleave = () => el.style.background = 'transparent';
            el.onclick = ev => {
                ev.stopPropagation();
                const idx = +el.dataset.idx;
                try { items[idx].onClick(); } catch (e) { console.error(e); }
                menu.style.display = 'none';
            };
        });
    }
    function buildContextItemsForUrl(url, name, referer) {
        return [
            { label: '📋 复制 m3u8 地址', onClick: () => copyToClipboard(url).then(() => setStatus('✅ 已复制 m3u8 地址')) },
            { label: '📋 复制文件名', onClick: () => copyToClipboard(name + '.ts').then(() => setStatus('✅ 已复制文件名')) },
            { label: '📋 复制 Fluent-M3U8 条目（3 字段）', onClick: () => copyToClipboard(buildM3u8Line(name, url, referer)).then(() => setStatus('✅ 已复制 Fluent-M3U8')) },
            { label: '📋 复制 yt-dlp 命令（备用）', onClick: () => copyToClipboard(buildYtDlpCommand(url, name, referer)).then(() => setStatus('✅ 已复制 yt-dlp 命令')) },
            { label: '🌐 在新标签页打开', onClick: () => { window.open(url, '_blank'); } }
        ];
    }
    function bindListContextMenu(listEl) {
        if (!listEl || listEl.__duanjuCtxBound) return;
        listEl.__duanjuCtxBound = true;
        listEl.addEventListener('contextmenu', e => {
            const row = e.target.closest('.duanju-video-row');
            if (!row) return;
            e.preventDefault(); e.stopPropagation();
            const url = row.dataset.videoUrl || '';
            const name = row.dataset.videoName || 'video';
            const referer = row.dataset.videoReferer || location.href;
            if (!url) return;
            showContextMenu(e.clientX, e.clientY, buildContextItemsForUrl(url, name, referer));
        });
    }

    // ==================== UI 面板 ====================
    function ensurePanel() {
        let panel = document.getElementById('duanju-panel');
        if (panel) return panel;
        panel = document.createElement('div');
        panel.id = 'duanju-panel';
        panel.style.cssText = `position:fixed;top:12px;right:12px;z-index:2147483646;width:780px;max-width:94vw;max-height:90vh;overflow:auto;background:#18181b;color:#e4e4e7;font:12px/1.55 ui-monospace,Menlo,monospace;padding:14px;border-radius:10px;box-shadow:0 12px 48px rgba(0,0,0,0.75);border:1px solid #3f3f46;`;
        panel.innerHTML = `
            <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:10px;">
                <b style="color:#fff;font-size:13px;">⚡ 黄桃短剧 · Fluent-M3U8 三字段</b>
                <button id="duanju-close" style="padding:3px 10px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:4px;">✕</button>
            </div>
            <div style="margin-bottom:10px;display:flex;align-items:center;flex-wrap:wrap;gap:8px;">
                <button id="duanju-start" style="padding:8px 18px;cursor:pointer;background:#2563eb;color:#fff;border:none;border-radius:6px;font-weight:bold;font-size:13px;">🚀 并发深度爬取</button>
                <button id="duanju-current" style="padding:8px 18px;cursor:pointer;background:#7c3aed;color:#fff;border:none;border-radius:6px;font-weight:bold;font-size:13px;">🎬 抓取当前页</button>
                <button id="duanju-stop" style="padding:8px 12px;cursor:pointer;background:#dc2626;color:#fff;border:none;border-radius:6px;font-weight:bold;font-size:13px;display:none;">⏹ 停止</button>
                <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-referer" type="checkbox" ${CONFIG.EMBED_REFERER ? 'checked' : ''}> Referer</label>
                <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-ua" type="checkbox" ${CONFIG.EMBED_USER_AGENT ? 'checked' : ''}> UA</label>
                <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-cookie" type="checkbox" ${CONFIG.EMBED_COOKIE ? 'checked' : ''}> Cookie</label>
                <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-origin" type="checkbox" ${CONFIG.EMBED_ORIGIN ? 'checked' : ''}> Origin</label>
                <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-cdnauth" type="checkbox" ${CONFIG.EMBED_CDN_AUTH ? 'checked' : ''}> x-cdn-auth</label>
                <span id="duanju-start-hint" style="color:#71717a;font-size:11px;flex-basis:100%;">就绪 · 并发=${CONFIG.IFRAME_CONCURRENCY} · 单集超时=${CONFIG.IFRAME_TIMEOUT_MS / 1000}s · 播放接口直读</span>
            </div>
            <div style="margin-bottom:10px;display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
                <label style="color:#a1a1aa;font-size:11px;display:flex;align-items:center;gap:4px;flex:1;min-width:280px;">保存目录:
                    <input id="duanju-savedir" type="text" value="${CONFIG.SAVE_DIR}" style="flex:1;background:#27272a;border:1px solid #3f3f46;color:#e4e4e7;border-radius:4px;padding:4px 8px;font:inherit;">
                </label>
                <span style="color:#71717a;font-size:11px;">字段: <b style="color:#22d3ee;">name|url|完整请求</b></span>
            </div>
            <div id="duanju-auth-info" style="margin-bottom:10px;padding:6px 10px;background:#422006;border:1px solid #854d0e;border-radius:5px;color:#fbbf24;font-size:11px;line-height:1.5;"></div>
            <div style="display:flex;gap:6px;flex-wrap:wrap;margin-bottom:10px;align-items:center;">
                <button id="duanju-copy-m3u8" style="padding:6px 16px;cursor:pointer;background:#0891b2;color:#fff;border:none;border-radius:5px;font-weight:bold;font-size:12px;">📋 复制 Fluent-M3U8</button>
                <button id="duanju-preview" style="padding:5px 12px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:5px;">预览</button>
                <button id="duanju-log-toggle" style="padding:5px 12px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:5px;">📜 日志</button>
                <button id="duanju-debug-toggle" style="padding:5px 12px;cursor:pointer;background:#3f3f46;color:#a1a1aa;border:none;border-radius:5px;">🐛 Debug: OFF</button>
                <button id="duanju-status-toggle" style="padding:5px 12px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:5px;">📊 状态</button>
            </div>
            <div id="duanju-aux-bar" style="display:none;gap:6px;flex-wrap:wrap;margin-bottom:10px;align-items:center;">
                <button id="duanju-log-copy" style="padding:5px 12px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:5px;">📋 复制日志</button>
                <button id="duanju-log-download" style="padding:5px 12px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:5px;">💾 下载</button>
                <button id="duanju-log-clear" style="padding:5px 12px;cursor:pointer;background:#7f1d1d;color:#e4e4e7;border:none;border-radius:5px;">🗑 清空日志</button>
                <label style="color:#a1a1aa;font-size:11px;cursor:pointer;"><input id="duanju-autoscroll" type="checkbox" checked> 自动滚动</label>
                <span id="duanju-log-count" style="color:#71717a;font-size:11px;align-self:center;"></span>
            </div>
            <div id="duanju-status" style="color:#a1a1aa;margin-bottom:6px;">就绪</div>
            <div id="duanju-progress" style="display:none;margin-bottom:10px;">
                <div style="height:6px;background:#27272a;border-radius:3px;overflow:hidden;">
                    <div id="duanju-progress-bar" style="height:100%;width:0%;background:linear-gradient(90deg,#2563eb,#16a34a);transition:width 0.15s;"></div>
                </div>
            </div>
            <div id="duanju-summary" style="margin-bottom:10px;color:#a1a1aa;"></div>
            <div id="duanju-list"></div>
            <pre id="duanju-preview-box" style="display:none;margin-top:12px;padding:10px;background:#0a0a0a;border-radius:6px;max-height:300px;overflow:auto;color:#4ade80;font-size:11px;white-space:pre-wrap;word-break:break-all;"></pre>
            <pre id="duanju-log-box" style="display:none;margin-top:12px;padding:10px;background:#0a0a0a;border-radius:6px;max-height:360px;overflow:auto;font-size:11px;white-space:pre-wrap;word-break:break-all;line-height:1.5;"></pre>
            <pre id="duanju-status-box" style="display:none;margin-top:12px;padding:10px;background:#0a0a0a;border-radius:6px;max-height:280px;overflow:auto;color:#67e8f9;font-size:11px;white-space:pre-wrap;word-break:break-all;line-height:1.5;"></pre>
        `;
        document.body.appendChild(panel);
        bindListContextMenu(panel.querySelector('#duanju-list'));
        hideProgress();
        refreshAuthInfo();

        panel.querySelector('#duanju-close').onclick = () => panel.remove();
        panel.querySelector('#duanju-start').onclick = () => startCrawl();
        panel.querySelector('#duanju-stop').onclick = () => {
            state.shouldStop = true;
            CrawlLog.warn('用户请求停止');
            setStatus('⏹ 已请求停止');
        };
        panel.querySelector('#duanju-current').onclick = () => {
            setTimeout(() => {
                Promise.resolve().then(crawlCurrentPageOnly)
                    .catch(e => setStatus('❌ ' + ((e && e.message) || e)));
            }, 0);
        };
        panel.querySelector('#duanju-referer').onchange = e => { CONFIG.EMBED_REFERER = e.target.checked; };
        panel.querySelector('#duanju-ua').onchange = e => { CONFIG.EMBED_USER_AGENT = e.target.checked; };
        panel.querySelector('#duanju-cookie').onchange = e => { CONFIG.EMBED_COOKIE = e.target.checked; };
        panel.querySelector('#duanju-origin').onchange = e => { CONFIG.EMBED_ORIGIN = e.target.checked; };
        panel.querySelector('#duanju-cdnauth').onchange = e => { CONFIG.EMBED_CDN_AUTH = e.target.checked; refreshAuthInfo(); };
        panel.querySelector('#duanju-savedir').oninput = e => { CONFIG.SAVE_DIR = e.target.value.trim(); };

        panel.querySelector('#duanju-copy-m3u8').onclick = () => {
            const results = getCachedResults();
            if (!results.length) { alert('还没有爬取结果'); return; }
            const entries = generateM3u8Entries(results);
            if (!entries.length) { alert('没有可导出的 m3u8 地址'); return; }
            copyToClipboard(buildM3u8TxtContent(entries)).then(() => setStatus('✅ 已复制 Fluent-M3U8（3 字段）'));
        };
        panel.querySelector('#duanju-preview').onclick = () => {
            const box = panel.querySelector('#duanju-preview-box');
            if (box.style.display === 'block') { box.style.display = 'none'; return; }
            const results = getCachedResults();
            const m3u8Name = buildTxtFilename(results, CONFIG.M3U8_OUTPUT_SUFFIX);
            const content = buildM3u8TxtContent(generateM3u8Entries(results));
            box.textContent = `[保存目录] ${CONFIG.SAVE_DIR}\n[格式] Fluent-M3U8 3 字段：name|url|完整请求\n[鉴权] auth_key 已含在 m3u8 URL 中；分片/KEY 无需 x-cdn-auth\n[去重规则] 每集仅 1 条；跨集重复以第一条为准\n━━━ ${m3u8Name} ━━━\n\n` + (content || '(空)');
            box.style.display = 'block';
        };

        const auxBar = panel.querySelector('#duanju-aux-bar');
        const logBox = panel.querySelector('#duanju-log-box');
        const statusBox = panel.querySelector('#duanju-status-box');
        const logToggle = panel.querySelector('#duanju-log-toggle');
        const debugToggle = panel.querySelector('#duanju-debug-toggle');
        const statusToggle = panel.querySelector('#duanju-status-toggle');

        function refreshAuxBar() {
            auxBar.style.display = (logBox.style.display === 'block' || statusBox.style.display === 'block') ? 'flex' : 'none';
        }
        logToggle.onclick = () => {
            const show = logBox.style.display !== 'block';
            logBox.style.display = show ? 'block' : 'none';
            logToggle.style.background = show ? '#1e3a8a' : '#3f3f46';
            refreshAuxBar();
            if (show) { renderLogBox(); updateLogStatsLabel(); }
        };
        debugToggle.onclick = () => {
            const on = !CrawlLog.debugEnabled;
            CrawlLog.setDebug(on);
            debugToggle.textContent = `🐛 Debug: ${on ? 'ON' : 'OFF'}`;
            debugToggle.style.color = on ? '#4ade80' : '#a1a1aa';
            debugToggle.style.background = on ? '#14532d' : '#3f3f46';
        };
        statusToggle.onclick = () => {
            const show = statusBox.style.display !== 'block';
            statusBox.style.display = show ? 'block' : 'none';
            statusToggle.style.background = show ? '#1e3a8a' : '#3f3f46';
            refreshAuxBar();
            if (show) { renderStatusBox(); startStatusTimer(); }
        };
        panel.querySelector('#duanju-log-copy').onclick = () => {
            const text = CrawlLog.toText();
            if (!text) { alert('暂无日志'); return; }
            copyToClipboard(text).then(() => setStatus('✅ 日志已复制'));
        };
        panel.querySelector('#duanju-log-download').onclick = () => {
            const text = CrawlLog.toText();
            if (!text) { alert('暂无日志'); return; }
            const blob = new Blob([text], { type: 'text/plain;charset=utf-8' });
            const url = URL.createObjectURL(blob);
            const d = new Date(), p = n => String(n).padStart(2, '0');
            const fname = `huangtao_log_${d.getFullYear()}${p(d.getMonth() + 1)}${p(d.getDate())}_${p(d.getHours())}${p(d.getMinutes())}${p(d.getSeconds())}.txt`;
            const a = document.createElement('a'); a.href = url; a.download = fname;
            document.body.appendChild(a); a.click();
            setTimeout(() => { URL.revokeObjectURL(url); a.remove(); }, 1000);
        };
        panel.querySelector('#duanju-log-clear').onclick = () => {
            if (!confirm('确定清空所有日志？')) return;
            CrawlLog.clear();
            CrawlLog.info('日志已清空');
        };
        const autoScrollChk = panel.querySelector('#duanju-autoscroll');
        autoScrollChk.checked = CrawlLog.autoScroll;
        autoScrollChk.onchange = e => CrawlLog.setAutoScroll(e.target.checked);

        return panel;
    }

    function refreshAuthInfo() {
        const el = document.getElementById('duanju-auth-info');
        if (!el) return;
        el.style.background = '#422006';
        el.style.borderColor = '#854d0e';
        el.style.color = '#fbbf24';
        el.innerHTML = `ℹ️ 播放接口逐集直读 m3u8 · auth_key 已含在清单 URL 里 · 分片与 KEY 无需额外请求头 · 每集仅 1 条`;
    }

    function setStatus(text) { const s = document.getElementById('duanju-status'); if (s) s.textContent = text; }
    function setProgress(done, total) {
        const wrap = document.getElementById('duanju-progress');
        const bar = document.getElementById('duanju-progress-bar');
        if (!wrap || !bar) return;
        wrap.style.display = 'block';
        bar.style.width = (total > 0 ? Math.round(done * 100 / total) : 0) + '%';
    }
    function hideProgress() { const w = document.getElementById('duanju-progress'); if (w) w.style.display = 'none'; }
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
            if (hint) hint.textContent = '正在并发请求播放接口（失败自动回退 iframe Hook）…';
        } else {
            btn.disabled = false; btn.textContent = '🚀 并发深度爬取'; btn.style.background = '#2563eb';
            if (cur) { cur.disabled = false; cur.style.opacity = '1'; }
            if (stp) stp.style.display = 'none';
            if (hint) hint.textContent = `就绪 · 并发=${CONFIG.IFRAME_CONCURRENCY} · 单集超时=${CONFIG.IFRAME_TIMEOUT_MS / 1000}s · 播放接口直读`;
            hideProgress();
        }
    }

    // ==================== 条目 / 文件名 / 内容 ====================
    function deriveDramaTitle(results) {
        const titles = results.map(r => (r.baseTitle || '').trim()).filter(Boolean);
        if (!titles.length) return '黄桃短剧';
        let common = titles[0];
        for (let i = 1; i < titles.length; i++) {
            let j = 0;
            while (j < common.length && j < titles[i].length && common[j] === titles[i][j]) j++;
            common = common.slice(0, j).trim();
            if (!common) break;
        }
        common = common.replace(/[\s\-_·,，。.、:：]+$/, '');
        return (common && common.length >= 2) ? common : titles[0];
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

    // 每集只输出第一条 + 跨集去重
    function generateM3u8Entries(results) {
        const entries = [];
        const seen = new Set();
        for (const r of results) {
            const urls = (r.videos || []).filter(isM3u8Url);
            if (!urls.length) continue;
            const epNum = (r.epInfo && r.epInfo.start) || r.timestamp || 0;
            const picked = urls[0];
            if (seen.has(picked)) {
                CrawlLog.debug(`第${pad(epNum)}集 URL 已被前面集使用，跳过: ${picked.slice(0, 60)}…`);
                continue;
            }
            if (urls.length > 1) CrawlLog.debug(`第${pad(epNum)}集 有 ${urls.length} 条 URL，只取第一条`);
            seen.add(picked);
            const pageReferer = r.url || location.href;
            const baseTitle = r.baseTitle || '';
            const entry = {
                url: picked,
                seq: epNum > 0 ? epNum : 1,
                original: epNum > 0 ? `第${pad(epNum)}集` : '',
                baseTitle,
                referer: pageReferer,
                name: '',
            };
            entry.name = composeName(entry);
            entries.push(entry);
        }
        return entries;
    }

    // ==================== Fluent-M3U8 三字段 ====================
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
        // CDN 认证头：本站接口多数返回空，若哪天开了鉴权则按每集响应补上
        try {
            if (typeof getCdnAuth === 'function') {
                const a = getCdnAuth(url);
                if (a && a.key && a.value) {
                    parts.push(a.key + ': ' + a.value);
                    if (a.app) parts.push('x-cdn-app: ' + a.app);
                }
            }
        } catch (e) {}
        return parts.join('; ');
    }



    function buildM3u8Line(name, url, referer) {
        const fieldMap = {
            name: sanitizeField(name || 'video'),
            url: sanitizeField(url),
            referer: CONFIG.EMBED_REFERER ? sanitizeField(referer || location.href) : '',
            ua: CONFIG.EMBED_USER_AGENT ? sanitizeField(CONFIG.USER_AGENT) : '',
            cookie: CONFIG.EMBED_COOKIE ? getCurrentCookies() : '',
            'full-request': getFullRequest(url, referer),
        };
        return CONFIG.M3U8_FIELDS.map(k => fieldMap[k] != null ? String(fieldMap[k]) : '').join(CONFIG.M3U8_FIELD_SEP);
    }
    function buildM3u8TxtContent(entries) {
        return entries.map(e => buildM3u8Line(e.name, e.url, e.referer)).join('\n');
    }
    function buildYtDlpCommand(url, name, referer) {
        const saveDir = CONFIG.SAVE_DIR ? CONFIG.SAVE_DIR.replace(/\\/g, '/') : '';
        const parts = [`yt-dlp "${escapeCmdArg(url)}"`];
        parts.push(`-o "${escapeCmdArg((name || 'video') + '.%(ext)s')}"`);
        if (saveDir) parts.push(`-P "${escapeCmdArg(saveDir)}"`);
        if (CONFIG.EMBED_REFERER) parts.push(`--referer "${escapeCmdArg(referer || location.href)}"`);
        if (CONFIG.EMBED_USER_AGENT) parts.push(`--user-agent "${escapeCmdArg(CONFIG.USER_AGENT)}"`);
        if (CONFIG.EMBED_COOKIE) { const ck = document.cookie || ''; if (ck) parts.push(`--add-header "Cookie: ${escapeCmdArg(ck)}"`); }
        if (CONFIG.EMBED_ORIGIN) parts.push(`--add-header "Origin: ${escapeCmdArg(getCurrentOrigin())}"`);
        return parts.join(' ');
    }

    // ==================== 渲染 ====================
    function renderResults(results) {
        const list = document.getElementById('duanju-list');
        const summary = document.getElementById('duanju-summary');
        if (!list) return;

        const allEntries = generateM3u8Entries(results);
        const nameMap = new Map();
        allEntries.forEach(e => nameMap.set(e.url, e));

        const epUrlMap = new Map();
        allEntries.forEach(e => {
            if (!epUrlMap.has(e.seq)) epUrlMap.set(e.seq, []);
            epUrlMap.get(e.seq).push(e.url);
        });

        const m3u8Filename = results.length ? buildTxtFilename(results, CONFIG.M3U8_OUTPUT_SUFFIX) : '—';

        let html = '';
        results.forEach((r, i) => {
            html += `<div style="margin-bottom:12px;padding-bottom:10px;border-bottom:1px solid #27272a;">`;
            const epNum = (r.epInfo && r.epInfo.start) || r.timestamp || (i + 1);
            const shown = epUrlMap.get(epNum) || [];
            const displayName = (shown[0] && nameMap.get(shown[0])?.name) || r.title;
            const okMark = shown.length ? '✅' : (r._error ? '❌' : '⏳');
            html += `<div style="color:#fbbf24;font-weight:bold;">${okMark} [${i + 1}] ${escapeHtml(displayName)}</div>`;
            if (shown.length) {
                shown.forEach(v => {
                    const entry = nameMap.get(v);
                    const nm = entry ? entry.name + '.ts' : 'video.ts';
                    const referer = (entry && entry.referer) || r.url || location.href;
                    html += `<div class="duanju-video-row" data-video-url="${escapeHtml(v)}" data-video-name="${escapeHtml(entry ? entry.name : 'video')}" data-video-referer="${escapeHtml(referer)}" style="margin-left:6px;word-break:break-all;cursor:context-menu;padding:2px 4px;">
                        <span style="color:#22d3ee;font-weight:bold;">${escapeHtml(nm)}</span>
                        <div style="color:#4ade80;margin-left:6px;">${escapeHtml(v)}</div>
                    </div>`;
                });
            } else {
                const reason = (r.videos || []).filter(isM3u8Url).length > 0
                    ? 'URL 已被前面集使用'
                    : (r._error || '未捕获 m3u8');
                html += `<div style="color:#f87171;margin-left:6px;font-size:11px;">❌ ${escapeHtml(reason)}</div>`;
            }
            html += `</div>`;
        });
        list.innerHTML = html;

        const entryUrlSet = new Set(allEntries.map(e => e.url));
        const doneEps = results.filter(r => (r.videos || []).some(u => entryUrlSet.has(u))).length;
        const failEps = results.length - doneEps;
        summary.innerHTML = `
            <span style="color:#4ade80;">✓ ${doneEps}</span> /
            <span style="color:#f87171;">✗ ${failEps}</span> · 共 ${results.length} 集 ·
            <span style="color:#22d3ee;">${allEntries.length}</span> 条<br>
            <span style="color:#e4e4e7;">📄 文件名: </span><span style="color:#22d3ee;">${escapeHtml(m3u8Filename)}</span>
            <span style="color:#71717a;">(${allEntries.length} 行 · 3 字段 · 每集仅 1 条)</span>
        `;
        persistResults(results, false);
        updateLogStatsLabel();
    }

    // ==================== 并发池 ====================
    async function runPool(tasks, concurrency) {
        const executing = new Set();
        for (const task of tasks) {
            if (state.shouldStop) break;
            // p.finally 会把 rejection 原样往外传：Promise.race 一抛，整个主流程的
            // 收尾（渲染结果、复位按钮）就全被跳过。异常就地吞掉，只留日志。
            const p = Promise.resolve().then(() => task()).catch(err => {
                try { console.error('[runPool] 单集任务异常:', err); } catch (e) {}
            });
            let wrapped;
            wrapped = p.then(() => { executing.delete(wrapped); }, () => { executing.delete(wrapped); });
            executing.add(wrapped);
            if (executing.size >= concurrency) {
                await Promise.race(executing);
            }
        }
        await Promise.allSettled(Array.from(executing));
    }

    // ==================== 单集取址（播放接口优先，iframe/Hook 兜底） ====================
    async function loadEpisodeViaIframe(ep, id) {
        if (state.shouldStop) return;
        if (capturedByEp.has(ep) && capturedByEp.get(ep).length > 0) {
            CrawlLog.info(`第${pad(ep)}集 ✅ 已捕获，跳过`);
            return;
        }

        // 新版主通道：直接问官方播放接口，一集一条带签名的 m3u8
        try {
            const got = await requestPlaybackUrl(id, ep);
            if (markPreciseCapture(ep, got.url, 'play-api')) {
                CrawlLog.debug(`第${pad(ep)}集 播放接口直读成功（ep_num=${got.ep || ep}）`);
                return;
            }
        } catch (e) {
            CrawlLog.warn(`第${pad(ep)}集 播放接口失败：${(e && e.message) || e}，回退 iframe Hook`);
        }
        if (state.shouldStop) return;

        const epUrl = buildEpUrl(id, ep);
        CrawlLog.info(`📺 第${pad(ep)}集 iframe 兜底加载中…`);

        const iframe = document.createElement('iframe');
        iframe.style.cssText = 'position:fixed;left:0;top:0;width:2px;height:2px;opacity:0.01;pointer-events:none;border:0;z-index:-1;';
        iframe.setAttribute('allow', 'autoplay');
        iframe.src = epUrl;
        document.body.appendChild(iframe);

        let listener = null;
        try {
            await new Promise(resolve => {
                let done = false;
                const finish = () => { if (!done) { done = true; resolve(); } };
                iframe.onload = finish;
                iframe.onerror = finish;
                setTimeout(finish, CONFIG.IFRAME_TIMEOUT_MS);
            });
            await sleep(CONFIG.IFRAME_SETTLE_MS);

            let doc = null;
            try {
                doc = iframe.contentDocument || (iframe.contentWindow && iframe.contentWindow.document);
            } catch (e) {
                CrawlLog.debug(`第${pad(ep)}集 读取 iframe document 失败: ${e.message}`);
            }

            if (refineEpFromDocument(doc, ep, 'iframe')) {
                // 老页面 SSR source 命中，URL 单条且准确，无需 Hook 兜底
            } else {
                CrawlLog.debug(`第${pad(ep)}集 SSR source 未命中，回退 Hook`);
                const capPromise = new Promise(resolve => {
                    listener = (e) => {
                        if (e.detail && e.detail.ep === ep) resolve('captured');
                    };
                    window.addEventListener('huangtao:m3u8', listener);
                    if (capturedByEp.has(ep) && capturedByEp.get(ep).length > 0) resolve('captured');
                });
                await Promise.race([capPromise, sleep(2000).then(() => 'timeout')]);
                if (capturedByEp.has(ep) && capturedByEp.get(ep).length > 1) {
                    const n = capturedByEp.get(ep).length;
                    capturedByEp.set(ep, [capturedByEp.get(ep)[0]]);
                    CrawlLog.warn(`第${pad(ep)}集 Hook 捕获 ${n} 条，截断为 1 条`);
                }
                const ok = capturedByEp.has(ep) && capturedByEp.get(ep).length > 0;
                if (ok) CrawlLog.ok(`第${pad(ep)}集 ✅ 捕获（Hook 兜底）`);
                else CrawlLog.warn(`第${pad(ep)}集 ⚠️ 未捕获（可能选集未发布或已被删除）`);
            }
        } finally {
            if (listener) window.removeEventListener('huangtao:m3u8', listener);
            try { iframe.remove(); } catch (e) {}
        }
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
        refreshAuthInfo();

        const meta = getMetaFromPage();
        if (!meta) {
            CrawlLog.error('无法从页面解析剧集信息（支持 /drama/{id}/ 与 /video/{id}/{集}/）');
            setStatus('❌ 无法获取剧集信息');
            return;
        }
        if (meta.total <= 1) {
            CrawlLog.warn('总集数解析为 1，可能页面选集未加载完成，请稍后重试');
        }

        // 主页面当前集 SSR source 精确提取
        refineEpFromDocument(document, meta.currentEp, 'main');

        // 清理 Hook 累积多余条目
        for (const [ep, urls] of capturedByEp) {
            if (urls.length > 1 && !preciseEps.has(ep)) {
                CrawlLog.debug(`第${pad(ep)}集 清理 ${urls.length} 条 → 1 条`);
                capturedByEp.set(ep, [urls[0]]);
            }
        }

        CrawlLog.info('══════════════════════════════════════');
        CrawlLog.info(`🚀 并发深度爬取 | ${meta.name} | id=${meta.id} | 总集数=${meta.total}`);
        CrawlLog.info(`并发=${CONFIG.IFRAME_CONCURRENCY} · 单集超时=${CONFIG.IFRAME_TIMEOUT_MS / 1000}s`);
        CrawlLog.info(`输出：Fluent-M3U8 3 字段 | 策略：播放接口直读 → iframe/Hook 兜底 → 每集单条`);

        isRunning = true;
        state.shouldStop = false;
        setStartButtonState(true);
        setProgress(0, meta.total);

        if (window.__huangtao_captured) window.__huangtao_captured.forEach(recordCapture);

        const tStart = performance.now();

        let alreadyCount = 0;
        for (let ep = 1; ep <= meta.total; ep++) {
            if (capturedByEp.has(ep) && capturedByEp.get(ep).length > 0) alreadyCount++;
        }
        if (alreadyCount > 0) CrawlLog.info(`已有 ${alreadyCount} 集已捕获，自动跳过`);

        let doneCount = alreadyCount;
        setProgress(doneCount, meta.total);

        const tasks = [];
        for (let ep = 1; ep <= meta.total; ep++) {
            if (capturedByEp.has(ep) && capturedByEp.get(ep).length > 0) continue;
            tasks.push(async () => {
                if (state.shouldStop) return;
                await loadEpisodeViaIframe(ep, meta.id);
                doneCount++;
                setProgress(doneCount, meta.total);
                setStatus(`⚡ ${doneCount}/${meta.total} · 第${pad(ep)}集完成`);
            });
        }

        await runPool(tasks, CONFIG.IFRAME_CONCURRENCY);

        // 补齐轮：首轮空的多是接口 502 / 超时 / iframe 兜底没抓到，串行再要一次，避免留下空行
        if (!state.shouldStop) {
            const missing = [];
            for (let ep = 1; ep <= meta.total; ep++) {
                if (!(capturedByEp.get(ep) || []).filter(isM3u8Url).length) missing.push(ep);
            }
            if (missing.length) {
                CrawlLog.info(`补齐轮：${missing.length} 集首轮未取到，串行重试（${missing.slice(0, 12).join(',')}${missing.length > 12 ? '…' : ''}）`);
                for (const ep of missing) {
                    if (state.shouldStop) break;
                    try {
                        const got = await requestPlaybackUrl(meta.id, ep);
                        if (markPreciseCapture(ep, got.url, 'play-api')) doneCount++;
                        setProgress(doneCount, meta.total);
                    } catch (e) {
                        CrawlLog.warn(`第${pad(ep)}集 补齐失败：${(e && e.message) || e}`);
                    }
                    await sleep(120);
                }
            }
        }

        const results = [];
        for (let ep = 1; ep <= meta.total; ep++) {
            const urls = (capturedByEp.get(ep) || []).filter(isM3u8Url);
            const uniq = [];
            urls.forEach(u => { if (uniq.indexOf(u) < 0) uniq.push(u); });
            results.push({ ep, url: uniq[0] || null, urls: uniq, error: uniq.length ? null : '未捕获' });
        }

        const panelResults = adaptToPanelResults(results, meta);
        renderResults(panelResults);
        persistResults(panelResults, true);

        const validCount = results.filter(r => r.url).length;
        const failCount = results.length - validCount;
        const elapsed = ((performance.now() - tStart) / 1000).toFixed(1);

        CrawlLog.info('──────────────────────────────────────');
        CrawlLog.info(`📊 汇总: 成功 ${validCount} / 失败 ${failCount} / 总计 ${results.length} · 用时 ${elapsed}s`);
        CrawlLog.info(`🎯 精确取址（播放接口/SSR）: ${preciseEps.size} 集 · Hook 兜底: ${capturedByEp.size - preciseEps.size} 集`);
        CrawlLog.info('══════════════════════════════════════');

        setStatus(`✅ 完成 · ${validCount}/${results.length} 集 · 用时 ${elapsed}s`);
        isRunning = false;
        setStartButtonState(false);
        state.shouldStop = false;
    }

    async function crawlCurrentPageOnly() {
        if (_crawlCurrentBusy) return;
        _crawlCurrentBusy = true;
        setTimeout(() => { _crawlCurrentBusy = false; }, 500);

        ensurePanel();
        const meta = getMetaFromPage();
        if (!meta) { alert('无法获取剧集信息'); return; }
        const ep = meta.currentEp;

        refineEpFromDocument(document, ep, 'main');

        let urls = (capturedByEp.get(ep) || []).filter(isM3u8Url);
        if (!urls.length) {
            setStatus(`⏳ 第${pad(ep)}集 正在请求播放接口…`);
            try {
                const got = await requestPlaybackUrl(meta.id, ep);
                markPreciseCapture(ep, got.url, 'play-api');
            } catch (e) {
                CrawlLog.warn(`当前页 第${ep}集 取址失败：${(e && e.message) || e}`);
            }
            urls = (capturedByEp.get(ep) || []).filter(isM3u8Url);
        }
        if (!urls.length) {
            CrawlLog.warn(`当前页 第${ep}集 尚未取到 m3u8`);
            setStatus(`⚠️ 未取到 m3u8，请稍后重试`);
            return;
        }
        const rawResults = [{ ep, url: urls[0], urls: [urls[0]], error: null }];
        const panelResults = adaptToPanelResults(rawResults, meta);
        renderResults(panelResults);
        persistResults(panelResults, true);
        CrawlLog.ok(`抓取当前页 · 第${ep}集 · 1 个 m3u8`);
        setStatus(`✅ 当前页第${ep}集已提取`);
    }

    // ==================== 启动 ====================
    function init() {
        if (!document.body) { setTimeout(init, 100); return; }
        CrawlLog.load();
        ensurePanel();
        const debugToggle = document.getElementById('duanju-debug-toggle');
        if (debugToggle) {
            debugToggle.textContent = `🐛 Debug: ${CrawlLog.debugEnabled ? 'ON' : 'OFF'}`;
            debugToggle.style.color = CrawlLog.debugEnabled ? '#4ade80' : '#a1a1aa';
            debugToggle.style.background = CrawlLog.debugEnabled ? '#14532d' : '#3f3f46';
        }
        const autoScrollChk = document.getElementById('duanju-autoscroll');
        if (autoScrollChk) autoScrollChk.checked = CrawlLog.autoScroll;

        // 主页面当前集 SSR source 精确提取
        try {
            const p = parseVideoPath();
            if (p) refineEpFromDocument(document, p.ep, 'main');
        } catch (e) {}

        CrawlLog.info(`面板已就绪 | ${location.host}${location.pathname}`);
        setStatus('就绪，等待页面加载...');

        let tries = 0;
        const timer = setInterval(() => {
            tries++;
            const meta = getMetaFromPage();
            if (meta && meta.total > 0) {
                clearInterval(timer);
                refreshAuthInfo();
                CrawlLog.info(`页面就绪 | ${meta.name} | id=${meta.id} | 共 ${meta.total} 集 | 当前第 ${meta.currentEp} 集`);
                setStatus(`就绪 · ${meta.name} · 共 ${meta.total} 集`);
                // 预取当前集：面板的「抓取当前页」立刻可用，深度爬取也能跳过这一集
                setTimeout(async () => {
                    try {
                        if ((capturedByEp.get(meta.currentEp) || []).length) return;
                        const got = await requestPlaybackUrl(meta.id, meta.currentEp);
                        markPreciseCapture(meta.currentEp, got.url, 'play-api');
                    } catch (e) {
                        CrawlLog.debug(`当前页预取失败（可点抓取当前页重试）：${(e && e.message) || e}`);
                    }
                }, 300);
            } else if (tries > 100) {
                clearInterval(timer);
                CrawlLog.warn('页面 meta 加载超时');
                setStatus('⚠️ 页面 meta 加载超时');
            }
        }, 100);
    }

    // 菜单命令只是方便的入口：没有 GM 环境（直接注入页面调试）时跳过，不影响面板
    if (typeof GM_registerMenuCommand === 'function') {
        GM_registerMenuCommand('🎬 抓取当前页视频', () => {
            ensurePanel();
            Promise.resolve().then(crawlCurrentPageOnly).catch(e => alert('失败: ' + ((e && e.message) || e)));
        });
        GM_registerMenuCommand('🚀 并发深度爬取', () => { ensurePanel(); startCrawl(); });
        GM_registerMenuCommand('🐛 切换 Debug 模式', () => {
            ensurePanel();
            CrawlLog.setDebug(!CrawlLog.debugEnabled);
            const t = document.getElementById('duanju-debug-toggle');
            if (t) {
                t.textContent = `🐛 Debug: ${CrawlLog.debugEnabled ? 'ON' : 'OFF'}`;
                t.style.color = CrawlLog.debugEnabled ? '#4ade80' : '#a1a1aa';
                t.style.background = CrawlLog.debugEnabled ? '#14532d' : '#3f3f46';
            }
        });
        GM_registerMenuCommand('📜 导出日志到剪贴板', () => {
            ensurePanel();
            const text = CrawlLog.toText();
            if (!text) { alert('暂无日志'); return; }
            copyToClipboard(text).then(() => alert('日志已复制（' + CrawlLog.count() + ' 条）'));
        });
    }

    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', init);
    else init();

})();