using System.Text;
using System.Text.Json;

namespace M3U8DL.Browser;

/// <summary>一个站点的广告处理规则。三类动作分开，因为它们的副作用完全不同（见 <see cref="SiteProfiles"/>）。</summary>
internal sealed record SiteAdRules(
    IReadOnlyList<string> Hide,
    IReadOnlyList<string> Click,
    IReadOnlyList<string> Unmask)
{
    public static readonly SiteAdRules Empty = new([], [], []);
    public int Count => Hide.Count + Click.Count + Unmask.Count;
}

/// <summary>
/// 一个站点的爬取配置：走哪条通路、分集地址怎么拼、广告怎么清、并发给多少。
/// <para>
/// 全部来自 <c>browser-extension/config/site-profiles.json</c>，用户可直接编辑，改完用
/// MCP <c>reload_profiles</c> 生效，不必重启程序。
/// </para>
/// </summary>
/// <param name="PopupAllow">
/// 允许以「新窗口」形式打开的域名后缀（线路入口站 / 中转页）。
/// 不少短剧站把真正的入口放在一个中转页上，点「线路一 / 线路二」都是 <c>target=_blank</c>
/// 跳到另一个域名；一刀切拦掉，用户点了毫无反应 —— 那是把正门当广告堵了。
/// 登记在这里的域名，用户点击时改为<b>当前页打开</b>（本程序单窗口，不该真开新窗口）。
/// </param>
internal sealed record SiteProfile(
    string Id,
    string Name,
    IReadOnlyList<string> Hosts,
    IReadOnlyList<string> PopupAllow,
    string Script,
    string Strategy,
    string DetailRoute,
    string EpisodeRoute,
    string EpisodeSelector,
    string TotalAttr,
    bool EpStart,
    SiteAdRules Ad,
    int Concurrency,
    int EpisodeTimeoutMs,
    int SettleMs,
    /// <summary>
    /// 允许「整季预取」：带浏览器 Cookie + Referer 并发拉分集页 HTML，从里面挖 m3u8。
    /// <para>
    /// 只对「详情页 HTML 里本来就带每集 hls 地址」的站有效（目前 57 短剧、橙果短剧）。
    /// 其余站点的地址由播放接口 / 播放器运行时下发，盲拉分集页只会白烧预算
    /// （黄果实测 48 页 × 7.8 万字符，一个地址都没有），所以默认关闭。
    /// 配置项：<c>"prefetch": "on"</c>。
    /// </para>
    /// </summary>
    bool Prefetch,
    /// <summary>
    /// 「分集播放页的源码里就有清单」：允许在<b>详情页</b>上用 HTTP 把每一集播放页取回来挖 m3u8，
    /// 不导航、不点播放（配置项：<c>"sourceHarvest": true</c>）。
    /// <para>
    /// 与 <see cref="Prefetch"/> 的区别是「地址写在哪个页面上」：Prefetch 找的是<b>详情/分集页 HTML</b>
    /// 里的 hls（57 短剧、橙果），本项找的是<b>播放页源码</b>里的播放配置（17RIP 的
    /// <c>var player_aaaa={…url:"…m3u8"}</c>）。后者不能靠 CDP 嗅探拿到：播放器跑在
    /// 第三方解析器 iframe 里，本页一条请求都不发，点播放等于白等。
    /// </para>
    /// </summary>
    bool SourceHarvest,
    /// <summary>
    /// 不把这一站摆进收藏夹的「脚本网站」区（配置项：<c>"catalogHidden": true</c>）。
    /// <para>
    /// 只影响<b>目录里显不显示</b>，档案本身照旧生效 —— 域名命中、去广告、Flutter 语义树这些
    /// 都还要用这条档案。所以「不想在收藏夹看到它」不等于「删掉它」：删了档案，那站就会退化成
    /// 未知站（0 个 a[href] 的 Flutter 站更是直接抓不到）。
    /// </para>
    /// </summary>
    bool CatalogHidden,
    string Note)
{
    /// <summary>日志 / MCP 里的一行摘要。</summary>
    public string Label => $"{Name}({Id}) · {Strategy} · 并发 {Concurrency} · 超时 {EpisodeTimeoutMs}ms{(Script.Length > 0 ? " · 脚本 " + Script : " · 无脚本")}";
}

/// <summary>
/// 站点配置文件（<c>site-profiles.json</c>）的读取与匹配。
/// <para>
/// 为什么要这张表：站点脚本解决「怎么抓」，但每个站的<b>等待上限、并发数、分集地址模板</b>
/// 原来全写死在同一套默认值里 —— 静态的苹果 CMS 站 10 秒够用、750KB 的 Nuxt 站 10 秒必超时；
/// 页面没有选集链接的 SPA（2048 / 黄桃的 /video/{id}/{ep}/）根本没法靠 DOM 链接补漏。
/// 有了这张表，「每站一套参数」成为数据而不是代码。
/// </para>
/// <para>
/// <b>与 <see cref="SiteScriptLibrary"/> 的边界</b>：脚本库负责「挑哪份脚本、脚本内容是什么」；
/// 本表负责「跑的时候给多少资源、地址怎么拼、广告怎么清」。两边用同一个 <c>config/</c> 目录，
/// 索引互不影响：脚本靠 <c>index.json</c> 登记，本表自带 <c>sites[]</c>。
/// </para>
/// <para>
/// 读不到文件 / JSON 坏了不会影响爬取：整体回退到 <see cref="Default"/>（并发 3、超时 20 秒），
/// 行为与改造前一致。这是刻意的降级设计 —— 配置是加速项，不是必需品。
/// </para>
/// </summary>
internal static class SiteProfiles
{
    static readonly object Gate = new();
    static List<SiteProfile> _all = [];
    static string _source = "";
    static string _sig = "";
    static bool _loaded;

    /// <summary>配置里的默认值（文件缺失时也用这一份，保证任何情况下都能跑）。</summary>
    static readonly SiteProfile DefaultValue = new(
        "default", "默认", [], [], "", "auto", "", "", "", "", false, SiteAdRules.Empty,
        3, 20000, 800, false, false, false, "未配置的站点：并发 3、单集 20 秒、静默 800ms");

    public static SiteProfile Default => DefaultValue;

    /// <summary>实际加载到的配置文件路径（日志 / MCP 用；为空表示没找到，跑默认值）。</summary>
    public static string Source
    {
        get { lock (Gate) { Load_NoLock(); return _source; } }
    }

    public static IReadOnlyList<SiteProfile> All
    {
        get { lock (Gate) { Load_NoLock(); return _all; } }
    }

    public static void Reload()
    {
        lock (Gate)
        {
            _loaded = false;
            _sig = "";
            Load_NoLock();
        }
    }

    /// <summary>配置文件的候选路径（依次）：环境变量 → config 目录 → 逐级向上找。</summary>
    public static IEnumerable<string> Candidates()
    {
        var env = Environment.GetEnvironmentVariable("M3U8DL_PROFILES");
        if (!string.IsNullOrWhiteSpace(env)) yield return env;
        foreach (var dir in SiteScriptLibrary.CandidateDirs())
            yield return Path.Combine(dir, "site-profiles.json");
    }

    static void Load_NoLock()
    {
        var path = Candidates().FirstOrDefault(File.Exists) ?? "";
        var sig = "";
        if (path.Length > 0)
        {
            try
            {
                var fi = new FileInfo(path);
                sig = fi.Length + "@" + fi.LastWriteTimeUtc.Ticks;
            }
            catch { }
        }
        if (_loaded && path == _source && sig == _sig) return;
        _source = path;
        _sig = sig;
        _loaded = true;
        _all = [];
        if (path.Length == 0) return;

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;

            var d = DefaultValue;
            if (root.TryGetProperty("defaults", out var defs) && defs.ValueKind == JsonValueKind.Object)
                // ReadProfile 返回可空：defaults 节点解析失败时回落到内置默认，避免把 null 传给下一个站点
                d = ReadProfile(defs, d, null) ?? DefaultValue;

            if (!root.TryGetProperty("sites", out var arr) || arr.ValueKind != JsonValueKind.Array) return;
            foreach (var item in arr.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var p = ReadProfile(item, d, item);
                if (p is not null && p.Id.Length > 0 && p.Hosts.Count > 0) _all.Add(p);
            }
        }
        catch { _all = []; }
    }

    /// <summary>解析一条站点（或 defaults）：缺失字段从 <paramref name="fallback"/> 继承。</summary>
    static SiteProfile? ReadProfile(JsonElement e, SiteProfile fallback, JsonElement? siteNode)
    {
        var id = Str(e, "id");
        // defaults 节点没有 id / hosts，只贡献参数；站点节点才要求 id
        if (siteNode is not null && id.Length == 0) return null;

        var hosts = new List<string>();
        if (e.TryGetProperty("hosts", out var hv) && hv.ValueKind == JsonValueKind.Array)
            foreach (var h in hv.EnumerateArray())
                if (h.ValueKind == JsonValueKind.String)
                {
                    var s = (h.GetString() ?? "").Trim().ToLowerInvariant();
                    if (s.Length > 0) hosts.Add(s);
                }

        var name = Str(e, "name");
        var script = Str(e, "script");
        var strategy = Str(e, "strategy");

        // 入口/线路域名：命中则允许用户点击后在当前页打开（见 SiteProfile.PopupAllow 注释）
        var popupAllow = StrList(e, "popupAllow");

        var detail = Str(e, "detailRoute");
        var epRoute = Str(e, "episodeRoute");
        var sel = Str(e, "episodeSelector");
        var totalAttr = Str(e, "totalAttr");
        var note = Str(e, "note");

        var ad = fallback.Ad;
        if (e.TryGetProperty("ad", out var adNode) && adNode.ValueKind == JsonValueKind.Object)
            ad = new SiteAdRules(StrList(adNode, "hide"), StrList(adNode, "click"), StrList(adNode, "unmask"));

        var crawl = e.TryGetProperty("crawl", out var c) && c.ValueKind == JsonValueKind.Object
            ? c
            : default;

        var concurrency = crawl.ValueKind == JsonValueKind.Object ? Int(crawl, "concurrency", fallback.Concurrency) : fallback.Concurrency;
        var timeout = crawl.ValueKind == JsonValueKind.Object ? Int(crawl, "episodeTimeoutMs", fallback.EpisodeTimeoutMs) : fallback.EpisodeTimeoutMs;
        var settle = crawl.ValueKind == JsonValueKind.Object ? Int(crawl, "settleMs", fallback.SettleMs) : fallback.SettleMs;
        // prefetch: "on" 才开启整季预取；"off" / 缺省一律关闭（默认关闭是刻意的，见 SiteProfile.Prefetch）
        var prefetchText = Str(e, "prefetch").Trim().ToLowerInvariant();
        var prefetch = prefetchText.Length == 0 ? fallback.Prefetch : prefetchText is "on" or "true" or "yes" or "1";
        // sourceHarvest: 默认继承 defaults（一般是关）；站点显式写 true 才启用
        var sourceHarvest = Bool(e, "sourceHarvest", fallback.SourceHarvest);
        // catalogHidden: 只是不在收藏夹的「脚本网站」区出现，档案依然参与域名命中与去广告
        var catalogHidden = Bool(e, "catalogHidden", fallback.CatalogHidden);

        return new SiteProfile(
            id.Length > 0 ? id : fallback.Id,
            name.Length > 0 ? name : (id.Length > 0 ? id : fallback.Name),
            hosts,
            popupAllow,
            script,
            strategy.Length > 0 ? strategy : fallback.Strategy,
            detail,
            epRoute,
            sel,
            totalAttr,
            Bool(e, "epStart", fallback.EpStart),
            ad,
            Math.Clamp(concurrency, 1, 8),
            Math.Clamp(timeout, 3000, 60000),
            Math.Clamp(settle, 200, 5000),
            prefetch,
            sourceHarvest,
            catalogHidden,
            note);
    }

    /// <summary>
    /// 给一个页面挑配置：域名后缀命中优先，其次站名出现在标题里，都没有返回 null（调用方回退默认值）。
    /// <para>子域自动算命中：<c>vraufytk.cc</c> 命中 <c>11.vraufytk.cc</c>。</para>
    /// </summary>
    public static SiteProfile? For(string url, string title = "")
    {
        var host = SiteScriptLibrary.HostOf(url);
        if (host.Length > 0)
        {
            SiteProfile? best = null;
            var bestLen = 0;
            foreach (var p in All)
            {
                foreach (var h in p.Hosts)
                {
                    if (!(host.Equals(h, StringComparison.OrdinalIgnoreCase) ||
                          host.EndsWith("." + h, StringComparison.OrdinalIgnoreCase))) continue;
                    // 多个候选同时命中时取更具体的那个（hosts 更长的域名）
                    if (h.Length > bestLen) { best = p; bestLen = h.Length; }
                }
            }
            if (best is not null) return best;
        }
        if (title.Length > 0)
            foreach (var p in All)
                if (p.Name.Length >= 2 && title.Contains(p.Name, StringComparison.OrdinalIgnoreCase))
                    return p;
        return null;
    }

    /// <summary>
    /// 目标地址是否是某个站点登记的「入口 / 线路」域名。
    /// <para>
    /// 这里刻意查<b>全部站点</b>而不是只查当前页命中的那个：中转入口页（如 <c>ygdj34.com</c>）
    /// 往往本身不在 <c>hosts</c> 里，若只按当前页找配置就永远找不到 popupAllow，
    /// 用户点线路依旧会被拦。线路域名每站各不相同，并集命中的误放行风险可以忽略。
    /// </para>
    /// </summary>
    public static bool PopupAllowed(string url)
    {
        var host = SiteScriptLibrary.HostOf(url);
        if (host.Length == 0) return false;
        foreach (var p in All)
            foreach (var h in p.PopupAllow)
                if (host.Equals(h, StringComparison.OrdinalIgnoreCase) ||
                    host.EndsWith("." + h, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>
    /// 按配置的分集模板拼出每一集的播放页地址。
    /// <para>
    /// 用途：页面没有 <c>a[href]</c> 选集链接时（SPA、脚本把选集藏了、列表页只渲染第一屏），
    /// 补漏原本无链接可用，直接跳过；有了模板就能按「剧集 ID + 总集数」算出全部集页地址。
    /// </para>
    /// <para>
    /// <paramref name="epStart"/>：第 1 集地址省略集号（<c>/video/34190/</c>，
    /// <c>/video/34190/2/</c> 才是第 2 集）—— 黄桃、黄果、黄瓜都是这种写法，猜错会把第 2 集当第 1 集。
    /// </para>
    /// </summary>
    public static List<(int Ep, string Url)> SynthesizeEpisodes(SiteProfile p, string pageUrl, int total)
    {
        var list = new List<(int, string)>();
        if (total <= 0 || total > 500) return list;   // 500 集以上多半是把「推荐位」数成了集数，不冒险
        var template = p.EpisodeRoute;
        if (template.Length == 0) return list;

        var origin = OriginOf(pageUrl);
        if (origin.Length == 0) return list;
        // 剧集 ID 从当前页地址里取：模板里 {id} 所在的前缀就是判断依据
        var id = IdOf(p, pageUrl);
        if (id.Length == 0) return list;

        for (var ep = 1; ep <= total; ep++)
        {
            var rel = template.Replace("{id}", id, StringComparison.Ordinal)
                              .Replace("{ep}", ep.ToString(), StringComparison.Ordinal);
            if (p.EpStart && ep == 1)
                rel = rel.Replace("/1/", "/", StringComparison.Ordinal)
                         .Replace("ep-1/", "ep-1/", StringComparison.Ordinal);   // ep-1 样式本来就带 1
            list.Add((ep, origin + rel));
        }
        return list;
    }

    /// <summary>
    /// 从当前页地址里抠出剧集 ID：取模板中 <c>{id}</c> 之前那段字面量做锚点，
    /// 在页面路径里定位它后面的一段。模板没有 <c>{id}</c> 时退化为「路径最后一个数字段」。
    /// </summary>
    static string IdOf(SiteProfile p, string pageUrl)
    {
        var path = "";
        try { path = Uri.TryCreate(pageUrl, UriKind.Absolute, out var u) ? u.AbsolutePath : ""; }
        catch { return ""; }
        if (path.Length == 0) return "";

        var t = p.EpisodeRoute;
        var idx = t.IndexOf("{id}", StringComparison.Ordinal);
        if (idx > 0)
        {
            var prefix = t[..idx];                    // 形如 "/video/"
            var at = path.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
            if (at >= 0)
            {
                var rest = path[(at + prefix.Length)..].Trim('/');
                var slash = rest.IndexOf('/');
                var seg = slash >= 0 ? rest[..slash] : rest;
                if (seg.Length > 0) return seg;
            }
        }
        // 兜底：路径里最后一个纯数字段（苹果 CMS 的 /voddetail/70842.html → 70842）
        var m = System.Text.RegularExpressions.Regex.Matches(path, @"(\d{2,12})");
        return m.Count > 0 ? m[^1].Groups[1].Value : "";
    }

    static string OriginOf(string url)
    {
        try
        {
            return Uri.TryCreate(url, UriKind.Absolute, out var u) ? $"{u.Scheme}://{u.Authority}" : "";
        }
        catch { return ""; }
    }

    // ---------------- JSON 小工具 ----------------
    static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    static int Int(JsonElement e, string name, int dflt) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : dflt;

    static bool Bool(JsonElement e, string name, bool dflt) =>
        e.TryGetProperty(name, out var v) ? v.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => dflt,
        } : dflt;

    static IReadOnlyList<string> StrList(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.Array) return [];
        var list = new List<string>();
        foreach (var it in v.EnumerateArray())
            if (it.ValueKind == JsonValueKind.String)
            {
                var s = (it.GetString() ?? "").Trim();
                if (s.Length > 0) list.Add(s);
            }
        return list;
    }
}
