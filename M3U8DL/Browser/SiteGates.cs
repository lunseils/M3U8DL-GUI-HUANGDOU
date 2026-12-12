using System.Text.Json;

namespace M3U8DL.Browser;

/// <summary>
/// 广告 / 年龄门 / 弹窗处理。
/// <para>
/// 需求：调试不能依赖「以前那个能打开的网址」，要从站点主页开始走，先处理年龄页、跳转页、
/// 弹窗，再模拟人手点进详情页。这些遮挡物如果不处理，播放器根本不会初始化 ——
/// CDP 一个流都看不到，用户看到的是「分析完成 0 条」。
/// </para>
/// <para>
/// 三类动作分开做，副作用不同：<br/>
/// ① <b>点</b>：年龄门「我已满 18 岁 / 进入」、广告「关闭」。必须真点，很多站靠点击回调解锁滚动；<br/>
/// ② <b>藏</b>：广告位与年龄门容器（<c>display:none</c>）。不删节点 —— Vue/React 组件被删会崩；<br/>
/// ③ <b>解锁</b>：去掉 <c>overflow:hidden</c> 与 <c>modal-open</c>，否则页面点不动、也滚不动。
/// </para>
/// <para>
/// 全部幂等：每页都可以调，重复调用不会多点（点击计数上限 8 次）。
/// </para>
/// </summary>
internal static class SiteGates
{
    /// <summary>
    /// 点击选择器：年龄门按钮 + 站点配置里的关闭按钮。顺序有意义 —— 先解锁年龄门，再关广告弹窗。
    /// </summary>
    static readonly string[] GateButtons =
    [
        "#age-gate-enter", "#age-gate .age-enter", "#age-gate button", "#age-gate .age-continue",
        ".age-gate .age-continue", ".age-gate__btn", ".age-enter", ".age-continue",
        "[data-age-enter]", "[data-age-verified]", ".hg-age-modal__btn--enter", ".hg-age-modal__btn",
        // 香蕉 xjdj01.com 的门有两个同 class 按钮：--leave（指向 google.com 的「未满18周岁，离开」）
        // 和 --enter（提交 /_age/confirm）。写成 .mh-age__btn 会把「离开」也点掉，
        // 实测后果是浏览会话被整站踢到 google.com.hk，分析自然 0 条。只认 --enter。
        ".mh-age__btn--enter", ".mh-age__actions button[type=submit]",
        "#youzi-browser-age-confirmation .age-continue", "dialog.age-gate .age-continue",
        "#age-verified", "#btn-adult",
    ];

    /// <summary>年龄门永远藏掉（它只是一层声明，不承载播放器）。</summary>
    static readonly string[] GateContainers =
    [
        "#age-gate", "[id*='age-gate']", "[id*='ageGate']", "[class*='age-gate']", "[class*='age-modal']",
        "[class*='age-verify']", "[class*='age-popup']", "[class*='age-confirm']", ".mh-age__overlay",
        // 香蕉 xjdj01.com 的门容器。只写精确类名 —— 一旦写成 [class*='mh-age'] 就会命中
        // 站点自己的 <html class="mh-age-ok">，把整页显示属性打掉，白屏。
        "#mh-age", ".mh-age", ".mh-age-wrap", ".mh-age__dialog",
    ];

    /// <summary>
    /// 生成页面内执行的脚本。<paramref name="click"/> / <paramref name="hide"/> 来自站点配置
    /// （<c>site-profiles.json</c> 的 <c>ad.click</c> / <c>ad.hide</c>），与内置规则合并。
    /// </summary>
    public static string Script(SiteProfile? profile)
    {
        var click = GateButtons
            .Concat(profile?.Ad.Click ?? [])
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var hide = GateContainers
            .Concat(profile?.Ad.Hide ?? [])
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return Template
            .Replace("__CLICK__", JsonSerializer.Serialize(click))
            .Replace("__HIDE__", JsonSerializer.Serialize(hide));
    }

    const string Template = """
        (function(){
          var out={clicked:0,hidden:0,ages:0,skipped:0};
          var CLICK=__CLICK__, HIDE=__HIDE__;
          function norm(s){return String(s==null?'':s).replace(/\s+/g,' ').trim();}
          function vis(el){try{return !!(el.getClientRects().length||el.offsetParent);}catch(e){return true;}}
          function sameHost(u){ try{ if(!u) return true; var x=new URL(u,location.href); return x.host===location.host; }catch(e){ return true; } }
          // 绝不点站外链接：年龄门里那个「未满 18 周岁，离开」就是一个指向 google.com 的 <a>，
          // 和「进入」共用 .mh-age__btn 这个 class（香蕉 xjdj01.com 实测：点了它整个会话被踢到
          // google.com.hk，后续所有导航都在站外，分析永远 0 条）。选择器再精确也要留这道闸。
          function fire(el){
            if(!el)return false;
            try{
              if(el.tagName==='A' && !sameHost(el.getAttribute('href'))){ out.skipped++; return false; }
            }catch(e){}
            try{ el.click(); out.clicked++; return true;}catch(e){ return false; }
          }

          // ① 年龄门按钮：显式选择器优先（站点配置里的关闭按钮也走这一组）
          for(var i=0;i<CLICK.length && out.clicked<8;i++){
            var nodes=null; try{ nodes=document.querySelectorAll(CLICK[i]); }catch(e){ continue; }
            for(var k=0;k<nodes.length && k<3 && out.clicked<8;k++){
              if(vis(nodes[k])) fire(nodes[k]);
            }
          }

          // ② 年龄门里的「进入 / 已满18」按钮：按文本找，只找门内的，绝不点页面上的「播放」
          var gate=document.querySelector('#age-gate,[id*="age-gate"],[class*="age-gate"],[class*="age-modal"],[class*="age-verify"]');
          if(gate){
            var re=/^(我已满\s*18|已满\s*18|年满\s*18|我成年|已成年|进入网站|进入|继续访问|继续浏览|同意并继续|同意|确认|知道了|是)$/i;
            var els=gate.querySelectorAll('button,a,[role="button"],span,div');
            for(var j=0;j<els.length && j<80 && out.clicked<8;j++){
              var t=norm(els[j].textContent);
              if(t.length>0 && t.length<=10 && re.test(t) && vis(els[j])){ if(fire(els[j])) out.ages++; }
            }
            try{ gate.style.display='none'; out.hidden++; }catch(e){}
          }

          // ③ 年龄标记：站点通常读 localStorage 决定是否再弹（等价于用户点过「进入」）
          try{
            ['age_verified','ageVerified','age-ok','age_ok','is_adult','adult','nsfw_ok','ageConfirmed'].forEach(function(k){
              try{ localStorage.setItem(k,'1'); }catch(e){}
            });
          }catch(e){}

          // ③' 服务端年龄门：靠 cookie 放行的站，把门藏掉不够 ——
          // 香蕉 xjdj01.com 的 <head> 内联脚本会读 document.cookie 决定 html 加 mh-age-ok 还是
          // mh-agegate，后者锁滚动、遮罩拦点击。它的放行方式是表单 POST /_age/confirm。
          // 这里直接替用户提交一次（等价于是本人点「我已年满 18 周岁」），拿到 cookie 再 reload。
          try{
            var af=null, AS=['form[action*="_age"]','form[data-action*="ageConfirm"]','form[data-action*="age"]'];
            for(var i4=0;i4<AS.length && !af;i4++){ try{ af=document.querySelector(AS[i4]); }catch(e){} }
            var ageOk=/(?:^|;\s*)(?:age_ok|mh_age_ok)=1/.test(document.cookie);
            if(af && !ageOk && !out.ages && sessionStorage.getItem('nm-age-posted')!=='1'){
              sessionStorage.setItem('nm-age-posted','1');
              var body=[];
              for(var i5=0;i5<af.elements.length;i5++){
                var f5=af.elements[i5];
                if(f5 && f5.name) body.push(encodeURIComponent(f5.name)+'='+encodeURIComponent(f5.value||''));
              }
              try{
                fetch(af.getAttribute('action')||location.pathname,{
                  method:'POST', credentials:'include', redirect:'follow',
                  headers:{'Content-Type':'application/x-www-form-urlencoded'},
                  body:body.join('&')
                }).then(function(){
                  if(!/(?:^|;\s*)(?:age_ok|mh_age_ok)=1/.test(document.cookie)){
                    try{ document.cookie='age_ok=1; path=/; max-age=31536000'; }catch(e){}
                  }
                  try{ location.reload(); }catch(e){}
                }).catch(function(){
                  try{ document.cookie='age_ok=1; path=/; max-age=31536000'; }catch(e){}
                  try{ location.reload(); }catch(e){}
                });
              }catch(e){}
            }
          }catch(e){}

          // ④ 藏广告位与年龄门容器（样式表，不删节点）
          try{
            if(!document.getElementById('nm-gate-style')){
              var css=HIDE.filter(Boolean).join(',');
              if(css){
                var st=document.createElement('style'); st.id='nm-gate-style'; st.setAttribute('data-noad','1');
                st.textContent=css+'{display:none!important;visibility:hidden!important;pointer-events:none!important}';
                (document.head||document.documentElement).appendChild(st);
                out.hidden++;
              }
            }
          }catch(e){}

          // ⑤ 解锁滚动：遮罩层常给 html/body 加 overflow:hidden，关掉弹窗后没人还原
          try{
            document.documentElement.style.overflow='';
            if(document.body){ document.body.style.overflow=''; document.body.style.position=''; }
            document.documentElement.classList.remove('modal-open','no-scroll','overflow-hidden','age-locked');
            if(document.body) document.body.classList.remove('modal-open','no-scroll','overflow-hidden','age-locked');
          }catch(e){}
          return JSON.stringify(out);
        })()
        """;

    /// <summary>
    /// 跳转页 / 公告页识别：返回要跳去的绝对地址（没有则空串）。
    /// <para>
    /// 短剧站换域名时，旧域名常留一个「本站已更换域名，请访问 xxx」的小页面。它不是剧集页，
    /// 直接分析只会得到 0 条。识别信号按可信度：canonical 跨域 &gt; meta refresh &gt;
    /// 正文里的「永久/最新域名」+ URL &gt; 极小页面里的唯一外链。
    /// </para>
    /// </summary>
    public const string AnnouncementJs = """
        (function(){
          function abs(u){try{return new URL(u,location.href).href;}catch(e){return '';}}
          function textLen(){try{return (document.body?document.body.innerText:'').length;}catch(e){return 0;}}
          // 「跳转页」≠「正文页」：真正的换域名公告页只有几行字。
          // 实测 57 网的正片页 canonical 会指向它的镜像域（57chigua.co ↔ 57duanju.net），
          // 不加这层判断就会把正片页当公告页，在镜像之间来回弹、每次都清掉刚抓的结果。
          function isStub(){
            try{
              if(textLen()>400) return false;
              if(document.querySelectorAll('[data-play],[data-hls-src],video,article').length>0) return false;
              return true;
            }catch(e){ return true; }
          }
          // 「正文提到永久域名」的判定要比 isStub 宽一点，但不能宽到「正片页也算」：
          // 黄果实测详情页页脚就写着「永久地址 https://mk1uw.iddprxiou.cc」，
          // 旧规则会把它当换域名公告页，直接跳到新域名首页 —— 剧集页被打回首页，白清一场。
          function looksLikeAnnouncement(){
            try{
              // 入口/中转页的共同点：链接极少（一个「新域名」按钮 + 几个导航）。
              // 详情页哪怕是年龄门挡住、播放器还没起，也照样挂着几十个分集/推荐链接 ——
              // 野果实测：详情页被年龄门遮着（无 video、正文 <1200 字），旧规则把页脚「入口」
              // 链接当成了换域名公告，直接把用户从剧集页丢到 ygdj34.com 的入口页，白跑一轮。
              if(document.querySelectorAll('a[href]').length>=8) return false;
              if(document.querySelector('h1,h2,[class*=episode],[class*=detail]')) return false;
              if(textLen()<=120) return true;
              if(textLen()<=1200 && document.querySelectorAll('[data-play],[data-hls-src],video').length===0) return true;
              return isStub();
            }catch(e){ return isStub(); }
          }
          var target='';
          try{
            var canon=document.querySelector('link[rel="canonical"]');
            if(canon){
              var h=abs(canon.getAttribute('href')||'');
              if(h){ var u=new URL(h); if(u.hostname && u.hostname!==location.hostname && isStub()) target=h; }
            }
          }catch(e){}
          if(!target){
            try{
              var m=document.querySelector('meta[http-equiv="refresh"]');
              if(m){
                var c=m.getAttribute('content')||'';
                var mm=c.match(/url\s*=\s*['"]?([^'";]+)/i);
                if(mm){ var h2=abs(mm[1]); if(h2) target=h2; }
              }
            }catch(e){}
          }
          if(!target){
            try{
              var txt=(document.body?document.body.innerText:'').slice(0,1500);
              if(looksLikeAnnouncement() &&
                 /永久(?:地址|域名)|最新(?:地址|域名)|备用(?:地址|域名)|域名(?:已)?(?:更换|更新|变更)|请(?:访问|收藏|记住)新?(?:地址|域名)/.test(txt)){
                var u2=txt.match(/https?:\/\/[a-z0-9.\-]+(?::\d+)?(?:\/[^\s"'<>]*)?/i);
                if(u2) target=u2[0];
              }
            }catch(e){}
          }
          if(!target){
            try{
              var html=document.documentElement?document.documentElement.outerHTML:'';
              if(html.length>0 && html.length<7000){
                var ext=[];
                var as=document.querySelectorAll('a[href^="http"]');
                for(var i=0;i<as.length&&i<6;i++){
                  var u3=abs(as[i].getAttribute('href')||'');
                  if(!u3) continue;
                  try{ if(new URL(u3).hostname!==location.hostname) ext.push(u3); }catch(e){}
                }
                if(ext.length===1) target=ext[0];
              }
            }catch(e){}
          }
          return target||'';
        })()
        """;
}
