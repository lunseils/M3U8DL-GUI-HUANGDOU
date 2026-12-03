// ==UserScript==
// @name         橙果短剧爬取器（Pro v21.2 - Fluent 3 字段 + payload 精确 + 每集单条）
// @namespace    http://tampermonkey.net/
// @version      21.2
// @description  橙果短剧：__NUXT_DATA__ 精确提取 m3u8（含主页面当前集）+ Hook 兜底 + iframe 并发 + Fluent-M3U8 三字段 + 每集单条
// @author       You
// @match        https://chengguodj.com/play/*
// @match        https://*.chengguodj.com/play/*
// @match        https://*.vraufytk.cc/play/*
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
    function getSlugFromPath() {
        const m = location.pathname.match(/\/play\/([^\/]+)/);
        return m ? m[1] : '';
    }
    function getEpFromPath() {
        const m = location.pathname.match(/\/play\/[^\/]+\/(\d+)/);
        return m ? parseInt(m[1], 10) : 1;
    }

    // ==================== 全局 m3u8 Hook（所有 frame） ====================
    (function installHook() {
        const HOOK_FLAG = '__chengguo_hook_v21_2__';
        if (window[HOOK_FLAG]) return;
        window[HOOK_FLAG] = true;

        function isM3u8Url(url) {
            if (!url) return false;
            const s = String(url);
            return /\.m3u8(?:[?#]|$)/i.test(s) || /[?&](?:type|format)=m3u8/i.test(s) || /\/m3u8(?:\/|\?|$)/i.test(s);
        }
        function emit(url, source) {
            try {
                if (!isM3u8Url(url)) return;
                const u = String(url);
                window.__chengguo_captured = window.__chengguo_captured || [];
                if (window.__chengguo_captured.some(r => r.url === u)) return;
                const rec = { url: u, ts: Date.now(), ep: getEpFromPath(), source: source || 'unknown', _sent: false };
                window.__chengguo_captured.push(rec);
                if (!IS_TOP) {
                    try {
                        window.top.postMessage({ __chengguo_m3u8_capture__: rec }, '*');
                        rec._sent = true;
                    } catch (e) {}
                    return;
                }
                try {
                    window.dispatchEvent(new CustomEvent('chengguo:hook', { detail: rec }));
                } catch (e) {}
            } catch (e) {}
        }

        try {
            const XHR = window.XMLHttpRequest;
            if (XHR && XHR.prototype) {
                const origOpen = XHR.prototype.open;
                XHR.prototype.open = function (method, url) {
                    try { this.__cg_req_url = String(url || ''); } catch (e) {}
                    return origOpen.apply(this, arguments);
                };
                const origSend = XHR.prototype.send;
                XHR.prototype.send = function () {
                    try {
                        this.addEventListener('loadend', function () {
                            try {
                                const ct = (this.getResponseHeader && this.getResponseHeader('Content-Type') || '').toLowerCase();
                                const u = this.__cg_req_url || '';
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
    })();

    if (!IS_TOP) {
        setInterval(function () {
            const arr = window.__chengguo_captured;
            if (!arr) return;
            for (let i = 0; i < arr.length; i++) {
                const r = arr[i];
                if (!r._sent) {
                    try {
                        window.top.postMessage({ __chengguo_m3u8_capture__: r }, '*');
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
        IFRAME_TIMEOUT_MS: 8000,
        IFRAME_GRACE_MS: 500,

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
        return /\.m3u8(?:[?#]|$)/i.test(s) || /[?&](?:type|format)=m3u8/i.test(s) || /\/m3u8(?:\/|\?|$)/i.test(s);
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
    function getCdnAuth() { return null; }
    function detectQuality(url, index) {
        if (!url) return '';
        const m1 = url.match(/(\d{3,4})[pP](?:\.m3u8|\?|\/|$)/);
        if (m1) return m1[1] + 'p';
        const m2 = url.match(/[_\-/](1080|720|540|480|360)(?:[_\-/.]|$)/);
        if (m2) return m2[1] + 'p';
        return index > 0 ? ('v' + (index + 1)) : '';
    }

    // ==================== 从 __NUXT_DATA__ payload 精确提取 m3u8 ====================
    // 橙果是 Nuxt SSR，payload 里 media.source_url 就是当前集的唯一 m3u8
    // payload 会把 / 转义成 \/ 或 \u002F，需要还原
    function extractM3u8FromPayloadText(text) {
        if (!text) return null;
        const decoded = String(text)
            .replace(/\\u002F/g, '/')
            .replace(/\\u002f/g, '/')
            .replace(/\\\//g, '/');
        const m = decoded.match(/https?:\/\/[^"\\\s]*?\.m3u8(?:\?[^"\\\s]*)?/i);
        if (!m) return null;
        return m[0].replace(/[,}\]]+$/, '');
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
            console.log(`[橙果] [${String(level || 'INFO').padEnd(5)}] ${msg}`);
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
            try { GM_setValue('chengguo_debug', !!on); } catch (e) {}
            this.add('INFO', `Debug 模式已 ${on ? '开启' : '关闭'}`);
            scheduleLogRender();
        },
        setAutoScroll(on) {
            this.autoScroll = !!on;
            try { GM_setValue('chengguo_autoscroll', !!on); } catch (e) {}
        },
        _scheduleSave() {
            if (this._saveTimer) return;
            this._saveTimer = setTimeout(() => { this._saveTimer = null; this.save(); }, 1500);
        },
        save() {
            try { GM_setValue('chengguo_logs', JSON.stringify(this.entries.slice(-CONFIG.LOG_MAX_PERSIST))); } catch (e) {}
        },
        load() {
            try {
                const arr = JSON.parse(GM_getValue('chengguo_logs', '[]'));
                if (Array.isArray(arr)) this.entries = arr.filter(e => e && e.ts && typeof e.msg === 'string');
            } catch (e) { this.entries = []; }
            try { this.debugEnabled = !!GM_getValue('chengguo_debug', false); } catch (e) {}
            try { this.autoScroll = GM_getValue('chengguo_autoscroll', true) !== false; } catch (e) {}
        },
        clear() {
            this.entries = [];
            try { GM_setValue('chengguo_logs', '[]'); } catch (e) {}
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
    const preciseEps = new Set(); // 已通过 payload 精确捕获的 ep，Hook 不再写入

    function recordCapture(rec) {
        if (!rec || !rec.url) return;
        const ep = rec.ep || 1;
        // 精确捕获过的 ep，忽略 Hook 结果，避免跨集污染
        if (preciseEps.has(ep)) {
            CrawlLog.debug(`第${pad(ep)}集 已有精确 URL，忽略 Hook: ${String(rec.url).slice(0, 60)}…`);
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
            window.dispatchEvent(new CustomEvent('chengguo:m3u8', { detail: { ep, url: rec.url } }));
        } catch (e) {}
    }

    // ★ 从指定 document 的 __NUXT_DATA__ 提取当前集精确 m3u8，覆盖 Hook 预加载污染
    //   - 主页面：init / startCrawl / crawlCurrentPageOnly 调用
    //   - iframe：loadEpisodeViaIframe 调用
    function refineEpFromDocument(doc, ep, sourceLabel) {
        if (!doc || !ep) return false;
        try {
            const script = doc.getElementById('__NUXT_DATA__');
            if (!script) return false;
            const url = extractM3u8FromPayloadText(script.textContent);
            if (!url) return false;
            const had = capturedByEp.has(ep) && capturedByEp.get(ep).length > 0;
            preciseEps.add(ep);
            capturedByEp.set(ep, [url]);
            _loggedEp.add(ep);
            const label = sourceLabel || '__NUXT_DATA__';
            if (had) {
                CrawlLog.ok(`第${pad(ep)}集 ★ 精确捕获覆盖 Hook 结果（${label}）`);
            } else {
                CrawlLog.ok(`🎯 第${pad(ep)}集 精确捕获（${label}）`);
            }
            try {
                window.dispatchEvent(new CustomEvent('chengguo:m3u8', { detail: { ep, url } }));
            } catch (e) {}
            return true;
        } catch (e) {
            return false;
        }
    }

    window.addEventListener('chengguo:hook', e => recordCapture(e.detail));
    window.addEventListener('message', e => {
        const d = e.data;
        if (!d || !d.__chengguo_m3u8_capture__) return;
        recordCapture(d.__chengguo_m3u8_capture__);
    });
    setTimeout(() => {
        if (window.__chengguo_captured) window.__chengguo_captured.forEach(recordCapture);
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
        if (meta) lines.push(`  slug=${meta.id} | total=${meta.total} | ep=${meta.currentEp}`);
        lines.push(`捕获集数     : ${capturedByEp.size}`);
        lines.push(`精确捕获集数 : ${preciseEps.size}`);
        lines.push(`--- Hook 状态 ---`);
        lines.push(`XHR  : ✅   fetch : ✅   video.src : ✅`);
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
    function getMetaFromPage() {
        const slug = getSlugFromPath();
        if (!slug) return null;

        const currentEp = getEpFromPath();
        let total = 0;
        let name = '';

        try {
            const bodyText = document.body ? document.body.innerText : '';
            const m = bodyText.match(/选集\s*第\d+\/共(\d+)集/);
            if (m) total = parseInt(m[1], 10);
        } catch (e) {}

        try {
            const m = document.title.match(/^(.+?)\s*第\d+集/);
            if (m) name = m[1].trim();
        } catch (e) {}

        if (!name) {
            try {
                const og = document.querySelector('meta[property="og:title"]');
                if (og) {
                    const m = (og.getAttribute('content') || '').match(/^(.+?)\s*第\d+集/);
                    if (m) name = m[1].trim();
                }
            } catch (e) {}
        }
        if (!name) {
            try {
                const h1 = document.querySelector('h1');
                if (h1) name = h1.textContent.trim();
            } catch (e) {}
        }

        if (!total) total = currentEp;

        return { id: slug, total, currentEp, name };
    }

    // ==================== 存储 ====================
    let _lastResultsCache = [];
    let _saveTimer = null;
    function getCachedResults() { return _lastResultsCache; }
    function persistResults(results, immediate) {
        _lastResultsCache = results || [];
        if (immediate) {
            if (_saveTimer) { clearTimeout(_saveTimer); _saveTimer = null; }
            try { GM_setValue('chengguo_current', JSON.stringify(_lastResultsCache)); } catch (e) {}
            return;
        }
        if (_saveTimer) return;
        _saveTimer = setTimeout(() => {
            _saveTimer = null;
            try { GM_setValue('chengguo_current', JSON.stringify(_lastResultsCache)); } catch (e) {}
        }, 800);
    }

    // ==================== 结果适配 ====================
    function adaptToPanelResults(rawResults, meta) {
        return rawResults.map(r => {
            const pageUrl = location.origin + '/play/' + meta.id + '/' + r.ep;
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
                <b style="color:#fff;font-size:13px;">⚡ 橙果短剧 · Fluent-M3U8 三字段</b>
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
                <span id="duanju-start-hint" style="color:#71717a;font-size:11px;flex-basis:100%;">就绪 · 并发=${CONFIG.IFRAME_CONCURRENCY} · 单集超时=${CONFIG.IFRAME_TIMEOUT_MS / 1000}s · payload 精确 + 每集单条</span>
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
        panel.querySelector('#duanju-preview').onclick = () => {
            const box = panel.querySelector('#duanju-preview-box');
            if (box.style.display === 'block') { box.style.display = 'none'; return; }
            const results = getCachedResults();
            const m3u8Name = buildTxtFilename(results, CONFIG.M3U8_OUTPUT_SUFFIX);
            const content = buildM3u8TxtContent(generateM3u8Entries(results));
            box.textContent = `[保存目录] ${CONFIG.SAVE_DIR}\n[格式] Fluent-M3U8 3 字段：name|url|完整请求\n[第6字段] 本网站无 x-cdn-auth，留空\n[去重规则] 每集仅 1 条；跨集重复以第一条为准\n━━━ ${m3u8Name} ━━━\n\n` + (content || '(空)');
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
            const fname = `chengguo_log_${d.getFullYear()}${p(d.getMonth() + 1)}${p(d.getDate())}_${p(d.getHours())}${p(d.getMinutes())}${p(d.getSeconds())}.txt`;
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
        el.innerHTML = `ℹ️ 橙果短剧无 x-cdn-auth 头，第 3 字段留空（保持 3 字段结构）· payload 精确捕获 + 每集仅 1 条`;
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
            if (hint) hint.textContent = '正在并发加载 iframe 并提取 payload m3u8…';
        } else {
            btn.disabled = false; btn.textContent = '🚀 并发深度爬取'; btn.style.background = '#2563eb';
            if (cur) { cur.disabled = false; cur.style.opacity = '1'; }
            if (stp) stp.style.display = 'none';
            if (hint) hint.textContent = `就绪 · 并发=${CONFIG.IFRAME_CONCURRENCY} · 单集超时=${CONFIG.IFRAME_TIMEOUT_MS / 1000}s · payload 精确 + 每集单条`;
            hideProgress();
        }
    }

    // ==================== 条目 / 文件名 / 内容 ====================
    function deriveDramaTitle(results) {
        const titles = results.map(r => (r.baseTitle || '').trim()).filter(Boolean);
        if (!titles.length) return '橙果短剧';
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

    // ★ 橙果每集只有一个 media.source_url，每集只输出第一条
    //   - preciseEps 的集：URL 已由 payload 精确覆盖，必然单条
    //   - 非 precise 集：取第一条（预加载污染场景下，第一条通常是当前集）
    //   - 跨集去重：同一 URL 若已被前面集使用，跳过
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
            if (urls.length > 1) {
                CrawlLog.debug(`第${pad(epNum)}集 有 ${urls.length} 条 URL，只取第一条`);
            }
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
        return parts.join(' ');
    }

    // ==================== 渲染（基于 generateM3u8Entries 的结果，每集仅 1 条） ====================
    function renderResults(results) {
        const list = document.getElementById('duanju-list');
        const summary = document.getElementById('duanju-summary');
        if (!list) return;

        const allEntries = generateM3u8Entries(results);
        const nameMap = new Map();
        allEntries.forEach(e => nameMap.set(e.url, e));

        // ep -> 该集在 entries 里实际收录的 URL 列表（0 或 1 条）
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

    // ==================== 单集 iframe 加载（payload 优先 + Hook 兜底） ====================
    async function loadEpisodeViaIframe(ep, slug) {
        if (state.shouldStop) return;
        if (capturedByEp.has(ep) && capturedByEp.get(ep).length > 0) {
            CrawlLog.info(`第${pad(ep)}集 ✅ 已捕获，跳过`);
            return;
        }
        const epUrl = location.origin + '/play/' + slug + '/' + ep;
        CrawlLog.info(`📺 第${pad(ep)}集 加载中…`);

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

            let doc = null;
            try {
                doc = iframe.contentDocument || (iframe.contentWindow && iframe.contentWindow.document);
            } catch (e) {
                CrawlLog.debug(`第${pad(ep)}集 读取 iframe document 失败: ${e.message}`);
            }

            if (refineEpFromDocument(doc, ep, '__NUXT_DATA__@iframe')) {
                // 精确命中，URL 已被覆盖为单条，无需 Hook 兜底
            } else {
                CrawlLog.debug(`第${pad(ep)}集 payload 未命中，回退 Hook`);
                const capturePromise = new Promise(resolve => {
                    listener = (e) => {
                        if (e.detail && e.detail.ep === ep) resolve('captured');
                    };
                    window.addEventListener('chengguo:m3u8', listener);
                    if (capturedByEp.has(ep) && capturedByEp.get(ep).length > 0) resolve('captured');
                });
                await Promise.race([
                    capturePromise,
                    sleep(2000).then(() => 'timeout')
                ]);
                if (capturedByEp.has(ep) && capturedByEp.get(ep).length > 1) {
                    const n = capturedByEp.get(ep).length;
                    capturedByEp.set(ep, [capturedByEp.get(ep)[0]]);
                    CrawlLog.warn(`第${pad(ep)}集 Hook 捕获 ${n} 条，截断为 1 条`);
                }
                const ok = capturedByEp.has(ep) && capturedByEp.get(ep).length > 0;
                if (ok) CrawlLog.ok(`第${pad(ep)}集 ✅ 捕获（Hook 兜底）`);
                else CrawlLog.warn(`第${pad(ep)}集 ⚠️ 未捕获（手动播放后重试）`);
            }
        } finally {
            if (listener) window.removeEventListener('chengguo:m3u8', listener);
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
            CrawlLog.error('无法从页面解析剧集信息（/play/{slug}/{ep}）');
            setStatus('❌ 无法获取剧集信息');
            return;
        }
        if (meta.total <= 1) {
            CrawlLog.warn('总集数解析为 1，可能页面选集未加载完成，请稍后重试');
        }

        // ★ 主页面当前集精确提取（清掉 Hook 预加载污染）
        refineEpFromDocument(document, meta.currentEp, '__NUXT_DATA__@main');

        // ★ 清理历史 Hook 累积的多条（每集只保留第一条）
        for (const [ep, urls] of capturedByEp) {
            if (urls.length > 1 && !preciseEps.has(ep)) {
                CrawlLog.debug(`第${pad(ep)}集 清理 ${urls.length} 条 → 1 条`);
                capturedByEp.set(ep, [urls[0]]);
            }
        }

        CrawlLog.info('══════════════════════════════════════');
        CrawlLog.info(`🚀 并发深度爬取 | ${meta.name} | slug=${meta.id} | 总集数=${meta.total}`);
        CrawlLog.info(`并发=${CONFIG.IFRAME_CONCURRENCY} · 单集超时=${CONFIG.IFRAME_TIMEOUT_MS / 1000}s`);
        CrawlLog.info(`输出：Fluent-M3U8 3 字段 | 策略：payload 精确 → Hook 兜底 → 每集单条`);

        isRunning = true;
        state.shouldStop = false;
        setStartButtonState(true);
        setProgress(0, meta.total);

        if (window.__chengguo_captured) window.__chengguo_captured.forEach(recordCapture);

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
        CrawlLog.info(`🎯 精确捕获: ${preciseEps.size} 集 · Hook 兜底: ${capturedByEp.size - preciseEps.size} 集`);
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

        // ★ 精确提取当前页（防止 Hook 预加载污染导致"抓取当前页"出现多条）
        refineEpFromDocument(document, ep, '__NUXT_DATA__@main');

        const urls = (capturedByEp.get(ep) || []).filter(isM3u8Url);
        if (!urls.length) {
            CrawlLog.warn(`当前页 第${ep}集 尚未捕获 m3u8，请先播放视频`);
            setStatus(`⚠️ 请先播放视频，Hook 会自动捕获`);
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

        // ★ 主页面当前集 payload 精确提取（覆盖初始 Hook 预加载污染）
        try {
            const curEp = getEpFromPath();
            refineEpFromDocument(document, curEp, '__NUXT_DATA__@main');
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
                CrawlLog.info(`SPA 就绪 | ${meta.name} | slug=${meta.id} | 共 ${meta.total} 集 | 当前第 ${meta.currentEp} 集`);
                setStatus(`就绪 · ${meta.name} · 共 ${meta.total} 集`);
            } else if (tries > 100) {
                clearInterval(timer);
                CrawlLog.warn('页面 meta 加载超时');
                setStatus('⚠️ 页面 meta 加载超时');
            }
        }, 100);
    }

    GM_registerMenuCommand('🎬 抓取当前页视频', () => { ensurePanel(); try { crawlCurrentPageOnly(); } catch (e) { alert('失败: ' + e.message); } });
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

    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', init);
    else init();

})();