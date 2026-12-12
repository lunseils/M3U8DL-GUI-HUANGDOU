// ==UserScript==
// @name         柚子短剧 M3U8 爬取器（Pro v1.1 · youzidj.com / yzdju.cc 镜像）
// @namespace    http://tampermonkey.net/
// @version      1.1
// @description  柚子短剧：Performance+XHR+fetch+MSE Hook 捕获 m3u8 + iframe 并发逐集 + Fluent-M3U8 三字段；适配 /dramas/<slug>/season-N/episode-N/ 播放页
// @author       You
// @match        *://youzidj.com/*
// @match        *://*.youzidj.com/*
// @match        *://yzdju.cc/*
// @match        *://*.yzdju.cc/*
// @grant        GM_xmlhttpRequest
// @grant        GM_setValue
// @grant        GM_getValue
// @grant        GM_registerMenuCommand
// @connect      *
// @run-at       document-start
// ==/UserScript==

(function () {
    'use strict';

    const SCRIPT_VERSION = 'v1.0';

    // ==================== 1. 网络 Hook（主窗口 + iframe 共用） ====================
    const capturedM3u8 = new Map();
    const _seenUrls = new Set();

    const IS_IFRAME = (function () {
        try { return window.top !== window.self; } catch (e) { return true; }
    })();

    function getPathInfo() {
        const m = location.pathname.match(/\/dramas\/([^\/]+)\/season-(\d+)\/episode-(\d+)\/?/);
        return m ? { slug: m[1], season: parseInt(m[2], 10) || 1, ep: parseInt(m[3], 10) } : null;
    }

    function isM3u8Like(url) {
        if (!url || typeof url !== 'string') return false;
        const s = String(url);
        return /\.m3u8(?:[?#]|$)/i.test(s)
            || /\/m3u8(?:\/|[?#]|$)/i.test(s)
            || /[?&](?:type|format)=m3u8/i.test(s)
            || /\/hls\//i.test(s);
    }

    function feedM3u8(rawUrl) {
        if (!rawUrl || typeof rawUrl !== 'string') return;
        if (!isM3u8Like(rawUrl)) return;
        // ★ 修复：相对路径转绝对 URL，否则导出的链接不完整
        let url;
        try { url = new URL(rawUrl, location.href).href; } catch (e) { url = rawUrl; }
        if (_seenUrls.has(url)) return;
        const info = getPathInfo();
        if (!info) return;
        _seenUrls.add(url);
        const ep = info.ep;
        if (!capturedM3u8.has(ep)) capturedM3u8.set(ep, []);
        capturedM3u8.get(ep).push(url);
        console.log(`[柚子] 捕获 m3u8 · 第${ep}集:`, url);
        if (IS_IFRAME) {
            try { window.parent.postMessage({ type: 'yo-m3u8', ep, url }, '*'); } catch (e) {}
        } else {
            try { window.dispatchEvent(new CustomEvent('yo-m3u8', { detail: { ep, url } })); } catch (e) {}
        }
    }

    // ★ 从 JSON-LD VideoObject.contentUrl 直接提取完整 m3u8（页面 SSR 已提供）
    function scanPlayerData() {
        try {
            const info = getPathInfo();
            if (!info) return;
            const player = document.querySelector('#player[data-video][data-version]');
            if (!player) return;
            const vid = player.getAttribute('data-video');
            const ver = player.getAttribute('data-version');
            if (vid && ver) {
                const url = `${location.origin}/media/${vid}/${ver}/master.m3u8`;
                feedM3u8(url);
            }
        } catch (e) {}
    }

    function scanJsonLd() {
        try {
            const info = getPathInfo();
            if (!info) return;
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
                    if (cu && isM3u8Like(cu)) feedM3u8(cu);
                }
            }
        } catch (e) {}
    }

    function scanPerformance() {
        try {
            const entries = performance.getEntriesByType('resource');
            for (const e of entries) {
                if (e && e.name && isM3u8Like(e.name)) feedM3u8(e.name);
            }
        } catch (e) {}
    }
    try {
        const po = new PerformanceObserver((list) => {
            for (const entry of list.getEntries()) {
                if (entry.name && isM3u8Like(entry.name)) feedM3u8(entry.name);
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
                setTimeout(scanPerformance, 500);
                setTimeout(scanPerformance, 1500);
                const _append = sb.appendBuffer;
                sb.appendBuffer = function (data) {
                    if (!sb.__yoMseTouched) {
                        sb.__yoMseTouched = true;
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
                    const btn = document.querySelector('#start-playback, #toggle-play, .player-start, .player-center-transport button');
                    if (btn) btn.click();
                } catch (e) {}
            }, 300);
            setTimeout(scanJsonLd, 300);
            setTimeout(scanPlayerData, 400);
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
    function isM3u8Url(url) { return isM3u8Like(url); }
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
            console.log(`[柚子] [${String(level).padEnd(5)}] ${msg}`);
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
            try { GM_setValue('yo_debug', !!on); } catch (e) {}
            this.add('INFO', `Debug 模式已 ${on ? '开启' : '关闭'}`);
            scheduleLogRender();
        },
        setAutoScroll(on) { this.autoScroll = !!on; try { GM_setValue('yo_autoscroll', !!on); } catch (e) {} },
        _scheduleSave() {
            if (this._saveTimer) return;
            this._saveTimer = setTimeout(() => { this._saveTimer = null; this.save(); }, 1500);
        },
        save() { try { GM_setValue('yo_logs', JSON.stringify(this.entries.slice(-CONFIG.LOG_MAX_PERSIST))); } catch (e) {} },
        load() {
            try { const a = JSON.parse(GM_getValue('yo_logs', '[]')); if (Array.isArray(a)) this.entries = a.filter(e => e && e.ts && typeof e.msg === 'string'); } catch (e) { this.entries = []; }
            try { this.debugEnabled = !!GM_getValue('yo_debug', false); } catch (e) {}
            try { this.autoScroll = GM_getValue('yo_autoscroll', true) !== false; } catch (e) {}
        },
        clear() { this.entries = []; try { GM_setValue('yo_logs', '[]'); } catch (e) {} scheduleLogRender(); },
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
        const epLinks = document.querySelectorAll('.series-episode-link[href*="/episode-"]').length;
        lines.push(`选集网格     : ${epLinks} 个链接`);
        const h1 = document.querySelector('.p-watch-caption-text') || document.querySelector('h1');
        lines.push(`h1           : ${h1?.textContent?.trim() || '(无)'}`);
        const video = document.querySelector('video');
        lines.push(`video src    : ${video?.getAttribute('src')?.slice(0, 60) || '(无)'}`);
        lines.push(`--- Performance ---`);
        try {
            const perf = performance.getEntriesByType('resource');
            const m3u8Perf = perf.filter(e => isM3u8Like(e.name));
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
        // 主标题：.p-watch-caption-text（"剧名 · 第1季"）
        const cap = document.querySelector('.p-watch-caption-text');
        if (cap) name = (cap.textContent || '').trim();
        if (!name) {
            const dock = document.querySelector('[data-watch-sheet-title]');
            if (dock) name = (dock.getAttribute('data-work-title') || dock.textContent || '').trim();
        }
        if (!name) {
            const crumb = document.querySelector('.watch-topbar li[aria-current="page"]');
            if (crumb) name = (crumb.textContent || '').trim();
        }
        if (!name) name = document.title.replace(/\s*[-|_·].*$/, '').trim();
        if (!name) name = '柚子短剧';

        let total = 0;
        document.querySelectorAll('.series-episode-link[href*="/episode-"]').forEach(a => {
            const m = a.getAttribute('href')?.match(/episode-(\d+)/);
            if (m) total = Math.max(total, parseInt(m[1], 10));
        });
        if (!total) total = info.ep;
        if (total < info.ep) total = info.ep;
        return { id: info.slug, season: info.season, total, currentEp: info.ep, name };
    }

    function buildEpUrlFor(meta, ep) {
        return `${location.origin}/dramas/${meta.id}/season-${meta.season}/episode-${ep}/`;
    }

    function getEpisodeLinks(meta) {
        const map = new Map();
        document.querySelectorAll('.series-episode-link[href*="/episode-"]').forEach(a => {
            const href = a.getAttribute('href');
            const m = href?.match(/episode-(\d+)/);
            if (m) map.set(parseInt(m[1], 10), new URL(href, location.origin).href);
        });
        const out = [];
        for (let i = 1; i <= meta.total; i++) out.push({ ep: i, url: map.get(i) || buildEpUrlFor(meta, i) });
        return out;
    }

    // ---------- 存储 / 适配 ----------
    let _lastResultsCache = [];
    function getCachedResults() { return _lastResultsCache; }
    function persistResults(results) {
        _lastResultsCache = results || [];
        try { GM_setValue('yo_current', JSON.stringify(_lastResultsCache)); } catch (e) {}
    }
    function adaptToPanelResults(rawResults, meta) {
        return rawResults.map(r => ({
            url: buildEpUrlFor(meta, r.ep),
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
        if (panel && panel.dataset.yoVersion === SCRIPT_VERSION) return panel;
        if (panel) { try { panel.remove(); } catch (e) {} }

        panel = document.createElement('div');
        panel.id = 'duanju-panel';
        panel.dataset.yoVersion = SCRIPT_VERSION;
        panel.style.cssText = `position:fixed;top:12px;right:12px;z-index:2147483646;width:780px;max-width:94vw;max-height:90vh;overflow:auto;background:#18181b;color:#e4e4e7;font:12px/1.55 ui-monospace,Menlo,monospace;padding:14px;border-radius:10px;box-shadow:0 12px 48px rgba(0,0,0,0.75);border:1px solid #3f3f46;`;
        panel.innerHTML = `
            <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:10px;">
                <b style="color:#fff;font-size:13px;">⚡ 柚子短剧 · Fluent-M3U8 三字段</b>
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
            const fname = `yo_log_${d.getFullYear()}${p(d.getMonth() + 1)}${p(d.getDate())}_${p(d.getHours())}${p(d.getMinutes())}${p(d.getSeconds())}.txt`;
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
        if (!titles.length) return '柚子短剧';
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
                if (sameEp && urls.length > 1) {
                    ep = start; qs = detectQuality(urls[i], i); if (qs) qs = '_' + qs;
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
            if (!meta) { alert('请进入某集播放页（URL 需包含 /dramas/<slug>/season-N/episode-N/）'); return; }

            setStatus('⏳ 扫描 Performance 中...');
            scanPerformance();
            let urls = capturedM3u8.get(meta.currentEp) || [];
            for (let i = 0; i < 20 && !urls.length; i++) {
                await sleep(CONFIG.PERFORMANCE_POLL_MS);
                scanPerformance();
                urls = capturedM3u8.get(meta.currentEp) || [];
                if (!urls.length) setStatus(`⏳ 等待 m3u8 出现... (${Math.round((i + 1) * 0.6)}s)`);
            }
            if (!urls.length) {
                CrawlLog.warn(`第${pad(meta.currentEp)}集 仍未捕获。请先点击页面播放按钮，等视频开始播放后再试。`);
                setStatus('⚠️ 未捕获 m3u8，请先点击页面播放按钮');
                return;
            }
            const panelResults = adaptToPanelResults([{ ep: meta.currentEp, url: await authorizePlayback(videoIdOf(urls[0]), urls[0]) }], meta);
            renderResults(panelResults);
            CrawlLog.ok(`抓取当前页 · 第${meta.currentEp}集 · ${urls[0].slice(0, 90)}`);
            setStatus(`✅ 第${meta.currentEp}集已提取`);
        } finally {
            _crawlCurrentBusy = false;
        }
    }

    // ==================== 批量爬取 ====================
    // ★ 绕过 CSP frame-ancestors：直接用 GM_xmlhttpRequest 拉取页面 HTML，从 JSON-LD 提取 contentUrl
    function extractM3u8FromHtml(html) {
        if (!html) return null;
        const urls = [];
        // 1) JSON-LD contentUrl
        const re = /"contentUrl"\s*:\s*"([^"]+?\.m3u8[^"]*)"/gi;
        let m;
        while ((m = re.exec(html)) !== null) {
            try { urls.push(m[1].replace(/\\\//g, '/')); } catch (e) {}
        }
        // 2) /media/<videoId>/<versionId>/master.m3u8 直链
        const re2 = /https?:\/\/[^"'\s<>]+?\/media\/[^"'\s<>]+?\/master\.m3u8/gi;
        while ((m = re2.exec(html)) !== null) urls.push(m[0]);
        if (!urls.length) return null;
        // 优先 master.m3u8
        const master = urls.find(u => /master\.m3u8/i.test(u));
        let url = master || urls[0];
        try { url = new URL(url, location.href).href; } catch (e) {}
        return url;
    }

    /**
     * 播放授权。
     *
     * 站点的 master.m3u8 是「裸地址 + 凭证 Cookie」两件套：裸地址直接请求会返回
     * 403 `{"error":"播放凭证已过期，请重新开始播放"}`。凭证由播放器开播时调
     * `POST /api/playback/<videoId>?mode=mse&startup=1` 下发（响应头 Set-Cookie，
     * 播放器自己取流用的是 credentials:'same-origin'，没有任何鉴权头），
     * 过期时间在响应的 expires_at 里。
     *
     * 所以「从 JSON-LD 抄出地址」只是拿到一半：必须顺手把这个接口敲一次，
     * 让凭证 Cookie 落在浏览器里 —— 插件推送时按 URL 捞 Cookie，程序才带得上。
     * 接口返回的 url 与 JSON-LD 同名同路径（不带 query），能拿到就用它的。
     * 失败不致命：退回原地址，下载端最多报 403。
     */
    function videoIdOf(url) {
        const m = String(url || '').match(/\/media\/([0-9a-fA-F-]{8,64})\//);
        return m ? m[1] : '';
    }

    async function authorizePlayback(videoId, fallbackUrl) {
        if (!videoId) return fallbackUrl;
        const api = `${location.origin}/api/playback/${encodeURIComponent(videoId)}?mode=mse&startup=1`;
        // 授权接口挂了不能把整轮抓取一起拖死：8 秒拿不到就按原地址继续
        const ac = new AbortController();
        const timer = setTimeout(() => { try { ac.abort(); } catch (e) {} }, 8000);
        try {
            const r = await fetch(api, {
                method: 'POST',
                credentials: 'same-origin',
                headers: { 'Content-Type': 'application/json' },
                body: '{}',
                signal: ac.signal,
            });
            if (!r.ok) {
                CrawlLog.warn(`授权失败 · ${videoId.slice(0, 8)} · HTTP ${r.status}`);
                return fallbackUrl;
            }
            const j = await r.json();
            const u = j && typeof j.url === 'string' ? j.url : '';
            if (!u) return fallbackUrl;
            const abs = new URL(u, location.origin).href;
            return isM3u8Like(abs) ? abs : fallbackUrl;
        } catch (e) {
            CrawlLog.warn(`授权异常 · ${videoId.slice(0, 8)} · ${e && e.message}`);
            return fallbackUrl;
        } finally {
            clearTimeout(timer);
        }
    }

    function crawlEpViaGM(epUrl, expectedEp) {
        return new Promise((resolve) => {
            try {
                GM_xmlhttpRequest({
                    method: 'GET',
                    url: epUrl,
                    timeout: CONFIG.IFRAME_TIMEOUT_MS,
                    headers: { 'Referer': location.href, 'User-Agent': navigator.userAgent || '' },
                    onload: async function (resp) {
                        const found = extractM3u8FromHtml(resp && resp.responseText);
                        if (!found) { resolve([]); return; }
                        // 先向播放接口要一次授权，凭证 Cookie 才会进浏览器（插件推的是它）
                        const url = await authorizePlayback(videoIdOf(found), found);
                        resolve([url]);
                    },
                    onerror: function () { resolve([]); },
                    ontimeout: function () { resolve([]); }
                });
            } catch (e) {
                resolve([]);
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
                if (!e.data || e.data.type !== 'yo-m3u8' || e.data.ep !== expectedEp) return;
                if (!localUrls.includes(e.data.url)) localUrls.push(e.data.url);
                if (settleTimer) clearTimeout(settleTimer);
                settleTimer = setTimeout(() => finish('captured'), CONFIG.IFRAME_SETTLE_MS);
            };
            window.addEventListener('message', handler);

            iframe.addEventListener('load', () => {
                try {
                    const doc = iframe.contentDocument;
                    if (!doc) return;
                    // 年龄门：未确认时先点「我已成年，继续访问」
                    try {
                        const gate = doc.querySelector('#youzi-browser-age-confirmation:not([open])');
                        const ageBtn = doc.querySelector('#youzi-browser-age-confirmation .age-continue');
                        if (gate && ageBtn) ageBtn.click();
                    } catch (e) {}

                    setTimeout(() => {
                        try {
                            // 柚子站需点击「播放视频」遮罩按钮才触发 m3u8 请求
                            const btn = doc.querySelector('#start-playback, .player-start, #toggle-play, .player-center-transport button');
                            if (btn) btn.click();
                        } catch (e) {}
                        // 延迟再点一次，等待播放器就绪
                        setTimeout(() => {
                            try {
                                const btn2 = doc.querySelector('#toggle-play, #start-playback, .player-start');
                                if (btn2) btn2.click();
                            } catch (e) {}
                        }, 600);
                    }, 200);
                } catch (e) {}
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

        scanJsonLd();
        scanPlayerData();
        scanPerformance();
        const results = [];
        let doneCount = 0;

        const curUrls = capturedM3u8.get(meta.currentEp) || [];
        if (curUrls.length) {
            // 主窗口抓到的地址也要敲一次授权：演到一半凭证可能已经过期，
            // 而插件是在脚本跑完那一刻才把 Cookie 抓走的。
            const cur = await authorizePlayback(videoIdOf(curUrls[0]), curUrls[0]);
            results.push({ ep: meta.currentEp, url: cur });
            CrawlLog.ok(`第${pad(meta.currentEp)}集 ✅ [主窗口 Performance]`);
            doneCount++;
            setProgress(doneCount, meta.total);
        } else {
            CrawlLog.warn(`第${pad(meta.currentEp)}集 ⚠️ 主窗口尚未捕获，将走 GM HTML`);
        }

        const links = getEpisodeLinks(meta).filter(l => l.ep !== meta.currentEp || !curUrls.length);
        const tasks = links.map(({ ep, url }) => async () => {
            if (state.shouldStop) { doneCount++; setProgress(doneCount, meta.total); return { ep, url: null, error: '已取消' }; }
            setStatus(`⚡ ${doneCount}/${meta.total} · 抓取第${pad(ep)}集...`);
            let urls = await crawlEpViaGM(url, ep);
            let via = 'GM HTML';
            if (!urls.length) { urls = await crawlEpViaIframe(url, ep); via = 'iframe'; }
            doneCount++; setProgress(doneCount, meta.total);
            if (urls.length) { CrawlLog.ok(`第${pad(ep)}集 ✅ [${via}]`); return { ep, url: urls[0] }; }
            CrawlLog.warn(`第${pad(ep)}集 ⚠️ 未捕获`);
            return { ep, url: null, error: '未捕获' };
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

        window.addEventListener('yo-m3u8', (e) => {
            const { ep } = e.detail || {};
            CrawlLog.ok(`捕获 · 第${pad(ep)}集 m3u8`);
            setStatus(`✅ 第${ep}集已捕获，可点「抓取当前页」`);
        });

        scanJsonLd();
        scanPlayerData();
        setTimeout(scanJsonLd, 500);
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
                CrawlLog.warn('meta 解析超时，请确认在 /dramas/<slug>/season-N/episode-N/ 页面');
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