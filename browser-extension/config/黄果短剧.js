// ==UserScript==
// @name         黄果短剧爬取器（Pro v20.5 - Fluent 3 字段并发加速版）
// @namespace    http://tampermonkey.net/
// @version      20.5
// @description  黄果短剧：Hook XHR/fetch 捕获 m3u8 + iframe 并发加速 + Fluent-M3U8 三字段（含 x-cdn-auth）
// @author       You
// @match        https://huangguoai.com/video/*
// @match        https://huangguoac.com/video/*
// @match        https://ys8y.qxeylvrkf.cc/*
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

    // ==================== 全局 m3u8 Hook（所有 frame） ====================
    (function installHook() {
        const HOOK_FLAG = '__huangguo_hook_v24__';
        if (window[HOOK_FLAG]) return;
        window[HOOK_FLAG] = true;

        function getEpFromPath() {
            const m = location.pathname.match(/\/ep-(\d+)\//);
            if (m) return parseInt(m[1], 10);
            try {
                const q = new URLSearchParams(location.search);
                const v = q.get('ep') || q.get('from');
                if (v && /^\d+$/.test(v)) return parseInt(v, 10);
            } catch (e) {}
            return 1;
        }
        function isM3u8Url(url) {
            if (!url) return false;
            const s = String(url);
            return /\.m3u8(?:[?#]|$)/i.test(s)
                || /[?&](?:type|format)=m3u8/i.test(s)
                || /\/m3u8(?:\/|\?|$)/i.test(s)
                || /^https?:\/\/ys8y\.qxeylvrkf\.cc(?:\/|$)/i.test(s)
                || /^https?:\/\/yd-lphu-hls\.tjyyjk\.cn(?:\/|$)/i.test(s);
        }
        function emit(url, source) {
            try {
                if (!isM3u8Url(url)) return;
                const u = String(url);
                window.__huangguo_captured = window.__huangguo_captured || [];
                if (window.__huangguo_captured.some(r => r.url === u)) return;
                const rec = { url: u, ts: Date.now(), ep: getEpFromPath(), source: source || 'unknown', _sent: false };
                window.__huangguo_captured.push(rec);
                if (!IS_TOP) {
                    try {
                        window.top.postMessage({ __huangguo_m3u8_capture__: rec }, '*');
                        rec._sent = true;
                    } catch (e) {}
                    return;
                }
                try {
                    window.dispatchEvent(new CustomEvent('huangguo:hook', { detail: rec }));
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

        try {
            const desc = Object.getOwnPropertyDescriptor(HTMLMediaElement.prototype, 'src');
            if (desc && desc.set && desc.configurable) {
                Object.defineProperty(HTMLMediaElement.prototype, 'src', {
                    configurable: true,
                    get: desc.get,
                    set: function (v) {
                        try { if (isM3u8Url(v)) emit(v, 'video-src'); } catch (e) {}
                        return desc.set.call(this, v);
                    },
                });
            }
        } catch (e) {}

        // ==================== 【新增】iframe 内自动触发播放（SPA 兜底） ====================
        if (!IS_TOP) {
            const triggerPlay = () => {
                try {
                    document.querySelectorAll('video').forEach(v => {
                        try {
                            if (!v.src && !v.currentSrc) { v.muted = true; v.play().catch(() => {}); }
                            else if (v.paused) { v.muted = true; v.play().catch(() => {}); }
                        } catch (e) {}
                    });
                    document.querySelectorAll(
                        '.xgplayer-start, .xgplayer-play, [data-play-btn], [data-play-trigger], [data-xg-play]'
                    ).forEach(btn => {
                        try { if (btn && !btn.disabled) btn.click(); } catch (e) {}
                    });
                } catch (e) {}
            };
            setTimeout(triggerPlay, 500);
            setTimeout(triggerPlay, 1200);
            setTimeout(triggerPlay, 2500);
            setTimeout(triggerPlay, 4500);
        }
    })();

    if (!IS_TOP) {
        setInterval(function () {
            const arr = window.__huangguo_captured;
            if (!arr) return;
            for (let i = 0; i < arr.length; i++) {
                const r = arr[i];
                if (!r._sent) {
                    try {
                        window.top.postMessage({ __huangguo_m3u8_capture__: r }, '*');
                        r._sent = true;
                    } catch (e) {}
                }
            }
        }, 1000);
        return;
    }

    // ==================== 顶层 UI ====================
    const CONFIG = {
        IFRAME_CONCURRENCY: 3,
        IFRAME_TIMEOUT_MS: 6000,
        IFRAME_GRACE_MS: 400,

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
        return /\.m3u8(?:[?#]|$)/i.test(s)
            || /[?&](?:type|format)=m3u8/i.test(s)
            || /\/m3u8(?:\/|\?|$)/i.test(s)
            || /^https?:\/\/ys8y\.qxeylvrkf\.cc(?:\/|$)/i.test(s)
            || /^https?:\/\/yd-lphu-hls\.tjyyjk\.cn(?:\/|$)/i.test(s);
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
    function getCdnAuth() {
        try {
            const script = document.getElementById('videoInitialData');
            if (script) {
                const data = JSON.parse(script.textContent);
                if (data.cdnAuthKey && data.cdnAuthValue) return { key: data.cdnAuthKey, value: data.cdnAuthValue };
            }
        } catch (e) {}
        return null;
    }
    function detectQuality(url, index) {
        if (!url) return '';
        const m1 = url.match(/(\d{3,4})[pP](?:\.m3u8|\?|\/|$)/);
        if (m1) return m1[1] + 'p';
        const m2 = url.match(/[_\-/](1080|720|540|480|360)(?:[_\-/.]|$)/);
        if (m2) return m2[1] + 'p';
        return index > 0 ? ('v' + (index + 1)) : '';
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
            console.log(`[黄果] [${String(level || 'INFO').padEnd(5)}] ${msg}`);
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
            try { GM_setValue('huangguo_debug', !!on); } catch (e) {}
            this.add('INFO', `Debug 模式已 ${on ? '开启' : '关闭'}`);
            scheduleLogRender();
        },
        setAutoScroll(on) {
            this.autoScroll = !!on;
            try { GM_setValue('huangguo_autoscroll', !!on); } catch (e) {}
        },
        _scheduleSave() {
            if (this._saveTimer) return;
            this._saveTimer = setTimeout(() => { this._saveTimer = null; this.save(); }, 1500);
        },
        save() {
            try { GM_setValue('huangguo_logs', JSON.stringify(this.entries.slice(-CONFIG.LOG_MAX_PERSIST))); } catch (e) {}
        },
        load() {
            try {
                const arr = JSON.parse(GM_getValue('huangguo_logs', '[]'));
                if (Array.isArray(arr)) this.entries = arr.filter(e => e && e.ts && typeof e.msg === 'string');
            } catch (e) { this.entries = []; }
            try { this.debugEnabled = !!GM_getValue('huangguo_debug', false); } catch (e) {}
            try { this.autoScroll = GM_getValue('huangguo_autoscroll', true) !== false; } catch (e) {}
        },
        clear() {
            this.entries = [];
            try { GM_setValue('huangguo_logs', '[]'); } catch (e) {}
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

    function recordCapture(rec) {
        if (!rec || !rec.url) return;
        const ep = rec.ep || 1;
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
            window.dispatchEvent(new CustomEvent('huangguo:m3u8', { detail: { ep, url: rec.url } }));
        } catch (e) {}
    }

    window.addEventListener('huangguo:hook', e => recordCapture(e.detail));
    window.addEventListener('message', e => {
        const d = e.data;
        if (!d || !d.__huangguo_m3u8_capture__) return;
        recordCapture(d.__huangguo_m3u8_capture__);
    });
    setTimeout(() => {
        if (window.__huangguo_captured) window.__huangguo_captured.forEach(recordCapture);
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
        const auth = getCdnAuth();
        if (auth) lines.push(`x-cdn-auth   : ${auth.key} = ${auth.value}`);
        lines.push(`--- Hook 状态 ---`);
        lines.push(`XHR  : ✅   fetch : ✅   video.src : ✅`);
        if (capturedByEp.size) {
            lines.push(`--- 已捕获 ---`);
            Array.from(capturedByEp.keys()).sort((a, b) => a - b).forEach(ep => {
                lines.push(`  第${pad(ep)}集: ${capturedByEp.get(ep).length} 个`);
            });
        }
        box.textContent = lines.join('\n');
    }
    function startStatusTimer() { if (!_statusTimer) _statusTimer = setInterval(renderStatusBox, 500); }

    // ==================== 页面解析 ====================
    function parseTotalEpisodes(epStr) {
        if (!epStr) return 0;
        const m = String(epStr).match(/(\d+)\s*集/);
        return m ? parseInt(m[1], 10) : 0;
    }
    function getEpFromUrl() {
        const urlMatch = location.pathname.match(/\/ep-(\d+)\//);
        if (urlMatch) return parseInt(urlMatch[1], 10);
        try {
            const q = new URLSearchParams(location.search);
            const v = q.get('ep') || q.get('from');
            if (v && /^\d+$/.test(v)) return parseInt(v, 10);
        } catch (e) {}
        return 1;
    }
    function getMetaFromPage() {
        // ① 老结构：#videoInitialData
        const script = document.getElementById('videoInitialData');
        if (script) {
            try {
                const data = JSON.parse(script.textContent);
                let total = parseTotalEpisodes(data.episode);
                if (!total) total = Object.keys(data.trackingEpisodes || {}).length;
                if (!total) {
                    const eps = document.querySelectorAll('.hg-play__ep-item[data-ep-id]');
                    if (eps.length) total = eps.length;
                }
                if (!total) total = 1;

                let name = data.title || data.name || '';
                if (!name) name = document.querySelector('h1')?.textContent?.trim() || '';
                if (!name) name = document.title.replace(/\s*[-|]\s*黄果短剧.*$/, '').trim();

                const currentEp = getEpFromUrl();
                return { id: data.id, total, currentEp, name };
            } catch (e) {}
        }

        // ② 新 SPA 结构：ld+json 兜底
        try {
            const scripts = document.querySelectorAll('script[type="application/ld+json"]');
            for (const s of scripts) {
                try {
                    const json = JSON.parse(s.textContent || '{}');
                    const graph = json['@graph'] || (Array.isArray(json) ? json : [json]);
                    let tv = null, page = null;
                    for (const node of graph) {
                        if (!node || !node['@type']) continue;
                        if (node['@type'] === 'TVSeries') tv = node;
                        if (node['@type'] === 'WebPage') page = node;
                    }
                    if (!tv) continue;

                    const idm = location.pathname.match(/\/video\/(\d+)/);
                    if (!idm) continue;
                    const id = idm[1];

                    let total = parseInt(tv.numberOfEpisodes, 10) || 0;
                    if (!total) {
                        const eps = document.querySelectorAll('[data-ep-id]');
                        if (eps.length) total = eps.length;
                    }
                    if (!total) total = 1;

                    let name = tv.name || (page && page.name) || '';
                    if (!name) name = document.querySelector('h1')?.textContent?.trim() || '';
                    if (!name) name = document.title.replace(/\s*[-|]\s*黄果短剧.*$/, '').trim();

                    const currentEp = getEpFromUrl();
                    return { id, total, currentEp, name };
                } catch (e) {}
            }
        } catch (e) {}

        // ③ 最后兜底：从 DOM 里找剧集列表
        try {
            const idm = location.pathname.match(/\/video\/(\d+)/);
            if (idm) {
                const eps = document.querySelectorAll('[data-ep-id], .hg-play__ep-item, .hg-web-play__ep');
                const total = eps.length || 1;
                let name = document.querySelector('h1')?.textContent?.trim() || document.title;
                name = name.replace(/\s*[-|]\s*黄果短剧.*$/, '').trim();
                return { id: idm[1], total, currentEp: getEpFromUrl(), name };
            }
        } catch (e) {}

        return null;
    }

    // ==================== 存储 ====================
    let _lastResultsCache = [];
    let _saveTimer = null;
    function getCachedResults() { return _lastResultsCache; }
    function persistResults(results, immediate) {
        _lastResultsCache = results || [];
        if (immediate) {
            if (_saveTimer) { clearTimeout(_saveTimer); _saveTimer = null; }
            try { GM_setValue('huangguo_current', JSON.stringify(_lastResultsCache)); } catch (e) {}
            return;
        }
        if (_saveTimer) return;
        _saveTimer = setTimeout(() => {
            _saveTimer = null;
            try { GM_setValue('huangguo_current', JSON.stringify(_lastResultsCache)); } catch (e) {}
        }, 800);
    }

    // ==================== 结果适配 ====================
    function adaptToPanelResults(rawResults, meta) {
        return rawResults.map(r => {
            const pageUrl = location.origin + '/video/' + meta.id + '/' + (r.ep === 1 ? '' : 'ep-' + r.ep + '/');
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
        const auth = getCdnAuth();
        const items = [
            { label: '📋 复制 m3u8 地址', onClick: () => copyToClipboard(url).then(() => setStatus('✅ 已复制 m3u8 地址')) },
            { label: '📋 复制文件名', onClick: () => copyToClipboard(name + '.ts').then(() => setStatus('✅ 已复制文件名')) },
            { label: '📋 复制 Fluent-M3U8 条目（3 字段）', onClick: () => copyToClipboard(buildM3u8Line(name, url, referer)).then(() => setStatus('✅ 已复制 Fluent-M3U8')) },
        ];
        if (auth) {
            items.push({ label: `🔑 复制 x-cdn-auth 头`, onClick: () => copyToClipboard(`${auth.key}: ${auth.value}`).then(() => setStatus('✅ 已复制 x-cdn-auth')) });
        }
        items.push(
            { label: '📋 复制 yt-dlp 命令（备用）', onClick: () => copyToClipboard(buildYtDlpCommand(url, name, referer)).then(() => setStatus('✅ 已复制 yt-dlp 命令')) },
            { label: '🌐 在新标签页打开', onClick: () => { window.open(url, '_blank'); } }
        );
        return items;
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
                <b style="color:#fff;font-size:13px;">⚡ 黄果短剧 · Fluent-M3U8 三字段 v20.5</b>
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
                <span id="duanju-start-hint" style="color:#71717a;font-size:11px;flex-basis:100%;">就绪 · 并发=${CONFIG.IFRAME_CONCURRENCY} · 单集超时=${CONFIG.IFRAME_TIMEOUT_MS / 1000}s</span>
            </div>
            <div style="margin-bottom:10px;display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
                <label style="color:#a1a1aa;font-size:11px;display:flex;align-items:center;gap:4px;flex:1;min-width:280px;">保存目录:
                    <input id="duanju-savedir" type="text" value="${CONFIG.SAVE_DIR}" style="flex:1;background:#27272a;border:1px solid #3f3f46;color:#e4e4e7;border-radius:4px;padding:4px 8px;font:inherit;">
                </label>
                <span style="color:#71717a;font-size:11px;">字段: <b style="color:#22d3ee;">name|url|完整请求</b></span>
            </div>
            <div id="duanju-auth-info" style="margin-bottom:10px;padding:6px 10px;background:#14532d;border:1px solid #166534;border-radius:5px;color:#4ade80;font-size:11px;line-height:1.5;"></div>
            <div style="display:flex;gap:6px;flex-wrap:wrap;margin-bottom:10px;align-items:center;">
                <button id="duanju-copy-m3u8" style="padding:6px 16px;cursor:pointer;background:#0891b2;color:#fff;border:none;border-radius:5px;font-weight:bold;font-size:12px;">📋 复制 Fluent-M3U8</button>
                <button id="duanju-copy-auth" style="padding:6px 14px;cursor:pointer;background:#ca8a04;color:#fff;border:none;border-radius:5px;font-weight:bold;font-size:12px;">🔑 复制 x-cdn-auth</button>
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
            setTimeout(() => { try { crawlCurrentPageOnly(); } catch (e) { setStatus('❌ ' + e.message); } }, 0);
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
        panel.querySelector('#duanju-copy-auth').onclick = () => {
            const auth = getCdnAuth();
            if (!auth) { alert('页面中没有 cdnAuthKey/cdnAuthValue'); return; }
            copyToClipboard(`${auth.key}: ${auth.value}`).then(() => {
                setStatus(`✅ 已复制: ${auth.key}: ${auth.value}`);
                CrawlLog.ok(`x-cdn-auth = ${auth.key}: ${auth.value}`);
            });
        };
        panel.querySelector('#duanju-preview').onclick = () => {
            const box = panel.querySelector('#duanju-preview-box');
            if (box.style.display === 'block') { box.style.display = 'none'; return; }
            const results = getCachedResults();
            const m3u8Name = buildTxtFilename(results, CONFIG.M3U8_OUTPUT_SUFFIX);
            const content = buildM3u8TxtContent(generateM3u8Entries(results));
            const auth = getCdnAuth();
            const authNote = auth ? `[第 3 字段] ${auth.key} = ${auth.value}\n` : '';
            box.textContent = `[保存目录] ${CONFIG.SAVE_DIR}\n[格式] Fluent-M3U8 3 字段：name|url|完整请求\n${authNote}━━━ ${m3u8Name} ━━━\n\n` + (content || '(空)');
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
            const fname = `huangguo_log_${d.getFullYear()}${p(d.getMonth() + 1)}${p(d.getDate())}_${p(d.getHours())}${p(d.getMinutes())}${p(d.getSeconds())}.txt`;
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
        const auth = getCdnAuth();
        if (auth) {
            const val = CONFIG.EMBED_CDN_AUTH ? auth.value : '(未启用)';
            el.style.background = CONFIG.EMBED_CDN_AUTH ? '#14532d' : '#422006';
            el.style.borderColor = CONFIG.EMBED_CDN_AUTH ? '#166534' : '#854d0e';
            el.style.color = CONFIG.EMBED_CDN_AUTH ? '#4ade80' : '#fbbf24';
            el.innerHTML = `✅ 3 字段模式已启用 · 第 3 字段 <b>${escapeHtml(auth.key)}</b> = <code>${escapeHtml(val)}</code>`;
        } else {
            el.style.background = '#422006'; el.style.borderColor = '#854d0e'; el.style.color = '#fbbf24';
            el.innerHTML = `⚠️ 页面未发现 cdnAuthKey/cdnAuthValue，第 3 字段将为空`;
        }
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
            if (hint) hint.textContent = '正在并发加载 iframe 并 Hook m3u8…';
        } else {
            btn.disabled = false; btn.textContent = '🚀 并发深度爬取'; btn.style.background = '#2563eb';
            if (cur) { cur.disabled = false; cur.style.opacity = '1'; }
            if (stp) stp.style.display = 'none';
            if (hint) hint.textContent = `就绪 · 并发=${CONFIG.IFRAME_CONCURRENCY} · 单集超时=${CONFIG.IFRAME_TIMEOUT_MS / 1000}s`;
            hideProgress();
        }
    }

    // ==================== 条目 / 文件名 / 内容 ====================
    function deriveDramaTitle(results) {
        const titles = results.map(r => (r.baseTitle || '').trim()).filter(Boolean);
        if (!titles.length) return '黄果短剧';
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
    function generateM3u8Entries(results) {
        const entries = [];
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
                } else if (hasRange) {
                    ep = start + i;
                }
                const original = ep > 0 ? `第${pad(ep)}集${qSuffix}` : '';
                const entry = { url: urls[i], seq: ep > 0 ? ep : (i + 1), original, baseTitle, referer: pageReferer, name: '' };
                entry.name = composeName(entry);
                entries.push(entry);
            }
        }
        return entries;
    }

    // ==================== Fluent-M3U8 三字段 ====================
    function getCdnAuthFieldValue() {
        if (!CONFIG.EMBED_CDN_AUTH) return '';
        const auth = getCdnAuth();
        if (!auth) return '';
        if (String(auth.key).toLowerCase() === 'x-cdn-auth') return sanitizeField(auth.value);
        return sanitizeField(`${auth.key}: ${auth.value}`);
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
        const auth = getCdnAuth();
        if (auth && CONFIG.EMBED_CDN_AUTH) parts.push(`--add-header "${auth.key}: ${escapeCmdArg(auth.value)}"`);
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
        const m3u8Filename = results.length ? buildTxtFilename(results, CONFIG.M3U8_OUTPUT_SUFFIX) : '—';

        let html = '';
        results.forEach((r, i) => {
            html += `<div style="margin-bottom:12px;padding-bottom:10px;border-bottom:1px solid #27272a;">`;
            const urls = (r.videos || []).filter(isM3u8Url);
            const names = urls.map(u => nameMap.get(u)?.name || '').filter(Boolean);
            const displayName = names[0] || r.title;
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
            } else {
                html += `<div style="color:#f87171;margin-left:6px;font-size:11px;">❌ ${escapeHtml(r._error || '未捕获 m3u8')}</div>`;
            }
            html += `</div>`;
        });
        list.innerHTML = html;

        const m3u8Count = results.reduce((s, r) => s + (r.videos || []).filter(isM3u8Url).length, 0);
        const doneEps = results.filter(r => (r.videos || []).some(isM3u8Url)).length;
        const failEps = results.filter(r => !(r.videos || []).some(isM3u8Url)).length;
        const m3u8Entries = generateM3u8Entries(results);
        summary.innerHTML = `
            <span style="color:#4ade80;">✓ ${doneEps}</span> /
            <span style="color:#f87171;">✗ ${failEps}</span> · 共 ${results.length} 集 ·
            <span style="color:#22d3ee;">${m3u8Count}</span> 条<br>
            <span style="color:#e4e4e7;">📄 文件名: </span><span style="color:#22d3ee;">${escapeHtml(m3u8Filename)}</span>
            <span style="color:#71717a;">(${m3u8Entries.length} 行 · 3 字段)</span>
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

    // ★ 从同源 iframe 的浏览器资源记录里直接读播放器拉到的 m3u8 完整地址。
    // 站点把取址藏在加密接口里，真正的 .m3u8 是播放器随后发的资源请求；
    // 而脚本只注入在顶层文档，动态创建的 iframe 里没有 hook，
    // 原来只等 iframe 内部 postMessage 的 `huangguo:m3u8`，必然每集都超时。
    // performance.getEntriesByType('resource') 对跨域资源的 name（完整 URL）可见，
    // 且顶层可同源读子 iframe 的 performance，不需要 iframe 里再装一遍脚本。
    function readPerfM3u8(iframe) {
        try {
            const w = iframe && iframe.contentWindow;
            if (!w || !w.performance || typeof w.performance.getEntriesByType !== 'function') return [];
            return w.performance.getEntriesByType('resource')
                .map(e => e && e.name)
                .filter(u => typeof u === 'string' && isM3u8Url(u));
        } catch (e) { return []; }
    }

    // ==================== 单集 iframe 加载（增强 URL 变体） ====================
    async function loadEpisodeViaIframe(ep, baseUrl) {
        if (state.shouldStop) return;
        if (capturedByEp.has(ep) && capturedByEp.get(ep).length > 0) {
            CrawlLog.info(`第${pad(ep)}集 ✅ 已捕获，跳过`);
            return;
        }

        const baseNoSlash = baseUrl.replace(/\/$/, '');
        const candidates = [];
        if (ep === 1) candidates.push(baseUrl);
        candidates.push(baseUrl + 'ep-' + ep + '/');
        if (ep > 1) {
            candidates.push(baseNoSlash + '/?ep=' + ep);
            candidates.push(baseNoSlash + '/?__view=mobile&ep=' + ep);
            candidates.push(baseNoSlash + '/?from=' + ep);
        }
        // 去重
        const uniq = [];
        candidates.forEach(u => { if (uniq.indexOf(u) < 0) uniq.push(u); });

        for (let idx = 0; idx < uniq.length; idx++) {
            if (state.shouldStop) return;
            if (capturedByEp.has(ep) && capturedByEp.get(ep).length > 0) {
                if (idx > 0) CrawlLog.ok(`第${pad(ep)}集 ✅ 通过 URL 变体捕获`);
                return;
            }
            const epUrl = uniq[idx];
            CrawlLog.info(`📺 第${pad(ep)}集 加载中… (尝试 ${idx + 1}/${uniq.length}) ${epUrl}`);

            const iframe = document.createElement('iframe');
            iframe.style.cssText = 'position:fixed;left:0;top:0;width:2px;height:2px;opacity:0.01;pointer-events:none;border:0;z-index:-1;';
            iframe.setAttribute('allow', 'autoplay; encrypted-media');

            let listener = null;
            let resolveCapture = null;
            let perfTimer = null;
            const capturePromise = new Promise(resolve => {
                resolveCapture = resolve;
                listener = (e) => {
                    if (e.detail && e.detail.ep === ep) resolve('captured');
                };
                window.addEventListener('huangguo:m3u8', listener);
                if (capturedByEp.has(ep) && capturedByEp.get(ep).length > 0) resolve('captured');
            });

            // 资源记录兜底轮询：不看 iframe 里有没有脚本，只要播放器把 m3u8 拉出来就能拿到
            const pollPerf = () => {
                if (state.shouldStop) return;
                const got = capturedByEp.has(ep) && capturedByEp.get(ep).length > 0;
                if (!got) {
                    const urls = readPerfM3u8(iframe);
                    if (urls.length) {
                        urls.forEach(u => recordCapture({ url: u, ep, source: 'performance' }));
                        CrawlLog.debug(`第${pad(ep)}集 从 iframe 资源记录补获 ${urls.length} 条 m3u8`);
                    }
                }
                if (capturedByEp.has(ep) && capturedByEp.get(ep).length > 0) {
                    if (resolveCapture) resolveCapture('captured');
                    return;
                }
                perfTimer = setTimeout(pollPerf, 250);
            };

            iframe.src = epUrl;
            document.body.appendChild(iframe);
            perfTimer = setTimeout(pollPerf, 200);

            try {
                const result = await Promise.race([
                    capturePromise,
                    sleep(CONFIG.IFRAME_TIMEOUT_MS).then(() => 'timeout')
                ]);
                if (result === 'timeout') {
                    await sleep(CONFIG.IFRAME_GRACE_MS);
                    // 超时后的宽限期内仍可能刚把流拉出来，再扫一次资源记录
                    pollPerf();
                }
                const ok = capturedByEp.has(ep) && capturedByEp.get(ep).length > 0;
                if (ok) {
                    CrawlLog.ok(`第${pad(ep)}集 ✅ 捕获`);
                    if (listener) window.removeEventListener('huangguo:m3u8', listener);
                    if (perfTimer) { clearTimeout(perfTimer); perfTimer = null; }
                    try { iframe.remove(); } catch (e) {}
                    return;
                }
            } finally {
                if (listener) window.removeEventListener('huangguo:m3u8', listener);
                if (perfTimer) { clearTimeout(perfTimer); perfTimer = null; }
                try { iframe.remove(); } catch (e) {}
            }
        }
        CrawlLog.warn(`第${pad(ep)}集 ⚠️ 所有 URL 变体均未捕获（手动播放后重试）`);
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
            CrawlLog.error('无法从页面解析剧集信息（#videoInitialData 与 ld+json 均失败）');
            setStatus('❌ 无法获取剧集信息');
            return;
        }

        CrawlLog.info('══════════════════════════════════════');
        CrawlLog.info(`🚀 并发深度爬取 | ${meta.name} | 总集数=${meta.total}`);
        CrawlLog.info(`并发=${CONFIG.IFRAME_CONCURRENCY} · 单集超时=${CONFIG.IFRAME_TIMEOUT_MS / 1000}s`);
        CrawlLog.info(`输出：Fluent-M3U8 3 字段（name|url|完整请求）`);

        const auth = getCdnAuth();
        if (auth) CrawlLog.info(`x-cdn-auth = ${auth.key}: ${auth.value}`);

        isRunning = true;
        state.shouldStop = false;
        setStartButtonState(true);
        setProgress(0, meta.total);

        if (window.__huangguo_captured) window.__huangguo_captured.forEach(recordCapture);

        const baseUrl = location.origin + '/video/' + meta.id + '/';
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
                await loadEpisodeViaIframe(ep, baseUrl);
                doneCount++;
                setProgress(doneCount, meta.total);
                setStatus(`⚡ ${doneCount}/${meta.total} · 第${pad(ep)}集完成`);
            });
        }

        await runPool(tasks, CONFIG.IFRAME_CONCURRENCY);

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
        CrawlLog.info('══════════════════════════════════════');

        setStatus(`✅ 完成 · ${validCount}/${results.length} 集 · 用时 ${elapsed}s`);
        isRunning = false;
        setStartButtonState(false);
        state.shouldStop = false;
    }

    function crawlCurrentPageOnly() {
        if (_crawlCurrentBusy) return;
        _crawlCurrentBusy = true;
        setTimeout(() => { _crawlCurrentBusy = false; }, 500);

        ensurePanel();
        const meta = getMetaFromPage();
        if (!meta) { alert('无法获取剧集信息'); return; }
        const ep = meta.currentEp;

        const urls = (capturedByEp.get(ep) || []).filter(isM3u8Url);
        if (!urls.length) {
            CrawlLog.warn(`当前页 第${ep}集 尚未捕获 m3u8，请先播放视频`);
            setStatus(`⚠️ 请先播放视频，Hook 会自动捕获`);
            return;
        }
        const rawResults = [{ ep, url: urls[0], urls, error: null }];
        const panelResults = adaptToPanelResults(rawResults, meta);
        renderResults(panelResults);
        persistResults(panelResults, true);
        CrawlLog.ok(`抓取当前页 · 第${ep}集 · ${urls.length} 个 m3u8`);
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

        CrawlLog.info(`面板已就绪 | ${location.host}${location.pathname}`);
        setStatus('就绪，等待页面加载...');

        let tries = 0;
        const timer = setInterval(() => {
            tries++;
            const meta = getMetaFromPage();
            if (meta) {
                clearInterval(timer);
                refreshAuthInfo();
                CrawlLog.info(`SPA 就绪 | ${meta.name} | ${meta.total} 集`);
                setStatus(`就绪 · ${meta.name} · 共 ${meta.total} 集`);
                const hint = document.getElementById('duanju-start-hint');
                if (hint) hint.textContent = `就绪 · 并发=${CONFIG.IFRAME_CONCURRENCY} · 单集超时=${CONFIG.IFRAME_TIMEOUT_MS / 1000}s`;
            } else if (tries > 60) {
                clearInterval(timer);
                CrawlLog.warn('页面 meta 加载超时');
                setStatus('⚠️ 页面 meta 加载超时');
            }
        }, 100);
    }

    GM_registerMenuCommand('🎬 抓取当前页视频', () => { ensurePanel(); try { crawlCurrentPageOnly(); } catch (e) { alert('失败: ' + e.message); } });
    GM_registerMenuCommand('🚀 并发深度爬取', () => { ensurePanel(); startCrawl(); });
    GM_registerMenuCommand('🔑 复制 x-cdn-auth', () => {
        const auth = getCdnAuth();
        if (!auth) { alert('页面中没有 cdnAuthKey/cdnAuthValue'); return; }
        copyToClipboard(`${auth.key}: ${auth.value}`).then(() => alert(`已复制: ${auth.key}: ${auth.value}`));
    });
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

    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', init);
    else init();

})();