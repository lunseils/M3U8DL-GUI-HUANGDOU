using System.Text.Json;
using System.Text.RegularExpressions;

namespace M3U8DL.Browser;

/// <summary>详情页里的一处「播放入口」：一个按钮/播放器可能带多个播放地址（多线路）。</summary>
/// <param name="Title">该入口的标题（「剧名 1-2 副标题」/「剧名 第6集」），集号范围从它里面解析。</param>
/// <param name="EventId">57 网的 <c>data-play-event</c>；其他站为空。用来把 <c>/events/{id}/</c> 页并入剧集作用域。</param>
internal sealed record SeriesPlay(string Title, int Start, int End, IReadOnlyList<string> Sources, string EventId);

/// <summary>
/// 详情页识别结果：剧名候选、总集数、页面上的播放入口与分集链接。
/// <para>
/// 需求：不能只靠 <c>document.title</c> 猜剧名与集数。标题里混着「AI成人短剧」「合集」「第6集」
/// 与站名；集数则分散在 JSON-LD、data-* 属性、正文「共N集」、data-play 的集号范围里。
/// 这里一次把四路信号都取回来，由 <see cref="ResolveTitle"/> / <see cref="ComputeTotal"/> 定夺。
/// </para>
/// <para>
/// 专门覆盖「详情页直接展示第一集播放链接」的站：详情页本身就是第 1 集播放页时，页面上
/// 没有分集链接也能从 <c>&lt;video&gt;</c> / <c>data-hls-src</c> / 内嵌 JSON 拿到第 1 集，
/// 之后按分集链接继续（或由完整性校验补抓）。
/// </para>
/// </summary>
internal sealed record SeriesDetail(
    string Url,
    string Title,
    string TitleSource,
    int Total,
    string TotalSource,
    IReadOnlyList<SeriesPlay> Plays,
    IReadOnlyList<(int Ep, int EpTo, string Url)> Links)
{
    /// <summary>剧集作用域键（抹掉集号）：/events/ 页单独看是「一部剧」，/dramas/ 页是另一部。</summary>
    public string ScopeKey => MediaSniffer.SeriesKeyOf(Url);

    /// <summary>
    /// 站点配置 <c>episodeSelector</c> 命中的「容器里的分集链接数」（0 = 没命中容器）。
    /// 黄果 / 黄瓜 / 野果 的分集入口没有集号，只能靠数量确定总集数。
    /// </summary>
    public int SelCount { get; init; }

    /// <summary>页面上是否已经有播放器（video / player 容器 / 播放 iframe）。用来区分「详情页」与「列表页」。</summary>
    public bool PlayerHint { get; init; }

    /// <summary>来自站点配置分集选择器的链接（容器内或被选择器直接命中）。这些地址不受剧键过滤。</summary>
    public IReadOnlySet<string> TrustedLinks { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 「APP 专享」的集号（页面入口写着「7 APP」「会员专享」）。
    /// <para>
    /// 橙果实测：第 7 集起入口标 <c>APP</c>，网页端点进去播放器一直 00:00、一个 m3u8 都不发
    /// （手机 APP 里才放）。这类集不能算「缺失」，也不能去逐个导航 —— 白等 8 秒 × N 集，
    /// 补漏还永远补不上，最后报一整排红色的「缺 7,8,9…」。
    /// </para>
    /// </summary>
    public IReadOnlySet<int> GatedEps { get; init; } = new HashSet<int>();

    /// <summary>
    /// 剔除「别的剧」之前的链接条数（探针在页面上看到多少条像分集的链接）。
    /// <para>
    /// 列表页判定必须用它：主页上几十个 <c>/drama/detail/{id}/</c> 全都会被「剧键不同」剔掉，
    /// 剔完 Links 变 0 —— 只看剔完的条数，主页就会被当成「看不出是哪部剧的详情页」，
    /// 总集数还写着 80，日志自相矛盾（野果实测）。
    /// </para>
    /// </summary>
    public int RawLinks { get; init; }

    /// <summary>入口看起来像详情页（有分集入口 / 有总集数 / 播放器已就位）。</summary>
    public bool LooksLikeDetail => Links.Count > 1 || Plays.Count > 0 || Total > 1 || PlayerHint;

    /// <summary>
    /// 是不是「单集发布页」：57 的 <c>/events/{事件ID}/</c> 一个地址只发一集
    /// （同一集可能挂多个播放器/地址），整剧入口在 <c>/dramas/{剧ID}/</c>。
    /// <para>
    /// 需求：「一键分析」要同时支持从 <c>/dramas/</c> 自动爬全部分集、以及从 <c>/events/</c>
    /// 单独爬取。单集页不能按整剧续跳 —— 页面上的「分集链接」常是同站其它剧的事件页，
    /// 跳过去只会抓到别的剧（被作用域丢掉），白等几十秒还给出错误的总集数。
    /// </para>
    /// </summary>
    public bool IsSingleEpisodePage => Url.Contains("/events/", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 作用域别名：57 网的详情页 <c>/dramas/{剧ID}/</c> 与分集发布页 <c>/events/{事件ID}/</c>
    /// 在 URL 上毫无关系（一个是剧、一个是事件）。从详情页出发抓取时，把每个事件的地址
    /// 加入别名，否则嗅探器会把事件页上抓到的流当成「别的剧」全部丢掉。
    /// </summary>
    public IReadOnlyList<string> ScopeAliases()
    {
        var list = new List<string>();
        if (!Uri.TryCreate(Url, UriKind.Absolute, out var baseUri)) return list;
        var isDramaRoute = baseUri.AbsolutePath.Contains("/dramas/", StringComparison.OrdinalIgnoreCase);
        if (!isDramaRoute) return list;
        foreach (var p in Plays)
        {
            if (string.IsNullOrWhiteSpace(p.EventId)) continue;
            if (!p.EventId.All(char.IsDigit)) continue;
            var u = new Uri(baseUri, "/events/" + p.EventId + "/").ToString();
            var key = MediaSniffer.SeriesKeyOf(u);
            if (key.Length > 0 && !list.Contains(key, StringComparer.OrdinalIgnoreCase)) list.Add(key);
        }
        return list;
    }
}

/// <summary>把 <see cref="SeriesPlay"/> 映射到具体集号后的结果（直接可入嗅探器）。</summary>
/// <param name="Referer">该集自己的页面地址：57 的地址要按 <c>/events/{id}/</c> 带 Referer，否则 CDN 判盗链。</param>
internal sealed record MappedPlay(int Ep, int EpTo, string Url, string Name, string Referer);

/// <summary>
/// 详情页探针（页面内 JS）与解析规则。纯读 DOM，不点击、不导航。
/// </summary>
internal static class SeriesDetailReader
{
    /// <summary>
    /// 生成探针脚本。<paramref name="extraSelectors"/> 来自站点配置的 <c>episodeSelector</c>
    /// （如黄果的 <c>[class*='episode']</c>、2048 的 <c>[data-testid^='episode-']</c>）——
    /// 通用规则猜不到这些站的分集入口长什么样，必须把站点自己的选择器喂进来。
    /// </summary>
    public static string ProbeJs(string? extraSelectors)
    {
        var json = "[]";
        if (!string.IsNullOrWhiteSpace(extraSelectors))
        {
            var parts = extraSelectors.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            // 选择器里有单引号 / 双引号，默认编码器会把它们转成 \u0027，虽然 JS 也认，
            // 但日志与测试里全变成转义串，排障时看不出到底是哪个选择器 —— 用宽松编码。
            if (parts.Length > 0)
                json = JsonSerializer.Serialize(parts, new JsonSerializerOptions
                {
                    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
                });
        }
        return ProbeTemplate.Replace("__EXTRA__", json);
    }

    /// <summary>
    /// 一次取回：标题候选（带来源）、总集数（JSON-LD / 正文 / 分集入口数量）、
    /// 播放入口（data-play / data-hls-src / video）、分集链接（带集号范围）。
    /// </summary>
    const string ProbeTemplate = """
        (function(){
          var EXTRA=__EXTRA__;
          var out={url:location.href,title:document.title||'',names:[],ldTotal:0,bodyTotal:0,selTotal:0,player:0,plays:[],links:[]};
          function clean(s){return String(s==null?'':s).replace(/\s+/g,' ').trim();}
          function addName(v,src){
            v=clean(v); if(!v||v.length>140)return;
            for(var i=0;i<out.names.length;i++){ if(out.names[i].v===v)return; }
            out.names.push({v:v,src:src});
          }
          function first(sel){try{return document.querySelector(sel);}catch(x){return null;}}
          try{var h1=first('h1'); if(h1)addName(h1.textContent,'h1');}catch(e){}
          try{var h2=first('h2'); if(h2)addName(h2.textContent,'h2');}catch(e){}
          try{var og=first('meta[property="og:title"]'); if(og)addName(og.getAttribute('content'),'og');}catch(e){}
          try{var tw=first('meta[name="twitter:title"]'); if(tw)addName(tw.getAttribute('content'),'twitter');}catch(e){}
          // 很多短剧站详情页根本没有 h1/h2（黄桃、黄果、香蕉实测），剧名只在这些 class 里
          var tsel=['[class*="drama"][class*="title"]','[class*="video"][class*="title"]',
                    '[class*="media"][class*="title"]','[class*="detail"][class*="title"]',
                    '[class*="drama"][class*="name"]','[class*="video"][class*="name"]'];
          for(var ti=0;ti<tsel.length;ti++){ var te=first(tsel[ti]); if(te)addName(te.textContent,'sel'); }
          addName(out.title,'title');

          // ---- JSON-LD：剧名 / 集数（TVSeries.numberOfEpisodes，注意 57 网这里数的是「事件」不是「集」）----
          function walk(o,depth){
            if(!o||depth>4)return;
            if(Object.prototype.toString.call(o)==='[object Array]'){
              for(var i=0;i<o.length&&i<12;i++)walk(o[i],depth+1); return;
            }
            if(typeof o!=='object')return;
            var t=String(o['@type']||'');
            if(/TVSeries|TVSeason|Movie|VideoObject|CreativeWork|NewsArticle|WebPage|Clip|Episode/i.test(t)){
              if(o.name)addName(o.name,'ld');
              if(o.headline)addName(o.headline,'ld');
              if(o.alternateName&&typeof o.alternateName==='string')addName(o.alternateName,'ld');
            }
            var ne=parseInt(o.numberOfEpisodes,10);
            if(ne>0&&ne<2000)out.ldTotal=Math.max(out.ldTotal,ne);
            var en=parseInt(o.episodeNumber,10);
            if(en>0&&en<2000)out.ldTotal=Math.max(out.ldTotal,en);
            var keys=['itemListElement','containsSeason','episode','episodes','hasPart','mainEntity','partOfSeries'];
            for(var k=0;k<keys.length;k++){ if(o[keys[k]])walk(o[keys[k]],depth+1); }
          }
          try{
            var lds=document.querySelectorAll('script[type="application/ld+json"]');
            for(var i=0;i<lds.length;i++){
              var txt=(lds[i].textContent||'').trim(); if(!txt)continue;
              var d=null; try{d=JSON.parse(txt);}catch(e){continue;}
              walk(d,0);
            }
          }catch(e){}

          // ---- 播放入口：data-play（57 的 /dramas/ 卡片）与 data-hls-src（57 的 /events/ 播放器）----
          function srcOf(o){
            if(!o)return '';
            if(typeof o==='string')return o;
            return o.hls||o.m3u8||o.url||o.src||o.file||o.videoUrl||'';
          }
          function okUrl(u){return /^https?:\/\//i.test(u)||/^\/\//.test(u);}
          try{
            var cards=document.querySelectorAll('[data-play]');
            for(var i=0;i<cards.length&&i<150;i++){
              var el=cards[i], raw=el.getAttribute('data-play')||'', arr=null;
              try{arr=JSON.parse(raw);}catch(e){
                try{arr=JSON.parse(raw.replace(/&quot;/g,'"').replace(/&#34;/g,'"').replace(/&amp;/g,'&'));}catch(e2){arr=null;}
              }
              if(arr&&Object.prototype.toString.call(arr)!=='[object Array]'){
                arr=(typeof arr==='object')?[arr]:[];
              }
              var srcs=[];
              if(arr)for(var k=0;k<arr.length&&k<16;k++){
                var u=srcOf(arr[k]); if(u&&okUrl(u))srcs.push(String(u));
              }
              if(!srcs.length)continue;
              out.plays.push({t:clean(el.getAttribute('data-play-title')||el.getAttribute('title')||el.textContent||''),
                              e:el.getAttribute('data-play-event')||'', s:srcs});
            }
            var hs=document.querySelectorAll('[data-hls-src],[data-fallback-src],[data-m3u8],[data-video-url],[data-play-url]');
            for(var j=0;j<hs.length&&j<40;j++){
              var el2=hs[j];
              var u2=el2.getAttribute('data-hls-src')||el2.getAttribute('data-fallback-src')||
                     el2.getAttribute('data-m3u8')||el2.getAttribute('data-video-url')||el2.getAttribute('data-play-url');
              if(!u2||!/\.(?:m3u8|mpd)(?:[?#]|$)/i.test(u2))continue;
              out.plays.push({t:clean(el2.getAttribute('data-title')||el2.getAttribute('title')||document.title||''),
                              e:el2.getAttribute('data-view-event')||'', s:[u2]});
            }
            var vs=document.querySelectorAll('video, video source');
            for(var v=0;v<vs.length&&v<8;v++){
              var u3=vs[v].currentSrc||vs[v].src||vs[v].getAttribute('src');
              if(u3&&/\.(?:m3u8|mpd)(?:[?#]|$)/i.test(u3))out.plays.push({t:'',e:'',s:[u3]});
            }
          }catch(e){}

          // ---- 正文里的总集数 ----
          // 必须先剔除「推荐位 / 广告位 / 页脚」再读正文：黄果实测详情页底部有十几张推荐卡，
          // 卡片徽标写着「全10集」「更新至21集」，原来直接从整页 innerText 里抓第一个「N 集」，
          // 于是一部 3 集的剧被声明成 10 集，收尾校验追杀 7 个不存在的集。
          function bodyText(){
            try{
              var b=document.body?document.body.cloneNode(true):null;
              if(!b)return '';
              var noise='[class*="drama-card"],[class*="ssp"],[class*="promo"],[class*="recommend"],[class*="related"],'
                        +'[class*="footer"],[class*="rank"],[class*="banner"],[class*="ad-"],[class*="advert"],'
                        +'footer,nav,aside,[aria-hidden="true"]';
              var killed=b.querySelectorAll(noise);
              for(var i=0;i<killed.length;i++){ try{killed[i].parentNode.removeChild(killed[i]);}catch(e){} }
              return (b.innerText||'');
            }catch(e){ return (document.body?document.body.innerText:''); }
          }
          try{
            var txt=(bodyText()+' '+(document.title||''));
            var m=txt.match(/(?:共|全|总|总共|共有)\s*第?\s*(\d{1,4})\s*[集话話期]/);
            if(m)out.bodyTotal=parseInt(m[1],10)||0;
            m=txt.match(/更新(?:至|到)\s*第?\s*(\d{1,4})\s*[集话話期]?/);
            if(m)out.bodyTotal=Math.max(out.bodyTotal,parseInt(m[1],10)||0);
          }catch(e){}

          // ---- 播放器是否已就位（详情页 vs 列表页的关键区分：列表页没有播放器）----
          try{
            out.player=(document.querySelector('video,#player,.player,[class*="player"],[class*="Player"],iframe[src*="player"]')?1:0);
          }catch(e){}

          // ---- 分集入口 ----
          function epOf(s){
            var m=s.match(/第\s*(\d{1,4})\s*[-–~—至到]\s*(\d{1,4})\s*[集话話期]/);
            if(m)return {a:+m[1],b:+m[2]};
            m=s.match(/第\s*(\d{1,4})\s*[集话話期]/); if(m)return {a:+m[1],b:+m[1]};
            m=s.match(/[?&](?:ep|epi|episode|e|ji|vindex|chapter|index)=(\d{1,4})(?:[&#]|$)/i);
            if(m)return {a:+m[1],b:+m[1]};
            // /episodes/2、/media/short-dramas/1/episodes/3（2048）、/ep-2/、/episode-2/
            m=s.match(/\/(?:episodes?|eps?)[-_\/]?(\d{1,4})(?=[\/?#&.]|$)/i);
            if(m)return {a:+m[1],b:+m[1]};
            m=s.match(/[-_\/]ep(?:isode)?[-_]?(\d{1,4})(?=[\/?#&.]|$)/i);
            if(m)return {a:+m[1],b:+m[1]};
            // /play/{剧}-{线路}-{集}.html（苹果CMS）与 /play/{剧}-{集}
            m=s.match(/\/play\/\d+[-_]\d+[-_](\d{1,4})(?=[\/?#&.]|$)/i);
            if(m)return {a:+m[1],b:+m[1]};
            // /vodplay/{剧}-{线路}-{集}.html（17RIP 苹果CMS）：不认的话「正片」这一条
            // 会被当无集号链接，最后按「地址形态相同」把推荐位的 /voddetail/{别的剧} 编成 28 集
            m=s.match(/\/(?:vodplay|vodplaylist)\/\d+[-_]\d+[-_](\d{1,4})(?=[\/?#&.]|$)/i);
            if(m)return {a:+m[1],b:+m[1]};
            m=s.match(/\/play\/\d+[-_](\d{1,4})(?=[\/?#&.]|$)/i);
            if(m)return {a:+m[1],b:+m[1]};
            return null;
          }
          function attrNum(el){
            if(!el||!el.getAttribute)return null;
            var ns=['data-ep','data-episode','data-episode-number','data-index','data-no','data-testid','aria-label','title'];
            for(var i=0;i<ns.length;i++){
              var v=el.getAttribute(ns[i]); if(!v)continue;
              var r=epOf(v); if(r&&r.a)return r;
            }
            return null;
          }
          function absOf(h){try{return new URL(h,location.href).href;}catch(e){return '';}}

          var all=[],seenA=[],trusted={};
          function pushA(a,isTrusted){ if(!a)return; if(isTrusted)trusted[String(a.getAttribute('href')||'')]=1; if(seenA.indexOf(a)>=0)return; seenA.push(a); if(all.length<400)all.push(a); }
          try{var as=document.querySelectorAll('a[href]'); for(var i=0;i<as.length;i++)pushA(as[i],false);}catch(e){}

          // 分集入口上的「APP 专享」标记（橙果实测：第 7 集起入口文字是「7 APP」，
          // 网页端点进去播放器永远是 00:00、一个 m3u8 都不发，只能装 APP 看）。
          // 荔枝写法是「3App」（不带空格、大小写混排），所以只认「结尾是 APP」。
          // 这类集不计入「缺失」，也不去逐个导航 —— 白等 8 秒 × N 集还永远补不上。
          function gated(s){
            var t=clean(s);
            if(!t)return 0;
            if(/APP\s*$/i.test(t))return 1;
            return /会员专享|付费专享|VIP专享|仅限APP|APP内观看/i.test(t)?1:0;
          }

          // 站点配置的分集选择器：命中的可能是容器（#nineEpisodeGrid），也可能是链接本身
          var groups=[],selMax=0,eps=[];
          for(var e=0;e<EXTRA.length;e++){
            var nodes=null; try{nodes=document.querySelectorAll(EXTRA[e]);}catch(x){continue;}
            if(!nodes||!nodes.length)continue;
            for(var k=0;k<nodes.length;k++){
              var nd=nodes[k];
              if(nd.tagName==='A'){pushA(nd,true);continue;}
              var inner=[]; try{inner=nd.querySelectorAll('a[href]');}catch(x){inner=[];}
              if(inner.length){ for(var j=0;j<inner.length;j++)pushA(inner[j],true); groups.push(inner); continue; }
              // 没有 href 的分集按钮（2048 的 <button data-testid="episode-3">第3集</button>）：
              // 记下集号，交给外层按「地址末段换成集号」合成地址（页面路由本来就是 /episodes/N）。
              var nr=attrNum(nd)||epOf(clean(nd.textContent||''));
              if(nr&&nr.a)eps.push(nr.a);
            }
          }
          // 「分集入口数量」只认容器里的链接数：直接数命中的元素个数会把
          // 容器自身、每集的多余装饰节点也算进去（实测会多报 1~2 集，收尾校验就去补不存在的集）
          for(var gs=0;gs<groups.length;gs++){ if(groups[gs].length>selMax)selMax=groups[gs].length; }
          if(eps.length>selMax)selMax=eps.length;
          out.eps=eps;

          var cand=[],pend=[];
          for(var i=0;i<all.length;i++){
            var a=all[i],href=a.getAttribute('href')||'';
            if(!href||href.charAt(0)==='#')continue;
            var u=absOf(href); if(!u)continue;
            if(u.indexOf(location.hostname)<0)continue;
            var t=clean(a.textContent||'');
            var k=trusted[href]?1:0;
            var r=epOf(t+' '+u)||attrNum(a);
            // 选集按钮的文字常常只是一个数字（橙果 <a href="/play/{slug}/3">3</a>）。
            // 不认它的话整批链接都「没有集号」，只能按 DOM 顺序编号 —— 而详情页的
            // 选集顺序并不等于集号顺序（第一张卡往往是「立即播放/当前集」），
            // 实测 13 集被判成「第1集=/6、第2集=/1…」，整季错位。
            if(!r){
              var bare=clean(t).match(/^(\d{1,4})(?:\s*APP)?$/i);
              if(bare)r={a:+bare[1],b:+bare[1]};
            }
            if(r&&r.a)cand.push({u:u,a:r.a,b:r.b||r.a,k:k,g:gated(t)});
            else pend.push({u:u,el:a,k:k,g:gated(t)});
          }

          // 无集号的站（黄果 / 黄瓜 / 野果）：按容器内 DOM 顺序编号。
          // 优先只用「可信链接」（站点配置命中），这样页面底部的推荐位不会被当成后续集；
          // 没有任何可信链接时才退回「地址形态相同」的最大一组（至少 3 条才认）。
          var ord=[];
          if(pend.length){
            var pick=null;
            for(var g=0;g<groups.length;g++){
              var gm=[];
              for(var q=0;q<groups[g].length;q++){
                for(var p=0;p<pend.length;p++){ if(pend[p].el===groups[g][q]){gm.push(pend[p]);break;} }
              }
              if(gm.length>=2&&(!pick||gm.length>pick.length))pick=gm;
            }
            if(!pick){
              var only=[];
              for(var p3=0;p3<pend.length;p3++){ if(pend[p3].k)only.push(pend[p3]); }
              if(only.length>=2)pick=only;
            }
            if(!pick){
              var map={};
              for(var p2=0;p2<pend.length;p2++){
                var s=pend[p2].u.replace(/\d+/g,'#');
                if(!map[s])map[s]=[];
                map[s].push(pend[p2]);
              }
              for(var key in map){ if(map[key].length>=3&&(!pick||map[key].length>pick.length))pick=map[key]; }
            }
            // 同一集常有两三个锚点（封面一个、标题一个、「▶ 播放」一个，href 完全相同）。
            // 按 DOM 顺序编号时不去重，同一集会被编成好几个集号 —— 57 实测：6 个事件页
            // 挂 12 个锚点，编出 1~10 集，把一部 9 集的剧声明成 10 集，收尾校验去补一个不存在的第 10 集。
            if(pick)for(var i2=0;i2<pick.length;i2++){
              var pu=pick[i2].u,dup=false;
              for(var q2=0;q2<ord.length;q2++){ if(ord[q2].u===pu){dup=true;break;} }
              if(dup)continue;
              ord.push({u:pu,a:ord.length+1,b:ord.length+1,k:pick[i2].k,g:pick[i2].g});
            }
          }

          var seen={};
          // 去重键带上地址：同一集号在不同剧的推荐位里都会出现（2048 首页推荐 card 也是 /episodes/1），
          // 只按集号去重会把「本剧第 1 集」丢掉、留下别的剧的地址。
          function addLink(o){var k=o.a+'-'+o.b+'|'+o.u; if(seen[k])return; seen[k]=1; out.links.push(o);}
          for(var c=0;c<cand.length;c++)addLink(cand[c]);
          for(var o2=0;o2<ord.length;o2++)addLink(ord[o2]);
          if(selMax>out.selTotal)out.selTotal=selMax;
          if(ord.length>out.selTotal)out.selTotal=ord.length;
          return JSON.stringify(out);
        })()
        """;

    /// <summary>解析探针回传的 JSON；页面没响应 / 结构不对时返回 null（调用方退回标题推断）。</summary>
    public static SeriesDetail? Parse(string? json, string fallbackUrl)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            var url = Str(root, "url");
            if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) url = fallbackUrl;

            var names = new List<(string Value, string Source)>();
            if (root.TryGetProperty("names", out var namesNode) && namesNode.ValueKind == JsonValueKind.Array)
                foreach (var n in namesNode.EnumerateArray())
                {
                    var v = Str(n, "v");
                    if (v.Length > 0) names.Add((v, Str(n, "src")));
                }

            var plays = new List<SeriesPlay>();
            if (root.TryGetProperty("plays", out var playsNode) && playsNode.ValueKind == JsonValueKind.Array)
                foreach (var p in playsNode.EnumerateArray())
                {
                    var sources = new List<string>();
                    if (p.TryGetProperty("s", out var sNode) && sNode.ValueKind == JsonValueKind.Array)
                        foreach (var s in sNode.EnumerateArray())
                        {
                            var u = s.GetString() ?? "";
                            if (u.Length > 0) sources.Add(u);
                        }
                    if (sources.Count == 0) continue;
                    var title = Str(p, "t");
                    var (a, b) = SeriesName.ParseEpisode(title);
                    plays.Add(new SeriesPlay(title, a, b, sources, Str(p, "e")));
                }

            var links = new List<(int, int, string)>();
            var trusted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var gated = new HashSet<int>();
            if (root.TryGetProperty("links", out var linksNode) && linksNode.ValueKind == JsonValueKind.Array)
                foreach (var l in linksNode.EnumerateArray())
                {
                    var u = Str(l, "u");
                    if (!u.StartsWith("http", StringComparison.OrdinalIgnoreCase)) continue;
                    var a = Int(l, "a");
                    var b = Int(l, "b");
                    if (a <= 0) continue;
                    if (b < a) b = a;
                    // k=1：这条链接来自站点配置的分集选择器（容器内或选择器直接命中）。
                    // 站点自己声明的分集入口比「剧键长得像不像」可靠得多 ——
                    // 黄果 /video/{集ID}/、橙果 /play/{id}/ 每集地址与详情页根本不同键。
                    if (Int(l, "k") == 1) trusted.Add(u);
                    // g=1：入口标着「APP」/「会员专享」——网页端没有流，不算缺失
                    if (Int(l, "g") == 1) for (var e = a; e <= b; e++) gated.Add(e);
                    links.Add((a, b, u));
                }

            var ldTotal = Int(root, "ldTotal");
            var bodyTotal = Int(root, "bodyTotal");
            var selTotal = Int(root, "selTotal");

            var (title2, titleSource) = ResolveTitle(names, url);
            var (total, totalSource) = ComputeTotal(plays, links, bodyTotal, ldTotal, selTotal);

            return new SeriesDetail(url, title2, titleSource, total, totalSource, plays, links)
            {
                SelCount = selTotal,
                PlayerHint = Int(root, "player") > 0,
                TrustedLinks = trusted,
                GatedEps = gated
            };
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 剧名定夺：<b>书名号优先</b>（需求：只保留《》里的内容），其次带集数标记的候选，
    /// 再按 h1 / 文档标题 / og / JSON-LD 的顺序。
    /// <para>
    /// 为什么要看「带不带集数标记」：2048 这类 SPA 的 <c>og:title</c> 是全站写死的宣传语
    /// （「麻豆传媒AI，原创AI成人视频…」，实测），只有 <c>document.title</c> 随路由变
    /// （「2048 原创 - 被同学强奸的巨乳妈妈 第1集 - AI短剧」）。原来 og 排在 title 前面，
    /// 结果整部剧都叫「麻豆传媒AI，原创AI成人视频…」。
    /// </para>
    /// </summary>
    static (string, string) ResolveTitle(List<(string Value, string Source)> names, string url)
    {
        var marker = new Regex(@"第\s*\d{1,4}\s*[集话話期]|[集话話期]\s*\d{1,4}", RegexOptions.Compiled);
        var ordered = names
            .OrderBy(n => n.Value.Contains('《') || n.Value.Contains('》') ? 0 : 1)
            .ThenBy(n => marker.IsMatch(n.Value) ? 0 : 1)
            .ThenBy(n => n.Source switch
            {
                "h1" => 0, "title" => 1, "og" => 2, "ld" => 3, "h2" => 4, "twitter" => 5, "sel" => 6, _ => 7
            })
            .ToList();

        foreach (var (value, source) in ordered)
        {
            var cleaned = SeriesName.Clean(value);
            if (cleaned.Length == 0) continue;
            if (IsSiteBrandOnly(cleaned)) continue;
            return (cleaned, source);
        }
        // 全空：用域名兜底，至少任务名不是空的
        var host = "";
        if (Uri.TryCreate(url, UriKind.Absolute, out var u)) host = u.Host.Split('.')[0];
        return (SeriesName.Clean(host).Length > 0 ? SeriesName.Clean(host) : "video", "host");
    }

    static bool IsSiteBrandOnly(string name)
        => name is "57短剧" or "57吃瓜" or "57吃瓜网" or "短剧" or "AI成人短剧" or "AI短剧" or "首页" or "详情"
           // 各站主页 h1 就是站名（黄果短剧 / 黄桃短剧…）：命中品牌名时不该当剧名
           || (name.EndsWith("短剧", StringComparison.Ordinal) && name.Length <= 6)
           // 野果 / 柚子 / 荔枝的标题是「…短剧官网」；漫剧站是「黄果漫剧」
           || (name.EndsWith("短剧官网", StringComparison.Ordinal) && name.Length <= 10)
           || (name.EndsWith("官网", StringComparison.Ordinal) && name.Length <= 8)
           || (name.EndsWith("漫剧", StringComparison.Ordinal) && name.Length <= 6)
           || name.StartsWith("正在进入", StringComparison.Ordinal)
           || name.EndsWith("在线观看", StringComparison.Ordinal);

    /// <summary>
    /// 总集数定夺，按可信度排序：
    /// <list type="number">
    /// <item>播放入口的集号范围（57 的「1-2 / 3-5 / 第6集」直接给出真实集数）；</item>
    /// <item>正文「共N集 / 更新至N集」；</item>
    /// <item>分集入口数量（配置选择器命中的容器里有几个链接 —— 黄果 / 黄瓜 / 野果 没有集号，只数得出数量）；</item>
    /// <item>JSON-LD 的 numberOfEpisodes（57 网这里是「事件数」，不能当集数，故排后面）；</item>
    /// <item>分集链接的最大集号；</item>
    /// <item>分集链接条数（最后兜底：能数出几条就按几条校验）。</item>
    /// </list>
    /// </summary>
    static (int, string) ComputeTotal(List<SeriesPlay> plays, List<(int Ep, int EpTo, string Url)> links,
                                      int bodyTotal, int ldTotal, int selTotal)
    {
        var playMax = plays.Where(p => p.End > 0).Select(p => p.End).DefaultIfEmpty(0).Max();
        var eventMax = links.Where(l => l.Url.Contains("/events/", StringComparison.OrdinalIgnoreCase))
                            .Select(l => l.EpTo).DefaultIfEmpty(0).Max();
        if (playMax > 0 || eventMax > 0) return (Math.Max(playMax, eventMax), "播放入口集号");
        var linkMax = links.Select(l => l.EpTo).DefaultIfEmpty(0).Max();
        // 正文说「更新至3集」而分集链接已到第 6 集时，以更靠后的为准（正文可能只是简介里的旧值）
        if (bodyTotal > 0 || linkMax > 0) return (Math.Max(bodyTotal, linkMax), bodyTotal >= linkMax ? "正文" : "分集链接");
        if (selTotal > 1) return (selTotal, "分集入口数量");
        if (ldTotal > 0) return (ldTotal, "JSON-LD");
        if (links.Count > 1) return (links.Count, "分集链接条数");
        return (0, "");
    }

    /// <summary>
    /// 播放入口 → 集号映射。<b>57 网的关键规则</b>：一个事件的标题写着「1-2」且给了 2 个地址时，
    /// 第 i 个地址就是第 start+i 集；只给 1 个地址却覆盖 2 集时，这一个地址就是「第1-2集」。
    /// 地址多于集数（多线路）记成同一集不同线路，完整性校验仍按集号算，不重复计数。
    /// </summary>
    public static List<MappedPlay> MapPlays(SeriesDetail detail)
    {
        var list = new List<MappedPlay>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(int ep, int epTo, string url, string name, string referer)
        {
            if (ep <= 0 || epTo < ep || url.Length == 0) return;
            var key = MediaSniffer.Identity(url);
            if (key.Length > 0 && !seen.Add(key)) return;   // 按链接地址去重（同一地址被两处引用只留一条）
            list.Add(new MappedPlay(ep, epTo, url, name, referer));
        }

        foreach (var p in detail.Plays)
        {
            if (p.Start <= 0) continue;
            var referer = RefererOf(detail, p);
            var count = Math.Max(1, p.End - p.Start + 1);
            if (p.Sources.Count == 1 && count > 1)
            {
                Add(p.Start, p.End, p.Sources[0], $"{detail.Title} 第{p.Start:00}-{p.End:00}集", referer);
                continue;
            }
            for (var i = 0; i < p.Sources.Count; i++)
            {
                var ep = p.Start + Math.Min(i, count - 1);
                var suffix = i >= count ? $" 线路{i - count + 2}" : "";
                Add(ep, ep, p.Sources[i], $"{detail.Title} 第{ep:00}集{suffix}", referer);
            }
        }

        // 详情页自己就是第 1 集播放页（没有集号可解析）：把唯一/第一个播放地址记成第 1 集，
        // 后面的集交给分集链接与完整性校验。这是「详情页直接展示第一集播放链接」的站能出结果的关键。
        if (list.Count == 0 && detail.Total > 1 && detail.Plays.Count > 0)
            Add(1, 1, detail.Plays[0].Sources[0], $"{detail.Title} 第01集", detail.Url);

        return list;
    }

    /// <summary>
    /// 这一集的 Referer：57 的事件页 <c>/events/{id}/</c> 才是播放器真正所在页；
    /// 详情页 <c>/dramas/{id}/</c> 上虽然有播放地址，但 CDN 校验的是事件页。
    /// </summary>
    static string RefererOf(SeriesDetail detail, SeriesPlay play)
    {
        if (!string.IsNullOrWhiteSpace(play.EventId) && play.EventId.All(char.IsDigit) &&
            Uri.TryCreate(detail.Url, UriKind.Absolute, out var baseUri) &&
            baseUri.AbsolutePath.Contains("/dramas/", StringComparison.OrdinalIgnoreCase))
            return new Uri(baseUri, "/events/" + play.EventId + "/").ToString();
        return detail.Url;
    }

    /// <summary>
    /// 页面地址是否命中站点配置的详情路由（<c>/video/{id}/</c>、<c>/drama/{剧ID}/ep-1/</c>、
    /// <c>/media/short-dramas/{id}/episodes/1</c> …）。
    /// <para>
    /// 用来把「详情页」从「列表页」里摘出来：黄果 / 黄瓜的分集链接与详情页 URL 完全同形
    /// （都是 <c>/video/{id}/</c>），剧键互不相同，只按剧键判断会把详情页当成列表页直接拒绝分析。
    /// </para>
    /// </summary>
    public static bool RouteMatches(string? route, string? url)
    {
        if (string.IsNullOrWhiteSpace(route) || string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return false;
        try
        {
            // 占位符先替换成哨兵再转义，否则 Regex.Escape 会把花括号一起转义掉。
            // {id} 不能只当数字：柚子 / 搜索页的剧 ID 是 slug（/dramas/ipartment/），
            // 只认 \d+ 会让「命中详情路由」这条判据失效 —— 真实详情页被当成列表页，
            // 分析直接返回「请先点进详情页」（柚果实测）。
            // 末尾斜杠先去掉：档案里写 /drama/{slug}/、实测地址是 /drama/d43392（妈妈站不带尾巴），
            // 带着尾巴拼出 /[^/]+//?$ 就永远匹配不上，详情页会被判成列表页。
            var marked = Regex.Replace(route.Trim().TrimEnd('/'), @"\{[a-zA-Z_]+\}", "\u0001");
            var pattern = Regex.Escape(marked)
                               .Replace("\u0001", @"[^/]+")
                               .Replace("\\/", "/");
            return Regex.IsMatch(u.AbsolutePath, "^" + pattern + "/?$", RegexOptions.IgnoreCase);
        }
        catch { return false; }
    }

    /// <summary>
    /// 详情页只有「无 href 的分集按钮」时（2048 的 <c>&lt;button data-testid="episode-3"&gt;</c>），
    /// 按地址末段的集号合成整季地址：<c>/media/short-dramas/176/episodes/1</c> →
    /// <c>/episodes/2</c>、<c>/episodes/3</c>…（荔枝 <c>/drama/{id}/ep-1/</c> 同理）。
    /// <para>
    /// 只改末段数字，不动剧 ID —— 合成出来的地址与详情页同一个剧键，所以作用域、去重、
    /// 完整性校验全都照常工作，不需要额外特例。
    /// </para>
    /// </summary>
    public static List<(int Ep, int EpTo, string Url)> BuildEpisodeUrls(string? url, int total)
    {
        var list = new List<(int, int, string)>();
        if (total < 2 || total > 300) return list;
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var u)) return list;

        var pathMatch = EpPathTail.Match(u.AbsolutePath);
        var queryMatch = pathMatch.Success ? Match.Empty : EpQueryTail.Match(u.Query);
        if (!pathMatch.Success && !queryMatch.Success) return list;

        for (var n = 1; n <= total; n++)
        {
            string target;
            if (pathMatch.Success)
            {
                var path = u.AbsolutePath[..pathMatch.Groups[2].Index] + n
                           + u.AbsolutePath[(pathMatch.Groups[2].Index + pathMatch.Groups[2].Length)..];
                target = u.GetLeftPart(UriPartial.Authority) + path + u.Query;
            }
            else
            {
                var q = u.Query[..queryMatch.Groups[2].Index] + n
                        + u.Query[(queryMatch.Groups[2].Index + queryMatch.Groups[2].Length)..];
                target = u.GetLeftPart(UriPartial.Authority) + u.AbsolutePath + q;
            }
            if (!string.IsNullOrWhiteSpace(target)) list.Add((n, n, target));
        }
        return list;
    }

    /// <summary>地址末段的路径集号：<c>/episodes/1</c>、<c>/ep-1/</c>、<c>/episode-1</c>。</summary>
    static readonly Regex EpPathTail = new(
        @"(/(?:episodes?|episode|ep)[-_/]?)(\d{1,4})(/?)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>查询串里的集号：<c>?ep=1</c>、<c>&amp;episode=3</c>。</summary>
    static readonly Regex EpQueryTail = new(
        @"([?&](?:ep|epi|episode|e)=)(\d{1,4})(?=&|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    static int Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : 0;
}
