using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace M3U8DL.Browser;

/// <summary>内置浏览器抓到的一条候选流。直接可转成程序现有的三段式任务行。</summary>
internal sealed class SniffedMedia
{
    public string RequestId { get; init; } = "";
    /// <summary>
    /// 清单地址。<b>可写</b>：接口型站点的地址带时效 token（妈妈 <c>/api/hls/vod.m3u8?t=…</c>），
    /// 同一集重跑会换一个新 token —— 指纹相同，必须把旧地址换掉，否则下载用的是过期签名。
    /// </summary>
    public string Url { get; set; } = "";
    /// <summary>发起这条请求的页面地址（CDP 的 documentURL）。剧集归属与集号推断都以它为准。</summary>
    public string PageUrl { get; init; } = "";
    /// <summary>可写：脚本/接口后到但名字更准（「剧名 第03集」）时要把先到的 hash 名覆盖掉。</summary>
    public string Name { get; set; } = "";
    public string Source { get; init; } = "";
    public bool IsMaster { get; init; }
    public DateTime SeenAt { get; init; } = DateTime.Now;

    /// <summary>
    /// 集号（0 = 没认出来）。<b>完整性校验只看这个字段</b>，不再从显示名反推：
    /// 显示名可能是「剧名 第01-02集」「剧名 第03集 线路2」，用正则反推既慢又容易错。
    /// </summary>
    public int EpisodeNo { get; set; }

    /// <summary>覆盖到的最后一集（单集流与 <see cref="EpisodeNo"/> 相同）。一个文件覆盖 1-2 集时用得上。</summary>
    public int EpisodeTo { get; set; }

    /// <summary>
    /// 集号是不是「接口 / 站点脚本按集点对点给出的」（<see cref="EpisodeApis"/> 通道）。
    /// <para>
    /// 这类集号不参与 <see cref="RelabelByReferer"/> 的归一：2048 实测，整季 7 条地址由一次
    /// 详情接口按 episodeNo 一一对好入库（覆盖 7 集），收尾时却因为 7 条的 Referer 都是
    /// 「详情页（第 1 集）」而被统一改写成第 1 集 —— 摘要从 7/7 崩成 1/7。
    /// Referer 只能证明「在哪个页面发起的请求」，证明不了「这段流是哪一集」；
    /// 接口给的是后者，更可信。
    /// </para>
    /// </summary>
    public bool EpisodeAuthoritative { get; set; }

    /// <summary>这条流覆盖了几集（单集 = 1）。</summary>
    public int EpisodeCount => EpisodeTo > EpisodeNo && EpisodeNo > 0 ? EpisodeTo - EpisodeNo + 1 : (EpisodeNo > 0 ? 1 : 0);

    /// <summary>
    /// 请求头。必须是「可原地替换」的普通属性：结果列表的每一行 Tag 都指向同一个对象，
    /// 后续 CDP <c>requestWillBeSentExtraInfo</c> 补到 Cookie 时要能让行里也看到，
    /// 否则用户点「接管下载」拿到的仍是最初那份没有 Cookie 的头 → 每集 403。
    /// 替换整个 List 引用而不是原地 Add，读侧永远看到一份完整的列表。
    /// </summary>
    public List<string> Headers { get; set; } = [];

    public bool HasCookie => Headers.Any(h => h.StartsWith("Cookie:", StringComparison.OrdinalIgnoreCase));

    /// <summary>合并更完整的请求头（同名覆盖，Cookie 按名合并），不替换对象身份。</summary>
    public void MergeHeaders(IEnumerable<string> extra)
    {
        var lines = Headers.Concat(extra ?? []).Where(h => !string.IsNullOrWhiteSpace(h)).ToArray();
        if (lines.Length == 0) return;
        Headers = RequestText.Headers(string.Join("\n", lines));
    }

    /// <summary>
    /// 用浏览器 Cookie 罐里的最新 Cookie 覆盖同名项。
    /// 罐里的值一定比抓包时的更晚，且能覆盖同名多域的 Cookie，所以以它为准。
    /// </summary>
    public void MergeCookie(string cookie)
    {
        if (string.IsNullOrWhiteSpace(cookie)) return;
        var others = Headers.Where(h => !h.StartsWith("Cookie:", StringComparison.OrdinalIgnoreCase)).ToList();
        var olds = Headers.Where(h => h.StartsWith("Cookie:", StringComparison.OrdinalIgnoreCase));
        // 交给 RequestText 合并：同名 cookie 以最后写入的一条为准（这里最后一条就是罐里的）
        var merged = RequestText.Headers(string.Join("\n", olds.Concat(["Cookie: " + cookie])));
        Headers = [.. others, .. merged];
    }

    /// <summary>三段式：name#url#请求头（头之间用字面量 \n 连接，与 TaskLines.ToLine 一致）。</summary>
    public string TaskLine()
    {
        var name = string.IsNullOrWhiteSpace(Name)
            ? "video"
            : Name.Replace('#', '_').Replace('\r', ' ').Replace('\n', ' ').Trim();
        var url = Url.Replace("\r", "").Replace("\n", "").Trim();
        var req = string.Join("\\n", Headers
            .Where(h => !string.IsNullOrWhiteSpace(h))
            .Select(h => h.Replace('\r', ' ').Replace('\n', ' ').Trim())
            .Where(h => h.Length > 0));
        return $"{name}#{url}#{req}";
    }
}

/// <summary>
/// 纯 CDP 嗅探的收口层：识别 m3u8/mpd、按 TaskLines.UrlKey 判重、
/// 并按页面标题 + URL 推断「剧名 第NN集」。
/// 不依赖任何浏览器扩展或油猴脚本。
/// <para>
/// 需求变更（2026-12-11）：<b>不再做「通用文本扫描」</b>（原 <c>ScanText</c>）。
/// 那种做法是把响应体 / 页面 HTML 里的地址用正则全挖一遍，副作用是推荐位、
/// 别的剧、裸 CDN 地址都会被当成本剧的流收进来，结果表里一半是死链。
/// 现在只认两条来源：CDP 真实网络请求、以及站点播放接口（Adapter / 预取）显式给出的地址。
/// </para>
/// </summary>
internal sealed class MediaSniffer
{
    // 集号分三级推断（原来单条宽松正则会把 m3u8 地址里的视频 ID 当成集号，
    // 出现「第655集」这种错名）。顺序：页面地址 > 标题「第N集」> 媒体地址自带的集参数。
    static readonly Regex PathEpisode = new(
        @"/(?:episode|episodes|ep)[-_/]?(\d{1,4})(?=[/?#]|$)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// 「剧 ID + 末段集号」形态：<c>/play/{剧ID}/{集}</c>（橙果 <c>/play/18-1955-9f8f/1</c>）、
    /// <c>/watch/{ID}/{集}</c>、<c>/detail/{ID}/{集}</c>。
    /// <para>
    /// 橙果实测：整部剧 13 集全部抓到了，但集号一个都没认出来（<c>covered []</c>，
    /// 结果表全是「剧名 <hash>」），完整性校验按「0/13」去补漏。
    /// 原因是原来只认 <c>/ep-N/</c>、<c>/episodes/N</c>、<c>/play/{id}-1-{ep}.html</c> 这几种，
    /// <c>/play/{slug}/{ep}</c>（路由里根本没有 ep 字样，末段就是集号）一个都不命中。
    /// </para>
    /// <para>
    /// 必须要求「剧 ID 段非空」：<c>/play/12</c> 这种单段地址是「第 12 部剧」，
    /// 不是第 12 集，不能认。
    /// </para>
    /// <para>
    /// <c>video</c> 必须在名单里：黄桃（aihuangdou / mcdkghtu.cc）的分集就是
    /// <c>/video/{剧ID}/{集}/</c>，第 1 集省略集号 —— 缺了这条规则整部 3 集的剧
    /// 一条集号都认不出（实测 6 条流、覆盖 0/3，补漏也补不上，因为补漏同样按 URL 取集号）。
    /// </para>
    /// </summary>
    static readonly Regex SlugPlayEpisode = new(
        @"/(?:play|watch|view|detail|video|series)/[^/?#]+/(\d{1,4})(?=[/?#]|$)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// <c>/{路由}/{剧ID}-{线路}-{集}/</c> 形态（AI不用钱实测：详情 <c>/detail/3690/</c>、
    /// 分集 <c>/play/3690-1-4/</c> 与 <c>/play/3690-1-1/</c>，线路号恒为 1）。
    /// <para>
    /// 以前整条末段既不是纯数字、也没有 ep 字样：集号一个都认不出，剧键也每集都不同 ——
    /// 翻到第 2 集就判「换剧」收手，一部 8 集的剧只抓到 1 集（实测 1/8）。
    /// </para>
    /// </summary>
    static readonly Regex LineEpisode = new(
        @"/(?:play|watch|view|video|vodplay)/[^/?#]*?-\d{1,3}-(\d{1,4})(?:\.html?)?/?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static readonly Regex TitleEpisode = new(
        @"第\s*(\d{1,4})\s*[集话話期]",
        RegexOptions.Compiled);

    static readonly Regex QueryEpisode = new(
        @"[?&](?:episode|episodes|ep|epis|vindex)[=_\-](\d{1,4})(?=&|#|$)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// 英文集号：<c>E01</c> / <c>EP01</c> / <c>S01E03</c> / <c>xxx-e03.html</c>。
    /// 只作为最后一级兜底 —— 前面几级（页面地址、标题「第N集」、地址参数）可信度高得多。
    /// <para>
    /// 边界必须收紧到「路径分隔符 / 季集号」这一级，否则会从十六进制 ID 里咬出假集号：
    /// 黄果详情页 <c>/video/10586/</c> 本身没有集号，兜底逻辑就去媒体地址里找，
    /// <c>...a9e8d9f...</c> 里的 <c>e8</c> 被当成第 8 集，7 集的剧只抓到「第08集」，
    /// 真正的第 1 集反而被算成缺失（实测复现）。
    /// 所以：① 前面只能是 <c>/ _ . -</c> 或 <c>S01</c> 这样的季号；② 后面必须是非字母数字，
    /// 免得 <c>-e93cbba5</c> 这种同样被当成第 93 集。
    /// </para>
    /// </summary>
    static readonly Regex LatinEpisode = new(
        @"(?:^|[/_.\-]|s\d{1,2})e(?:p)?[-_]?(\d{1,4})(?![0-9a-z])",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>「第N季」必须先从标题里抹掉，否则季号会被当成集号（第2季 → 第2集）。</summary>
    static readonly Regex SeasonNoise = new(@"第\s*\d+\s*季", RegexOptions.Compiled);

    /// <summary>剧名末尾的集号尾巴（「XXX 第03集」「XXX 第3话」），拼名字前要去掉。</summary>
    static readonly Regex EpisodeTail = new(@"第\s*\d+\s*[集话話期].*$", RegexOptions.Compiled);

    /// <summary>文件名非法字符（剧名会直接当输出文件名用）。</summary>
    static readonly Regex InvalidFileChars = new(@"[\\/:*?""<>|]", RegexOptions.Compiled);

    // 超过这个数的「集号」基本是视频 ID / 时长 / 播放量，宁可不写集号也不写错
    const int MaxSaneEpisode = 500;

    /// <summary>
    /// 浏览器侧自己的流指纹：不能直接用 TaskLines.UrlKey —— 那是给「插件推送」用的，
    /// 它把 playid / sid 等当易变参数丢掉，可很多短剧站恰恰只靠 playid 区分集数，
    /// 结果自动推进时第 2 集起全被判重丢弃（只抓到 1 集）。
    /// 这里反过来：只丢纯签名 / 时效参数，凡像集号的查询参数一律保留。
    /// </summary>
    static readonly HashSet<string> BrowserVolatileParams = new(StringComparer.OrdinalIgnoreCase)
    {
        "token", "tk", "auth", "authorization", "auth_key", "authkey", "sign", "sig", "signature",
        "expire", "expires", "exp", "e", "t", "ts", "time", "timestamp", "nonce", "rand", "random",
        "r", "k", "key", "secret", "hash", "h", "vkey", "wssecret", "wstime", "txsecret", "txtime",
        "st", "sk", "cdn", "domain", "client_id", "callback", "cb", "_",
    };

    /// <summary>规范化查询串：丢掉签名 / 时效参数，其余排序，保证参数顺序不同也算同一个。</summary>
    static string StableQuery(Uri u)
    {
        var keep = new List<string>();
        var query = u.Query.Length > 1 ? u.Query[1..] : "";
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var i = pair.IndexOf('=');
            var name = Uri.UnescapeDataString(i < 0 ? pair : pair[..i]);
            if (BrowserVolatileParams.Contains(name)) continue;
            keep.Add(pair);
        }
        keep.Sort(StringComparer.Ordinal);
        return keep.Count > 0 ? "?" + string.Join("&", keep) : "";
    }

    /// <summary>浏览器专用流指纹：保留集标识参数，只丢签名 / 时效参数。</summary>
    internal static string BrowserKey(string? url)
    {
        var s = (url ?? "").Trim();
        if (s.Length == 0) return s;
        if (!Uri.TryCreate(s, UriKind.Absolute, out var u)) return s;
        if (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) return s;
        return u.Host.ToLowerInvariant() + u.AbsolutePath + StableQuery(u);
    }

    /// <summary>
    /// 文件名是「内容 ID」而不是通用名（<c>index.m3u8</c> / <c>playlist.m3u8</c>）。
    /// 这是判断「同一份视频被多个 CDN 域名分发」的依据。
    /// </summary>
    static readonly System.Text.RegularExpressions.Regex ContentIdName = new(
        @"^[0-9a-zA-Z_-]{16,}$", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// 媒体身份（判重真正该用的指纹）。
    /// <para>
    /// 与 <see cref="BrowserKey"/> 的唯一差别：当文件名是一长串内容 ID 时，<b>忽略域名</b>。
    /// 短剧站的播放器会对同一个视频并发试多个 CDN（<c>op.a.cn</c> / <c>op.b.cn</c> / …），
    /// 它们的 path 与内容 ID 完全一致 —— 带域名的指纹会把同一集记成 4 条，
    /// 用户看到的就是「6 集跑出 24 条，还全是第 1 集」。
    /// </para>
    /// <para>
    /// 反过来，<c>index.m3u8</c> 这种通用文件名<b>仍然带域名</b>：不同站/不同频道的
    /// 同名文件本来就不是同一份内容，不能合并。
    /// </para>
    /// </summary>
    internal static string Identity(string? url)
    {
        var s = (url ?? "").Trim();
        if (s.Length == 0) return s;
        if (!Uri.TryCreate(s, UriKind.Absolute, out var u)) return s;
        if (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) return s;
        var stem = Path.GetFileNameWithoutExtension(u.AbsolutePath);
        if (!ContentIdName.IsMatch(stem))
            return u.Host.ToLowerInvariant() + u.AbsolutePath + StableQuery(u);
        // 前缀 cid: 只为可读性：不带域名的 key 以 "/" 开头，本来也不会和带域名的撞
        return "cid:" + u.AbsolutePath + StableQuery(u);
    }

    readonly object _gate = new();
    readonly Dictionary<string, SniffedMedia> _items = new(StringComparer.Ordinal);
    string _pageTitle = "";
    string _pageUrl = "";
    /// <summary>
    /// <see cref="DeriveName"/> 的剧名缓存：整页几十条候选流共用同一个页面标题，
    /// 每次命中都重跑一遍正则纯属浪费（一个页面上百条 m3u8 就是上百次）。
    /// 标题变了自动失效，不需要外部通知。
    /// </summary>
    string _seriesCacheFor = "\u0000";
    string _seriesCache = "";

    /// <summary>
    /// 浏览器 UA。DOM 扫描挖出来的地址不带任何请求头，落到任务行里就是
    /// <c>名字#地址#</c> 这种「第三段是空的」三段式 —— 下载端拿它必然被风控拦。
    /// 用浏览器自己的 UA 兜底，保证每条推送都是完整的三段式。
    /// </summary>
    public string DefaultUserAgent { get; set; } = "";

    // ---------------------------------------------------------------- 剧集作用域
    //
    // 「结果列表只显示当前正在爬的剧」不能靠界面层过滤：界面拿到的已经是混合队列，
    // 数百行的重排与闪烁都发生在 UI 线程上。根因在写入端 —— 同一个分析会话里，
    // 上一部剧的流、推荐位的预取、别的标签页的请求都会进来。
    // 所以在 Add 这一层就用「剧键」拦掉：分析期间只收同剧的流。

    string _scopeKey = "";
    readonly HashSet<string> _scopeAliases = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _scopeIds = new(StringComparer.Ordinal);
    int _outOfScope;

    /// <summary>当前剧键（已抹掉集号）。空串表示不限制（普通浏览模式）。</summary>
    public string ScopeKey { get { lock (_gate) return _scopeKey; } }

    /// <summary>作用域别名（57 详情页 → /events/ 分集发布页）。只读快照，调试面板直接看。</summary>
    public IReadOnlyList<string> ScopeAliases { get { lock (_gate) return _scopeAliases.ToList(); } }

    /// <summary>
    /// 本轮分析「我们自己导航过去的页面」白名单（完整地址，去锚点、去尾斜杠）。
    /// <para>
    /// 为什么需要它：不少站每集是<b>独立的数字 ID</b>，不是「剧ID + 集号」——
    /// 黄果 <c>/video/{集ID}/</c>、野果 <c>/drama/video/{集ID}/</c>、黄瓜 <c>/video/{集ID}/</c>。
    /// 这些地址抹掉末段就变成另一部剧，剧键推导<b>无从下手</b>：详情页键与第 2 集键一定不同。
    /// 只按剧键判断作用域，第 2 集起每一页的流都会被当成「别的剧」挡掉，
    /// 结果就是「一直显示正在分析、列表只有第 1 集」。
    /// </para>
    /// <para>
    /// 这里记的是「分集清单里挑出来、确实由我们跳过去的」地址，所以仍然精确：
    /// 页面底部的推荐位 / 广告位链接不在清单里，它们的流照旧被挡。
    /// </para>
    /// </summary>
    public IReadOnlyList<string> ScopePages { get { lock (_gate) return _scopePages.ToList(); } }

    readonly HashSet<string> _scopePages = new(StringComparer.OrdinalIgnoreCase);
    const int MaxScopePages = 800;

    /// <summary>登记一个「本轮会导航过去」的分集页地址（幂等，数量封顶防内存膨胀）。</summary>
    public void AddScopePage(string? url)
    {
        var n = PageUrlKey(url);
        if (n.Length == 0) return;
        lock (_gate)
        {
            if (_scopePages.Count >= MaxScopePages) return;
            _scopePages.Add(n);
        }
    }

    /// <summary>这个页面地址是否在本轮导航白名单里。</summary>
    public bool InScopePage(string? url)
    {
        var n = PageUrlKey(url);
        if (n.Length == 0) return false;
        lock (_gate) return _scopePages.Contains(n);
    }

    /// <summary>页面地址归一：去掉锚点与查询串里的跟踪参数，统一小写，去掉尾斜杠。</summary>
    internal static string PageUrlKey(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return "";
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var u)) return "";
        if (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) return "";
        var path = u.AbsolutePath.TrimEnd('/');
        var query = u.Query;
        if (query.Length > 1)
        {
            // 只保留可能承载集号的参数，其余（utm_*、spm、from…）一律忽略
            var keep = new List<string>();
            foreach (var kv in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var name = kv.Split('=')[0].ToLowerInvariant();
                if (name is "ep" or "epi" or "episode" or "e" or "ji" or "vindex" or "chapter" or "index" or "id" or "vid")
                    keep.Add(kv.ToLowerInvariant());
            }
            query = keep.Count > 0 ? "?" + string.Join("&", keep) : "";
        }
        else query = "";
        return (u.Host + path + query).ToLowerInvariant();
    }

    /// <summary>被剧集作用域挡掉的流数量。排障时看它就知道「是不是filter 误伤」。</summary>
    public int OutOfScope { get { return Volatile.Read(ref _outOfScope); } }

    /// <summary>
    /// 设定本轮分析的剧。传空串解除限制。
    /// <para><paramref name="dropForeign"/> 为 true 时顺带清掉不属于该剧的旧条目 ——
    /// 换剧那一瞬间要的就是这个；同一部剧重跑时必须为 false，否则「没抓全不清空」形同虚设。</para>
    /// <para><paramref name="aliases"/>：同一部剧但 URL 不同源的页面（57 的 /dramas/{剧ID}/ 与
    /// /events/{事件ID}/）。传它们的剧键，否则事件页上抓到的流会被判成「别的剧」全部丢掉。</para>
    /// </summary>
    public void SetSeries(string key, string name, int total, bool dropForeign, IEnumerable<string>? aliases = null)
    {
        var cleared = false;
        lock (_gate)
        {
            _scopeKey = (key ?? "").Trim();
            _scopeAliases.Clear();
            if (aliases is not null)
                foreach (var a in aliases)
                {
                    var t = (a ?? "").Trim();
                    if (t.Length > 0 && !t.Equals(_scopeKey, StringComparison.OrdinalIgnoreCase)) _scopeAliases.Add(t);
                }
            if (!string.IsNullOrWhiteSpace(name)) _seriesName = name.Trim();
            if (total > 0) _declaredTotal = total;
            // 换剧：旧条目一条都不留。界面靠 Cleared 事件清表，数据与视图必须同步清，
            // 否则「字典空了、行还在」会把上一部剧的名字留在新剧下面。
            if (dropForeign)
            {
                _scopePages.Clear();
                if (_items.Count > 0)
                {
                    _items.Clear();
                    cleared = true;
                }
            }
        }
        if (cleared) Cleared?.Invoke();
    }
    /// <summary>清除作用域（普通浏览 / 停止分析后）。</summary>
    public void ClearScope()
    {
        lock (_gate)
        {
            _scopeKey = "";
            _scopeAliases.Clear();
            _scopePages.Clear();
            _seriesName = "";
            _declaredTotal = 0;
        }
    }

    string _seriesName = "";
    int _declaredTotal;

    /// <summary>本轮声明的总集数（0 = 未知）。用于结果表与收尾校验。</summary>
    public int DeclaredTotal { get { lock (_gate) return _declaredTotal; } }

    /// <summary>显式剧名（来自详情页识别）。为空时退回页面标题推断。</summary>
    public string SeriesName { get { lock (_gate) return _seriesName; } }

    /// <summary>
    /// 分析途中改剧名，并把已经入库的条目按新剧名重写显示名。
    /// <para>
    /// 场景：2048 的 <c>&lt;title&gt;</c> 会被站点在 SPA 路由切换时改写成站名
    /// （实测同一部剧两次分析，一次「2048原创 -小姨和妈妈一起欺负我 第1集 - AI短剧」，
    /// 一次只剩「2048 AI短剧」），而接口返回的「小姨和妈妈一起欺负我：第1集」是稳定的。
    /// 接口是在详情识别<b>之后</b>才被调的，所以必须能在事后改。
    /// </para>
    /// <para>
    /// 只重写「以旧剧名开头」的那些行：别处（脚本 / 手动）给的名字保持原样。
    /// </para>
    /// </summary>
    public int Retitle(string? series)
    {
        var nm = CleanSeries(series);
        if (nm.Length == 0) return 0;
        var changed = new List<SniffedMedia>();
        lock (_gate)
        {
            var old = _seriesName;
            // 新名和旧名互相包含就不动：接口常给出「剧名：第1集」，清洗后可能只差一个后缀，
            // 反复来回改会把已经写好的文件名换掉（下载队列里就是另一部剧了）
            if (nm == old) return 0;
            if (old.Length > 0 && (old.Contains(nm) || nm.Contains(old))) return 0;
            _seriesName = nm;
            foreach (var it in _items.Values)
            {
                if (it.EpisodeNo <= 0) continue;
                var want = $"{nm} 第{it.EpisodeNo:00}集";
                if (it.Name == want) continue;
                if (old.Length > 0 && !it.Name.StartsWith(old, StringComparison.Ordinal)) continue;
                it.Name = want;
                changed.Add(it);
            }
        }
        foreach (var it in changed) Updated?.Invoke(it);
        return changed.Count;
    }

    bool InScopeLocked(string url, string pageUrl)
    {
        if (_scopeKey.Length == 0) return true;
        // ① 我们自己导航过去的分集页：不论剧键长什么样都算本剧
        //    （黄果 /video/{集ID}/、野果 /drama/video/{集ID}/ 这类站没有可推导的剧键）
        var pageKey = PageUrlKey(pageUrl);
        if (pageKey.Length > 0 && _scopePages.Contains(pageKey)) return true;
        var k = SeriesKeyOf(pageUrl);
        if (k.Length == 0) k = SeriesKeyOf(url);
        // 判不出来就放行：宁可多收一条，也不能把真流挡在门外
        if (k.Length == 0) return true;
        if (string.Equals(k, _scopeKey, StringComparison.OrdinalIgnoreCase)) return true;
        return _scopeAliases.Contains(k);
    }

    /// <summary>
    /// 这个页面地址是否属于当前剧（作用域键或别名命中）。
    /// <para>
    /// 导航事件靠它判断「换剧」。57 的 <c>/dramas/{剧ID}/</c> 与 <c>/events/{事件ID}/</c>
    /// 是同一部剧的两个入口：只按 URL 比剧键，脚本翻到事件页时会被误判成换剧，
    /// 进而清空刚抓满的结果列表 —— 正是「没抓完就清空」的另一条路径。
    /// </para>
    /// </summary>
    public bool InScopeKey(string pageUrl)
    {
        lock (_gate)
        {
            if (_scopeKey.Length == 0) return false;
            // 导航白名单优先：每集独立 ID 的站（黄果 /video/{id}/）只有这一条能拦住「误判换剧」
            var pk = PageUrlKey(pageUrl);
            if (pk.Length > 0 && _scopePages.Contains(pk)) return true;
            var k = SeriesKeyOf(pageUrl);
            if (k.Length == 0) return false;
            return string.Equals(k, _scopeKey, StringComparison.OrdinalIgnoreCase) || _scopeAliases.Contains(k);
        }
    }

    /// <summary>
    /// 这条流是否属于当前剧。界面加行前用它兜底 —— 作用域在写入端已经拦过一次，
    /// 这里再拦一次是为了「分析中途换了作用域」这种极端时序。
    /// </summary>
    public bool IsInScope(SniffedMedia m)
    {
        lock (_gate) return InScopeLocked(m.Url, m.PageUrl);
    }

    /// <summary>
    /// 剧键：把地址末尾的「集号段」抹掉，只留下「这部剧」的部分。
    /// <para>
    /// 覆盖已适配站点的全部形态：<c>/video/117/ep-2/</c>、<c>/drama/video/4668/ep-1/</c>、
    /// <c>/dramas/2005/</c>、<c>/events/15703/</c>、<c>/media/short-dramas/{id}/episodes/3</c>、
    /// <c>/play/{id}/{ep}</c>、<c>/vodplay/{id}-1-{ep}.html</c>。
    /// </para>
    /// <para>
    /// 注意 <c>/events/15703/</c> 这类「单集发布页」：它自己就是一部剧的全部内容，
    /// 键必须保留 <c>events/15703</c>，不能把 15703 当集号抹掉。
    /// </para>
    /// </summary>
    public static string SeriesKeyOf(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return "";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return "";
        var p = u.AbsolutePath;

        p = Regex.Replace(p, @"/(?:episodes?|eps?)[-_/]?\d+/?$", "/", RegexOptions.IgnoreCase);
        p = Regex.Replace(p, @"/(?:ep-?\d+|episode-?\d+)/?$", "/", RegexOptions.IgnoreCase);
        // 分季站（柚子 /dramas/ipartment/season-1/episode-3/）：抹掉 episode-3 之后还剩
        // /season-1，与详情页 /dramas/ipartment/ 不同键 —— 同剧分集链接会被「别剧」整批剔掉，
        // 详情页于是被当成列表页（柚果实测：56 条分集链接全被剔除）。
        p = Regex.Replace(p, @"/season-\d+/?$", "/", RegexOptions.IgnoreCase);
        p = Regex.Replace(p, @"-\d{1,4}-\d{1,4}\.html?$", "", RegexOptions.IgnoreCase);
        // /play/{剧ID}-{线路}-{集}/：整条末段抹成 /play/{剧ID}/，这样每一集都是同一个剧键，
        // 换剧检测才不会把第 2 集当另一部剧（AI不用钱实测：不抹的话 8 集的剧只抓到 1 集）。
        var lineSeg = Regex.Match(p, @"^/(?<route>[^/]+)/(?<id>\d{1,8})-\d{1,3}-\d{1,4}/?$");
        if (lineSeg.Success && DetailRoutes.Contains(lineSeg.Groups["route"].Value))
            p = "/" + lineSeg.Groups["route"].Value + "/" + lineSeg.Groups["id"].Value + "/";
        // 苹果CMS 的 .html 后缀要先摘掉，否则 /voddetail/70913.html 归一成 "@70913.html"、
        // /vodplay/70913-1-1.html 归一成 "@70913"，同一部剧的两个键对不上（17RIP 实测剔光 28 条）。
        var htmlSeg = Regex.Match(p, @"^/(?<route>[^/]+)/(?<id>[^/]+?)\.html?/?$", RegexOptions.IgnoreCase);
        if (htmlSeg.Success) p = "/" + htmlSeg.Groups["route"].Value + "/" + htmlSeg.Groups["id"].Value + "/";
        p = StripTrailingEpisodeSegment(p);

        // 详情页 / 播放页共用同一个剧 ID 时是同一部剧。香蕉短剧（xjdj01）实测：
        // 详情 /detail/6591/ 上唯一的播放入口是 /video/6591/，两条路由不同键 →
        // 这条播放链接被当「别的剧」剔掉、结果表 0 条，作用域还把本剧的流全挡在门外
        // （outOfScope 一路涨、覆盖永远 0）。归一成 /@6591 之后两条路由同键。
        // 只认这五个「详情/播放」路由：57 的 /dramas/2005/ 与 /events/15703/ 是两部
        // 独立入口、靠 ScopeAliases 连起来，不能被这里改掉。
        var rt = Regex.Match(p, @"^/(?<route>[^/]+)/(?<id>[^/]+)/?$", RegexOptions.IgnoreCase);
        if (rt.Success)
        {
            var id = rt.Groups["id"].Value;
            if (DetailRoutes.Contains(rt.Groups["route"].Value) && id.Length >= 2
                && !RouteWords.Contains(id) && !EpisodeSeg.IsMatch(id))
                p = "/@" + id;
        }

        return (u.Host + p).TrimEnd('/').ToLowerInvariant();
    }

    /// <summary>「详情 / 播放」路由词：与同一 ID 的其它路由指向同一部剧。</summary>
    /// <remarks>
    /// 黄桃（aihuangdou）与香蕉同形：详情 <c>/drama/{id}/</c>、播放 <c>/video/{id}/</c>，
    /// 两条路由不同键时播放链接会被当「别的剧」剔掉。单数 <c>drama</c> 归一，
    /// 复数 <c>dramas</c> 不动 —— 57 的 <c>/dramas/{剧ID}/</c> 与 <c>/events/{事件ID}/</c>
    /// 是两个独立入口，靠 ScopeAliases 连起来，不能被归一改掉。
    /// </remarks>
    static readonly HashSet<string> DetailRoutes = new(StringComparer.OrdinalIgnoreCase)
    {
        "detail", "details", "video", "play", "watch", "view", "drama",
        // 苹果CMS 站（17RIP）：详情 /voddetail/{id}.html、播放 /vodplay/{id}-{线路}-{集}.html
        "voddetail", "vodplay",
    };

    /// <summary>路由词：出现在地址里但不可能是剧 ID。</summary>
    static readonly HashSet<string> RouteWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "drama", "dramas", "play", "plays", "video", "videos", "detail", "details", "media",
        "short-dramas", "short-drama", "vodplay", "voddetail", "vodshow", "vodtype", "vodsearch",
        "events", "event", "watch", "view", "episode", "episodes", "ep", "eps", "season",
        "series", "show", "index", "list", "tag", "search", "page", "html", "htm", "m3u8",
        "player", "home", "category", "categories", "rank", "user", "login", "api",
    };

    /// <summary>「ep-3 / episode-3 / season-1 / e03」这类段一定是集号/季号，不是剧 ID。</summary>
    static readonly Regex EpisodeSeg = new(
        @"^(?:ep|eps|episode|episodes|season|s|e|part|vol|p)[-_]?\d{1,4}$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// 剧 ID 令牌：从地址里挑出「这部剧的身份」，忽略路由词与集号段。
    /// <para>
    /// 用途：同一页上挂着别的剧的推荐位（橙果实测：<c>18岁太奶驾到回到1955</c> 的详情页
    /// 底部有一张 <c>/play/3-1000-9466/8</c> 的推荐卡，被读成「第 9466 集」，
    /// 整部 13 集的剧声明成 9466 集、补漏刷了几百集）。
    /// </para>
    /// <para>
    /// 剧键（<see cref="SeriesKeyOf"/>）区分不了它们 —— 橙果详情页是 <c>/drama/{slug}</c>、
    /// 分集是 <c>/play/{slug}/{ep}</c>，路由不同键必然不同，只能靠「slug 相同」这条更强的信号。
    /// </para>
    /// <para>
    /// 只在「恰好一个候选段」时才返回，多于一个就放弃（宁可不判，也不能误判把整季剔光）。
    /// </para>
    /// </summary>
    public static string DramaToken(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return "";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return "";
        string? found = null;
        var count = 0;
        var segs = u.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < segs.Length; i++)
        {
            var raw = segs[i];
            var seg = raw;
            var dot = seg.LastIndexOf('.');
            if (dot > 0) seg = seg[..dot];                      // 70842.html → 70842
            if (seg.Length < 2) continue;
            if (!seg.Any(char.IsLetterOrDigit)) continue;
            if (!seg.Any(char.IsDigit)) continue;               // 没有数字的段（ipartment）不当 ID
            var low = seg.ToLowerInvariant();
            if (RouteWords.Contains(low)) continue;
            if (EpisodeSeg.IsMatch(low)) continue;
            // {剧ID}-{线路}-{集}（17RIP /vodplay/70913-1-1.html、AI不用钱 /play/3690-1-4/）：
            // 令牌取剧 ID，否则详情页的 70913 与播放页的 70913-1-1 对不上，
            // 唯一的「正片」入口会被当「别的剧」剔掉（实测保留 0 条）。
            var dash = Regex.Match(low, @"^(\d{1,10})-\d{1,3}-\d{1,4}$");
            if (dash.Success) low = dash.Groups[1].Value;
            // 纯 1~4 位数字默认是集号（/video/4668/2/ 的末段）。例外：紧跟「详情/播放」
            // 路由词的那一段是剧 ID —— 香蕉 /detail/6591/、/video/6591/ 的 ID 只有 4 位，
            // 以前被当集号排除，于是「同剧 ID」这条最强信号在整站失效。
            if (low.All(char.IsDigit) && low.Length <= 4)
            {
                var prev = i > 0 ? segs[i - 1] : "";
                var pdot = prev.LastIndexOf('.');
                if (pdot > 0) prev = prev[..pdot];
                if (!DetailRoutes.Contains(prev)) continue;
            }
            found = low;
            count++;
        }
        return count == 1 ? found! : "";
    }

    /// <summary>
    /// 末尾的纯数字段是「集号」还是「剧集 ID」？以前一律当集号抹掉，于是
    /// <c>/dramas/2005/</c>（57 的详情页）被抹成 <c>/dramas/</c> —— 全站所有剧共用一个剧键，
    /// 换剧检测失效，结果表里混着上一部剧。
    /// <para>规则：只有<b>前一段本身也是数字</b>（<c>/video/4668/2/</c>、<c>/play/117/3</c>）时
    /// 才把末段当集号；前一段是词（<c>/dramas/2005/</c>、<c>/events/15703/</c>、<c>/voddetail/70842.html</c>）
    /// 时末段是剧集 ID，必须保留。</para>
    /// <para>
    /// 例外：<c>/play/{剧ID}/{集}</c> 这种「词 + ID + 集号」三段式（橙果
    /// <c>/play/18-1955-9f8f/1</c>，剧 ID 是 slug 不是数字），末段确实是集号 ——
    /// 不抹掉的话每一集都是独立剧键，「换剧检测」会把同剧第 2 集起判成另一部剧，
    /// 结果表被清空。
    /// </para>
    /// </summary>
    static string StripTrailingEpisodeSegment(string path)
    {
        var m = Regex.Match(path, @"/(\d{1,4})(?:\.html?)?/?$", RegexOptions.IgnoreCase);
        if (!m.Success) return path;
        var before = path[..m.Index];
        var lastSlash = before.LastIndexOf('/');
        var prev = lastSlash >= 0 ? before[(lastSlash + 1)..] : before;
        if (prev.Length == 0 || !prev.All(char.IsDigit))
        {
            // 「词 + slug + 集号」：/play/18-1955-9f8f/1、/watch/abc123/4
            if (IsSlugPlayPath(path)) return before + "/";
            return path;   // 前一段不是数字 → 这是 ID
        }
        return before + "/";
    }

    /// <summary><c>/play/{slug}/{集}</c> 形态（剧 ID 段非纯数字、也非空）。</summary>
    static bool IsSlugPlayPath(string path)
    {
        var m = Regex.Match(path, @"^/(?<route>[^/]+)/(?<id>[^/]+)/(?<ep>\d{1,4})(?:\.html?)?/?$",
                            RegexOptions.IgnoreCase);
        if (!m.Success) return false;
        if (m.Groups["id"].Value.All(char.IsDigit)) return false;   // 数字 ID 走上面那条更早的分支
        return m.Groups["route"].Value.ToLowerInvariant()
            is "play" or "watch" or "view" or "detail" or "episode" or "video";
    }

    public event Action<SniffedMedia>? Added;

    /// <summary>同一集的请求头被补全（通常是 Cookie 到了）。行对象是同一个，界面只需刷新提示。</summary>
    public event Action<SniffedMedia>? Updated;

    public int Count { get { lock (_gate) return _items.Count; } }

    public void SetPage(string title, string url)
    {
        lock (_gate)
        {
            _pageTitle = (title ?? "").Trim();
            _pageUrl = (url ?? "").Trim();
        }
    }

    /// <summary>当前页面标题（可能为空）。调用方在标题暂时取不到时用它避免把好值覆盖成空。</summary>
    public string PageTitle { get { lock (_gate) return _pageTitle; } }

    /// <summary>当前页面地址（可能为空）。</summary>
    public string PageUrl { get { lock (_gate) return _pageUrl; } }

    public static bool LooksLikeMedia(string? url, string mime = "")
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return false;
        if (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) return false;
        var path = u.AbsolutePath;
        if (path.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".mpd", StringComparison.OrdinalIgnoreCase)) return true;
        // 解码代理形态：真实扩展名藏在查询参数里
        // （2048 的 /api/resource-pool/m3u8/decode/by/path?path=jpd%2F…%2Fx.m3u8）。
        // 只看 path 会把这类合法地址整批判死 —— 实测整季 7 条一条都入不了库，
        // 界面上只剩「接口分集」那两条裸 CDN 地址（而那两条直连 403）。
        if (u.Query.Length > 2)
        {
            var q = Uri.UnescapeDataString(u.Query);
            if (q.Contains(".m3u8", StringComparison.OrdinalIgnoreCase) ||
                q.Contains(".mpd", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return mime.Contains("mpegurl", StringComparison.OrdinalIgnoreCase) ||
               mime.Contains("dash+xml", StringComparison.OrdinalIgnoreCase) ||
               mime.Contains("application/mpd", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 「像内容判别符」的查询参数名 / 纯数字值：出现任意一个，地址就能分出是哪一集。
    /// </summary>
    static readonly Regex ContentParamName = new(
        @"(^|[_-])(id|ids|ep|eps|episode|episodes|num|no|index|idx|vid|video|play|playid|drama|series|season|item|file|path)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// 「接口式播放列表」：靠 Content-Type 才认出来、地址里没有任何内容判别符
    /// （没有 <c>.m3u8</c> 扩展名、文件名不是内容 ID、参数里既没有 id/ep 这种名字、也没有纯数字值）。
    /// <para>
    /// 这种地址每一集长得完全一样 —— AI不用钱实测：8 集全是
    /// <c>/huangguo.php?ac=media&amp;t=&lt;token&gt;</c>，<c>t</c> 按「易变签名」被抹掉后只剩 <c>ac=media</c>，
    /// 第 2~8 集全部撞成第 1 集的重复，整季只入库 1 条、逐集补漏逐集报「仍失败」。
    /// 这类地址必须改按<b>清单内容</b>定身份，见 <see cref="ContentFingerprint"/>。
    /// </para>
    /// </summary>
    public static bool IsOpaquePlaylist(string? url, string mime = "")
    {
        if (!LooksLikeMedia(url, mime)) return false;
        // 带 .m3u8/.mpd 扩展名 = 地址本身就带判别符，正常按 URL 判重即可
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return false;
        var path = u.AbsolutePath;
        if (path.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".mpd", StringComparison.OrdinalIgnoreCase)) return false;
        // 文件名是内容 ID（9b79fda1…）或路径里有纯数字段（/get/14799）= 地址能分出是哪一集
        if (ContentIdName.IsMatch(Path.GetFileNameWithoutExtension(path))) return false;
        foreach (var seg in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
            if (seg.All(char.IsDigit)) return false;

        var query = u.Query.Length > 1 ? u.Query[1..] : "";
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var i = pair.IndexOf('=');
            var name = Uri.UnescapeDataString(i < 0 ? pair : pair[..i]);
            var value = i < 0 ? "" : Uri.UnescapeDataString(pair[(i + 1)..]);
            if (BrowserVolatileParams.Contains(name)) continue;   // 签名 / 时效参数不算判别符
            if (ContentParamName.IsMatch(name)) return false;
            if (value.Length > 0 && value.All(char.IsDigit)) return false;
        }
        return true;   // 剩下的参数（ac=media 这种动作词）分不出集 → 只能靠清单内容定身份
    }

    /// <summary>
    /// 播放列表的内容指纹：抹掉所有签名（查询串）与密钥内容，只留结构与分片时长序列。
    /// <para>
    /// 同一集重新拉取会换一批 token，指纹必须不变；不同集的 <c>#EXTINF</c> 时长序列
    /// 几乎不可能相同（AI不用钱 8 集实测：首段时长 5.600 / 5.000 就已不同）。
    /// 分片地址本身在这里全是同一个 <c>/huangguo.php</c>，判别力全在时长序列上。
    /// </para>
    /// </summary>
    internal static string ContentFingerprint(string? body)
    {
        if (string.IsNullOrEmpty(body)) return "";
        var sb = new StringBuilder(body.Length);
        foreach (var raw in body.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            var q = line.IndexOf('?');
            if (q > 0) line = line[..q];      // 查询串里的 token 全抹掉
            sb.Append(line).Append('\n');
        }
        var hash = SHA1.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(hash)[..16].ToLowerInvariant();
    }

    /// <summary>把 CDP 的原始请求头字典交给现有 RequestText 统一过滤（去 Host/Range/accept-encoding 等）。</summary>
    public static List<string> NormalizeHeaders(IEnumerable<string> raw)
        => RequestText.Headers(string.Join("\n", raw));

    /// <summary>
    /// 播放器 SDK 的「演示流」：真实源拿不到时（会员拦截、接口失败、播放器初始化失败）很多站点的
    /// hls.js / video.js 播放器会回落到官方 demo 地址，页面照样能播、抓包也照样有一条 m3u8。
    /// <para>
    /// 荔枝实测：某剧第 1 集真源被拦，播放器回落到 <c>test-streams.mux.dev/x36xhzz/x36xhzz.m3u8</c>
    /// （hls.js 官方 demo），于是「第 1 集抓到了」——下载下来是别人的测试片，
    /// 校验还显示「完整」，比缺集更糟。
    /// </para>
    /// </summary>
    static readonly string[] DemoSources =
    {
        "test-streams.mux.dev",          // hls.js 官方 demo
        "demo.unified-streaming.com",    // 同上的另一份
        "bitdash-a.akamaihd.net",        // bitmovin demo
        "storage.googleapis.com/shaka-demo-assets",
        "commondatastorage.googleapis.com/gtv-videos-bucket",   // Big Buck Bunny
        "media.w3.org/2010/05/sintel",   // W3C 示例
        "sample.videojs.com",
        "vjs.zencdn.net",
        "test-videos.co.uk",
        "media.w3.org/2010/05/bunny",
        "download.blender.org",
    };

    /// <summary>是不是播放器 SDK 的演示 / 示例流（真实内容绝不会来自这些地址）。</summary>
    public static bool IsDemoStream(string? url)
    {
        if (string.IsNullOrEmpty(url)) return false;
        foreach (var d in DemoSources)
            if (url.Contains(d, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>
    /// 入库闸门：返回 <c>false</c> 时 <see cref="Add"/> 一律丢弃，结果表不涨。
    /// <para>
    /// 为什么放在这里而不是每个调用点各判一次：写结果表的入口有十来个（网络请求、响应体映射、
    /// 播放接口、补漏、站点脚本、整季预取…），逐个加判断迟早漏一个，而漏掉的那个必然表现为
    /// 「没点一键分析，结果表里却冒出一条」。放在唯一收口处，新增通路自动受约束。
    /// </para>
    /// <para>
    /// 由 <c>BrowserSession</c> 绑到「是否处于主动抓取态」：手动点播放只放行网络请求、不入库。
    /// </para>
    /// </summary>
    public Func<bool>? CollectGuard { get; set; }

    /// <summary>
    /// 入库前的地址改写（站点适配器注入）：<c>(url, pageUrl) → 可下载地址</c>。
    /// <para>
    /// 存在意义：接口通道自己会把裸 CDN 换成解码代理（<c>EpisodeApiHttp.ToPlayable</c>），
    /// 但 CDP 嗅探、响应体扫描、补漏、站点脚本这些通道拿到的是页面里的<b>原始</b>地址。
    /// 2048 的 <c>…/jpd|jpe|jpf/…m3u8</c> 不带鉴权参数，直连必 403 —— 只要有一条这种地址
    /// 混进结果表，用户点下载看到的就是「CDN 403」。
    /// </para>
    /// <para>
    /// 在 <see cref="Add"/> 里改写在算指纹之前执行，因此同一集的「裸链」与「解码链」会
    /// 合并成同一行，也就不会再出现「同集两行、一行能下一行 403」。
    /// 名字推导仍用原始地址（改写后 path 变成 <c>/decode/by/path</c>，壳名会失真）。
    /// </para>
    /// </summary>
    public Func<string, string, string>? UrlRewriter { get; set; }

    public SniffedMedia? Add(string requestId, string url, IEnumerable<string> headers,
                             string source, bool isMaster = false, string? name = null, string mime = "",
                             string? pageUrl = null, int episode = 0, int episodeTo = 0,
                             string? keyOverride = null, bool replaceUrlOnHit = false,
                             bool epAuthoritative = false)
    {
        // 非主动抓取态：一条都不进结果表（页面被动播放的流只放行、不收录）
        if (CollectGuard is { } collect && !collect()) return null;
        if (!LooksLikeMedia(url, mime)) return null;
        // 演示流一条都不能要：它会让「本集无源」看起来像「已抓到」，下载下来还是别人的测试片
        if (IsDemoStream(url)) return null;
        var page = (pageUrl ?? _pageUrl ?? "").Trim();
        var nm = string.IsNullOrWhiteSpace(name) ? DeriveName(url, page.Length > 0 ? page : null, episode) : name.Trim();
        // 站点适配器兜底：裸 CDN（直连必 403）在这里换成解码代理，赶在算指纹之前，
        // 这样「裸链」与「解码链」会合成同一行，结果表里不会留下载必败的死链。
        if (UrlRewriter is { } rewriter)
        {
            var rewritten = rewriter(url, page);
            if (!string.IsNullOrWhiteSpace(rewritten) && rewritten != url) url = rewritten;
        }
        var hs = NormalizeHeaders(headers);
        FillBasics(hs);
        // 绝不能把推断出来的名字拼进指纹：SPA 页面标题不刷新时，不同集会得到同一个名字并被误删。
        // 也不能带 CDN 域名：同一集并发试多个 CDN，带域名就会记成多条（见 Identity 注释）。
        // keyOverride：接口式播放列表按清单内容指纹定身份（见 IsOpaquePlaylist），
        // 这种地址按 URL 判重会把整季压成一条。
        var fingerprint = string.IsNullOrWhiteSpace(keyOverride) ? Identity(url) : keyOverride;
        var (fromName, toName) = NameEpisode(nm);
        var ep = episode > 0 ? episode : fromName;
        var epTo = episode > 0 ? Math.Max(episode, episodeTo) : (fromName > 0 ? Math.Max(fromName, toName) : 0);
        var item = new SniffedMedia
        {
            RequestId = requestId,
            Url = url.Trim(),
            PageUrl = page,
            Name = nm,
            Headers = hs,
            Source = source,
            IsMaster = isMaster,
            EpisodeNo = ep,
            EpisodeTo = epTo,
            EpisodeAuthoritative = epAuthoritative && ep > 0,
        };

        SniffedMedia? changed = null;
        var added = false;
        lock (_gate)
        {
            // 非本剧的流在这里就被挡住，「结果表只显示当前剧」不需要界面层再过滤一遍
            if (!InScopeLocked(item.Url, item.PageUrl))
            {
                Interlocked.Increment(ref _outOfScope);
            }
            else if (_items.TryGetValue(fingerprint, out var old))
            {
                // 同一集的地址换了（token 刷新）：把旧地址换掉。
                // 妈妈这类站整季的清单路径完全一样，只有 ?t= 不同 —— Identity 会丢掉 t，
                // 于是 10 集在指纹上长得一模一样。调用方按「剧 + 集号」给 keyOverride，
                // 这里负责在同一条记录上换 URL，既不重复出行，也不会拿着过期签名去下载。
                if (replaceUrlOnHit && old.Url != item.Url)
                {
                    old.Url = item.Url;
                    changed = old;
                }
                // 同一集再次出现（extraInfo / 响应体往往晚于 requestWillBeSent）：
                // 必须在这个对象上原地补头 —— 界面行里存的就是它的引用，换成新对象
                // 会让「接管下载」继续拿旧头（缺 Cookie），下载时必然 403。
                if (NeedsMerge(old, hs))
                {
                    old.MergeHeaders(hs);
                    changed = old;
                }
                // 后来者带了更明确的集号（脚本 / 详情页解析给出），回填给已存在的条目。
                // <para>
                // 但要防「页面级集号覆盖接口级集号」：SPA 播放器会预探测整季，7 条流全部在
                // /episodes/4 这一页发出，页面推导出的集号一律是 4 —— 直接覆盖就把 7 条流
                // 全改成第 4 集（2048 实测：媒体列表名字是第01~07集，完整性校验却说「覆盖 1 集」）。
                // 名字里已经带明确集号时，以名字为准。
                // </para>
                var (oldFromName, _) = NameEpisode(old.Name);
                if (ep > 0 && old.EpisodeNo != ep && (oldFromName <= 0 || oldFromName == ep))
                {
                    old.EpisodeNo = ep;
                    old.EpisodeTo = epTo >= ep ? epTo : ep;
                    changed = old;
                }
            }
            else
            {
                _items[fingerprint] = item;
                added = true;
            }
        }
        // 事件必须在锁外发：订阅方（界面）会回读 Headers，锁内发容易把 UI 线程卡在抓包线程上
        if (added) Added?.Invoke(item);
        else if (changed is not null) Updated?.Invoke(changed);
        return added ? item : null;
    }

    /// <summary>
    /// 给「已经存在的同一条流」补名字 / 补头。
    /// <para>
    /// 场景：CDP 抓包先到，Title 还没设置好，名字落成 <c>video 5da61e2e…</c>；
    /// 随后站点脚本把「剧名 第03集」写进面板，走 <see cref="Add"/> 会因指纹相同被去重丢弃。
    /// 结果就是「脚本明明抓到 16 集，结果表里却是 16 条 hash 名」。这里把名字回填到原对象，
    /// 行里存的是同一个引用，界面立即跟着变。
    /// </para>
    /// </summary>
    /// <para>
    /// <paramref name="authoritative"/>：来自<b>站点脚本 / 适配器</b>的名字与 Referer 视为权威。
    /// 脚本知道自己抓的是第几集，而 CDP 推出来的名字只依赖「当前页地址」——
    /// 播放器预探测整季时页面地址一直停在第一集，于是十几条全叫「第01集」。
    /// 之前这里只在旧名是「通用名」时才允许覆盖，可「妈妈的春梦 第01集」含「第」字
    /// 不算通用名，脚本给的「第02集」被原样拒绝 —— 这就是「6 集全显示第 1 集」的直接原因。
    /// </para>
    /// </summary>
    public SniffedMedia? Enrich(string url, string? name, IEnumerable<string>? headers, bool authoritative = false,
                               int episode = 0, int episodeTo = 0)
    {
        var key = Identity(url);
        if (key.Length == 0) return null;
        var hs = NormalizeHeaders(headers ?? []);
        // 先记下「脚本自己给的 Referer」，再 FillBasics：否则会被全局页面地址顶掉
        var scriptReferer = hs.FirstOrDefault(h => h.StartsWith("Referer:", StringComparison.OrdinalIgnoreCase));
        FillBasics(hs);
        SniffedMedia? hit = null;
        lock (_gate)
        {
            if (!_items.TryGetValue(key, out var item)) return null;
            var dirty = false;
            var nm = (name ?? "").Trim();
            if (nm.Length > 0 && nm != item.Name && (authoritative || IsGenericName(item)))
            {
                item.Name = nm;
                dirty = true;
            }
            // 集号：显式给的最可信，其次从权威名字里解析。
            // 名字里已有明确集号时不让页面级集号覆盖（预探测整季时页面集号恒等于当前页那一集）。
            var (fromName, toName) = NameEpisode(nm);
            var (oldFromName, _) = NameEpisode(item.Name);
            var ep = episode > 0 ? episode : (authoritative ? fromName : 0);
            if (oldFromName > 0) ep = 0;
            if (ep > 0 && item.EpisodeNo != ep)
            {
                item.EpisodeNo = ep;
                item.EpisodeTo = Math.Max(ep, episodeTo > 0 ? episodeTo : toName);
                dirty = true;
            }
            // 权威来源的 Referer 要整条替换：CDP 抓的是播放器的预探测请求，Referer 往往停在第一集，
            // 拿它去请求第 5 集的地址会被 CDN 判成盗链。脚本按集给的才是对的。
            if (authoritative && scriptReferer is not null)
            {
                if (!item.Headers.Any(h => string.Equals(h, scriptReferer, StringComparison.OrdinalIgnoreCase)))
                {
                    var others = item.Headers
                        .Where(h => !h.StartsWith("Referer:", StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    others.Insert(0, scriptReferer);
                    item.Headers = others;
                    dirty = true;
                }
            }
            if (NeedsMerge(item, hs))
            {
                item.MergeHeaders(hs);
                dirty = true;
            }
            if (dirty) hit = item;
        }
        if (hit is not null) Updated?.Invoke(hit);
        return hit;
    }

    /// <summary>名字是不是「抓包兜底名」：video 开头，或等于文件名（没有剧名/集号语义）。</summary>
    static bool IsGenericName(SniffedMedia m)
    {
        var n = m.Name ?? "";
        if (n.Length == 0) return true;
        if (n.StartsWith("video", StringComparison.OrdinalIgnoreCase)) return true;
        return !n.Contains('第') && !n.Contains(' ') && n.Length > 16;
    }

    /// <summary>
    /// 补齐三段式必需的最小请求头：Referer（当前页）+ User-Agent（浏览器自己的）。
    /// <para>
    /// 为什么必须有：DOM 扫描 / JSON 响应体里挖出的地址原本没有任何请求头，
    /// 生成的任务行就是 <c>剧名 第03集#https://…m3u8#</c> —— 下载端拿到的是一条
    /// 「第三段为空」的三段式，站点一看 Referer 缺失就 403，用户看到的是「爬到了却下不了」。
    /// 缺什么补什么，已有的（抓包来的真实值）一律不动。
    /// </para>
    /// </summary>
    void FillBasics(List<string> headers)
    {
        var hasReferer = headers.Any(h => h.StartsWith("Referer:", StringComparison.OrdinalIgnoreCase));
        var hasUa = headers.Any(h => h.StartsWith("User-Agent:", StringComparison.OrdinalIgnoreCase));
        if (!hasReferer)
        {
            var referer = _pageUrl;
            if (!string.IsNullOrWhiteSpace(referer)) headers.Insert(0, "Referer: " + referer);
        }
        if (!hasUa && !string.IsNullOrWhiteSpace(DefaultUserAgent))
            headers.Add("User-Agent: " + DefaultUserAgent);
    }

    /// <summary>新头里有没有旧头缺的东西（按头名比，Cookie 单独看）。</summary>
    static bool NeedsMerge(SniffedMedia old, List<string> fresh)
    {
        if (fresh.Count == 0) return false;
        if (old.Headers.Count == 0) return true;
        var have = new HashSet<string>(old.Headers.Select(NameOf), StringComparer.OrdinalIgnoreCase);
        foreach (var h in fresh)
            if (!have.Contains(NameOf(h))) return true;
        return false;
    }

    static string NameOf(string header)
    {
        var i = header.IndexOf(':');
        return (i > 0 ? header[..i] : header).Trim();
    }

    public IReadOnlyList<SniffedMedia> Snapshot()
    {
        lock (_gate) return _items.Values.OrderBy(x => x.SeenAt).ToList();
    }

    /// <summary>清空时的通知。界面必须跟着清表，否则「字典清了、行还在」，同一条流会显示两遍。</summary>
    public event Action? Cleared;

    public void Clear()
    {
        lock (_gate) _items.Clear();
        // 必须在锁外发：订阅方（界面）会重建行，锁内发容易卡住抓包线程
        Cleared?.Invoke();
    }

    /// <summary>
    /// 剧名取页面标题（去掉站名尾巴与「第N集」），集号按可信度分级推断。
    /// </summary>
    public string DeriveName(string url) => DeriveName(url, null);

    /// <summary>
    /// 按「发起该请求的页面」推名字。<paramref name="pageUrl"/> 为空时回落到当前页。
    /// <para>
    /// 为什么需要它：整季预取是常态（野果实测：打开第 3 集时播放器一次性 fetch 了
    /// 6 个不同集的流）。这些请求的 documentURL 都是第 3 集页，光靠它仍然分不出集号，
    /// 真正能定集的是「播放器正在播的那条 XHR」—— 见 <c>Consider</c> 里的 XHR 权威修正。
    /// 但对每集独立导航的站，documentURL 已经是最准的信号。
    /// </para>
    /// </summary>
    public string DeriveName(string url, string? pageUrl, int episode = 0)
    {
        var series = CachedSeries();
        var n = episode > 0 ? episode : InferEpisode(url, pageUrl);
        if (n > 0) return $"{series} 第{n:00}集";

        var tail = "";
        if (Uri.TryCreate(url, UriKind.Absolute, out var u))
            tail = Path.GetFileNameWithoutExtension(u.AbsolutePath);
        return string.IsNullOrWhiteSpace(tail) ? series : $"{series} {tail}";
    }

    /// <summary>
    /// 从显示名里解析集号（「剧名 第03集」「剧名 第1-2集」「剧名 第03集 线路2」）。
    /// 与 <see cref="SeriesName.ParseEpisode"/> 同源，保证命名与校验不会各写一套正则。
    /// </summary>
    public static (int From, int To) NameEpisode(string? name) => M3U8DL.Browser.SeriesName.ParseEpisode(name);

    /// <summary>
    /// 以「这条流来自哪一集页」为准重标集号。
    /// <para>
    /// 每个条目都留着发起请求时的 Referer；分集页地址里通常就带着集号
    /// （<c>/play/{id}/5</c>、<c>/episode-3/</c>、<c>/ep-2/</c>）。
    /// 播放器常常顺手预取邻集、XHR 修正又会按「谁在播」改集号 —— 橙果实测：6 条全部
    /// 入库正确，收尾时第 4 集却被改成第 5 集，摘要变成「4/13 集 · 缺 4,6」，
    /// 而结果表里 1~6 集一条不少。收尾前按 Referer 归一一次，集号就稳定了。
    /// </para>
    /// <para>
    /// 只认地址里真带集号的页面：57 的 <c>/events/{事件ID}/</c>、<c>/dramas/{剧ID}/</c>
    /// 这类「没有集号」的地址返回 0，一律不动。
    /// </para>
    /// <para>
    /// 接口通道给出的集号（<see cref="SniffedMedia.EpisodeAuthoritative"/>）不参与归一：
    /// 那些条目的 Referer 是接口自己按页填的，只代表「请求发自哪一页」，不代表流属于哪一集。
    /// </para>
    /// </summary>
    public int RelabelByReferer()
    {
        var changed = 0;
        var series = "";
        lock (_gate)
        {
            series = _seriesName.Length > 0 ? _seriesName : _seriesCache;
            foreach (var it in _items.Values)
            {
                if (it.EpisodeAuthoritative) continue;
                var referer = it.Headers
                    .FirstOrDefault(h => h.StartsWith("Referer:", StringComparison.OrdinalIgnoreCase));
                if (referer is null) continue;
                var page = referer[(referer.IndexOf(':') + 1)..].Trim();
                var ep = EpisodeOfUrl(page);
                if (ep <= 0) continue;
                if (it.EpisodeNo == ep && it.EpisodeTo == ep) continue;
                it.EpisodeNo = ep;
                it.EpisodeTo = ep;
                if (series.Length > 0) it.Name = $"{series} 第{ep:00}集";
                changed++;
            }
        }
        return changed;
    }

    /// <summary>
    /// 把某页上「没认出集号」的流统一记成第 <paramref name="episode"/> 集。
    /// <para>
    /// 用途：详情页本身就是第 1 集播放页的站（黄果 <c>/video/{id}/</c>、57 的 <c>/dramas/{id}/</c>）。
    /// 这类页面的包是播第 1 集时发的，但地址里没有集号，不标记就会在完整性校验里被算成「缺失第 1 集」。
    /// </para>
    /// </summary>
    public int AssignUnnumbered(int episode, string pageUrl, bool onlyIfSingle = false)
    {
        if (episode <= 0 || string.IsNullOrWhiteSpace(pageUrl)) return 0;
        var page = NormUrlStatic(pageUrl);
        var changed = 0;
        var series = "";
        lock (_gate)
        {
            series = _seriesName.Length > 0 ? _seriesName : _seriesCache;
            // 「基址=第 1 集」的站（野果 /drama/video/{id}/）要用它给本页唯一的流补集号，
            // 但同一页上也可能挂着邻集预取的流：只有恰好一条时才敢认，否则宁可留空，
            // 让后面每集播放时的 XHR 权威校正去定集（批量标错会污染整季）。
            if (onlyIfSingle)
            {
                // 按「媒体身份」计数，不按记录条数：同一集常被记成 3~4 条（响应体挖出来的、
                // 带 v=3&time=0 的预检请求、带 x-cdn 头的重试），逐条数就会永远 >1，
                // 集号一条都补不上（黄桃实测：6 条流、覆盖 0/3，每集都报「缺」）。
                // 但两个真正不同的 m3u8（邻集预取）身份不同，仍然不补 —— 批量标错会污染整季。
                var ids = _items.Values
                    .Where(it => it.EpisodeNo <= 0 &&
                                 string.Equals(NormUrlStatic(it.PageUrl), page, StringComparison.OrdinalIgnoreCase))
                    .Select(it => Identity(it.Url))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (ids.Count == 0) return 0;
                if (ids.Count > 1)
                {
                    // 同一集的多条线路（不同 CDN / 不同签名）在路径里的<b>内容指纹</b>完全一致，
                    // 只在指纹末尾分叉：黄桃实测 9b79fda1…e252478ad9 与 9b79fda1…e252470a2b，
                    // 公共前缀 41 字符。不同集连指纹开头都不同（公共前缀只有 "/m3m/" 这几字符）。
                    // 所以「公共前缀 ≥ 32 字符」= 同一集的多线路，可以放心标号。
                    var shared = ids[0];
                    foreach (var x in ids) shared = SharedPrefix(shared, x);
                    if (shared.Length < 32) return 0;
                }
            }
            foreach (var it in _items.Values)
            {
                if (it.EpisodeNo > 0) continue;
                if (!string.Equals(NormUrlStatic(it.PageUrl), page, StringComparison.OrdinalIgnoreCase)) continue;
                it.EpisodeNo = episode;
                it.EpisodeTo = episode;
                // 本页唯一一条无集号的流 = 这一页正在播的那一集，集号由页面决定。
                // 必须标权威：否则收尾 RelabelByReferer 会拿 Referer（详情页/种子页）再算一次，
                // 把「详情页即第 1 集」的站全部改写掉（黄瓜 / 黄果实测）。
                it.EpisodeAuthoritative = true;
                if (!it.Name.Contains('第'))
                    it.Name = (series.Length > 0 ? series + " " : "") + $"第{episode:00}集";
                changed++;
            }
        }
        return changed;
    }

    static string NormUrlStatic(string url) => (url ?? "").Split('#')[0].TrimEnd('/').ToLowerInvariant();

    /// <summary>
    /// 把指定的几条流强制标成第 <paramref name="episode"/> 集（按地址精确匹配）。
    /// <para>
    /// 用途：黄豆（kkdrep8cb2.cc）的清单地址长 <c>/api/drama/hls/{剧责}/{集}/play.m3u8</c>，
    /// 但那个 <c>{集}</c> 路径段<b>恒为 1</b> —— 真正的集号在「这次点的是第几个格子」里，
    /// 地址里根本没有。于是 <see cref="EpisodeOfUrl"/> 会把整季都判成第 1 集，
    /// 收敛后又按 <see cref="Identity"/> 并成「同集多线路」，整季只剩一条。
    /// </para>
    /// <para>
    /// 只标「这一轮点击新产生的流」（调用方传进来），不碰已经在表里的条目 ——
    /// 否则每点一集都会把前面几集的号一起改写。
    /// </para>
    /// </summary>
    public int ForceEpisode(IReadOnlySet<string> urls, int episode)
    {
        if (episode <= 0 || urls.Count == 0) return 0;
        var changed = 0;
        lock (_gate)
        {
            var series = _seriesName.Length > 0 ? _seriesName : _seriesCache;
            foreach (var it in _items.Values)
            {
                if (!urls.Contains(it.Url)) continue;
                if (it.EpisodeNo == episode && it.EpisodeTo == episode) continue;
                it.EpisodeNo = episode;
                it.EpisodeTo = episode;
                // 集号来自「用户点的第几个格子」，地址里本来就没有集号。
                // 不标权威的话，RelabelByReferer 会把整季都按 play.m3u8 的恒为 1 的路径段压成第 1 集。
                it.EpisodeAuthoritative = true;
                if (!it.Name.Contains('第'))
                    it.Name = (series.Length > 0 ? series + " " : "") + $"第{episode:00}集";
                changed++;
            }
        }
        return changed;
    }

    /// <summary>
    /// 把某一集的条目统一成「剧名 第NN集」（同集多线路追加「线路N」），并回写集号。
    /// <para>
    /// 补漏用：用户打开的<b>就是</b>这一集的播放页，集号由页面决定 —— 名字不能停在
    /// 「剧名 第01集」或页面标题带出来的旧集号上，否则结果表里会出现两条同名不同集的脏数据。
    /// 改名后逐条发 <see cref="Updated"/>，界面据此刷新已有行。
    /// </para>
    /// </summary>
    public int LabelEpisode(int episode, string series)
    {
        if (episode <= 0) return 0;
        var changed = new List<SniffedMedia>();
        lock (_gate)
        {
            var baseName = (series.Length > 0 ? series + " " : "") + $"第{episode:00}集";
            var line = 0;
            foreach (var it in _items.Values.OrderBy(x => x.SeenAt))
            {
                if (it.EpisodeNo != episode && it.EpisodeTo != episode) continue;
                var name = line == 0 ? baseName : $"{baseName} 线路{line + 1}";
                line++;
                if (it.EpisodeNo == episode && it.EpisodeTo == episode && it.Name == name) continue;
                it.EpisodeNo = episode;
                it.EpisodeTo = episode;
                // 补漏时用户打开的<b>就是</b>这一集的播放页，集号由页面决定，比 Referer 更可信。
                // 不标权威的话：在 ep-2 种子页上补第 1 集，收尾会按 Referer 把它改回第 2 集，
                // 用户看到的就是「补了还是缺」——这正是补漏按钮失效的根因之一。
                it.EpisodeAuthoritative = true;
                it.Name = name;
                changed.Add(it);
            }
        }
        // 回调在锁外发：订阅方（界面）会碰表格，锁内发容易把嗅探线程拖死
        foreach (var it in changed) Updated?.Invoke(it);
        return changed.Count;
    }

    /// <summary>两个字符串（不分大小写）的公共前缀。用于判断两条媒体地址是不是同一集的多线路。</summary>
    static string SharedPrefix(string a, string b)
    {
        var n = Math.Min(a.Length, b.Length);
        var i = 0;
        while (i < n && char.ToLowerInvariant(a[i]) == char.ToLowerInvariant(b[i])) i++;
        return a[..i];
    }

    /// <summary>
    /// 只取地址的路径部分（去掉查询串与锚点）。
    /// 英文集号兜底必须只用路径推：媒体地址的查询串里全是签名 / 过期时间的十六进制串，
    /// 里面的 <c>e8</c>、<c>e93</c> 之类会被当成集号（见 <see cref="LatinEpisode"/> 注释）。
    /// </summary>
    static string PathPart(string? url)
    {
        if (string.IsNullOrEmpty(url)) return "";
        var s = url.Split('#')[0];
        var q = s.IndexOf('?');
        if (q >= 0) s = s[..q];
        return s;
    }

    /// <summary>地址里能否看出集号（详情页判断「这一页是不是第 1 集」用）。</summary>
    public static int EpisodeOfUrl(string? url)
    {
        if (string.IsNullOrEmpty(url)) return 0;
        if (TryPick(PathEpisode, url, out var n)) return n;
        if (TryPick(LineEpisode, url, out n)) return n;
        if (TryPick(SlugPlayEpisode, url, out n)) return n;
        if (TryPick(QueryEpisode, url, out n)) return n;
        if (TryPick(LatinEpisode, PathPart(url), out n)) return n;
        return 0;
    }

    /// <summary>
    /// 当前已覆盖的集号集合（完整性校验的唯一数据源）。
    /// 优先用 <see cref="SniffedMedia.EpisodeNo"/>；老条目没有集号时才退回显示名解析。
    /// </summary>
    public HashSet<int> CoveredEpisodes()
    {
        var set = new HashSet<int>();
        lock (_gate)
        {
            foreach (var it in _items.Values)
            {
                var from = it.EpisodeNo;
                var to = it.EpisodeTo;
                if (from <= 0)
                {
                    var (a, b) = NameEpisode(it.Name);
                    from = a;
                    to = b;
                }
                if (from <= 0) continue;
                if (to < from) to = from;
                // 一个文件覆盖几百集只可能是解析错（集号被当成剧 ID），截断保护
                if (to - from > 200) to = from;
                for (var e = from; e <= to; e++) set.Add(e);
            }
        }
        return set;
    }

    /// <summary>当前页标题 → 剧名（同一标题只算一次，见 <see cref="_seriesCacheFor"/>）。</summary>
    string CachedSeries()
    {
        // 详情页识别出的剧名优先：SPA 的 <title> 往往是站点广告语或「第N集 - 站名」，
        // 用它命名会把同一部剧拆成好几个名字，报告里也就无法按剧汇总。
        string explicitName;
        lock (_gate) explicitName = _seriesName;
        if (explicitName.Length > 0) return explicitName;

        var title = _pageTitle ?? "";
        var pageUrl = _pageUrl ?? "";
        // 标题为空时结果还依赖页面主机名，所以缓存键要带上地址
        var key = title.Length > 0 ? title : "\u0001" + pageUrl;
        if (_seriesCacheFor == key) return _seriesCache;
        var series = CleanSeries(title);
        if (series.Length == 0 && Uri.TryCreate(pageUrl, UriKind.Absolute, out var page))
            series = CleanSeries(page.Host.Split('.')[0]);
        if (series.Length == 0) series = "video";
        _seriesCacheFor = key;
        _seriesCache = series;
        return series;
    }
    /// <summary>
    /// 集号推断：<br/>
    /// 1) 当前页面地址的 /episode-N/ —— 最可信，正在分析哪一集就写哪一集；<br/>
    /// 2) 页面标题的「第N集」（先抹掉「第N季」，否则季号会被当集号）；<br/>
    /// 3) 媒体地址里的 /episode-N/ 或 ep= 参数。<br/>
    /// 不再从裸文件名数字猜集号——很多站的 m3u8 文件名是视频 ID，会写出「第655集」。
    /// </summary>
    int InferEpisode(string url, string? pageUrl = null)
    {
        // 优先用「发起这个请求的页面」（CDP 的 documentURL）：整季预取时，别的集的流
        // 是在当前页上被 fetch 出来的，用当前页推会把整季都算成同一集。
        var page = string.IsNullOrWhiteSpace(pageUrl) ? _pageUrl : pageUrl;
        if (TryPick(PathEpisode, page, out var n)) return n;
        // /play/{剧ID}/{集}：末段就是集号，路由里没有 ep 字样（橙果 /play/18-1955-9f8f/1）
        if (TryPick(SlugPlayEpisode, page, out n)) return n;

        // 标题只代表「当前页」：只有不知道该请求来自哪一页时才敢用它推集号
        if (string.IsNullOrWhiteSpace(pageUrl))
        {
            // 「第2季 第3集」里的季号必须先抹掉，否则会被当成集号
            var title = SeasonNoise.Replace(_pageTitle ?? "", " ");
            if (TryPick(TitleEpisode, title, out n)) return n;
        }

        if (TryPick(PathEpisode, url, out n)) return n;
        if (TryPick(SlugPlayEpisode, url, out n)) return n;
        if (TryPick(QueryEpisode, url, out n)) return n;
        // 最后一级：英文形态（E03 / S01E03）。只在地址里找，不从标题找 ——
        // 标题里出现 e+数字 的误报率太高（如「Season 2」）；而且只认路径，不认查询串。
        if (TryPick(LatinEpisode, PathPart(url), out n)) return n;
        return 0;
    }

    static bool TryPick(Regex re, string? text, out int n)
    {
        n = 0;
        if (string.IsNullOrEmpty(text)) return false;
        foreach (Match m in re.Matches(text))
            if (int.TryParse(m.Groups[1].Value, out var v) && v > 0 && v <= MaxSaneEpisode)
            {
                n = v;
                return true;
            }
        return false;
    }

    /// <summary>
    /// 页面标题 → 剧名。规则全部收敛到 <see cref="SeriesName.Clean"/>：
    /// 书名号优先、去掉「AI成人短剧」「合集」等推广词与站名尾巴。
    /// 以前这里另写一套截断规则，详情识别与嗅探器命名会得出两个名字，任务列表被拆成两部剧。
    /// </summary>
    static string CleanSeries(string? title) => M3U8DL.Browser.SeriesName.Clean(title);

    static string? Resolve(string s, string baseUrl)
    {
        s = s.Trim().Trim('"', '\'', ')', '(');
        if (s.StartsWith("//", StringComparison.Ordinal)) s = "https:" + s;
        else if (!s.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var b) ||
                !Uri.TryCreate(b, s, out var r)) return null;
            s = r.ToString();
        }
        return Uri.TryCreate(s, UriKind.Absolute, out var u) &&
               (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps)
            ? u.ToString()
            : null;
    }
}
