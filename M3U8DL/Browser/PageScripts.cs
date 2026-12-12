using System.Text;

namespace M3U8DL.Browser;

/// <summary>
/// 注入页面的两段「原项目」脚本：网页去广告 + 站点爬取脚本的 GM 兼容层。
/// <para>
/// 去广告脚本来自仓库 <c>userscripts/短剧站去广告.user.js</c>，设计上只改样式 / 点「关闭」，
/// 不 hook 网络、不删播放器与选集节点 —— 因此不可能影响抓链。这里加一层开关：
/// 正文前查 <c>localStorage['nm3u8dl.adblock']</c>，用户在设置里关掉后新页面自动不生效。
/// </para>
/// <para>
/// GM 兼容层与插件里的 <c>gm-shim.js</c> 等效，但把最麻烦的 <c>GM_xmlhttpRequest</c>
/// 改成页面内 <c>fetch(credentials:'include')</c>：站点脚本抓的是同源分集页，
/// 不需要跨域代理，也就没有「postMessage → 后台代抓」那条链。
/// </para>
/// </summary>
internal static class PageScripts
{
    /// <summary>开关落在 localStorage，document-start 脚本读得到（跨页面、跨重启都有效）。</summary>
    public const string AdBlockFlagKey = "nm3u8dl.adblock";

    /// <summary>用户级开关镜像：换页面 / 重建浏览器后不必重新算。</summary>
    public static bool AdBlockEnabled { get; set; } = true;

    // ============================================================
    // 去广告
    // ============================================================
    static string? _adBlock;
    static string? _adBlockPath;

    /// <summary>去广告脚本正文（读不到文件时用内置精简版）。</summary>
    public static string AdBlock
    {
        get
        {
            if (_adBlock is not null) return _adBlock;
            foreach (var path in AdBlockCandidates())
            {
                try
                {
                    if (!File.Exists(path)) continue;
                    var text = File.ReadAllText(path, Encoding.UTF8);
                    if (text.Length < 200) continue;
                    _adBlockPath = path;
                    _adBlock = Wrap(text);
                    return _adBlock;
                }
                catch { }
            }
            _adBlockPath = "(内置精简版)";
            _adBlock = Wrap(BuiltInAdBlock);
            return _adBlock;
        }
    }

    /// <summary>实际使用的去广告脚本路径（日志 / MCP 里显示，便于确认「是不是加载了最新那份」）。</summary>
    public static string AdBlockSource => _adBlockPath ?? "";

    public static IEnumerable<string> AdBlockCandidates()
    {
        var env = Environment.GetEnvironmentVariable("M3U8DL_USERSCRIPTS");
        if (!string.IsNullOrWhiteSpace(env)) yield return Path.Combine(env, "短剧站去广告.user.js");
        foreach (var dir in SiteScriptLibrary.UpwardPaths("userscripts"))
            yield return Path.Combine(dir, "短剧站去广告.user.js");
    }

    /// <summary>包一层开关判断（正文是 IIFE，必须原样保留在函数体内）。</summary>
    static string Wrap(string body)
        => $"(function(){{try{{if(localStorage.getItem('{AdBlockFlagKey}')==='0')return;}}catch(e){{}}\ntry{{\n{body}\n}}catch(e){{console.warn('[nm3u8dl] adblock 出错（已忽略）',e);}}}})();";

    /// <summary>
    /// 找不到脚本文件时的兜底：各站精确选择器 + 通用语义规则。
    /// <para>
    /// 与 <c>userscripts/短剧站去广告.user.js</c> 同源（选择器都来自 2026-12-09 的真实页面抓取），
    /// 但刻意做得更短：兜底只保证「广告不挡播放器、不误伤选集」，不做统计、不做精细调度。
    /// </para>
    /// <para>
    /// 三条硬约束：不删节点（Vue 组件会崩）、不动 <c>.ad-h5-recommend</c>（荔枝的选集抽屉）、
    /// 不动 <c>.v32-preroll</c>（2048 的爬取脚本靠它判断广告是否在播）。
    /// </para>
    /// </summary>
    const string BuiltInAdBlock = """
        (function(){
          var host=location.hostname.toLowerCase().replace(/^www\./,'');
          var SITES=[
            {h:['huangguoai.com','huangguoac.com','qxeylvrkf.cc'],
             x:'.hg-ssp-slot,.hg-home-ssp-row,.hg-hero__ad-badge,.home-popup,.home-popup__row,#hg-age-modal-tpl,.hg-age-modal,#hgAuthModal,#hg-history-dialog,.vd-address-card,.hg-fab__dlwrap,.hg-fab__dlpill,.hg-fab__dlart,.hg-fab__dlclose,a.hg-web-play__action[href*="/download"]',
             c:'.hg-age-modal__btn--enter,.hg-age-modal__btn,.hg-history-dialog__close'},
            {h:['aihuangdou.com'],
             x:'.pm-ssp-slot,.pm-ssp-card,.pm-ssp-standalone,[data-ssp-slot-key],.nine-detail-promo,.nine-address-popup,.auth-backdrop,.auth-modal,#nineA2hs,#nineA2hsAdd,.a2hs-add',
             c:'#nineAuthClose,.auth-close,.nine-address-popup__close'},
            {h:['hgaihub.com'],
             x:'.hg-ssp-slot,.hg-category-ad,.hg-age-modal,#hg-age-modal-tpl,#hgAuthModal,#hg-history-dialog,.hg-fab__dlwrap,.hg-fab__dlpill',
             c:'.hg-age-modal__btn--enter,.hg-age-modal__btn'},
            {h:['chengguodj.com','vraufytk.cc'],
             x:'.ssp-feed-slot,.ssp-feed-pair,.ssp-channelFeedA-bottom,.ssp-channelFeedB-bottom,[id^="banner_feed_inline_main_"],.download-shortcut,.site-promotion140__entry,.home-banner-pc,.home-banner-h5',
             c:''},
            {h:['liz01.com','liz02.com','liz03.com','liz04.com','liz05.com','liz06.com','liz07.com','liz08.com','lzweifwfs.cc'],
             x:'.float399,.float381,.float399__tool,.float381__btn,.site-promotion140__entry,.home-head__lead--daily',
             c:''},
            {h:['xjdj01.com','xjduanju.com'],
             x:'.mi-modal,.mi-searchpop,.mi-banner__slide,.mi-banner__dot,.xj-appdl__badge,.mh-age__overlay,.xj-drawer-mask',
             c:'.mh-age__btn,.mi-modal__close'},
            {h:['57duanju.net','57cg9.com','57chigua.co'],
             x:'#ad-banner-slot,#age-gate,#rating-modal',c:'#age-gate-enter,#rating-close'},
            {h:['2048ai.vip'],
             x:'.v32-banner,.v32-feed-slot,.v32-placement,.v32-list-footer,.sandboxed-ad-html,[class*="countdown-ad"],[class*="floating-icon-ad"],[class*="promo-banner"],[class*="download-float"],.v32-announcement__veil,[class*="v32-announcement"],.v32-preroll__image,.v32-preroll__link,.v32-preroll__label,.v32-preroll__skip',
             f:'.v32-preroll',
             c:'.v32-preroll__skip'},
            {h:['yeguodj.com','agvibdto.cc','jtzatly.cn'],x:'',c:'#age-gate-boot .age-continue,#age-gate-boot button,.age-gate .age-continue'},
            {h:['youzidj.com','yzdju.cc'],x:'.home-hero-shade',c:'#youzi-browser-age-confirmation .age-continue,dialog.age-gate .age-continue,.age-gate .age-continue'},
            {h:['17rip.com'],x:'#appDownloadFloat,#appDownloadModal,.appdl-float,.appdl-modal,.appdl-panel,.tutu-banner',c:'#appDownloadDismiss,.appdl-dialog-close,[data-appdl-close]'},
            {h:['lyfxoxpf.cc'],x:'#bPcDownload,#androidModal,.b-pc-download,.b-pc-dialog,.b-pc-hero-download,.android-modal',c:'#androidModalBack,.b-pc-dialog-close'}
          ];
          var GENERIC='[data-ssp-slot-key],[aria-label*="广告"]'+GEN_NOT_PREROLL+',[aria-label*="推广"]'+GEN_NOT_PREROLL+',[id^="appDownload"],.appdl-float,.appdl-modal,[class*="ssp-slot"],[class*="ssp-feed"],[class*="ssp-card"],[class*="download-float"],[class*="download-modal"],[class*="app-download"],[class*="site-promotion"],[id*="age-gate"],[class*="age-gate"],[id*="age-modal"],[class*="age-modal"],[class*="age-verify"],iframe[src*="doubleclick"],iframe[src*="googlesyndication"],ins.adsbygoogle,.adsbygoogle';
          var PROT='video,source,[data-video],[data-version],#player,.player-wrap,.video-js,.portrait-video-player,#nineEpisodeGrid,.episode-list,.episode-grid,.episodes,.ep,[class*="episode"],.ad-h5-recommend,#duanju-panel,[id^="duanju-"],header#app-header,#site-content,main,script,style';

          // 预卷广告（.v32-preroll）必须活着：2048 播放页的正片被 mediaHidden 门控，
          // 只有预卷走完（跳过或倒计时结束）站点才会把正片放出来。把容器一起隐藏，
          // 预卷组件停摆、正片永远不加载，用户看到的就是"播放器上盖了一块暗色遮罩"。
          // 所以通用层按 aria-label 命中广告时，必须放过带 preroll 的节点。
          var GEN_NOT_PREROLL=':not([class*="preroll"]):not([data-testid*="preroll"])';

          var site=null;
          for(var i=0;i<SITES.length;i++){var s=SITES[i];
            for(var j=0;j<s.h.length;j++){var m=s.h[j];
              if(host===m||host.endsWith('.'+m)){site=s;break;}}
            if(site)break;}

          var sels=(site?site.x.split(',').filter(Boolean):[]).concat(GENERIC.split(','));
          // 不能 display:none 的流程节点（2048 的 .v32-preroll 是正片解禁开关）只压 opacity：
          // 布局、计时器、rAF 全照常跑，用户看到的却是封面而不是「广告 3s 后可跳过」。
          var fades=(site&&site.f?site.f.split(',').filter(Boolean):[]);
          var css=sels.length?sels.join(',')+'{display:none!important;visibility:hidden!important;pointer-events:none!important}':'';
          if(fades.length)css+='\n'+fades.join(',')+'{opacity:0!important;pointer-events:none!important}';

          function put(){ if(!document.documentElement||!css)return;
            if(document.getElementById('nm-noad-style'))return;
            var st=document.createElement('style');st.id='nm-noad-style';st.setAttribute('data-noad','1');
            st.textContent=css;document.documentElement.appendChild(st); }

          function prot(el){ if(!el||!el.closest)return false; try{return !!el.closest(PROT);}catch(e){return false;} }

          // 空遮罩清理：公告弹窗这类「全屏暗色层 + 内部面板」的结构，面板一旦消失，
          // 遮罩还挂着 pointer-events:auto，整站就点不动了（2048 实测）。只收掉
          // 「铺满视口 + 暗色半透明 + 内部没有任何可见实内容」的那种，正常弹窗不动。
          function hasReal(el){
            var es=el.querySelectorAll('*');
            for(var i=0;i<es.length&&i<300;i++){ var e=es[i]; if(e.nodeType!==1)continue;
              var cs=getComputedStyle(e);
              if(cs.display==='none'||cs.visibility==='hidden')continue;
              var r=e.getBoundingClientRect(); if(r.width<40||r.height<40)continue;
              var t=e.tagName;
              if(t==='BUTTON'||t==='A'||t==='IMG'||t==='VIDEO'||t==='CANVAS'||t==='INPUT')return true;
              if((e.textContent||'').replace(/\s+/g,'').length>=2)return true; }
            return false;
          }
          function veil(){
            var W=innerWidth,H=innerHeight; if(!W||!H)return;
            var ps; try{ps=document.querySelectorAll('div,section,aside');}catch(e){return;}
            var hit=0;
            for(var i=0;i<ps.length&&i<1500;i++){ var e=ps[i]; if(e.nodeType!==1)continue;
              if(prot(e))continue;
              var cs=getComputedStyle(e);
              if(cs.position!=='fixed'||cs.display==='none'||cs.visibility==='hidden')continue;
              var r=e.getBoundingClientRect();
              if(r.width<W*0.9||r.height<H*0.9)continue;
              var m=(cs.backgroundColor||'').match(/rgba?\(([^)]+)\)/); if(!m)continue;
              var p=m[1].split(',').map(function(x){return parseFloat(x);});
              var a=p.length>3?p[3]:1;
              if(!(a>=0.3&&p[0]<90&&p[1]<90&&p[2]<90))continue;
              if(hasReal(e))continue;
              try{ e.style.setProperty('display','none','important');
                   e.style.setProperty('pointer-events','none','important');
                   document.documentElement.style.setProperty('overflow','auto','important');
                   document.body.style.setProperty('overflow','auto','important'); hit++; }catch(x){} }
            return hit;
          }

          var clicked=0;
          function tick(){
            if(!site||!site.c||clicked>12)return;
            var cs=site.c.split(',');
            for(var i=0;i<cs.length;i++){ var n=null;
              try{n=document.querySelectorAll(cs[i]);}catch(e){continue;}
              for(var k=0;k<n.length&&k<4;k++){ if(prot(n[k]))continue;
                // 「跳过广告」这类按钮带 disabled（倒计时未走完），直接 click 是空点，
                // 先摘掉 disabled 再点；Vue 下次渲染会补回来，所以每轮都摘一次。
                try{ if(n[k].disabled){ n[k].disabled=false; n[k].removeAttribute('disabled'); }
                     n[k].click();clicked++;}catch(e){} } }
          }

          // 预卷所在的播放页正片是 mediaHidden 门控的：预卷不结束，正片永远不加载，
          // 播放器里只剩 backdrop + scrim（一块暗色遮罩）。这里主动把预卷点掉，
          // 一旦 .v32-preroll 消失或播放器放开 is-media-hidden 就停手。
          var skipTries=0, skipSince=0;
          function skipPreroll(){
            var p=null; try{p=document.querySelector('.v32-preroll');}catch(e){return;}
            if(!p){ skipSince=0; return; }                 // 预卷已结束，下一集重新计时
            var now=Date.now();
            if(!skipSince)skipSince=now;
            if(now-skipSince>40000)return;                 // 按时间限流：倒计时长短随广告配置变
            var pcs=getComputedStyle(p);
            if(pcs.display==='none'||pcs.visibility==='hidden')return;
            // 只认「__stage 真的渲染出来了」：is-media-hidden 是 Vue 的渲染结果，
            // 别处把 class 摘掉时它就不准了，拿它当判据会提前退出、永远不点跳过。
            var pl=null; try{pl=document.querySelector('.portrait-video-player');}catch(e){}
            if(pl&&pl.querySelector('.portrait-video-player__stage'))return;   // 正片已放行
            var b=null; try{b=p.querySelector('.v32-preroll__skip');}catch(e){return;}
            if(!b)return;
            skipTries++;
            try{ if(b.disabled){ b.disabled=false; b.removeAttribute('disabled'); } b.click(); }catch(e){}
          }

          put();tick();veil();skipPreroll();
          if(document.readyState==='loading')document.addEventListener('DOMContentLoaded',function(){put();tick();veil();skipPreroll();},{once:true});
          window.addEventListener('load',function(){put();tick();veil();skipPreroll();},{once:true});
          setInterval(function(){put();tick();veil();skipPreroll();},1500);
          // 预卷单独走 400ms 快循环：倒计时一归零立刻点掉，不必等整轮 1.5s 扫描
          setInterval(function(){try{skipPreroll();}catch(e){}},400);
        })();
        """;

    // ============================================================
    // GM 兼容层
    // ============================================================
    /// <summary>
    /// config/*.js 是给 Tampermonkey 写的：没有这四个 API 会在第一行就抛错，面板根本不出现。
    /// 注入顺序固定为「脚本 id → 本垫片 → 站点脚本」，所以垫片必须自包含、幂等。
    /// </summary>
    public const string GmShim = """
        (function(){
          if(window.__m3u8dlGmShim) return;
          window.__m3u8dlGmShim = true;
          var NS='m3u8dl_gm:';
          var sid=String(window.__m3u8dlScriptId||'default');
          function keyOf(k){return NS+sid+':'+String(k);}
          function readRaw(k){try{return localStorage.getItem(keyOf(k));}catch(e){return null;}}
          function parse(raw,dflt){if(raw==null)return dflt;try{return JSON.parse(raw);}catch(e){return raw;}}
          window.GM_getValue=function(k,dflt){return parse(readRaw(k),dflt);};
          window.GM_setValue=function(k,v){try{localStorage.setItem(keyOf(k),JSON.stringify(v));}catch(e){}};
          window.GM_deleteValue=function(k){try{localStorage.removeItem(keyOf(k));}catch(e){}};
          window.GM_listValues=function(){var out=[];try{for(var i=0;i<localStorage.length;i++){var k=localStorage.key(i);
            if(k&&k.indexOf(NS+sid+':')===0) out.push(k.slice((NS+sid+':').length));}}catch(e){} return out;};
          window.GM_registerMenuCommand=function(name,fn){(window.__m3u8dlGmMenus=window.__m3u8dlGmMenus||[]).push({name:name,fn:fn});};
          window.GM_addStyle=function(css){try{var s=document.createElement('style');s.textContent=css;
            (document.head||document.documentElement).appendChild(s);return s;}catch(e){return null;}};
          window.GM_setClipboard=function(t){try{navigator.clipboard.writeText(String(t));}catch(e){}};
          window.GM_notification=function(){};
          window.unsafeWindow=window;

          // 同源抓取：站点脚本用它拉分集页 HTML（绕过 frame-ancestors 的限制）。
          // Referer / User-Agent 是浏览器禁止的请求头，丢掉即可 —— fetch 同源本来就会带正确的 Referer。
          window.GM_xmlhttpRequest=function(opt){
            opt=opt||{};
            var method=(opt.method||'GET').toUpperCase();
            var headers={};
            if(opt.headers){for(var k in opt.headers){
              var lk=String(k).toLowerCase();
              if(lk==='referer'||lk==='user-agent'||lk==='cookie'||lk==='origin') continue;
              headers[k]=opt.headers[k];
            }}
            var ctrl=(typeof AbortController!=='undefined')?new AbortController():null;
            var done=false, timer=null;
            function finish(err,res){
              if(done) return; done=true;
              if(timer){clearTimeout(timer);timer=null;}
              if(err){ if(opt.onerror) try{opt.onerror({error:err,status:0,responseText:''});}catch(e){} return; }
              if(opt.onload) try{opt.onload(res);}catch(e){console.warn('[gm] onload 抛错',e);}
            }
            if(opt.timeout&&ctrl) timer=setTimeout(function(){try{ctrl.abort();}catch(e){}
              finish('timeout'); if(opt.ontimeout) try{opt.ontimeout({});}catch(e){}},opt.timeout);
            fetch(opt.url,{method:method,headers:headers,body:opt.data,credentials:'include',
                           signal:ctrl?ctrl.signal:undefined,redirect:'follow'})
              .then(function(r){return r.text().then(function(txt){
                finish(null,{status:r.status,statusText:r.statusText,responseText:txt,
                              responseHeaders:'',finalUrl:r.url,readyState:4});});})
              .catch(function(e){finish(String((e&&e.message)||e));});
            return {abort:function(){try{if(ctrl)ctrl.abort();}catch(e){} finish('abort');}};
          };
          console.log('[nm3u8dl] GM 兼容层就绪 · scriptId='+sid);
        })();
        """;

    // ============================================================
    // iframe 桥：站点脚本的「iframe 模式」在内置浏览器里的必要配件
    // ============================================================
    /// <summary>
    /// 站点脚本会往页面里插隐藏 iframe 逐个加载分集页，然后<b>等 iframe 里把 m3u8 用
    /// <c>postMessage({type:'yo-m3u8', ep, url})</c> 报上来</b>。这段逻辑原本由脚本自己
    /// 注入到 iframe 里（插件不支持逐帧注入时靠页面自带的 hook）；
    /// 在内置浏览器里我们只往主文档注入了脚本，iframe 里没有人说话 —— 于是「iframe 模式」
    /// 全部空等到超时，表现为「12 集只抓到 3 集、其余 ✗」。
    /// <para>
    /// 这段桥用 document-start 注入到<b>所有帧</b>，只在子帧里干活：认自己 URL 上的集号，
    /// 观察 Performance / 视频 src / 页面 HTML 里的 m3u8，再把消息发给父窗口。
    /// 只读观察，不 hook 网络、不改页面行为。
    /// </para>
    /// </summary>
    /// <summary>
    /// 静音页面弹窗：alert / confirm / prompt 一律不弹。
    /// <para>
    /// 站点脚本在「不是列表页」时会 <c>alert('当前页面没有可爬取的剧集列表')</c>（57 的脚本就是这样）。
    /// 内置浏览器无人值守，模态对话框会把整个页面卡住；WebView2 的 ScriptDialogOpening 能兜住，
    /// 但从源头替换更稳（也覆盖站点自己的「请先登录」弹窗）。
    /// </para>
    /// </summary>
    public const string QuietDialogs = """
        (function(){
          try{ window.alert=function(){}; }catch(e){}
          try{ window.confirm=function(){return true;}; }catch(e){}
          try{ window.prompt=function(){return null;}; }catch(e){}
        })()
        """;

    /// <summary>
    /// 把「本站 <c>www.</c> 子域」的请求改回裸域名。
    /// <para>
    /// 为什么会需要它：野果实测 2026-12-11，页面 JS 把播放接口固定写成
    /// <c>https://www.yeguodj.com/api.php/api/playlet/play</c>，而本站的 DNS 记录里
    /// <c>www.yeguodj.com</c> 被解析成 <c>0.0.0.0 / ::</c>（空路由）——
    /// 请求直接 <c>ERR_NAME_NOT_RESOLVED</c>，播放器拿不到地址，<b>整站 0 条</b>：
    /// 页面看着正常、点了就转圈，任何嗅探都抓不到东西（因为根本没有 m3u8 请求）。
    /// 裸域名同一个路径返回 200（已验证），同源之后连 CORS 都不需要。
    /// </para>
    /// <para>
    /// 只在「目标主机 = www + 当前站点裸域名」时改写，绝不碰第三方域名；
    /// 不改请求方法、不改 body、不改响应，嗅探结果与原来完全一致。
    /// </para>
    /// </summary>
    public const string HostFix = """
        (function(){
          try{
            if(window.__nmHostFix) return;
            window.__nmHostFix=1;
            var apex=(location.hostname||'').toLowerCase().replace(/^www\./,'');
            if(!apex) return;
            function fix(u){
              try{
                if(typeof u!=='string') return u;
                var abs=new URL(u,location.href);
                if(abs.protocol!=='http:'&&abs.protocol!=='https:') return u;
                var h=abs.hostname.toLowerCase();
                if(h!=='www.'+apex) return u;          // 只改「本站的 www 子域」
                abs.hostname=apex;
                return abs.href;
              }catch(e){ return u; }
            }
            var of=window.fetch;
            if(of){
              window.fetch=function(input,init){
                try{
                  if(typeof input==='string') input=fix(input);
                  else if(input&&input.url){
                    var nu=fix(input.url);
                    if(nu!==input.url){ try{ input=new Request(nu,input); }catch(e){ input=nu; } }
                  }
                }catch(e){}
                return of.call(this,input,init);
              };
            }
            var xo=XMLHttpRequest.prototype.open;
            XMLHttpRequest.prototype.open=function(m,u){
              try{ arguments[1]=fix(u);               }catch(e){}
              return xo.apply(this,arguments);
            };
          }catch(e){}
        })()
        """;

    public const string FrameBridge = """
        (function(){
          if(window.__nmFrameBridge) return;
          var isTop=false;
          try{ isTop = (window.top===window.self); }catch(e){ isTop=true; }
          if(isTop) return;
          window.__nmFrameBridge=1;

          // 集号：优先认 /episode-N/，其次 ?ep=N，最后才用末尾数字（镜像站路径写法不一致）
          var ep=0;
          try{
            var m=location.pathname.match(/episode[-_\/]?(\d{1,4})(?:[\/?#]|$)/i) ||
                  location.search.match(/[?&](?:ep|episode|vindex|nid|jishu)=?(\d{1,4})/i);
            if(m) ep=parseInt(m[1],10)||0;
          }catch(e){}
          if(!ep) return;

          var sent={},n=0;
          // 站点脚本自己的判据（/m3u8/、?format=m3u8、/hls/ 都算），只抄不发明
          function isMedia(u){
            if(!u||typeof u!=='string') return false;
            return /\.m3u8(?:[?#]|$)/i.test(u) || /\/m3u8(?:\/|[?#]|$)/i.test(u)
                || /[?&](?:type|format)=m3u8/i.test(u) || /\/hls\//i.test(u)
                || /\.mpd(?:[?#]|$)/i.test(u);
          }
          function abs(u){try{return new URL(u,location.href).href;}catch(e){return '';}}
          function tell(u,from){
            if(!u||n>=40) return;
            var a=abs(u); if(!a||!isMedia(a)||sent[a]) return;
            sent[a]=1; n++;
            var msg={type:'yo-m3u8',ep:ep,url:a,from:from||''};
            // 站点脚本在「主文档」监听 message；但若本页自己嵌在播放器 iframe 里，
            // parent 是中间帧，必须同时打给 top 才能落到脚本手里。
            try{ window.parent.postMessage(msg,'*'); }catch(e){}
            try{ if(window.top!==window.parent) window.top.postMessage(msg,'*'); }catch(e){}
          }

          // ① 播放器 SSR 数据：脚本就是拿这两个属性拼 master.m3u8 的。
          //    页面里往往压根没有字面 ".m3u8"，所以这条是主力，不能只扫 HTML 正则。
          function scanPlayer(){
            try{
              var p=document.querySelector('[data-video][data-version]');
              if(!p) return;
              var vid=p.getAttribute('data-video'), ver=p.getAttribute('data-version');
              if(vid&&ver) tell(location.origin+'/media/'+vid+'/'+ver+'/master.m3u8','player');
            }catch(e){}
          }
          // ② JSON-LD VideoObject.contentUrl（SSR 已给出完整地址）
          function scanJsonLd(){
            try{
              var sc=document.querySelectorAll('script[type="application/ld+json"]');
              for(var i=0;i<sc.length;i++){
                var t=(sc[i].textContent||'').trim(); if(!t) continue;
                var d; try{ d=JSON.parse(t); }catch(e){ continue; }
                var arr=Object.prototype.toString.call(d)==='[object Array]'?d:[d];
                for(var j=0;j<arr.length;j++){
                  var o=arr[j]; if(!o||typeof o!=='object') continue;
                  var cu=o.contentUrl||(o.associatedMedia&&o.associatedMedia.contentUrl);
                  if(cu) tell(cu,'jsonld');
                }
              }
            }catch(e){}
          }
          // ③ 运行时：真实请求 / 视频元素 / HTML 里的绝对地址
          function scanPerf(){
            try{ performance.getEntriesByType('resource').forEach(function(e){
              if(e&&e.name&&isMedia(e.name)) tell(e.name,'perf'); }); }catch(e){}
          }
          function scanVideo(){
            try{
              var vs=document.querySelectorAll('video,video source');
              for(var i=0;i<vs.length;i++){ var s=vs[i].currentSrc||vs[i].src; if(s) tell(s,'video'); }
            }catch(e){}
          }
          function scanHtml(){
            try{
              var h=document.documentElement?document.documentElement.outerHTML:'';
              if(!h) return;
              var re=/(?:https?:)?\/\/[^"'\s<>\\]+?\.(?:m3u8|mpd)(?:\?[^"'\s<>\\]*)?/gi,m,k=0;
              while((m=re.exec(h))&&k<20){ tell(m[0],'html'); k++; }
            }catch(e){}
          }

          try{ new PerformanceObserver(function(l){
            l.getEntries().forEach(function(e){
              if(e&&e.name&&isMedia(e.name)) tell(e.name,'perf'); });
          }).observe({entryTypes:['resource']}); }catch(e){}

          // 18 秒内反复扫（脚本的 IFRAME_TIMEOUT_MS 是 15s）：SSR 数据要等 DOM 就绪，
          // 播放器接口要等点击，过早放弃就会白等。
          var times=0,timer=setInterval(function(){
            scanPerf(); scanVideo();
            if(times%2===0) scanPlayer();
            if(times===1||times===4||times===9) scanJsonLd();
            if(times===2||times===5||times===10) scanHtml();
            if(++times>30) clearInterval(timer);
          },600);
          try{ document.addEventListener('DOMContentLoaded',function(){scanPlayer();scanJsonLd();scanPerf();
            scanVideo();},{once:true}); }catch(e){}
          try{ window.addEventListener('load',function(){scanPlayer();scanJsonLd();scanPerf();
            scanVideo();scanHtml();},{once:true}); }catch(e){}
        })();
        """;

    // ============================================================
    // 结果面板读取（每 700ms 一次，只读 JSON，不搬 HTML）
    // ============================================================
    /// <summary>
    /// 读脚本画出来的面板。契约与浏览器插件一致：
    /// <c>#duanju-panel</c> / <c>.duanju-video-row[data-video-url]</c> / <c>#duanju-start</c> / <c>#duanju-summary</c>。
    /// 顺带把「还在跑 / 已停」也读出来：脚本自己按下停止后，开始按钮会重新出现。
    /// </summary>
    public const string ReadPanel = """
        JSON.stringify((function(){
          var p=document.getElementById('duanju-panel');
          var out={has:!!p,running:false,summary:'',status:'',progress:'',rows:[]};
          if(!p) return out;
          var start=p.querySelector('#duanju-start'), stop=p.querySelector('#duanju-stop');
          out.running=!!(stop&&stop.style.display!=='none'&&!stop.hidden);
          if(!out.running&&start) out.running=(start.style.display==='none');
          var s=p.querySelector('#duanju-summary'); if(s) out.summary=(s.textContent||'').trim().slice(0,200);
          // 真实进度在 #duanju-status（「⚡ 9/12 · 抓取第12集…」），
          // #duanju-start-hint 只是静态提示语，拿它当状态会一直显示「就绪」误导用户。
          var st=p.querySelector('#duanju-status'); if(st) out.status=(st.textContent||'').trim().slice(0,160);
          var bar=p.querySelector('#duanju-progress-bar'); if(bar) out.progress=String(bar.style.width||'');
          var rows=p.querySelectorAll('.duanju-video-row[data-video-url]');
          for(var i=0;i<rows.length && i<400;i++){
            var r=rows[i];
            out.rows.push({url:r.getAttribute('data-video-url')||'',
                           name:r.getAttribute('data-video-name')||'',
                           referer:r.getAttribute('data-video-referer')||''});
          }
          return out;
        })())
        """;

    /// <summary>注入脚本前设置脚本 id（GM 垫片按它分命名空间）。</summary>
    public static string ScriptId(string siteId) =>
        $"window.__m3u8dlScriptId={JsString(siteId)};";

    /// <summary>
    /// 把脚本自己的面板**彻底不显示**。
    /// <para>
    /// 与 <see cref="HidePanel"/> 的区别是「时机」：本函数注入的是一条 <c>!important</c> 样式，
    /// 只要提前注入，脚本<b>之后任何时刻</b>创建 / 重绘面板都立刻是 <c>display:none</c>，
    /// 不存在「先闪一下再藏」或「重新渲染后又冒出来」。
    /// </para>
    /// <para>
    /// 为什么可以安全用 <c>display:none</c>：脚本读面板用的是 <c>style.display</c> 内联值、
    /// <c>textContent</c> 与 <c>data-*</c> 属性，全都不受样式表影响（已逐站核对，
    /// 唯一用到 <c>getBoundingClientRect</c> 的是右键菜单定位，属用户交互，不参与抓取）。
    /// 面板仍留在 DOM 里，<see cref="ReadPanel"/> 照常读得到三字段。
    /// </para>
    /// </summary>
    public const string HidePanelStyle = """
        (function(){
          if(document.getElementById('nm-hide-panel')) return 'exists';
          var st=document.createElement('style');
          st.id='nm-hide-panel';
          st.textContent='#duanju-panel,#duanju-ctxmenu{display:none!important;visibility:hidden!important;pointer-events:none!important}';
          (document.head||document.documentElement).appendChild(st);
          return 'ok';
        })()
        """;

    /// <summary>调试用：撤掉隐藏样式，把面板放出来看（MCP <c>run_site_script --showPanel</c>）。</summary>
    public const string RevealPanelStyle = """
        (function(){
          var st=document.getElementById('nm-hide-panel');
          if(st) st.remove();
          return 'revealed';
        })()
        """;

    /// <summary>把脚本面板藏起来：DOM 与尺寸都保留，脚本自己的判断不受影响；调试时可临时显示。</summary>
    public const string HidePanel = """
        (function(){
          if(!document.getElementById('nm-hide-panel')){
            var st=document.createElement('style');
            st.id='nm-hide-panel';
            st.textContent='#duanju-panel,#duanju-ctxmenu{display:none!important;visibility:hidden!important;pointer-events:none!important}';
            (document.head||document.documentElement).appendChild(st);
          }
          var p=document.getElementById('duanju-panel');
          if(!p) return 'no-panel';
          p.style.visibility='hidden'; p.style.pointerEvents='none';
          return 'hidden';
        })()
        """;

    public const string ShowPanel = """
        (function(){
          var st=document.getElementById('nm-hide-panel');
          if(st) st.remove();
          var p=document.getElementById('duanju-panel');
          if(!p) return 'no-panel';
          p.style.visibility='visible'; p.style.pointerEvents='auto';
          return 'shown';
        })()
        """;

    /// <summary>点脚本的「开始爬取」。</summary>
    public const string ClickStart = """
        (function(){
          var p=document.getElementById('duanju-panel');
          if(!p) return 'no-panel';
          var b=p.querySelector('#duanju-start');
          if(!b) return 'no-button';
          if(b.style.display==='none') return 'already-running';
          try{ b.click(); return 'clicked'; }catch(e){ return 'error:'+e; }
        })()
        """;

    public const string ClickStop = """
        (function(){
          var p=document.getElementById('duanju-panel');
          if(!p) return 'no-panel';
          var b=p.querySelector('#duanju-stop');
          if(!b||b.style.display==='none') return 'not-running';
          try{ b.click(); return 'clicked'; }catch(e){ return 'error:'+e; }
        })()
        """;

    /// <summary>JS 字符串字面量（脚本站名里可能有中文与引号）。</summary>
    public static string JsString(string s)
    {
        var sb = new StringBuilder("'");
        foreach (var ch in s ?? "")
        {
            sb.Append(ch switch
            {
                '\\' => "\\\\",
                '\'' => "\\'",
                '\r' => "",
                '\n' => "\\n",
                '\u2028' or '\u2029' => "\\n",
                _ => ch.ToString(),
            });
        }
        return sb.Append('\'').ToString();
    }
}
