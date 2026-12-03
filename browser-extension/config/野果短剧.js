// ==UserScript==
// @name         野果短剧 M3U8 爬取器（SPA 导航版 v18.5 · 自动关闭下载弹窗）
// @namespace    http://tampermonkey.net/
// @version      18.5
// @description  野果短剧：主动探测进入每集 + hook 抓取 m3u8 + 弹窗清理 + 自动关闭“前往下载页”弹窗（禁止跳转） + Debug 模式 + 实时状态
// @author       You
// @match        *://*.agvibdto.cc/*
// @match        *://*.yeguodj.com/*
// @match        *://*.jtzatly.cn/*
// @grant        GM_xmlhttpRequest
// @grant        GM_setValue
// @grant        GM_getValue
// @grant        GM_registerMenuCommand
// @connect      *
// @run-at       document-start
// ==/UserScript==

(function () {
    'use strict';

    const IS_IFRAME = (function () {
        try { return window.top !== window.self; } catch (e) { return true; }
    })();
    if (IS_IFRAME) return;

    // ==================== 配置 ====================
    const CONFIG = {
        EPISODE_WAIT_MS: 10000,
        EPISODE_WAIT_AD_MS: 25000,
        EPISODE_POLL_MS: 30,
        NAV_TIMEOUT_MS: 4000,
        NAV_VERIFY_TIMEOUT_MS: 4000,
        NAV_SETTLE_MS: 120,
        NAV_DRAWER_WAIT_MS: 1600,
        AD_CLEAN_INTERVAL: 300,
        AD_CLEAN_EPISODES: [1],
        POPUP_AD_INTERVAL: 1500,
        POPUP_AD_THROTTLE: 100,
        RENDER_EVERY_N: 3,
        RESTORE_ORIGINAL_EP: true,

        // ★ 新增：自动关闭“前往下载页”弹窗
        AUTO_CLOSE_DOWNLOAD_POPUP: true,   // 是否自动点击“前往下载页”按钮
        DOWNLOAD_POPUP_TEXT: '前往下载页',   // 按钮文本
        DOWNLOAD_POPUP_CLICK_GAP: 1200,     // 同一按钮最小点击间隔
        DOWNLOAD_POPUP_BLOCK_NAV: true,     // 点击时是否禁止打开新网页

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

        LOG_MAX_MEM: 2000,
        LOG_MAX_PERSIST: 500,
    };

    let isRunning = false;
    const state = { shouldStop: false, currentEp: 0, currentCrawlEp: 0 };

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
    function isM3u8Url(url) { return /\.m3u8(?:\?|#|$)/i.test(url || ''); }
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
        return (CONFIG.M3U8_FIELDS || ['name', 'url'])
            .map(k => fieldMap[k] != null ? String(fieldMap[k]) : '')
            .join(CONFIG.M3U8_FIELD_SEP || '#');
    }

    // ==================== 日志系统 ====================
    const LOG_COLORS = {
        INFO:  '#93c5fd',
        OK:    '#4ade80',
        WARN:  '#fbbf24',
        ERROR: '#f87171',
        DEBUG: '#a1a1aa',
    };

    const CrawlLog = {
        entries: [],
        debugEnabled: false,
        autoScroll: true,
        _saveTimer: null,

        _fmt(ts) {
            const d = new Date(ts);
            const p = n => String(n).padStart(2, '0');
            return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())} ` +
                   `${p(d.getHours())}:${p(d.getMinutes())}:${p(d.getSeconds())}`;
        },

        add(level, msg) {
            if (level === 'DEBUG' && !this.debugEnabled) return;

            const entry = { ts: Date.now(), level, msg: String(msg) };
            this.entries.push(entry);
            if (this.entries.length > CONFIG.LOG_MAX_MEM) {
                this.entries.splice(0, this.entries.length - CONFIG.LOG_MAX_MEM);
            }
            const lvl = String(level || 'INFO').padEnd(5);
            console.log(`[野果] [${lvl}] ${msg}`);
            scheduleLogRender();
            this._scheduleSave();
        },
        info(msg)  { this.add('INFO',  msg); },
        ok(msg)    { this.add('OK',    msg); },
        warn(msg)  { this.add('WARN',  msg); },
        error(msg) { this.add('ERROR', msg); },
        debug(msg) { this.add('DEBUG', msg); },

        setDebug(enabled) {
            this.debugEnabled = !!enabled;
            try { GM_setValue('2048ai_debug', !!enabled); } catch (e) {}
            this.add('INFO', `Debug 模式已 ${enabled ? '开启' : '关闭'}`);
            scheduleLogRender();
        },
        setAutoScroll(enabled) {
            this.autoScroll = !!enabled;
            try { GM_setValue('2048ai_autoscroll', !!enabled); } catch (e) {}
        },

        _scheduleSave() {
            if (this._saveTimer) return;
            this._saveTimer = setTimeout(() => {
                this._saveTimer = null;
                this.save();
            }, 1500);
        },
        save() {
            try {
                const tail = this.entries.slice(-CONFIG.LOG_MAX_PERSIST);
                GM_setValue('2048ai_logs', JSON.stringify(tail));
            } catch (e) {}
        },
        load() {
            try {
                const arr = JSON.parse(GM_getValue('2048ai_logs', '[]'));
                if (Array.isArray(arr)) {
                    this.entries = arr.filter(e => e && e.ts && typeof e.msg === 'string');
                }
            } catch (e) { this.entries = []; }
            try { this.debugEnabled = !!GM_getValue('2048ai_debug', false); } catch (e) {}
            try { this.autoScroll = GM_getValue('2048ai_autoscroll', true) !== false; } catch (e) {}
        },
        clear() {
            this.entries = [];
            try { GM_setValue('2048ai_logs', '[]'); } catch (e) {}
            scheduleLogRender();
        },
        toText() {
            return this.entries.map(e => {
                const lvl = String(e.level || 'INFO').padEnd(5);
                return `[${this._fmt(e.ts)}] [${lvl}] ${e.msg}`;
            }).join('\n');
        },
        count() { return this.entries.length; },
        stats() {
            const s = { INFO: 0, OK: 0, WARN: 0, ERROR: 0, DEBUG: 0 };
            for (const e of this.entries) {
                if (s[e.level] != null) s[e.level]++;
            }
            return s;
        },
    };

    let _logRenderPending = false;
    function scheduleLogRender() {
        if (_logRenderPending) return;
        _logRenderPending = true;
        requestAnimationFrame(() => {
            _logRenderPending = false;
            renderLogBox();
            updateLogStatsLabel();
        });
    }

    function renderLogBox() {
        const box = document.getElementById('duanju-log-box');
        if (!box || box.style.display === 'none') return;

        if (!CrawlLog.entries.length) {
            box.innerHTML = '<span style="color:#71717a;">(暂无日志)</span>';
            return;
        }
        const html = CrawlLog.entries.map(e => {
            const c = LOG_COLORS[e.level] || '#e4e4e7';
            const ts = CrawlLog._fmt(e.ts);
            const lvl = String(e.level || 'INFO').padEnd(5);
            return `<span style="color:#525252;">[${ts}]</span> ` +
                   `<span style="color:${c};">[${lvl}]</span> ` +
                   `<span style="color:#e4e4e7;">${escapeHtml(e.msg)}</span>`;
        }).join('\n');
        box.innerHTML = html;
        if (CrawlLog.autoScroll) box.scrollTop = box.scrollHeight;
    }

    function updateLogStatsLabel() {
        const el = document.getElementById('duanju-log-count');
        if (!el) return;
        const s = CrawlLog.stats();
        el.innerHTML =
            `共 ${CrawlLog.count()} 条 · ` +
            `<span style="color:${LOG_COLORS.INFO};">I:${s.INFO}</span> ` +
            `<span style="color:${LOG_COLORS.OK};">O:${s.OK}</span> ` +
            `<span style="color:${LOG_COLORS.WARN};">W:${s.WARN}</span> ` +
            `<span style="color:${LOG_COLORS.ERROR};">E:${s.ERROR}</span> ` +
            `<span style="color:${LOG_COLORS.DEBUG};">D:${s.DEBUG}</span>`;
    }

    // ==================== 状态框（实时） ====================
    let _statusTimer = null;
    function renderStatusBox() {
        const box = document.getElementById('duanju-status-box');
        if (!box || box.style.display === 'none') return;
        const lines = [];
        lines.push(`URL           : ${location.href}`);
        lines.push(`isRunning     : ${isRunning}`);
        lines.push(`shouldStop    : ${state.shouldStop}`);
        lines.push(`currentCrawlEp: ${state.currentCrawlEp}`);
        lines.push(`dramaId       : ${TRACKER.dramaId || '(空)'}`);
        lines.push(`byEp.size     : ${TRACKER.byEp.size}`);
        lines.push(`当前集(URL)   : ${currentEpFromUrl()}`);
        lines.push(`自动关闭下载弹窗: ${CONFIG.AUTO_CLOSE_DOWNLOAD_POPUP ? '✅ 开启' : '❌ 关闭'}`);
        if (TRACKER.byEp.size) {
            const parts = [];
            const sorted = Array.from(TRACKER.byEp.entries()).sort((a, b) => a[0] - b[0]);
            for (const [ep, set] of sorted) {
                parts.push(`ep${pad(ep)}=${set.size}`);
            }
            lines.push(`m3u8 分布     : ${parts.join('  ')}`);
        }
        lines.push(`--- DOM 探测 ---`);
        lines.push(`episode-list  : ${document.querySelectorAll('.episode-list a[href]').length} 个链接`);
        lines.push(`全部 <a href> : ${document.querySelectorAll('a[href]').length} 个`);
        lines.push(`选集按钮      : ${findSelectButton() ? '✅ 有' : '❌ 无'}`);
        lines.push(`全 N 集 UI    : ${getTotalEpisodesFromUI() || '(未找到)'}`);
        lines.push(`DPlayer       : ${document.querySelector('.dplayer') ? '✅ 有' : '❌ 无'}`);
        lines.push(`<video> src   : ${(() => {
            const v = document.querySelector('video');
            if (!v) return '(无 video)';
            const s = v.src || '';
            return s.length > 80 ? s.slice(0, 80) + '…' : (s || '(空)');
        })()}`);
        lines.push(`广告监控      : ${_popupAdTimer ? '✅ 运行中' : '❌ 未启动'}`);
        box.textContent = lines.join('\n');
    }
    function startStatusTimer() {
        if (_statusTimer) return;
        _statusTimer = setInterval(renderStatusBox, 500);
    }

    // ==================== URL 解析 ====================
    const EPISODE_RE = /\/drama\/video\/(\d+)(?:\/ep-(\d+))?\/?/;
    function parseEpisodeInfo(href) {
        if (!href) return null;
        const m = String(href).match(EPISODE_RE);
        if (!m) return null;
        return { dramaId: m[1], episode: m[2] ? parseInt(m[2], 10) : 1 };
    }
    function getCurrentDramaId() {
        const info = parseEpisodeInfo(location.pathname);
        return info ? info.dramaId : null;
    }
    function getCurrentEpisode() {
        const info = parseEpisodeInfo(location.pathname);
        return info ? info.episode : 0;
    }
    function buildEpisodeUrl(dramaId, ep) {
        const base = location.origin + '/drama/video/' + dramaId + '/';
        return ep === 1 ? base : base + 'ep-' + ep + '/';
    }
    function buildEpisodePath(dramaId, ep) {
        const base = '/drama/video/' + dramaId + '/';
        return ep === 1 ? base : base + 'ep-' + ep + '/';
    }

    // ==================== m3u8 收集器 ====================
    const TRACKER = { byEp: new Map(), onChange: null, dramaId: null };

    function trackerCheckDrama() {
        const cur = getCurrentDramaId();
        if (cur && cur !== TRACKER.dramaId) {
            TRACKER.byEp.clear();
            TRACKER.dramaId = cur;
            CrawlLog.debug(`切换剧集 ID=${cur}，清空 m3u8 收集器`);
        }
        return cur;
    }

    function trackerAddByEpisode(ep, rawUrl) {
        if (!ep) return;
        if (!rawUrl || typeof rawUrl !== 'string') return;
        if (/^blob:|^data:|^about:|^chrome/i.test(rawUrl)) return;
        if (!/\.m3u8(\?|#|$)/i.test(rawUrl)) return;
        trackerCheckDrama();
        let abs = rawUrl;
        if (abs.startsWith('//')) abs = location.protocol + abs;
        else if (abs.startsWith('/')) abs = location.origin + abs;
        let set = TRACKER.byEp.get(ep);
        if (!set) { set = new Set(); TRACKER.byEp.set(ep, set); }
        if (set.has(abs)) return;
        set.add(abs);
        if (set.size === 1) {
            CrawlLog.info(`第${pad(ep)}集 捕获首个 m3u8: ${abs.length > 120 ? abs.slice(0, 120) + '…' : abs}`);
        } else {
            CrawlLog.debug(`第${pad(ep)}集 +1 m3u8 (共 ${set.size}): ${abs.length > 100 ? abs.slice(0, 100) + '…' : abs}`);
        }
        if (TRACKER.onChange) TRACKER.onChange();
    }

    // ==================== Hook：抓 m3u8 ====================
    (function installHooks() {
        const onUrl = (url) => {
            if (!url || !/\.m3u8/i.test(url)) return;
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
                const _fetchStr = _fetch.toString();
                const wrappedFetch = function () {
                    try {
                        const a0 = arguments[0];
                        const u = typeof a0 === 'string' ? a0 : (a0 && a0.url);
                        if (u) onUrl(u);
                    } catch (e) {}
                    return _fetch.apply(this, arguments);
                };
                try { wrappedFetch.toString = () => _fetchStr; } catch (e) {}
                try { Object.defineProperty(wrappedFetch, 'name', { value: 'fetch', configurable: true }); } catch (e) {}
                window.fetch = wrappedFetch;
            }
        } catch (e) {}
        try {
            const _open = XMLHttpRequest.prototype.open;
            const _openStr = _open.toString();
            const wrappedOpen = function (m, url) {
                try { if (url) onUrl(url); } catch (e) {}
                return _open.apply(this, arguments);
            };
            try { wrappedOpen.toString = () => _openStr; } catch (e) {}
            XMLHttpRequest.prototype.open = wrappedOpen;
        } catch (e) {}
        setTimeout(() => CrawlLog.info('Hook 已安装（fetch + XHR）'), 0);
    })();

    // ==================== 广告清理 ====================
    const AD_CONTAINER_SELS = [
        '[data-testid="short-drama-countdown-ad"]',
        '[data-testid*="countdown-ad"]',
        '[class*="countdown-ad"]',
    ];
    const AD_CLOSE_SELS = [
        '[data-testid="short-drama-countdown-ad-skip"]',
        '[data-testid*="ad-skip"]',
        '[class*="skip-ad"]',
        '[class*="ad-skip"]',
        '[class*="home-bottom-popup-close"]',
        '[class*="return-home-icon-close"]',
        '[class*="return-home-close-button"]',
    ];

    function simulateClick(el) {
        if (!el) return;
        const opt = { bubbles: true, cancelable: true, view: window };
        try { el.dispatchEvent(new PointerEvent('pointerdown', opt)); } catch (e) {}
        try { el.dispatchEvent(new MouseEvent('mousedown', opt)); } catch (e) {}
        try { el.dispatchEvent(new PointerEvent('pointerup', opt)); } catch (e) {}
        try { el.dispatchEvent(new MouseEvent('mouseup', opt)); } catch (e) {}
        try { el.click(); } catch (e) {}
    }

    // ★ 新增：禁止导航的模拟点击（用于“前往下载页”按钮）
    function simulateClickNoNav(el) {
        if (!el) return false;

        // 向上寻找真正的可点击容器
        let target = el;
        for (let i = 0; i < 4 && target.parentElement; i++) {
            const tag = target.tagName;
            const role = target.getAttribute('role');
            if (target.onclick || role === 'button' || tag === 'BUTTON' || tag === 'A') break;
            target = target.parentElement;
        }

        const rect = target.getBoundingClientRect();
        const x = rect.left + rect.width / 2;
        const y = rect.top + rect.height / 2;

        const base = {
            bubbles: true, cancelable: true, composed: true, view: window,
            clientX: x, clientY: y, screenX: x, screenY: y,
            button: 0, buttons: 1, pointerId: 1, isPrimary: true, pointerType: 'mouse'
        };

        // 临时拦截同步导航
        const origOpen = window.open;
        const origAssign = window.location.assign;
        const origReplace = window.location.replace;
        let intercepted = false;

        if (CONFIG.DOWNLOAD_POPUP_BLOCK_NAV) {
            window.open = function () { intercepted = true; return null; };
            try {
                window.location.assign = function () { intercepted = true; };
                window.location.replace = function () { intercepted = true; };
            } catch (e) {}
        }

        try {
            const events = ['pointerover', 'pointerenter', 'pointerdown', 'mousedown', 'pointerup', 'mouseup', 'click'];
            for (const type of events) {
                let ev;
                try {
                    if (type.startsWith('pointer') && window.PointerEvent) {
                        ev = new PointerEvent(type, base);
                    } else {
                        ev = new MouseEvent(type, base);
                    }
                } catch (e) {
                    ev = document.createEvent('MouseEvents');
                    ev.initEvent(type, true, true);
                }
                // 对 click 阻止默认导航（链接跳转/表单提交）
                if (type === 'click' && CONFIG.DOWNLOAD_POPUP_BLOCK_NAV) {
                    ev.preventDefault();
                }
                target.dispatchEvent(ev);
            }
        } finally {
            if (CONFIG.DOWNLOAD_POPUP_BLOCK_NAV) {
                window.open = origOpen;
                try {
                    window.location.assign = origAssign;
                    window.location.replace = origReplace;
                } catch (e) {}
            }
        }

        return intercepted;
    }

    function clickCloseAd() {
        for (const sel of AD_CLOSE_SELS) {
            try { document.querySelectorAll(sel).forEach(el => simulateClick(el)); } catch (e) {}
        }
        for (const sel of AD_CONTAINER_SELS) {
            try { document.querySelectorAll(sel).forEach(el => { try { el.remove(); } catch (e) {} }); } catch (e) {}
        }
    }

    // ==================== 弹窗类广告清理 ====================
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
        'a[data-event="ad_click"][data-ad_type="banner"]',
    ];
    const SOFT_AD_SELECTORS = [
        '[class*="popup-ad"]',
        '[class*="ad-popup"]',
        '[class*="ad-modal"]',
        '[class*="ad-overlay"]',
        '[class*="ad-banner"]',
        '[class*="ad-wrapper"]',
        '[id*="ad-popup"]',
        '[id*="ad-modal"]',
        '[id*="ad-overlay"]',
        '[data-testid*="ad-modal"]',
        '[data-testid*="ad-popup"]',
        '[data-testid*="ad-overlay"]',
    ];
    const PROTECT_SELECTORS = [
        '#duanju-panel',
        '#duanju-ctxmenu',
        '.video-js',
        '.portrait-video-player',
        '.short-drama-player-view__main',
        '.short-drama-player-view__titlebar',
        '.episode-list',
        '.dplayer',
        'header',
        'nav',
        'footer',
    ];

    function isProtected(el) {
        if (!el) return true;
        for (const sel of PROTECT_SELECTORS) {
            try { if (el.closest(sel)) return true; } catch (e) {}
        }
        return false;
    }

    // ★ 新增：查找“前往下载页”按钮
    function findDownloadPopupButton() {
        const target = (CONFIG.DOWNLOAD_POPUP_TEXT || '').replace(/\s+/g, '');
        if (!target) return null;
        const candidates = document.querySelectorAll(
            'button, a, div, span, p, [role="button"], [class*="btn"], [class*="button"]'
        );
        for (const el of candidates) {
            if (!isProbablyVisible(el)) continue;
            const txt = (el.textContent || '').replace(/\s+/g, '');
            if (txt !== target) continue;
            // 检查是否最深层（避免外层容器命中）
            let hasDeeper = false;
            for (const child of el.children) {
                if ((child.textContent || '').replace(/\s+/g, '') === target) {
                    hasDeeper = true; break;
                }
            }
            if (hasDeeper) continue;
            return el;
        }
        return null;
    }

    // ★ 新增：节流点击“前往下载页”
    let _lastDownloadClickTs = 0;
    function clickDownloadPopupButton() {
        if (!CONFIG.AUTO_CLOSE_DOWNLOAD_POPUP) return false;
        const now = Date.now();
        if (now - _lastDownloadClickTs < CONFIG.DOWNLOAD_POPUP_CLICK_GAP) return false;

        const btn = findDownloadPopupButton();
        if (!btn) return false;

        _lastDownloadClickTs = now;
        const intercepted = simulateClickNoNav(btn);
        CrawlLog.info(`🎯 检测到「${CONFIG.DOWNLOAD_POPUP_TEXT}」按钮，已自动点击${intercepted ? '（拦截到跳转）' : ''}`);
        return true;
    }

    function removePopupAds() {
        // ★ 先尝试点击“前往下载页”按钮（在删除弹窗元素之前）
        try { clickDownloadPopupButton(); } catch (e) {}

        let removed = 0;
        for (const sel of HARD_AD_SELECTORS.concat(SOFT_AD_SELECTORS)) {
            try {
                document.querySelectorAll(sel).forEach(el => {
                    if (isProtected(el)) return;
                    try { el.remove(); removed++; } catch (e) {}
                });
            } catch (e) {}
        }
        if (removed > 0) CrawlLog.debug(`移除 ${removed} 个弹窗广告元素`);
        return removed;
    }

    let _popupAdTimer = null;
    let _popupAdObserver = null;
    let _popupAdScanScheduled = false;

    function schedulePopupAdScan() {
        if (_popupAdScanScheduled) return;
        _popupAdScanScheduled = true;
        setTimeout(() => {
            _popupAdScanScheduled = false;
            removePopupAds();
        }, CONFIG.POPUP_AD_THROTTLE || 100);
    }

    function startPopupAdWatcher() {
        removePopupAds();
        if (!_popupAdTimer) {
            _popupAdTimer = setInterval(removePopupAds, CONFIG.POPUP_AD_INTERVAL || 1500);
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
        CrawlLog.info('弹窗广告监控已启动');
    }

    // ==================== 剧集/标题提取 ====================
    function extractDramaTitle() {
        try {
            const h1 = document.querySelector('main h1, section h1, h1');
            if (h1) { const t = h1.textContent.trim(); if (t) return t; }
        } catch (e) {}
        try {
            const crumb = document.querySelector('nav[aria-label="面包屑"] li:last-child span');
            if (crumb && crumb.textContent.trim()) return crumb.textContent.trim();
        } catch (e) {}
        try {
            return (document.title || '')
                .replace(/\s*[-|_·—]\s*(野果短剧|2048ai).*$/i, '')
                .replace(/\s*第\s*\d+\s*集.*$/i, '').trim();
        } catch (e) { return ''; }
    }

    function collectEpisodeNumbersFromGrid() {
        const eps = new Set();
        try {
            document.querySelectorAll('.episode-list a[href]').forEach(a => {
                const info = parseEpisodeInfo(a.getAttribute('href'));
                if (info) eps.add(info.episode);
            });
        } catch (e) {}
        return eps;
    }

    function isSpaReady() {
        try {
            return !!(document.querySelector('.episode-list a[href]') ||
                      document.querySelector('main h1') ||
                      document.querySelector('.dplayer'));
        } catch (e) { return false; }
    }

    // ==================== 抽屉/可见性辅助 ====================
    function isProbablyVisible(el) {
        if (!el) return false;
        try {
            const style = window.getComputedStyle(el);
            if (style.display === 'none' || style.visibility === 'hidden') return false;
            if (parseFloat(style.opacity) === 0) return false;
            let p = el.parentElement;
            while (p) {
                const ps = window.getComputedStyle(p);
                if (ps.display === 'none' || ps.visibility === 'hidden') return false;
                p = p.parentElement;
            }
            return true;
        } catch (e) { return true; }
    }

    function findSelectButton() {
        try {
            const btns = document.querySelectorAll('button');
            for (const b of btns) {
                if (isProbablyVisible(b) && /选集/.test(b.textContent || '')) return b;
            }
            for (const b of btns) {
                if (/选集\s*全/.test(b.textContent || '')) return b;
            }
        } catch (e) {}
        return null;
    }

    function getTotalEpisodesFromUI() {
        try {
            const btns = document.querySelectorAll('button');
            for (const b of btns) {
                const m = (b.textContent || '').match(/全\s*(\d+)\s*集/);
                if (m) return parseInt(m[1], 10);
            }
        } catch (e) {}
        return 0;
    }

    function findEpisodeButton(ep, dramaId) {
        if (!dramaId) dramaId = getCurrentDramaId();
        if (!dramaId) return null;
        const targetPath = buildEpisodePath(dramaId, ep).replace(/\/$/, '');
        let anyMatch = null;
        try {
            for (const a of document.querySelectorAll('a[href]')) {
                let path = a.getAttribute('href') || '';
                try { path = new URL(path, location.origin).pathname; } catch (e) {}
                if (path.replace(/\/$/, '') === targetPath) {
                    if (!anyMatch) anyMatch = a;
                    if (isProbablyVisible(a)) return a;
                }
            }
        } catch (e) {}
        return anyMatch;
    }

    async function waitForUrlPath(targetPath, timeoutMs) {
        const deadline = Date.now() + timeoutMs;
        const target = targetPath.replace(/\/$/, '');
        while (Date.now() < deadline) {
            if (state.shouldStop) return false;
            if (location.pathname.replace(/\/$/, '') === target) return true;
            await sleep(50);
        }
        return false;
    }

    async function extractAllEpisodeNumbers() {
        const eps = new Set();
        collectEpisodeNumbersFromGrid().forEach(n => eps.add(n));
        if (eps.size === 0) {
            const total = getTotalEpisodesFromUI();
            if (total > 0) {
                for (let i = 1; i <= total; i++) eps.add(i);
                CrawlLog.info(`从 UI「全 ${total} 集」推断出 ${total} 集`);
            }
        } else {
            CrawlLog.info(`从 .episode-list 读取到 ${eps.size} 集`);
        }
        return Array.from(eps).sort((a, b) => a - b);
    }

    // ==================== 主动导航（三层兜底） ====================
    function currentEpFromUrl() {
        const info = parseEpisodeInfo(location.pathname);
        return info ? info.episode : 0;
    }

    function forceNavigate(path) {
        CrawlLog.debug(`pushState → ${path}`);
        try {
            history.pushState({}, '', path);
            try { window.dispatchEvent(new PopStateEvent('popstate', { state: {} })); } catch (e) {}
            try { window.dispatchEvent(new HashChangeEvent('hashchange')); } catch (e) {}
            try { window.dispatchEvent(new Event('locationchange')); } catch (e) {}
        } catch (e) {
            CrawlLog.warn('forceNavigate 失败: ' + e.message);
        }
    }

    async function navigateToEpisode(dramaId, ep) {
        if (state.shouldStop) return false;
        const beforeUrl = location.pathname;
        if (currentEpFromUrl() === ep) {
            CrawlLog.debug(`第${pad(ep)}集 已在目标 URL，无需导航`);
            return true;
        }

        const targetPath = buildEpisodePath(dramaId, ep);
        CrawlLog.debug(`第${pad(ep)}集 导航开始 | 从 ${beforeUrl} → ${targetPath}`);

        let btn = findEpisodeButton(ep, dramaId);
        if (btn && isProbablyVisible(btn)) {
            CrawlLog.debug(`第${pad(ep)}集 [1] 找到可见链接，点击`);
            simulateClick(btn);
            if (await waitForUrlPath(targetPath, CONFIG.NAV_TIMEOUT_MS)) {
                await sleep(CONFIG.NAV_SETTLE_MS);
                CrawlLog.debug(`第${pad(ep)}集 [1] 成功（用时 ${CONFIG.NAV_TIMEOUT_MS}ms 内）`);
                return true;
            }
            CrawlLog.debug(`第${pad(ep)}集 [1] 点击未生效 → 尝试 [2]`);
        } else {
            CrawlLog.debug(`第${pad(ep)}集 [1] 未找到可见链接`);
        }

        const selectBtn = findSelectButton();
        if (selectBtn) {
            CrawlLog.debug(`第${pad(ep)}集 [2] 点击「选集」按钮，等待抽屉`);
            simulateClick(selectBtn);
            let found = null;
            const deadline = Date.now() + (CONFIG.NAV_DRAWER_WAIT_MS || 1600);
            while (Date.now() < deadline) {
                if (state.shouldStop) return false;
                found = findEpisodeButton(ep, dramaId);
                if (found && isProbablyVisible(found)) break;
                await sleep(80);
            }
            if (found && isProbablyVisible(found)) {
                CrawlLog.debug(`第${pad(ep)}集 [2] 抽屉中找到链接，点击`);
                simulateClick(found);
                if (await waitForUrlPath(targetPath, CONFIG.NAV_TIMEOUT_MS)) {
                    await sleep(CONFIG.NAV_SETTLE_MS);
                    CrawlLog.debug(`第${pad(ep)}集 [2] 成功`);
                    return true;
                }
                CrawlLog.debug(`第${pad(ep)}集 [2] 抽屉点击未生效 → 尝试 [3]`);
            } else {
                CrawlLog.debug(`第${pad(ep)}集 [2] 抽屉打开但未找到链接`);
            }
        } else {
            CrawlLog.debug(`第${pad(ep)}集 [2] 未找到「选集」按钮`);
        }

        CrawlLog.debug(`第${pad(ep)}集 [3] fallback pushState`);
        forceNavigate(targetPath);
        if (await waitForUrlPath(targetPath, CONFIG.NAV_VERIFY_TIMEOUT_MS)) {
            await sleep(CONFIG.NAV_SETTLE_MS);
            CrawlLog.debug(`第${pad(ep)}集 [3] 成功`);
            return true;
        }

        CrawlLog.warn(`第${pad(ep)}集 三层导航全部失败（当前 ${location.pathname}）`);
        return false;
    }

    // ==================== 等 m3u8 ====================
    async function waitForEpisodeM3u8(ep, timeoutMs) {
        const deadline = Date.now() + timeoutMs;
        const shouldClean = CONFIG.AD_CLEAN_EPISODES.includes(ep);
        let lastClean = 0;
        const pollMs = shouldClean ? 60 : CONFIG.EPISODE_POLL_MS;
        const t0 = Date.now();

        while (Date.now() < deadline) {
            if (state.shouldStop) return false;
            const set = TRACKER.byEp.get(ep);
            if (set && set.size > 0) {
                CrawlLog.debug(`第${pad(ep)}集 命中 m3u8（等待 ${Date.now() - t0}ms）`);
                return true;
            }
            const now = Date.now();
            if (shouldClean && now - lastClean >= CONFIG.AD_CLEAN_INTERVAL) {
                lastClean = now;
                clickCloseAd();
            }
            await sleep(pollMs);
        }
        CrawlLog.debug(`第${pad(ep)}集 等待 m3u8 结束（超时）`);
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
        if (left < 4) left = 4; if (top < 4) top = 4;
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
            e.preventDefault(); e.stopPropagation();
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
        _saveTimer = setTimeout(() => {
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
                <b style="color:#fff;font-size:13px;">⚡ 野果短剧 · Fluent-M3U8 三字段</b>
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
                <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-auto-close-popup" type="checkbox" ${CONFIG.AUTO_CLOSE_DOWNLOAD_POPUP ? 'checked' : ''}> 自动关闭“${CONFIG.DOWNLOAD_POPUP_TEXT}”</label>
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
            <div id="duanju-status" style="color:#a1a1aa;margin-bottom:6px;">就绪，等待开始</div>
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
        panel.querySelector('#duanju-stop').onclick = () => {
            state.shouldStop = true;
            CrawlLog.warn('用户请求停止');
            setStatus('⏹ 已请求停止，等待当前集完成...');
        };
        panel.querySelector('#duanju-current').onclick = () => {
            setTimeout(() => { try { crawlCurrentPageOnly(); } catch (e) { setStatus('❌ ' + e.message); } }, 0);
        };
        panel.querySelector('#duanju-referer').onchange = (e) => { CONFIG.EMBED_REFERER = e.target.checked; };
        panel.querySelector('#duanju-ua').onchange = (e) => { CONFIG.EMBED_USER_AGENT = e.target.checked; };
        panel.querySelector('#duanju-cookie').onchange = (e) => { CONFIG.EMBED_COOKIE = e.target.checked; };
        panel.querySelector('#duanju-origin').onchange = (e) => { CONFIG.EMBED_ORIGIN = e.target.checked;
        panel.querySelector('#duanju-cdnauth').onchange = (e) => { CONFIG.EMBED_CDN_AUTH = e.target.checked; }; };
        panel.querySelector('#duanju-auto-close-popup').onchange = (e) => {
            CONFIG.AUTO_CLOSE_DOWNLOAD_POPUP = e.target.checked;
            CrawlLog.info(`自动关闭“${CONFIG.DOWNLOAD_POPUP_TEXT}”${e.target.checked ? '已开启' : '已关闭'}`);
        };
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
            copyToClipboard(text).then(() => {
                CrawlLog.info('日志已复制到剪贴板');
                setStatus('✅ 日志已复制');
            });
        };
        panel.querySelector('#duanju-log-download').onclick = () => {
            const text = CrawlLog.toText();
            if (!text) { alert('暂无日志'); return; }
            const blob = new Blob([text], { type: 'text/plain;charset=utf-8' });
            const url = URL.createObjectURL(blob);
            const d = new Date();
            const p = n => String(n).padStart(2, '0');
            const fname = `yeguo_log_${d.getFullYear()}${p(d.getMonth()+1)}${p(d.getDate())}_${p(d.getHours())}${p(d.getMinutes())}${p(d.getSeconds())}.txt`;
            const a = document.createElement('a');
            a.href = url; a.download = fname;
            document.body.appendChild(a); a.click();
            setTimeout(() => { URL.revokeObjectURL(url); a.remove(); }, 1000);
            CrawlLog.info(`日志已下载：${fname}`);
        };
        panel.querySelector('#duanju-log-clear').onclick = () => {
            if (!confirm('确定清空所有日志？此操作不可恢复。')) return;
            const n = CrawlLog.count();
            CrawlLog.clear();
            CrawlLog.info(`已清空 ${n} 条日志`);
            setStatus('🗑 日志已清空');
        };
        const autoScrollChk = panel.querySelector('#duanju-autoscroll');
        autoScrollChk.checked = CrawlLog.autoScroll;
        autoScrollChk.onchange = (e) => {
            CrawlLog.setAutoScroll(e.target.checked);
        };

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
            if (hint) hint.textContent = '自动切换集数中，页面会跟随刷新，请勿手动操作';
        } else {
            btn.disabled = false; btn.textContent = '🚀 开始爬取'; btn.style.background = '#2563eb';
            if (cur) { cur.disabled = false; cur.style.opacity = '1'; }
            if (stp) stp.style.display = 'none';
            if (hint) hint.textContent = '点击按钮开始扫描当前列表页';
            hideProgress();
        }
    }

    // ==================== 条目/文件名/内容 ====================
    function deriveDramaTitle(results) {
        const titles = results.map(r => (r.baseTitle || '').trim()).filter(Boolean);
        if (!titles.length) return '野果短剧';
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
        allEntries.forEach(e => nameMap.set(e.url, e));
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
        persistResults(results, false);
        updateLogStatsLabel();
    }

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
        if (!dramaId) {
            CrawlLog.error('当前页面不是剧集页，无法开始');
            setStatus('❌ 当前页面不是剧集页'); return;
        }

        CrawlLog.info('══════════════════════════════════════');
        CrawlLog.info(`🚀 开始爬取 | URL=${location.href}`);
        if (!CrawlLog.debugEnabled) {
            CrawlLog.info('提示：点击「🐛 Debug」可查看详细步骤日志');
        }

        setStatus('正在采集全部集数...');
        const eps = await extractAllEpisodeNumbers();
        if (!eps.length) {
            CrawlLog.error('未找到剧集列表');
            setStatus('❌ 未找到剧集列表'); return;
        }

        const dramaTitle = extractDramaTitle() || ('短剧' + dramaId);
        const originalEp = getCurrentEpisode();

        isRunning = true;
        state.shouldStop = false;
        setStartButtonState(true);
        CrawlLog.info(`📖 剧名=${dramaTitle} | ID=${dramaId} | 总集数=${eps.length} | 起始集=${originalEp}`);

        if (TRACKER.dramaId !== dramaId) {
            CrawlLog.info(`切换剧集 ${TRACKER.dramaId || '(空)'} → ${dramaId}，清空收集器`);
            TRACKER.byEp.clear();
            TRACKER.dramaId = dramaId;
        } else {
            CrawlLog.debug(`保留已有 m3u8 数据（同剧集 ${dramaId}，共 ${TRACKER.byEp.size} 集已缓存）`);
        }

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

        let navFailCount = 0;
        let epTimeoutCount = 0;
        let epOkCount = 0;

        for (let i = 0; i < eps.length; i++) {
            const ep = eps[i];
            if (state.shouldStop) {
                CrawlLog.warn(`用户中断，停止于第 ${ep} 集`);
                break;
            }
            const tEp = performance.now();
            CrawlLog.debug(`── [${i + 1}/${eps.length}] 第${pad(ep)}集 开始处理`);

            const existing = TRACKER.byEp.get(ep);
            if (existing && existing.size > 0) {
                CrawlLog.info(`第${pad(ep)}集 已有 m3u8 (${existing.size} 个)，跳过导航`);
                epOkCount++;
                updateProgress(i + 1, eps.length, resultsMap, tStart);
                continue;
            }

            state.currentCrawlEp = ep;
            const navigated = await navigateToEpisode(dramaId, ep);

            if (!navigated) {
                navFailCount++;
                CrawlLog.warn(`第${pad(ep)}集 导航失败，跳过本集`);
                state.currentCrawlEp = 0;
                updateProgress(i + 1, eps.length, resultsMap, tStart);
                continue;
            }

            const isAdEp = CONFIG.AD_CLEAN_EPISODES.includes(ep);
            const timeout = isAdEp ? CONFIG.EPISODE_WAIT_AD_MS : CONFIG.EPISODE_WAIT_MS;
            CrawlLog.debug(`第${pad(ep)}集 等待 m3u8（timeout=${timeout}ms, 广告集=${isAdEp}）`);
            const got = await waitForEpisodeM3u8(ep, timeout);

            state.currentCrawlEp = 0;

            const dt = ((performance.now() - tEp) / 1000).toFixed(2);
            if (got) {
                const cnt = (TRACKER.byEp.get(ep) || new Set()).size;
                CrawlLog.ok(`第${pad(ep)}集 ✅ 抓到 ${cnt} 个 m3u8 (用时 ${dt}s)`);
                epOkCount++;
            } else {
                CrawlLog.warn(`第${pad(ep)}集 ⚠️ 等待 m3u8 超时 ${dt}s（可能是广告集或加载慢）`);
                epTimeoutCount++;
            }
            updateProgress(i + 1, eps.length, resultsMap, tStart);
        }

        const finalResults = Array.from(resultsMap.values()).map(r => {
            const set = TRACKER.byEp.get(r.epInfo.start);
            return { ...r, videos: set ? Array.from(set) : [] };
        });

        renderResults(finalResults);
        persistResults(finalResults, true);
        GM_setValue('2048ai_last_result', JSON.stringify(finalResults));

        if (CONFIG.RESTORE_ORIGINAL_EP && !state.shouldStop && originalEp) {
            state.currentCrawlEp = 0;
            CrawlLog.info(`↩ 返回原集第 ${originalEp} 集`);
            await navigateToEpisode(dramaId, originalEp);
        }
        state.currentCrawlEp = 0;

        const m3u8n = finalResults.reduce((s, r) => s + r.videos.length, 0);
        const emptyEps = finalResults.filter(r => r.videos.length === 0).map(r => r.epInfo.start);
        const elapsed = ((performance.now() - tStart) / 1000).toFixed(1);
        const avg = (elapsed / eps.length).toFixed(2);

        CrawlLog.info('──────────────────────────────────────');
        CrawlLog.info(`📊 汇总: 成功 ${epOkCount} 集 / 超时 ${epTimeoutCount} 集 / 导航失败 ${navFailCount} 集`);
        CrawlLog.info(`📊 m3u8 总数=${m3u8n} | 用时 ${elapsed}s (${avg}s/集)`);
        if (emptyEps.length) CrawlLog.warn(`⚠️ 未捕获集数: ${emptyEps.join(', ')}`);
        CrawlLog.info('══════════════════════════════════════');

        let statusMsg;
        if (state.shouldStop) {
            statusMsg = `⏹ 已停止 · ${finalResults.length - emptyEps.length}/${finalResults.length} 集 · M3U8=${m3u8n} · ${elapsed}s`;
        } else {
            statusMsg = `✅ 完成 · ${finalResults.length - emptyEps.length}/${finalResults.length} 集 · M3U8=${m3u8n} · 用时 ${elapsed}s (${avg}s/集)`;
            if (emptyEps.length) statusMsg += ` · 未捕获: ${emptyEps.join(',')}`;
        }
        setStatus(statusMsg);

        isRunning = false;
        setStartButtonState(false);
        state.shouldStop = false;
    }

    function crawlCurrentPageOnly() {
        ensurePanel();
        const info = parseEpisodeInfo(location.pathname);
        if (!info) { alert('当前页面不是剧集页'); return; }
        trackerCheckDrama();
        const ep = info.episode;
        const dramaId = info.dramaId;
        const set = TRACKER.byEp.get(ep);
        const videos = set ? Array.from(set) : [];
        const result = {
            url: location.href,
            title: `第${ep}集`,
            dateText: '', timestamp: ep,
            epInfo: { start: ep, end: ep },
            baseTitle: extractDramaTitle() || ('短剧' + dramaId),
            videos,
        };
        renderResults([result]);
        persistResults([result], true);
        if (!videos.length) {
            CrawlLog.warn(`抓取当前页 · 第${ep}集 暂无 m3u8`);
            setStatus(`⚠️ 第${ep}集暂无 m3u8，请等待视频加载或手动点一下集数按钮`);
        } else {
            CrawlLog.ok(`抓取当前页 · 第${ep}集 · ${videos.length} 个 m3u8`);
            setStatus(`✅ 第${ep}集 · ${videos.length} 个 m3u8`);
        }
    }

    // ==================== 初始化 ====================
    function init() {
        CrawlLog.load();
        ensurePanel();
        startPopupAdWatcher();
        CrawlLog.info(`野果短剧爬取器 v18.5 已加载 · 自动关闭“${CONFIG.DOWNLOAD_POPUP_TEXT}”：${CONFIG.AUTO_CLOSE_DOWNLOAD_POPUP ? '开启' : '关闭'}`);
        setStatus('就绪，等待开始');
    }

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', init);
    } else {
        init();
    }

    // 菜单命令
    try {
        GM_registerMenuCommand('📊 打开面板', () => ensurePanel());
        GM_registerMenuCommand('🐛 切换 Debug', () => {
            CrawlLog.setDebug(!CrawlLog.debugEnabled);
            CrawlLog.info(`Debug 模式：${CrawlLog.debugEnabled ? '开启' : '关闭'}`);
        });
        GM_registerMenuCommand('🔘 切换自动关闭下载弹窗', () => {
            CONFIG.AUTO_CLOSE_DOWNLOAD_POPUP = !CONFIG.AUTO_CLOSE_DOWNLOAD_POPUP;
            CrawlLog.info(`自动关闭“${CONFIG.DOWNLOAD_POPUP_TEXT}”：${CONFIG.AUTO_CLOSE_DOWNLOAD_POPUP ? '开启' : '关闭'}`);
            // 同步面板复选框
            const chk = document.getElementById('duanju-auto-close-popup');
            if (chk) chk.checked = CONFIG.AUTO_CLOSE_DOWNLOAD_POPUP;
        });
    } catch (e) {}
})();