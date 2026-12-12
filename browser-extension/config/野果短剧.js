// ==UserScript==
// @name         野果短剧 M3U8 爬取器（SPA 导航版 v18.10 · 实时列表）
// @namespace    http://tampermonkey.net/
// @version      18.10
// @description  野果短剧：主动探测进入每集（选集来源 sr-only 全量导航 / aside 抽屉 / 详情页 .episode-list） + hook 抓取 m3u8 + 弹窗清理 + 自动关闭“前往下载页”弹窗（禁止跳转） + Debug 模式 + 实时状态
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
    // 版本号只留一处：init 日志、状态面板都读它，避免改了 @version 却还打印旧版本号
    const SCRIPT_VERSION = '18.10';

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
        lines.push(`丢弃(邻集预取): ${TRACKER.dropped} 个 | 收集暂停: ${TRACKER.paused ? '是' : '否'}`);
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
        lines.push(`页面形态      : ${isPlayPage() ? '播放页' : '详情页'} | 选集剧 ID: ${getDramaIdFromEpisodeLinks() || '(未识别)'}`);
        lines.push(`全部剧集导航  : ${document.querySelectorAll('nav[aria-label="全部剧集"] a[href]').length} 个链接`);
        lines.push(`选集 DOM 集数 : ${collectEpisodeNumbersFromGrid().size} 集`);
        lines.push(`episode-list  : ${document.querySelectorAll('.episode-list a[href]').length} 个链接（旧版）`);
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
    // 播放器节点上直接写着当前剧 ID（data-video_type_id），URL 被改写成别的前缀时靠它兜底
    function getDramaIdFromPlayer() {
        try {
            const el = document.querySelector('.dplayer[data-video_type_id]');
            const id = el && el.getAttribute('data-video_type_id');
            return id && /^\d+$/.test(id) ? id : null;
        } catch (e) { return null; }
    }
    function getCurrentDramaId() {
        const info = parseEpisodeInfo(location.pathname);
        if (info && info.dramaId) return info.dramaId;
        const fromPlayer = getDramaIdFromPlayer();
        if (fromPlayer) return fromPlayer;
        // 详情页（/drama/detail/<id>/）既没有集号也没有播放器，只能从选集链接的多数票反推
        return getDramaIdFromEpisodeLinks();
    }
    // 详情页没有播放器，也就永远不会有 m3u8 请求；起爬前必须先落到播放页
    function isPlayPage() {
        return /\/drama\/video\//.test(location.pathname) || !!document.querySelector('.dplayer');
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
    // byEp   : 集号 → Set<完整 URL>（带 auth_key，下游直接拿去下载）
    // seen   : 归一化 URL（去掉 query）→ 集号。同一个地址只归属第一次出现它的那一集
    // epHash : 集号 → 主视频 hash（如 /videos5/<32位>/）。锁定后只放行同 hash 的地址
    // dropped: 被判定为「邻集预取」丢掉的次数，仅用于状态面板诊断
    const TRACKER = {
        byEp: new Map(), seen: new Map(), epHash: new Map(),
        dropped: 0, onChange: null, dramaId: null, paused: false,
        sawHash: false      // 是否见过 /videos5/<hash>/ 正规结构（决定要不要信别名地址）
    };

    function trackerCheckDrama() {
        const cur = getCurrentDramaId();
        if (cur && cur !== TRACKER.dramaId) {
            TRACKER.byEp.clear();
            TRACKER.seen.clear();
            TRACKER.epHash.clear();
            TRACKER.dropped = 0;
            TRACKER.sawHash = false;
            TRACKER.dramaId = cur;
            CrawlLog.debug(`切换剧集 ID=${cur}，清空 m3u8 收集器`);
        }
        return cur;
    }

    // ★ 实时刷新：抓到一条就立刻画到列表里。
    // 原来 TRACKER.onChange 声明了却从来没有订阅者（永远是 null），
    // 「抓到」到「显示」之间只剩 updateProgress 每 3 集一次的节流，
    // 于是前两集面板一直空白（第一集往往要 5~10 秒），看起来就像脚本没在抓。
    let _liveResultsMap = null;      // 当前这轮爬取的 resultsMap 引用
    let _liveRenderTimer = null;
    function buildLiveResults() {
        if (!_liveResultsMap) return null;
        return Array.from(_liveResultsMap.values()).map(r => {
            const set = TRACKER.byEp.get(r.epInfo.start);
            return { ...r, videos: set ? Array.from(set) : [] };
        });
    }
    function scheduleLiveRender() {
        if (!_liveResultsMap || _liveRenderTimer) return;
        _liveRenderTimer = setTimeout(() => {
            _liveRenderTimer = null;
            const rs = buildLiveResults();
            if (rs) scheduleRender(rs);
        }, 80);
    }
    TRACKER.onChange = () => { try { scheduleLiveRender(); } catch (e) {} };

    // 归一化：auth_key 每次请求都会刷新，同一集同一视频的地址只差 query
    function normUrl(u) {
        try {
            const x = new URL(u, location.origin);
            return x.origin + x.pathname;
        } catch (e) { return String(u); }
    }
    // 视频指纹。站点有两条投递通道，都要算"身份"：
    //   /videos5/<32位hex>/<同名>.m3u8  —— 主通道（绝大多数集）
    //   /m3m/<长hex>.m3u8               —— 备用通道（部分集只走这条）
    // 注意：/m3m/ 不是广告。实测第 5 集播放器 XHR 的就是 m3m，video.duration=469s 且真在播，
    // 之前把它当贴片一律丢弃，正是"获取不完全"的原因之一。广告由通道过滤挡（见 trackerAddByEpisode）。
    function videoHash(u) {
        const s = String(u);
        const m = s.match(/\/videos5\/([0-9a-f]{32})\//i);
        if (m) return 'v5:' + m[1].toLowerCase();
        const k = s.match(/\/m3m\/([0-9a-f]{32,})\.m3u8/i);
        if (k) return 'm3:' + k[1].toLowerCase();
        return '';
    }
    function isPrimaryHash(h) { return typeof h === 'string' && h.indexOf('v5:') === 0; }


    // 去掉所有「无 hash 的别名地址」。两个时机调用：确认本站有正规结构时、
    // 以及别名第二次出现在别的集时（后者说明它本身就是跨集共用资源）
    function purgeAliasUrls() {
        for (const [e, s] of [...TRACKER.byEp]) {
            for (const u of [...s]) {
                if (!videoHash(u)) s.delete(u);
            }
            if (s.size === 0) {
                TRACKER.byEp.delete(e);
                TRACKER.epHash.delete(e);
            }
        }
    }

    // 归属裁决：返回 true 表示这条地址应记入 ep，false 表示是邻集预取 / 重复，丢弃
    function claimEpisode(ep, abs) {
        const key = normUrl(abs);
        const known = TRACKER.seen.get(key);
        if (known === ep) return false;                       // 同集同地址（auth_key 刷新）
        if (known != null) {
            // 无 hash 的别名路径（如 /m3m/<长hex>.m3u8）会在相邻好几集里反复出现，
            // 那是跨集共用的贴片资源，不是任何一集的正片 —— 从所有集里连同旧记录一起摘掉
            if (!videoHash(abs)) purgeAliasUrls();
            TRACKER.dropped++;
            return false;                                      // 已被别的集认领
        }

        const hash = videoHash(abs);
        const mine = TRACKER.epHash.get(ep);

        // 无 hash 的地址：只要本站已确认有 /videos5/<hash>/ 正规结构，就一律当噪声丢弃。
        // 保留兜底 —— 万一哪天站点改版、整站都不再带 hash，还能照常抓（sawHash 为假）
        if (!hash) {
            if (TRACKER.sawHash) { TRACKER.dropped++; return false; }
        } else if (!TRACKER.sawHash) {
            // 第一次见到正规结构：之前按兜底收下的别名地址全部作废
            TRACKER.sawHash = true;
            purgeAliasUrls();
        }

        // 该视频 hash 已被别的集锁定 → 播放器在给邻集预取
        if (hash) {
            for (const [e, h] of TRACKER.epHash) {
                if (h === hash && e !== ep) { TRACKER.dropped++; return false; }
            }
        }
        // 当前集已锁定主视频：只放行同 hash 的地址（多码率变体）
        if (mine && hash !== mine) {
            // 例外：先锁到的是 m3m 备用通道、现在来了 videos5 主通道 —— 说明前面那条是贴片，
            // 整集改记主通道（否则导出的 txt 里这一集会下成广告）
            if (isPrimaryHash(hash) && !isPrimaryHash(mine)) {
                TRACKER.byEp.delete(ep);
                CrawlLog.debug(`第${pad(ep)}集 改用主通道（原 m3m 作废）`);
            } else {
                TRACKER.dropped++;
                return false;
            }
        }
        if (hash) TRACKER.epHash.set(ep, hash);

        TRACKER.seen.set(key, ep);
        return true;
    }

    function trackerAddByEpisode(ep, rawUrl, chan) {
        if (!ep) return;
        if (!rawUrl || typeof rawUrl !== 'string') return;
        if (/^blob:|^data:|^about:|^chrome/i.test(rawUrl)) return;
        if (!/\.m3u8(\?|#|$)/i.test(rawUrl)) return;
        // ★ 通道裁决：播放器"正在播的那条"走 XMLHttpRequest，邻集预取一律走 fetch。
        // 实测 9 集：每集恰好 1 个 XHR，其余 6~8 个全是 fetch 预取。
        // 不按通道筛就只能靠到达顺序猜归属，而预取顺序与集号无关（点第 1 集时预取里
        // 已经带了第 6 集的流），必错。
        if (chan !== 'xhr') { TRACKER.dropped++; return; }
        trackerCheckDrama();
        let abs = rawUrl;
        if (abs.startsWith('//')) abs = location.protocol + abs;
        else if (abs.startsWith('/')) abs = location.origin + abs;
        // 播放器切集时会同时预取前后几集，时间窗内抓到的地址大半不属于当前集。
        // 不裁决的话每集都挂着十几个 URL，导出的 txt 会把相邻集重复下好几遍。
        if (!claimEpisode(ep, abs)) return;

        let set = TRACKER.byEp.get(ep);
        if (!set) { set = new Set(); TRACKER.byEp.set(ep, set); }
        set.add(abs);
        if (set.size === 1) {
            CrawlLog.info(`第${pad(ep)}集 捕获主视频 m3u8: ${abs.length > 120 ? abs.slice(0, 120) + '…' : abs}`);
        } else {
            CrawlLog.debug(`第${pad(ep)}集 +1 m3u8 (共 ${set.size}): ${abs.length > 100 ? abs.slice(0, 100) + '…' : abs}`);
        }
        if (TRACKER.onChange) TRACKER.onChange();
    }

    // ==================== Hook：抓 m3u8 ====================
    (function installHooks() {
        const onUrl = (url, chan) => {
            if (TRACKER.paused) return;
            if (!url || !/\.m3u8/i.test(url)) return;
            // 归属以「当前 URL」为准，而不是 currentCrawlEp：
            // SPA 切集是「先改 URL、再走播放接口、最后才拉流」，等流回来时 URL 已经指向目标集，
            // 比脚本自己记账（要等 settle 后才切回）更实时，也不会因为它没来得及切而记错集。
            let ep = currentEpFromUrl();
            if (!ep) ep = state.currentCrawlEp;
            if (!ep) {
                const info = parseEpisodeInfo(location.pathname);
                ep = info ? info.episode : 0;
            }
            if (ep) trackerAddByEpisode(ep, url, chan);
        };
        try {
            const _fetch = window.fetch;
            if (typeof _fetch === 'function') {
                const _fetchStr = _fetch.toString();
                const wrappedFetch = function () {
                    try {
                        const a0 = arguments[0];
                        const u = typeof a0 === 'string' ? a0 : (a0 && a0.url);
                        if (u) onUrl(u, 'fetch');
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
                try { if (url) onUrl(url, 'xhr'); } catch (e) {}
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

    // 选集容器的候选选择器，按可靠性排序：
    //   1) sr-only 的「全部剧集」导航 —— 服务端直出、抽屉没展开也在，是唯一 100% 可靠的来源
    //   2) 右侧选集抽屉（aside）—— 新版把 6 列 grid 直接放在 aside 里，外面没有 .episode-list 包裹了
    //   3) .episode-list —— 详情页（/drama/detail/<id>/）与老版播放页共用这套 6 列 grid
    const EP_GRID_SELECTORS = [
        'nav[aria-label="全部剧集"] a[href]',
        'aside a[href*="/drama/video/"]',
        '.episode-list a[href]',
    ];

    function collectEpisodeNumbersFromGrid() {
        const groups = collectEpisodeGroups();
        if (!groups.size) return new Set();
        const cur = getCurrentDramaId();
        if (cur && groups.has(cur)) return groups.get(cur);
        // 详情页常见：URL 里还挂着上部剧的 ID，选集容器里才是本页真正要爬的那部 —— 取链接最多的
        const best = getDramaIdFromEpisodeLinks();
        if (!best) return new Set();
        if (cur && best !== cur) CrawlLog.warn(`选集剧 ID=${best} 与页面 ID=${cur} 不一致，按选集为准`);
        return groups.get(best);
    }

    // 选集容器按剧 ID 分组：容器里会混进「推荐位别的剧」，分组后由调用方决定信哪一组
    function collectEpisodeGroups() {
        const empty = new Map();
        try {
            for (const sel of EP_GRID_SELECTORS) {
                const nodes = document.querySelectorAll(sel);
                if (!nodes.length) continue;
                const g = new Map();
                nodes.forEach(a => {
                    const info = parseEpisodeInfo(a.getAttribute('href'));
                    if (!info) return;
                    if (!g.has(info.dramaId)) g.set(info.dramaId, new Set());
                    g.get(info.dramaId).add(info.episode);
                });
                if (g.size) return g;   // 这一级已拿到有效链接，不再往下试
            }
        } catch (e) {}
        return empty;
    }

    // 选集容器里链接最多的剧 ID —— 详情页 URL 不带剧 ID 时，这是唯一可靠的来源
    function getDramaIdFromEpisodeLinks() {
        let best = null, bestN = -1;
        for (const [id, set] of collectEpisodeGroups()) {
            if (set.size > bestN) { best = id; bestN = set.size; }
        }
        return best;
    }

    function isSpaReady() {
        try {
            return !!(document.querySelector('nav[aria-label="全部剧集"] a[href]') ||
                      document.querySelector('.episode-list a[href]') ||
                      document.querySelector('.dplayer') ||
                      document.querySelector('h1'));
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
            // 播放页：「选集 全 N 集」抽屉按钮
            const btns = document.querySelectorAll('button');
            for (const b of btns) {
                const m = (b.textContent || '').match(/全\s*(\d+)\s*集/);
                if (m) return parseInt(m[1], 10);
            }
            // 详情页没有这个按钮，集数写在标题旁的短标签里（「已更新至9集」）。
            // 只认 main 内、文本很短的节点，避免命中简介 / 剧评正文里的数字
            for (const el of document.querySelectorAll('main span, main p, main h2, main h3')) {
                const t = (el.textContent || '').trim();
                if (!t || t.length > 24) continue;
                const m = t.match(/(?:已?更新至|全|共)\s*第?\s*(\d+)\s*集/);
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
        const domCount = eps.size;
        const total = getTotalEpisodesFromUI();
        // sr-only 导航偶尔只直出前几集，UI 的「全 N 集」反而更全：取两者较大值补全，
        // 多出来的集号去下时没有 m3u8 会自然跳过，不会污染结果
        if (total > 0 && total > domCount) {
            for (let i = 1; i <= total; i++) eps.add(i);
            CrawlLog.info(`选集 DOM ${domCount} 集 / UI 共 ${total} 集，按 ${total} 集补全`);
        } else if (domCount > 0) {
            CrawlLog.info(`从选集 DOM 读取到 ${domCount} 集`);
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

    async function navigateToEpisode(dramaId, ep, force) {
        if (state.shouldStop) return false;
        const beforeUrl = location.pathname;
        const targetPath = buildEpisodePath(dramaId, ep);
        if (currentEpFromUrl() === ep) {
            if (!force) {
                CrawlLog.debug(`第${pad(ep)}集 已在目标 URL，无需导航`);
                return true;
            }
            // force：脚本注入晚于播放器（扩展是在页面起来后才注入 config 脚本），
            // 这一集的 m3u8 早就请求完了，SPA 不会为同一个 URL 再发一次。
            // 先点走再点回，逼播放器销毁重建、重新拉流。
            //
            // 必须"点击"而不是 pushState：实测点第 2 集→点回第 1 集，两集各自都发出了
            // XHR（70197a06 / 5236c4d5）；而 pushState + popstate 一个请求都不会发，
            // 绕了等于没绕 —— 这正是首集拿到别集地址的根源。
            const away = ep === 1 ? 2 : 1;
            const awayPath = buildEpisodePath(dramaId, away);
            CrawlLog.debug(`第${pad(ep)}集 已在此页但需重载，先绕到第 ${away} 集`);
            state.currentCrawlEp = away;   // 绕行期间抓到的是 away 的流，别记到 ep 头上
            const awayBtn = findEpisodeButton(away, dramaId);
            if (awayBtn && isProbablyVisible(awayBtn)) simulateClick(awayBtn);
            else forceNavigate(awayPath);
            const awayOk = await waitForUrlPath(awayPath, CONFIG.NAV_TIMEOUT_MS);
            if (awayOk) await sleep(CONFIG.NAV_SETTLE_MS);
            if (state.shouldStop) { state.currentCrawlEp = ep; return false; }

            // 点回目标集：播放器重建后才会重新请求本集的流
            const backBtn = findEpisodeButton(ep, dramaId);
            if (awayOk && backBtn && isProbablyVisible(backBtn)) {
                simulateClick(backBtn);
                if (await waitForUrlPath(targetPath, CONFIG.NAV_TIMEOUT_MS)) {
                    await sleep(CONFIG.NAV_SETTLE_MS);
                    state.currentCrawlEp = ep;
                    CrawlLog.debug(`第${pad(ep)}集 绕行重载成功`);
                    return true;
                }
            }
            state.currentCrawlEp = ep;
            CrawlLog.warn(`第${pad(ep)}集 绕行未生效，继续走常规导航`);
        }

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
    let panelUserClosed = false;   // 用户点 ✕ 主动关掉的面板，渲染自愈时不要偷偷弹回来
    function scheduleRender(results) {
        pendingResults = results;
        if (renderPending) return;
        renderPending = true;
        // ★ 原来只用 requestAnimationFrame 这一个通道，问题有两个：
        //   1) 标签页不可见 / 窗口最小化时 rAF 会被浏览器暂停，回调永不到达；
        //   2) renderPending 一旦置 true 就没人复位，后续每一集的 scheduleRender 全被挡掉，
        //      表现就是「第一次爬取列表一直空着，直到重开一轮才一次性刷出来」。
        // 改成 setTimeout 主通道（不受可见性影响），rAF 仅作对齐刷新的加速通道，
        // 两者都带 renderPending 守卫，先到先渲染、后到直接作废。
        const flush = () => {
            if (!renderPending) return;
            renderPending = false;
            const r = pendingResults;
            pendingResults = null;
            if (!r) return;
            try { renderResults(r); }
            catch (e) { try { console.error('[renderResults]', e); } catch (_) {} }
        };
        try { setTimeout(flush, 0); } catch (e) { flush(); }
        try {
            if (typeof requestAnimationFrame === 'function') requestAnimationFrame(() => { if (renderPending) flush(); });
        } catch (e) {}
    }

    function ensurePanel() {
        let panel = document.getElementById('duanju-panel');
        if (panel) { panelUserClosed = false; return panel; }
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

        panel.querySelector('#duanju-close').onclick = () => { panelUserClosed = true; panel.remove(); };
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
        let list = document.getElementById('duanju-list');
        if (!list) {
            // 面板被页面重渲染冲掉、或用户点过 ✕：原来这里直接 return，
            // 整轮爬取就一条都不显示，非得再点一次「开始」（开头会 ensurePanel）才冒出来。
            if (!panelUserClosed) { try { ensurePanel(); } catch (e) {} }
            list = document.getElementById('duanju-list');
            if (!list) return;
        }
        const summary = document.getElementById('duanju-summary');
        // 先把 URL 列表要用的东西算好；这一步失败也绝不能连累下面的列表渲染
        const nameMap = new Map();
        let m3u8Filename = '—';
        let entryCount = 0;
        try {
            const entries = generateM3u8Entries(results);
            entryCount = entries.length;
            entries.forEach(e => nameMap.set(e.url, e));
            m3u8Filename = results.length ? buildTxtFilename(results, CONFIG.M3U8_OUTPUT_SUFFIX) : '—';
        } catch (e) {
            try { console.error('[renderResults] 条目生成失败:', e); } catch (_) {}
        }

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

        try {
            const m3u8Count = results.filter(r => (r.videos || []).some(isM3u8Url))
                .reduce((s, r) => s + (r.videos || []).filter(isM3u8Url).length, 0);
            const doneEps = results.filter(r => (r.videos || []).some(isM3u8Url)).length;
            if (summary) summary.innerHTML = `
            <span style="color:#4ade80;">✓ ${doneEps}/${results.length}</span> 集抓到 ·
            <span style="color:#22d3ee;">${m3u8Count}</span> 条<br>
            <span style="color:#e4e4e7;">📄 文件名: </span><span style="color:#22d3ee;">${escapeHtml(m3u8Filename)}</span>
            <span style="color:#71717a;">(${entryCount} 行 · ${escapeHtml(CONFIG.M3U8_TXT_FORMAT)})</span>
        `;
        } catch (e) {
            try { console.error('[renderResults] 汇总失败:', e); } catch (_) {}
        }
        persistResults(results, false);
        try { updateLogStatsLabel(); } catch (e) {}
    }

    // 开跑前先铺一层骨架：让用户一眼看到「共 N 集」的列表已就位，
    // 而不是清空后对着半截空面板等第一集跑完。
    function renderSkeleton(eps, dramaTitle) {
        let list = document.getElementById('duanju-list');
        if (!list) {
            if (!panelUserClosed) { try { ensurePanel(); } catch (e) {} }
            list = document.getElementById('duanju-list');
            if (!list) return;
        }
        let html = '';
        for (const ep of eps) {
            html += `<div style="margin-bottom:12px;padding-bottom:10px;border-bottom:1px solid #27272a;">
                <div style="color:#fbbf24;font-weight:bold;">⏳ 第${escapeHtml(String(ep))}集</div>
                <div style="color:#71717a;margin-left:6px;font-size:11px;">等待抓取…</div>
            </div>`;
        }
        list.innerHTML = html;
        const summary = document.getElementById('duanju-summary');
        if (summary) summary.innerHTML = `<span style="color:#a1a1aa;">${escapeHtml(dramaTitle || '')} · 共 ${eps.length} 集 · 正在逐集抓取</span>`;
    }

    let _lastCaughtSig = -1;
    function updateProgress(done, total, resultsMap, tStart) {
        setProgress(done, total);
        // 只要「已抓到的集数」比上次多了就立刻渲染一次：新链接必须马上可见，
        // 不能等 done%3 的那个节流点（前两集常常就是这么被憋掉的）
        const caught = TRACKER.byEp.size;
        const grew = caught !== _lastCaughtSig;
        if (grew) _lastCaughtSig = caught;
        const shouldRender = grew || (done % CONFIG.RENDER_EVERY_N === 0) || (done > total - 3);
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
        // ★ 立刻占位。extractAllEpisodeNumbers 里有 await，原来 isRunning 是在它之后才置 true，
        // 这中间再点一次「开始」会并发出第二个循环：两个循环各清一次列表、各写各的结果，
        // 表现就是第一次点下去像是白跑一趟，第二次点才把缓存里的东西一次性刷出来。
        isRunning = true;
        ensurePanel();
        panelUserClosed = false;
        setStartButtonState(true);
        // 上一轮收尾时的「暂停收集」可能还挂着 2.5 秒的延时复位，这里直接清掉
        TRACKER.paused = false;

        let dramaId = getCurrentDramaId();
        if (!dramaId) {
            CrawlLog.error('当前页面不是剧集页，无法开始');
            setStatus('❌ 当前页面不是剧集页');
            isRunning = false; setStartButtonState(false);
            return;
        }
        // 详情页 URL 里可能还挂着「上一部剧」的 ID（实测出现过 URL=4423 / 选集=3935），
        // 选集容器里的才是本页真正要爬的那部，不一致时以选集为准
        const gridId = getDramaIdFromEpisodeLinks();
        if (gridId && gridId !== dramaId) {
            CrawlLog.warn(`页面剧 ID=${dramaId} 与选集剧 ID=${gridId} 不一致，按选集为准`);
            dramaId = gridId;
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
            setStatus('❌ 未找到剧集列表');
            isRunning = false; setStartButtonState(false);
            return;
        }

        const dramaTitle = extractDramaTitle() || ('短剧' + dramaId);
        const originalEp = getCurrentEpisode();

        state.shouldStop = false;
        CrawlLog.info(`📖 剧名=${dramaTitle} | ID=${dramaId} | 总集数=${eps.length} | 起始集=${originalEp}`);

        if (TRACKER.dramaId !== dramaId) {
            CrawlLog.info(`切换剧集 ${TRACKER.dramaId || '(空)'} → ${dramaId}，清空收集器`);
            TRACKER.byEp.clear();
            TRACKER.dramaId = dramaId;
        } else {
            CrawlLog.debug(`保留已有 m3u8 数据（同剧集 ${dramaId}，共 ${TRACKER.byEp.size} 集已缓存）`);
        }

        // 详情页没有播放器，也就不会有任何 m3u8 请求；先落到第一集的播放地址，
        // 否则整个循环会在第一集上白白等超时。落位本身会新建播放器，故第一集不必再 force 绕行
        let landedFromDetail = false;
        if (!isPlayPage()) {
            const firstPath = buildEpisodePath(dramaId, eps[0]);
            CrawlLog.info(`当前不是播放页，先切到第 ${eps[0]} 集播放地址`);
            forceNavigate(firstPath);
            if (await waitForUrlPath(firstPath, CONFIG.NAV_VERIFY_TIMEOUT_MS)) {
                await sleep(CONFIG.NAV_SETTLE_MS);
                // 光 URL 变过来不算数，得看播放器有没有真的挂上：挂上了说明路由确实重建了播放器，
                // 第一集不必再绕行；没挂上就交回 force 分支去逼一次
                const dl = Date.now() + 1500;
                while (Date.now() < dl && !document.querySelector('.dplayer')) await sleep(80);
                landedFromDetail = !!document.querySelector('.dplayer');
                if (!landedFromDetail) CrawlLog.warn('已切到播放页但播放器未挂载，第 1 集将绕行重建');
            } else {
                CrawlLog.warn('切到播放页失败，将按常规导航继续');
            }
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

        // ★ 先铺骨架再开跑 + 接上「抓到即渲染」：
        // 原来清空列表后什么都不画，第一屏是空白；抓到第一条也不刷新（节流点在第 3 集），
        // 用户盯着十几秒空面板，自然以为「第一次点没反应」。
        _liveResultsMap = resultsMap;
        _lastCaughtSig = -1;
        renderSkeleton(eps, dramaTitle);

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

            // 当前 URL 已经是本集时，播放器不会为同一个地址重新请求 m3u8，
            // 必须让它绕一圈重建播放器（典型场景：用户就停在第 1 集上点开始爬）。
            // 例外：刚从详情页落位过来的第一集，播放器本来就是新建的，不必再绕
            const needForce = currentEpFromUrl() === ep && !(landedFromDetail && ep === eps[0]);
            state.currentCrawlEp = ep;
            const navigated = await navigateToEpisode(dramaId, ep, needForce);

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
            // 回原集只为把播放器还给用户，期间抓到的流不属于任何目标集：
            // 不暂停的话，智能电视式的「切集残留」会把上一集的地址记到原集头上
            TRACKER.paused = true;
            try {
                state.currentCrawlEp = 0;
                CrawlLog.info(`↩ 返回原集第 ${originalEp} 集`);
                await navigateToEpisode(dramaId, originalEp);
            } finally {
                setTimeout(() => { TRACKER.paused = false; }, 2500);
            }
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

        _liveResultsMap = null;
        _lastCaughtSig = -1;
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
        CrawlLog.info(`野果短剧爬取器 v${SCRIPT_VERSION} 已加载 · 自动关闭“${CONFIG.DOWNLOAD_POPUP_TEXT}”：${CONFIG.AUTO_CLOSE_DOWNLOAD_POPUP ? '开启' : '关闭'}`);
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