// ==UserScript==
// @name         短剧站去广告（不干扰取链）
// @namespace    https://github.com/M3U8DL/userscripts
// @version      2.2.0
// @description  彻底隐藏短剧站广告位、下载诱导、悬浮窗、SSP 广告槽；只改样式与点「关闭/继续」，不拦网络、不删节点、不动播放器与选集，保证抓链结果与数据格式完全不变。v2.1 起支持按「品牌词」认站：站点挂到中转 / CDN 域名（hgai53.com、*.cloudfront.net 等）时，站点专属规则仍然生效。
// @author       M3U8DL
// @match        *://2048ai.vip/*
// @match        *://*.2048ai.vip/*
// @match        *://57duanju.net/*
// @match        *://*.57duanju.net/*
// @match        *://57cg9.com/*
// @match        *://57chigua.co/*
// @match        *://*.57chigua.co/*
// @match        *://*.57cg9.com/*
// @match        *://yeguodj.com/*
// @match        *://*.yeguodj.com/*
// @match        *://*.agvibdto.cc/*
// @match        *://*.jtzatly.cn/*
// @match        *://youzidj.com/*
// @match        *://*.youzidj.com/*
// @match        *://yzdju.cc/*
// @match        *://*.yzdju.cc/*
// @match        *://chengguodj.com/*
// @match        *://*.chengguodj.com/*
// @match        *://*.vraufytk.cc/*
// @match        *://liz01.com/*
// @match        *://liz02.com/*
// @match        *://liz03.com/*
// @match        *://liz04.com/*
// @match        *://liz05.com/*
// @match        *://liz06.com/*
// @match        *://liz07.com/*
// @match        *://liz08.com/*
// @match        *://*.liz01.com/*
// @match        *://*.liz02.com/*
// @match        *://*.liz03.com/*
// @match        *://*.lzweifwfs.cc/*
// @match        *://xjdj01.com/*
// @match        *://*.xjdj01.com/*
// @match        *://xjduanju.com/*
// @match        *://*.xjduanju.com/*
// @match        *://huangguoai.com/*
// @match        *://*.huangguoai.com/*
// @match        *://huangguoac.com/*
// @match        *://*.huangguoac.com/*
// @match        *://*.qxeylvrkf.cc/*
// @match        *://aihuangdou.com/*
// @match        *://*.aihuangdou.com/*
// @match        *://hgaihub.com/*
// @match        *://*.hgaihub.com/*
// @match        *://17rip.com/*
// @match        *://*.17rip.com/*
// @match        *://*.aibyq.cc/*
// @match        *://lyfxoxpf.cc/*
// @match        *://*.lyfxoxpf.cc/*
// @run-at       document-start
// @grant        none
// ==/UserScript==

/*
 * 设计约束（改脚本前必须读，v1 踩过的坑都在这里）
 * ==========================================================================
 * 1) 只做三件事，全部可回退：
 *      hide   —— 往 <style> 里加 display:none!important。节点留在 DOM，Vue/React 组件不崩。
 *      click  —— 点明确的「关闭 / 继续 / 进入」。年龄门、登录框属于这一类：必须点，不能只藏，
 *                因为播放器初始化挂在按钮的 click 处理器上（柚子站实测：藏了它，永远抓不到流）。
 *      unmask —— 把广告接管期间加到播放器上的 is-media-hidden 之类摘掉，让 video 能出来。
 *    绝不 hook fetch/XHR/window.open，绝不 remove() 节点，绝不改 location。抓链脚本依赖页面
 *    自己的播放接口与 DOM，动网络或删节点会让「可下载的真实链接」变成空列表。
 *
 * 2) v1 的教训：宽泛选择器会把功能区一起干掉。真实反例：
 *      .ad-h5-recommend  （荔枝）名字带 ad，实际是「选集 / 推荐」抽屉 —— 藏了它连选集都没了。
 *      .floating-shortcuts（橙果）里既有广告也有「回到顶部」。
 *      #aiSidePanel      （AI不用钱）是站内导航，不是广告。
 *    所以规则全部改成「站点精确类名 / 语义化属性」，通用层只认 data-ssp-slot-key、aria-label、
 *    id^=appDownload 这类专有标记，绝不写 [class*=ad]。
 *
 * 3) 幂等：重复注入（插件 + 内置浏览器同时生效）只会装一次 observer。
 * 4) 可观测：window.__noad 暴露命中统计，MCP 的 adblock_stats 直接读它，不用靠肉眼确认。
 */
(function () {
    'use strict';

    if (window.__noadInstalled) return;
    window.__noadInstalled = 1;

    // 设置里的总开关（PageScripts 也会包一层，这里保留是为了在 Tampermonkey 里独立可用）
    try { if (localStorage.getItem('nm3u8dl.adblock') === '0') return; } catch (e) { }

    // 与文件头 @version 必须同步 —— 改一处忘另一处，adblock_stats 报的版本就会一直是旧号，
    // 排查时会误判「新规则没加载」。
    var VERSION = '2.2.0';
    var host = location.hostname.toLowerCase().replace(/^www\./, '');

    // ==================== 保护名单 ====================
    // 命中这些祖先的一律不隐藏、不点击：播放器、选集、脚本面板、页面骨架。
    var PROTECTED = [
        'video', 'source', 'audio',
        '[data-video]', '[data-version]', '[data-total]',
        '#player', '.player-wrap', '.video-js', '.portrait-video-player',
        '#nineEpisodeGrid', '.episode-list', '.episode-grid', '.episodes', '.ep', '.eps',
        '[class*="episode"]', '[class*="eps__"]',
        '.ad-h5-recommend',                    // 荔枝：选集/推荐抽屉，名字带 ad 但是功能区
        '#duanju-panel', '[id^="duanju-"]', '[class^="duanju-"]',
        'header#app-header', '#site-content', 'main',
        'script', 'style', 'link'
    ].join(',');

    function isProtected(el) {
        if (!el || !el.closest) return false;
        try { return !!el.closest(PROTECTED); } catch (e) { return false; }
    }

    // ==================== 站点规则 ====================
    // 选择器全部来自 2026-12-09 对真实页面的抓取，不是猜的。
    var SITES = [
        {
            hosts: ['huangguoai.com', 'huangguoac.com', 'hgai53.com', 'qxeylvrkf.cc'], brands: ['黄果'],
            hide: [
                '.hg-ssp-slot', '.hg-home-ssp-row', '.hg-hero__ad-badge',
                '.home-popup', '.home-popup__row', '.home-popup__dialog', '.home-popup__topbar',
                '.home-popup__countdown', '.home-popup__save',
                // 2026-12-11 实测还露着的：首页大图上的半透明广告遮罩、右下角「下载 APP」浮标
                '.hg-hero__mask', '.hg-fab__btn--download',
                '#hg-age-modal-tpl', '.hg-age-modal', '#hgAuthModal', '#hg-history-dialog',
                '.vd-address-card',                                  // 「永久地址」推广卡
                '.hg-fab__dlwrap', '.hg-fab__dlpill', '.hg-fab__dlart', '.hg-fab__dlclose',
                'a.hg-web-play__action[href*="/download"]'
            ],
            click: ['.hg-age-modal__btn--enter', '.hg-age-modal__btn', '.hg-history-dialog__close'],
            unmask: ['.hg-web-play']
        },
        {
            hosts: ['aihuangdou.com', 'mcdkghtu.cc'], brands: ['黄桃'],
            hide: [
                '.pm-ssp-slot', '.pm-ssp-card', '.pm-ssp-standalone', '[data-ssp-slot-key]',
                '.nine-detail-promo', '.nine-address-popup',
                '.auth-backdrop', '.auth-modal', '#nineA2hs', '#nineA2hsAdd', '.a2hs-add'
            ],
            click: ['#nineAuthClose', '.auth-close', '.nine-address-popup__close'],
            unmask: []
        },
        {
            hosts: ['hgaihub.com'], brands: ['黄瓜'],
            hide: [
                '.hg-ssp-slot', '.hg-category-ad', '.hg-age-modal', '#hg-age-modal-tpl',
                '#hgAuthModal', '#hg-history-dialog', '.hg-fab__dlwrap', '.hg-fab__dlpill',
                // 右下悬浮球里的「下载 APP」按钮（ad=1，压着播放器边缘），整格隐藏
                '.hg-fab__btn--download', '.hg-fab__btn--app', '.dx-drawer.app-aside'
            ],
            click: ['.hg-age-modal .hg-age-modal__btn--enter', '.hg-age-modal__btn'],
            unmask: ['.hg-web-play']
        },
        {
            hosts: ['chengguodj.com', 'vraufytk.cc', '11.vraufytk.cc'], brands: ['橙果'],
            hide: [
                '.ssp-feed-slot', '.ssp-feed-pair', '.ssp-channelFeedA-bottom', '.ssp-channelFeedB-bottom',
                '[id^="banner_feed_inline_main_"]',
                '.download-shortcut', '.site-promotion140__entry',
                '.home-banner-pc', '.home-banner-h5',
                // 「下载APP观看更多精彩内容」门：播放页上整块 APP 引导（pc/h5 两套类名），
                // 以及播放器旁边的下载角标。不隐藏会盖住播放器、挡点击。
                '[class*="app-gate"]', '[class*="download-shortcut"]',
                '[class*="download-label"]', '[class*="download-art"]'
            ],
            click: [],
            unmask: []
        },
        {
            hosts: ['liz01.com', 'liz02.com', 'liz03.com', 'liz04.com', 'liz05.com',
                    'liz06.com', 'liz07.com', 'liz08.com', 'lzweifwfs.cc'],
            brands: ['荔枝'],
            hide: [
                '.float399', '.float381', '.float399__tool', '.float381__btn',
                '.site-promotion140__entry', '.home-head__lead--daily',
                // 播放器上方压着一层指向 yn2.top 的点击层（广告联盟），点播放会先命中它：
                // 弹窗被拦但一个 m3u8 都不会发。挪走这一层才算真能起播。
                'a[href*="yn2.top"]', 'iframe[src*="yn2.top"]', '[class*="yn2-ad"]'
            ],
            // 注意：不碰 .ad-h5-recommend（选集抽屉）
            click: [],
            unmask: []
        },
        {
            hosts: ['xjdj01.com', 'xjduanju.com'], brands: ['香蕉'],
            // .xj-appdl 是「下载 APP」浮标（主页在右侧、播放页压在播放器上，链到 cloudfront CDN），
            // 实测播放页有 10 个同族节点，会挡住播放器控制条，整块隐藏。
            hide: ['.mi-modal', '.mi-searchpop', '.mi-banner__slide', '.mi-banner__dot',
                   '.xj-appdl', '[class*="xj-appdl"]', 'a[href*="cloudfront.net"]',
                   '.mh-age__overlay', '.xj-drawer-mask'],
            click: ['.mh-age__btn', '.mi-modal__close'],
            unmask: []
        },
        {
            hosts: ['57duanju.net', '57cg9.com', '57chigua.co'],
            // /dramas/ 详情页与 /events/ 单集页都有年龄门：不点「进入」播放器不初始化
            hide: ['#ad-banner-slot', '#age-gate', '[id*="age-gate"]', '[class*="age-gate"]', '#rating-modal'],
            click: ['#age-gate-enter', '#rating-close'],
            unmask: []
        },
        {
            // .v32-preroll 由站点爬取脚本自己管理（它靠这个节点判断广告是否在播），
            // 全局规则绝不能隐藏它，否则脚本的「广告已结束」判定失效、逐集超时。
            hosts: ['2048ai.vip'], brands: ['麻豆', '2048'],
            hide: ['.v32-banner', '.v32-feed-slot', '.v32-placement', '.v32-list-footer',
                   '.app-promotion-float', '[class*="app-promotion"]',
                   '.sandboxed-ad-html', '[class*="countdown-ad"]', '[class*="floating-icon-ad"]',
                   '[data-testid*="countdown-ad"]', '[class*="promo-banner"]', '[class*="download-float"]',
                   // 首页「5秒后将自动关闭 / 请记住最新地址」公告弹窗。2026-12-12 实测结构：
                   //   div.v32-announcement__veil   ← fixed 全屏，z-index 3010，背景 rgba(2,2,12,.79)
                   //     └ section.v32-announcement ← 面板本体
                   // 只隐藏面板（或面板被站点自己移除）会留下这个空的暗色全屏层，
                   // 它 pointer-events:auto，整站从此点不动 —— 用户看到的就是"页面变暗且不可点击"。
                   // 必须连遮罩一起隐藏；遮罩是 veil 自己画的，隐藏 veil 即完全消失。
                   '.v32-announcement__veil', '[class*="v32-announcement"]',
                   // 播前广告只藏素材（图 + 落地页链接），容器 .v32-preroll 必须留着：
                   // 它是正片解禁的开关，藏掉就永远卡在遮罩态（2026-12-12 实测）。
                   // 「广告」角标与「3s 后可跳过」也要藏 —— 用户看到的就是这两行字，
                   // 判定为「播放器上有广告倒计时」。skip 只是 display 没了，编程 click 照样生效。
                   '.v32-preroll__image', '.v32-preroll__link',
                   '.v32-preroll__label', '.v32-preroll__skip'],
            // 预卷容器整体调成透明：display/visibility 一概不动（那会让组件停摆、正片永不加载），
            // 只压 opacity —— 布局、计时器、requestAnimationFrame 全都照常跑，
            // 用户看到的是封面图，不再有广告图和倒计时字样。
            fade: ['.v32-preroll'],
            // 「跳过广告」：去掉 disabled 后点击，预卷一结束正片立刻加载。
            click: ['.v32-preroll__skip'],
            // 这里刻意不做 unmask：.is-media-hidden 只是 Vue 的渲染结果，
            // 用 classList.remove 摘掉它不会让 v-if 的 __stage 重新渲染，
            // 反而会让 runPrerollSkip 误判「正片已放行」而停止点跳过 —— 播放器就永远停在遮罩态。
            unmask: []
        },
        {
            hosts: ['yeguodj.com', 'ygdj34.com', 'agvibdto.cc', 'jtzatly.cn'], brands: ['野果'],
            // 2026-12-11 实测首页：一进来就是一个**没有任何关闭按钮**的强制广告弹层 ——
            //   <div class="fixed inset-0 z-[1000] … bg-[#000000cc]">（黑色 80% 全屏遮罩）
            //     └ <div class="popup-ad …">  swiper 轮播两张图，整块就是
            //        <a class="tjtagmanager" href="https://pe2bk3b.top:9414">  ← 站外联盟
            // 弹层里只有两条广告链接、没有 close，点不掉也绕不开，只能隐藏。
            // 同一页底部还挂着 2 条横幅 + 10 个「推荐」格子，全部是 a.tjtagmanager 指向站外
            // （.top:端口 / *xcgpyaol.com/aff-* / *hnftqmsex.cc/?code= 这类），一并隐藏。
            // 安全性实测：站内剧卡片是 a[href^="/drama/detail/"]，从不带 tjtagmanager
            // （80 张卡片命中 0），隐藏后 80 张卡片全部照旧可见；
            // 且只加 display:none、不删节点，Vue 组件不会因为少节点崩掉。
            hide: ['.popup-ad', '[class*="popup-ad"]', '[class*="z-[1000]"]',
                   'a.tjtagmanager', '[class*="tjtagmanager"]'],
            // Nuxt 站类名被 Tailwind 化，没有稳定广告类名；年龄门必须点「继续」
            click: ['#age-gate-boot .age-continue', '#age-gate-boot button', '.age-gate .age-continue'],
            unmask: []
        },
        {
            hosts: ['youzidj.com', 'yzdju.cc'], brands: ['柚子'],
            hide: ['.home-hero-shade'],
            // 年龄门必须点「继续」：不点则播放器不初始化（实测）
            click: ['#youzi-browser-age-confirmation .age-continue', 'dialog.age-gate .age-continue',
                    '.age-gate .age-continue'],
            unmask: []
        },
        {
            hosts: ['17rip.com'], brands: ['17RIP'],
            // .pop-box / .box-bg 是「请记住以下网址」公告遮罩（z=99999 全屏盖住详情页），
            // 必须点 #ds_notice_ok「我已了解」才消失；不点的话分集链接和播放器都读不到。
            // .top-back 是浮动「繁體」切换条，.lazy1.mask-this2 是图片广告位。
            hide: ['#appDownloadFloat', '#appDownloadModal', '.appdl-float', '.appdl-modal',
                   '.appdl-panel', '.tutu-banner', '.pop-box', '.box-bg', '.lazy1.mask-this2',
                   '.top-back'],
            click: ['#appDownloadDismiss', '.appdl-dialog-close', '[data-appdl-close]',
                    '#ds_notice_ok', '.pop-box .button'],
            unmask: []
        },
        {
            hosts: ['lyfxoxpf.cc'], brands: ['黄豆'],
            hide: ['#bPcDownload', '#androidModal', '.b-pc-download', '.b-pc-dialog',
                   '.b-pc-hero-download', '.android-modal', '.android-modal-pic', '.android-modal-list'],
            click: ['#androidModalBack', '.b-pc-dialog-close'],
            unmask: []
        },
        {
            // 黄豆真站是 Flutter Web（画布），页面上的「永久卡 / 同城约炮 / 迷情春药 / 开元棋牌」
            // 弹窗都是画出来的，DOM 层碰不到 —— 只能由一键分析的语义树点击逐个关掉。
            // DOM 层能清的就一种：整屏「补偿活动」广告 iframe（sxqirtho.top），
            // 它盖住整个视口、连页面内容都看不见，必须先摘掉。
            hosts: ['kkdrep8cb2.cc'], brands: ['黄豆', '黄豆短剧'],
            hide: ['iframe[src*="sxqirtho"]', 'iframe[src*="compensate"]', 'iframe[src*="buchang"]',
                   'iframe[src*="yn2.top"]'],
            click: [],
            unmask: []
        },
        {
            // 左侧导航抽屉的遮罩不是广告，不能动；只靠通用层处理明确的广告位
            hosts: ['aibyq.cc', 'xactandhit.aibyq.cc'], brands: ['AI不用钱'],
            hide: [],
            click: [],
            unmask: []
        },
        {
            hosts: ['91crdj.com'], brands: ['91短剧'],
            hide: [],
            click: [],
            unmask: []
        }
    ];

    // host 命中优先；命中不了再按「品牌词」认站。
    // 为什么需要品牌兜底：这些站换域名以外还会把整站挂到中转/CDN 域名上
    // （黄果实测：点进详情页后页面自己跑到 d2f1636icqru0f.cloudfront.net，首页弹窗
    // 还公布 hgai53.com）。host 不在名单里时只走通用规则，站点专属广告位一个都盖不住 ——
    // 实测 cloudfront 上的黄果首页还露着 25 个浮层。品牌词（黄果/野果/…）能跨域名认出来。
    function siteFor(h, title) {
        for (var i = 0; i < SITES.length; i++) {
            var s = SITES[i];
            for (var j = 0; j < s.hosts.length; j++) {
                var m = s.hosts[j];
                if (h === m || h.endsWith('.' + m)) return s;
            }
        }
        if (title) {
            for (var k = 0; k < SITES.length; k++) {
                var bs = SITES[k].brands || [];
                for (var b = 0; b < bs.length; b++) {
                    if (title.indexOf(bs[b]) >= 0) return SITES[k];
                }
            }
        }
        return null;
    }

    // ==================== 通用层 ====================
    // 只认「专有标记」：广告槽的数据属性、明确的 aria 语义、APP 下载浮层的 id 前缀。
    // 一条 [class*=ad] 都没有 —— 那是 v1 误伤选集的原因。
    //
    // 但 aria 语义和 preroll 会打架：2048 播放页的预卷是
    //   <div class="v32-preroll" aria-label="视频播放广告">
    // 正片被站点用 mediaHidden 门控，只有预卷走完（跳过/倒计时结束）才放出来。
    // 通用层按 aria-label 把它整块 display:none，预卷组件就停摆、正片永不加载，
    // 播放器里只剩 backdrop + scrim —— 用户看到的就是「播放器上盖了一块暗色遮罩」。
    // 所以按 aria 命中的规则必须放过 preroll 节点，交给 runPrerollSkip() 自动跳过。
    var NOT_PREROLL = ':not([class*="preroll"]):not([data-testid*="preroll"])';

    var GENERIC_HIDE = [
        '[data-ssp-slot-key]',
        '[aria-label*="广告"]' + NOT_PREROLL,
        '[aria-label*="推广"]' + NOT_PREROLL,
        '[aria-label*="广告位"]',
        '[aria-label*="APP 下载"]', '[aria-label*="企微"]',
        '[id^="appDownload"]', '.appdl-float', '.appdl-modal',
        '[class*="ssp-slot"]', '[class*="ssp-feed"]', '[class*="ssp-card"]',
        '[class*="download-float"]', '[class*="download-modal"]', '[class*="app-download"]',
        '[class*="site-promotion"]', '[class*="tutu-banner"]',
        'iframe[src*="doubleclick"]', 'iframe[src*="googlesyndication"]',
        'iframe[src*="adservice"]', 'iframe[src*="adnxs"]',
        'ins.adsbygoogle',
        '.adsbygoogle'
    ];

    var GENERIC_CLICK = [
        '[role="dialog"][aria-label*="APP"] button[aria-label="关闭"]',
        '[role="dialog"][aria-label*="下载"] button[aria-label="关闭"]'
    ];

    // ==================== 2b) 按文字点年龄门 ====================
    // 野果这类 Nuxt + Tailwind 站的年龄门没有任何稳定类名（类名全是
    // "fixed inset-0 z-[1000] flex …"），唯一可靠的特征就是按钮文字「已满18岁」。
    // 不点掉它：遮罩盖着整个视口、播放器永远不初始化 → 一键分析 0 条。
    var CLICK_TEXT = [
        '已满18岁', '我已满18岁', '已满十八岁', '我已满十八岁',
        '确认年龄', '进入网站', '继续访问', '继续观看', '同意并继续', '我已知晓'
    ];
    var clickTextCount = new WeakMap();
    var CLICK_TEXT_BUDGET = 10;

    function runTextClicks() {
        if (stats.textClicked >= CLICK_TEXT_BUDGET) return;
        var nodes;
        try {
            nodes = document.querySelectorAll('button,[role="button"],a,div[class*="btn"],span[class*="btn"]');
        } catch (e) { return; }
        for (var i = 0; i < nodes.length && i < 600; i++) {
            if (stats.textClicked >= CLICK_TEXT_BUDGET) return;
            var el = nodes[i];
            var t = (el.textContent || '').replace(/\s+/g, '').slice(0, 16);
            if (!t) continue;
            var hit = false;
            for (var j = 0; j < CLICK_TEXT.length; j++) {
                if (t === CLICK_TEXT[j] || t.indexOf(CLICK_TEXT[j]) === 0) { hit = true; break; }
            }
            if (!hit) continue;
            if (isProtected(el)) continue;
            var n = clickTextCount.get(el) || 0;
            if (n >= 2) continue;
            clickTextCount.set(el, n + 1);
            try {
                el.click();
                stats.textClicked++;
                // 点完顺手把遮罩层藏起来：多数站只移除按钮、遮罩还留着继续挡鼠标
                // （pointer-events 一挡，video.play() 也点不到）。只处理「谈年龄」的那个框。
                var box = el.closest('[role="dialog"],[aria-modal="true"]');
                if (box && /18|年龄|周岁/.test(box.textContent || '')) {
                    box.style.setProperty('display', 'none', 'important');
                    box.style.setProperty('pointer-events', 'none', 'important');
                }
            } catch (e) { }
        }
    }

    // ==================== 统计（MCP adblock_stats 读它） ====================
    // site 要按需解析：document-start 时 document.title 还是空的（中转 / CDN 域名只能靠
    // 标题里的品牌词认站），所以先按 host 解析一次，晚些标题就绪后再补一次。
    var site = siteFor(host);
    var siteRule = site ? site.hosts[0] : '';

    function curSite() {
        if (site) return site;
        var t = '';
        try { t = (document.title || '') + ' ' + ((document.querySelector('h1') || {}).textContent || ''); } catch (e) { }
        if (!t.trim()) return null;
        site = siteFor(host, t);
        if (site) {
            siteRule = site.hosts[0] + '(品牌匹配)';
            stats.rule = siteRule;
            stats.hideRules = site.hide.length;
            cssKey = '';           // 站点规则变了，样式表要重装
        }
        return site;
    }

    var stats = {
        version: VERSION,
        host: host,
        rule: siteRule,
        hideRules: site ? site.hide.length : 0,
        genericRules: 0,
        hidden: 0,          // 本页被规则覆盖的节点数（最近一次扫描）
        clicked: 0,         // 成功点掉的阻断型遮罩
        textClicked: 0,     // 按文字点掉的年龄门（无类名站点）
        unmasked: 0,        // 解除的播放器隐藏态
        veils: 0,           // 清理掉的「空遮罩层」（面板消失、遮罩还挡着）
        scans: 0,
        lastAt: 0
    };
    window.__noad = stats;

    stats.genericRules = GENERIC_HIDE.length;

    // ==================== 1) CSS 隐藏（零 JS 开销） ====================
    var cssKey = '';
    function installCss() {
        if (!document.documentElement) return;
        var cur = curSite();
        var sels = [];
        if (cur) sels = sels.concat(cur.hide);
        sels = sels.concat(GENERIC_HIDE);
        if (!sels.length) return;
        // 「压透明但不移出布局」的一组：给那些「不能 display:none」的流程节点用。
        // 2048 的 .v32-preroll 就是典型 —— 它是正片解禁的开关，藏掉组件就停摆。
        var fades = cur && cur.fade ? cur.fade : [];
        var key = sels.join(',') + '|' + fades.join(',');
        var old = document.getElementById('nm-noad-style');
        var css = sels.join(',') + '{display:none!important;visibility:hidden!important;pointer-events:none!important}';
        if (fades.length)
            css += '\n' + fades.join(',') + '{opacity:0!important;pointer-events:none!important}';
        // 规则没变不重写；站点规则是「标题就绪后」才解析出来的（中转域名要靠品牌词认），
        // 所以原地改自己那张样式表的内容即可 —— 绝不删节点（项目既有约束）。
        if (old) {
            if (cssKey !== key) old.textContent = css;
            cssKey = key;
            return;
        }
        var st = document.createElement('style');
        st.id = 'nm-noad-style';
        st.setAttribute('data-noad', '1');
        st.textContent = css;
        document.documentElement.appendChild(st);
        cssKey = key;
    }

    function countHidden() {
        var n = 0;
        var cur = curSite();
        var all = (cur ? cur.hide : []).concat(GENERIC_HIDE);
        for (var i = 0; i < all.length; i++) {
            try { n += document.querySelectorAll(all[i]).length; } catch (e) { }
        }
        stats.hidden = n;
    }

    // ==================== 2) 点击阻断型遮罩 ====================
    // 每个按钮最多点 3 次：点不掉说明它压根不是「关闭」按钮（或需要先登录），继续点只是空转。
    // 整页还有总预算 —— 17RIP 实测一页能凑出十几个 [data-appdl-close] 类候选，
    // 无上限地反复点会被站点当成刷流量，宁可漏点一个也不能触发风控。
    var CLICK_BUDGET = 12;
    var clickCount = new WeakMap();

    function runClicks() {
        if (stats.clicked >= CLICK_BUDGET) return;
        var cur = curSite();
        var sels = (cur ? cur.click : []).concat(GENERIC_CLICK);
        for (var i = 0; i < sels.length; i++) {
            var nodes;
            try { nodes = document.querySelectorAll(sels[i]); } catch (e) { continue; }
            for (var j = 0; j < nodes.length && j < 6; j++) {
                if (stats.clicked >= CLICK_BUDGET) return;
                var el = nodes[j];
                if (isProtected(el)) continue;
                var n = clickCount.get(el) || 0;
                if (n >= 3) continue;
                clickCount.set(el, n + 1);
                try {
                    // 「跳过广告」这类按钮带 disabled（倒计时未走完），直接 click 是空点；
                    // 先摘掉 disabled 再点，Vue 下次渲染会补回来，所以每轮都摘一次。
                    if (el.disabled) { el.disabled = false; el.removeAttribute('disabled'); }
                    el.click();
                    stats.clicked++;
                } catch (e) { }
            }
        }
    }

    // ==================== 3) 解除播放器隐藏态 ====================
    //  注意：光把 is-media-hidden 这个 class 摘掉没有用 —— 正片是 Vue 用 v-if 控制的，
    //  class 只是渲染结果。真正的开关是「预卷结束」，见 runPrerollSkip()。
    function runUnmask() {
        var cur = curSite();
        if (!cur || !cur.unmask || !cur.unmask.length) return;
        for (var i = 0; i < cur.unmask.length; i++) {
            var nodes;
            try { nodes = document.querySelectorAll(cur.unmask[i]); } catch (e) { continue; }
            for (var j = 0; j < nodes.length; j++) {
                var el = nodes[j];
                if (el.nodeType !== 1) continue;
                var changed = false;
                try {
                    if (el.classList.contains('is-media-hidden')) { el.classList.remove('is-media-hidden'); changed = true; }
                } catch (e) { }
                if (changed) stats.unmasked++;
            }
        }
        // video 自身被广告接管时设置了 display:none / visibility:hidden 的，也要放开
        try {
            var vs = document.querySelectorAll('video');
            for (var k = 0; k < vs.length; k++) {
                var v = vs[k];
                var cs = getComputedStyle(v);
                if (v.style.display === 'none' && !isProtected(v.parentNode)) {
                    v.style.setProperty('display', 'block', 'important');
                    stats.unmasked++;
                }
            }
        } catch (e) { }
    }

    // ==================== 3a) 自动跳过播放前广告 ====================
    // 现象（2048 实测 2026-12-12）：播放页的密码是 mediaHidden。
    //   div.portrait-video-player.is-media-hidden 里只有 __backdrop（模糊封面）
    //   + __scrim（渐变暗层），__stage 整块 v-if 掉，连播放按钮都没有。
    // 用户描述就是「播放器上有一块遮罩，点不动」。它不是遮罩残留，而是
    //   父组件 Ve(=mediaHidden) 初始 true → 加载预卷广告 → 预卷结束才置 false。
    // 预卷的出口只有两个：20 秒倒计时，或「跳过广告」按钮。
    // 广告素材我们藏了、倒计时又不一定准时，所以在这一侧主动点跳过：
    // 点掉之后 .v32-preroll 消失、is-media-hidden 摘掉、__stage 里 video 才开始加载。
    // 单独一条通道，不占 runClicks 的「3 次/元素、12 次/页」预算（倒计时可能耗十几轮）。
    var prerollTries = 0;
    var prerollSince = 0;          // 本轮预卷首次出现的时刻（预卷消失即归零）

    function runPrerollSkip() {
        var p;
        try { p = document.querySelector('.v32-preroll'); } catch (e) { return; }
        if (!p) { prerollSince = 0; return; }     // 预卷已结束，下一集重新计时
        // 按时间而不是次数限流：倒计时长短随广告配置变（实测 3s，旧版见过 20s），
        // 次数上限会随调用频率一起变，时间上限不会。
        var now = Date.now();
        if (!prerollSince) prerollSince = now;
        if (now - prerollSince > 40000) return;
        var pcs = getComputedStyle(p);
        if (pcs.display === 'none' || pcs.visibility === 'hidden') return;
        // 只认「__stage 真的渲染出来了」这一条：is-media-hidden 这个 class 会被别处摘掉，
        // 拿它当判据会误判（class 没了、stage 依然没渲染）。
        var pl;
        try { pl = document.querySelector('.portrait-video-player'); } catch (e) { pl = null; }
        if (pl && pl.querySelector('.portrait-video-player__stage')) return;   // 正片已经放出来了
        var b;
        try { b = p.querySelector('.v32-preroll__skip'); } catch (e) { return; }
        if (!b) return;
        prerollTries++;
        try {
            if (b.disabled) { b.disabled = false; b.removeAttribute('disabled'); }
            b.click();
            stats.preroll = (stats.preroll || 0) + 1;
        } catch (e) { }
    }

    // ==================== 3b) 清理「空遮罩层」 ====================
    // 现象（2048 实测 2026-12-12）：公告弹窗是
    //   div.v32-announcement__veil（fixed 全屏、背景 rgba(2,2,12,.79)、pointer-events:auto）
    //     └ section.v32-announcement（真正的面板）
    // 面板一旦消失（被规则隐藏、或站点只摘面板不摘遮罩），veil 就变成一个**没有内容的暗色全屏层**：
    // 页面整体变暗、点哪里都没反应，看起来像"去广告把页面搞坏了"。
    // 这里做通用兜底：只认「铺满视口的 fixed 暗色层 + 内部没有任何可见实内容」，
    // 命中才整层收掉并恢复滚动；正常弹窗（内部有可见面板）一律不动。
    var VEIL_MIN_COVER = 0.9;   // 宽高都要覆盖视口 90% 以上
    var VEIL_MIN_BG_ALPHA = 0.3; // 背景至少 30% 不透明才算"遮罩"

    function isDarkVeil(cs) {
        var bg = cs.backgroundColor || '';
        var m = bg.match(/rgba?\(([^)]+)\)/);
        if (!m) return false;
        var p = m[1].split(',').map(function (x) { return parseFloat(x); });
        var a = p.length > 3 ? p[3] : 1;
        if (!(a >= VEIL_MIN_BG_ALPHA)) return false;
        // 只认暗色：亮色全屏层多半是加载动画 / 白色蒙层，不该动
        return p[0] < 90 && p[1] < 90 && p[2] < 90;
    }

    // 内部有没有"真内容"：可见 + 有尺寸 + （有文字 或 是交互/媒体元素）
    function hasRealContent(root) {
        var els = root.querySelectorAll('*');
        for (var i = 0; i < els.length && i < 400; i++) {
            var e = els[i];
            if (e.nodeType !== 1) continue;
            var cs = getComputedStyle(e);
            if (cs.display === 'none' || cs.visibility === 'hidden' || parseFloat(cs.opacity) < 0.05) continue;
            var r = e.getBoundingClientRect();
            if (r.width < 40 || r.height < 40) continue;
            var tag = e.tagName;
            if (tag === 'BUTTON' || tag === 'A' || tag === 'IMG' || tag === 'VIDEO' ||
                tag === 'CANVAS' || tag === 'INPUT' || tag === 'SELECT' || tag === 'TEXTAREA') return true;
            if ((e.textContent || '').replace(/\s+/g, '').length >= 2) return true;
        }
        return false;
    }

    function restoreScroll() {
        try {
            var de = document.documentElement, b = document.body;
            ['overflow', 'overflow-y', 'overflow-x'].forEach(function (p) {
                if (de && getComputedStyle(de)[p.replace('-y', 'Y').replace('-x', 'X')] === 'hidden') de.style.setProperty(p, 'auto', 'important');
            });
            ['overflow', 'overflow-y', 'overflow-x'].forEach(function (p) {
                if (b && getComputedStyle(b)[p.replace('-y', 'Y').replace('-x', 'X')] === 'hidden') b.style.setProperty(p, 'auto', 'important');
            });
            if (b && getComputedStyle(b).pointerEvents === 'none') b.style.setProperty('pointer-events', 'auto', 'important');
        } catch (e) { }
    }

    function runVeilSweep() {
        if (!document.body) return;
        var W = window.innerWidth, H = window.innerHeight;
        if (!W || !H) return;
        var pool;
        try { pool = document.querySelectorAll('div,section,aside,main'); } catch (e) { return; }
        var cleaned = 0;
        for (var i = 0; i < pool.length && i < 2000; i++) {
            var el = pool[i];
            if (el.nodeType !== 1) continue;
            if (isProtected(el)) continue;
            var cs = getComputedStyle(el);
            if (cs.position !== 'fixed') continue;
            if (cs.display === 'none' || cs.visibility === 'hidden') continue;
            var r = el.getBoundingClientRect();
            if (r.width < W * VEIL_MIN_COVER || r.height < H * VEIL_MIN_COVER) continue;
            if (!isDarkVeil(cs)) continue;
            if (hasRealContent(el)) continue;   // 正常弹窗：面板还在，不动
            try {
                el.style.setProperty('display', 'none', 'important');
                el.style.setProperty('pointer-events', 'none', 'important');
                cleaned++;
            } catch (e) { }
        }
        if (cleaned) {
            stats.veils += cleaned;
            restoreScroll();
        }
    }

    // ==================== 合并调度 ====================
    // 广告位往往是批量插入的：一次 MutationObserver 回调可能带几十条记录，
    // 逐条处理会把主线程占满。这里只标脏，然后合并成一次执行。
    var dirty = false;
    var scheduled = false;

    function runOnce() {
        stats.scans++;
        stats.lastAt = Date.now();
        installCss();
        runClicks();
        runTextClicks();
        runUnmask();
        runPrerollSkip();
        runVeilSweep();
        countHidden();
    }

    function schedule() {
        if (scheduled) return;
        scheduled = true;
        var go = function () { scheduled = false; runOnce(); };
        // requestIdleCallback 在后台标签页可能长时间不触发，给个兜底
        try {
            if (window.requestIdleCallback) {
                window.requestIdleCallback(go, { timeout: 400 });
                return;
            }
        } catch (e) { }
        setTimeout(go, 80);
    }

    function onMutations(mutations) {
        for (var i = 0; i < mutations.length; i++) {
            var m = mutations[i];
            if (m.addedNodes && m.addedNodes.length) { dirty = true; break; }
            if (m.type === 'attributes') { dirty = true; break; }
        }
        if (dirty) { dirty = false; schedule(); }
    }

    function observe() {
        if (!document.documentElement || typeof MutationObserver === 'undefined') return;
        try {
            var mo = new MutationObserver(onMutations);
            mo.observe(document.documentElement, {
                childList: true, subtree: true,
                attributes: true, attributeFilter: ['class', 'style', 'hidden']
            });
        } catch (e) { }
    }

    // 首次：document-start 时 <style> 还插不进（没有 documentElement），先试着装
    installCss();
    if (document.documentElement) observe();
    else document.addEventListener('DOMContentLoaded', function () { installCss(); observe(); runOnce(); }, { once: true });

    window.addEventListener('DOMContentLoaded', function () { runOnce(); }, { once: true });
    window.addEventListener('load', function () { runOnce(); }, { once: true });

    // SPA 切集不刷新文档、也不会触发 childList（只换 data），定时兜底一次。
    // 1500ms 只做 querySelector 计数，开销可忽略；v1 就是这么做的，实测无感。
    setInterval(runOnce, 1500);

    // 预卷单独走一条 400ms 的快循环：倒计时一归零就点「跳过」，
    // 不必等 1.5s 的整轮扫描（实测能省掉 1~1.5 秒白等，用户少看一帧「可跳过」）。
    setInterval(function () { try { runPrerollSkip(); } catch (e) { } }, 400);

    // 调试入口：MCP 里可主动触发一次并读统计
    window.__noadScan = runOnce;

    try { console.log('[nm-noad] v' + VERSION + ' 就绪 · 站点规则 ' + stats.hideRules + ' 条 · 通用 ' + stats.genericRules + ' 条'); } catch (e) { }
})();
