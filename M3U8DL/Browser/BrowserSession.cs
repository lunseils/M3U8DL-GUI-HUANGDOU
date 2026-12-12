using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Wv2 = Microsoft.Web.WebView2.WinForms.WebView2;

namespace M3U8DL.Browser;

/// <summary>
/// 页面身份指纹（地址 + 标题 + 播放器源）。MCP 的 <c>probe_page</c> 会把它回给调用方，
/// 用来判断「这一页是不是换过」；逐集导航取消后它只剩这个用途（诊断 / 自动化验证）。
/// </summary>
internal sealed record PageStamp(string Url, string Title, string VideoSrc)
{
    public static readonly PageStamp Empty = new("", "", "");

    public bool SameAs(PageStamp other)
        => string.Equals(Url, other.Url, StringComparison.OrdinalIgnoreCase)
           && string.Equals(Title, other.Title, StringComparison.Ordinal)
           && string.Equals(VideoSrc, other.VideoSrc, StringComparison.Ordinal);
}

/// <summary>
/// 内置浏览器 + 纯 CDP 嗅探。整个过程不注入用户脚本、不依赖浏览器扩展：
/// 订阅 Network 域拿到请求头 / Cookie / 响应体，直接从网络流量与页面 DOM 里取真实播放地址。
/// </summary>
internal sealed partial class BrowserSession : IDisposable
{
    // 固定的只读探测表达式：读标题 / 链接 / 页面文本 / 页面身份指纹，并找出「下一集」控件。
    // 不执行站点提供的任何脚本，只调用浏览器原生 DOM API。
    const string DomProbe = """
        (function(){
          var out={title:document.title||'',url:location.href,html:'',links:[],next:null,stamp:'',bodyKids:0};
          var wantHtml=__WANT_HTML__;
          try{
            // 页面是否已经有内容：空白文档（整页跳转中）体节点为 0。
            out.bodyKids=(document.body?document.body.childElementCount:0);
            // 完整 HTML（含同源 iframe 与 m3u8 线索）只在需要时取一次：
            // outerHTML 序列化 12 万字符 + 走 CDP 传回，单次要几十毫秒；
            // 就绪轮询每 400ms 一次，若每次都带就等于每页搬十几MB，界面自然卡。
            if(wantHtml){
              var parts=[];
              var tags=document.querySelectorAll('a,source,video,iframe');
              for(var i=0;i<tags.length;i++){
                var t=tags[i];
                var v=t.getAttribute('href')||t.getAttribute('src')||t.getAttribute('data-video-url')||'';
                if(v&&/(m3u8|mpd)/i.test(v)) parts.push(v);
              }
              var h=document.documentElement.outerHTML||'';
              // 播放器常被塞进同源 iframe；把 iframe 里的资源与 DOM 一起扫（借鉴猫抓 / m3u8-downloader 的 allFrames 思路）
              try{
                var fs=document.querySelectorAll('iframe');
                for(var f=0;f<fs.length;f++){
                  try{
                    var d=fs[f].contentDocument;
                    if(!d) continue;
                    h+='\n'+(d.documentElement?d.documentElement.outerHTML:'');
                    var vs=d.querySelectorAll('video,source,a,iframe');
                    for(var q=0;q<vs.length;q++){
                      var u=vs[q].getAttribute('src')||vs[q].getAttribute('href')||'';
                      if(u&&/(m3u8|mpd)/i.test(u)) parts.push(u);
                    }
                  }catch(e){}
                }
              }catch(e){}
              out.html=(parts.join('\n')+'\n'+h).slice(0,400000);
            }
            var links=[];
            var as=document.querySelectorAll('a[href]');
            // 分集链接的通用识别（越通用越要防误报，所以只认「明确带集号」的形状）：
            //   文字/地址含「第N集 / 第N话 / 第N話 / 第N期」
            //   路径含 ep12 / episode-12 / play-1-2-3 / watch/xxx-12 / vod/123-1
            //   查询串含 ?ep=12 / ?episode=12 / ?e=12&... / ?ji=3 / ?vindex=3
            // 上一版只认「第N集」与 /play/，动漫站（第N话）、韩剧站（?ep=）、
            // 以及 /watch/、/vod/ 这类路径全都识别不到，分集遍历直接判「本页无分集」。
            var epRe=/(第\s*\d+\s*[集话話期]|(?:^|[^a-z])(?:ep|episode)[-_=.\/]?\d{1,4}(?![0-9])|\/episodes?[-_\/]?\d{1,4}(?=[\/?#&]|$)|(?:play|watch|video|vod|detail|drama)[-_\/][^\/?#]*\d+[-_]\d+|[?&](?:ep|epi|episode|e|ji|vindex|chapter|vid)=\d{1,4}(?:[&#]|$))/i;
            for(var j=0;j<as.length;j++){
              var a=as[j];
              var txt=(a.textContent||'').trim();
              var abs;
              try{abs=new URL(a.getAttribute('href'),location.href).href;}catch(e){continue;}
              if(abs.indexOf(location.hostname)>=0 && epRe.test(txt+' '+abs))
                links.push({url:abs,text:txt});
            }
            out.links=links.slice(0,300);

            // 「下一集」识别：语义属性优先（很多站点按钮只有图标、没有文字，
            // 如 <a id="next-episode" data-episode-nav="true" aria-label="下一集" href=...>），
            // 其次才是文本匹配。上滑 / 手势 / 提示 / 轮播类元素一律排除——
            // 例如「<span class="p-watch-swipe-hint">上滑看下一集</span>」只是提示，点了根本不会切集。
            var strong=/(下一集|下集|下一話|下一话|下一个|继续播放|播放下一集|next(\s+(episode|video|chapter))?|ep\s*next)/i;
            var weak=/^[\s→›»❯▶>》]*$/;
            var all=document.querySelectorAll('a,button,span,div,li');
            function clsOf(el){return (typeof el.className==='string'?el.className:'').replace(/\s+/g,'.').trim();}
            function labOf(el){return (el.textContent||'').replace(/\s+/g,' ').trim();}
            function off(el){return !!(el.disabled||el.getAttribute('disabled')!==null||el.getAttribute('aria-disabled')==='true'||/(disabled|is-disabled|inactive|finished)/i.test(clsOf(el)));}
            // 隐藏元素不能当「下一集」：末集常见的分页箭头 <span class="text-foreground/28">›</span>
            // 平时是被 aria-hidden 藏起来的，点它既不会切集、还会让整轮分析空转 5 秒再改走链接兜底。
            function vis(el){try{return el.getClientRects().length>0;}catch(e){return true;}}
            function hint(el){
              var s=labOf(el)+' '+clsOf(el)+' '+(el.getAttribute('aria-label')||'')+' '+(el.title||'')+' '+(el.id||'');
              return /(hint|swipe|上滑|下滑|滑动|手势|轻扫|提示|tip|guide|轮播|carousel|indicator)/i.test(s);
            }
            function pack(el,label){
              var href=el.getAttribute('href')||'';
              try{ if(href) href=new URL(href,location.href).href; }catch(e){ href=''; }
              if(href&&href.split('#')[0]===location.href.split('#')[0]) href='';
              return {text:label||labOf(el)||(el.getAttribute('aria-label')||''),id:el.id||'',cls:clsOf(el),tag:el.tagName||'',href:href,
                      key:(el.tagName||'')+'|'+(el.id||'')+'|'+clsOf(el)+'|'+labOf(el)};
            }
            var best=null,bestRank=1e9;
            // 语义标记优先，但要区分两类控件：带 href 的链接（能直接导航，最可靠）与
            // 播放器插件里的 JS 按钮（如 xgplayer-epnav 的 <xg-icon aria-label="下一集">，
            // 它 href 为空，点了往往只换播放源、地址不变，会被判成「点了没换集」）。
            // 所以：有 href 的语义链接直接胜出；只有 JS 按钮时先当兜底，仍允许后面的
            // 文本分支拿到带 href 的 <a>（页面里通常有个「下一集」链接）来盖过它。
            var sem=document.querySelectorAll('[data-episode-nav="true"],a[rel="next"],[id*="next-episode"],[class*="next-episode"],[aria-label*="下一集"],[title*="下一集"],[aria-label*="next episode"],[title*="next episode"]');
            var semJs=null;
            for(var s=0;s<sem.length;s++){
              var se=sem[s];
              if(off(se)||hint(se)) continue;   // 语义标记可信：有站点的按钮是悬停才显示的浮层，肉眼不可见但点击有效
              var sl=labOf(se)||se.getAttribute('aria-label')||se.title||'';
              if(/^(上一集|上集|上一話|上一话|上一个|previous|prev)/i.test(sl)) continue;
              if(/(已完结|暂无下一集|没有更多|大结局)/.test(sl)) continue;
              var cand=pack(se,sl);
              if(cand.href){ best=cand; bestRank=-1; break; }
              if(!semJs) semJs=cand;
            }
            if(!best&&semJs){ best=semJs; bestRank=2000; }
            // 第二优先：强文本（包含匹配，兼容「下一集 ▶」「Next Episode 2」）；弱箭头兜底
            for(var k=0;k<all.length;k++){
              var el=all[k], label=labOf(el);
              if(label.length===0||label.length>32) continue;
              if(hint(el)) continue;
              if(/^(上一集|上集|上一話|上一话|上一个|previous|prev)/i.test(label)) continue;
              var isStrong=strong.test(label);
              if(!isStrong&&!weak.test(label)) continue;
              if(off(el)) continue;
              var tag=(el.tagName||'').toLowerCase();
              // 纯箭头（› / » / →）必须同时满足「真的可交互」且「看得见」：
              // 末集的分集列表分页指示器就是 <span class="text-foreground/28">›</span>，
              // 既不渲染也不可点，误当成下一集只会白等 5 秒再改走链接兜底。
              // 写着「下一集」的强文本不受此限（悬停才显示的浮层按钮照样可信）。
              if(!isStrong&&tag!=='a'&&tag!=='button') continue;
              if(!isStrong&&!vis(el)) continue;
              if(/(已完结|暂无下一集|没有更多|大结局)/.test(label)) continue;
              var rank=(tag==='a'?0:tag==='button'?1:tag==='span'?2:5)*100+label.length;
              if(!isStrong) rank+=1000;
              if(rank<bestRank){ bestRank=rank; best=pack(el,label); }
            }
            out.next=best;
          }catch(e){}
          try{
            var vv=document.querySelector('video');
            out.stamp=location.href+'\u0001'+(document.title||'')+'\u0001'+((vv&&(vv.currentSrc||vv.src))||'');
          }catch(e){}
          return JSON.stringify(out);
        })()
        """;


    const string PlayProbe = """
        (function(){try{
          function find(doc,depth){
            var v=doc.querySelector('video');if(v)return v;if(depth>2)return null;
            var fs=doc.querySelectorAll('iframe');
            for(var i=0;i<fs.length;i++){
              try{var d=fs[i].contentDocument;if(!d)continue;var x=find(d,depth+1);if(x)return x;}catch(e){}
            }
            return null;
          }
          var v=find(document,0);
          if(!v) return 'no-video';
          if(v.paused){v.muted=true;var p=v.play();if(p&&p.catch)p.catch(function(){});}
          return (v.readyState>0||!!(v.currentSrc||v.src))?'played':'no-source';
        }catch(e){return 'error';}})()
        """;

    /// <summary>
    /// 找「该点哪里才能起播」：返回舞台内的播放键中心坐标（没有播放键就是舞台中心）。
    /// <para>
    /// 荔枝 liz01.com 实测：&lt;video&gt; 自带 <c>blob:</c> 源、<c>play()</c> 也返回成功，
    /// 但清单 <c>/api/v1/cdn/video/{id}/manifest.m3u8</c> 只有<b>真实点击</b>播放键才会去拉 ——
    /// 合成 click 与 play() 都唤不起它，整部剧 0 条。真点击必须由 CDP Input 域派发（isTrusted=true），
    /// 所以这里只负责算坐标，点击交给 <c>ClickAtAsync</c>。
    /// </para>
    /// <para>
    /// 只认「落在这块舞台矩形里」的可点元素：页面别处的「点我播放」多半是广告跳转，
    /// 点下去会把会话带离剧集页。
    /// </para>
    /// </summary>
    internal const string PlayPointProbe = """
        (function(){
          function rectOf(el){try{var b=el.getBoundingClientRect();return (b&&b.width>=8&&b.height>=8)?b:null;}catch(e){return null;}}
          // 「真的能点」：有盒子、不是 display:none/visibility:hidden、opacity>0、pointer-events 没被关掉。
          // 荔枝 liz01.com 实测：控制条 .vp-bar 是 opacity:0 + pointer-events:none 的隐藏层，
          // 只看 offsetParent 会把它当成可点目标，点下去落在空气里，一集都抓不到。
          function clickable(el){
            try{
              if(!(el.getClientRects().length||el.offsetParent))return false;
              var s=getComputedStyle(el);
              if(!s)return true;
              if(s.display==='none'||s.visibility==='hidden')return false;
              if(parseFloat(s.opacity)===0)return false;
              if(s.pointerEvents==='none')return false;
            }catch(e){}
            return true;
          }
          function cls(el){try{var c=el.className;return typeof c==='string'?c:'';}catch(e){return '';}}
          function inside(b,sb){var mx=b.left+b.width/2,my=b.top+b.height/2;
            return mx>=sb.left-2&&mx<=sb.right+2&&my>=sb.top-2&&my<=sb.bottom+2;}

          // ① 舞台：最大的可见 video；没有 video 再退到播放器容器 / 播放器 iframe
          var stage=null,stageArea=0;
          try{
            var vs=document.querySelectorAll('video');
            for(var i=0;i<vs.length&&i<8;i++){
              var b=rectOf(vs[i]); if(!b||!clickable(vs[i]))continue;
              var a=b.width*b.height; if(a>stageArea){stage=vs[i];stageArea=a;}
            }
          }catch(e){}
          if(!stage){
            var sel=['#player','.player','[class*="player"]','[class*="Player"]','iframe[src*="player"]'];
            for(var s=0;s<sel.length&&!stage;s++){
              var ns=null; try{ns=document.querySelectorAll(sel[s]);}catch(e){continue;}
              for(var j=0;j<ns.length&&j<6;j++){
                var rb=rectOf(ns[j]); if(!rb||!clickable(ns[j]))continue;
                var rbA=rb.width*rb.height; if(rbA>stageArea){stage=ns[j];stageArea=rbA;}
              }
            }
          }
          if(!stage) return JSON.stringify({x:-1,y:-1,why:'no-stage'});
          try{ stage.scrollIntoView({block:'center',inline:'center'}); }catch(e){}
          var sb=rectOf(stage); if(!sb) return JSON.stringify({x:-1,y:-1,why:'no-rect'});

          // 已经在播了就别点：点一下会把它暂停（荔枝实测：清单已发出，补点那一手反而把播放按停）。
          var playing=0;
          try{
            if(stage.tagName==='VIDEO'&&!stage.paused&&stage.readyState>=2&&stage.currentTime>0.2)playing=1;
          }catch(e){}

          // ② 播放键：只认标准播放器的大播放键（各播放器写死在固定类名上），而且必须「真能点」。
          //    找不到就点播放器中心 —— 用户手点也是这个位置。
          var best=null,why='stage';
          var canon=['.player__play','.vjs-big-play-button','.xgplayer-start','.dplayer-play-icon',
                     '.prism-big-play-btn','.jw-display-icon-container','[class*="big-play"]',
                     '[class*="bigPlay"]','[class*="play-btn"]','[class*="playBtn"]',
                     '[class*="play-button"]','[aria-label="播放"]','[title="播放"]'];
          // 竖向上避开顶部（返回/标题）与底部（控制条）：大播放键几乎都在中间
          var yLo=sb.top+sb.height*0.08, yHi=sb.bottom-sb.height*0.08;
          for(var c0=0;c0<canon.length&&!best;c0++){
            var cn=null; try{cn=document.querySelectorAll(canon[c0]);}catch(e){continue;}
            for(var c1=0;c1<cn.length&&c1<6;c1++){
              var el=cn[c1],cb=rectOf(el);
              if(!cb||!clickable(el)||!inside(cb,sb))continue;
              var mx=cb.left+cb.width/2, my=cb.top+cb.height/2;
              if(my<yLo||my>yHi)continue;
              if(cb.width*cb.height>stageArea*0.6)continue;
              best=el; why='canon:'+canon[c0]; break;
            }
          }

          // ③ 落点那一摞元素里，压在播放键之上、又不是播放键自己/它的祖先的，才是要剥的遮挡。
          //    绝不能碰播放键的祖先：pointer-events:none 会连子节点一起废掉，点击就穿到 body 上了。
          var tgt=best||stage;
          var tr=rectOf(tgt)||sb;
          var tx=best?tr.left+tr.width/2:sb.left+sb.width/2;
          var ty=best?tr.top+tr.height/2:sb.top+sb.height/2;
          var peeled=0,peelWhat=[];
          var stack=[]; try{ stack=document.elementsFromPoint(tx,ty)||[]; }catch(e){}
          var firstSafe=stack.length;
          for(var k=0;k<stack.length;k++){
            var e0=stack[k]; if(!e0)continue;
            var relates=false;
            try{ relates=(e0===tgt)||tgt.contains(e0)||e0.contains(tgt); }catch(e){ relates=(e0===tgt); }
            if(relates){ firstSafe=k; break; }
          }
          for(var k2=0;k2<firstSafe;k2++){
            var e2=stack[k2];
            if(!e2||e2===stage)continue;
            if(!clickable(e2))continue;          // 本来就不吃点击的层，不用动它
            var href=''; try{ href=e2.getAttribute?e2.getAttribute('href')||'':''; }catch(e){}
            var offsite=false;
            if(href){ try{ offsite=new URL(href,location.href).host!==location.host; }catch(e){ offsite=false; } }
            try{
              if(offsite){ e2.style.display='none'; e2.style.visibility='hidden'; e2.style.pointerEvents='none'; }
              else { e2.style.pointerEvents='none'; }
              peeled++; if(peelWhat.length<6)peelWhat.push(e2.tagName+'.'+cls(e2).slice(0,26));
            }catch(e){}
          }

          if(tx<4||ty<4||tx>window.innerWidth-4||ty>window.innerHeight-4)
            return JSON.stringify({x:-1,y:-1,why:'out-of-viewport',peeled:peeled});
          return JSON.stringify({x:Math.round(tx),y:Math.round(ty),why:why,peeled:peeled,
                                 play:playing,peelWhat:peelWhat,stackN:stack.length});
        })()
        """;

    sealed class Pending
    {
        public string Url = "";
        public string Page = "";
        public string Type = "";
        public string Mime = "";
        public bool ScanBody;
        /// <summary>请求结束时刻（TickCount64；0 = 仍在途）。用于判断这条记录还能不能删。</summary>
        public long DoneAt;
        public Dictionary<string, string> Headers { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    Wv2 _view = new();   // 非 readonly：浏览器主进程退出后要换一个全新控件重建（见 RebuildAsync）
    readonly MediaSniffer _sniffer = new();
    readonly ConcurrentDictionary<string, Pending> _pending = new();
    /// <summary>当前剧的键（抹掉集号段）：换到另一部剧时据此清空上一部的嗅探结果。</summary>
    string _seriesKey = "";
    CoreWebView2DevToolsProtocolEventReceiver? _reqRecv, _extraRecv, _respRecv, _finishRecv, _failRecv;
    /// <summary>Console 面板的事件源：脚本日志与未捕获异常。</summary>
    CoreWebView2DevToolsProtocolEventReceiver? _consoleRecv, _exceptionRecv;
    TaskCompletionSource<bool>? _navTcs;
    /// <summary>最近一次显式导航的地址；导航失败时用它自动重试一次（多级跳转偶发 ConnectionAborted）。</summary>
    string? _pendingNav;
    int _pendingRetry;
    CancellationTokenSource? _crawlCts;
    string _ua = "";
    string _dataDir = "";
    /// <summary>实际生效的启动参数组合（正常模式 / 兼容模式 · 单进程 / 兼容模式），只用于日志。</summary>
    string _modeLabel = "正常模式";
    int _requestCount;
    int _runId;
    bool _cdpReady, _disposed;
    /// <summary>已拦下的弹窗数（window.open / target=_blank）。状态栏与 MCP 用它做验证。</summary>
    int _popupBlocked;

    /// <summary>本次分析已经抓过的页面地址（归一化）。分集链接兜底时用来跳过重复集，
    /// 否则会从第 1 集重走一遍，连续 3 集没新流后才收手，白等十几秒。</summary>
    readonly HashSet<string> _visitedPages = new(StringComparer.OrdinalIgnoreCase);

    // 缓存 _currentUrl 的互斥锁（跨线程读 CoreWebView2 会抛，统一读缓存）
    readonly object _urlGate = new();

    /// <summary>
    /// 在途请求表（requestId → 记录）的清扫阈值与宽限期。
    /// <para>
    /// 旧实现只在「命中媒体」的分支里顺手清理，而那里对普通请求早就 return 了 ——
    /// 一次页面加载几百个 js/css/图片请求全部留在表里，翻几页就涨到几千条，
    /// 每条还带一个请求头字典。现在请求一结束就打结束戳，超过宽限期统一回收。
    /// </para>
    /// </summary>
    const int PendingSweepAt = 600;
    const long PendingGraceMs = 5000;

    public Control View => _view;
    public MediaSniffer Sniffer => _sniffer;
    /// <summary>MCP 调试服务读取用：当前是否正在逐集分析。</summary>
    public bool IsAnalyzing { get; private set; }
    /// <summary>MCP 调试服务读取用：浏览器当前地址（缓存值，避免跨线程读 CoreWebView2 报错）。</summary>
    public string CurrentUrl { get { lock (_urlGate) return _currentUrl; } }
    string _currentUrl = "";

    // ============================================================
    // 入库闸门：只有「用户主动抓取」时才写入结果表
    // ============================================================
    /// <summary>
    /// 主动抓取的嵌套计数（一键分析 / 补漏 / 站点脚本用）。用计数而不是布尔：
    /// 补漏可能在一键分析内部调用，先结束的那个不能把闸门关掉。
    /// </summary>
    int _gateHold;

    /// <summary>
    /// 是否允许「写入结果表」：只认用户手动触发的三种动作 —— 一键分析、站点脚本、补漏。
    /// <para>
    /// <b>网络请求本身不设限</b>：页面照常预加载、播放器照常播，这是浏览器该有的行为，
    /// 也是各站页面逻辑依赖的（拦掉请求会让播放器停在错误态，手动点播放也救不回来）。
    /// 被限制的只是<b>收录</b>：页面自己拉取的推荐位预览流、广告流只走网络，不进结果列表，
    /// 否则用户什么都没点，列表里就已经躺着一堆别的剧的地址。
    /// </para>
    /// <para>
    /// 收口在 <see cref="MediaSniffer.CollectGuard"/>：写结果表的入口有十来个（网络请求、
    /// 响应体映射、播放接口、补漏、站点脚本、整季预取…），逐个加判断迟早漏一个，而漏掉的那个
    /// 必然表现为「没点一键分析，列表里却冒出一条」。
    /// </para>
    /// </summary>
    public bool MediaCollectOpen => IsAnalyzing || SiteScriptRunning || Volatile.Read(ref _gateHold) > 0;

    /// <summary>打开入库闸门，<c>Dispose</c> 时关闭。用 <c>using</c> 保证异常路径也能复位。</summary>
    public IDisposable OpenMediaGate(string reason)
    {
        Interlocked.Increment(ref _gateHold);
        Log.Debug("网络", $"入库闸门打开：{reason}");
        return new GateHold(this, reason);
    }

    sealed class GateHold(BrowserSession owner, string reason) : IDisposable
    {
        int _done;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) != 0) return;
            Interlocked.Decrement(ref owner._gateHold);
            owner.Log.Debug("网络", $"入库闸门关闭：{reason}");
        }
    }

    /// <summary>已拦下的弹窗数。用于确认拦截真的在工作（MCP get_analysis_status 与状态栏都读它）。</summary>
    public int PopupBlocked => Volatile.Read(ref _popupBlocked);

    /// <summary>
    /// 页面此刻的地址。优先问 WebView2，拿不到才用缓存的 <see cref="CurrentUrl"/>。
    /// <para>
    /// 为什么不能直接用 <see cref="CurrentUrl"/>：它只在 <c>NavigationCompleted</c> 和显式导航时更新，
    /// 单页应用（各类短剧站几乎都是）点进剧集走的是 <c>history.pushState</c>，不换文档也不触发
    /// NavigationCompleted —— 缓存的地址会一直停在上一次全页导航，表现为「在剧集页点收藏，
    /// 收进去的是首页」。
    /// </para>
    /// </summary>
    public string LiveUrl
    {
        get
        {
            try
            {
                var s = _view.CoreWebView2?.Source ?? "";
                if (s.Length > 0 && !s.StartsWith("about:", StringComparison.OrdinalIgnoreCase)) return s;
            }
            catch { }
            return CurrentUrl;
        }
    }

    /// <summary>页面标题（剧集站上通常就是剧名）。取不到返回空串。</summary>
    public string LiveTitle
    {
        get
        {
            try { return _view.CoreWebView2?.DocumentTitle ?? ""; } catch { return ""; }
        }
    }

    /// <summary>
    /// 把「浏览器当前真正所在的页」同步给嗅探器，供 <c>DeriveName</c> 取剧名 / 推集号。
    /// <para>
    /// 为什么必须挂在导航事件上：嗅探器的页面标题以前**只在一键分析的主循环里**更新
    /// （<c>_sniffer.SetPage</c>）。用户手动点播放、点分集列表时根本没人更新它，
    /// 于是标题一直停在上一个站点 —— 实测在 2048 站分析完再打开黄果某剧，手动点出来的
    /// 14 条全被命名成「2048原创 第NN集」，剧名与集号都是别的剧的。
    /// </para>
    /// <para>
    /// 标题为空时不要覆盖已有值：SPA 刚 pushState 那一瞬 DocumentTitle 还是空的，
    /// 拿空串覆盖会把刚拿到的正确剧名冲掉。
    /// </para>
    /// </summary>
    void SyncSnifferPage()
    {
        var url = LiveUrl;
        if (url.Length == 0 || url.StartsWith("about:", StringComparison.OrdinalIgnoreCase)) return;
        var title = LiveTitle;
        _sniffer.SetPage(title.Length > 0 ? title : _sniffer.PageTitle, url);
    }
    /// <summary>MCP：在当前页执行只读探测表达式，返回字符串结果。</summary>
    public Task<string> McpEvalAsync(string expression) => EvalAsync(expression, "MCP");

    /// <summary>MCP：读取当前页结构化信息（不含大段 HTML，避免一次吐几十万字符）。</summary>
    public async Task<string> McpPageInfoAsync()
    {
        var p = await ProbeAsync();
        var links = new JsonArray();
        foreach (var (url, text) in p.Links.Take(200))
            links.Add(new JsonObject { ["url"] = url, ["text"] = text });
        return new JsonObject
        {
            ["title"] = p.Title,
            ["url"] = p.Url,
            // probe_page 刻意不取整页 HTML（几百 KB，读进 MCP 没有意义），所以 htmlLength 常态是 0。
            // 单独给个显式标记，避免调用方把「没取」误读成「页面没加载」——标题和链接才是判断依据。
            ["htmlFetched"] = p.Html.Length > 0,
            ["htmlLength"] = p.Html.Length,
            ["links"] = links,
            ["next"] = new JsonObject
            {
                ["key"] = p.NextKey,
                ["text"] = p.NextText,
                ["href"] = p.NextHref,
            },
            ["stamp"] = new JsonObject
            {
                ["url"] = p.Stamp.Url,
                ["title"] = p.Stamp.Title,
                ["videoSrc"] = p.Stamp.VideoSrc,
            },
        }.ToJsonString();
    }

    /// <summary>
    /// 回收已结束的在途记录。只在表变大时才逐个看，正常浏览（表里只有几十条）
    /// 连一次遍历都不做。
    /// </summary>
    void SweepPending()
    {
        if (_pending.Count <= PendingSweepAt) return;
        var now = Environment.TickCount64;
        foreach (var kv in _pending)
            if (kv.Value.DoneAt != 0 && now - kv.Value.DoneAt > PendingGraceMs)
                _pending.TryRemove(kv.Key, out _);
        // 并发狂发请求时可能一次清不干净：再硬删一批最旧的，保证有界
        if (_pending.Count > PendingSweepAt * 2)
            foreach (var k in _pending.Keys.Take(200)) _pending.TryRemove(k, out _);
    }
    public event Action<SniffedMedia>? MediaFound
    {
        add => _sniffer.Added += value;
        remove => _sniffer.Added -= value;
    }

    /// <summary>同一条流的请求头被补全（例如 extraInfo 才带 Cookie）。</summary>
    public event Action<SniffedMedia>? MediaUpdated
    {
        add => _sniffer.Updated += value;
        remove => _sniffer.Updated -= value;
    }

    /// <summary>结果被整体清空（重新分析前）：界面要跟着清表，否则同一条流会显示两遍。</summary>
    public event Action? MediaCleared
    {
        add => _sniffer.Cleared += value;
        remove => _sniffer.Cleared -= value;
    }
    public event Action<string>? Status;

    /// <summary>导航状态变化（开始 / 完成 / 前进后退栈变化）：地址栏与前进后退按钮据此刷新。</summary>
    public event Action? NavStateChanged;

    /// <summary>一键分析日志；界面底部面板订阅它即可实时显示。</summary>
    public AnalysisLog Log { get; } = new();

    /// <summary>
    /// 公共的「少开子进程」参数。本机（受限环境）对 Chromium 能拉起的子进程数量有硬上限，
    /// 跨站导航时 Chromium 默认会为每个站点新开一个渲染进程（站点隔离），一旦超限就
    /// <c>ACCESS_DENIED</c> → 导航 <c>ConnectionAborted</c>，界面表现为「换了网址打不开、白板」。
    /// 这里把进程数压到最低：
    /// <list type="bullet">
    /// <item><c>--renderer-process-limit=1</c>：最多一个渲染进程，后续站点复用同一个；</item>
    /// <item><c>--process-per-site</c>：同一站点固定复用同一进程，不再为同站新开；</item>
    /// <item><c>SpareRendererForSitePerProcess</c>：关掉「预启一个空闲渲染进程」——
    ///   它常常一启动就被系统拒绝（就是日志里刷屏的 Utility/GPU 退出）。</item>
    /// </list>
    /// </summary>
    const string FewProcessArgs =
        "--renderer-process-limit=1 " +
        "--process-per-site ";
    /// <summary>关掉遮挡检测与「预启空闲渲染进程」。</summary>
    const string FeaturesLite =
        "--disable-features=CalculateNativeWinOcclusion,SpareRendererForSitePerProcess";
    /// <summary>兼容模式额外关掉站点隔离（每站一个进程 → 共用一个）。</summary>
    const string FeaturesNoIsolation =
        "--disable-features=CalculateNativeWinOcclusion,SpareRendererForSitePerProcess,IsolateOrigins,site-per-process";
    /// <summary>关掉后台定时器节流与渲染进程降级，保证切回页面时不用等它「解冻」。</summary>
    const string KeepAwakeArgs =
        "--disable-background-timer-throttling " +
        "--disable-backgrounding-occluded-windows " +
        "--disable-renderer-backgrounding";

    /// <summary>
    /// 放行证书错误。
    /// <para>
    /// 短剧/影视站大量存在证书配置不规范的情况（自签、域名与 SAN 不符、证书过期），
    /// 浏览器里用户能点「继续前往」，但 XHR 没有这个交互机会，只能由宿主放行 ——
    /// 不放行时接口全是 <c>ERR_CERT_COMMON_NAME_INVALID</c>，播放器拿不到地址，一键分析永远 0 条。
    /// 下载工具放行站点证书是常规做法（yt-dlp 的 <c>--no-check-certificates</c> 同理）。
    /// </para>
    /// <para>
    /// <b>它解决不了「域名被运营商/反诈劫持」</b>：实测 <c>www.yeguodj.com</c> 是被联通反诈页
    /// 顶替的（返回「国家反诈中心…提醒」页面），证书自然对不上，放行后也只是从
    /// <c>ERR_CERT_COMMON_NAME_INVALID</c> 变成 <c>ERR_FAILED</c>（反诈页没有 CORS 头）。
    /// 那种情况只能换入口域名，程序层面无解。
    /// </para>
    /// </summary>
    const string CertArgs = "--ignore-certificate-errors";

    /// <summary>
    /// 语言固定成简体中文。
    /// <para>
    /// 不固定时 WebView2 跟随系统/CLI 语言，黄果这类做了 i18n 的站会按
    /// <c>navigator.language</c> 自己跳到 <c>/en/video/{id}/ep-3/</c>：页面上剧名变成
    /// <c>The Anywhere Door Ep. 3</c>、分集链接也带 <c>/en/</c> 前缀，按地址合成下一集时
    /// 直接 404/ConnectionAborted（实测逐集爬到第 4 集开始连环失败）。
    /// 固定 <c>--lang=zh-CN</c> 后站点只给中文页，剧名与分集地址都是干净的。
    /// </para>
    /// </summary>
    const string LocaleArgs = "--lang=zh-CN";

    /// <summary>
    /// 浏览器启动参数。三件事：
    /// 1. 关掉 Windows 原生遮挡检测（CalculateNativeWinOcclusion）—— 窗口被别的窗口盖住、
    ///    最小化到托盘、或切换到下载页时，Chromium 会把渲染进程判成"不可见"并挂起，
    ///    此时所有 DevTools 协议调用都会石沉大海，界面表现为"浏览器卡死/没响应"。
    /// 2. 关掉后台定时器节流与渲染进程降级，保证切回页面时不用等它"解冻"。
    /// 3. 限制子进程数量（见 <see cref="FewProcessArgs"/>），避免跨站导航时进程创建被系统拒绝。
    /// </summary>
    static readonly CoreWebView2EnvironmentOptions RuntimeOptions = new()
    {
        AdditionalBrowserArguments = FewProcessArgs + FeaturesLite + " " + KeepAwakeArgs + " " + CertArgs + " " + LocaleArgs,
    };

    /// <summary>
    /// 兼容模式参数：在 <see cref="RuntimeOptions"/> 基础上加 <c>--no-sandbox</c>，
    /// 并进一步关掉站点隔离 —— 受限环境里「每站一个进程」正是子进程超限的直接原因，
    /// 关掉之后所有站点共用一个渲染进程，跨站跳转不再需要新建进程。
    /// <para>
    /// 为什么需要它：在受限运行环境（低权限令牌、被安全软件挂钩、某些虚拟化/远程会话）里，
    /// Chromium 渲染进程会因为拿不到沙箱所需权限而直接退出，表现为
    /// <c>RenderProcessExited · exit 0x5 (ACCESS_DENIED)</c>；此后所有导航都是
    /// ConnectionAborted、所有 <c>ExecuteScriptAsync</c> 都会挂死到超时，
    /// 界面上就是「浏览器白板 / 一直转圈」，而日志里除了崩溃没有别的原因。
    /// </para>
    /// <para>
    /// 关掉沙箱与站点隔离都会降低网页之间的隔离强度，所以**只在探测确认渲染进程确实起不来之后**
    /// 才启用（见 <see cref="InitAsync"/>），正常环境永远走 <see cref="RuntimeOptions"/>。
    /// </para>
    /// </summary>
    static readonly CoreWebView2EnvironmentOptions CompatOptions = new()
    {
        AdditionalBrowserArguments =
            "--no-sandbox " +
            "--single-process " +          // 全部跑在浏览器进程里：跨站导航不再需要新进程
            FeaturesNoIsolation + " " + KeepAwakeArgs + " " + CertArgs + " " + LocaleArgs,
    };

    /// <summary>
    /// 兼容模式的兜底参数：不开 <c>--single-process</c>（那是 WebView2 未公开支持的用法，
    /// 极少数机器上会在 <c>EnsureCoreWebView2Async</c> 直接抛异常），只关站点隔离 + 限制进程数。
    /// 进程预算比单进程紧，但至少不会连浏览器都起不来。
    /// <para>
    /// <b>为什么还要关 GPU</b>：本机的子进程配额只够极少数进程，多进程模式下默认 6 个
    /// （浏览器 / GPU / 网络 / 存储 / 渲染 / 崩溃上报）会被系统直接拒掉，表现就是导航
    /// <c>ConnectionAborted</c>。GPU 进程是这里最不必要的一个 —— 抓流不需要硬件加速，
    /// 关掉后少一个进程，往往刚好落回配额内。软件渲染对「看网页 + 嗅探 m3u8」没有可感知影响。
    /// </para>
    /// </summary>
    static readonly CoreWebView2EnvironmentOptions CompatMultiProcessOptions = new()
    {
        AdditionalBrowserArguments =
            "--no-sandbox " + FewProcessArgs +
            "--disable-gpu --disable-software-rasterizer --disable-gpu-compositing " +
            FeaturesNoIsolation + " " + KeepAwakeArgs + " " + CertArgs + " " + LocaleArgs,
    };

    /// <summary>是否已退到兼容模式（<c>--no-sandbox</c>）。界面可据此提示用户。</summary>
    public bool SandboxDisabled { get; private set; }

    /// <summary>
    /// 兼容模式用户数据目录的后缀。<b>浏览器参数一变，这个后缀必须跟着变</b>：
    /// 同一个目录换上另一套启动参数再建环境，Chromium 会直接返回
    /// <c>ERROR_INVALID_STATE (0x8007139F)</c>，表现成「兼容模式重建失败」。
    /// 换后缀 = 换一个干净目录，代价只是要重新建一次配置（几百毫秒）。
    /// </summary>
    const string CompatDirSuffix = "-compat2";

    /// <summary>
    /// 兼容模式记忆文件。本机一旦确认「沙箱里渲染进程起不来」，那是个稳定结论；
    /// 不记住的话每次启动都要先白建一个注定失败的环境（实测首启会在
    /// <c>%AppData%</c> 下留一份 358MB 的 <c>webview2</c> 目录、多等一次 3 秒探测、
    /// 日志里还多一条吓人的「渲染进程起不来」），然后才换目录重建。
    /// 这里只存一个存在性标记，删掉文件即回到「重新探测」。
    /// </summary>
    static string CompatMarkFile => Path.Combine(AppPaths.ConfigDir, "browser-compat.flag");

    static bool _compatRemembered = File.Exists(SafeMarkPath());

    static string SafeMarkPath()
    {
        try { return CompatMarkFile; } catch { return ""; }
    }

    /// <summary>记号落盘 / 清除。失败不影响功能，只是下次启动会重新探测一遍。</summary>
    static void RememberCompat(bool on)
    {
        _compatRemembered = on;
        try
        {
            if (on)
            {
                Directory.CreateDirectory(AppPaths.ConfigDir);
                File.WriteAllText(CompatMarkFile, "compat");
            }
            else if (File.Exists(CompatMarkFile)) File.Delete(CompatMarkFile);
        }
        catch { }
    }

    /// <summary>浏览器进程出问题时抛出：(是否需要重建控件, 原因描述)。宿主界面据此自动恢复。</summary>
    public event Action<bool, string>? Crashed;

    /// <summary>重建控件后抛出新的 WebView2，宿主需要把它重新挂到界面上。</summary>
    public event Action<Control>? ViewReplaced;

    /// <summary>状态提示与日志同源：用户在状态栏看到的每一步都会留在日志里。</summary>
    void Say(string message, LogLevel level = LogLevel.Info, string category = "流程")
    {
        Log.Add(level, category, message);
        Status?.Invoke(message);
    }

    public async Task InitAsync()
    {
        McpDebugServer.Attach(this);   // 本机 MCP 调试服务指向当前浏览器会话
        // 结果表收口：入库统一经过 MediaSniffer.Add，这里把「是否收录」绑到主动抓取态。
        // 手动点播放只放行网络请求、不进列表（见 MediaCollectOpen）。
        _sniffer.CollectGuard = () => MediaCollectOpen;
        // 入库地址兜底：2048 这类站的裸 CDN（…/jpd|jpe|jpf/…m3u8）不带鉴权参数，直连必 403。
        // 嗅探 / 响应体扫描 / 补漏 / 站点脚本 拿到的都是页面原始地址，统一按站点适配器
        // 换成解码代理，避免结果表里出现「一条能下、一条 403」。
        _sniffer.UrlRewriter = static (url, page) => EpisodeApiHttp.RewriteForSite(url, page);

        // 内核自检（放在最前面）：内置浏览器用的是 Evergreen WebView2 —— 也就是本机 Edge 的
        // Chromium 内核，跟着 Edge 一起打安全补丁，体积只有 CEF/Electron 的几十分之一。
        // 代价是「Runtime 可能没装」：那种机器上 CreateAsync 只会抛 0x80070002 之类的泛化错误，
        // 用户完全不知道要装什么。这里先探版本，探不到就给一句能照着做的提示；
        // 探到了就把版本写进日志 —— 内核版本是报障时必须提供的第一项信息。
        try
        {
            var coreVersion = CoreWebView2Environment.GetAvailableBrowserVersionString();
            Log.Debug("初始化", $"WebView2 内核 {coreVersion}（Evergreen，随 Edge 自动更新）");
            RunTrace.Mark("WebView2 内核 " + coreVersion);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                "本机没有可用的 WebView2 Runtime（Chromium 内核），内置浏览器无法启动。\n" +
                "请安装 Microsoft Edge WebView2 Runtime（x64 · Evergreen）后重启本程序：\n" +
                "https://go.microsoft.com/fwlink/p/?LinkId=2124703\n" +
                "（Win11 与打过补丁的 Win10 通常已自带；若显示已安装，多半是安全软件拦了 msedgewebview2.exe）",
                ex);
        }

        // 上次启动已确认本机必须无沙箱：直接沿用，不再白建一个注定失败的环境（见 CompatMarkFile）
        if (!SandboxDisabled && _compatRemembered)
        {
            SandboxDisabled = true;
            Log.Debug("初始化", "沿用上次的兼容模式判定（--no-sandbox），跳过沙箱探测");
        }

        // 用户数据目录可能因为「另一个实例还开着」「被安全软件锁住」「目录被改坏」
        // 而让浏览器进程起不来（0x80080005 CO_E_SERVER_EXEC_FAILURE）。
        // 这里按「参数组合 × 目录」的顺序挨个重试，只要有一个能起来就不该打扰用户。
        //
        // 兼容模式优先试「单进程」：本机（受限环境）对 Chromium 能拉起的子进程个数有硬上限，
        // 实测浏览器起完就占 6 个，跨站导航再要一个新渲染进程时直接被拒绝（0x5）——
        // 日志表现是「首个网站能开、换个网站就 ConnectionAborted」。单进程参数下整台机器
        // 只剩 1 个浏览器进程 + 1 个崩溃上报进程，跨站导航实测 30 秒零失败。
        // 单进程在 WebView2 里属于「未公开支持」，所以后面还备了一套普通兼容参数兜底。
        var dirs = CandidateDataDirs();
        // 顺序不能反：本机实测多进程（即便关了 GPU）跨站导航会被系统拒绝
        // （ConnectionAborted / 子进程 0x5），换站就打不开；单进程才能正常跨站。
        // 单进程的代价是页面崩溃没有进程隔离，但它是本机唯一能用的形态。
        var sets = SandboxDisabled
            ? new (CoreWebView2EnvironmentOptions Opt, string Suffix, string Label)[]
              {
                  (CompatOptions, CompatDirSuffix, "兼容模式 · 单进程"),
                  (CompatMultiProcessOptions, CompatDirSuffix + "b", "兼容模式"),
              }
            : [(RuntimeOptions, "", "正常模式")];
        Exception? last = null;
        foreach (var (opt, suffix, label) in sets)
        {
            foreach (var baseDir in dirs)
            {
                var dir = baseDir + suffix;
                try
                {
                    Directory.CreateDirectory(dir);
                    Log.Debug("初始化", $"WebView2 用户数据目录：{dir}（{label}）");
                    var env = await CoreWebView2Environment.CreateAsync(userDataFolder: dir, options: opt);
                    await _view.EnsureCoreWebView2Async(env);
                    if (_disposed) return;
                    _dataDir = dir;
                    _modeLabel = label;
                    Log.Debug("初始化", $"浏览器启动参数组合：{label}");
                    break;
                }
                catch (Exception ex)
                {
                    last = ex;
                    Log.Warn("初始化", $"该目录初始化失败（{Describe(ex)}）：{dir}");
                }
            }
            if (_dataDir.Length > 0) break;
        }
        if (_dataDir.Length == 0)
            throw new InvalidOperationException(
                "内置浏览器初始化失败：浏览器进程无法启动（0x80080005）。" +
                "常见原因：另一个 M3U8DL 窗口还开着占用了浏览器数据目录、安全软件拦截了 msedgewebview2.exe，" +
                "或 WebView2 Runtime 缺失。请先关闭其它窗口/放行安全软件后重试。" +
                (last is null ? "" : $"（最后一次错误：{last.Message}）"), last);

        // 环境创建成功 ≠ 页面跑得起来：受限环境里渲染进程会以 exit 0x5 退出，
        // 之后导航全是 ConnectionAborted、脚本执行全部挂死，界面只表现为「白板 + 转圈」。
        // 这一探就是为它准备的 —— 正常机器几毫秒，确认不可用才退兼容模式（见 CompatOptions）。
        if (!SandboxDisabled && !await RenderUsableAsync(_view))
        {
            Log.Warn("初始化", "渲染进程起不来（受限环境常见 0x5 权限拒绝），尝试兼容模式");
            try
            {
                await RestartViewAsync(_dataDir, CompatOptions);
                SandboxDisabled = await RenderUsableAsync(_view);
            }
            catch (Exception ex)
            {
                Log.Error("初始化", "兼容模式重建失败：" + Describe(ex));
            }
            if (SandboxDisabled)
            {
                RememberCompat(true);   // 结论落盘：下次启动直接走兼容模式
                Say("内置浏览器已启用兼容模式：当前环境不允许渲染进程沙箱，功能与正常模式一致");
            }
            else
            {
                RememberCompat(false);
                // 不再往下走：CoreWebView2 能用但渲染进程跑不起来，继续初始化只会在
                // 取 Settings / 调 CDP 时冒出一堆 NullReference，把真正的原因埋掉。
                throw new InvalidOperationException(
                    "内置浏览器无法启动：WebView2 渲染进程在本机环境下无法运行" +
                    "（Chromium 沙箱被拒绝，渲染进程退出码 0x5），兼容模式也未能恢复。");
            }
        }
        else if (SandboxDisabled && !await RenderUsableAsync(_view))
        {
            // 沿用的兼容模式这次也跑不起来（换了安全软件策略、系统更新都可能这样）：
            // 清掉标记，下次启动回到正常模式重新探测，别把机器永久钉死在兼容模式。
            RememberCompat(false);
            throw new InvalidOperationException(
                "内置浏览器无法启动：本机既不允许渲染进程沙箱，兼容模式下渲染进程也无法运行。" +
                "请检查安全软件是否拦截了 msedgewebview2.exe，或重启程序后重试。");
        }

        var cwv = _view.CoreWebView2!;
        _ua = cwv.Settings.UserAgent;
        // 嗅探器用它给「没有请求头」的候选（DOM 扫描 / JSON 挖出来的）补 UA，
        // 保证每条推送都是完整三段式
        _sniffer.DefaultUserAgent = _ua;
        Log.Debug("初始化", $"WebView2 就绪 · 数据目录：{_dataDir} · UA：{AnalysisLog.OneLine(_ua, 100)}");
        // 子进程数是「跨站打不开」的唯一可量化指标：受限环境里它一旦被系统卡住，
        // 后面所有导航都会 ConnectionAborted。启动时记一笔，排查时至少有个基线。
        Log.Debug("初始化", $"子进程参数：{_modeLabel} · 当前 msedgewebview2 进程 {WebViewProcessCount()} 个");
        cwv.NavigationCompleted += (_, e) =>
        {
            // 导航失败以前是完全静默的：页面停在上一个站点，日志里只有「正在打开 X」，
            // 看起来像点了没反应。跨站跳转在新渲染进程起不来的环境里就会这样，
            // 所以这里必须把错误码记下来，否则没法判断是网络、代理还是被环境拒绝。
            // 这次导航是不是我们自己发起的（地址栏 / Go / MCP）。站点自己跳转时 _pendingNav 为空。
            var requested = _pendingNav is not null;
            if (!e.IsSuccess)
            {
                // 文档已经落在目标地址上 → 这次「失败」是站点自毁（beforeunload 里把 location
                // 改成搜索引擎）被我们取消后，浏览器为那次跳转补报的一条错误。
                // 香蕉 xjdj01 实测：补漏导航 /video/6591/ 时 Source 已经是 /video/6591/，仍报
                // OperationCanceled；不认的话主循环白等 8 秒、补漏再等 6 秒，整站速度砍半。
                if (_pendingNav is not null &&
                    string.Equals(NormUrl(cwv.Source), NormUrl(_pendingNav), StringComparison.OrdinalIgnoreCase))
                {
                    Log.Debug("导航", "已在目标地址（站点自毁被拦后的补报，按成功处理）："
                                      + AnalysisLog.OneLine(cwv.Source, 100));
                    _pendingNav = null;
                    _pendingRetry = 0;
                    _navTcs?.TrySetResult(true);
                    NavStateChanged?.Invoke();
                    return;
                }
                Log.Warn("导航", $"打开失败（{e.WebErrorStatus}）：{AnalysisLog.OneLine(cwv.Source, 120)}"
                                 + $" · 目标={AnalysisLog.OneLine(_pendingNav ?? "(站点自己发起)", 80)} · 重试 {_pendingRetry}");
                // 多级跳转（Google 的 .com → .hk、短链跳板等）偶尔会在最后一步 abort，
                // 文档根本没提交，页面停在 about:blank。这种失败重试一次基本都能落地，
                // 直接放给用户就是「点主页没反应」。
                // 只对「进程/连接类」的临时错误重试：DNS 不存在、404、证书错重试多少次都一样，
                // 反而让用户多等两三秒才看到失败提示。跨站导航时新渲染进程被系统拒绝（0x5）
                // 的恢复窗口正好在 1~2 秒内，所以给两次机会。
                var transient = e.WebErrorStatus is CoreWebView2WebErrorStatus.ConnectionAborted
                    or CoreWebView2WebErrorStatus.ConnectionReset
                    or CoreWebView2WebErrorStatus.ServerUnreachable
                    or CoreWebView2WebErrorStatus.Timeout
                    or CoreWebView2WebErrorStatus.Disconnected
                    // 站点防爬「自毁」：页面在 beforeunload 里把 location 改成搜索引擎，
                    // 我们取消了那次站外导航，浏览器把自己这次导航一并作废（香蕉 xjdj01 实测：
                    // 详情页 → /video/{id}/ 必定 OperationCanceled）。这类取消重试一次就落地，
                    // 不重试的话每一集都要靠收尾补漏再导航一次，整站速度只有油猴脚本的一半。
                    or CoreWebView2WebErrorStatus.OperationCanceled;
                if (_pendingNav is not null && transient && _pendingRetry++ < 2)
                {
                    var retry = _pendingNav;
                    Log.Info("导航", $"1 秒后重试（第 {_pendingRetry} 次）：" + AnalysisLog.OneLine(retry, 100));
                    var t = new System.Windows.Forms.Timer { Interval = 1000 };
                    t.Tick += (_, _) =>
                    {
                        t.Stop();
                        t.Dispose();
                        try
                        {
                            // 重试地址就是当前地址时用 Reload：Navigate 到同一 URL 会被浏览器
                            // 当成「已经在目标页」直接返回，等于什么也没做。
                            if (string.Equals(retry, cwv.Source, StringComparison.OrdinalIgnoreCase))
                                cwv.Reload();
                            else cwv.Navigate(retry);
                        }
                        catch { }
                    };
                    t.Start();
                    return;
                }
                _pendingNav = null;
                // 界面必须给一句话：否则用户看到的就是「点了主页什么都没发生」的白板
                Say($"打开失败（{e.WebErrorStatus}）：浏览器子进程被系统拒绝，详见日志");
            }
            else _pendingNav = null;
            lock (_urlGate) _currentUrl = cwv.Source;
            // 换了另一部剧（不只是换集）就清空上一部的结果：否则列表里会混着上一部剧的集。
            // 三条约束（都是实测踩出来的）：
            //   ① 分析期间一律不清 —— 剧集作用域由 ApplyScope 统一管理，57 的 /dramas/→/events/
            //      跨路由翻页会被误判成换剧，一清空就成了「没抓完就清结果页」。
            //   ② 只认「我们自己发起的导航」——站点自己会跳：黄果播完自动跳 /video/1027/?autoRecommend=completed，
            //      刚抓满的 3 条结果当场被清空，用户看到的就是「分析完什么都没有」。
            //   ③ 站点自己跳走的页面由作用域挡住，不往表里写，结果表继续只显示上一部剧。
            var cleared = false;
            if (e.IsSuccess && requested && !IsAnalyzing && !SiteScriptRunning && IsNewSeries(cwv.Source))
            {
                _sniffer.Clear();
                _sniffer.ClearScope();
                _lastScopeKey = "";
                _visitedPages.Clear();
                cleared = true;
                Log.Debug("导航", "已切换到另一部剧集，清空上一部的结果列表");
            }
            if (!cleared && !IsAnalyzing && _sniffer.ScopeKey.Length > 0 && !_sniffer.InScopeKey(cwv.Source))
                Log.Debug("导航", $"页面已跳到别的剧（{AnalysisLog.OneLine(cwv.Source, 100)}）· 结果表保留当前剧，下次分析时再切换");
            _navTcs?.TrySetResult(true);
            NavStateChanged?.Invoke();
            SyncSnifferPage();
            // 页面换了就重新挑一次站点脚本（同域不同集也重挑：脚本自己按 URL 认集号）
            _ = MaybeMatchSiteScriptAsync();
        };
        // 开始导航就通知：地址栏要在页面还没加载完时就跟上新地址（与 Edge 一致）
        cwv.NavigationStarting += (_, e) =>
        {
            // 站点「把访客送走」的顶层导航：直接取消。
            // 香蕉 xjdj01.com 实测：详情页文档被创建后立刻往 https://www.google.com/ 顶一次导航，
            // 250~385ms 就把整个会话踢出站点（跳到 google.com.hk），探针连 document-start 都跑不到。
            // 这类「非本站、非用户发起」的跳转对爬取没有任何价值，拦掉才能让原文档活下来。
            if (IsBounceNavigation(e.Uri))
            {
                e.Cancel = true;
                Log.Warn("导航", "已拦截站点发起的站外跳转（把会话送走）：" + AnalysisLog.OneLine(e.Uri, 110));
                Say("已拦截一次站外跳转（站点想把页面送走）");
                return;
            }
            // 这个事件是「导航真的被浏览器受理」的唯一证据。排查「点了没反应」时
            // 只有它能把「请求没到浏览器」和「到了但被中途 abort」区分开。
            Log.Debug("导航", "开始 → " + AnalysisLog.OneLine(e.Uri, 110));
            NavStateChanged?.Invoke();
        };
        // 前进后退栈变化也要刷新箭头可用态（SPA 站点的 history.pushState 走这个事件）
        cwv.SourceChanged += (_, _) => { NavStateChanged?.Invoke(); SyncSnifferPage(); };
        cwv.HistoryChanged += (_, _) => { NavStateChanged?.Invoke(); SyncSnifferPage(); };
        cwv.ProcessFailed += OnProcessFailed;
        // 弹窗：17RIP 这类苹果 CMS 站在「点播放」时用 window.open 弹广告窗，选集链接也常挂
        // target=_blank。不订阅这个事件，WebView2 会把新窗口交给系统浏览器 —— 用户看到的就是
        // 「弹出半屏新标签页」，而且那个窗口不受本程序管辖：CDP 嗅探、站点脚本、去广告全部失效，
        // 用户在那边点什么都不会被记录，回头只会觉得「程序没反应」。见 OnNewWindowRequested。
        cwv.NewWindowRequested += OnNewWindowRequested;
        // 这里刻意**不挂 WebResourceRequested**：媒体请求放行，页面该预加载就预加载、
        // 播放器该播就播。限制只发生在「写入结果表」那一侧（见 MediaCollectOpen），
        // 拦请求会让播放器死在错误态，反而把「手动点播放」也一起废掉。
        // 页面 / 站点脚本的 alert/confirm 会直接把 WebView2 卡在模态框上：无人值守时
        // 表现为「分析一直不结束」。一律自动应答（beforeunload 选「留在本页」）。
        cwv.ScriptDialogOpening += (_, e) =>
        {
            try
            {
                Log.Debug("弹窗", $"{e.Kind}：{AnalysisLog.OneLine(e.Message, 120)}");
                // 全部按「确定」应答。站点脚本在非列表页会 alert('当前页面没有可爬取的剧集列表')，
                // 不理它就会把整页卡在模态框上，表现为「分析一直不结束」。
                e.Accept();
            }
            catch { /* 对话框已关闭：忽略 */ }
        };

        await Call("Network.enable", "{}");
        await Call("Page.enable", "{}");
        await Call("Runtime.enable", "{}");
        // 缓存**默认保持开启**。以前这里无条件 setCacheDisabled(true)，等于把整个会话的
        // HTTP 磁盘缓存关掉：同一个站第二次打开时 js/css/图片全部重新下载，首屏慢 2~3 倍。
        // 嗅探并不需要它 —— 分析期间由 AnalyzeAsync 临时开启（见 SetCacheDisabledAsync），
        // 结束后恢复；手动点播放抓不到流的情况，重新加载一次即可（m3u8 本身多为 no-store）。
        Log.Debug("CDP", "Network / Page / Runtime 域已启用 · 缓存保持开启（分析时临时禁用）");

        _reqRecv = cwv.GetDevToolsProtocolEventReceiver("Network.requestWillBeSent");
        _reqRecv.DevToolsProtocolEventReceived += OnRequest;
        _extraRecv = cwv.GetDevToolsProtocolEventReceiver("Network.requestWillBeSentExtraInfo");
        _extraRecv.DevToolsProtocolEventReceived += OnExtraInfo;
        _respRecv = cwv.GetDevToolsProtocolEventReceiver("Network.responseReceived");
        _respRecv.DevToolsProtocolEventReceived += OnResponse;
        _finishRecv = cwv.GetDevToolsProtocolEventReceiver("Network.loadingFinished");
        _finishRecv.DevToolsProtocolEventReceived += OnLoadingFinished;
        _failRecv = cwv.GetDevToolsProtocolEventReceiver("Network.loadingFailed");
        _failRecv.DevToolsProtocolEventReceived += OnLoadingFailed;
        // 控制台：脚本自己的 console.* 与未捕获异常。播放器静默失败时，答案只在这里。
        _consoleRecv = cwv.GetDevToolsProtocolEventReceiver("Runtime.consoleAPICalled");
        _consoleRecv.DevToolsProtocolEventReceived += OnConsoleApi;
        _exceptionRecv = cwv.GetDevToolsProtocolEventReceiver("Runtime.exceptionThrown");
        _exceptionRecv.DevToolsProtocolEventReceived += OnExceptionThrown;
        Log.Debug("CDP", "已订阅 7 个事件：请求 / 附加头 / 响应 / 完成 / 失败 / 控制台 / 异常");

        // 去广告脚本：document-start 注册一次，之后每个新文档自动带上（含 iframe）
        await InstallAdBlockAsync();
        // iframe 桥：站点脚本的 iframe 模式靠子帧 postMessage 报流，必须全帧注入
        await InstallFrameBridgeAsync();

        _cdpReady = true;
        // 新环境/重建后的环境里缓存一律是开启的（InitAsync 不再关它）。
        // 必须把本地标记同步回 false，否则分析中崩溃重建后 _cacheDisabled 仍是 true，
        // 下一次 SetCacheDisabledAsync(true) 会被当成「已经是了」直接跳过 —— 缓存实际没关，
        // 重载拿到的 m3u8 可能是缓存里的旧地址。
        _cacheDisabled = false;
        // 冷启动时用户往往在 CDP 就绪前就打开了网址：NavigationCompleted 那一轮被
        // 「CDP 未就绪」挡回去了，这里补一次匹配（不会重复跑：同文档在跑就直接返回）
        _ = MaybeMatchSiteScriptAsync();
        Say("内置浏览器就绪 · 粘贴网址后点「一键分析」");
    }

    /// <summary>
    /// 探一次「这个环境里的渲染进程到底能不能执行脚本」。
    /// 正常环境 <c>ExecuteScriptAsync</c> 是毫秒级返回；渲染进程起不来的环境里它会一直挂着
    /// （实测 20 秒仍无响应），所以给 3 秒上限，超时即判定不可用。只求值常量 <c>1</c>，不动页面。
    /// </summary>
    static async Task<bool> RenderUsableAsync(Wv2 view)
    {
        try
        {
            var cwv = view.CoreWebView2;
            if (cwv is null) return false;
            var probe = cwv.ExecuteScriptAsync("1");
            // 超时返回后 probe 仍在后台跑，异常必须吞掉，否则会冒成未观察的 Task 异常
            _ = probe.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            if (await Task.WhenAny(probe, Task.Delay(3000)) != probe) return false;
            await probe;
            return true;
        }
        catch { return false; }
    }

    /// <summary>
    /// 换一个全新控件、按给定参数重建环境。用于初始化阶段从「沙箱起不来」降级到兼容模式：
    /// WebView2 控件一旦建好 CoreWebView2 就换不了环境，只能整个控件换掉。
    /// 宿主在构造时就订阅了 <see cref="ViewReplaced"/>，会把新控件挂回面板（见 BrowserPage）。
    /// </summary>
    async Task RestartViewAsync(string dir, CoreWebView2EnvironmentOptions options)
    {
        var old = _view;
        var fresh = new Wv2 { Dock = DockStyle.Fill };
        _view = fresh;
        try { ViewReplaced?.Invoke(fresh); } catch { }
        try { old.Dispose(); } catch { }

        // 必须换一个用户数据目录：旧浏览器进程还占着原目录（且它是用另一套参数起的），
        // 拿同一个目录、不同参数再建环境会直接撞 ERROR_INVALID_STATE（0x8007139F）——
        // 实测就是这个错误，兼容模式第一次尝试因此失败。独立目录顺带避免了两个
        // environment 抢同一把目录锁。
        var compatDir = dir + CompatDirSuffix;
        Directory.CreateDirectory(compatDir);
        var env = await CoreWebView2Environment.CreateAsync(userDataFolder: compatDir, options: options);
        await fresh.EnsureCoreWebView2Async(env);
        _dataDir = compatDir;
    }

    /// <summary>
    /// 浏览器进程出事时的兜底。以前这里什么都不做：渲染进程一崩，界面就一直是白板，
    /// CDP 调用全部 6 秒超时，用户看到的就是「浏览器崩溃/卡死」，而日志里一条错误都没有。
    /// <para>
    /// 分四档：<br/>
    /// ① GPU / Utility / 沙箱辅助进程退出 —— Chromium 自己会重启它们，**不重载、不重建、不打扰用户**，
    ///    只做节流计数（受限环境实测：就绪后整 60 秒会连发 8 条 <c>UtilityProcessExited 0x5</c>，
    ///    而页面此时完全正常，把它们当错误报会让用户以为浏览器坏了）；<br/>
    /// ② 渲染进程崩溃或卡死 —— 重载当前页；<br/>
    /// ③ 浏览器主进程退出 —— 标记 CDP 不可用并通知宿主重建控件；<br/>
    /// ④ 其它 —— 记一条，不动。
    /// </para>
    /// </summary>
    void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        var kind = e.ProcessFailedKind;
        var detail = $"{kind} · 原因 {e.Reason} · 退出码 0x{e.ExitCode:X8}";

        switch (kind)
        {
            // -------- ① 可自愈的子进程：只计数，不惊动界面 --------
            case CoreWebView2ProcessFailedKind.GpuProcessExited:
            case CoreWebView2ProcessFailedKind.UtilityProcessExited:
            case CoreWebView2ProcessFailedKind.SandboxHelperProcessExited:
            {
                var n = ++_selfHealFails;
                // 首次记一条帮助定位；之后按 20 次聚合一条，避免 3 秒内刷出十几行、
                // 让用户在日志面板里根本找不到真正的错误。
                if (n == 1)
                    Log.Warn("浏览器",
                        $"{KindName(kind)} 退出（{e.Reason}，0x{e.ExitCode:X8}）· Chromium 会自动重启该子进程，" +
                        "页面与嗅探不受影响；本机处于兼容模式（无沙箱）时属常见现象");
                else if (n % 20 == 0)
                    Log.Warn("浏览器", $"同类型子进程已累计退出 {n} 次（仍由浏览器自动重启），已折叠中间记录");
                if (n == 40)
                    Log.Warn("浏览器",
                        "子进程反复退出：如果出现网页空白或抓不到流，请重启程序；" +
                        "本机安全软件限制进程创建时也会这样");
                return;
            }
        }

        Log.Error("浏览器", "浏览器进程异常：" + detail);
        Status?.Invoke("浏览器进程异常，正在尝试恢复…");

        var needRebuild = false;
        switch (kind)
        {
            case CoreWebView2ProcessFailedKind.RenderProcessUnresponsive:
            case CoreWebView2ProcessFailedKind.RenderProcessExited:
                // 页面渲染进程没了：重新加载当前地址即可，登录态与嗅探订阅都还在
                try
                {
                    var url = _view.CoreWebView2?.Source;
                    if (!string.IsNullOrWhiteSpace(url) && url != "about:blank") _view.CoreWebView2!.Reload();
                    Log.Warn("浏览器", "已自动重载当前页面，正在恢复到可分析状态");
                }
                catch (Exception ex) { Log.Error("浏览器", "自动重载失败：" + ex.Message); }
                break;

            case CoreWebView2ProcessFailedKind.BrowserProcessExited:
                // 主进程退出：CoreWebView2 已经废了，必须换一个新控件重建
                needRebuild = true;
                _cdpReady = false;
                try { _crawlCts?.Cancel(); } catch { }
                IsAnalyzing = false;
                Log.Error("浏览器", "浏览器主进程已退出，准备重建内置浏览器");
                break;
        }

        try { Crashed?.Invoke(needRebuild, detail); } catch { }
    }

    /// <summary>子进程崩溃的累计次数（用于日志聚合，不参与任何恢复决策）。</summary>
    int _selfHealFails;

    /// <summary>
    /// 本机 msedgewebview2 进程数（机器级，含其它程序的浏览器实例）。
    /// 只用来在日志里留个基线/对照，不做任何决策。
    /// </summary>
    static int WebViewProcessCount()
    {
        try { return System.Diagnostics.Process.GetProcessesByName("msedgewebview2").Length; }
        catch { return -1; }
    }

    /// <summary>把 WebView2 的枚举名翻成人话：日志是给用户看的，不是给 SDK 看的。</summary>
    static string KindName(CoreWebView2ProcessFailedKind kind) => kind switch
    {
        CoreWebView2ProcessFailedKind.GpuProcessExited => "GPU 进程",
        CoreWebView2ProcessFailedKind.UtilityProcessExited => "后台服务进程",
        CoreWebView2ProcessFailedKind.SandboxHelperProcessExited => "沙箱辅助进程",
        _ => kind.ToString(),
    };

    /// <summary>
    /// 浏览器主进程退出后重建：换一个全新的 WebView2 控件，重新初始化环境、CDP 订阅与嗅探。
    /// 必须在界面线程调用（WebView2 控件的创建要求）。
    /// </summary>
    public async Task<bool> RebuildAsync()
    {
        if (_disposed) return false;
        try { _crawlCts?.Cancel(); } catch { }
        IsAnalyzing = false;
        _cdpReady = false;
        _navTcs = null;
        // 崩之前停在哪个页面，重建完就回到哪：否则用户看到的是白屏，会以为还没恢复
        var lastUrl = _view.CoreWebView2?.Source ?? CurrentUrl;
        var old = _view;
        try
        {
            _view = new Wv2 { Dock = DockStyle.Fill };
            ViewReplaced?.Invoke(_view);   // 先让宿主把新控件挂上去，再销毁旧的
        }
        catch (Exception ex)
        {
            Log.Error("浏览器", "重建控件失败：" + ex.Message);
            _view = old;
            return false;
        }
        try { old.Dispose(); } catch { }
        try
        {
            await InitAsync();
            if (!_cdpReady) return false;
            if (lastUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                try { _view.CoreWebView2!.Navigate(lastUrl); } catch { }
                Say("内置浏览器已重建，正在恢复上次页面…");
            }
            else Say("内置浏览器已重建，可以继续分析");
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("浏览器", "重建后初始化失败：" + ex.Message);
            return false;
        }
    }

    /// <summary>
    /// 候选用户数据目录，按优先级排列：优先用原有 Roaming 目录（保留登录态），
    /// 起不来时退到 LocalAppData，最后退到「按进程独立」的临时目录。
    /// 最后这一档很关键：多个 M3U8DL 窗口同时开时，谁先占住同一目录，后面的实例
    /// 打开浏览器就会报 0x80080005；换成独立目录后各开各的，不再互相踩。
    /// </summary>
    static List<string> CandidateDataDirs()
    {
        var list = new List<string>();
        void Add(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            if (!list.Contains(path, StringComparer.OrdinalIgnoreCase)) list.Add(path);
        }
        Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                         "NM3U8DL_GUI", "webview2"));
        Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                         "NM3U8DL_GUI", "webview2"));
        Add(Path.Combine(Path.GetTempPath(), "NM3U8DL_GUI_webview2",
                         Environment.ProcessId.ToString()));
        return list;
    }

    /// <summary>把 WebView2 的 HRESULT 翻成能直接指导操作的中文提示。</summary>
    static string Describe(Exception ex)
    {
        var text = ex.Message ?? "";
        if (text.Contains("0x80080005", StringComparison.OrdinalIgnoreCase))
            return "浏览器进程无法启动（CO_E_SERVER_EXEC_FAILURE），多为目录被占用或被安全软件拦截";
        if (text.Contains("0x80070005", StringComparison.OrdinalIgnoreCase))
            return "拒绝访问（多半是权限/安全软件问题）";
        if (text.Contains("0x8007139F", StringComparison.OrdinalIgnoreCase))
            return "运行库状态异常，建议重装 WebView2 Runtime";
        return AnalysisLog.OneLine(text, 120);
    }

    public void Go(string url)
    {
        url = (url ?? "").Trim();
        if (url.Length == 0) return;
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) url = "https://" + url;
        Say("正在打开 " + url);
        lock (_urlGate) _currentUrl = url;
        _pendingNav = url;      // 失败时据此自动重试一次（见 NavigationCompleted）
        _pendingRetry = 0;
        var cwv = _view.CoreWebView2;
        if (cwv is null)
        {
            // 控件还在重建（兼容模式换视图 / 崩溃自愈）时是 null：直接 Navigate 会 NRE，
            // 以前用 `?.` 吃掉，结果是「日志说正在打开，页面一动不动」。
            Log.Warn("导航", "浏览器控件尚未就绪，本次跳转已忽略：" + AnalysisLog.OneLine(url, 100));
            return;
        }
        try { cwv.Navigate(url); }
        catch (Exception ex) { Log.Error("导航", $"跳转失败（{ex.GetType().Name}）：{ex.Message}"); }
        Log.Debug("导航", $"已提交 Navigate · view=0x{_view.Handle:X} 可见={_view.Visible} " +
                          $"当前文档={AnalysisLog.OneLine(cwv.Source, 90)}");
    }

    /// <summary>能否后退 / 前进：地址栏左侧箭头的可用状态由它决定（未初始化时一律 false）。</summary>
    public bool CanGoBack => _view.CoreWebView2?.CanGoBack == true;
    public bool CanGoForward => _view.CoreWebView2?.CanGoForward == true;

    public void Back()
    {
        try { if (_view.CoreWebView2?.CanGoBack == true) _view.CoreWebView2.GoBack(); } catch { }
    }

    public void Forward()
    {
        try { if (_view.CoreWebView2?.CanGoForward == true) _view.CoreWebView2.GoForward(); } catch { }
    }

    /// <summary>刷新当前页。浏览器尚未初始化时不做事（按钮在就绪前是禁用的）。</summary>
    public void Reload()
    {
        // 记下目标地址：站点防爬「自毁」（beforeunload 里把 location 改成搜索引擎）会让我们这次
        // 重载被取消（香蕉 xjdj01 实测 OperationCanceled），重试一次就能落地。
        // 不记的话重试分支直接跳过，页面停在原地，首屏只能靠 12 秒 budget 空转到超时。
        _pendingNav = _view.CoreWebView2?.Source;
        _pendingRetry = 0;
        try { _view.CoreWebView2?.Reload(); } catch { }
    }

    /// <summary>
    /// 把地址末尾的集号段抹掉，得到「剧」级别的键。
    /// 统一委托给 <see cref="MediaSniffer.SeriesKeyOf"/>：两处各写一套正则时，
    /// 57 的 <c>/dramas/2005/</c> 在不同路径上会被判成不同的剧（详见那边的注释）。
    /// </summary>
    static string SeriesKeyOf(string url) => MediaSniffer.SeriesKeyOf(url);

    /// <summary>本次导航是否进了另一部剧（用于切换剧集时清空上一部的结果列表）。</summary>
    bool IsNewSeries(string url)
    {
        var key = SeriesKeyOf(url);
        if (key.Length == 0) return false;
        // 作用域内的页面（同一部剧的详情页 / 它的分集发布页）永远不算换剧：
        // 脚本自己翻到 /events/{事件}/ 时不能把这一轮结果清掉。
        if (_sniffer.InScopeKey(url))
        {
            _seriesKey = key;
            return false;
        }
        var changed = _seriesKey.Length > 0 && !string.Equals(key, _seriesKey, StringComparison.Ordinal);
        _seriesKey = key;
        return changed;
    }

    public void Cancel()
    {
        Log.Warn("控制", "收到停止 / 重置指令");
        try { _crawlCts?.Cancel(); } catch { }
        // 不再顺手停站点脚本：一键分析与站点脚本是两个独立功能（需求），
        // 停分析不应该把用户手动在跑的脚本一起掐掉 —— 反之亦然。
    }

    /// <summary>
    /// 一键分析（需求变更后<b>不再逐集导航</b>）：识别域名 → 处理广告/年龄门 → 读剧集详情 →
    /// 播放接口直读 → （仅 57 / 橙果）整季预取 → 收尾校验并列出缺失集。
    /// <para>
    /// 缺失的集<b>不再自动补抓</b>：由用户打开那一集的播放页后点「补漏」，
    /// 用 CDP 嗅探就地把地址取回来（见 <see cref="HarvestCurrentPageAsync"/>）。
    /// 全程只从真实网络流 / 站点播放接口取 m3u8，不猜地址。
    /// </para>
    /// </summary>
    /// <summary>
    /// 一键分析的对外入口：<b>只做「异常兜底 + 复位状态」</b>。
    /// <para>
    /// 以前这里是 fire-and-forget（<c>_ = AnalyzeAsync()</c>），一旦中途抛出没被内层 catch 到
    /// 的异常（例如脚本轮询里的 UI 事件回调），任务就悄悄死掉：界面永远显示「正在分析」，
    /// 日志停在最后一句，用户看到的就是「卡住了，什么都没有」。收尾校验也因此永远跑不到。
    /// </para>
    /// </summary>
    public async Task AnalyzeAsync()
    {
        try { await AnalyzeCoreAsync(); }
        catch (Exception ex)
        {
            Log.Error("流程", "分析异常终止：" + ex.GetType().Name + " · " + AnalysisLog.OneLine(ex.Message, 160));
            Say("分析中断：" + AnalysisLog.OneLine(ex.Message, 120), LogLevel.Error, "异常");
        }
        finally { IsAnalyzing = false; }
    }

    async Task AnalyzeCoreAsync()
    {
        if (!_cdpReady || _view.CoreWebView2 is null)
        {
            Status?.Invoke("浏览器尚未就绪，请稍后再试");
            return;
        }
        // 代际标记：重新点「一键分析」时旧循环必须安静退出，不能覆盖新循环的状态与日志
        var run = Interlocked.Increment(ref _runId);
        IsAnalyzing = true;
        Log.Key("流程", $"==== 开始分析 · 当前页 {AnalysisLog.OneLine(_view.CoreWebView2.Source, 200)} ====");
        _crawlCts?.Cancel();
        _crawlCts = new CancellationTokenSource();
        var ct = _crawlCts.Token;

        // 注意：这里**不再无条件清空嗅探器**。清空只发生在「真的换了一部剧」时（见 ApplyScope），
        // 否则同一部剧重跑或翻页中途清空，用户看到的就是「一直在抓、列表一直是空的」。
        _visitedPages.Clear();
        LastAnalysisSummary = "";
        LastDetail = null;
        // 真点击起播的节流计数按「每一轮分析」重算：上一轮站点不吃这一招，不代表这一轮不吃
        _trustedClickTried = 0;
        _trustedClickWorked = false;
        Say("分析中：识别域名、处理广告并读取剧集详情…");
        // 分析期间才禁缓存：整页重载必须真的再发一次请求，CDP 才能看到 m3u8。
        // 正常浏览时不碰它（见 InitAsync），否则每次开站都从零下载全部静态资源。
        await SetCacheDisabledAsync(true);

        // ① 域名：当前页若是「已更换域名」的跳转/公告页，或域名打不开，切到归档的最新域名。
        await ResolveDomainAsync(ct);

        // ② 首屏探测 + 广告/年龄门：年龄门不点掉，播放器根本不初始化（野果 / 黄瓜 / 57 都这样）。
        //    探两次是因为点掉遮挡后 DOM 才会渲染出分集列表与播放器。
        var beforeReload = await ProbeAsync(withHtml: true);
        if (!ct.IsCancellationRequested && await DismissGatesAsync(ct))
        {
            await Delay(300, ct);
            var again = await ProbeAsync(withHtml: true);
            if (again.Url.Length > 0) beforeReload = again;
        }

        // ③ 详情识别：剧名（书名号优先）、总集数（播放入口范围 / 正文 / JSON-LD / 链接）、分集入口。
        LastDetail = await ReadSeriesAsync(beforeReload, ct);

        // ③b 列表页/分类页不是剧集页：一页挂着几十部剧时，按「这一页的剧」抓只会把别的剧的流
        //     收进来，还会顺手清掉上一部剧的结果。直接说清楚，让用户点进详情页再分析。
        //     需求原话：「在主页模拟手动进入剧集详情页」—— 一键分析只认详情页。
        // 详情页的硬指标：至少有一个播放入口、或一条指向本剧的分集/播放入口、或播放器已就位。
        // 「一条也算」：香蕉短剧（xjdj01）的详情页没有播放器，唯一的播放入口是「立即播放」
        // → /video/{ID}/，按「≥2 条」判会把整站每一部剧都判成「看不出是哪部剧」（实测 0 集）。
        // 主页/分类页不受影响：那上面的入口全是别的剧，按剧键剔完 Links = 0。
        var noDetail = LastDetail is not null
                       && LastDetail.Plays.Count == 0
                       && LastDetail.Links.Count == 0
                       && !LastDetail.PlayerHint;
        var listingPage = LastDetail is not null && LooksLikeListingPage(LastDetail, beforeReload.Url);
        if (LastDetail is not null && (listingPage || noDetail))
        {
            // 列表页要说「列表页」，不能退化成「看不出是哪部剧」：主页/分类页上的入口会被
            // 剧键过滤整批剔掉（Links 变 0），看起来就像「一个什么都没有的详情页」（野果实测）。
            var msg = listingPage
                ? $"当前是列表页/主页（{Math.Max(LastDetail.Links.Count, LastDetail.RawLinks)} 条入口跨多部剧），请先点进某一部剧的详情页再点「一键分析」"
                : $"当前页面看不出是哪一部剧（播放入口 0 处 · 播放器未就位 · 分集链接 {LastDetail.Links.Count} 条），"
                  + "请点进某一部剧的详情页后再点「一键分析」";
            Log.Warn("详情", msg);
            Say(msg);
            LastAnalysisSummary = msg;
            LastDetail = null;
            await SetCacheDisabledAsync(false);
            IsAnalyzing = false;
            return;   // 结果列表保持原样：点错页面不该把上一部剧的结果清空
        }
        // ④ 剧集作用域：结果列表从这一刻起只收这一部剧；换剧才清空，同剧重跑保留。
        _singleEpisode = LastDetail?.IsSingleEpisodePage == true;
        if (LastDetail is not null) ApplyScope(LastDetail, beforeReload.Url);

        // ⑤ 详情页自带的播放入口（详情页即第 1 集 / 整季一次给全的站）。
        var detailHits = LastDetail is null ? 0 : HarvestDetailPlays(LastDetail);
        if (detailHits > 0) Log.Debug("详情", $"详情页播放源新增 {detailHits} 条（其余集靠播放接口 / 预取补齐，缺的再点「补漏」）");

        // ⑤b 单集站：整部剧只有 1 集时，「逐集导航」本来就等价于「打开那一集」，
        //     而一键分析不导航 → 这类站永远 0 条，只能让用户自己打开播放页再点补漏。
        //     17RIP 就是这种站（每条「剧」就是一集视频，入口只有一个「正片」）。
        //     这里只用 HTTP 取那一页的源码（不动浏览器、不点播放），挖到清单就入库：
        //     代价是 1 次请求，收益是单集站真正能一键出结果。
        if (detailHits == 0 && LastDetail is { Total: 1 } && !ct.IsCancellationRequested)
        {
            var only = LastDetail.Links.FirstOrDefault(l => l.Ep == 1 && l.Url.Length > 0);
            var onlyUrl = only.Url ?? "";
            if (onlyUrl.Length > 0 && !string.Equals(onlyUrl.TrimEnd('/'), (beforeReload.Url ?? "").TrimEnd('/'),
                                                     StringComparison.OrdinalIgnoreCase))
            {
                var profile = SiteProfiles.For(onlyUrl) ?? SiteProfiles.Default;
                var urls = await FetchEpMediaAsync(onlyUrl, _sniffer.DefaultUserAgent,
                                                   Math.Min(profile.EpisodeTimeoutMs, 12_000), ct);
                if (urls.Count > 0)
                {
                    var series = _sniffer.SeriesName;
                    var name = series.Length > 0 ? $"{series} 第01集" : "第01集";
                    var added = 0;
                    foreach (var u in urls.Take(2))
                        if (_sniffer.Add("html", u, ["Referer: " + onlyUrl], "单集直取", name: name,
                                         pageUrl: onlyUrl, episode: 1, episodeTo: 1, epAuthoritative: true) is not null)
                            added++;
                    if (added > 0)
                        Log.Key("详情", $"单集站：已在那一集的播放页源码里取到 {added} 条地址"
                                        + $"（{AnalysisLog.OneLine(onlyUrl, 80)}）");
                    else Log.Debug("详情", "单集站：挖到的地址都没入库（可能不是本条剧的清单）");
                }
                else Log.Debug("详情", $"单集站：播放页源码里没有 m3u8（{AnalysisLog.OneLine(onlyUrl, 90)}）· 需打开该页点「补漏」");
            }
        }

        // ⑤c 凭证型站点整季取址（柚子短剧）：清单要先换凭证，而换凭证要每集页面上的 videoId。
        //     这里不导航：先用 HTTP 并发把 43 个分集页取回来抠 ID，再在页面里一次问回全部凭证。
        //     17RIP 那种「源码里就有直链」的站走上面的单集/补漏通路，不需要这一步。
        if (!_singleEpisode && LastDetail is { } detForGrant && !ct.IsCancellationRequested)
        {
            // 三处取址兜底：站点抽风时 beforeReload 可能还是 about:blank（导航没提交），
            // 而详情识别走的是 CurrentUrl —— 只认一处会让整条凭证通路静默失效（实测踩过）。
            var grant = EpisodeGrants.For(detForGrant.Url) ?? EpisodeGrants.For(beforeReload.Url)
                        ?? EpisodeGrants.For(CurrentUrl);
            if (grant is not null)
            {
                var eps = detForGrant.Links
                    .Where(l => l.Ep > 0 && l.Url.Length > 0)
                    .GroupBy(l => l.Ep).Select(g => g.First())
                    .OrderBy(l => l.Ep)
                    .Select(l => (l.Ep, l.Url))
                    .ToList();
                if (eps.Count > 0)
                {
                    try
                    {
                        var n = await HarvestGrantsAsync(grant, eps, _sniffer.SeriesName, 0, ct);
                        if (n > 0) Log.Debug("凭证", $"{grant.Site}：整季凭证取址新增 {n} 条");
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception ex) { Log.Warn("凭证", $"{grant.Site}：整季凭证取址异常 · {AnalysisLog.OneLine(ex.Message, 120)}"); }
                }
            }
        }

        // ── 一键分析与站点脚本彻底解耦（需求）──
        // 以前这里会「先跑站点脚本、抓到就跳过 CDP」，后果是两条链路互相拖累：
        //   ① 脚本卡住/面板读不到 → 一键分析跟着停住，界面上就是「一直在分析」；
        //   ② 脚本抓到几条就跳过逐集 CDP → 缺的集再也补不上；
        //   ③ 脚本失效（站点改版）等于一键分析也失效。
        // 现在这里只走通用链路（详情页播放源 + 播放接口直读 + 分集页扫描 + 完整性校验），
        // 站点脚本仍由地址栏的脚本胶囊 / 工具栏单独手动运行，谁失效都不影响另一方。
        if (SiteScriptRunning)
            Log.Debug("脚本", "站点脚本正在单独运行：一键分析只走通用链路，两边互不等待（结果都进同一张表）");

        // ⑥b 播放接口直读（移植油猴脚本的取址方式）：黄桃 / 黄瓜 / 香蕉 / 妈妈 / 2048 这类站的
        //     m3u8 由播放接口下发，页面 HTML 里一条都没有。直接按站点自己的播放接口逐集问地址：
        //     同源 fetch、自动带 Cookie、站点自己补设备头，拿回来的就是带签名的真清单，
        //     第 1 集与第 N 集完全等价（实现见 EpisodeApis）。
        //     这是全流程成功率最高的一条通道，所以放在最前面。
        var apiHits = 0;
        if (LastDetail is not null && !_singleEpisode && !ct.IsCancellationRequested)
        {
            try { apiHits = await HarvestPlaybackApiAsync(LastDetail, ct); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Log.Debug("接口", "接口直读失败：" + AnalysisLog.OneLine(ex.Message, 120)); }
        }

        // ⑤c 整季预取（只对「详情页 HTML 里直接带地址」的站开放）：
        //     白名单在 browser-extension/config/site-profiles.json 的 prefetch 字段，
        //     目前只有 57 短剧（/dramas/{id}/ 每个入口带 1~3 条 hls）与橙果短剧。
        //     其余站点不预取：它们的地址由接口 / 播放器下发，盲拉只会白烧预算（黄果实测 300 秒 0 条）。
        var preFetchedAll = false;
        if (LastDetail is not null && !_singleEpisode && LastDetail.Total > 3 && apiHits == 0
            && !ct.IsCancellationRequested && SiteProfilesPrefetchNow())
        {
            // APP 专享的集（橙果第 7 集起）网页端永远拿不到流：目标算「可爬集数」。
            var gated = LastDetail.GatedEps;
            var wantTotal = LastDetail.Total - gated.Count(e => e <= LastDetail.Total);
            if (wantTotal <= 0) wantTotal = LastDetail.Total;
            try
            {
                var added = await TopUpEpisodesAsync(ct, "预取", budgetMs: 60_000, probeFirst: true);
                var cov = _sniffer.CoveredEpisodes().Count;
                var need = wantTotal - Math.Max(1, wantTotal / 5);
                preFetchedAll = wantTotal > 0 && cov >= need;
                if (added > 0)
                    Log.Key("预取", $"整季预取新增 {added} 条 · 覆盖 {cov}/{wantTotal} 集"
                                     + (preFetchedAll ? " · 已拿全" : ""));
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Log.Debug("预取", "预取失败：" + AnalysisLog.OneLine(ex.Message, 120)); }
            if (preFetchedAll) Say($"整季地址已拿全（{_sniffer.CoveredEpisodes().Count}/{wantTotal} 集）");
        }


        // ⑦ 收尾校验：只核对完整性并给出缺失清单，<b>不再自动补抓</b>。
        //    缺的集由用户打开那一集的播放页后点「补漏」（当前页 CDP 嗅探）补 —— 需求。
        if (run == _runId && !ct.IsCancellationRequested)
        {
            Log.Key("校验", $"开始收尾校验（已抓 {_sniffer.Count} 条 · 覆盖 {_sniffer.CoveredEpisodes().Count} 集）");
            try { await VerifyAsync(LastDetail, ct); }
            catch (OperationCanceledException) { Log.Warn("校验", "校验被取消"); }
            catch (Exception ex) { Log.Warn("校验", "校验失败：" + AnalysisLog.OneLine(ex.Message, 140)); }
        }
        else if (run != _runId) Log.Warn("校验", "本次分析已被新一轮取代，跳过收尾校验");
        else Log.Warn("校验", "分析已取消，跳过收尾校验");
        IsAnalyzing = false;

        // 旧代际的循环不许写最终状态，否则会把新一次分析的结果覆盖成「已停止」
        if (run == _runId)
            Say(ct.IsCancellationRequested
                ? $"已停止 · 当前 {_sniffer.Count} 条"
                : LastAnalysisSummary.Length > 0
                    ? LastAnalysisSummary
                    : $"分析完成 · 共 {_sniffer.Count} 条；未自动播放的集可手动点播放，结果会自动追加");
    }

    /// <summary>
    /// 浏览器当前是否处于「缓存已禁用」状态。<b>只由 <see cref="SetCacheDisabledAsync"/> 改</b>：
    /// 分析时临时关闭、结束恢复，平时保持开启（见 <see cref="InitAsync"/> 的说明）。
    /// </summary>
    bool _cacheDisabled;

    /// <summary>
    /// 切换 HTTP 缓存开关。重复设同一个值时直接返回，避免多条并发路径（一键分析 / 停止 / 站点脚本）
    /// 互相把状态翻来翻去，也省掉一次没必要的 CDP 往返。
    /// </summary>
    async Task SetCacheDisabledAsync(bool disabled)
    {
        if (_cacheDisabled == disabled) return;
        if (_view.CoreWebView2 is null) return;
        var res = await Call("Network.setCacheDisabled",
            disabled ? "{\"cacheDisabled\":true}" : "{\"cacheDisabled\":false}");
        // Call 失败会返回 "{}"，这时不改本地状态：下一次仍会重试，而不是留一个假状态
        if (res.Length > 1) _cacheDisabled = disabled;
        Log.Debug("CDP", disabled ? "缓存已临时禁用（分析中）" : "缓存已恢复开启");
    }

    static async Task<bool> Delay(int ms, CancellationToken ct)
    {
        try { await Task.Delay(ms, ct); return true; }
        catch (TaskCanceledException) { return false; }
    }

    /// <summary>地址归一化：去掉 #片段 与末尾斜杠，用于「这一集是不是已经抓过」的比对。</summary>
    static string NormUrl(string url) => (url ?? "").Split('#')[0].TrimEnd('/').ToLowerInvariant();

    /// <summary>
    /// 判断两个地址是不是「同一部剧的同一节」：忽略最后一段（集号），比较前面的路径段。
    /// 用来把语言切换链接（/zh-hant/dramas/...）、锚点（#main）、导航栏等杂链接剔掉，
    /// 不然后面的分集遍历会跑去抓繁体站或重复抓同一集。
    /// </summary>
    // ============================================================
    // 弹窗拦截（window.open / target=_blank）
    // ============================================================

    /// <summary>站内页面的路径特征：详情 / 播放 / 选集 / 列表 / 搜索。</summary>
    static readonly string[] SitePageMarks =
    [
        "/vodplay", "/voddetail", "/vodshow", "/vodtype", "/vodsearch",
        "/video", "/drama", "/detail", "/episode", "/watch", "/play",
        "/list", "/label", "/type", "/search",
    ];

    /// <summary>
    /// 站点把「播放」和广告都挂在 window.open 上，事件层面区分不了（两者都是 IsUserInitiated），
    /// 只能看目标地址：同站且像站内页面 → 当前页打开，其余一律拦掉。
    /// <para>
    /// 为什么不在去广告脚本里 hook <c>window.open</c>：播放器自己会调它（站内弹播放窗），
    /// hook 掉返回 null 会让某些站的播放流程直接卡在「正在加载」—— 那才是真正的「无响应」。
    /// 拦在 WebView2 这一层不改页面 JS 的执行结果，只是拒绝开新窗口。
    /// </para>
    /// </summary>
    void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        // 必须同步置位，且必须在最前面、不放在任何 try 之后：等到 await / 后面逻辑再设，
        // 默认行为（交给系统浏览器）已经发生了 —— 用户看到的就是那个「半屏新标签页」。
        e.Handled = true;

        // 这个回调由 WebView2 在页面进程的节奏上调用，广告站一次点播能连开七八个弹窗。
        // 回调里抛出的异常会冒到宿主进程的 COM 边界上，托管兜底接不住，只会表现成「程序没了」。
        // 所以整段都自己兜住：拦弹窗是锦上添花，绝不能因为它把界面带走。
        try
        {
            var uri = e.Uri ?? "";
            if (e.IsUserInitiated && (IsInSitePage(uri) || SiteProfiles.PopupAllowed(uri)))
            {
                // 同站页面 or 站点登记过的线路入口（target=_blank 的中转页）：改为当前页打开。
                // 后者是「用户点了线路，界面却毫无反应」的根因 —— 正门被当成广告堵了。
                Log.Info("弹窗", (SiteProfiles.PopupAllowed(uri) ? "入口/线路链接改为当前页打开：" : "同站链接改为当前页打开：")
                                   + AnalysisLog.OneLine(uri, 100));
                NavigateDeferred(uri);
                return;
            }

            var n = Interlocked.Increment(ref _popupBlocked);
            Log.Info("弹窗", $"已拦截新窗口#{n}（{(e.IsUserInitiated ? "用户点击" : "脚本自动")}）：{AnalysisLog.OneLine(uri, 110)}");
            Say($"已拦截弹窗（第 {n} 个）：{AnalysisLog.OneLine(uri, 60)}");
        }
        catch (Exception ex)
        {
            try { Log.Warn("弹窗", "处理新窗口时出错（已忽略，不影响页面）：" + ex.Message); } catch { }
        }
    }

    /// <summary>
    /// 把导航推到消息队列里执行，不在 WebView2 的事件回调里同步 Navigate。
    /// <para>
    /// 同步导航属于重入：回调还没返回就开始销毁当前文档，播放器（尤其解析器 iframe）
    /// 正处在建立文档的中途，容易被顶成白屏或「页面无响应」。排队到下一帧再做，
    /// 语义完全一样，但不会打断 WebView2 的事件派发。
    /// </para>
    /// </summary>
    void NavigateDeferred(string uri)
    {
        void Go() { try { _view.CoreWebView2?.Navigate(uri); } catch { } }
        try
        {
            if (_view.IsHandleCreated) _view.BeginInvoke(new Action(Go));
            else Go();
        }
        catch { Go(); }
    }

    /// <summary>
    /// 在页面坐标 (x, y) 上打一次**真实**鼠标点击（CDP Input 域）。
    /// <para>
    /// 只给 MCP 复现用。和 <c>eval_dom</c> 里的 <c>element.click()</c> 不是一回事：
    /// 合成 click 只触发元素自己的事件，**穿不过跨域 iframe**；而短剧站的播放按钮几乎全在
    /// 解析器 iframe 里，所以「点播放」这件事只能用真点击复现。
    /// 走 Input 域后由浏览器自己派发，iframe 内部、播放器控制条、广告遮罩都会当作用户手势。
    /// </para>
    /// </summary>
    public async Task ClickAtAsync(double x, double y)
    {
        string Json(string type, int buttons) =>
            $"{{\"type\":\"{type}\",\"x\":{x},\"y\":{y},\"button\":\"left\",\"buttons\":{buttons},\"clickCount\":1}}";
        await Call("Input.dispatchMouseEvent", Json("mouseMoved", 0));
        await Call("Input.dispatchMouseEvent", Json("mousePressed", 1));
        await Call("Input.dispatchMouseEvent", Json("mouseReleased", 0));
    }

    /// <summary>
    /// 站外跳板：域名里出现这些词的顶层导航一律拦掉。
    /// <para>
    /// 用途：不少短剧站（香蕉 xjdj01.com 实测）会在详情页文档刚创建时往搜索引擎顶一次导航，
    /// 把「看起来像自动化」的会话直接送走 —— 表现为点进详情页 0.3 秒后整站变成 google.com.hk，
    /// 分析自然是 0 条。这类目标对抓流毫无意义，拦住才能让原文档活到播放器起播。
    /// </para>
    /// <para>
    /// 只拦「页面自己发起」的导航：地址栏 / Go() / MCP 明确要求的目标原样放行。
    /// 站内页面也放行（主页↔详情页↔播放页、换域名镜像都靠它）。
    /// </para>
    /// </summary>
    bool IsBounceNavigation(string uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var u)) return false;
        if (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) return false;

        // 用户/程序明确要求打开的目标：放行（含地址栏手输、Go、MCP navigate）
        if (_pendingNav is not null && string.Equals(_pendingNav, uri.Trim(), StringComparison.OrdinalIgnoreCase)) return false;

        var host = u.Host;
        // 站内页面（含归档的镜像域）放行
        if (SameHostFamily(host)) return false;

        foreach (var mark in BounceHostMarks)
            if (host.Contains(mark, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>目标 host 是否与当前页同站（含站点档案里登记的镜像域名）。</summary>
    bool SameHostFamily(string host)
    {
        if (!Uri.TryCreate(CurrentUrl, UriKind.Absolute, out var cur)) return false;
        if (string.Equals(host, cur.Host, StringComparison.OrdinalIgnoreCase)) return true;
        // 主域相同也算同站：xjdj01.com ↔ www.xjdj01.com、yeguodj.com ↔ www.yeguodj.com
        var curRoot = RootDomain(cur.Host);
        return curRoot.Length > 0 && string.Equals(RootDomain(host), curRoot, StringComparison.OrdinalIgnoreCase);
    }

    static string RootDomain(string host)
    {
        var parts = host.Split('.');
        if (parts.Length < 2) return host;
        return parts[^2] + "." + parts[^1];
    }

    /// <summary>「把访客送走」类目标的域名特征。</summary>
    static readonly string[] BounceHostMarks =
    [
        "google.", "googleusercontent", "gstatic", "yandex.", "bing.com", "baidu.com",
        "duckduckgo.com", "yahoo.com", "facebook.com", "twitter.com", "x.com",
        "wikipedia.org", "example.com", "about.google",
    ];

    /// <summary>目标地址是否属于「当前站的站内页面」。不判同 host 放行，会把广告站当成站内跳转带走用户。</summary>
    bool IsInSitePage(string uri)    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var u)) return false;
        if (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) return false;
        if (!Uri.TryCreate(CurrentUrl, UriKind.Absolute, out var cur)) return false;
        if (!string.Equals(u.Host, cur.Host, StringComparison.OrdinalIgnoreCase)) return false;

        var path = u.AbsolutePath;
        if (path.Length == 0 || path == "/") return true;
        foreach (var mark in SitePageMarks)
            if (path.Contains(mark, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>
    /// 两个地址是否属于同一部剧。
    /// <para>
    /// 先按路径前缀比（原逻辑），前缀不同时再用<b>共同的剧集 ID</b>兜底 —— 因为不少站的
    /// <b>详情页和播放页一级路径根本不同</b>：野果是 <c>/drama/detail/4668/</c> 与
    /// <c>/drama/video/4668/ep-1/</c>，逐段比前缀在第二段（detail vs video）就判成两部剧，
    /// 于是整张分集列表被过滤成 0 集，日志写「分集列表里的 0 集都已抓过」，一集都不会打开。
    /// </para>
    /// <para>
    /// 兜底只认 <b>3 位以上</b>的共同数字：短剧集号常常是 1~2 位（<c>/play/x/1</c>、<c>/play/x/2</c>），
    /// 把它当剧集 ID 会让同剧相邻两集互不认识。这条规则<b>只增加可匹配的情况，不减少</b>，
    /// 原来的前缀判定完全保留，所以已有站点行为不变。
    /// </para>
    /// </summary>
    static bool SameSeries(string a, string b)
    {
        if (!Uri.TryCreate(a, UriKind.Absolute, out var ua)) return false;
        if (string.IsNullOrWhiteSpace(b) || !Uri.TryCreate(b, UriKind.Absolute, out var ub)) return true;
        if (!string.Equals(ua.Host, ub.Host, StringComparison.OrdinalIgnoreCase)) return false;

        var sa = ua.AbsolutePath.Trim('/').Split('/');
        var sb = ub.AbsolutePath.Trim('/').Split('/');
        var n = Math.Min(sa.Length, sb.Length) - 1;   // 最后一段是集号，不比较
        var prefixMatch = true;
        for (var i = 0; i < n; i++)
            if (!string.Equals(sa[i], sb[i], StringComparison.OrdinalIgnoreCase)) { prefixMatch = false; break; }
        if (prefixMatch) return true;

        // 前缀不同：详情页 / 播放页分家的情况，看有没有共同的剧集 ID
        var da = DigitRuns(ua.AbsolutePath);
        var db = DigitRuns(ub.AbsolutePath);
        foreach (var d in da)
            if (d.Length >= 3 && db.Contains(d)) return true;
        return false;
    }

    /// <summary>取路径里所有连续数字（长度 1 的也收，由调用方决定门槛）。</summary>
    static List<string> DigitRuns(string path)
    {
        var list = new List<string>();
        var start = -1;
        for (var i = 0; i <= path.Length; i++)
        {
            var digit = i < path.Length && char.IsDigit(path[i]);
            if (digit) { if (start < 0) start = i; continue; }
            if (start >= 0) { list.Add(path.Substring(start, i - start)); start = -1; }
        }
        return list;
    }

    /// <summary>
    /// 等「这一页的新流」出现：一命中就继续，超时才放弃。
    /// <para>
    /// 参考猫抓 / CatCatch 这类成熟嗅探器的做法 —— 它们都是事件驱动、命中即出结果，
    /// 不会对每一集都固定睡眠。旧实现每集硬等 1.8 秒 + 额外 0.6 秒，20 集白等近一分钟；
    /// 现在短剧站通常 200~600ms 就能拿到 m3u8，整部剧的抓取时间基本取决于点击下一集的网络延迟。
    /// </para>
    /// </summary>
    async Task<bool> WaitForMediaAsync(int baseline, int timeoutMs, CancellationToken ct, int enrichBaseline = 0)
    {
        var waited = 0;
        while (waited < timeoutMs)
        {
            // 命中「新增一条流」或「已有流被校正集名」都要立刻往下走。
            // 后者是整季预取类站（野果）的提速关键：流早就被抓到表里，逐集打开只是让
            // 播放器发一条 XHR 来确认「这个文件属于当前集」，Count 根本不会变。
            // 只看 Count 的话每集都要白等满 timeout（6 集白等 24 秒）。
            if (_sniffer.Count > baseline || Volatile.Read(ref _enrichHits) > enrichBaseline)
            {
                // 命中后再留一小段收齐多码率清单（主清单 + 各档 index 往往连着来）。
                // 240ms 对现在的站点太长：主清单到各档 index 间隔一般 <120ms，
                // 多等等一集就多 0.12 秒，几十集就是好几秒。
                await Delay(140, ct);
                return !ct.IsCancellationRequested;
            }
            if (!await Delay(120, ct)) return false;
            waited += 120;
        }
        Log.Debug("嗅探", $"本页 {timeoutMs}ms 内没等到新流，沿用已有结果继续");
        return !ct.IsCancellationRequested;
    }

    /// <summary>已有流被「校正集名 / 补全请求头」的次数。用于让逐集等待提前收工。</summary>
    int _enrichHits;

    /// <summary>本轮「真点击起播」的尝试/成功计数。连续两次都不成功就整轮不再试，别每集白等两秒。</summary>
    int _trustedClickTried;
    bool _trustedClickWorked;

    sealed record PageProbe(string Title, string Url, string Html, string NextKey, string NextText, string NextHref, PageStamp Stamp)
    {
        public static readonly PageProbe Empty = new("", "", "", "", "", "", PageStamp.Empty);
        public List<(string Url, string Text)> Links { get; } = new();

        /// <summary>body 下的元素个数：0 表示文档还是空白（整页跳转中）。
        /// 用它代替「HTML 长度」判断就绪，是因为结构探测不再回传整页 HTML（省几十毫秒/次）。</summary>
        public int BodyKids { get; init; }
    }

    /// <summary>
    /// 页面刚跳过来时，播放器与分集列表往往还在异步渲染：这时候探测会得到
    /// 「既没有下一集控件、也没有分集链接」，于是整部剧被一句「页面已无下一集」判死 ——
    /// 这是 huangguoai 这类 SSR+播放器插件站点漏抓的主因。
    /// 只在「两样都为空」时才补等再探，正常页面一次就过，不拖速度。
    /// <para>
    /// 预算是一条总时限，从进入本方法算起（默认 12 秒）：
    /// 实测 youzidj 整页跳转先是「空白文档」（HTML 0 字符）约 8~10 秒，再变成
    /// 「骨架」（3 万字符、0 条分集链接、没有下一集），才水合成完整页（11 万字符）。
    /// 旧实现给空白和骨架各算一份小预算，空白期就把预算烧光，骨架一出现立刻收工，
    /// 于是第 8 集这种慢页面会被判成「本剧结束」。统一成一条时限后不会再误判。
    /// </para>
    /// </summary>
    async Task<PageProbe> EnsurePageReadyAsync(PageProbe page, CancellationToken ct, int budgetMs = 12000,
                                               bool mediaIsEnough = false)
    {
        var deadline = Environment.TickCount64 + Math.Max(600, budgetMs);
        var attempt = 0;
        while (!ct.IsCancellationRequested)
        {
            var blank = page.BodyKids == 0;   // 空白文档：整页跳转中，旧文档已丢、新文档还没渲染
            var unready = blank || (page.NextKey.Length == 0 && page.Links.Count <= 1);
            if (!unready) break;
            // 单集剧的播放页（香蕉 /video/{id}/）既没有分集链接也没有「下一集」，结构永远判不出
            // 「就绪」，只能白探到预算耗尽（实测每页 5.8 秒）。本页已经抓到流就算就绪。
            // 只在调用方明确「本剧只有一条入口」时才这么判：多集站若在骨架期就收工会漏集。
            if (mediaIsEnough && !blank && _sniffer.Count > 0)
            {
                Log.Debug("导航", $"单集剧播放页已有流，不再等结构（已等 {attempt * 400}ms）");
                break;
            }
            // 已经有流、又卡在空白文档上，就不再为「分集链接」干等：
            // 17RIP 这类站重载后白屏 20 秒，用户真正等的是流，不是链接。
            // 分集清单由 AnalyzeAsync 的重载前快照兜底，提前收工不会漏集。
            if (blank && _sniffer.Count > 0)
            {
                Log.Debug("导航", $"空白文档但已抓到 {_sniffer.Count} 条流，提前收工不再等待（已等 {attempt * 400}ms）");
                break;
            }
            if (Environment.TickCount64 >= deadline) break;
            if (!await Delay(400, ct)) break;
            attempt++;
            var again = await ProbeAsync();
            if (again.Title.Length == 0 && again.Url.Length == 0) continue;   // 探测本身失败：保留原值再试
            page = again;
            // 空白文档的补探一次能刷好几行，只在每 4 次里记一条，日志面板留着看有用的
            if (attempt % 4 == 0 || !blank)
                Log.Debug("导航", $"页面结构未就绪，补探 {attempt}{(blank ? "（空白文档）" : "")}：下一集 "
                                 + $"{(page.NextKey.Length > 0 ? "「" + page.NextText + "」" : "无")} · 分集链接 {page.Links.Count}"
                                 + $" · body 子节点 {page.BodyKids}"
                                 + $" · 剩余预算 {Math.Max(0, deadline - Environment.TickCount64)}ms");
        }
        return page;
    }

    // 结构探测与完整探测只差一个开关：整页 HTML 只在真正要用时取一次。
    static readonly string DomProbeStruct = DomProbe.Replace("__WANT_HTML__", "0");
    static readonly string DomProbeFull = DomProbe.Replace("__WANT_HTML__", "1");

    /// <summary>读当前页 DOM。withHtml=false 时只回标题/地址/分集链接/「下一集」，不传整页 HTML。</summary>
    async Task<PageProbe> ProbeAsync(bool withHtml = false)
    {
        var json = await EvalAsync(withHtml ? DomProbeFull : DomProbeStruct, withHtml ? "读取页面全文" : "读取页面结构");
        if (json.Length == 0)
        {
            Log.Warn("DOM", "页面探测返回空（页面可能尚未加载完成），本轮只靠网络嗅探");
            return PageProbe.Empty;
        }
        try
        {
            using var payload = JsonDocument.Parse(json);
            var root = payload.RootElement;
            var stampParts = Str(root, "stamp").Split('\u0001');
            var stamp = new PageStamp(
                stampParts.Length > 0 ? stampParts[0] : "",
                stampParts.Length > 1 ? stampParts[1] : "",
                stampParts.Length > 2 ? stampParts[2] : "");
            var kids = Prop(root, "bodyKids").ValueKind == JsonValueKind.Number
                ? Prop(root, "bodyKids").GetInt32() : 0;
            var probe = new PageProbe(
                Str(root, "title"), Str(root, "url"), Str(root, "html"),
                Str(Prop(root, "next"), "key"), Str(Prop(root, "next"), "text"),
                Str(Prop(root, "next"), "href"), stamp) { BodyKids = kids };
            var arr = Prop(root, "links");
            if (arr.ValueKind == JsonValueKind.Array)
                foreach (var item in arr.EnumerateArray())
                {
                    var u = Str(item, "url");
                    if (u.Length > 0) probe.Links.Add((u, Str(item, "text")));
                }
            if (withHtml)
                Log.Debug("DOM", $"标题「{AnalysisLog.OneLine(probe.Title, 60)}」· 地址 {AnalysisLog.OneLine(probe.Url, 160)} · HTML {probe.Html.Length} 字符 · 分集链接 {probe.Links.Count} 条 · 下一集「{AnalysisLog.OneLine(probe.NextText, 30)}」");
            return probe;
        }
        catch (Exception ex)
        {
            Log.Warn("DOM", "页面结构解析失败：" + ex.Message);
            return PageProbe.Empty;
        }
    }

    /// <summary>就绪判断之后再取一次整页 HTML（含同源 iframe）：JSON-LD / 内嵌地址就藏在这里。</summary>
    async Task<PageProbe> WithHtmlAsync(PageProbe page, CancellationToken ct)
    {
        if (page.Html.Length > 0 || page.Url.Length == 0 || page.BodyKids == 0 || ct.IsCancellationRequested)
            return page;
        var full = await ProbeAsync(withHtml: true);
        return full.Html.Length > 0 ? page with { Html = full.Html } : page;
    }

    /// <summary>
    /// 触发播放：轮询等播放器就绪再点。
    /// <para>
    /// 播放器 SDK 大多是<b>延迟注入</b>的 —— 野果实测 DOM 就绪（分集链接已渲染、HTML 11.6 万字符）
    /// 之后还要 <b>3.9 秒</b>才出现 <c>&lt;video&gt;</c>（HTML 涨到 31.1 万字符）。
    /// 原来只探测一次，拿不到 video 就永远不再试，日志却写「页面无 video 或视频已在播放」，
    /// 用户看到的是「一键分析跑完 0 条」。这里改成最多等 5 秒、每 250ms 重试一次。
    /// </para>
    /// <para>
    /// 判断标准也从 <c>paused</c> 改成「有没有源」：<c>&lt;video&gt;</c> 存在但没绑地址时
    /// <c>play()</c> 也会让 paused 变 false，旧判据会把「空播放器」当成「正在播」直接跳过。
    /// </para>
    /// </summary>
    async Task ClickPlayAsync(CancellationToken ct, int mediaBaseline = -1)
    {
        const int budgetMs = 3000;
        var waited = 0;
        // 本页的流已经由详情页 / 接口给到（57 的 /events/ 事件页、详情页直接给播放地址的站）：
        // 播放器起不起播都不影响结果，连 3 秒轮询都省掉（实测单集页 8.4 秒 → 1 秒）。
        if (PageAlreadySupplied())
        {
            Log.Debug("播放", "本页的流已在结果里（详情页/接口已给到），跳过播放器等待");
            return;
        }
        while (!ct.IsCancellationRequested)
        {
            // 本页已经有新流进表了：播放器早就自己发了 m3u8，没必要再等它「就位」。
            // 这一条是逐集提速的关键 —— hls.js / xgplayer 这类 MSE 播放器的 <video>
            // 既没有 src 也没有 currentSrc，readyState 长期是 0（地址走 blob:），
            // 旧逻辑每集都要白等满 5 秒才走（黄果 12 集白等 60 秒）。
            if (mediaBaseline >= 0 && _sniffer.Count > mediaBaseline)
            {
                Log.Debug("播放", $"本页已发出流（{_sniffer.Count - mediaBaseline} 条），跳过播放器等待");
                return;
            }
            var result = await EvalAsync(PlayProbe, "尝试播放");
            if (result == "played")
            {
                Log.Debug("播放", waived(waited));
                break;
            }
            if (result == "no-video" && waited >= budgetMs)
            {
                Log.Debug("播放", $"等 {budgetMs}ms 仍无 <video>（播放器可能被广告层挡住，或本站不靠播放器发流）");
                break;
            }
            if (waited >= budgetMs)
            {
                Log.Debug("播放", $"播放器无源且等满 {budgetMs}ms（地址可能要走接口，交给响应体扫描）");
                break;
            }
            if (!await Delay(200, ct)) return;
            waited += 200;
        }

        // 合成 play() 唤不起流时的最后一招：在播放器上做一次真点击（CDP Input，isTrusted=true）。
        // 荔枝 liz01.com 实测：<video> 有 blob: 源、play() 不报错，但签名清单只有真实点击才会拉。
        if (mediaBaseline >= 0 && !ct.IsCancellationRequested && _sniffer.Count <= mediaBaseline)
        {
            if (!PageAlreadySupplied()) await TrustedClickPlayAsync(ct, mediaBaseline);
        }

        static string waived(int ms) => ms <= 0 ? "已静音触发 video.play()" : $"播放器在 {ms}ms 后就绪，已静音触发 play()";
    }

    /// <summary>
    /// 当前页自己的流是否已经进了结果表（详情页 / 接口下发的站，播放器只是"顺带"起播）。
    /// <para>
    /// 判据两条，任一成立即算：① 表里有哪条流的<b>发起页面</b>就是当前页；
    /// ② 当前页地址里带集号，而这一集已经被覆盖。
    /// </para>
    /// </summary>
    bool PageAlreadySupplied()
    {
        if (_sniffer.Count == 0) return false;
        var here = NormUrl(LiveUrl);
        if (here.Length == 0) return false;
        var ep = PageEpisodeOf(here);
        if (ep > 0 && _sniffer.CoveredEpisodes().Contains(ep)) return true;
        foreach (var m in _sniffer.Snapshot())
            if (m.PageUrl.Length > 0 && string.Equals(NormUrl(m.PageUrl), here, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    /// <summary>
    /// 「合成 play() 不起播」时的真点击兜底：算出播放键坐标，交给 CDP Input 域派发。
    /// <para>
    /// 为什么合成事件不够：不少播放器（荔枝的 Nuxt 播放器、各类 hls.js 外壳）在 play 事件里
    /// 判断 <c>event.isTrusted</c> 或干脆把「拉清单」绑在自己的 play 按钮 click 上。
    /// <c>element.click()</c> 与 <c>video.play()</c> 都是 isTrusted=false，播放器点了也白点，
    /// 表现为「页面有播放器、一集都抓不到」。
    /// </para>
    /// <para>
    /// 节流：整轮分析里连续两次点了也没流，就认定本站不吃这一招，后面各集不再白等两秒。
    /// </para>
    /// </summary>
    async Task TrustedClickPlayAsync(CancellationToken ct, int mediaBaseline)
    {
        if (!_trustedClickWorked && _trustedClickTried >= 2) return;
        try
        {
            // 让播放器把自己的播放键挂出来再定位：分析刚开始时页面常还在水合，
            // 这一瞬间只找得到「返回」这类外围控件（荔枝实测），点下去等于白点一次。
            await Delay(350, ct);
            var (x, y, why, peeled, playing) = ParsePlayPoint(await EvalAsync(PlayPointProbe, "定位播放键"));
            // 播放器已经在播了（清单多半已发出）：这一手点下去只会把它暂停
            if (playing)
            {
                Log.Debug("播放", "播放器已在实际播放，不再补点（补点会把它暂停）");
                return;
            }
            // 没找到播放键、只能点播放器中心时再给一次机会：水合完成后播放键通常就出来了
            if (x >= 0 && why == "stage")
            {
                if (!await Delay(450, ct)) return;
                var again = ParsePlayPoint(await EvalAsync(PlayPointProbe, "重新定位播放键"));
                if (again.Playing)
                {
                    Log.Debug("播放", "播放器已在实际播放，不再补点");
                    return;
                }
                if (again.X > 0 && again.Why != "stage") (x, y, why, peeled, playing) = again;
            }
            if (x < 0 || y < 0)
            {
                Log.Debug("播放", $"找不到可点的播放器区域（{why}）· 跳过真点击兜底");
                return;
            }
            // 定位花了几百毫秒，这期间播放器可能已经自己起了：这时再点一下反而会把它暂停
            if (_sniffer.Count > mediaBaseline)
            {
                Log.Debug("播放", $"定位期间已发出流（本页新增 {_sniffer.Count - mediaBaseline} 条），不再点击");
                return;
            }

            _trustedClickTried++;
            Log.Info("播放", $"播放器没自己起播 · 在播放器上做一次真点击（{why} @ {x:0},{y:0}"
                              + $"{(peeled > 0 ? $" · 先剥掉 {peeled} 层压在上面的广告/遮罩" : "")}）");
            var popupsBefore = _popupBlocked;
            await ClickAtAsync(x, y);
            if (await WaitForMediaAsync(mediaBaseline, 1800, ct) && _sniffer.Count > mediaBaseline)
            {
                _trustedClickWorked = true;
                Log.Info("播放", $"真点击后已发出流（本页新增 {_sniffer.Count - mediaBaseline} 条）");
                return;
            }

            // 点到广告层的典型特征：点完弹出站外窗口却没有流，说明播放器这时根本没挂出播放键
            // （荔枝实测：点一下弹 yn2.top，再点还是弹）。别在原地反复喂广告层，
            // 交回主循环走「重载一次」——新鲜加载时播放器会自己起播，比在这里硬点快得多。
            if (_popupBlocked > popupsBefore)
            {
                Log.Warn("播放", $"这次点击被广告层吃掉了（弹窗 #{_popupBlocked} 已拦截）· 不再盲点，交给重载兜底");
                return;
            }

            // 个别播放器第一下只唤出控制条：原地再点一次
            await ClickAtAsync(x, y);

            if (await WaitForMediaAsync(mediaBaseline, 1200, ct) && _sniffer.Count > mediaBaseline)
            {
                _trustedClickWorked = true;
                Log.Info("播放", $"第二次真点击后已发出流（本页新增 {_sniffer.Count - mediaBaseline} 条）");
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Debug("播放", "真点击兜底失败（不影响其余抓链）：" + AnalysisLog.OneLine(ex.Message, 120));
        }
    }

    /// <summary>解析 <see cref="PlayPointProbe"/> 的返回值。失败的形状统一成 X/Y = -1。</summary>
    internal static (double X, double Y, string Why, int Peeled, bool Playing) ParsePlayPoint(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return (-1, -1, "empty", 0, false);
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            double Num(string name) =>
                root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : -1;
            var peeled = root.TryGetProperty("peeled", out var p) && p.ValueKind == JsonValueKind.Number
                ? p.GetInt32() : 0;
            var playing = root.TryGetProperty("play", out var pl) && pl.ValueKind == JsonValueKind.Number
                          && pl.GetInt32() > 0;
            return (Num("x"), Num("y"), Str(root, "why"), peeled, playing);
        }
        catch { return (-1, -1, "bad-json", 0, false); }
    }

    /// <summary>
    /// 入队前把浏览器 Cookie 罐里「此刻」的 Cookie 补进任务行。
    /// <para>
    /// 为什么非补不可：CDP 的 <c>requestWillBeSent</c> 常常不带 Cookie（Chrome 把它放在晚一步的
    /// <c>requestWillBeSentExtraInfo</c> 里），很多短剧站的清单地址又必须有播放凭证 Cookie 才返回 200，
    /// 缺了就是「每一集都 403」。这里直接问浏览器要 Cookie，比任何抓包快照都新，
    /// 下载端也能拿它去换新凭证。
    /// </para>
    /// </summary>
    public async Task<int> AttachCookiesAsync(IReadOnlyList<SniffedMedia> items)
    {
        var cwv = _view.CoreWebView2;
        if (cwv is null || items.Count == 0) return 0;
        var hit = 0;
        foreach (var m in items)
        {
            var cookie = await CookiesForAsync(cwv, m.Url);
            if (cookie.Length == 0)
            {
                Log.Debug("Cookie", $"浏览器 Cookie 罐里没有该地址可用的 Cookie：{AnalysisLog.OneLine(m.Url, 140)}");
                continue;
            }
            var before = m.Headers.Count;
            m.MergeCookie(cookie);
            if (m.HasCookie)
            {
                hit++;
                Log.Debug("Cookie", $"{m.Name} · 补入 {CookieCount(cookie)} 项 Cookie（头 {before} → {m.Headers.Count} 行）");
            }
        }
        if (hit > 0) Say($"已为 {hit} 条任务补上浏览器 Cookie（缺 Cookie 的站点会 403）");
        return hit;
    }

    /// <summary>取该地址可用的 Cookie：先按媒体地址，取不到再按当前页面地址兜底。</summary>
    async Task<string> CookiesForAsync(CoreWebView2 cwv, string url)
    {
        var found = new List<CoreWebView2Cookie>();
        foreach (var target in new[] { url, CurrentUrl })
        {
            if (string.IsNullOrWhiteSpace(target)) continue;
            try
            {
                var got = await cwv.CookieManager.GetCookiesAsync(target);
                if (got is not null) found.AddRange(got);
                // 媒体域已经给到 Cookie 就收手：再掺页面域的会把无关 Cookie 一起发给 CDN
                if (found.Count > 0) break;
            }
            catch (Exception ex)
            {
                Log.Warn("Cookie", $"读取 Cookie 失败（{AnalysisLog.OneLine(target, 120)}）：{ex.Message}");
            }
        }
        var pairs = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var c in found)
        {
            if (string.IsNullOrWhiteSpace(c?.Name) || !seen.Add(c.Name)) continue;
            pairs.Add($"{c.Name}={c.Value}");
        }
        return string.Join("; ", pairs);
    }

    static int CookieCount(string cookie) => cookie.Split(';', StringSplitOptions.RemoveEmptyEntries).Length;

    /// <summary>执行一次页面内固定表达式，取回字符串结果。</summary>
    async Task<string> EvalAsync(string expression, string tag = "页面表达式")
    {
        var res = await Call("Runtime.evaluate",
            JsonSerializer.Serialize(new { expression, returnByValue = true }));
        try
        {
            using var doc = JsonDocument.Parse(res);
            var v = Prop(Prop(doc.RootElement, "result"), "value");
            return v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        }
        catch (Exception ex)
        {
            Log.Warn("CDP", $"{tag}：读取结果失败 · {ex.Message}");
            return "";
        }
    }

    // ---------------- CDP 事件 ----------------

    void OnRequest(object? sender, CoreWebView2DevToolsProtocolEventReceivedEventArgs e)
    {
        using var doc = ToDoc(e.ParameterObjectAsJson);
        var root = doc.RootElement;
        var id = Str(root, "requestId");
        var req = Prop(root, "request");
        var url = Str(req, "url");
        if (id.Length == 0 || url.Length == 0) return;
        SweepPending();
        var p = _pending.GetOrAdd(id, _ => new Pending());
        p.Url = url;
        p.Page = Str(root, "documentURL");
        p.Type = Str(root, "type");
        MergeHeaders(p.Headers, Prop(req, "headers"));
        // DevTools 图层：保留完整事务（含 POST 体），与嗅探用的在途表互不影响
        if (NetLog.Enabled)
            try { DevToolsOnRequest(root, id, url, p.Page); } catch { }
        var n = Interlocked.Increment(ref _requestCount);
        if (n % 50 == 0) Log.Debug("网络", $"已观察 {n} 个请求 · 最近类型：{AnalysisLog.OneLine(p.Type, 20)}");
        Consider(id, url, p, "网络请求");
    }

    // extraInfo 里带着浏览器真正发出的 Cookie，普通 requestWillBeSent 里经常没有
    void OnExtraInfo(object? sender, CoreWebView2DevToolsProtocolEventReceivedEventArgs e)
    {
        using var doc = ToDoc(e.ParameterObjectAsJson);
        var root = doc.RootElement;
        var id = Str(root, "requestId");
        if (id.Length == 0 || !_pending.TryGetValue(id, out var p)) return;
        MergeHeaders(p.Headers, Prop(root, "headers"));
        if (NetLog.Enabled)
            try
            {
                var extra = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                MergeHeaders(extra, Prop(root, "headers"));
                NetLog.OnExtraHeaders(id, extra);
            }
            catch { }
        Consider(id, p.Url, p, "网络请求");
    }

    void OnResponse(object? sender, CoreWebView2DevToolsProtocolEventReceivedEventArgs e)
    {
        using var doc = ToDoc(e.ParameterObjectAsJson);
        var root = doc.RootElement;
        var id = Str(root, "requestId");
        if (id.Length == 0) return;
        var resp = Prop(root, "response");
        var url = Str(resp, "url");
        var mime = Str(resp, "mimeType");
        var statusEl = Prop(resp, "status");
        var status = statusEl.ValueKind == JsonValueKind.Number && statusEl.TryGetInt32(out var s) ? s : 0;
        var p = _pending.GetOrAdd(id, _ => new Pending());
        if (url.Length > 0) p.Url = url;
        p.Mime = mime;
        if (NetLog.Enabled)
            try { DevToolsOnResponse(root, id); } catch { }
        if (status is < 200 or >= 400) return;

        // 借鉴 GitHub 上 Cat-Catch / m3u8-downloader 的做法：URL 没有 .m3u8 后缀时，
        // 用响应头 Content-Type 兜底识别无扩展名的播放列表接口（很多站点的 API 就是这种）
        if (!MediaSniffer.LooksLikeMedia(url) &&
            (mime.Contains("mpegurl", StringComparison.OrdinalIgnoreCase) ||
             mime.Contains("dash+xml", StringComparison.OrdinalIgnoreCase) ||
             mime.Contains("application/mpd", StringComparison.OrdinalIgnoreCase)))
            Log.Info("嗅探", $"响应头识别为播放列表（无扩展名接口）：{AnalysisLog.OneLine(url, 160)} · {AnalysisLog.OneLine(mime, 40)}");

        Consider(id, url, p, "网络响应");
        var bodyMime = mime.Contains("json", StringComparison.OrdinalIgnoreCase) ||
                       mime.Contains("html", StringComparison.OrdinalIgnoreCase) ||
                       mime.Contains("javascript", StringComparison.OrdinalIgnoreCase) ||
                       mime.Contains("mpegurl", StringComparison.OrdinalIgnoreCase);
        // len == 0 表示「响应头里没有 content-length」：chunked 编码或 HTTP/2 服务端不发它。
        // 播放地址接口（POST + JSON）几乎全是这种，旧逻辑把它们一律跳过 ——
        // 结果就是接口明明调了、地址就在响应体里，嗅探却一条都挖不到，只能干等播放器自己发流。
        // 体量上限只用来挡住超大文件，读不到长度就不预判，交给 getResponseBody 按需取。
        var len = HeaderNumber(Prop(resp, "headers"), "content-length");
        if (bodyMime && len < 3_000_000)
        {
            p.ScanBody = true;
            Log.Debug("响应体", $"待扫描：{AnalysisLog.OneLine(url, 160)} · {AnalysisLog.OneLine(mime, 40)} · "
                              + (len > 0 ? $"{len} 字节" : "长度未知"));
        }
    }

    async void OnLoadingFinished(object? sender, CoreWebView2DevToolsProtocolEventReceivedEventArgs e)
    {
        try
        {
            using var doc = ToDoc(e.ParameterObjectAsJson);
            var root = doc.RootElement;
            var id = Str(root, "requestId");
            if (id.Length == 0) return;
            var encodedEl = Prop(root, "encodedDataLength");
            var encoded = encodedEl.ValueKind == JsonValueKind.Number && encodedEl.TryGetInt64(out var en) ? en : -1;
            if (NetLog.Enabled)
                try { NetLog.OnFinished(id, encoded); } catch { }

            if (!_pending.TryGetValue(id, out var p)) return;
            // 打结束戳交还给清扫逻辑：非媒体请求当场删（它的请求头再没人会看），
            // 媒体请求留一个宽限期，等迟到的 requestWillBeSentExtraInfo 把 Cookie 补上。
            p.DoneAt = Environment.TickCount64;
            // DevTools 图层的记录是独立的（NetLog），删掉在途表不影响它
            if (!MediaSniffer.LooksLikeMedia(p.Url, p.Mime)) _pending.TryRemove(id, out _);
            if (!p.ScanBody) return;
            p.ScanBody = false;
            var res = await Call("Network.getResponseBody",
                "{\"requestId\":" + JsonSerializer.Serialize(id) + "}", quiet: true);
            using var bodyDoc = JsonDocument.Parse(res);
            var body = Str(bodyDoc.RootElement, "body");
            if (body.Length == 0)
            {
                Log.Debug("响应体", $"空响应体：{AnalysisLog.OneLine(p.Url, 160)}");
                // 接口式播放列表在 Consider 里被推迟到这一步入库，正文取不到就必须退回落 URL 判重，
                // 否则这条流会彻底丢掉（宁可多条，不能零条）。
                if (MediaSniffer.IsOpaquePlaylist(p.Url, p.Mime))
                    _sniffer.Add(id, p.Url, HeaderBlock(p.Headers, p.Page), "网络响应", mime: p.Mime,
                                 name: _sniffer.DeriveName(p.Url, p.Page));
                return;
            }
            if (Prop(bodyDoc.RootElement, "base64Encoded").ValueKind == JsonValueKind.True)
            {
                try { body = Encoding.UTF8.GetString(Convert.FromBase64String(body)); }
                catch { return; }   // 二进制资源（图片 / 字体）不参与文本扫描
            }
            // DevTools 图层缓存接口正文：短剧站的 m3u8 大多藏在 POST 接口返回的 JSON 里，
            // AI 侧必须能直接读到原始响应才能判断「接口有没有调、字段叫什么」。
            if (NetLog.Enabled && DevToolsNet.BodyWorthCaching(p.Mime, p.Type))
                try { NetLog.StoreBody(id, body, false); } catch { }
            // 接口返回「整季地址」时先按集号入库：2048 的 data.episodes[].videoUrl 七条地址
            // 原来全被当成本页（第 1 集）的流，于是「7 条流只覆盖 1 集」，校验一直报缺 6 集。
            var hb = HeaderBlock(p.Headers, p.Page);
            var found = 0;
            // 接口式播放列表：按清单内容指纹定身份。同一集换 token 重拉仍并成一条，
            // 不同集各成一条 —— 这是「8 集只入库 1 条」的根治点（见 MediaSniffer.IsOpaquePlaylist）。
            if (MediaSniffer.IsOpaquePlaylist(p.Url, p.Mime))
            {
                var key = "pl:" + MediaSniffer.ContentFingerprint(body);
                var pname = _sniffer.DeriveName(p.Url, p.Page);
                var got = _sniffer.Add(id, p.Url, hb, "网络响应", mime: p.Mime, name: pname, keyOverride: key);
                if (got is not null)
                {
                    found++;
                    Log.Hit("命中", $"{got.Name} ← 接口式播放列表 · 内容指纹 {key[3..]}");
                }
                else
                {
                    Log.Debug("响应体", $"同一份清单重复拉取，已并条：内容指纹 {key[3..]}");
                }
            }
            var mapped = EpisodeJson.Parse(body);
            if (mapped.Count > 1 && _apiFullSeason)
            {
                // 播放接口通道已经按集号把整季地址拿全了（而且是能下载的解码代理地址），
                // 这里再入一遍只会多出一批直连 403 的裸 CDN 行 —— 跳过。
                Log.Debug("响应体", $"接口分集：{mapped.Count} 条已在接口通道入库，跳过（避免同集两行）");
            }
            else if (mapped.Count > 1)
            {
                foreach (var (ep, u) in mapped)
                {
                    var added = _sniffer.Add("api", u, hb, "接口分集", name: null,
                                             pageUrl: p.Page, episode: ep, episodeTo: ep) is not null;
                    if (added) found++;
                    else _sniffer.Enrich(u, null, hb, authoritative: true, episode: ep, episodeTo: ep);
                }
                Log.Info("响应体", $"接口分集：{mapped.Count} 条地址已按集号入库"
                                  + $"（{AnalysisLog.OneLine(p.Url, 100)}）");
            }
            // 响应体只用于两件事：接口式播放列表的内容指纹、整季清单按集号入库。
            // 通用文本扫描（正则挖地址）已按需求取消：它会把推荐位、别的剧、裸 CDN
            // 一起挖进结果表，同一集还会多出一行直连 403 的死链。
            Log.Debug("响应体", $"扫描完成：{AnalysisLog.OneLine(p.Url, 160)} · {body.Length} 字符 · 解析出 {found} 条");
        }
        catch (Exception ex) { Log.Warn("响应体", "读取响应体失败：" + ex.Message); }
    }

    void OnLoadingFailed(object? sender, CoreWebView2DevToolsProtocolEventReceivedEventArgs e)
    {
        using var doc = ToDoc(e.ParameterObjectAsJson);
        var id = Str(doc.RootElement, "requestId");
        var error = Str(doc.RootElement, "errorText");
        if (id.Length > 0 && NetLog.Enabled)
            try { NetLog.OnFailed(id, error); } catch { }
        if (id.Length > 0 && _pending.TryRemove(id, out var p) &&
            MediaSniffer.LooksLikeMedia(p.Url, p.Mime))
        {
            // 未收流时页面自己的预加载失败属预期（推荐位没资源 / 播放器换源重试），
            // 不该按「警告」把界面刷屏；分析/补漏期间的失败才是要看的。
            var line = $"媒体请求失败：{AnalysisLog.OneLine(p.Url, 160)} · {AnalysisLog.OneLine(error, 80)}";
            if (MediaCollectOpen) Log.Warn("网络", line);
            else Log.Debug("网络", "（未收流，已忽略）" + line);
        }
    }

    // ---------------- 工具 ----------------

    void Consider(string id, string url, Pending p, string source)
    {
        // 非主动抓取态一律不入库：页面自己会在无人操作时预加载预览流（2048 实测首页会自动请求
        // 推荐位的 m3u8），旧逻辑把这些也当结果收进表，用户看到的就是「没点分析却已经有结果」。
        // 手动点播放同理：网络放行（否则播放器报废），但结果列表只收主动抓取的流。
        if (!MediaCollectOpen) return;
        // 快速排除：绝大多数请求的地址里连 m3u8 / mpd 字样都没有，先用两次字符串查找挡掉，
        // 省掉 Uri 解析与 mime 判断 —— 这个方法是「每个网络请求」的必经之路。
        if (p.Mime.Length == 0 &&
            url.IndexOf("m3u8", StringComparison.OrdinalIgnoreCase) < 0 &&
            url.IndexOf("mpd", StringComparison.OrdinalIgnoreCase) < 0) return;
        if (!MediaSniffer.LooksLikeMedia(url, p.Mime)) return;
        // 接口式播放列表（AI不用钱：每集都是 /huangguo.php?ac=media&t=<token>）：
        // 地址里没有内容判别符，token 又按易变参数抹掉 —— 此刻入库只能认出「这是同一部剧」，
        // 第 2~8 集会被判成第 1 集的重复。推迟到响应体阶段，按清单内容指纹定身份。
        if (MediaSniffer.IsOpaquePlaylist(url, p.Mime))
        {
            p.ScanBody = true;
            Log.Debug("嗅探", $"接口式播放列表（等响应体定身份）：{AnalysisLog.OneLine(url, 150)} · {AnalysisLog.OneLine(p.Mime, 40)}");
            return;
        }
        // 名字按「发起该请求的文档」推，而不是全局当前页：整季预取时流的 documentURL
        // 才是它真正的来源页，用全局页推会把整季算成同一集。
        var name = _sniffer.DeriveName(url, p.Page);
        var headers = HeaderBlock(p.Headers, p.Page);
        var added = _sniffer.Add(id, url, headers, source, mime: p.Mime, name: name);
        if (added is not null)
        {
            Log.Hit("命中", $"{added.Name} ← {AnalysisLog.OneLine(url, 180)} [{source}]");
            return;
        }

        // 到这儿说明这条流已经在表里（多半是「预探测/邻集预取」先入库，名字是推错的）。
        // 播放器「正在播的那一条」一定是 XHR —— 邻集预取与多 CDN 选路都是 fetch。
        // 它到达的时刻，才真正确定「这个文件属于当前这一集」，此时把名字钉死。
        // 逐集走完一圈，被预取进来的每一条都会被各自的 XHR 纠正到正确集号。
        if (p.Type.Equals("XHR", StringComparison.OrdinalIgnoreCase) &&
            _sniffer.Enrich(url, name, headers, authoritative: true) is not null)
        {
            Interlocked.Increment(ref _enrichHits);   // 让逐集等待提前收工，见 WaitForMediaAsync
            Log.Debug("命中", $"按播放中的 XHR 校正集名：{name} ← {AnalysisLog.OneLine(url, 140)}");
        }
        else
            Log.Debug("命中", $"重复或无效候选：{AnalysisLog.OneLine(url, 180)} [{source}]");
    }

    List<string> HeaderBlock(Dictionary<string, string> headers, string page)
    {
        var list = new List<string>();
        foreach (var kv in headers)
            if (!kv.Key.StartsWith(':')) list.Add($"{kv.Key}: {kv.Value}");
        if (!headers.Keys.Any(k => k.Equals("Referer", StringComparison.OrdinalIgnoreCase)) &&
            !string.IsNullOrWhiteSpace(page))
            list.Add("Referer: " + page);
        if (!headers.Keys.Any(k => k.Equals("User-Agent", StringComparison.OrdinalIgnoreCase)) &&
            !string.IsNullOrWhiteSpace(_ua))
            list.Add("User-Agent: " + _ua);
        return list;
    }

    async Task<string> Call(string method, string parameters, bool quiet = false)
    {
        var cwv = _view.CoreWebView2;
        if (cwv is null) return "{}";
        // WebView2 刚建好时偶尔会短暂拒绝 CDP 调用（"Value does not fall within the expected range"），
        // 尤其 MCP 远程打开浏览器这种时序；短暂重试比直接放弃稳得多。
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                var task = cwv.CallDevToolsProtocolMethodAsync(method, parameters);
                if (await Task.WhenAny(task, Task.Delay(6000)) != task)
                {
                    // 放弃等待不等于它不会结束：这条 CDP 调用之后可能抛（页面已销毁、渲染进程退出）。
                    // 不观察的话异常会挂到 TaskScheduler.UnobservedTaskException 上，在最不相关的
                    // 时刻炸一条「未观察异常」崩溃日志；顺带让 CrashGuard 每轮都写一份 crash-*.log。
                    _ = task.ContinueWith(t => _ = t.Exception,
                                          TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
                    Log.Warn("CDP", $"{method} 6 秒无响应，准备第 {attempt + 2} 次尝试");
                    continue;
                }
                return await task;
            }
            catch (Exception ex)
            {
                if (attempt == 2)
                {
                    // quiet：本来就允许失败的调用（如 getResponseBody —— MSE 的媒体分片读完就回收，
                    // 正文取不到是常态）。这类失败若按错误刷日志，一集能刷出十几条红字，
                    // 把真正的错误埋掉，也把状态栏冲成「CDP 失败」。
                    if (quiet) Log.Debug("CDP", $"{method} 取不到（可忽略）：{AnalysisLog.OneLine(ex.Message, 100)}");
                    else Say($"CDP {method} 失败：{ex.Message}", LogLevel.Error, "CDP");
                    return "{}";
                }
                await Task.Delay(250);
            }
        }
        Say($"CDP {method} 连续 3 次无响应，已跳过（本次嗅探可能不完整）", LogLevel.Error, "CDP");
        return "{}";
    }

    static JsonDocument ToDoc(string? json) => JsonDocument.Parse(json ?? "{}");

    static JsonElement Prop(JsonElement el, string name)
        => el.ValueKind == JsonValueKind.Object && el.TryGetProperty(name, out var v) ? v : default;

    static string Str(JsonElement el, string name)
    {
        var v = Prop(el, name);
        return v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    }

    static void MergeHeaders(Dictionary<string, string> target, JsonElement obj)
    {
        if (obj.ValueKind != JsonValueKind.Object) return;
        foreach (var p in obj.EnumerateObject())
            if (p.Value.ValueKind == JsonValueKind.String)
                target[p.Name] = p.Value.GetString() ?? "";
    }

    static long HeaderNumber(JsonElement headers, string name)
    {
        if (headers.ValueKind != JsonValueKind.Object) return 0;
        foreach (var p in headers.EnumerateObject())
            if (p.Name.Equals(name, StringComparison.OrdinalIgnoreCase) &&
                long.TryParse(p.Value.ToString(), out var n)) return n;
        return 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        McpDebugServer.Detach(this);
        if (_reqRecv is not null) _reqRecv.DevToolsProtocolEventReceived -= OnRequest;
        if (_extraRecv is not null) _extraRecv.DevToolsProtocolEventReceived -= OnExtraInfo;
        if (_respRecv is not null) _respRecv.DevToolsProtocolEventReceived -= OnResponse;
        if (_finishRecv is not null) _finishRecv.DevToolsProtocolEventReceived -= OnLoadingFinished;
        if (_failRecv is not null) _failRecv.DevToolsProtocolEventReceived -= OnLoadingFailed;
        if (_consoleRecv is not null) _consoleRecv.DevToolsProtocolEventReceived -= OnConsoleApi;
        if (_exceptionRecv is not null) _exceptionRecv.DevToolsProtocolEventReceived -= OnExceptionThrown;
        // 停止令牌也要释放：调用 Cancel 之后没人 Dispose 会留下一个未释放的 CTS（内核等待句柄）。
        try { _crawlCts?.Cancel(); _crawlCts?.Dispose(); } catch { }
        _crawlCts = null;
        _view.Dispose();
    }
}
