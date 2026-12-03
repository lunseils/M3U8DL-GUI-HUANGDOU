// ==UserScript==
// @name         57duanju.net / 57cg9.com 爬取
// @namespace    http://tampermonkey.net/
// @version      10.4
// @description  多线程爬取 M3U8，支持当前页抓取、m3u8 嗅探、每视频独立 Referer、右键复制下载地址，生成 Fluent-M3U8 / N_m3u8DL-RE 输入文件；详情页标题+集数范围智能命名
// @author       You
// @match        https://57duanju.net/*
// @match        https://www.57duanju.net/*
// @match        https://57cg9.com/*
// @match        https://www.57cg9.com/*
// @grant        GM_xmlhttpRequest
// @grant        GM_setValue
// @grant        GM_getValue
// @grant        GM_registerMenuCommand
// @connect      57duanju.net
// @connect      www.57duanju.net
// @connect      57cg9.com
// @connect      www.57cg9.com
// @run-at       document-idle
// ==/UserScript==

(function () {
    'use strict';

    // ==================== 配置 ====================
    const CONFIG = {
        LINK_SELECTOR: 'a[href^="/events/"]',
        MAX_ITEMS: 0,
        KEEP_QUERY: true,

        CONCURRENCY: 5,
        WORKER_DELAY: 150,

        DEDUPE_MODE: 'strict',
        SHOW_SKIPPED: true,

        TXT_NAMING: 'title-ep',

        // ★ m3u8 输出格式
        //   'fluent'        → 文件名|m3u8链接|Referer|UA|Cookie|Origin   ← Fluent-M3U8 批量下载（默认）
        //   'n-m3u8dl-re'  → URL --save-name "X" ...                    ← N_m3u8DL-RE --input-file
        //   'url-only'     → 仅 URL
        M3U8_TXT_FORMAT: 'fluent',

        // ★ m3u8 每行字段顺序（仅 'fluent' 格式生效）
        M3U8_FIELDS: ['name', 'url', 'full-request'],
        // ★ 字段分隔符
        M3U8_FIELD_SEP: '#',

        OUTPUT_EXT: '.txt',
        M3U8_OUTPUT_SUFFIX: '_m3u8',
        PAD_WIDTH: 2,

        FILENAME_PREFIX: '',
        FILENAME_SUFFIX: '',
        FILENAME_WITH_DATE: false,

        // ★ 流媒体扩展名（m3u8）
        STREAM_EXT: 'm3u8',
        // ★ 是否启用 m3u8 嗅探
        ENABLE_M3U8: true,
        // ★ 是否启用 Performance API 嗅探
        SNIFF_PERFORMANCE: true,

        SAVE_DIR: 'E:/Downloads',

        EMBED_REFERER: true,
        EMBED_USER_AGENT: true,
        USER_AGENT: 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/154.0.0.0 Safari/537.36 Edg/154.0.0.0',

        EMBED_COOKIE: true,
        EMBED_ORIGIN: true,
        EMBED_CDN_AUTH: false,
        EMBED_TOKEN: false,
        TOKEN_KEYS: ['token', 'access_token', 'authToken', 'auth', 'jwt', 'Authorization'],
    };

    let isRunning = false;

    // ==================== 工具函数 ====================

    function toAbsoluteUrl(href) {
        if (!href) return '';
        if (/^https?:\/\//i.test(href)) return href;
        if (href.startsWith('//')) return location.protocol + href;
        if (href.startsWith('/')) return location.origin + href;
        return location.origin + '/' + href;
    }

    const sleep = ms => new Promise(r => setTimeout(r, ms));

    function escapeHtml(s) {
        return String(s == null ? '' : s).replace(/[&<>"']/g, c => ({
            '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;'
        }[c]));
    }

    function pad(n) { return String(n).padStart(CONFIG.PAD_WIDTH, '0'); }

    function sanitizeFilename(name) {
        if (!name) return 'untitled';
        let s = String(name)
            .replace(/[<>:"/\\|?*\x00-\x1F]/g, '_')
            .replace(/\s+/g, ' ')
            .replace(/^[\s.]+|[\s.]+$/g, '')
            .trim();
        const reserved = /^(CON|PRN|AUX|NUL|COM\d|LPT\d)$/i;
        if (reserved.test(s)) s = '_' + s;
        if (s.length > 80) s = s.slice(0, 80).trim();
        return s || 'untitled';
    }

    function extractEpisodeInfo(text) {
        if (!text) return { start: 0, end: 0 };
        let m = text.match(/第\s*(\d+)\s*[-–~—至到]\s*(\d+)\s*集/);
        if (m) return { start: +m[1], end: +m[2] };
        m = text.match(/第\s*(\d+)\s*集/);
        if (m) return { start: +m[1], end: +m[1] };
        m = text.match(/(\d+)\s*[-–~—至到]\s*(\d+)\s*集/);
        if (m) return { start: +m[1], end: +m[2] };
        m = text.match(/(\d+)\s*集/);
        if (m) return { start: +m[1], end: +m[1] };
        m = text.match(/(\d+)\s*[-–~—至到]\s*(\d+)/);
        if (m) return { start: +m[1], end: +m[2] };
        return { start: 0, end: 0 };
    }

    function extractBaseTitle(title) {
        if (!title) return '';
        const patterns = [
            /第\s*\d+\s*[-–~—至到]\s*\d+\s*集/,
            /第\s*\d+\s*集/,
            /\d+\s*[-–~—至到]\s*\d+\s*集/,
            /\d+\s*集/,
            /\d+\s*[-–~—至到]\s*\d+/,
        ];
        let minIdx = Infinity;
        for (const re of patterns) {
            const m = re.exec(title);
            if (m && m.index < minIdx) minIdx = m.index;
        }
        if (minIdx !== Infinity && minIdx > 0) {
            let base = title.slice(0, minIdx).trim();
            base = base.replace(/[\s\-_·,，。.、:：]+$/, '');
            return base;
        }
        return title.trim();
    }

    function parseDate(text) {
        if (!text) return 0;
        const now = Date.now();
        const y = new Date().getFullYear();
        let m;
        if ((m = text.match(/(\d+)\s*分钟前/)))  return now - +m[1] * 60 * 1000;
        if ((m = text.match(/(\d+)\s*小时前/)))  return now - +m[1] * 3600 * 1000;
        if (text.includes('昨天'))                return now - 86400 * 1000;
        if (text.includes('前天'))                return now - 2 * 86400 * 1000;
        if ((m = text.match(/(\d+)\s*天前/)))    return now - +m[1] * 86400 * 1000;
        if ((m = text.match(/(\d+)\s*月\s*(\d+)\s*日/))) {
            const dt = new Date(y, +m[1] - 1, +m[2]);
            if (dt.getTime() > now + 86400 * 1000) dt.setFullYear(y - 1);
            return dt.getTime();
        }
        return 0;
    }

    function copyToClipboard(text) {
        if (navigator.clipboard && navigator.clipboard.writeText) {
            return navigator.clipboard.writeText(text);
        }
        return new Promise((resolve, reject) => {
            const ta = document.createElement('textarea');
            ta.value = text;
            ta.style.cssText = 'position:fixed;top:-1000px;left:-1000px;opacity:0;';
            document.body.appendChild(ta);
            ta.select();
            try {
                document.execCommand('copy');
                resolve();
            } catch (e) { reject(e); }
            document.body.removeChild(ta);
        });
    }

    /**
     * ★ HTML 实体反转义（关键修复）
     * 防止正则跨越 JSON 边界：把 &quot; 还原成 " 后，正则会在此处正确截断。
     * 顺序：具体实体先处理，&amp; 最后处理（避免误转义 &amp;quot;）。
     */
    function decodeHtmlEntities(s) {
        if (!s) return '';
        return String(s)
            .replace(/&quot;/g, '"')
            .replace(/&#34;/g, '"')
            .replace(/&#39;/g, "'")
            .replace(/&apos;/g, "'")
            .replace(/&lt;/g, '<')
            .replace(/&gt;/g, '>')
            .replace(/&amp;/g, '&');
    }

    // ==================== Cookie / Origin / Token 辅助 ====================

    function getCurrentCookies() {
        try { return document.cookie || ''; } catch { return ''; }
    }

    function getCurrentOrigin() {
        return location.origin;
    }
    function getCdnAuthFieldValue() { return ''; }

    function getCurrentToken() {
        try {
            for (const k of CONFIG.TOKEN_KEYS) {
                const v = localStorage.getItem(k) || sessionStorage.getItem(k);
                if (v) return v;
            }
        } catch (e) {}
        return '';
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
            name:    name || 'video',
            url:     url,
            referer: CONFIG.EMBED_REFERER ? (referer || location.href) : '',
            ua:      CONFIG.EMBED_USER_AGENT ? CONFIG.USER_AGENT : '',
            cookie:  CONFIG.EMBED_COOKIE ? getCurrentCookies() : '',
            'full-request': getFullRequest(url, referer),
            token:   CONFIG.EMBED_TOKEN ? getCurrentToken() : '',
        };
        return (CONFIG.M3U8_FIELDS || ['name', 'url'])
            .map(k => fieldMap[k] != null ? String(fieldMap[k]) : '')
            .join(CONFIG.M3U8_FIELD_SEP || '#');
    }

    // ==================== 媒体类型判断 ====================

    function isM3u8Url(url) {
        return /\.m3u8(?:\?|#|$)/i.test(url || '');
    }

    function getMediaExtPattern() {
        return CONFIG.STREAM_EXT || 'm3u8';
    }

    // ==================== 单条命令构造（供右键使用） ====================

    function buildNM3u8dlreCommand(url, name, referer) {
        const saveDir = CONFIG.SAVE_DIR ? CONFIG.SAVE_DIR.replace(/\\/g, '/') : '';
        const parts = [`N_m3u8DL-RE "${url}"`];
        parts.push(`--save-name "${name || 'video'}"`);
        if (saveDir)                  parts.push(`--save-dir "${saveDir}"`);
        if (CONFIG.EMBED_REFERER)     parts.push(`--referer "${referer || location.href}"`);
        if (CONFIG.EMBED_USER_AGENT)  parts.push(`-H "User-Agent: ${CONFIG.USER_AGENT}"`);
        if (CONFIG.EMBED_COOKIE) {
            const ck = getCurrentCookies();
            if (ck) parts.push(`-H "Cookie: ${ck}"`);
        }
        if (CONFIG.EMBED_ORIGIN)      parts.push(`-H "Origin: ${getCurrentOrigin()}"`);
        return parts.join(' ');
    }

    // ==================== 列表页收集 ====================

    function collectItems() {
        const items = [];
        const seen = new Set();

        document.querySelectorAll(CONFIG.LINK_SELECTOR).forEach(link => {
            const href = link.getAttribute('href');
            if (!href || seen.has(href)) return;
            seen.add(href);

            const url = toAbsoluteUrl(href);
            const titleEl = link.querySelector('h2') || link.querySelector('h3');
            const title = titleEl ? titleEl.textContent.trim() : link.textContent.trim();

            let dateText = '';
            const metaDiv = link.querySelector('div.flex.items-center.flex-wrap.justify-center')
                         || link.querySelector('div[class*="text-xs"]');
            if (metaDiv) {
                for (const span of metaDiv.querySelectorAll('span')) {
                    const t = span.textContent.trim();
                    if (!t || t === '·' || t.startsWith('·')) continue;
                    if (t.startsWith('#')) continue;
                    if (t === '成人AI短剧') continue;
                    dateText = t;
                    break;
                }
            }

            items.push({
                url, title, dateText,
                timestamp: parseDate(dateText),
                epInfo: extractEpisodeInfo(title),
                baseTitle: extractBaseTitle(title),
            });
        });

        return items;
    }

    // ==================== 去重 ====================

    function dedupeByEpisode(items, mode) {
        if (mode === 'off') return { kept: items, skipped: [] };
        const covered = new Set();
        const kept = [];
        const skipped = [];

        for (const item of items) {
            const start = item.epInfo?.start || 0;
            const end   = item.epInfo?.end   || 0;

            if (start <= 0 || end <= 0) { kept.push(item); continue; }

            let hasOverlap = false;
            let fullyContained = true;
            for (let i = start; i <= end; i++) {
                if (covered.has(i)) hasOverlap = true;
                else                fullyContained = false;
            }

            let shouldSkip = false;
            let reason = '';
            if (mode === 'strict' && hasOverlap) {
                shouldSkip = true;
                reason = fullyContained
                    ? `全部集数(${start}-${end})已被覆盖`
                    : `部分集数(${start}-${end})与已爬取重叠`;
            } else if (mode === 'loose' && fullyContained) {
                shouldSkip = true;
                reason = `全部集数(${start}-${end})已被覆盖`;
            }

            if (shouldSkip) skipped.push({ ...item, reason });
            else {
                kept.push(item);
                for (let i = start; i <= end; i++) covered.add(i);
            }
        }
        return { kept, skipped };
    }

    // ==================== 详情页请求 ====================

    function fetchPage(url) {
        return new Promise((resolve, reject) => {
            GM_xmlhttpRequest({
                method: 'GET',
                url,
                timeout: 20000,
                headers: {
                    'User-Agent': navigator.userAgent,
                    'Referer': location.origin + '/',
                    'Accept': 'text/html,application/xhtml+xml,*/*',
                },
                onload: res => {
                    if (res.status >= 200 && res.status < 400) resolve(res.responseText);
                    else reject(new Error('HTTP ' + res.status));
                },
                onerror:   () => reject(new Error('网络错误')),
                ontimeout: () => reject(new Error('超时')),
            });
        });
    }

    // ==================== 详情页标题提取 ====================

    function extractTitleFromHtml(html) {
        if (!html) return '';
        try {
            const doc = new DOMParser().parseFromString(html, 'text/html');

            const cands = [];
            const h1 = doc.querySelector('h1');
            if (h1) cands.push(h1.textContent.trim());
            const h2 = doc.querySelector('h2');
            if (h2) cands.push(h2.textContent.trim());
            const og = doc.querySelector('meta[property="og:title"]');
            if (og) cands.push((og.getAttribute('content') || '').trim());
            if (doc.title) cands.push(doc.title.trim());

            const cleaned = cands
                .filter(Boolean)
                .map(t => t.replace(/\s*[-|_·—]\s*57.*$/i, '').trim())
                .filter(Boolean);

            if (!cleaned.length) return '';

            for (const t of cleaned) {
                const ep = extractEpisodeInfo(t);
                if (ep.start > 0) return t;
            }
            return cleaned[0];
        } catch (e) {
            console.warn('[57duanju] 详情页标题解析失败:', e);
            return '';
        }
    }

    // ==================== 并发工作池 ====================

    async function runWithConcurrency(tasks, limit, onProgress) {
        const results = new Array(tasks.length);
        let nextIndex = 0;
        let done = 0;
        const total = tasks.length;

        async function worker() {
            while (true) {
                const i = nextIndex++;
                if (i >= total) return;
                try {
                    results[i] = await tasks[i]();
                } catch (e) {
                    results[i] = { __error: e };
                } finally {
                    done++;
                    if (onProgress) onProgress(done, total, i);
                }
            }
        }

        const workerCount = Math.max(1, Math.min(limit, total));
        const workers = [];
        for (let k = 0; k < workerCount; k++) workers.push(worker());
        await Promise.all(workers);
        return results;
    }

    // ==================== m3u8 地址提取 ====================

    /**
     * ★ 安全加入 URL：作为第二道防线，剔除 HTML 实体残留、非 m3u8 结果。
     */
    function safeAddM3u8Url(set, raw) {
        if (!raw) return;
        let u = String(raw).trim();

        // 去掉可能残留的 HTML 实体及其后的内容
        u = u.replace(/&(?:quot|#34|#39|apos|lt|gt|amp);[\s\S]*$/i, '');

        // 去掉尾部可能的 JSON 残留字符
        u = u.replace(/["'`{}<>]+$/, '');

        // 必须仍以 .m3u8 (可带 ?query / #hash) 结尾
        if (!/\.m3u8(?:\?[^\s]*)?(?:#\S*)?$/i.test(u)) return;

        set.add(normalize(u));
    }

    function extractM3u8Urls(html) {
        const urls = new Set();
        const EXT = getMediaExtPattern();

        // ★ 关键修复：先做 HTML 实体反转义，再处理 JS 转义。
        //   这样 &quot; 会变成 " ，正则在遇到 " 时会正确停止，不会跨越 JSON 边界。
        const cleaned = decodeHtmlEntities(html)
            .replace(/\\u002F/gi, '/')
            .replace(/\\u0026/gi, '&')
            .replace(/\\\//g, '/');

        let m;

        // 绝对 URL —— 字符类额外排除 { } 作为第二层保险
        const re1 = new RegExp(
            `(?:https?:)?\\/\\/[^\\s"'<>\\\\{}]+?\\.(?:${EXT})(?:\\?[^\\s"'<>\\\\{}]*)?`,
            'gi'
        );
        while ((m = re1.exec(cleaned)) !== null) {
            let u = m[0];
            if (u.startsWith('//')) u = location.protocol + u;
            safeAddM3u8Url(urls, u);
        }

        // 相对路径
        const re2 = new RegExp(
            `["'(\\s](\\/[^\\s"'<>\\\\(){}]+?\\.(?:${EXT})(?:\\?[^\\s"'<>\\\\(){}]*)?)["')\\s]`,
            'gi'
        );
        while ((m = re2.exec(cleaned)) !== null) {
            safeAddM3u8Url(urls, toAbsoluteUrl(m[1]));
        }

        try {
            const doc = new DOMParser().parseFromString(html, 'text/html');

            // video/source/track/a[href]
            doc.querySelectorAll('video, source, track, a[href]').forEach(el => {
                const cands = [
                    el.getAttribute('src'),
                    el.getAttribute('data-src'),
                    el.getAttribute('data-url'),
                    el.getAttribute('data-video'),
                    el.getAttribute('data-m3u8'),
                    el.getAttribute('href'),
                    el.src,
                ];
                cands.forEach(src => {
                    if (!src) return;
                    const re = new RegExp(`\\.(?:${EXT})(\\?|$)`, 'i');
                    if (re.test(src)) safeAddM3u8Url(urls, toAbsoluteUrl(src));
                });
            });

            // 所有属性
            const attrRe = new RegExp(
                `(?:https?:)?\\/\\/[^\\s"'<>]+?\\.(?:${EXT})(?:\\?[^\\s"'<>]*)?`,
                'i'
            );
            doc.querySelectorAll('*').forEach(el => {
                for (const attr of el.attributes || []) {
                    const val = attr.value || '';
                    if (new RegExp(`\\.(?:${EXT})`, 'i').test(val)) {
                        const mm = val.match(attrRe);
                        if (mm) {
                            let u = mm[0];
                            if (u.startsWith('//')) u = location.protocol + u;
                            safeAddM3u8Url(urls, u);
                        }
                    }
                }
            });

            // script 内联
            doc.querySelectorAll('script').forEach(script => {
                const code = (script.textContent || '')
                    .replace(/\\u002F/gi, '/')
                    .replace(/\\u0026/gi, '&')
                    .replace(/\\\//g, '/');

                const varRe = new RegExp(
                    `(?:url|source|src|file|videoUrl|playUrl|m3u8|hls|video|media)\\s*[:=]\\s*["']([^"']+?\\.(?:${EXT})(?:\\?[^"']*)?)["']`,
                    'gi'
                );
                let v;
                while ((v = varRe.exec(code)) !== null)
                    safeAddM3u8Url(urls, toAbsoluteUrl(v[1]));

                const anyRe = new RegExp(
                    `["']((?:https?:)?\\/\\/[^"']+?\\.(?:${EXT})(?:\\?[^"']*)?)["']`,
                    'gi'
                );
                while ((v = anyRe.exec(code)) !== null) {
                    let u = v[1];
                    if (u.startsWith('//')) u = location.protocol + u;
                    safeAddM3u8Url(urls, u);
                }
            });
        } catch (e) {
            console.warn('[57duanju] DOM 解析失败:', e);
        }

        return Array.from(urls);
    }

    function normalize(url) {
        if (!CONFIG.KEEP_QUERY) {
            try { const u = new URL(url); u.search = ''; return u.toString(); }
            catch { return url; }
        }
        return url;
    }

    // ==================== Performance API 嗅探 ====================

    function sniffM3u8FromPerformance() {
        if (!CONFIG.SNIFF_PERFORMANCE || !CONFIG.ENABLE_M3U8) return [];
        const urls = new Set();
        try {
            performance.getEntriesByType('resource').forEach(e => {
                if (!e || !e.name) return;
                if (isM3u8Url(e.name)) urls.add(normalize(e.name));
                if (/\.(?:m3u8|m3u)(?:\?|#|$)/i.test(e.name)) urls.add(normalize(e.name));
            });
        } catch (e) {
            console.warn('[57duanju] Performance API 嗅探失败:', e);
        }
        return Array.from(urls);
    }

    // ==================== 当前页视频提取 ====================

    function extractVideosFromCurrentPage() {
        const urls = new Set();
        const EXT = getMediaExtPattern();
        const extRe = new RegExp(`\\.(?:${EXT})(?:\\?|#|$)`, 'i');

        try {
            extractM3u8Urls(document.documentElement.outerHTML)
                .forEach(u => urls.add(u));
        } catch (e) {
            console.warn('[57duanju] outerHTML 解析失败:', e);
        }

        document.querySelectorAll('video, source, track').forEach(el => {
            const cands = [
                el.currentSrc,
                el.src,
                el.getAttribute('src'),
                el.getAttribute('data-src'),
                el.getAttribute('data-url'),
                el.getAttribute('data-video'),
                el.getAttribute('data-m3u8'),
            ];
            cands.forEach(u => {
                if (!u) return;
                if (u.startsWith('blob:') || u.startsWith('data:')) return;
                if (!extRe.test(u)) return;
                urls.add(normalize(toAbsoluteUrl(u)));
            });
        });

        const urlRe = new RegExp(
            `(?:https?:)?\\/\\/[^\\s"'<>]+?\\.(?:${EXT})(?:\\?[^\\s"'<>]*)?`,
            'i'
        );
        document.querySelectorAll('*').forEach(el => {
            for (const attr of el.attributes || []) {
                const val = attr.value || '';
                if (!val || val.length > 1200) continue;
                if (!extRe.test(val)) continue;
                const mm = val.match(urlRe);
                if (mm) {
                    let u = mm[0];
                    if (u.startsWith('//')) u = location.protocol + u;
                    safeAddM3u8Url(urls, u);
                }
            }
        });

        sniffM3u8FromPerformance().forEach(u => urls.add(u));

        return Array.from(urls);
    }

    function hasCurrentPageVideos() {
        if (document.querySelector('video, source')) return true;
        const EXT = getMediaExtPattern();
        const extRe = new RegExp(`\\.(?:${EXT})(?:\\?|#|$)`, 'i');
        const nodes = document.querySelectorAll('a[href], [data-src], [data-url], [data-video], [data-m3u8]');
        for (const el of nodes) {
            for (const attr of el.attributes || []) {
                if (extRe.test(attr.value || '')) return true;
            }
        }
        if (CONFIG.ENABLE_M3U8 && CONFIG.SNIFF_PERFORMANCE) {
            if (sniffM3u8FromPerformance().length) return true;
        }
        return false;
    }

    function crawlCurrentPageOnly() {
        const videos = extractVideosFromCurrentPage();
        if (!videos.length) {
            alert('当前页面未找到 M3U8 媒体地址。');
            return;
        }

        let pageTitle = (document.title || '').trim();
        pageTitle = pageTitle.replace(/\s*[-|_·—]\s*57.*$/i, '').trim();
        if (!pageTitle) pageTitle = '当前页面';

        const epInfo = extractEpisodeInfo(pageTitle);
        const baseTitle = extractBaseTitle(pageTitle) || pageTitle;

        const result = {
            url: location.href,
            title: pageTitle,
            dateText: '',
            timestamp: Date.now(),
            epInfo,
            baseTitle,
            videos,
        };

        const list = document.getElementById('duanju-list');
        const skList = document.getElementById('duanju-skipped');
        const previewBox = document.getElementById('duanju-preview-box');
        if (list) list.innerHTML = '';
        if (skList) skList.innerHTML = '';
        if (previewBox) { previewBox.style.display = 'none'; previewBox.textContent = ''; }

        renderResults([result], []);

        const m3u8Count = videos.filter(isM3u8Url).length;
        setStatus(`✅ 当前页提取完成 · ${m3u8Count} M3U8 · Referer 使用 ${location.href}`);

        GM_setValue('57duanju_current', JSON.stringify([result]));
        GM_setValue('57duanju_last_result', JSON.stringify({ kept: [result], skipped: [] }));
    }

    // ==================== 剧名推导 ====================

    function deriveDramaTitle(results) {
        const titles = results
            .map(r => (r.baseTitle || '').trim())
            .filter(Boolean);

        if (!titles.length) return '57duanju';

        let common = titles[0];
        for (let i = 1; i < titles.length; i++) {
            let j = 0;
            while (j < common.length && j < titles[i].length && common[j] === titles[i][j]) j++;
            common = common.slice(0, j).trim();
            if (!common) break;
        }
        common = common.replace(/[\s\-_·,，。.、:：]+$/, '');
        if (common && common.length >= 2) return common;

        const freq = new Map();
        titles.forEach(t => freq.set(t, (freq.get(t) || 0) + 1));
        let best = titles[0], bestCount = 0;
        for (const [t, c] of freq) {
            if (c > bestCount) { best = t; bestCount = c; }
        }
        return best
            .replace(/[\s\-_·,，。.、:：]*第?\s*\d+(\s*[-–~—至到]\s*\d+)?\s*集?\s*$/, '')
            .trim() || best;
    }

    function buildTxtFilename(results, suffix = '') {
        const drama = sanitizeFilename(deriveDramaTitle(results));
        const prefix = CONFIG.FILENAME_PREFIX ? sanitizeFilename(CONFIG.FILENAME_PREFIX) + ' ' : '';
        const suffixCfg = CONFIG.FILENAME_SUFFIX ? ' ' + sanitizeFilename(CONFIG.FILENAME_SUFFIX) : '';
        let base = `${prefix}${drama}${suffixCfg}`.trim();

        if (CONFIG.FILENAME_WITH_DATE) {
            const d = new Date();
            const stamp = d.getFullYear()
                + String(d.getMonth() + 1).padStart(2, '0')
                + String(d.getDate()).padStart(2, '0')
                + '_'
                + String(d.getHours()).padStart(2, '0')
                + String(d.getMinutes()).padStart(2, '0');
            base = `${base} ${stamp}`;
        }
        return base + (suffix || '') + CONFIG.OUTPUT_EXT;
    }

    // ==================== 条目生成 ====================

    function generateM3u8Entries(results) {
        const entries = [];

        for (const r of results) {
            const urls = (r.videos || []).filter(isM3u8Url);
            if (!urls.length) continue;

            let seq = 1;
            const pageReferer = r.url || location.href;
            const { start = 0, end = 0 } = r.epInfo || {};
            const hasRange = start > 0 && end >= start;
            const baseTitle = r.baseTitle || '';

            if (urls.length === 1 && hasRange && start !== end) {
                const entry = {
                    url: urls[0], seq,
                    original: `第${pad(start)}-${pad(end)}集`,
                    baseTitle, referer: pageReferer, name: '',
                };
                entry.name = composeName(entry);
                entries.push(entry);
                continue;
            }

            for (let i = 0; i < urls.length; i++) {
                const ep = hasRange ? start + i : 0;
                const entry = {
                    url: urls[i], seq,
                    original: ep > 0 ? `第${pad(ep)}集` : '',
                    baseTitle, referer: pageReferer, name: '',
                };
                entry.name = composeName(entry);
                entries.push(entry);
                seq++;
            }
        }
        return entries;
    }

    function composeName(entry) {
        const base = entry.baseTitle || '';
        const seqName = `第${pad(entry.seq)}集`;
        const epPart = entry.original || seqName;

        switch (CONFIG.TXT_NAMING) {
            case 'sequential':
                return base ? `${base} ${seqName}` : seqName;
            case 'original':
                return epPart;
            case 'title-ep':
            default:
                return base ? `${base} ${epPart}` : epPart;
        }
    }

    // ==================== TXT 内容生成 ====================

    function buildM3u8TxtContent(entries) {
        const saveDir = CONFIG.SAVE_DIR ? CONFIG.SAVE_DIR.replace(/\\/g, '/') : '';
        const fallbackReferer = location.href;

        return entries.map(e => {
            const name = e.name || 'video';
            const referer = e.referer || fallbackReferer;

            switch (CONFIG.M3U8_TXT_FORMAT) {
                case 'n-m3u8dl-re': {
                    const parts = [e.url];
                    parts.push(`--save-name "${name}"`);
                    if (saveDir)                  parts.push(`--save-dir "${saveDir}"`);
                    if (CONFIG.EMBED_REFERER)     parts.push(`--referer "${referer}"`);
                    if (CONFIG.EMBED_USER_AGENT)  parts.push(`-H "User-Agent: ${CONFIG.USER_AGENT}"`);
                    if (CONFIG.EMBED_COOKIE) {
                        const ck = getCurrentCookies();
                        if (ck) parts.push(`-H "Cookie: ${ck}"`);
                    }
                    if (CONFIG.EMBED_ORIGIN)      parts.push(`-H "Origin: ${getCurrentOrigin()}"`);
                    return parts.join(' ');
                }
                case 'url-only':
                    return e.url;
                case 'fluent':
                default:
                    return buildM3u8Line(name, e.url, referer);
            }
        }).join('\n');
    }

    // ==================== 右键菜单 ====================

    function ensureContextMenu() {
        let menu = document.getElementById('duanju-ctxmenu');
        if (menu) return menu;
        menu = document.createElement('div');
        menu.id = 'duanju-ctxmenu';
        menu.style.cssText = `
            position: fixed; z-index: 2147483647;
            background: #27272a; color: #e4e4e7;
            border: 1px solid #3f3f46; border-radius: 6px;
            padding: 4px 0; min-width: 240px;
            box-shadow: 0 10px 30px rgba(0,0,0,0.65);
            font: 12px/1.5 ui-monospace, SFMono-Regular, Menlo, monospace;
            display: none;
            user-select: none;
        `;
        document.body.appendChild(menu);

        document.addEventListener('click', () => { menu.style.display = 'none'; }, true);
        document.addEventListener('contextmenu', (e) => {
            if (!e.target.closest('#duanju-ctxmenu')) menu.style.display = 'none';
        }, true);
        document.addEventListener('scroll', () => { menu.style.display = 'none'; }, true);
        window.addEventListener('blur', () => { menu.style.display = 'none'; });
        document.addEventListener('keydown', (e) => {
            if (e.key === 'Escape') menu.style.display = 'none';
        });
        return menu;
    }

    function showContextMenu(x, y, items) {
        const menu = ensureContextMenu();
        menu.innerHTML = items.map((it, i) => `
            <div class="duanju-ctx-item" data-idx="${i}"
                 style="padding:6px 14px;cursor:pointer;white-space:nowrap;display:flex;align-items:center;gap:6px;">
                ${escapeHtml(it.label)}
            </div>
        `).join('');
        menu.style.display = 'block';
        menu.style.left = '0px';
        menu.style.top = '0px';
        const rect = menu.getBoundingClientRect();
        let left = x, top = y;
        if (left + rect.width > window.innerWidth - 4)  left = window.innerWidth - rect.width - 8;
        if (top + rect.height > window.innerHeight - 4) top = window.innerHeight - rect.height - 8;
        if (left < 4) left = 4;
        if (top < 4)  top = 4;
        menu.style.left = left + 'px';
        menu.style.top = top + 'px';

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
        const items = [
            {
                label: '📋 复制 m3u8 地址',
                onClick: () => copyToClipboard(url).then(() => setStatus('✅ 已复制 m3u8 地址')),
            },
            {
                label: '📋 复制文件名',
                onClick: () => copyToClipboard(filename).then(() => setStatus('✅ 已复制文件名')),
            },
            {
                label: '📋 复制「文件名|地址」',
                onClick: () => copyToClipboard(`${filename}|${url}`).then(() => setStatus('✅ 已复制 文件名|地址')),
            },
            {
                label: '📋 复制 Fluent-M3U8 条目（含 Referer/UA/Cookie/Origin）',
                onClick: () => copyToClipboard(buildM3u8Line(name, url, referer))
                    .then(() => setStatus('✅ 已复制 Fluent-M3U8 条目')),
            },
            {
                label: '📋 复制 N_m3u8DL-RE 命令（含 Cookie/Origin）',
                onClick: () => copyToClipboard(buildNM3u8dlreCommand(url, name, referer))
                    .then(() => setStatus('✅ 已复制 N_m3u8DL-RE 命令')),
            },
            {
                label: '📋 复制 ffmpeg 命令',
                onClick: () => {
                    const ck = getCurrentCookies();
                    const hdrs = [
                        `Referer: ${referer}`,
                        `Origin: ${getCurrentOrigin()}`,
                        ck ? `Cookie: ${ck}` : ''
                    ].filter(Boolean).join('\\r\\n');
                    const cmd = `ffmpeg -headers "${hdrs}\\r\\n" -user_agent "${CONFIG.USER_AGENT}" -i "${url}" -c copy -bsf:a aac_adtstoasc "${name}.mp4"`;
                    copyToClipboard(cmd).then(() => setStatus('✅ 已复制 ffmpeg 命令'));
                },
            },
            {
                label: '🌐 在新标签页打开地址',
                onClick: () => { window.open(url, '_blank'); },
            },
            {
                label: '📄 打开详情页',
                onClick: () => { window.open(referer, '_blank'); },
            },
        ];
        return items;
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

    // ==================== UI 面板 ====================

    let renderPending = false;
    let pendingResults = null;
    let pendingSkipped = null;

    function scheduleRender(results, skipped) {
        pendingResults = results;
        pendingSkipped = skipped;
        if (renderPending) return;
        renderPending = true;
        requestAnimationFrame(() => {
            renderPending = false;
            if (pendingResults) renderResults(pendingResults, pendingSkipped);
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
                <b style="color:#fff;font-size:13px;">⚡ 57短剧 · Fluent-M3U8 三字段</b>
                <button id="duanju-close" style="padding:3px 10px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:4px;">✕</button>
            </div>

            <div style="margin-bottom:10px;display:flex;align-items:center;flex-wrap:wrap;gap:8px;">
                <button id="duanju-start" style="
                    padding:8px 18px;cursor:pointer;background:#2563eb;color:#fff;
                    border:none;border-radius:6px;font-weight:bold;font-size:13px;
                ">🚀 开始爬取</button>
                <button id="duanju-current" style="
                    padding:8px 18px;cursor:pointer;background:#7c3aed;color:#fff;
                    border:none;border-radius:6px;font-weight:bold;font-size:13px;
                " title="直接提取当前页面上的 M3U8（含 Performance API 嗅探）">🎬 抓取当前页视频</button>
                <label style="color:#a1a1aa;font-size:11px;display:flex;align-items:center;gap:4px;">
                    并发数:
                    <input id="duanju-concurrency" type="number" min="1" max="30" value="${CONFIG.CONCURRENCY}"
                           style="width:48px;background:#27272a;border:1px solid #3f3f46;color:#e4e4e7;border-radius:4px;padding:2px 5px;font:inherit;">
                </label>
                <label style="color:#a1a1aa;font-size:11px;display:flex;align-items:center;gap:4px;">
                    间隔(ms):
                    <input id="duanju-delay" type="number" min="0" max="5000" step="50" value="${CONFIG.WORKER_DELAY}"
                           style="width:60px;background:#27272a;border:1px solid #3f3f46;color:#e4e4e7;border-radius:4px;padding:2px 5px;font:inherit;">
                </label>
                <label style="color:#a1a1aa;font-size:11px;display:flex;align-items:center;gap:4px;"
                       title="勾选后，每条视频的 referer 使用其所在页面 URL">
                    <input id="duanju-referer" type="checkbox" ${CONFIG.EMBED_REFERER ? 'checked' : ''}>
                    Referer
                </label>
                <label style="color:#a1a1aa;font-size:11px;"><input id="duanju-cdnauth" type="checkbox" ${CONFIG.EMBED_CDN_AUTH ? 'checked' : ''}> x-cdn-auth</label>
                <label style="color:#a1a1aa;font-size:11px;display:flex;align-items:center;gap:4px;">
                    <input id="duanju-ua" type="checkbox" ${CONFIG.EMBED_USER_AGENT ? 'checked' : ''}>
                    UA
                </label>
                <label style="color:#a1a1aa;font-size:11px;display:flex;align-items:center;gap:4px;"
                       title="启用 m3u8 地址嗅探（含 Performance API）">
                    <input id="duanju-m3u8" type="checkbox" ${CONFIG.ENABLE_M3U8 ? 'checked' : ''}>
                    M3U8 嗅探
                </label>
                <label style="color:#a1a1aa;font-size:11px;display:flex;align-items:center;gap:4px;"
                       title="把当前页 document.cookie 写入 m3u8 行">
                    <input id="duanju-cookie" type="checkbox" ${CONFIG.EMBED_COOKIE ? 'checked' : ''}>
                    Cookie
                </label>
                <label style="color:#a1a1aa;font-size:11px;display:flex;align-items:center;gap:4px;"
                       title="把 location.origin 写入 m3u8 行">
                    <input id="duanju-origin" type="checkbox" ${CONFIG.EMBED_ORIGIN ? 'checked' : ''}>
                    Origin
                </label>
                <label style="color:#a1a1aa;font-size:11px;display:flex;align-items:center;gap:4px;"
                       title="从 localStorage/sessionStorage 抓 token 写入 m3u8 行">
                    <input id="duanju-token" type="checkbox" ${CONFIG.EMBED_TOKEN ? 'checked' : ''}>
                    Token
                </label>
                <span id="duanju-start-hint" style="color:#71717a;font-size:11px;flex-basis:100%;">
                    点击按钮开始扫描当前列表页
                </span>
            </div>

            <div style="margin-bottom:10px;display:flex;align-items:center;gap:8px;flex-wrap:wrap;">
                <label style="color:#a1a1aa;font-size:11px;display:flex;align-items:center;gap:4px;flex:1;min-width:280px;">
                    保存目录:
                    <input id="duanju-savedir" type="text" value="${CONFIG.SAVE_DIR}"
                           placeholder="E:/Downloads"
                           style="flex:1;background:#27272a;border:1px solid #3f3f46;color:#e4e4e7;border-radius:4px;padding:4px 8px;font:inherit;">
                </label>
                <label style="color:#a1a1aa;font-size:11px;display:flex;align-items:center;gap:4px;"
                       title="m3u8 输出格式">
                    M3U8 格式:
                    <select id="duanju-m3u8-format"
                            style="background:#27272a;border:1px solid #3f3f46;color:#e4e4e7;border-radius:4px;padding:3px 6px;font:inherit;">
                        <option value="fluent" ${CONFIG.M3U8_TXT_FORMAT === 'fluent' ? 'selected' : ''}>Fluent-M3U8（多字段）</option>
                        <option value="n-m3u8dl-re" ${CONFIG.M3U8_TXT_FORMAT === 'n-m3u8dl-re' ? 'selected' : ''}>N_m3u8DL-RE（URL --参数）</option>
                        <option value="url-only" ${CONFIG.M3U8_TXT_FORMAT === 'url-only' ? 'selected' : ''}>仅 URL</option>
                    </select>
                </label>
            </div>

            <div style="display:flex;gap:6px;flex-wrap:wrap;margin-bottom:10px;">
                <button id="duanju-copy-m3u8" style="padding:6px 16px;cursor:pointer;background:#0891b2;color:#fff;border:none;border-radius:5px;font-weight:bold;font-size:12px;box-shadow:0 0 0 1px #22d3ee inset;">📋 复制 m3u8</button>
                <button id="duanju-preview" style="padding:5px 12px;cursor:pointer;background:#3f3f46;color:#e4e4e7;border:none;border-radius:5px;">预览</button>
            </div>

            <div id="duanju-status" style="color:#a1a1aa;margin-bottom:6px;">就绪，等待开始</div>
            <div id="duanju-progress" style="display:none;margin-bottom:10px;">
                <div style="height:6px;background:#27272a;border-radius:3px;overflow:hidden;">
                    <div id="duanju-progress-bar" style="height:100%;width:0%;background:linear-gradient(90deg,#2563eb,#16a34a);transition:width 0.25s;"></div>
                </div>
            </div>
            <div id="duanju-summary" style="margin-bottom:10px;color:#a1a1aa;"></div>
            <div id="duanju-list"></div>
            <div id="duanju-skipped-title" style="color:#f59e0b;margin:14px 0 6px;display:none;">🗑️ 已跳过的重复条目</div>
            <div id="duanju-skipped"></div>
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

        panel.querySelector('#duanju-close').onclick = () => panel.remove();
        panel.querySelector('#duanju-start').onclick = () => startCrawl();

        panel.querySelector('#duanju-current').onclick = () => {
            try {
                setStatus('正在扫描当前页面的 M3U8 ...');
                setTimeout(() => {
                    try {
                        crawlCurrentPageOnly();
                    } catch (e) {
                        console.error('[57duanju] 当前页提取失败:', e);
                        setStatus('❌ 当前页提取失败: ' + e.message);
                        alert('当前页提取失败: ' + e.message);
                    }
                }, 0);
            } catch (e) {
                console.error(e);
                alert('当前页提取失败: ' + e.message);
            }
        };

        panel.querySelector('#duanju-referer').onchange = (e) => {
            CONFIG.EMBED_REFERER = e.target.checked;
        };
        panel.querySelector('#duanju-ua').onchange = (e) => {
            CONFIG.EMBED_USER_AGENT = e.target.checked;
        };
        panel.querySelector('#duanju-m3u8').onchange = (e) => {
            CONFIG.ENABLE_M3U8 = e.target.checked;
            setStatus(CONFIG.ENABLE_M3U8 ? '✅ 已启用 M3U8 嗅探' : '⏸ 已关闭 M3U8 嗅探');
        };
        panel.querySelector('#duanju-cookie').onchange = (e) => {
            CONFIG.EMBED_COOKIE = e.target.checked;
            setStatus(CONFIG.EMBED_COOKIE ? '✅ 已启用 Cookie 写入' : '⏸ 已关闭 Cookie 写入');
        };
        panel.querySelector('#duanju-origin').onchange = (e) => {
            CONFIG.EMBED_ORIGIN = e.target.checked;
        panel.querySelector('#duanju-cdnauth').onchange = (e) => { CONFIG.EMBED_CDN_AUTH = e.target.checked; };
            setStatus(CONFIG.EMBED_ORIGIN ? '✅ 已启用 Origin 写入' : '⏸ 已关闭 Origin 写入');
        };
        panel.querySelector('#duanju-token').onchange = (e) => {
            CONFIG.EMBED_TOKEN = e.target.checked;
            setStatus(CONFIG.EMBED_TOKEN ? '✅ 已启用 Token 写入' : '⏸ 已关闭 Token 写入');
        };
        panel.querySelector('#duanju-savedir').oninput = (e) => {
            CONFIG.SAVE_DIR = e.target.value.trim();
        };
        panel.querySelector('#duanju-m3u8-format').onchange = (e) => {
            CONFIG.M3U8_TXT_FORMAT = e.target.value;
            const names = {
                'fluent': 'Fluent-M3U8（多字段）',
                'n-m3u8dl-re': 'N_m3u8DL-RE（URL --参数）',
                'url-only': '仅 URL'
            };
            setStatus('✅ m3u8 格式已切换为: ' + (names[CONFIG.M3U8_TXT_FORMAT] || CONFIG.M3U8_TXT_FORMAT));
        };

        panel.querySelector('#duanju-copy-m3u8').onclick = () => {
            const results = JSON.parse(GM_getValue('57duanju_current', '[]'));
            if (!results.length) { alert('还没有爬取结果，请先点击「开始爬取」或「抓取当前页视频」'); return; }
            const entries = generateM3u8Entries(results);
            if (!entries.length) { alert('没有可导出的 M3U8 地址'); return; }
            copyToClipboard(buildM3u8TxtContent(entries))
                .then(() => flashBtn('#duanju-copy-m3u8', '📋 复制 m3u8', '✓ 已复制'));
        };

        panel.querySelector('#duanju-preview').onclick = () => {
            const box = panel.querySelector('#duanju-preview-box');
            if (box.style.display === 'block') { box.style.display = 'none'; return; }
            const results = JSON.parse(GM_getValue('57duanju_current', '[]'));

            const m3u8Name  = buildTxtFilename(results, CONFIG.M3U8_OUTPUT_SUFFIX);
            const m3u8Content  = buildM3u8TxtContent(generateM3u8Entries(results));

            box.textContent =
                `[保存目录] ${CONFIG.SAVE_DIR}\n` +
                `[Referer] ${CONFIG.EMBED_REFERER ? '逐条写入（视频所在页 URL）' : '未启用'}\n` +
                `[M3U8 嗅探] ${CONFIG.ENABLE_M3U8 ? '已启用' : '已关闭'}\n` +
                `[M3U8 格式] ${CONFIG.M3U8_TXT_FORMAT}\n` +
                `[M3U8 字段] ${(CONFIG.M3U8_FIELDS || []).join(CONFIG.M3U8_FIELD_SEP || '#')}\n` +
                `[Cookie] ${CONFIG.EMBED_COOKIE ? '已启用' : '未启用'} · [Origin] ${CONFIG.EMBED_ORIGIN ? '已启用' : '未启用'} · [Token] ${CONFIG.EMBED_TOKEN ? '已启用' : '未启用'}\n\n` +
                `━━━━━━━━━━ m3u8 (${CONFIG.M3U8_TXT_FORMAT}) ━━━━━━━━━━\n` +
                `[文件名] ${m3u8Name}\n\n` +
                (m3u8Content || '(空)');
            box.style.display = 'block';
        };

        return panel;
    }

    function flashBtn(sel, orig, temp) {
        const btn = document.querySelector(sel);
        if (!btn) return;
        const old = btn.textContent;
        btn.textContent = temp;
        setTimeout(() => btn.textContent = orig || old, 1800);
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
        const pct = total > 0 ? Math.round(done * 100 / total) : 0;
        bar.style.width = pct + '%';
    }

    function hideProgress() {
        const wrap = document.getElementById('duanju-progress');
        if (wrap) wrap.style.display = 'none';
    }

    function setStartButtonState(running) {
        const btn = document.getElementById('duanju-start');
        const cur = document.getElementById('duanju-current');
        const hint = document.getElementById('duanju-start-hint');
        const concIn = document.getElementById('duanju-concurrency');
        const delayIn = document.getElementById('duanju-delay');
        if (!btn) return;
        if (running) {
            btn.disabled = true;
            btn.textContent = '⏳ 爬取中...';
            btn.style.background = '#525252';
            btn.style.cursor = 'not-allowed';
            if (cur) { cur.disabled = true; cur.style.opacity = '0.5'; cur.style.cursor = 'not-allowed'; }
            if (concIn) concIn.disabled = true;
            if (delayIn) delayIn.disabled = true;
            if (hint) hint.textContent = '正在并发请求详情页，请勿关闭页面';
        } else {
            btn.disabled = false;
            btn.textContent = '🚀 开始爬取';
            btn.style.background = '#2563eb';
            btn.style.cursor = 'pointer';
            if (cur) { cur.disabled = false; cur.style.opacity = '1'; cur.style.cursor = 'pointer'; }
            if (concIn) concIn.disabled = false;
            if (delayIn) delayIn.disabled = false;
            if (hint) hint.textContent = '点击按钮开始扫描当前列表页';
        }
    }

    function renderResults(results, skipped) {
        const list = document.getElementById('duanju-list');
        const panel = document.getElementById('duanju-panel');
        const summary = document.getElementById('duanju-summary');
        const skTitle = document.getElementById('duanju-skipped-title');
        const skList = document.getElementById('duanju-skipped');
        if (!list || !panel) return;

        const allEntries = generateM3u8Entries(results);
        const nameMap = new Map();
        allEntries.forEach(e => nameMap.set(e.url, e));

        const m3u8Filename  = results.length ? buildTxtFilename(results, CONFIG.M3U8_OUTPUT_SUFFIX) : '—';

        let html = '';
        results.forEach((r, i) => {
            html += `<div style="margin-bottom:12px;padding-bottom:10px;border-bottom:1px solid #27272a;">`;

            const urls = (r.videos || []).filter(isM3u8Url);
            const names = urls.map(u => nameMap.get(u)?.name || '').filter(Boolean);
            const displayName = names[0] || r.title;

            html += `<div style="color:#fbbf24;font-weight:bold;">[${i + 1}] ${escapeHtml(displayName)}${names.length > 1 ? ` 等 ${names.length} 个` : ''}</div>`;
            html += `<div style="color:#71717a;font-size:11px;margin:3px 0;">
                        ${escapeHtml(r.dateText || '时间未知')} ·
                        <a href="${escapeHtml(r.url)}" target="_blank" style="color:#60a5fa;text-decoration:none;">详情页</a>
                        <span style="color:#22d3ee;margin-left:6px;">↳ Referer: ${escapeHtml(r.url || location.href)}</span>
                     </div>`;
            html += `<div style="color:#a1a1aa;font-size:11px;margin-bottom:4px;">原: ${escapeHtml(r.title)}${r.epInfo && r.epInfo.start ? ` <span style="color:#f472b6;">[范围 ${r.epInfo.start}-${r.epInfo.end}]</span>` : ''}</div>`;

            const renderRow = (v) => {
                const entry = nameMap.get(v);
                const nm = entry ? entry.name + '.ts' : 'video.ts';
                const referer = (entry && entry.referer) || r.url || location.href;
                return `<div class="duanju-video-row"
                             data-video-url="${escapeHtml(v)}"
                             data-video-name="${escapeHtml(entry ? entry.name : 'video')}"
                             data-video-referer="${escapeHtml(referer)}"
                             title="右键可复制下载地址"
                             style="margin-left:6px;word-break:break-all;cursor:context-menu;padding:2px 4px;border-radius:4px;">
                        <span style="color:#22d3ee;font-weight:bold;">${escapeHtml(nm)}</span>
                        <span style="color:#22d3ee;font-size:10px;margin-left:4px;">[M3U8]</span>
                        <div style="color:#4ade80;margin-left:6px;">${escapeHtml(v)}</div>
                     </div>`;
            };

            if (urls.length) {
                html += `<div style="color:#0891b2;font-size:11px;margin:6px 0 2px;">📡 M3U8 (${escapeHtml(CONFIG.M3U8_TXT_FORMAT)})</div>`;
                urls.forEach(v => { html += renderRow(v); });
            }
            if (!urls.length) {
                html += `<div style="color:#f87171;margin-left:6px;">
                            未找到 M3U8 地址${r.error ? ' (' + escapeHtml(r.error) + ')' : ''}
                         </div>`;
            }
            html += `</div>`;
        });

        list.innerHTML = html;

        const m3u8Count = results.reduce((s, r) => s + (r.videos || []).filter(isM3u8Url).length, 0);
        const skipCount = skipped ? skipped.length : 0;
        const m3u8Entries  = generateM3u8Entries(results);

        summary.innerHTML = `
            <span style="color:#4ade80;">✓ ${results.length}</span> 保留 ·
            <span style="color:#f59e0b;">⊘ ${skipCount}</span> 跳过 ·
            <span style="color:#22d3ee;">${m3u8Count}</span> M3U8<br>
            <span style="color:#e4e4e7;">📄 m3u8: </span><span style="color:#22d3ee;">${escapeHtml(m3u8Filename)}</span>
            <span style="color:#71717a;">(${m3u8Entries.length} 行 · ${escapeHtml(CONFIG.M3U8_TXT_FORMAT)})</span>
            ${CONFIG.SAVE_DIR ? `<br><span style="color:#e4e4e7;">📁 保存到: </span><span style="color:#fbbf24;">${escapeHtml(CONFIG.SAVE_DIR)}</span>` : ''}
            <br><span style="color:#e4e4e7;">🔗 Referer: </span><span style="color:#22d3ee;">逐条写入（视频所在页 URL）</span>
            <br><span style="color:#a78bfa;">🖱️ 提示: 右键任意视频可复制下载地址/命令</span>
        `;

        if (CONFIG.SHOW_SKIPPED && skipped && skipped.length) {
            skTitle.style.display = 'block';
            skList.innerHTML = skipped.map((s, i) => `
                <div style="margin-bottom:6px;padding:6px 8px;background:#27272a;border-radius:6px;border-left:3px solid #f59e0b;">
                    <div style="color:#fbbf24;">[${i + 1}] ${escapeHtml(s.title)}</div>
                    <div style="color:#a1a1aa;font-size:11px;">${escapeHtml(s.dateText || '时间未知')} · ${escapeHtml(s.reason || '重复')}
                        · <a href="${escapeHtml(s.url)}" target="_blank" style="color:#60a5fa;text-decoration:none;">详情页</a>
                    </div>
                </div>
            `).join('');
        } else {
            skTitle.style.display = 'none';
            skList.innerHTML = '';
        }

        GM_setValue('57duanju_current', JSON.stringify(results));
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

        if (!isListPage()) {
            setStatus('❌ 当前页面没有可爬取的剧集列表（可尝试「🎬 抓取当前页视频」）');
            alert('当前页面没有找到剧集条目。\n\n如果当前页本身含有视频（如详情页），请点击「🎬 抓取当前页视频」。');
            return;
        }

        const concIn = document.getElementById('duanju-concurrency');
        const delayIn = document.getElementById('duanju-delay');
        const dirIn = document.getElementById('duanju-savedir');
        const concurrency = Math.max(1, Math.min(30, parseInt(concIn?.value || CONFIG.CONCURRENCY, 10) || 1));
        const workerDelay = Math.max(0, Math.min(5000, parseInt(delayIn?.value || CONFIG.WORKER_DELAY, 10) || 0));

        if (dirIn) CONFIG.SAVE_DIR = dirIn.value.trim();

        isRunning = true;
        setStartButtonState(true);
        setStatus(`正在扫描列表页（并发 ${concurrency}）...`);

        const list = document.getElementById('duanju-list');
        const skList = document.getElementById('duanju-skipped');
        const summary = document.getElementById('duanju-summary');
        const previewBox = document.getElementById('duanju-preview-box');
        if (list) list.innerHTML = '';
        if (skList) skList.innerHTML = '';
        if (summary) summary.innerHTML = '';
        if (previewBox) { previewBox.style.display = 'none'; previewBox.textContent = ''; }

        try {
            const rawItems = collectItems();
            if (!rawItems.length) {
                setStatus('❌ 未找到剧集条目');
                return;
            }

            rawItems.sort((a, b) => a.timestamp - b.timestamp);

            const { kept, skipped } = dedupeByEpisode(rawItems, CONFIG.DEDUPE_MODE);
            console.log(`[57duanju] 去重：保留 ${kept.length}，跳过 ${skipped.length}`);

            const total = kept.length;
            const maxCount = CONFIG.MAX_ITEMS > 0 ? Math.min(CONFIG.MAX_ITEMS, total) : total;

            setStatus(`共 ${rawItems.length} 条，去重后爬取 ${maxCount} 条（并发 ${concurrency}）`);
            setProgress(0, maxCount);

            const results = new Array(maxCount).fill(null);

            const tasks = [];
            for (let i = 0; i < maxCount; i++) {
                const idx = i;
                const item = kept[i];

                tasks.push(async () => {
                    let videos = [];
                    let error = null;
                    let pageTitle = item.title;
                    let epInfo = item.epInfo;
                    let baseTitle = item.baseTitle;

                    try {
                        const html = await fetchPage(item.url);
                        videos = extractM3u8Urls(html);

                        const detailTitle = extractTitleFromHtml(html);
                        if (detailTitle) {
                            pageTitle = detailTitle;
                            epInfo = extractEpisodeInfo(detailTitle);
                            baseTitle = extractBaseTitle(detailTitle) || detailTitle;
                        }
                    } catch (e) {
                        error = e.message;
                        console.warn('[57duanju] 请求失败:', item.url, e);
                    }

                    const rec = { ...item, title: pageTitle, epInfo, baseTitle, videos, error };
                    results[idx] = rec;

                    const m3u8n = videos.filter(isM3u8Url).length;
                    console.log(
                        `[57duanju] ${idx + 1}/${maxCount} ${pageTitle}  (referer=${item.url}) · ` +
                        `范围=${epInfo && epInfo.start ? `${epInfo.start}-${epInfo.end}` : '无'} · M3U8=${m3u8n}`
                    );
                    if (videos.length) videos.forEach(v => console.log('  →', v));

                    if (workerDelay > 0) await sleep(workerDelay);
                    return rec;
                });
            }

            await runWithConcurrency(tasks, concurrency, (done, tot) => {
                setProgress(done, tot);
                const filtered = results.filter(Boolean);
                scheduleRender(filtered, skipped);
                const m3u8n = filtered.reduce((s, r) => s + (r.videos || []).filter(isM3u8Url).length, 0);
                setStatus(`进行中 ${done}/${tot} · 并发 ${concurrency} · M3U8=${m3u8n}`);
            });

            const finalResults = results.filter(Boolean);
            renderResults(finalResults, skipped);

            const m3u8n = finalResults.reduce((s, r) => s + (r.videos || []).filter(isM3u8Url).length, 0);
            setStatus(`✅ 完成 · ${finalResults.length} 保留 · ${skipped.length} 跳过 · M3U8=${m3u8n}`);

            GM_setValue('57duanju_last_result', JSON.stringify({ kept: finalResults, skipped }));
        } catch (e) {
            console.error('[57duanju] 主流程出错', e);
            setStatus('❌ 出错: ' + e.message);
        } finally {
            isRunning = false;
            setStartButtonState(false);
            hideProgress();
        }
    }

    // ==================== 启动 ====================

    function isListPage() {
        return document.querySelectorAll(CONFIG.LINK_SELECTOR).length >= 2;
    }

    function boot() {
        ensurePanel();
        const listOk = isListPage();
        const videoOk = hasCurrentPageVideos();

        const hint = document.getElementById('duanju-start-hint');
        const btn = document.getElementById('duanju-start');

        if (!listOk && !videoOk) {
            if (hint) hint.textContent = '⚠️ 当前页面似乎不是列表页，请切换到首页/分类页';
            if (btn) btn.style.background = '#7f1d1d';
            setStatus('就绪（未检测到列表或媒体）');
        } else if (!listOk && videoOk) {
            if (hint) hint.textContent = '💡 当前页非列表页，但检测到媒体 → 点击「🎬 抓取当前页视频」';
            if (btn) btn.style.background = '#7f1d1d';
            setStatus('检测到当前页含媒体，可直接抓取');
        } else if (listOk && videoOk) {
            if (hint) hint.textContent = '✅ 列表页 + 当前页含媒体 → 两种方式都可使用';
            setStatus('就绪，可「开始爬取」或「抓取当前页视频」');
        } else {
            if (hint) hint.textContent = '点击按钮开始扫描当前列表页';
            setStatus('就绪，点击「开始爬取」启动');
        }
    }

    GM_registerMenuCommand('🎬 抓取当前页视频（含 m3u8 嗅探）', () => {
        ensurePanel();
        try {
            crawlCurrentPageOnly();
        } catch (e) {
            console.error(e);
            alert('当前页提取失败: ' + e.message);
        }
    });

    GM_registerMenuCommand('🚀 打开面板 / 开始爬取', () => {
        ensurePanel();
        if (isListPage()) startCrawl();
        else alert('当前页面没有可爬取的剧集列表，可尝试「🎬 抓取当前页视频」');
    });

    if (document.readyState === 'complete' || document.readyState === 'interactive') {
        boot();
    } else {
        window.addEventListener('DOMContentLoaded', boot);
    }
})();