using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace M3U8DL.Browser;

/// <summary>
/// 内置浏览器的「站点脚本」引擎（与浏览器插件同源）：
/// 按域名自动挑 <c>browser-extension/config/*.js</c>，注入 GM 垫片 + 脚本，点它画出来的
/// 「开始爬取」，再每 700ms 读一次它的结果面板，把行转成三段式塞进嗅探器。
/// <para>
/// 为什么值得这么做：通用 DOM 嗅探只能跟着页面一集一集点「下一集」，12 集要 30 秒以上，
/// 站点慢的时候还会误判完结；原项目那些脚本本身就跑并发 iframe + JSON-LD + 播放器接口，
/// 一页之内把整部剧的 master.m3u8 全拿到，通常几秒钟。
/// </para>
/// <para>
/// 与「一键分析」并存不冲突：两边都往同一个嗅探器里写，指纹去重保证一集只出现一条。
/// </para>
/// </summary>
internal sealed partial class BrowserSession
{
    /// <summary>当前页匹配到的脚本（未匹配为 null）。界面用它显示「脚本：柚子短剧」。</summary>
    public SiteScript? CurrentSiteScript { get; private set; }
    /// <summary>匹配理由（域名命中 / 站名命中…），MCP 调试时直接看这个。</summary>
    public string SiteMatchReason { get; private set; } = "";
    public int SiteMatchScore { get; private set; }
    /// <summary>脚本是否正在跑。</summary>
    public bool SiteScriptRunning { get; private set; }
    /// <summary>脚本自己的摘要行（「✓ 12 / ✗ 0 · 共 12 集」）。</summary>
    public string SiteScriptSummary { get; private set; } = "";
    public string SiteScriptStatus { get; private set; } = "未运行";
    /// <summary>脚本面板累计产出的行数（去重后）。</summary>
    public int SiteScriptRows { get; private set; }
    /// <summary>去广告脚本的实际来源（文件路径或「内置精简版」）。</summary>
    public string AdBlockSource => PageScripts.AdBlockSource;

    /// <summary>脚本状态变化：界面据此刷新工具条上的「脚本：xx」胶囊与状态行。</summary>
    public event Action? SiteScriptChanged;

    CancellationTokenSource? _scriptCts;
    string _scriptDocUrl = "";
    readonly HashSet<string> _scriptKeys = new(StringComparer.Ordinal);

    void RaiseSiteScript() { try { SiteScriptChanged?.Invoke(); } catch { } }

    /// <summary>脚本库被重扫（用户新加了脚本）后，按当前页重新匹配一次，不跑脚本。</summary>
    public void TryRematchSiteScript()
    {
        var url = CurrentUrl;
        try { if (_view.CoreWebView2?.Source is { Length: > 0 } s) url = s; } catch { }
        var title = "";
        try { title = _view.CoreWebView2?.DocumentTitle ?? ""; } catch { }
        var hit = SiteScriptLibrary.Match(url, title);
        CurrentSiteScript = hit.Script;
        SiteMatchReason = hit.Reason;
        SiteMatchScore = hit.Score;
        SiteScriptStatus = hit.Script is null
            ? $"未匹配（{hit.Reason}）"
            : $"匹配 {hit.Script.Site}（{hit.Reason}）";
        RaiseSiteScript();
    }

    // ============================================================
    // 去广告：document-start 注入一次，之后每页自动生效
    // ============================================================
    /// <summary>
    /// 注册去广告脚本。必须用 <c>AddScriptToExecuteOnDocumentCreatedAsync</c>：
    /// 只有它在 document-start 就位，广告容器还来不及渲染；用 NavigationCompleted 再注入
    /// 会看到页面先闪一下广告再消失。
    /// </summary>
    async Task InstallAdBlockAsync()
    {
        if (_view.CoreWebView2 is null) return;
        try
        {
            var js = PageScripts.AdBlock;
            await _view.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(js);
            // 弹窗静音：必须 document-start，否则页面的第一句 alert 已经开始阻塞
            await _view.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(PageScripts.QuietDialogs);
            // www 子域兜底：野果的播放接口写死在 www.yeguodj.com，而该主机是空路由
            // （0.0.0.0 / ::）—— 不改写就永远 0 条。必须在 document-start，赶在页面发请求之前。
            await _view.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(PageScripts.HostFix);
            // 开关以 localStorage 为准（脚本正文第一行就读它），这里把设置里的当前值同步过去：
            // 注册一次即可，之后用户在设置里改开关走 SetAdBlockAsync，不用重新注册。
            try
            {
                await _view.CoreWebView2.ExecuteScriptAsync(
                    $"try{{localStorage.setItem('{PageScripts.AdBlockFlagKey}','{(PageScripts.AdBlockEnabled ? "1" : "0")}');}}catch(e){{}}");
            }
            catch { /* about:blank 期间 localStorage 不可用，不影响后续页面 */ }
            Log.Info("去广告", $"已注册（document-start，全站生效）· {(PageScripts.AdBlockEnabled ? "开启" : "关闭")} · 来源 {PageScripts.AdBlockSource}");
        }
        catch (Exception ex)
        {
            Log.Warn("去广告", "注册失败（不影响抓链）：" + ex.Message);
        }
    }

    /// <summary>开关去广告：写 localStorage 标志（新页面生效），并对当前页立即生效 / 撤销。</summary>
    public async Task SetAdBlockAsync(bool on)
    {
        PageScripts.AdBlockEnabled = on;
        try
        {
            await ExecuteAsync(
                $"try{{localStorage.setItem('{PageScripts.AdBlockFlagKey}','{(on ? "1" : "0")}');}}catch(e){{}}");
            if (on)
            {
                // 立即给当前页补一次（不用等用户刷新）
                await ExecuteAsync(PageScripts.AdBlock);
            }
            else
            {
                await ExecuteAsync(
                    "(function(){var n=document.querySelectorAll('style[data-noad]');" +
                    "for(var i=0;i<n.length;i++)n[i].remove();return n.length;})()");
            }
            Log.Info("去广告", on ? "已开启（当前页已生效，之后每页自动生效）" : "已关闭（当前页规则已撤销）");
        }
        catch (Exception ex) { Log.Warn("去广告", "切换失败：" + ex.Message); }
    }

    /// <summary>
    /// 注册「iframe 桥」。站点脚本的 iframe 模式在主文档里插隐藏 iframe，然后<b>等 iframe 自己
    /// 把 m3u8 postMessage 上来</b>；插件里这段逻辑靠扩展给每个帧都注入 content script，
    /// 内置浏览器只给主文档注脚本的话，iframe 里永远没人说话 —— 实测表现为「12 集只抓到 3 集」。
    /// <para>
    /// <c>AddScriptToExecuteOnDocumentCreatedAsync</c> 对之后创建的<b>所有</b>文档（含 iframe）
    /// 生效，桥自己判断「在顶层就直接 return」，所以不会在主文档里重复干活。
    /// </para>
    /// </summary>
    async Task InstallFrameBridgeAsync()
    {
        if (_view.CoreWebView2 is null) return;
        try
        {
            await _view.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(PageScripts.FrameBridge);
            Log.Debug("脚本", "iframe 桥已注册（全帧，document-start）");
        }
        catch (Exception ex)
        {
            Log.Warn("脚本", "iframe 桥注册失败（站点脚本的 iframe 模式将不可用）：" + ex.Message);
        }
    }

    // ============================================================
    // 内置站点适配器（sites.js）
    // ============================================================
    /// <summary>
    /// 确保当前文档里能调到 <c>M3U8DL_SITES</c>。
    /// <para>
    /// 走「按需注入」而不是 <c>AddScriptToExecuteOnDocumentCreatedAsync</c>：后者在部分宿主环境
    /// （非交互会话 / 渲染进程受限）会连几字节的脚本都迟迟不返回，挂在那里等于让整个分析卡死。
    /// <c>ExecuteScriptAsync</c> 是本项目一直在用的路径（去广告开关就走它），更可靠。
    /// </para>
    /// <para>
    /// 同一文档只注一次：先探测 API 在不在，在就复用。37KB 的脚本只在「没有 config 脚本的站」
    /// 才会传，正常用脚本的站完全不受影响。
    /// </para>
    /// </summary>
    async Task<bool> EnsureAdaptersAsync()
    {
        // 探一下：当前文档里已经有了就直接用（导航后第一次才会走到注入分支）
        if (await ExecuteAsync("typeof M3U8DL_SITES") == "object") return true;

        var js = SiteAdapters.Script;
        if (js.Length == 0)
        {
            Log.Debug("适配器", "未找到 sites.js，内置适配器不可用（不影响脚本通路）");
            return false;
        }

        var inject = ExecuteAsync(js + "\n;typeof M3U8DL_SITES");
        // 注入给个上限：超过就放弃这一页，不能让用户看着「分析中」干等
        if (await Task.WhenAny(inject, Task.Delay(4000)) != inject)
        {
            Log.Warn("适配器", "注入超时（4 秒），本页跳过内置适配器");
            return false;
        }

        string got;
        try { got = await inject; } catch { return false; }
        if (got == "object")
        {
            // 只播报一次：这是「功能是否生效」的唯一可见信号，每页都刷会把日志淹掉
            if (!_adapterAnnounced)
            {
                _adapterAnnounced = true;
                Log.Info("适配器", $"内置适配器已就绪 · {SiteAdapters.Source}");
            }
            return true;
        }
        Log.Warn("适配器", $"注入后仍取不到 API（返回 {Short(got)}）");
        return false;
    }

    static bool _adapterAnnounced;

    /// <summary>
    /// 在页面里跑 <c>plan()</c>，拿到「共几集 / 每集地址 / 现成的流表」。
    /// <para>
    /// 用 <c>domCtx</c> 而不是 <c>htmlCtx</c>：页面已经渲染完，选集按钮、内联 JSON 都在 DOM 上，
    /// 「点了才播」那种站点的数据只有渲染后读得到；而且 DOM 就在页面里，不用把 HTML 搬来搬去。
    /// </para>
    /// </summary>
    async Task<AdapterPlan?> AnalyzeByAdapterAsync(string url)
    {
        if (url.Length == 0 || !await EnsureAdaptersAsync()) return null;
        var u = PageScripts.JsString(url);
        // JSON.stringify 一层：ExecuteScriptAsync 只回传可序列化的值，直接把对象塞回来会得到 {}
        var expr =
            "try{JSON.stringify(M3U8DL_SITES.plan(" +
            $"M3U8DL_SITES.matchAdapter({u}), M3U8DL_SITES.domCtx(document, {u})" +
            "))}catch(e){'ERR:'+e.message}";
        var json = await ExecuteAsync(expr);
        if (json.Length == 0) return null;
        if (json.StartsWith("ERR:", StringComparison.Ordinal))
        {
            Log.Debug("适配器", "页面内异常：" + Short(json));
            return null;
        }
        var plan = SiteAdapters.Parse(json);
        Log.Debug("适配器", plan is null
            ? $"解析失败：{Short(json)}"
            : $"{plan.AdapterId} · {plan.Title} · 共 {plan.Total} 集 · 现成流 {plan.ReadyStreams} 条 · ok={plan.Ok}");
        return plan;
    }

    /// <summary>
    /// 诊断用：不管当前站有没有 config 脚本，强制跑一遍内置适配器，返回可读结论。
    /// <para>
    /// 只读 —— 不往嗅探器推任务行、不改站点脚本状态，只回答「适配器在眼前这一页认不认得出来」。
    /// 这是唯一能在真机上验证 sites.js 的入口：<c>eval_dom</c> 有 20KB 上限，
    /// 而 sites.js 有 37KB，走不了那条路。
    /// </para>
    /// </summary>
    public async Task<string> ProbeAdaptersAsync()
    {
        var url = CurrentUrl;
        if (url.Length == 0 || !url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            return "当前没有打开的网页（先用 navigate 打开目标站）";
        if (!await EnsureAdaptersAsync())
            return SiteAdapters.Script.Length == 0
                ? "不可用：没找到 sites.js（应在程序目录或 browser-extension/ 下）"
                : "不可用：当前页拒绝执行脚本，注入失败（详见日志）";

        var plan = await AnalyzeByAdapterAsync(url);
        if (plan is null) return "plan() 没有返回，或回传不是合法 JSON（详见日志）";

        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"当前页 {url}");
        sb.AppendLine($"适配器 {plan.AdapterId} · 剧名「{plan.Title}」· 总集数 {plan.Total} · 当前第 {plan.CurEp} 集");
        sb.AppendLine($"识别 {(plan.Recognized ? "是" : "否")} · 集页 {plan.Episodes.Count} 条 · 现成流 {plan.ReadyStreams} 条");
        foreach (var e in plan.Episodes.Take(3))
            sb.AppendLine($"  第 {e.N} 集页 → {AnalysisLog.OneLine(e.Url, 90)}");
        foreach (var kv in plan.Streams.Take(3))
            sb.AppendLine($"  第 {kv.Key} 集流 → {AnalysisLog.OneLine(kv.Value, 90)}");
        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// 没有 config 脚本时的兜底通路。识别成功返回 true（调用方据此跳过「没有匹配脚本」的报错）。
    /// </summary>
    async Task<bool> TryAdapterFallbackAsync(string url)
    {
        var plan = await AnalyzeByAdapterAsync(url);

        // 单页应用常在 NavigationCompleted 之后才把剧集数据渲染进 DOM —— 实测黄豆站首屏
        // 广告跑完要十秒以上，紧接着分析会读到还没填数据的 <script id="ninePlayData">，
        // 于是报「未识别」。只给一次补考，别让用户看到永远是 0 集。
        if (plan is null || !plan.Recognized)
        {
            await Task.Delay(1200);
            var retry = await AnalyzeByAdapterAsync(url);
            if (retry is not null && (retry.Recognized || plan is null)) plan = retry;
        }

        if (plan is null || !plan.Recognized)
        {
            if (plan is not null)
                Log.Debug("适配器", $"未识别：{plan.AdapterId} total={plan.Total} eps={plan.Episodes.Count}");
            return false;
        }

        var added = HarvestPlan(plan);
        CurrentAdapterPlan = plan;
        // 内联流表直接变成任务行；没有内联流表的站只能报「识别到几集」，逐集交给用户/下一步
        SiteScriptStatus = added > 0
            ? $"适配器 {plan.AdapterId}：{plan.Title} 共 {plan.Total} 集，直接拿到 {added} 集"
            : $"适配器 {plan.AdapterId}：{plan.Title} 共 {plan.Total} 集（无内联流表，需逐集抓取）";
        SiteScriptSummary = $"{plan.Title} 共 {plan.Total} 集";
        Say($"适配器 {plan.AdapterId}：{plan.Title} 共 {plan.Total} 集，{added} 条流已入队");
        RaiseSiteScript();
        return true;
    }

    /// <summary>
    /// 把适配器给的「内联流表」转成嗅探器里的媒体。只处理 <c>Streams</c>（真 m3u8），
    /// <c>Episodes</c> 是集页地址，推下去只会变成一条必然失败的网页任务。
    /// </summary>
    int HarvestPlan(AdapterPlan plan)
    {
        if (plan.Streams.Count == 0) return 0;
        var epPageOf = new Dictionary<int, string>();
        foreach (var e in plan.Episodes) epPageOf[e.N] = e.Url;

        var added = 0;
        foreach (var (n, streamUrl) in plan.Streams)
        {
            var key = MediaSniffer.Identity(streamUrl);
            if (key.Length == 0 || !_scriptKeys.Add(key)) continue;
            // Referer 用「这一集自己的页面」：整部剧一次抓完时，所有任务都带当前页会让 CDN 拒掉
            var referer = epPageOf.TryGetValue(n, out var ep) ? ep : _scriptDocUrl;
            var name = $"{plan.Title} 第{n:00}集";
            var headers = new List<string>();
            if (referer.Length > 0) headers.Add("Referer: " + referer);
            _sniffer.SetPage(plan.Title, _scriptDocUrl);
            if (_sniffer.Add("script", streamUrl, headers, "站点适配器", name: name) is not null) added++;
            else _sniffer.Enrich(streamUrl, name, headers, authoritative: true);
            SiteScriptRows++;
        }
        return added;
    }

    /// <summary>当前页的适配器识别结果（没有则为 null）。界面 / MCP 调试用。</summary>
    public AdapterPlan? CurrentAdapterPlan { get; private set; }

    // ============================================================
    // 站点脚本
    // ============================================================
    /// <summary>
    /// 导航完成后调用：只做「按域名匹配脚本 + 更新胶囊」，绝不自动开始爬取。
    /// <para>
    /// 需求变更（本轮）：打开网站不再自动爬。以前页面一加载完就注入脚本并点它的「开始爬取」，
    /// 用户只是随手翻一页首页，也会在后台对整站跑一轮并发抓取 —— 站点会当作异常流量，
    /// 而用户根本没想要那些资源。现在必须是用户显式动作：点地址栏右侧的脚本胶囊，
    /// 或点「一键分析」，才会真正开始。
    /// </para>
    /// </summary>
    async Task MaybeMatchSiteScriptAsync()
    {
        try { await AutoMatchAsync(); }
        catch (Exception ex)
        {
            // 以前这里是 fire-and-forget，异常直接消失：用户看到的是「不匹配也不报错」。
            Log.Warn("脚本", "自动匹配失败：" + AnalysisLog.OneLine(ex.Message, 160));
        }
    }

    async Task AutoMatchAsync()
    {
        if (!_cdpReady || _view.CoreWebView2 is null || IsAnalyzing)
        {
            Log.Debug("脚本", $"自动匹配跳过：cdp={_cdpReady} 分析中={IsAnalyzing}");
            return;
        }
        // NavigationCompleted 触发时 Source 偶尔还是 about:blank（文档已换、地址没同步），
        // 直接判空就会整页不匹配脚本 —— 表现为「同样的网址，有时匹配有时不匹配」。
        var url = "";
        for (var i = 0; i < 4; i++)
        {
            try { url = _view.CoreWebView2?.Source ?? ""; } catch { }
            if (url.Length > 0 && !url.StartsWith("about:", StringComparison.OrdinalIgnoreCase)) break;
            if (!await DelayAsync(250, CancellationToken.None)) break;
        }
        if (url.Length == 0 || url.StartsWith("about:", StringComparison.OrdinalIgnoreCase)) url = CurrentUrl;
        if (url.Length == 0 || url.StartsWith("about:", StringComparison.OrdinalIgnoreCase)) return;
        // 上面判过 null，但中间隔了 await —— CoreWebView2 可能在等待期间被释放。
        // 用 ?. 而不是裸访问，别指望 catch 兜住（那会把真正的异常一起吞掉）。
        var title = "";
        try { title = _view.CoreWebView2?.DocumentTitle ?? ""; } catch { }
        var hit = SiteScriptLibrary.Match(url, title);
        CurrentSiteScript = hit.Script;
        // 走脚本通路时把上一页的适配器结论清掉，免得界面上同时挂着两份识别结果
        CurrentAdapterPlan = null;
        SiteMatchReason = hit.Reason;
        SiteMatchScore = hit.Score;
        if (hit.Script is null)
        {
            // 没有 config 脚本的站：试内置适配器（sites.js）。识别出来就直接填任务，
            // 认不出才回到「没有匹配的爬取脚本」。
            // 顺序不能反 —— 脚本是逐站调过的（播放器选择器、iframe 并发），比通用适配器准。
            if (await TryAdapterFallbackAsync(url)) return;
            SiteScriptStatus = "当前站点没有匹配的爬取脚本";
            RaiseSiteScript();
            return;
        }
        // 提示文案跟着界面走：脚本入口已从独立胶囊收进「一键分析 ▾」抽屉
        SiteScriptStatus = $"匹配 {hit.Script.Site}（{hit.Reason}）· 点「一键分析 ▾」→ 脚本爬取";
        RaiseSiteScript();
        // 到此为止，不注入也不点开始。真正开跑只有两个入口：
        //   ① 用户点「一键分析 ▾」→ 脚本爬取（RunSiteScriptAsync）
        //   ② 用户点「一键分析」（AnalyzeAsync）
        Log.Debug("脚本", $"{hit.Script.Site}：已匹配（{hit.Score} 分），等待用户手动运行");
    }

    /// <summary>
    /// 跑当前页的站点脚本：注入 → 点开始 → 轮询面板。
    /// <paramref name="start"/> 为 false 时只注入不点开始（调试面板布局用）。
    /// </summary>
    public async Task<bool> RunSiteScriptAsync(bool start = true, bool showPanel = false)
    {
        if (!_cdpReady || _view.CoreWebView2 is null)
        {
            SiteScriptStatus = "浏览器尚未就绪";
            RaiseSiteScript();
            return false;
        }
        var url = CurrentUrl;
        try { if (_view.CoreWebView2.Source.Length > 0) url = _view.CoreWebView2.Source; } catch { }
        var title = "";
        try { title = _view.CoreWebView2?.DocumentTitle ?? ""; } catch { }
        var hit = SiteScriptLibrary.Match(url, title);
        CurrentSiteScript = hit.Script;
        SiteMatchReason = hit.Reason;
        SiteMatchScore = hit.Score;
        if (hit.Script is null)
        {
            SiteScriptStatus = SiteScriptLibrary.All.Count == 0
                ? $"脚本目录为空：{SiteScriptLibrary.ScriptDir}"
                : $"未匹配到脚本（{hit.Reason}）· 可在 MCP 里用 site_scripts 查看全部";
            Log.Warn("脚本", SiteScriptStatus);
            RaiseSiteScript();
            return false;
        }

        // 换一次运行就换一个代际，旧轮询必须安静退出
        try { _scriptCts?.Cancel(); } catch { }
        _scriptCts?.Dispose();
        _scriptCts = new CancellationTokenSource();
        var ct = _scriptCts.Token;
        _scriptKeys.Clear();
        SiteScriptRows = 0;
        SiteScriptSummary = "";
        _scriptDocUrl = url;
        SiteScriptStatus = $"正在注入 {hit.Script.Site}…";
        SiteScriptRunning = start;
        RaiseSiteScript();
        Log.Key("脚本", $"匹配 {hit.Script.Site}（{hit.Reason}，{hit.Score} 分）· 脚本 {hit.Script.File} · v{hit.Script.Version}");

        try
        {
            // 顺序固定：脚本 id → GM 垫片 → 隐藏样式 → 站点脚本。垫片必须先进，否则脚本第一行就抛
            // GM_getValue 未定义；隐藏样式必须在脚本之前，面板一被创建就是 display:none，
            // 不存在「先闪一下再藏」——这正是原来在注入后 300ms 才隐藏留下的空档。
            await ExecuteAsync(PageScripts.ScriptId(hit.Script.Site));
            await ExecuteAsync(PageScripts.GmShim);
            await ExecuteAsync(PageScripts.HidePanelStyle);
            await ExecuteAsync(hit.Script.Code);
            await Task.Delay(300, ct);

            if (showPanel) await ExecuteAsync(PageScripts.ShowPanel);
            else await ExecuteAsync(PageScripts.HidePanel);

            if (start)
            {
                var clicked = await ExecuteAsync(PageScripts.ClickStart);
                Log.Debug("脚本", $"点击「开始爬取」：{Short(clicked)}");
                if (clicked.Contains("no-panel", StringComparison.Ordinal))
                {
                    // 面板没建出来通常是脚本头部的 @match 与当前域名不符，或页面还没到播放页
                    SiteScriptStatus = $"{hit.Script.Site}：脚本未创建面板（可能不在播放页，或域名与 @match 不符）";
                    SiteScriptRunning = false;
                    RaiseSiteScript();
                    return false;
                }
                Say($"{hit.Script.Site}：脚本开始抓取…");
                await PollSiteScriptAsync(ct);
            }
            else
            {
                SiteScriptStatus = $"{hit.Script.Site}：已注入（未开始）";
                RaiseSiteScript();
            }
            return true;
        }
        catch (OperationCanceledException)
        {
            // 被新一轮运行或停止指令打断：不能说「成功」，否则调用方会误以为脚本已经抓完，
            // 顺手跳过逐集 CDP 分析（一键分析就变成「什么都没抓就说完成」）。
            SiteScriptRunning = false;
            SiteScriptStatus = "脚本运行被中断";
            RaiseSiteScript();
            return false;
        }
        catch (Exception ex)
        {
            SiteScriptRunning = false;
            SiteScriptStatus = "脚本运行失败：" + ex.Message;
            Log.Error("脚本", SiteScriptStatus);
            RaiseSiteScript();
            return false;
        }
    }

    public void StopSiteScript()
    {
        try { _scriptCts?.Cancel(); } catch { }
        _ = ExecuteAsync(PageScripts.ClickStop);
        SiteScriptRunning = false;
        SiteScriptStatus = "已停止";
        Log.Warn("脚本", "用户停止站点脚本");
        RaiseSiteScript();
    }

    /// <summary>
    /// 轮询面板。只读一小段 JSON（不像页面探测那样搬整页 HTML），因此 700ms 一次也不占资源。
    /// 收尾条件：用户取消 / 脚本自己停了 / 面板连续 3 次不见了。
    /// </summary>
    async Task PollSiteScriptAsync(CancellationToken ct)
    {
        var gone = 0;
        var idle = 0;
        var wasRunning = false;
        var tick = 0;
        Log.Debug("脚本", "开始轮询脚本面板");
        while (!ct.IsCancellationRequested && !_disposed)
        {
            // 400ms 一轮：脚本面板现在是 display:none，读它只是一次 querySelectorAll，
            // 开销远小于一次网络往返，但用户能明显感觉到「抓一条就进表一条」。
            // 原来 700ms 一轮，整部剧看下来是「一卡一卡地跳」。
            if (!await DelayAsync(400, ct)) break;
            // 每 5 轮兜一次隐藏样式：个别站会把 <head> 整个重写（SPA 首屏替换），
            // 样式丢了面板就会显形。重复注入是幂等的（有 id 就返回 exists）。
            if (++tick % 5 == 0) await ExecuteAsync(PageScripts.HidePanelStyle);
            var json = await ExecuteAsync(PageScripts.ReadPanel);
            if (json.Length == 0) { if (++gone >= 3) break; continue; }
            if (json.Trim('"').Contains("no-panel", StringComparison.Ordinal)) { if (++gone >= 3) break; continue; }
            gone = 0;
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                SiteScriptSummary = Tidy(Str(root, "summary"));
                var status = Tidy(Str(root, "status"));
                if (status.Length > 0) SiteScriptStatus = status;
                var running = Prop(root, "running").ValueKind == JsonValueKind.True;
                if (Prop(root, "rows") is { ValueKind: JsonValueKind.Array } rows) HarvestRows(rows);
                wasRunning |= running;
                SiteScriptRunning = running;
                RaiseSiteScript();
                // 收尾判定：只要面板说「没在跑」就准备收尾，不能要求「先看到在跑」。
                // 57 的脚本一秒内就跑完了 —— 第一次读面板时 running 已经是 false，
                // 旧逻辑（必须 wasRunning 才收）会让轮询永远转下去：界面一直「正在分析」、
                // 日志停在「脚本开始抓取…」、收尾校验永远不执行。
                // 留 2 轮宽限（800ms）：刚点完「开始爬取」时脚本还没来得及把 running 置 true。
                if (!running)
                {
                    if (++idle >= 2)
                    {
                        SiteScriptStatus = SiteScriptSummary.Length > 0
                            ? SiteScriptSummary
                            : (SiteScriptRows > 0 ? $"已抓 {SiteScriptRows} 条" : "脚本已收尾");
                        Log.Key("脚本", $"脚本收尾：{SiteScriptStatus} · 新增 {SiteScriptRows} 条（累计 {_sniffer.Count} 条）");
                        break;
                    }
                }
                else idle = 0;
            }
            catch { /* 面板读到的 JSON 偶发不完整（脚本正在重绘）：下一轮再来 */ }
        }
        SiteScriptRunning = false;
        Log.Debug("脚本", $"停止轮询脚本面板（{tick} 轮 · 行 {SiteScriptRows} 条 · 媒体 {_sniffer.Count} 条）");
        if (!ct.IsCancellationRequested)
        {
            // 补漏不再自动跑：脚本抓不到的集留给用户在结果出来后点「补漏」显式处理。
            // 自动补漏会在接口型站点白等两轮超时，也会把「脚本失效」这个事实掩盖掉。
            if (_sniffer.Count == 0)
            {
                var tip = $"{CurrentSiteScript?.Site}：脚本没抓到可下载地址 · 可点「一键分析」或「补漏」手动补抓";
                SiteScriptStatus = tip;
                Log.Warn("脚本", tip);
                Say(tip);
            }
        }
        RaiseSiteScript();
    }

    /// <summary>手动补漏（MCP <c>site_topup</c> 与排障用）：返回本次新增条数。</summary>
    public Task<int> TopUpNowAsync() => TopUpEpisodesAsync(CancellationToken.None);

    // ============================================================
    // 补漏：脚本自己搞不定的集，由程序按分集链接再抓一遍
    // ============================================================
    internal static readonly System.Text.RegularExpressions.Regex EpInHref = new(
        @"episode[-_/]?(\d{1,4})(?:[/?#]|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    internal static readonly System.Text.RegularExpressions.Regex EpInName = new(
        @"第\s*(\d{1,4})\s*集", RegexOptions.Compiled);
    internal static readonly System.Text.RegularExpressions.Regex M3u8InHtml = new(
        @"(?:https?:)?//[^""'\s<>\\]+?\.m3u8[^""'\s<>\\]*", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// 脚本跑完后补齐它漏掉的集。
    /// <para>
    /// 为什么必须有这一步：脚本的兜底路径是「插隐藏 iframe 加载分集页」，而不少站对
    /// <c>&lt;iframe&gt;</c> 直接回 <c>X-Frame-Options</c> / <c>frame-ancestors</c>，
    /// 帧根本加载不出来（实测 youzidj 是 <c>net::ERR_BLOCKED_BY_RESPONSE</c>），
    /// 于是每集白等 15 秒再记一个 ✗。这里不看脚本脸色，直接按页面上的分集链接，
    /// 带上浏览器自己的 Cookie 与 Referer 各抓一次 HTML，把里面的 m3u8 挖出来。
    /// </para>
    /// </summary>
    async Task<int> TopUpEpisodesAsync(CancellationToken ct, string logTag = "脚本", bool skipRetry = false,
                                       int budgetMs = 0, bool probeFirst = false)
    {
        if (_view.CoreWebView2 is null || _disposed) return 0;

        // 每站一套参数（browser-extension/config/site-profiles.json）：并发、单集超时、分集模板。
        // 未配置的站点回退默认值（并发 3 / 20 秒），与改造前完全一致。
        var pageUrl = PageUrlForProfile();
        var profile = SiteProfiles.For(pageUrl, DocumentTitleSafe()) ?? SiteProfiles.Default;

        // 整季预取只对「详情页 HTML 里本来就带地址」的站开放（57 / 橙果）。
        // 其余站点盲拉分集页只会白烧预算，需求明确要求关掉。
        if (!profile.Prefetch)
        {
            Log.Debug(logTag, $"{profile.Name} 未开启整季预取 · 跳过（地址由接口或播放器下发）");
            return 0;
        }

        var links = await EpisodeLinksAsync();

        // 详情页识别出来的分集清单最可信（已按剧 ID 剔掉推荐位、已按集号排序、已剔 APP 专享）。
        // 橙果实测：详情页 /drama/{slug} 上探针一条「带集号」的链接都没有（选集按钮文字就是
        // 「1」「2」），只靠 DOM 探针会得到 0 条，整季预取/补漏直接放弃，白烧 100 秒逐集开浏览器。
        if (LastDetail is { Links.Count: > 1 })
        {
            var seenUrls = new HashSet<string>(links.Select(l => l.Url), StringComparer.OrdinalIgnoreCase);
            foreach (var l in LastDetail.Links.Where(l => l.Ep > 0 && !seenUrls.Contains(l.Url)))
                links.Add((l.Ep, l.Url));
            links = links.OrderBy(l => l.Ep).ToList();
        }

        // 总集数对所有站点自动识别，不再依赖 site-profiles.json 是否登记过这个站。
        var totalEpisodes = await EpisodeTotalAsync(profile);
        if (totalEpisodes > 0)
            Log.Info(logTag, $"自动识别总集数 {totalEpisodes}（当前页 {links.Count} 条分集链接）");

        // 页面只渲染第一屏 / SPA 选集被藏起来时，按总集数把缺的集页地址补出来。
        // 有站点模板用模板；没有模板就从已有链接反推 {ep} 位置，覆盖未登记的站点。
        if (totalEpisodes > 0)
        {
            var known = new HashSet<int>(links.Select(l => l.Ep));
            // 模板里的 {id} 要从「分集页地址」上取。橙果当前页是 /drama/{slug}，
            // 模板 /play/{id}/{ep} 的前缀对不上，取不到 ID 就一个地址也合不出来 ——
            // 拿已知的分集页地址当基址，ID 立刻就有了。
            var synthBase = profile.EpisodeRoute.Length > 0 && links.Count > 0
                            && !SeriesDetailReader.RouteMatches(profile.EpisodeRoute, pageUrl)
                ? links[0].Url
                : pageUrl;
            var synthesized = profile.EpisodeRoute.Length > 0
                ? SiteProfiles.SynthesizeEpisodes(profile, synthBase, totalEpisodes)
                : InferEpisodesFromLinks(links, totalEpisodes);
            var synth = synthesized.Where(x => !known.Contains(x.Ep)).ToList();
            if (synth.Count > 0)
            {
                links.AddRange(synth);
                var how = profile.EpisodeRoute.Length > 0 ? $"站点模板 {profile.EpisodeRoute}" : "已有分集链接反推";
                Log.Info(logTag, $"按{how}补出 {synth.Count} 个分集页地址（识别总集数 {totalEpisodes}）");
            }
        }
        if (links.Count == 0)
        {
            Log.Debug(logTag, "页面没找到可识别的分集链接（DOM 里没有「第N集」形态的站内链接）");
            return 0;
        }

        // APP 专享的集（橙果第 7 集起）网页端永远拿不到流：别拿预算去试，
        // 否则预取/补漏的 60~90 秒全耗在注定失败的分集页上。
        var gatedEps = LastDetail?.GatedEps;
        if (gatedEps is { Count: > 0 })
        {
            var beforeGated = links.Count;
            links = links.Where(l => !gatedEps.Contains(l.Ep)).ToList();
            if (links.Count != beforeGated)
                Log.Debug(logTag, $"跳过 {beforeGated - links.Count} 个 APP 专享的集（网页端无流）");
        }

        // 已经有的集号：统一走嗅探器的「覆盖集号」接口，不再从显示名反推。
        // 详情页解析出来的「第1-2集」一条流覆盖两集，只看名字里的第一个数字会把第 2 集当缺失、重复抓。
        var have = _sniffer.CoveredEpisodes();
        var missing = links.Where(l => !have.Contains(l.Ep)).ToList();
        if (missing.Count == 0)
        {
            Log.Debug(logTag, $"分集 {links.Count} 集都已有对应流（按名字里的集号判断），无需补抓");
            return 0;
        }
        if (missing.Count > 60) missing = missing[..60];

        var title = "";
        try { title = _view.CoreWebView2.DocumentTitle ?? ""; } catch { }
        // 剧名优先用详情识别出来的（已洗掉「在线观看 - 剧情简介…｜站名」这类尾巴）。
        // 直接拿 document.title 会得到「18岁太奶驾到回到1955在线观看 - 剧情简介、完整剧集与
        // AI魔改内容｜橙果短剧 第01集」这种又长又脏的名字，还和详情页识别出的剧名对不上，
        // 任务列表里会被拆成两部剧。
        var series = _sniffer.SeriesName.Length > 0 ? _sniffer.SeriesName : SafeTitle(title);
        var ua = _sniffer.DefaultUserAgent;

        // 探针：先花 1~2 集的代价确认「分集页 HTML 里真的有播放地址」。
        // 黄果实测：48 个分集页每页 7.8 万字符，一个 m3u8 都没有 —— 地址由
        // /api/playback/request 接口下发，只有浏览器把播放器真跑起来才发流。
        // 这种站盲跑预取 = 每集 14 秒 × 2 轮 × 并发 4，实测烧掉 300 秒返回 0 条，
        // 把一键分析整条链路堵死（界面上就是「页面一动不动、一直转圈」）。
        //
        // 采样两集而不是一集：单集偶发限流 / 空页很常见，一集判死会误杀静态站；
        // 两集都挖不到才认定「只能逐集在浏览器里播」。
        if (probeFirst && !ct.IsCancellationRequested)
        {
            // 必须排除当前文档本身：首页/详情页 HTML 里常带解析器 iframe 地址，
            // 拿它当样本会让探针误判「每集 HTML 都带地址」。
            var here = (pageUrl ?? "").TrimEnd('/');
            var samples = missing
                .Where(m => !string.Equals((m.Url ?? "").TrimEnd('/'), here, StringComparison.OrdinalIgnoreCase))
                .Take(2).ToList();
            if (samples.Count == 0) samples = missing.Take(1).ToList();

            var hit = samples[0];
            List<string> probe = [];
            var tried = new List<int>();
            foreach (var s in samples)
            {
                tried.Add(s.Ep);
                probe = await FetchEpMediaAsync(s.Url, ua, Math.Min(profile.EpisodeTimeoutMs, 9000), ct);
                if (probe.Count > 0) { hit = s; break; }
            }
            if (probe.Count == 0)
            {
                Log.Info(logTag, $"分集页 HTML 里挖不到播放地址（采样第 {string.Join("/", tried)} 集均为空页）"
                                 + " · 该站地址由接口下发，只能逐集在浏览器里播 · 跳过并行预取");
                return 0;
            }
            // 探针已经拿到地址就别浪费：直接入库，后面按剩余集继续
            foreach (var u in probe.Take(2))
            {
                var name = series.Length > 0 ? $"{series} 第{hit.Ep:00}集" : "";
                _sniffer.Add("", u, ["Referer: " + hit.Url], "脚本补漏", name: name);
            }
            missing.Remove(hit);
            Log.Debug(logTag, $"探针命中 第{hit.Ep}集（{probe.Count} 条地址）· 分集页 HTML 带地址，继续并行预取");
            if (missing.Count == 0) return 1;
        }

        // 总预算：并发抓取必须有个总时限，否则一个「地址在接口里」的站就能把整个分析拖死。
        // 到点收工，已抓到的照样保留（它们已经进嗅探表了）。
        var deadline = budgetMs > 0 ? Environment.TickCount64 + budgetMs : long.MaxValue;

        Log.Info(logTag, $"补漏开始：{missing.Count} 集（{string.Join(",", missing.Take(12).Select(m => m.Ep))}…）· 并发 {profile.Concurrency} · 单集 {profile.EpisodeTimeoutMs}ms"
                         + (budgetMs > 0 ? $" · 总预算 {budgetMs}ms" : ""));

        var added = 0;
        var failed = new List<(int Ep, string Url)>();

        // 抓一集并入库；返回 false 表示这集没拿到（留给第二轮）
        async Task<bool> FetchOneAsync(int ep, string epUrl, CancellationToken t)
        {
            var urls = await FetchEpMediaAsync(epUrl, ua, profile.EpisodeTimeoutMs, t);
            if (urls.Count == 0) return false;
            var got = false;
            foreach (var u in urls.Take(2))
            {
                t.ThrowIfCancellationRequested();
                var headers = new List<string> { "Referer: " + epUrl };
                var name = series.Length > 0 ? $"{series} 第{ep:00}集" : "";
                if (_sniffer.Add("", u, headers, "脚本补漏", name: name) is not null)
                {
                    got = true;
                    Interlocked.Increment(ref added);
                }
                else if (_sniffer.Enrich(u, name, headers, authoritative: true) is not null) got = true;
            }
            return got;
        }

        // 并发数按站点配置：静态站（苹果 CMS）给到 6 提速，SPA / 大页面站压到 2~3 避限流。
        var gate = new SemaphoreSlim(profile.Concurrency);
        var tasks = missing.Select(async link =>
        {
            // 不许设等待上限：分集页慢一点是常态，3 秒等不到槽位就丢掉任务，
            // 结果就是「补漏只补到前 3 集」，等于白跑。
            await gate.WaitAsync(ct);
            try
            {
                if (ct.IsCancellationRequested) return;
                // 超总预算就不再开工：已经发出的请求照常完成，但不再往队列里添新的
                if (Environment.TickCount64 >= deadline)
                {
                    lock (failed) failed.Add(link);
                    return;
                }
                if (!await FetchOneAsync(link.Ep, link.Url, ct))
                {
                    Log.Debug(logTag, $"补漏无结果 第{link.Ep}集（该页 HTML 里没挖到 m3u8）");
                    lock (failed) failed.Add(link);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Log.Debug(logTag, $"补漏失败 第{link.Ep}集：{AnalysisLog.OneLine(ex.Message, 100)}");
                lock (failed) failed.Add(link);
            }
            finally { gate.Release(); }
        }).ToList();
        try { await Task.WhenAll(tasks); } catch (OperationCanceledException) { }
        gate.Dispose();

        if (Environment.TickCount64 >= deadline && budgetMs > 0)
            Log.Info(logTag, $"预取总预算 {budgetMs}ms 已用尽 · 已抓到 {added} 集，剩余交「补漏」逐集补");

        // 第二轮：3 并发时容易被站点限流（表现为个别集重复 2 次都是空页），
        // 改成串行慢速再补一轮，通常能把剩下的补齐。
        List<(int Ep, string Url)> retry;
        lock (failed) retry = failed.ToList();
        if (!skipRetry && retry.Count > 0 && !ct.IsCancellationRequested)
        {
            Log.Debug(logTag, $"补漏第二轮：{retry.Count} 集（{string.Join(",", retry.Take(12).Select(m => m.Ep))}）");
            foreach (var link in retry)
            {
                if (ct.IsCancellationRequested) break;
                try
                {
                    if (!await FetchOneAsync(link.Ep, link.Url, ct))
                        Log.Warn(logTag, $"补漏仍失败 第{link.Ep}集（可在页面上点该集后重试）");
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    Log.Warn(logTag, $"补漏仍失败 第{link.Ep}集：{AnalysisLog.OneLine(ex.Message, 90)}");
                }
                if (!await DelayAsync(900, ct)) break;
            }
        }
        return added;
    }

    /// <summary>页面上的分集链接（按 ep 号去重）。只读 DOM，不点、不跳。</summary>
    async Task<List<(int Ep, string Url)>> EpisodeLinksAsync()
    {
        const string js = """
            (function(){
              var out=[],seen={};
              // 集号从「文字 + 地址」里认，比只看地址路径通用得多：
              // 第N集/话/話/期、ep12 / episode-12、?ep=12 / ?e=12 / ?ji=3
              function epOf(s){
                var m=s.match(/第\s*(\d{1,4})\s*[集话話期]/);
                if(m) return parseInt(m[1],10);
                m=s.match(/[?&](?:ep|epi|episode|e|ji|vindex|chapter)=(\d{1,4})(?:[&#]|$)/i);
                if(m) return parseInt(m[1],10);
                m=s.match(/(?:episode|ep)[-_=\/]?(\d{1,4})(?=[\/?#&=]|$)/i);
                if(m) return parseInt(m[1],10);
                return 0;
              }
              var as=document.querySelectorAll('a[href]');
              for(var i=0;i<as.length && out.length<120;i++){
                var a=as[i],h=a.href||'';
                if(!h || h.indexOf(location.hostname)<0) continue;
                var ep=epOf((a.textContent||'')+' '+h);
                if(!ep||seen[ep]) continue;
                seen[ep]=1; out.push({ep:ep,url:h.split('#')[0]});
              }
              return JSON.stringify(out);
            })()
            """;
        var raw = await ExecuteAsync(js);
        var list = new List<(int, string)>();
        if (raw.Length == 0 || raw.Trim('"').Length == 0) return list;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                var ep = Prop(e, "ep").ValueKind == JsonValueKind.Number ? Prop(e, "ep").GetInt32() : 0;
                var url = Str(e, "url");
                if (ep > 0 && url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) list.Add((ep, url));
            }
        }
        catch { }
        return list;
    }

    /// <summary>配置匹配用的页面地址：优先「脚本注入时的文档地址」，其次当前页，最后 WebView 自己的 Source。</summary>
    string PageUrlForProfile()
    {
        var u = _scriptDocUrl;
        if (u.Length == 0) u = CurrentUrl;
        if (u.Length == 0) { try { u = _view.CoreWebView2?.Source ?? ""; } catch { } }
        return u;
    }

    string DocumentTitleSafe()
    {
        try { return _view.CoreWebView2?.DocumentTitle ?? ""; } catch { return ""; }
    }

    /// <summary>
    /// 读「这部剧共几集」。所有站点都走同一套通用识别，不再依赖 site-profiles.json 是否登记：
    /// ① 本剧分集链接里的最大集号；
    /// ② 选集容器 / 分集元素的 data-total、data-count、data-episode 等属性；
    /// ③ 页面文字「更新至 N 集 / 共 N 集 / 全 N 话 / 总集数 N」；
    /// ④ 页面内嵌 JSON 的 total_episodes / episode_count 等键。
    /// </summary>
    async Task<int> EpisodeTotalAsync(SiteProfile p)
    {
        // 配置里的选择器 / 属性放最前，后面追加通用兜底，兼容未登记的站点。
        var selectors = new List<string>();
        if (p.EpisodeSelector.Length > 0) selectors.Add(p.EpisodeSelector);
        selectors.Add("[data-total],[data-count],[data-episode-count],[data-episodes],[data-total-episodes]");
        selectors.Add("[class*='episode'],[id*='episode'],[class*='playlist'],[id*='playlist'],[class*='ep-list'],[id*='ep-list']");
        var selsJs = "[" + string.Join(",", selectors.Select(PageScripts.JsString)) + "]";
        var configuredAttr = p.TotalAttr.Length > 0 ? PageScripts.JsString(p.TotalAttr) + "," : "";
        var attrsJs = "[" + configuredAttr
                    + "'data-total','data-count','data-episode-count','data-episodes','data-total-episodes','data-length','data-size']";

        var js = @"(function(){var out=0;function num(x){x=parseInt(x,10);return (x>0&&x<2000)?x:0;}"
               // 本剧根路径：数字型剧集 ID 用第一段锚点（不把推荐位算进来）；
               // 非数字型（如 /dramas/slug/season-1/episode-13/）去掉末尾集号段。
               + @"function baseOf(){var p=location.pathname||'/';"
               + @"var m=p.match(/\/(\d{2,12})(?:\/|$)/);"
               + @"if(m){var i=p.indexOf(m[0]);return p.slice(0,i+m[0].length);}"
               + @"var segs=p.split('/');"
               + @"if(segs.length>2&&/^(?:episode|ep|ji|vindex|chapter|第?\d{1,4}(?:集|话)?)/i.test(segs[segs.length-1]||''))segs.pop();"
               + @"return segs.join('/')+'/';}"
               + @"function epOf(s){var best=0,m,re=/(?:第\s*(\d{1,4})\s*[集话話期])|[?&](?:ep|epi|episode|e|ji|vindex|chapter)=(\d{1,4})(?:[&#]|$)|(?:episode|ep)[-_=\/]?(\d{1,4})(?=[\/?#&=]|$)/gi;"
               + @"while((m=re.exec(s))){var v=num(m[1]||m[2]||m[3]);if(v>best)best=v;}return best;}"
               // 1) 本剧分集链接的最大集号
               + @"try{var base=baseOf();var as=document.querySelectorAll('a[href]');"
               + @"for(var i=0;i<as.length;i++){var h=as[i].href||'';"
               + @"if(!h||h.indexOf(location.hostname)<0||h.indexOf(base)<0)continue;"
               + @"var v=epOf((as[i].textContent||'')+' '+h);if(v>out)out=v;}}catch(e){}"
               // 2) 配置优先 + 通用容器属性
               + "if(!out){try{var sels=" + selsJs + @",attrs=" + attrsJs + @";"
               + @"for(var si=0;si<sels.length&&!out;si++){var nodes=document.querySelectorAll(sels[si]);"
               + "for(var i=0;i<nodes.length&&!out;i++){for(var ai=0;ai<attrs.length;ai++){"
               + "var v=num(nodes[i].getAttribute(attrs[ai]));if(v){out=v;break;}}}}}catch(e){}}"
               // 3) 分集元素自己的数据属性
               + @"if(!out){try{var els=document.querySelectorAll('[data-episode],[data-ep],[data-index],[data-testid^=""episode-""]');"
               + @"for(var i=0;i<els.length;i++){var e=els[i];"
               + @"var v=num(e.getAttribute('data-episode'))||num(e.getAttribute('data-ep'))||num(e.getAttribute('data-index'));"
               + @"if(!v){var tid=e.getAttribute('data-testid')||'';var mm=tid.match(/(\d{1,4})/);if(mm)v=num(mm[1]);}"
               + @"if(v>out)out=v;}}catch(e){}}"
               // 4) 正文兜底：「更新至」优先，再取「共/全/总」里最大的那个，最后扫内嵌 JSON
               + @"if(!out){try{var txt=((document.body?document.body.innerText:(document.documentElement?document.documentElement.innerText:''))+' '+(document.title||''));"
               + @"var up=txt.match(/更新至\s*第?\s*(\d{1,4})\s*[集话話期]?/);"
               + @"if(up)out=num(up[1]);"
               + @"if(!out){var re=/(?:共|全|总|共有|总共)\s*第?\s*(\d{1,4})\s*[集话話期]/g,m;while((m=re.exec(txt))){var v=num(m[1]);if(v>out)out=v;}}"
               + @"if(!out){var re=/[""']?(?:total_?episodes|episode_?count|totalEpisode|num_episodes|episodes)[""']?\s*[:：]\s*[""']?(\d{1,4})/gi,m;while((m=re.exec(txt))){var v=num(m[1]);if(v>out)out=v;}}}catch(e){}}"
               + "return out;})()";
        var r = await ExecuteAsync(js);
        var total = int.TryParse(r.Trim('"'), out var n) ? n : 0;
        Log.Debug("脚本", $"总集数识别：{total}");
        return total;
    }

    /// <summary>
    /// 站点配置里没有分集模板时，从已有分集链接反推集号位置并补出 1..total 的地址。
    /// 取路径/查询里最后一个与集号相同的数字（避免把剧集 ID 当集号），支持 01 / 1 两种写法。
    /// </summary>
    static List<(int Ep, string Url)> InferEpisodesFromLinks(List<(int Ep, string Url)> links, int total)
    {
        var result = new List<(int Ep, string Url)>();
        if (total <= 0 || total > 500 || links.Count == 0) return result;
        foreach (var link in links.Where(l => l.Ep > 0).OrderByDescending(l => l.Ep))
        {
            if (!Uri.TryCreate(link.Url, UriKind.Absolute, out var uri)) continue;
            var rel = uri.AbsolutePath + uri.Query;
            var matches = Regex.Matches(rel, @"(?<!\d)0*" + link.Ep + @"(?!\d)");
            if (matches.Count == 0) continue;
            var m = matches[matches.Count - 1];   // 越靠后的数字越像集号
            var template = rel[..m.Index] + "{ep}" + rel[(m.Index + m.Length)..];
            var origin = uri.GetLeftPart(UriPartial.Authority);
            for (var ep = 1; ep <= total; ep++)
                result.Add((ep, origin + template.Replace("{ep}", ep.ToString(), StringComparison.Ordinal)));
            return result;
        }
        return result;
    }

    /// <summary>补漏用的 HTTP 客户端：复用连接，别每次 new（几百集会把本机端口耗光）。</summary>
    static readonly HttpClient TopUpHttp = new(new HttpClientHandler
    {
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All,
        AllowAutoRedirect = true,
    })
    {
        // 超时改由每个请求自己的 CTS 控：不同站点给的上限不一样（10~20 秒），
        // 写死在 HttpClient 上就只能一刀切，慢站永远超时、快站白等。
        Timeout = Timeout.InfiniteTimeSpan,
        // 响应体上限：这份 HTML / 接口 JSON 正常只有几十 KB。没有上限时，一个
        // 「看起来是网页、其实是几百 MB 的视频流」的地址会整份读进内存（超时只能限时间，限不了体积），
        // 并发一开就是几 GB。超限会抛 HttpRequestException，调用方按「本次失败」处理即可。
        MaxResponseContentBufferSize = 16 * 1024 * 1024,
    };

    /// <summary>抓一集的分集页 HTML，挖出 m3u8（优先 master）。走浏览器自己的 Cookie，等价于脚本的 GM 抓取。</summary>
    async Task<List<string>> FetchEpMediaAsync(string epUrl, string ua, int timeoutMs, CancellationToken ct)
    {
        var found = new List<string>();
        var cookie = await CookiesForAsync(_view.CoreWebView2!, epUrl);
        // 站点偶发 429 / 空页：同一集补一次通常就好了，别一失败就认输
        for (var attempt = 1; attempt <= 2 && found.Count == 0; attempt++)
        {
            if (ct.IsCancellationRequested) break;
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, epUrl);
                req.Headers.TryAddWithoutValidation("User-Agent",
                    string.IsNullOrWhiteSpace(ua) ? "Mozilla/5.0" : ua);
                req.Headers.TryAddWithoutValidation("Referer", _scriptDocUrl);
                req.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,*/*;q=0.8");
                if (cookie.Length > 0) req.Headers.TryAddWithoutValidation("Cookie", cookie);
                using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                reqCts.CancelAfter(Math.Max(2000, timeoutMs));
                using var res = await TopUpHttp.SendAsync(req, reqCts.Token);
                if (!res.IsSuccessStatusCode)
                {
                    Log.Debug("脚本", $"补漏 HTTP {(int)res.StatusCode}（第 {attempt} 次）· {AnalysisLog.OneLine(epUrl, 100)}");
                    // 429 / 503 是被限流的明确信号：等一下再试，比立刻重试更容易过
                    if ((int)res.StatusCode is 429 or 503 && attempt == 1)
                    {
                        var wait = (int)(res.Headers.RetryAfter?.Delta?.TotalMilliseconds ?? 1200);
                        if (!await DelayAsync(Math.Clamp(wait, 500, 4000), ct)) break;
                        continue;
                    }
                }
                else
                {
                    var html = await res.Content.ReadAsStringAsync(reqCts.Token);
                    Extract(html, epUrl, found);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (OperationCanceledException)
            {
                Log.Debug("脚本", $"补漏超时（{timeoutMs}ms，第 {attempt} 次）· {AnalysisLog.OneLine(epUrl, 100)}");
            }
            catch (Exception ex)
            {
                Log.Debug("脚本", $"补漏请求失败（第 {attempt} 次）：{AnalysisLog.OneLine(ex.Message, 100)}");
            }
            if (found.Count == 0 && attempt == 1 && !await DelayAsync(400, ct)) break;
        }
        // master 优先，避免把某一条子清单当整集
        found.Sort((a, b) =>
        {
            var am = a.Contains("master", StringComparison.OrdinalIgnoreCase) ? 0 : 1;
            var bm = b.Contains("master", StringComparison.OrdinalIgnoreCase) ? 0 : 1;
            return am.CompareTo(bm);
        });
        return found;
    }

    internal static void Extract(string html, string epUrl, List<string> found)
    {
        // 分集页的地址常被 JSON 转义两层：`https:\/\/…`，或者 Nuxt/Vue 的 `https:\u002F\u002F…`
        // （橙果实测：HTML 里就是 `\u002F` 形态，不还原的话并行预取一集都挖不到，
        // 整站只能退回「逐集开浏览器播」，13 集烧 130 秒）。
        var text = html.Replace("\\/", "/")
                       .Replace("\\u002F", "/", StringComparison.OrdinalIgnoreCase)
                       .Replace("\\u003A", ":", StringComparison.OrdinalIgnoreCase)
                       .Replace("&amp;", "&");
        foreach (Match m in M3u8InHtml.Matches(text))
        {
            var u = m.Value.StartsWith("//", StringComparison.Ordinal) ? "https:" + m.Value : m.Value;
            // 外壳（jx.xxx/m3u8/?url=<真清单>）在这里解成真清单：它自己也是「含 .m3u8」的地址，
            // 原样入库等于留一条下载必败的死链（17RIP 实测：播放器 iframe 就是这种壳）。
            u = PlayerUrl.Normalize(u);
            if (u.Length == 0) continue;
            if (!found.Contains(u, StringComparer.Ordinal)) found.Add(u);
        }
        // 有的页面把地址拆成 data-video / data-version 两个属性，靠 JS 现拼，HTML 里没有字面 m3u8
        if (found.Count == 0)
        {
            var vid = Attr(html, "data-video");
            var ver = Attr(html, "data-version");
            if (vid.Length > 0 && ver.Length > 0 && Uri.TryCreate(epUrl, UriKind.Absolute, out var origin))
                found.Add($"{origin.Scheme}://{origin.Authority}/media/{vid}/{ver}/master.m3u8");
        }
    }

    static string Attr(string html, string name)
    {
        var m = Regex.Match(html, name + "\\s*=\\s*[\"']([^\"']{6,80})[\"']", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value : "";
    }

    /// <summary>把面板行转成嗅探器里的媒体：名字用脚本写的，请求头补 Referer（+UA 由嗅探器补）。</summary>
    void HarvestRows(JsonElement rows)
    {
        var added = 0;
        foreach (var r in rows.EnumerateArray())
        {
            var url = Str(r, "url");
            if (url.Length == 0) continue;
            var key = MediaSniffer.Identity(url);
            if (key.Length == 0 || !_scriptKeys.Add(key)) continue;
            var name = Str(r, "name");
            var referer = Str(r, "referer");
            var headers = new List<string>();
            if (referer.Length > 0) headers.Add("Referer: " + referer);
            // 页面上下文跟着这一集走：脚本行自带该集播放页地址，别再让全局的启动页地址
            // 去推断后续 CDP 抓到的流属于哪一集（那会把整季都推成第 1 集）。
            _sniffer.SetPage(SafeTitle(name), referer.Length > 0 ? referer : _scriptDocUrl);
            var media = _sniffer.Add("script", url, headers, "站点脚本", name: name);
            if (media is not null) added++;
            else _sniffer.Enrich(url, name, headers, authoritative: true);   // 抓包先到、名字是 hash：用脚本名字覆盖
            SiteScriptRows++;
        }
        if (added > 0)
        {
            RaiseSiteScript();
            Say($"{CurrentSiteScript?.Site}：脚本已抓到 {_sniffer.Count} 条");
        }
    }

    static string SafeTitle(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        var i = name.IndexOf("第", StringComparison.Ordinal);
        return i > 0 ? name[..i].Trim() : name.Trim();
    }

    /// <summary>面板里的状态是 HTML 排版出来的，带着换行与缩进；贴到一行胶囊里要压平。</summary>
    static string Tidy(string s)
        => System.Text.RegularExpressions.Regex.Replace(s ?? "", @"\s+", " ").Trim();

    // ============================================================
    // 小工具
    // ============================================================
    /// <summary>执行一段脚本（走 WebView2 自己的 ExecuteScriptAsync，自动处理转义与大小）。</summary>
    /// <summary>
    /// 在页面里执行一段脚本并取回结果。<b>必须带超时</b>：WebView2 的
    /// <c>ExecuteScriptAsync</c> 在页面正在换文档（导航中/重载中）或渲染进程卡住时
    /// 会一直不返回 —— 实测会卡住整个「一键分析」，日志停在「脚本开始抓取…」不动，
    /// 既不报错也不推进。超时后按空结果处理，调用方的轮询逻辑自然会继续。
    /// </summary>
    async Task<string> ExecuteAsync(string js, int timeoutMs = 8000)
    {
        var cwv = _view.CoreWebView2;
        if (cwv is null || js.Length == 0) return "";
        try
        {
            var task = cwv.ExecuteScriptAsync(js);
            if (await Task.WhenAny(task, Task.Delay(timeoutMs)) != task)
            {
                Log.Debug("脚本", $"页面脚本 {timeoutMs}ms 未返回，本次按空结果继续");
                _ = task.ContinueWith(t => { _ = t.Exception; }, TaskScheduler.Default);
                return "";
            }
            var r = await task;
            // ExecuteScriptAsync 返回 JSON 字面量："hidden" / null / 12
            if (r.Length >= 2 && r[0] == '"') return JsonSerializer.Deserialize<string>(r) ?? "";
            return r;
        }
        catch (Exception ex)
        {
            Log.Debug("脚本", "执行失败：" + AnalysisLog.OneLine(ex.Message, 120));
            return "";
        }
    }

    static async Task<bool> DelayAsync(int ms, CancellationToken ct)
    {
        try { await Task.Delay(ms, ct); return true; }
        catch (OperationCanceledException) { return false; }
    }

    static string Short(string s) => AnalysisLog.OneLine(s ?? "", 60);
}
