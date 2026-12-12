using System.Text;
using System.Text.Json;

namespace M3U8DL.Browser;

/// <summary>
/// 内置站点适配器：加载 <c>browser-extension/sites.js</c>，注入页面后按域名规则解析当前页。
/// <para>
/// 它补的是「没有 config 油猴脚本的站点」这块空白：以前 <see cref="BrowserSession"/> 匹配不到
/// 脚本就直接写一句「当前站点没有匹配的爬取脚本」收工，那些站只能靠通用 DOM 嗅探一集一集点。
/// </para>
/// <para>
/// 与 <see cref="SiteScriptLibrary"/> 的分工要讲清楚，否则会变成「两套规则打架」：
/// <list type="bullet">
/// <item>有 config 脚本 → 走脚本（脚本是逐站调过的，播放器选择器 / iframe 并发都比通用规则准）。</item>
/// <item>没有 → 才轮到这里的适配器，且只做「识别 + 能直接拿到的流」，不替脚本做它不做的事。</item>
/// </list>
/// 所以两边不会同时生效，不存在同一页两套规则抢结论的情况。
/// </para>
/// </summary>
internal static class SiteAdapters
{
    static string? _script;
    static string? _source;

    /// <summary>sites.js 正文（读不到文件时返回空串，功能静默降级）。</summary>
    public static string Script
    {
        get
        {
            if (_script is not null) return _script;
            foreach (var path in Candidates())
            {
                try
                {
                    if (!File.Exists(path)) continue;
                    var text = File.ReadAllText(path, Encoding.UTF8);
                    // 太短说明文件被截断 / 根本不是这一份，别注入进去污染页面
                    if (text.Length < 2000) continue;
                    _source = path;
                    _script = text;
                    return _script;
                }
                catch { }
            }
            _source = "";
            _script = "";
            return _script;
        }
    }

    /// <summary>实际加载的路径（日志里显示，便于确认「跑的是不是最新那份」）。</summary>
    public static string Source => _source ?? "";

    /// <summary>sites.js 的候选路径，按优先级排。</summary>
    public static IEnumerable<string> Candidates()
    {
        var env = Environment.GetEnvironmentVariable("M3U8DL_SITES_JS");
        if (!string.IsNullOrWhiteSpace(env)) yield return env;
        // 发布包 / 仓库布局：browser-extension/sites.js
        foreach (var dir in SiteScriptLibrary.UpwardPaths("browser-extension"))
            yield return Path.Combine(dir, "sites.js");
        // 有人把 sites.js 跟 config/ 放一起，或者放在 config 的兄弟目录
        foreach (var dir in SiteScriptLibrary.UpwardPaths("config"))
        {
            yield return Path.Combine(dir, "sites.js");
            var parent = Path.GetDirectoryName(dir);
            if (!string.IsNullOrEmpty(parent)) yield return Path.Combine(parent, "sites.js");
        }
    }

    /// <summary>把 plan() 的 JSON 解析成结构；不合法返回 null。</summary>
    public static AdapterPlan? Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return null;

            var episodes = new List<AdapterEpisode>();
            if (r.TryGetProperty("episodes", out var eps) && eps.ValueKind == JsonValueKind.Array)
            {
                foreach (var e in eps.EnumerateArray())
                {
                    if (e.ValueKind != JsonValueKind.Object) continue;
                    var n = IntOf(e, "n");
                    var url = StrOf(e, "url");
                    if (n > 0 && url.Length > 0) episodes.Add(new AdapterEpisode(n, url));
                }
            }

            var streams = new Dictionary<int, string>();
            if (r.TryGetProperty("streams", out var st) && st.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in st.EnumerateObject())
                {
                    if (!int.TryParse(p.Name, out var n) || n <= 0) continue;
                    if (p.Value.ValueKind != JsonValueKind.String) continue;
                    var url = p.Value.GetString() ?? "";
                    if (url.Length > 0) streams[n] = url;
                }
            }

            return new AdapterPlan(
                StrOf(r, "adapterId"), StrOf(r, "title"),
                IntOf(r, "total"), IntOf(r, "curEp"),
                r.TryGetProperty("ok", out var okv) && okv.ValueKind == JsonValueKind.True,
                episodes, streams);
        }
        catch { return null; }
    }

    static string StrOf(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    static int IntOf(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : 0;
}

/// <summary>一集的「集号 + 集页地址」。</summary>
internal sealed record AdapterEpisode(int N, string Url);

/// <summary>
/// sites.js <c>plan()</c> 的结果。
/// <para>
/// <c>Episodes</c> 是<b>集页</b>地址（HTML，要再抓一次才出流）；
/// <c>Streams</c> 是 payload 里内联的<b>流</b>地址（m3u8，可当任务行直接用）。
/// 两者别混：把集页地址当任务推下去，下载器抓到的是一张网页。
/// </para>
/// </summary>
internal sealed record AdapterPlan(
    string AdapterId,
    string Title,
    int Total,
    int CurEp,
    bool Ok,
    IReadOnlyList<AdapterEpisode> Episodes,
    IReadOnlyDictionary<int, string> Streams)
{
    /// <summary>认出了这部剧（有集数、有集页地址）。</summary>
    public bool Recognized => Ok && Total > 0 && Episodes.Count > 0;

    /// <summary>内联流表里已经现成可用的集数。</summary>
    public int ReadyStreams => Streams.Count;
}
