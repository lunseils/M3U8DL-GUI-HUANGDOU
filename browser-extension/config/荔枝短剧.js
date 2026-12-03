// ==UserScript==
// @name         荔枝短剧 M3U8 爬取器（Pro v20.7）
// @namespace    http://tampermonkey.net/
// @version      20.7
// @description  荔枝短剧：Performance扫描+MSE Hook+iframe并发+完整面板/日志/状态/导出+浏览器指纹头
// @author       You
// @match        *://liz01.com/drama/*
// @match        *://liz02.com/drama/*
// @match        *://liz03.com/drama/*
// @match        *://liz04.com/drama/*
// @match        *://liz05.com/drama/*
// @match        *://liz06.com/drama/*
// @match        *://liz07.com/drama/*
// @match        *://liz08.com/drama/*
// @match        *://liz09.com/drama/*
// @match        *://liz10.com/drama/*
// @include      /^https?:\/\/liz\d+\.com\/drama\//
// @include      /^https?:\/\/lizdj\d+\.com\/drama\//
// @grant        GM_setValue
// @grant        GM_getValue
// @grant        GM_registerMenuCommand
// @run-at       document-start
// ==/UserScript==

(function () {
    'use strict';

    const SCRIPT_VERSION = 'v20.7';

    // ==================== 1. 网络 Hook（主窗口 + iframe 共用） ====================
    const capturedM3u8 = new Map();
    const _seenUrls = new Set();

    const IS_IFRAME = (function () {
        try { return window.top !== window.self; } catch (e) { return true; }
    })();

    function getPathInfo() {
        // 兼容 /drama/<id>/ep-<n>/ 与 /dramas/<slug>/ep-<n>/，id 可为数字或 slug
        let m = location.pathname.match(/\/dramas?\/([^\/]+)\/ep-(\d+)/i);
        if (m) return { id: m[1], ep: parseInt(m[2], 10) };
        // 兜底：路径中任意位置出现 ep-<n>
        m = location.pathname.match(/ep-(\d+)/i);
        if (m) return { id: '', ep: parseInt(m[1], 10) };
        return null;
    }

    function feedM3u8(rawUrl) {
        if (!rawUrl || typeof rawUrl !== 'string') return;
        if (!/\.m3u8(?:[?#]|$)/i.test(rawUrl)) return;
        // ★ 修复：相对路径转绝对 URL，否则导出的链接不完整
        let url;
        try { url = new URL(rawUrl, location.href).href; } catch (e) { url = rawUrl; }
        if (_seenUrls.has(url)) return;
        const info = getPathInfo();
        // ★ 修复：即使路径解析失败也要保留捕获的 m3u8，否则输出无网址
        // 优先从 m3u8 URL 自身推断集数（如 /ep-3/ 或 ep=3）
        let ep = info ? info.ep : 0;
        if (!info) {
            const em = url.match(/(?:ep(?:isode)?[-/=](\d+))/i);
            if (em) ep = parseInt(em[1], 10);
        }
        _seenUrls.add(url);
        if (!capturedM3u8.has(ep)) capturedM3u8.set(ep, []);
        capturedM3u8.get(ep).push(url);
        console.log(`[荔枝] 捕获 m3u8 · 第${ep}集:`, url);
        if (IS_IFRAME) {
            try { window.parent.postMessage({ type: 'liz-m3u8', ep, url }, '*'); } catch (e) {}
        } else {
            try { window.dispatchEvent(new CustomEvent('liz-m3u8', { detail: { ep, url } })); } catch (e) {}
        }
    }

    // ★ 从 JSON-LD contentUrl / video src 直接提取 m3u8（SSR 页面兜底）
    function scanSources() {
        try {
            // 1) JSON-LD
            const scripts = document.querySelectorAll('script[type="application/ld+json"]');
            for (const sc of scripts) {
                const txt = (sc.textContent || '').trim();
                if (!txt) continue;
                let data;
                try { data = JSON.parse(txt); } catch (e) { continue; }
                const list = Array.isArray(data) ? data : [data];
                for (const obj of list) {
                    if (!obj || typeof obj !== 'object') continue;
                    const cu = obj.contentUrl || (obj.associatedMedia && obj.associatedMedia.contentUrl);
                    if (cu && /\.m3u8(?:[?#]|$)/i.test(cu)) feedM3u8(cu);
                }
            }
            // 2) video source / src（排除 blob:）
            const srcs = document.querySelectorAll('video source[src], video[src]');
            for (const el of srcs) {
                const src = el.getAttribute('src') || '';
                if (/^https?:\/\//i.test(src) && /\.m3u8(?:[?#]|$)/i.test(src)) feedM3u8(src);
            }
        } catch (e) {}
    }

    function scanPerformance() {
        try {
            const entries = performance.getEntriesByType('resource');
            for (const e of entries) {
                if (e && e.name && /\.m3u8(?:\?|#|$)/i.test(e.name)) feedM3u8(e.name);
            }
        } catch (e) {}
    }
    try {
        const po = new PerformanceObserver((list) => {
            for (const entry of list.getEntries()) {
                if (entry.name && /\.m3u8(?:\?|#|$)/i.test(entry.name)) feedM3u8(entry.name);
            }
        });
        po.observe({ entryTypes: ['resource'] });
    } catch (e) {}

    try {
        const _xhrOpen = XMLHttpRequest.prototype.open;
        XMLHttpRequest.prototype.open = function (method, url) {
            try { if (url) feedM3u8(url); } catch (e) {}
            return _xhrOpen.apply(this, arguments);
        };
    } catch (e) {}
    try {
        const _fetch = window.fetch;
        window.fetch = function (input) {
            try {
                const url = typeof input === 'string' ? input : (input && input.url);
                if (url) feedM3u8(url);
            } catch (e) {}
            return _fetch.apply(this, arguments);
        };
    } catch (e) {}
    try {
        const _addSourceBuffer = MediaSource.prototype.addSourceBuffer;
        MediaSource.prototype.addSourceBuffer = function (mime) {
            const sb = _addSourceBuffer.apply(this, arguments);
            try {
                setTimeout(scanSources, 300);
                setTimeout(scanPerformance, 500);
                setTimeout(scanPerformance, 1500);
                const _append = sb.appendBuffer;
                sb.appendBuffer = function (data) {
                    if (!sb.__lizMseTouched) {
                        sb.__lizMseTouched = true;
                        setTimeout(scanPerformance, 300);
                    }
                    return _append.apply(this, arguments);
                };
            } catch (e) {}
            return sb;
        };
    } catch (e) {}

    if (IS_IFRAME) {
        window.addEventListener('load', () => {
            setTimeout(() => {
                try {
                    const btn = document.querySelector('.player__play, .vp-center button[aria-label="播放"]');
                    if (btn) btn.click();
                } catch (e) {}
            }, 300);
            setTimeout(scanSources, 400);
            setTimeout(scanPerformance, 1000);
            setTimeout(scanPerformance, 2500);
        });
        return;
    }

    // ==================== 2. 主窗口 ====================
    const CONFIG = {
        CONCURRENCY: 3,
        IFRAME_TIMEOUT_MS: 15000,
        IFRAME_SETTLE_MS: 800,
        PERFORMANCE_POLL_MS: 600,

        M3U8_FIELDS: ['name', 'url', 'full-request'],
        M3U8_FIELD_SEP: '#',
        M3U8_TXT_FORMAT: 'fluent',
        OUTPUT_EXT: '.txt',
        M3U8_OUTPUT_SUFFIX: '_m3u8',
        PAD_WIDTH: 2,
        SAVE_DIR: 'E:/Downloads',
        EMBED_REFERER: true,
        EMBED_USER_AGENT: true,
        USER_AGENT: navigator.userAgent || 'Mozilla/5.0',
        EMBED_COOKIE: true,
        EMBED_ORIGIN: true,
        EMBED_CDN_AUTH: false,
        EMBED_FINGERPRINT: false,  // 默认关闭，输出格式与其他站点一致（3 字段）

        LOG_MAX_MEM: 2000,
        LOG_MAX_PERSIST: 500,
    };

    // ★ 指纹头顺序（按用户要求）
    const FINGERPRINT_ORDER = [
        'sec-ch-ua',
        'sec-ch-ua-mobile',
        'sec-ch-ua-platform',
        'sec-fetch-dest',
        'sec-fetch-mode',
        'sec-fetch-site',
        'Accept-Language',
        'Accept-Encoding',
    ];

    let _fingerprintStatic = null;
    function getFingerprintStatic() {
        if (_fingerprintStatic) return _fingerprintStatic;

        const out = {};

        // sec-ch-ua
        try {
            const uaData = navigator.userAgentData;
            if (uaData && Array.isArray(uaData.brands) && uaData.brands.length) {
                out['sec-ch-ua'] = uaData.brands
                    .map(b => `"${b.brand}";v="${b.version}"`)
                    .join(', ');
                out['sec-ch-ua-mobile'] = uaData.mobile ? '?1' : '?0';
                if (uaData.platform) out['sec-ch-ua-platform'] = `"${uaData.platform}"`;
            }
        } catch (e) {}

        if (!out['sec-ch-ua']) {
            const m = navigator.userAgent.match(/Chrome\/(\d+)/);
            const v = m ? m[1] : '124';
            out['sec-ch-ua'] = `"Not_A Brand";v="8", "Chromium";v="${v}", "Google Chrome";v="${v}"`;
        }
        if (!out['sec-ch-ua-mobile']) {
            out['sec-ch-ua-mobile'] = /Mobile|Android/i.test(navigator.userAgent) ? '?1' : '?0';
        }
        if (!out['sec-ch-ua-platform']) {
            const ua = navigator.userAgent;
            let p = 'Windows';
            if (/Macintosh|Mac OS X/i.test(ua)) p = 'macOS';
            else if (/Android/i.test(ua)) p = 'Android';
            else if (/Linux/i.test(ua) && !/Android/i.test(ua)) p = 'Linux';
            else if (/CrOS/i.test(ua)) p = 'Chrome OS';
            else if (/iPhone|iPad|iPod/i.test(ua)) p = 'iOS';
            out['sec-ch-ua-platform'] = `"${p}"`;
        }

        out['sec-fetch-dest'] = 'empty';
        out['sec-fetch-mode'] = 'cors';

        // Accept-Language
        const lang = navigator.language || 'zh-CN';
        const langBase = lang.split('-')[0];
        out['Accept-Language'] = `${lang},${langBase};q=0.9,en;q=0.8`;

        // Accept-Encoding
        out['Accept-Encoding'] = 'gzip, deflate, br, zstd';

        _fingerprintStatic = out;
        return out;
    }

    // 动态计算 sec-fetch-site（每个 URL 单独）
    function getFingerprintHeaders(m3u8Url) {
        const base = getFingerprintStatic();
        const headers = {};
        for (const k of FINGERPRINT_ORDER) {
            if (k === 'sec-fetch-site') continue;
            if (base[k] != null) headers[k] = base[k];
        }

        let site = 'cross-site';
        if (m3u8Url) {
            try {
                const u = new URL(m3u8Url, location.href);
                if (u.host === location.host) site = 'same-origin';
                else if (u.hostname !== location.hostname && u.hostname.split('.').slice(-2).join('.') === location.hostname.split('.').slice(-2).join('.')) site = 'same-site';
            } catch (e) {}
        }
        headers['sec-fetch-site'] = site;

        // 按 FINGERPRINT_ORDER 重新排序
        const ordered = {};
        for (const k of FINGERPRINT_ORDER) {
            if (headers[k] != null) ordered[k] = headers[k];
        }
        return ordered;
    }

    // 用于 Fluent 格式内联序列化
    function formatHeadersInline(headers) {
        return Object.entries(headers).map(([k, v]) => `${k}: ${v}`).join('; ');
    }

    // 用于 N_m3u8DL-RE 命令的 -H 参数
    function formatHeadersAsCmdArgs(headers) {
        return Object.entries(headers).map(([k, v]) => `-H "${escapeCmdArg(k)}: ${escapeCmdArg(v)}"`).join(' ');
    }

    let isRunning = false;
    let _crawlCurrentBusy = false;
    const state = { shouldStop: false };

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
    function isM3u8Url(url) { return /\.m3u8(?:\?|#|$)/i.test(url || ''); }

    // ---------- 页面内嵌清单（SSR）----------
    //
    // 这个站的视频是 MSE（`<video src="blob:…">`），地址不在 <video> 上，
    // 但每集 HTML 的 JSON-LD 里都写了一条：
    //   "contentUrl":"/api/v1/cdn/video/<uuid>/manifest.m3u8?t=…&sign=…"
    // 服务端渲染时就带着，**不需要播放、不需要 hook、不需要等网络请求**。
    // 抓全集时把这行从每集 HTML 里抠出来，比开 iframe 等播放快一个数量级，
    // 也不会因为 iframe 里没注入脚本而一条都收不到（那是之前「全部失败」的根因）。
    function normalizeEscapes(raw) {
        return String(raw || '')
            .replace(/\\u002[fF]/g, '/')      // JSON 里的 \u002F
            .replace(/\\\//g, '/')            // JSON 里的 \/
            .replace(/\\u0026/gi, '&')
            .replace(/&amp;/g, '&');
    }

    function absUrl(u, base) {
        try { return new URL(String(u).trim(), base || location.href).href; } catch (e) { return ''; }
    }

    /** 从一段 HTML / JSON 文本里挑出这一集的 manifest 地址（相对路径按 base 补全）。 */
    function manifestFromText(raw, base) {
        const text = normalizeEscapes(raw);
        if (!text) return '';
        // ① 这个站的正规位置：JSON-LD 的 contentUrl（也可能出现在 __NUXT_DATA__ 里）
        let m = text.match(/"contentUrl"\s*:\s*"([^"]+)"/i);
        if (m && isM3u8Url(m[1])) return absUrl(m[1], base);
        // ② 任意绝对 m3u8
        m = text.match(/(?:https?:)?\/\/[^"'\s<>\\]+\.m3u8[^"'\s<>\\]*/i);
        if (m) return absUrl(m[0], base);
        // ③ 引号里的相对 m3u8（/api/… 或 ../hls/…）
        m = text.match(/["']([^"'\s<>]*\.m3u8[^"'\s<>]*)["']/i);
        if (m) return absUrl(m[1], base);
        return '';
    }

    /** 从一个 document（当前页 / iframe）里读 manifest：JSON-LD → Nuxt payload → 整页文本。 */
    function readManifestFromDoc(doc, base) {
        if (!doc) return '';
        try {
            for (const sc of doc.querySelectorAll('script[type="application/ld+json"]')) {
                const u = manifestFromText(sc.textContent || '', base);
                if (u) return u;
            }
            const nuxt = doc.getElementById && doc.getElementById('__NUXT_DATA__');
            if (nuxt) {
                const u = manifestFromText(nuxt.textContent || '', base);
                if (u) return u;
            }
            const root = doc.documentElement || doc.body;
            if (root) {
                const u = manifestFromText(root.innerHTML || '', base);
                if (u) return u;
            }
        } catch (e) { }
        return '';
    }
    function detectQuality(url, index) {
        if (!url) return '';
        const m1 = url.match(/(\d{3,4})[pP](?:\.m3u8|\?|\/|$)/);
        if (m1) return m1[1] + 'p';
        const m2 = url.match(/[_\-/](1080|720|540|480|360)(?:[_\-/.]|$)/);
        if (m2) return m2[1] + 'p';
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

    function getEffectiveFields() {
        return [...CONFIG.M3U8_FIELDS];
    }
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
            name: name || 'video',
            url,
            referer: CONFIG.EMBED_REFERER ? (referer || location.href) : '',
            ua: CONFIG.EMBED_USER_AGENT ? CONFIG.USER_AGENT : '',
            cookie: CONFIG.EMBED_COOKIE ? getCurrentCookies() : '',
            'full-request': getFullRequest(url, referer),
        };
        return getEffectiveFields()
            .map(k => fieldMap[k] != null ? String(fieldMap[k]) : '')
            .join(CONFIG.M3U8_FIELD_SEP || '#');
    }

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

    // ---------- 日志 ----------
    const LOG_COLORS = { INFO: '#93c5fd', OK: '#4ade80', WARN: '#fbbf24', ERROR: '#f87171', DEBUG: '#a1a1aa' };

    const CrawlLog = {
        entries: [], debugEnabled: false, autoScroll: true, _saveTimer: null,
        _fmt(ts) {
            const d = new Date(ts); const p = n => String(n).padStart(2, '0');
            return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())} ${p(d.getHours())}:${p(d.getMinutes())}:${p(d.getSeconds())}`;
        },
        add(level, msg) {
            if (level === 'DEBUG' && !this.debugEnabled) return;
            const entry = { ts: Date.now(), level, msg: String(msg) };
            this.entries.push(entry);
            if (this.entries.length > CONFIG.LOG_MAX_MEM) this.entries.splice(0, this.entries.length - CONFIG.LOG_MAX_MEM);
            console.log(`[荔枝] [${String(level).padEnd(5)}] ${msg}`);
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
            try { GM_setValue('liz_debug', !!on); } catch (e) {}
            this.add('INFO', `Debug 模式已 ${on ? '开启' : '关闭'}`);
            scheduleLogRender();
        },
        setAutoScroll(on) { this.autoScroll = !!on; try { GM_setValue('liz_autoscroll', !!on); } catch (e) {} },
        _scheduleSave() {
            if (this._saveTimer) return;
            this._saveTimer = setTimeout(() => { this._saveTimer = null; this.save(); }, 1500);
        },
        save() { try { GM_setValue('liz_logs', JSON.stringify(this.entries.slice(-CONFIG.LOG_MAX_PERSIST))); } catch (e) {} },
        load() {
            try { const a = JSON.parse(GM_getValue('liz_logs', '[]')); if (Array.isArray(a)) this.entries = a.filter(e => e && e.ts && typeof e.msg === 'string'); } catch (e) { this.entries = []; }
            try { this.debugEnabled = !!GM_getValue('liz_debug', false); } catch (e) {}
            try { this.autoScroll = GM_getValue('liz_autoscroll', true) !== false; } catch (e) {}
        },
        clear() { this.entries = []; try { GM_setValue('liz_logs', '[]'); } catch (e) {} scheduleLogRender(); },
        toText() { return this.entries.map(e => `[${this._fmt(e.ts)}] [${String(e.level || 'INFO').padEnd(5)}] ${e.msg}`).join('\n'); },
        count() { return this.entries.length; },
        stats() { const s = { INFO: 0, OK: 0, WARN: 0, ERROR: 0, DEBUG: 0 }; for (const e of this.entries) if (s[e.level] != null) s[e.level]++; return s; },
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

    // ---------- 状态框 ----------
    let _statusTimer = null;
    function renderStatusBox() {
        const box = document.getElementById('duanju-status-box');
        if (!box || box.style.display === 'none') return;
        const meta = getMetaFromPage();
        const lines = [];
        lines.push(`URL          : ${location.href}`);
        lines.push(`isRunning    : ${isRunning}`);
        lines.push(`shouldStop   : ${state.shouldStop}`);
        lines.push(`meta         : ${meta ? '✅ 已解析' : '❌ 未解析'}`);
        if (meta) {
            lines.push(`  id         : ${meta.id}`);
            lines.push(`  name       : ${meta.name}`);
            lines.push(`  total      : ${meta.total}`);
            lines.push(`  currentEp  : ${meta.currentEp}`);
        }
        lines.push(`--- 捕获统计 ---`);
        let totalCaptured = 0;
        for (const [ep, urls] of capturedM3u8) {
            totalCaptured += urls.length;
            lines.push(`  第${pad(ep)}集 : ${urls.length} 条`);
        }
        lines.push(`捕获总数     : ${totalCaptured}`);
        lines.push(`结果集数     : ${_lastResultsCache.length}`);
        lines.push(`--- 指纹头（自动推断） ---`);
        try {
            const fp = getFingerprintHeaders(location.href);
            for (const [k, v] of Object.entries(fp)) {
                lines.push(`  ${k} : ${v}`);
            }
        } catch (e) {
            lines.push(`  (读取失败: ${e.message})`);
        }
        lines.push(`--- DOM 探测 ---`);
        const epLinks = document.querySelectorAll('.play-ep-grid a.play-ep').length;
        lines.push(`选集网格     : ${epLinks} 个链接`);
        const h1 = document.querySelector('.play-rail__title-row h1') || document.querySelector('h1');
        lines.push(`h1           : ${h1?.textContent?.trim() || '(无)'}`);
        const video = document.querySelector('video');
        lines.push(`video src    : ${video?.getAttribute('src')?.slice(0, 60) || '(无)'}`);
        lines.push(`--- Performance ---`);
        try {
            const perf = performance.getEntriesByType('resource');
            const m3u8Perf = perf.filter(e => /\.m3u8/i.test(e.name));
            lines.push(`资源条目数   : ${perf.length}`);
            lines.push(`.m3u8 条目数 : ${m3u8Perf.length}`);
        } catch (e) {}
        box.textContent = lines.join('\n');
    }
    function startStatusTimer() {
        if (_statusTimer) return;
        _statusTimer = setInterval(renderStatusBox, 500);
    }

    // ---------- 页面解析 ----------
    function getMetaFromPage() {
        const info = getPathInfo();
        if (!info) return null;
        let name = '';
        const h1s = document.querySelectorAll('.play-rail__title-row h1, .play-rail h1, h1');
        for (const h1 of h1s) {
            const t = (h1.textContent || '').trim();
            if (t && t !== '播放' && t.length > 1) { name = t; break; }
        }
        if (!name) {
            const crumb = document.querySelector('.play-crumb .cur');
            if (crumb) name = crumb.textContent.trim();
        }
        if (!name) name = document.title.replace(/\s*[-|_·].*$/, '').trim();
        if (!name) name = '荔枝短剧';

        let total = 0;
        document.querySelectorAll('.play-ep-grid a.play-ep').forEach(a => {
            const m = a.getAttribute('href')?.match(/\/ep-(\d+)/);
            if (m) total = Math.max(total, parseInt(m[1], 10));
        });
        if (!total) {
            const epHead = document.querySelector('.play-rail__ep-head h2 span');
            if (epHead) { const m = epHead.textContent.match(/(\d+)/); if (m) total = parseInt(m[1], 10); }
        }
        if (!total) total = info.ep;
        if (total < info.ep) total = info.ep;
        return { id: info.id, total, currentEp: info.ep, name };
    }

    function getEpisodeLinks(meta) {
        const map = new Map();
        document.querySelectorAll('.play-ep-grid a.play-ep').forEach(a => {
            const href = a.getAttribute('href');
            const m = href?.match(/\/ep-(\d+)/);
            if (m) map.set(parseInt(m[1], 10), new URL(href, location.origin).href);
        });
        const out = [];
        for (let i = 1; i <= meta.total; i++) out.push({ ep: i, url: map.get(i) || `${location.origin}/drama/${meta.id || 'drama'}/ep-${i}/` });
        return out;
    }

    // ---------- 存储 / 适配 ----------
    let _lastResultsCache = [];
    function getCachedResults() { return _lastResultsCache; }
    function persistResults(results) {
        _lastResultsCache = results || [];
        try { GM_setValue('liz_current', JSON.stringify(_lastResultsCache)); } catch (e) {}
    }
    function adaptToPanelResults(rawResults, meta) {
        return rawResults.map(r => ({
            url: `${location.origin}/drama/${meta.id || 'drama'}/ep-${r.ep}/`,
            title: `第${pad(r.ep)}集`,
            timestamp: r.ep,
            epInfo: { start: r.ep, end: r.ep },
            baseTitle: meta.name,
            videos: r.url ? [r.url] : [],
            _error: r.error || null,
        }));
    }

    // ---------- 右键菜单 ----------
    function ensureContextMenu() {
        let menu = document.getElementById('duanju-ctxmenu');
        if (menu) return menu;
        menu = document.createElement('div');
        menu.id = 'duanju-ctxmenu';
        menu.style.cssText = 'position:fixed;z-index:2147483647;background:#27272a;color:#e4e4e7;border:1px solid #3f3f46;border-radius:6px;padding:4px 0;min-width:280px;box-shadow:0 10px 30px rgba(0,0,0,0.65);font:12px/1.5 ui-monospace,SFMono-Regular,Menlo,monospace;display:none;user-select:none;';
        document.body.appendChild(menu);
        document.addEventListener('click', () => { menu.style.display = 'none'; }, true);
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
        if (left < 4) left = 4; if (top < 4) top = 4;
        menu.style.left = left + 'px'; menu.style.top = top + 'px';
        menu.querySelectorAll('.duanju-ctx-item').forEach(el => {
            el.onmouseenter = () => el.style.background = '#3f3f46';
            el.onmouseleave = () => el.style.background = 'transparent';
            el.onclick = (ev) => { ev.stopPropagation(); try { items[+el.dataset.idx].onClick(); } catch (e) { console.error(e); } menu.style.display = 'none'; };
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
            { label: '📋 复制指纹头（curl/工具用）', onClick: () => {
                const fp = getFingerprintHeaders(url);
                const text = Object.entries(fp).map(([k, v]) => `${k}: ${v}`).join('\n');
                copyToClipboard(text).then(() => setStatus('✅ 指纹头已复制'));
            }},
            { label: '🌐 在新标签页打开', onClick: () => window.open(url, '_blank') },
        ];
    }
    function bindListContextMenu(listEl) {
        if (!listEl || listEl.__duanjuCtxBound) return;
        listEl.__duanjuCtxBound = true;
        listEl.addEventListener('contextmenu', (e) => {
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

    // ==================== UI ====================
    function ensurePanel() {
        let panel = document.getElementById('duanju-panel');
        if (panel && panel.dataset.lizVersion === SCRIPT_VERSION) return panel;
        if (panel) { try { panel.remove(); } catch (e) {} }

        panel = document.createElement('div');
        panel.id = 'duanju-panel';
        panel.dataset.lizVersion = SCRIPT_VERSION;
        panel.style.cssText = `position:fixed;top:12px;right:12px;z-index:2147483646;width:780px;max-width:94vw;max-height:90vh;overflow:auto;background:#18181b;color:#e4e4e7;font:12px/1.55 ui-monospace,Menlo,monospace;padding:14px;border-radius:10px;box-shadow:0 12px 48px rgba(0,0,0,0.75);border:1px solid #3f3f46;`;
        panel.innerHTML = `
            <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:10px;">
                <b style="color:#fff;font-size:13px;">⚡ 荔枝短剧 · Fluent-M3U8 三字段</b>
                <button id="duanju-close" style="padding:3px 10px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:4px;">✕</button>
            </div>
            <div style="margin-bottom:10px;display:flex;align-items:center;flex-wrap:wrap;gap:8px;">
                <button id="duanju-start" style="padding:8px 18px;cursor:pointer;background:#2563eb;color:#fff;border:none;border-radius:6px;font-weight:bold;font-size:13px;">🚀 开始爬取</button>
                <button id="duanju-current" style="padding:8px 18px;cursor:pointer;background:#7c3aed;color:#fff;border:none;border-radius:6px;font-weight:bold;font-size:13px;">🎬 抓取当前页</button>
                <button id="duanju-stop" style="padding:8px 12px;cursor:pointer;background:#dc2626;color:#fff;border:none;border-radius:6px;font-weight:bold;font-size:13px;display:none;">⏹ 停止</button>
                <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-referer" type="checkbox" checked> Referer</label>
                <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-cdnauth" type="checkbox" ${CONFIG.EMBED_CDN_AUTH ? 'checked' : ''}> x-cdn-auth</label>
                <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-ua" type="checkbox" checked> UA</label>
                <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-cookie" type="checkbox" checked> Cookie</label>
                <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-origin" type="checkbox" checked> Origin</label>
                <span id="duanju-start-hint" style="color:#71717a;font-size:11px;flex-basis:100%;">就绪</span>
            </div>
            <div style="margin-bottom:10px;display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
                <label style="color:#a1a1aa;font-size:11px;display:flex;align-items:center;gap:4px;flex:1;min-width:280px;">保存目录:
                    <input id="duanju-savedir" type="text" value="${CONFIG.SAVE_DIR}" style="flex:1;background:#27272a;border:1px solid #3f3f46;color:#e4e4e7;border-radius:4px;padding:4px 8px;font:inherit;">
                </label>
                <label style="color:#a1a1aa;font-size:11px;">M3U8 格式:
                    <select id="duanju-m3u8-format" style="background:#27272a;border:1px solid #3f3f46;color:#e4e4e7;border-radius:4px;padding:3px 6px;font:inherit;">
                        <option value="fluent" selected>Fluent-M3U8</option>
                        <option value="n-m3u8dl-re">N_m3u8DL-RE</option>
                        <option value="url-only">仅 URL</option>
                    </select>
                </label>
            </div>
            <div style="display:flex;gap:6px;flex-wrap:wrap;margin-bottom:10px;align-items:center;">
                <button id="duanju-copy-m3u8" style="padding:6px 16px;cursor:pointer;background:#0891b2;color:#fff;border:none;border-radius:5px;font-weight:bold;font-size:12px;">📋 复制 m3u8</button>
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
        panel.querySelector('#duanju-stop').onclick = () => { state.shouldStop = true; CrawlLog.warn('用户请求停止'); setStatus('⏹ 已请求停止...'); };
        panel.querySelector('#duanju-current').onclick = () => setTimeout(() => crawlCurrentPageOnly(), 0);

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
            box.textContent = `[保存目录] ${CONFIG.SAVE_DIR}\n[M3U8 格式] ${CONFIG.M3U8_TXT_FORMAT}\n\n━━━ ${m3u8Name} ━━━\n\n` + (buildM3u8TxtContent(generateM3u8Entries(results)) || '(空)');
            box.style.display = 'block';
        };

        const auxBar = panel.querySelector('#duanju-aux-bar');
        const logBox = panel.querySelector('#duanju-log-box');
        const statusBox = panel.querySelector('#duanju-status-box');
        const logToggle = panel.querySelector('#duanju-log-toggle');
        const debugToggle = panel.querySelector('#duanju-debug-toggle');
        const statusToggle = panel.querySelector('#duanju-status-toggle');

        function refreshAuxBarVisibility() {
            const showAux = logBox.style.display === 'block' || statusBox.style.display === 'block';
            auxBar.style.display = showAux ? 'flex' : 'none';
        }
        logToggle.onclick = () => {
            const show = logBox.style.display !== 'block';
            logBox.style.display = show ? 'block' : 'none';
            logToggle.style.background = show ? '#1e3a8a' : '#3f3f46';
            refreshAuxBarVisibility();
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
            refreshAuxBarVisibility();
            if (show) { renderStatusBox(); startStatusTimer(); }
        };

        panel.querySelector('#duanju-log-copy').onclick = () => {
            const text = CrawlLog.toText();
            if (!text) { alert('暂无日志'); return; }
            copyToClipboard(text).then(() => { CrawlLog.info('日志已复制'); setStatus('✅ 日志已复制'); });
        };
        panel.querySelector('#duanju-log-download').onclick = () => {
            const text = CrawlLog.toText();
            if (!text) { alert('暂无日志'); return; }
            const blob = new Blob([text], { type: 'text/plain;charset=utf-8' });
            const url = URL.createObjectURL(blob);
            const d = new Date(); const p = n => String(n).padStart(2, '0');
            const fname = `liz_log_${d.getFullYear()}${p(d.getMonth() + 1)}${p(d.getDate())}_${p(d.getHours())}${p(d.getMinutes())}${p(d.getSeconds())}.txt`;
            const a = document.createElement('a'); a.href = url; a.download = fname;
            document.body.appendChild(a); a.click();
            setTimeout(() => { URL.revokeObjectURL(url); a.remove(); }, 1000);
            CrawlLog.info(`日志已下载：${fname}`);
        };
        panel.querySelector('#duanju-log-clear').onclick = () => {
            if (!confirm('确定清空所有日志？')) return;
            const n = CrawlLog.count();
            CrawlLog.clear();
            CrawlLog.info(`已清空 ${n} 条日志`);
            setStatus('🗑 日志已清空');
        };

        const autoScrollChk = panel.querySelector('#duanju-autoscroll');
        autoScrollChk.checked = CrawlLog.autoScroll;
        autoScrollChk.onchange = (e) => CrawlLog.setAutoScroll(e.target.checked);

        return panel;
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
            if (hint) hint.textContent = '正在通过 iframe 加载每集并扫描 Performance...';
        } else {
            btn.disabled = false; btn.textContent = '🚀 开始爬取'; btn.style.background = '#2563eb';
            if (cur) { cur.disabled = false; cur.style.opacity = '1'; }
            if (stp) stp.style.display = 'none';
            if (hint) hint.textContent = '点击按钮开始抓取全部集 m3u8';
            hideProgress();
        }
    }

    // ---------- 条目 / 文件名 ----------
    function deriveDramaTitle(results) {
        const titles = results.map(r => (r.baseTitle || '').trim()).filter(Boolean);
        if (!titles.length) return '荔枝短剧';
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
        return sanitizeFilename(deriveDramaTitle(results)) + (suffix || '') + CONFIG.OUTPUT_EXT;
    }
    function composeName(entry) {
        const base = entry.baseTitle || '';
        const seq = `第${pad(entry.seq)}集`;
        return base ? `${base} ${entry.original || seq}` : (entry.original || seq);
    }
    function generateM3u8Entries(results) {
        const entries = [];
        for (const r of results) {
            const urls = (r.videos || []).filter(isM3u8Url);
            if (!urls.length) continue;
            const pageRef = r.url || location.href;
            const { start = 0, end = 0 } = r.epInfo || {};
            const hasRange = start > 0 && end >= start;
            const sameEp = hasRange && start === end;
            const baseTitle = r.baseTitle || '';
            for (let i = 0; i < urls.length; i++) {
                let ep = 0, qs = '';
                // 一集一条（本站常态）也必须带上集号：以前要求 urls.length > 1 才算，
                // 单条时 ep 落成 0、seq 退回 i+1，于是 19 集全叫「第01集」——
                // 面板上看着像抓到了，可插件按集号收口会把它们并成同一条。
                if (sameEp) {
                    ep = start;
                    if (urls.length > 1) { qs = detectQuality(urls[i], i); if (qs) qs = '_' + qs; }
                } else if (hasRange) ep = start + i;
                const original = ep > 0 ? `第${pad(ep)}集${qs}` : '';
                const entry = { url: urls[i], seq: ep > 0 ? ep : (i + 1), original, baseTitle, referer: pageRef, name: '' };
                entry.name = composeName(entry);
                entries.push(entry);
            }
        }
        return entries;
    }
    function buildM3u8TxtContent(entries) {
        const saveDir = CONFIG.SAVE_DIR ? CONFIG.SAVE_DIR.replace(/\\/g, '/') : '';
        return entries.map(e => {
            const name = e.name || 'video';
            const referer = e.referer || location.href;
            switch (CONFIG.M3U8_TXT_FORMAT) {
                case 'n-m3u8dl-re': {
                    const parts = [e.url, `--save-name "${escapeCmdArg(name)}"`];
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

    // ---------- 渲染 ----------
    function renderResults(results) {
        const list = document.getElementById('duanju-list');
        const summary = document.getElementById('duanju-summary');
        if (!list) return;
        const allEntries = generateM3u8Entries(results);
        const nameMap = new Map();
        allEntries.forEach(e => nameMap.set(e.url, e));
        const m3u8Name = results.length ? buildTxtFilename(results, CONFIG.M3U8_OUTPUT_SUFFIX) : '—';

        let html = '';
        results.forEach((r, i) => {
            html += `<div style="margin-bottom:12px;padding-bottom:10px;border-bottom:1px solid #27272a;">`;
            const urls = (r.videos || []).filter(isM3u8Url);
            const displayName = urls.length ? (nameMap.get(urls[0])?.name || r.title) : r.title;
            const okMark = urls.length ? '✅' : (r._error ? '❌' : '⏳');
            html += `<div style="color:#fbbf24;font-weight:bold;">${okMark} [${i + 1}] ${escapeHtml(displayName)}</div>`;
            if (urls.length) {
                urls.forEach(v => {
                    const entry = nameMap.get(v);
                    const nm = entry ? entry.name + '.ts' : 'video.ts';
                    const referer = (entry && entry.referer) || r.url || location.href;
                    html += `<div class="duanju-video-row" data-video-url="${escapeHtml(v)}" data-video-name="${escapeHtml(entry ? entry.name : 'video')}" data-video-referer="${escapeHtml(referer)}" style="margin-left:6px;word-break:break-all;cursor:context-menu;padding:2px 4px;">
                        <span style="color:#22d3ee;font-weight:bold;">${escapeHtml(nm)}</span>
                        <div style="color:#4ade80;margin-left:6px;">${escapeHtml(v)}</div>
                    </div>`;
                });
            } else if (r._error) {
                html += `<div style="color:#f87171;margin-left:6px;font-size:11px;">❌ ${escapeHtml(r._error)}</div>`;
            } else {
                html += `<div style="color:#71717a;margin-left:6px;font-size:11px;">等待抓取…</div>`;
            }
            html += `</div>`;
        });
        list.innerHTML = html;

        const doneEps = results.filter(r => (r.videos || []).some(isM3u8Url)).length;
        const failEps = results.length - doneEps;
        summary.innerHTML = `
            <span style="color:#4ade80;">✓ ${doneEps}</span> / <span style="color:#f87171;">✗ ${failEps}</span> · 共 ${results.length} 集 ·
            <span style="color:#22d3ee;">${allEntries.length}</span> 条<br>
            <span style="color:#e4e4e7;">📄 文件名: </span><span style="color:#22d3ee;">${escapeHtml(m3u8Name)}</span>
            <span style="color:#71717a;">(${allEntries.length} 行 · ${escapeHtml(CONFIG.M3U8_TXT_FORMAT)})</span>
        `;
        persistResults(results);
        updateLogStatsLabel();
    }

    // ==================== 抓取当前页 ====================
    async function crawlCurrentPageOnly() {
        if (_crawlCurrentBusy) return;
        _crawlCurrentBusy = true;
        try {
            ensurePanel();
            const meta = getMetaFromPage();
            if (!meta) { alert('请进入某集播放页（URL 需包含 /drama/{id}/ep-{n}/）'); return; }

            setStatus('⏳ 读取第' + pad(meta.currentEp) + '集清单...');
            // 直接抓当前地址的 SSR HTML：contentUrl 一定属于这一集（客户端路由换了集、
            // document 里的 JSON-LD 还是旧的，不能当准）。失败再退回页面内嵌 / 已捕获。
            let url = (await crawlEpViaHttp(location.href, meta.currentEp))[0] || '';
            if (!url) url = readManifestFromDoc(document, location.href);
            if (!url) {
                setStatus('⏳ 扫描 Performance 中...');
                scanPerformance();
                let urls = capturedM3u8.get(meta.currentEp) || [];
                for (let i = 0; i < 20 && !urls.length; i++) {
                    await sleep(CONFIG.PERFORMANCE_POLL_MS);
                    scanPerformance();
                    urls = capturedM3u8.get(meta.currentEp) || [];
                    if (!urls.length) setStatus(`⏳ 等待 m3u8 出现... (${Math.round((i + 1) * 0.6)}s)`);
                }
                url = urls[0] || '';
            }
            if (!url) {
                CrawlLog.warn(`第${pad(meta.currentEp)}集 仍未捕获。请先点击页面播放按钮，等视频开始播放后再试。`);
                setStatus('⚠️ 未捕获 m3u8，请先点击页面播放按钮');
                return;
            }
            const panelResults = adaptToPanelResults([{ ep: meta.currentEp, url }], meta);
            renderResults(panelResults);
            CrawlLog.ok(`抓取当前页 · 第${meta.currentEp}集 · ${url.slice(0, 90)}`);
            setStatus(`✅ 第${meta.currentEp}集已提取`);
        } finally {
            _crawlCurrentBusy = false;
        }
    }

    // ==================== 批量爬取 ====================

    /**
     * 直接抓这一集的 HTML（同源，走 GM_xmlhttpRequest → 页面 fetch，自带 Cookie），
     * 从 JSON-LD 的 contentUrl 取清单地址。不加载播放器、不跑 hook、不等播放。
     */
    function crawlEpViaHttp(epUrl, expectedEp) {
        return new Promise((resolve) => {
            let done = false;
            const finish = (url) => {
                if (done) return;
                done = true;
                resolve(url ? [url] : []);
            };
            const timer = setTimeout(() => finish(''), 12000);
            // 装成油猴脚本跑、或垫片没注入时退回 fetch：同源 + credentials 一样带 Cookie
            if (typeof GM_xmlhttpRequest !== 'function') {
                fetch(epUrl, { credentials: 'include' })
                    .then(r => r.text())
                    .then(t => { clearTimeout(timer); finish(manifestFromText(t, epUrl)); })
                    .catch(() => { clearTimeout(timer); finish(''); });
                return;
            }
            try {
                GM_xmlhttpRequest({
                    method: 'GET',
                    url: epUrl,
                    timeout: 12000,
                    headers: { 'Accept': 'text/html,application/xhtml+xml' },
                    onload: (r) => {
                        clearTimeout(timer);
                        const html = (r && (r.responseText || r.response)) || '';
                        const u = manifestFromText(html, epUrl);
                        if (u) CrawlLog.debug(`第${pad(expectedEp)}集 · HTML 内嵌清单命中`);
                        finish(u);
                    },
                    onerror: () => { clearTimeout(timer); finish(''); },
                    ontimeout: () => { clearTimeout(timer); finish(''); },
                });
            } catch (e) {
                clearTimeout(timer);
                finish('');
            }
        });
    }

    function crawlEpViaIframe(epUrl, expectedEp) {
        return new Promise((resolve) => {
            const iframe = document.createElement('iframe');
            iframe.style.cssText = 'position:fixed;left:-9999px;top:-9999px;width:1280px;height:720px;border:0;visibility:hidden;';
            iframe.src = epUrl;
            let finished = false;
            const localUrls = [];
            let settleTimer = null;
            let handler = null;

            const finish = (reason) => {
                if (finished) return;
                finished = true;
                if (settleTimer) clearTimeout(settleTimer);
                if (handler) window.removeEventListener('message', handler);
                try { iframe.remove(); } catch (e) {}
                CrawlLog.debug(`iframe 完成 · 第${expectedEp}集 · ${reason} · 捕获=${localUrls.length}`);
                resolve(localUrls);
            };

            handler = (e) => {
                if (!e.data || e.data.type !== 'liz-m3u8' || e.data.ep !== expectedEp) return;
                if (!localUrls.includes(e.data.url)) localUrls.push(e.data.url);
                if (settleTimer) clearTimeout(settleTimer);
                settleTimer = setTimeout(() => finish('captured'), CONFIG.IFRAME_SETTLE_MS);
            };
            window.addEventListener('message', handler);

            iframe.addEventListener('load', () => {
                // iframe 里没有我们的 hook（插件只往主 frame 注入），所以不能等
                // `liz-m3u8` 消息 —— 那套只在本脚本被注入到 iframe 时才成立。
                // 同源文档可以直接读：JSON-LD 里就写着这一集的 manifest。
                try {
                    const doc = iframe.contentDocument;
                    if (doc) {
                        const u = readManifestFromDoc(doc, iframe.src || epUrl);
                        if (u) {
                            localUrls.push(u);
                            setTimeout(() => finish('doc'), 200);
                            return;
                        }
                    }
                } catch (e) { }
                // 读不到再试试点播放，让页面自己出 m3u8（极少见：个别集是客户端拼的地址）
                try {
                    const doc = iframe.contentDocument;
                    const btn = doc && doc.querySelector('.player__play, .vp-center button[aria-label="播放"]');
                    if (btn) setTimeout(() => { try { btn.click(); } catch (e) { } }, 200);
                } catch (e) { }
            });

            setTimeout(() => finish('timeout'), CONFIG.IFRAME_TIMEOUT_MS);
            document.body.appendChild(iframe);
        });
    }

    async function asyncPool(concurrency, tasks) {
        const results = [];
        const executing = [];
        // 摘槽位必须判 -1：竞态下这个 promise 可能已经不在表里，
        // splice(-1, 1) 会删掉「最后一个还在跑的任务」，并发上限被悄悄抬高。
        const release = (e) => {
            const i = executing.indexOf(e);
            if (i >= 0) executing.splice(i, 1);
        };
        for (const task of tasks) {
            // 单集任务异常不能冒泡：asyncPool 整体 reject 的话，主流程剩下的收尾
            //（渲染结果、复位按钮、写日志）全被跳过，界面就卡在「运行中」。
            const p = Promise.resolve().then(() => task()).catch(err => {
                try { console.error('[asyncPool] 单集任务异常:', err); } catch (e) {}
                return null;
            });
            results.push(p);
            if (concurrency <= tasks.length) {
                let e;
                e = p.then(() => release(e), () => release(e));
                executing.push(e);
                if (executing.length >= concurrency) await Promise.race(executing);
            }
        }
        const all = await Promise.all(results);
        return all.filter(Boolean);
    }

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
        const meta = getMetaFromPage();
        if (!meta) { CrawlLog.error('无法解析剧集信息'); setStatus('❌ 请进入播放页'); return; }

        CrawlLog.info('══════════════════════════════════════');
        CrawlLog.info(`🚀 开始 | ${meta.name} | ID=${meta.id} | 总集=${meta.total} | 当前=${meta.currentEp}`);
        isRunning = true; state.shouldStop = false;
        setStartButtonState(true);
        setProgress(0, meta.total);
        const t0 = performance.now();

        scanPerformance();
        const results = [];
        let doneCount = 0;

        // 每一集（含当前集）都去抓它自己的 HTML：SSR 回来的 contentUrl 一定属于那一集。
        // 不用「先读当前页 JSON-LD」是因为这个站是 NuxtLink 客户端路由 —— 点下一集时
        // document 不重新加载，head 里的 JSON-LD 可能还停在上一个集，
        // 拿它当当前集的清单会把第 1 集的地址挂到第 2 集名下（比抓不到更糟）。
        const curEmbedded = readManifestFromDoc(document, location.href);
        const curCaptured = (capturedM3u8.get(meta.currentEp) || [])[0] || '';
        const links = getEpisodeLinks(meta).map(l =>
            l.ep === meta.currentEp ? { ep: l.ep, url: location.href } : l);

        const tasks = links.map(({ ep, url }) => async () => {
            if (state.shouldStop) { doneCount++; setProgress(doneCount, meta.total); return { ep, url: null, error: '已取消' }; }
            setStatus(`⚡ ${doneCount}/${meta.total} · 抓取第${pad(ep)}集...`);
            // 先 HTTP 抓这一集的 HTML（毫秒级、带 Cookie），失败才退回 iframe。
            // 之前一律走 iframe：插件只往主 frame 注入脚本，iframe 里没人 hook，
            // 只能干等 15 秒超时 —— 表现就是「每一集都抓不到」。
            let urls = await crawlEpViaHttp(url, ep);
            let via = 'HTML';
            if (!urls.length && ep === meta.currentEp) {
                // 当前集兜底：页面里已经有的（内嵌 / 已播放捕获）总比没有强
                const u = curEmbedded || curCaptured;
                if (u) { urls = [u]; via = curEmbedded ? '页面内嵌' : 'Performance'; }
            }
            if (!urls.length) {
                urls = await crawlEpViaIframe(url, ep);
                via = 'iframe';
            }
            doneCount++; setProgress(doneCount, meta.total);
            if (urls.length) { CrawlLog.ok(`第${pad(ep)}集 ✅ [${via}]`); return { ep, url: urls[0] }; }
            CrawlLog.warn(`第${pad(ep)}集 ⚠️ 未取到清单`);
            return { ep, url: null, error: '未取到清单' };
        });

        const fetched = await asyncPool(CONFIG.CONCURRENCY, tasks);
        results.push(...fetched);
        results.sort((a, b) => a.ep - b.ep);

        renderResults(adaptToPanelResults(results, meta));
        const valid = results.filter(r => r.url).length;
        const elapsed = ((performance.now() - t0) / 1000).toFixed(1);
        CrawlLog.info(`📊 完成: 成功 ${valid}/${results.length} · 用时 ${elapsed}s`);
        setStatus(`✅ ${valid}/${results.length} 集 · ${elapsed}s`);
        isRunning = false; setStartButtonState(false); state.shouldStop = false;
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

        CrawlLog.info(`面板就绪 (${SCRIPT_VERSION}) | ${location.host}${location.pathname}`);
        // 打印一次指纹头，方便 Debug
        try {
            const fp = getFingerprintHeaders(location.href);
            CrawlLog.debug('指纹头:\n' + Object.entries(fp).map(([k, v]) => `  ${k}: ${v}`).join('\n'));
        } catch (e) {}

        window.addEventListener('liz-m3u8', (e) => {
            const { ep } = e.detail || {};
            CrawlLog.ok(`捕获 · 第${pad(ep)}集 m3u8`);
            setStatus(`✅ 第${ep}集已捕获，可点「抓取当前页」`);
        });

        scanSources();
        setTimeout(scanPerformance, 800);
        setTimeout(scanPerformance, 2000);

        let tries = 0;
        const timer = setInterval(() => {
            tries++;
            const meta = getMetaFromPage();
            if (meta) {
                clearInterval(timer);
                CrawlLog.info(`就绪 | ${meta.name} | ${meta.total}集 | 当前${meta.currentEp}集`);
                setStatus(`就绪 · ${meta.name} · 共${meta.total}集`);
                const hint = document.getElementById('duanju-start-hint');
                if (hint) hint.textContent = '点击「开始爬取」批量抓取（iframe 模式）';
            } else if (tries > 60) {
                clearInterval(timer);
                CrawlLog.warn('meta 解析超时，请确认在 /drama/{id}/ep-{n}/ 页面');
                setStatus('⚠️ 请进入播放页');
            }
        }, 100);
    }

    GM_registerMenuCommand('🎬 抓取当前页视频', () => { ensurePanel(); crawlCurrentPageOnly(); });
    GM_registerMenuCommand('🚀 打开面板 / 抓取全部集', () => { ensurePanel(); startCrawl(); });
    GM_registerMenuCommand('🐛 切换 Debug 模式', () => {
        ensurePanel(); CrawlLog.setDebug(!CrawlLog.debugEnabled);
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
        copyToClipboard(text).then(() => { CrawlLog.info('日志已复制'); alert('日志已复制（' + CrawlLog.count() + ' 条）'); });
    });

    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', init);
    else init();
})();