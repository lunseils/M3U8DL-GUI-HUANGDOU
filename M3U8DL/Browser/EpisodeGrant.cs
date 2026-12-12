using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace M3U8DL.Browser;

/// <summary>
/// 「播放凭证」型站点的逐集取址适配器。
/// <para>
/// 与 <see cref="EpisodeApis"/>（播放接口直接返回 m3u8）的区别：这类站的清单地址分两步拿 ——
/// 先向播放接口要一张<b>凭证</b>（grant），再带着凭证去取清单；凭证与「访客会话」绑定，
/// 只能在页面上下文里问（用 <c>HttpClient</c> 直接 POST 会被判「来源无效 / 请刷新页面恢复账户」）。
/// </para>
/// <para>
/// 柚子短剧就是这种站（实测）：
/// <c>POST /api/playback/{videoId}?mode=mse&amp;startup=1</c> →
/// <c>{url:"/media/{vid}/{ver}/adaptive-….m3u8", playback_receipt:"eyJ…"}</c>，
/// 取清单时必须带 <c>X-Playback-Binding: &lt;receipt&gt;</c>；页面 JSON-LD 里那条
/// <c>/media/{vid}/{ver}/master.m3u8</c> 是**过期凭证**，直取一律 403「播放凭证已过期」。
/// </para>
/// <para>
/// 配置来自 <c>browser-extension/config/playback-grants.json</c>，新增站点只改 JSON。
/// 每集的 <c>videoId</c> 只写在那一集自己的页面上，所以先用 HTTP 并发把分集页取回来
/// 抠 <c>data-video</c> / <c>data-version</c>（不占浏览器、不导航），再在页面上下文里
/// 一次并发把所有集的凭证问回来 —— 43 集的站实测十来秒就能全拿到。
/// </para>
/// </summary>
internal sealed record GrantAdapter(
    string Id,
    string Site,
    IReadOnlyList<string> Hosts,
    /// <summary>分集页相对路径模板，<c>{ep}</c> 是集号（用于按需合成地址）。</summary>
    string EpPath,
    /// <summary>分集页 HTML 里放 videoId / mediaVersion 的属性名。</summary>
    string IdAttr,
    string VerAttr,
    /// <summary>凭证接口的相对路径模板（<c>{vid}</c> 会被替换）。</summary>
    string ApiPath,
    /// <summary>接口返回里的清单路径字段与凭证字段名。</summary>
    string UrlField,
    string ReceiptField,
    /// <summary>取清单时要带的凭证头名；空 = 不需要（极少）。</summary>
    string ReceiptHeader,
    string Note)
{
    public string Label => $"{Site}({Id}) · 凭证接口 {ApiPath}";
}

/// <summary>凭证型适配器的加载与取址。</summary>
internal static class EpisodeGrants
{
    static readonly object Gate = new();
    static List<GrantAdapter> _all = [];
    static string _source = "";
    static bool _loaded;

    static readonly Regex VideoIdInHtml = new(@"data-video\s*=\s*""([A-Za-z0-9_-]{8,64})""",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex MediaVerInHtml = new(@"data-version\s*=\s*""([A-Za-z0-9_-]{8,64})""",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static IReadOnlyList<GrantAdapter> All
    {
        get { lock (Gate) { Load_NoLock(); return _all; } }
    }

    public static string Source
    {
        get { lock (Gate) { Load_NoLock(); return _source; } }
    }

    public static void Reload()
    {
        lock (Gate) { _loaded = false; Load_NoLock(); }
    }

    static string ConfigPath()
    {
        foreach (var dir in SiteScriptLibrary.CandidateDirs())
        {
            var p = Path.Combine(dir, "playback-grants.json");
            if (File.Exists(p)) return p;
        }
        return "";
    }

    static void Load_NoLock()
    {
        if (_loaded) return;
        _loaded = true;
        _all = [];
        _source = ConfigPath();
        if (_source.Length == 0) return;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(_source));
            if (!doc.RootElement.TryGetProperty("grants", out var arr) || arr.ValueKind != JsonValueKind.Array)
                return;
            foreach (var g in arr.EnumerateArray())
            {
                var id = Str(g, "id");
                if (id.Length == 0) continue;
                var hosts = new List<string>();
                if (g.TryGetProperty("hosts", out var hs) && hs.ValueKind == JsonValueKind.Array)
                    foreach (var h in hs.EnumerateArray())
                        if (h.GetString() is { Length: > 0 } s) hosts.Add(s.ToLowerInvariant());
                _all.Add(new GrantAdapter(
                    id, Str(g, "site"), hosts,
                    Str(g, "epPath"),
                    g.TryGetProperty("idAttr", out _) ? Str(g, "idAttr") : "data-video",
                    g.TryGetProperty("verAttr", out _) ? Str(g, "verAttr") : "data-version",
                    Str(g, "apiPath"),
                    g.TryGetProperty("urlField", out _) ? Str(g, "urlField") : "url",
                    g.TryGetProperty("receiptField", out _) ? Str(g, "receiptField") : "playback_receipt",
                    g.TryGetProperty("receiptHeader", out _) ? Str(g, "receiptHeader") : "X-Playback-Binding",
                    Str(g, "note")));
            }
        }
        catch (Exception ex)
        {
            // 配置坏了不影响其它通路：整体当作「没有凭证型适配器」，日志留给调用方（静态类没有会话日志）
            _loadError = ex.Message;
            _all = [];
        }
    }

    /// <summary>上次加载配置的失败原因（空 = 没问题）。排障用。</summary>
    static string _loadError = "";
    public static string LoadError { get { lock (Gate) { Load_NoLock(); return _loadError; } } }

    static string Str(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    /// <summary>按页面地址找适配器（子域自动命中主域）。</summary>
    public static GrantAdapter? For(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var u)) return null;
        var host = u.Host.ToLowerInvariant();
        foreach (var a in All)
            foreach (var h in a.Hosts)
                if (host == h || host.EndsWith("." + h, StringComparison.Ordinal))
                    return a;
        return null;
    }

    /// <summary>从一集页面 HTML 里抠 (videoId, mediaVersion)。抠不到返回 (空, 空)。</summary>
    public static (string Vid, string Ver) ParseIds(string html, GrantAdapter a)
    {
        var vid = Regex.Match(html, $@"{Regex.Escape(a.IdAttr)}\s*=\s*""([A-Za-z0-9_-]{{8,64}})""",
                              RegexOptions.IgnoreCase).Groups[1].Value;
        var ver = Regex.Match(html, $@"{Regex.Escape(a.VerAttr)}\s*=\s*""([A-Za-z0-9_-]{{8,64}})""",
                              RegexOptions.IgnoreCase).Groups[1].Value;
        return (vid, ver);
    }

    /// <summary>
    /// 在页面上下文里并发问凭证。返回 (集号 → (清单地址, 凭证))，拿不到的集直接不返回。
    /// </summary>
    /// <remarks>
    /// 必须在页面里发请求：凭证绑在访客会话上，<c>HttpClient</c> 没有那份会话，
    /// 一律 401「请刷新页面以恢复账户」。这里只发 XHR、不碰 DOM，也不导航。
    /// </remarks>
    public static async Task<Dictionary<int, (string Url, string Receipt)>> AskAsync(
        BrowserSession session, GrantAdapter a, IReadOnlyDictionary<int, string> vids, int timeoutMs = 12_000)
    {
        var outMap = new Dictionary<int, (string, string)>();
        if (vids.Count == 0 || a.ApiPath.Length == 0) return outMap;

        // 分成小批问：一次把 43 集塞进一个 eval 里，站点慢时那个 Promise 会跑过
        // CDP 的单次求值上限（6 秒），整批直接被判「求值无响应」→ 一条都拿不到（实测）。
        // 每批 6 集，单批 1~2 秒，慢站也不会超时；哪批失败只影响那一批。
        const int chunk = 6;
        var keys = vids.Keys.OrderBy(x => x).ToList();
        for (var i = 0; i < keys.Count; i += chunk)
        {
            var part = keys.Skip(i).Take(chunk)
                           .ToDictionary(k => k, k => vids[k]);
            var got = await AskOnceAsync(session, a, part, timeoutMs);
            foreach (var kv in got) outMap[kv.Key] = kv.Value;
            // 批间留一点间隔：这类站对短时间内的连续换凭证会限流（429），
            // 一口气打完 43 集，后面的批就全被拒；隔 350ms 既不影响体感也不触发限流。
            if (i + chunk < keys.Count) await Task.Delay(350);
        }
        return outMap;
    }

    static async Task<Dictionary<int, (string Url, string Receipt)>> AskOnceAsync(
        BrowserSession session, GrantAdapter a, IReadOnlyDictionary<int, string> vids, int timeoutMs)
    {
        var outMap = new Dictionary<int, (string, string)>();
        if (vids.Count == 0 || a.ApiPath.Length == 0) return outMap;

        // 每集一次 POST：并发发出、整体带超时。失败只记日志，不影响其它集。
        var payload = new JsonObject();
        foreach (var (ep, vid) in vids) payload[ep.ToString()] = vid;

        var js = """
            (async function(){
              var MAP = __MAP__, API = __API__, UF = __UF__, RF = __RF__;
              var ids = Object.keys(MAP), out = {};
              function ask(vid){
                var url = API.replace('{vid}', encodeURIComponent(vid));
                return fetch(url, {method:'POST', credentials:'same-origin', cache:'no-store',
                                   headers:{'Content-Type':'application/json'}, body:'{}'})
                  .then(function(r){ return r.ok ? r.json().then(function(j){ return {j:j}; })
                                                 : {err:r.status}; })
                  .catch(function(){ return {err:-1}; });
              }
              await Promise.all(ids.map(async function(ep){
                var r = await ask(MAP[ep]);
                if (r.err) { out[ep] = {e:r.err}; return; }
                var j = r.j || {};
                var u = j[UF] || '', rc = j[RF] || '';
                if (!u) { out[ep] = {e:-2}; return; }
                if (u.charAt(0) === '/') u = location.origin + u;
                out[ep] = {u:u, r:rc};
              }));
              return JSON.stringify(out);
            })()
            """;
        js = js.Replace("__MAP__", payload.ToJsonString())
               .Replace("__API__", JsonSerializer.Serialize(a.ApiPath))
               .Replace("__UF__", JsonSerializer.Serialize(a.UrlField))
               .Replace("__RF__", JsonSerializer.Serialize(a.ReceiptField));

        var task = session.EvalFullAsync(js, awaitPromise: true);
        var done = await Task.WhenAny(task, Task.Delay(timeoutMs));
        if (done != task)
        {
            session.Log.Warn("凭证", $"{a.Site}：问凭证超时（{timeoutMs}ms，{vids.Count} 集）");
            return outMap;
        }
        var (ok, val, err) = await task;
        if (!ok || val.Length == 0)
        {
            session.Log.Warn("凭证", $"{a.Site}：问凭证失败 · {AnalysisLog.OneLine(err, 120)}");
            return outMap;
        }
        try
        {
            using var doc = JsonDocument.Parse(val);
            var errs = new Dictionary<int, int>();
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                if (!int.TryParse(p.Name, out var ep)) continue;
                if (p.Value.TryGetProperty("e", out var ev) && ev.TryGetInt32(out var code))
                {
                    errs[code] = errs.GetValueOrDefault(code) + 1;
                    continue;
                }
                var u = p.Value.TryGetProperty("u", out var uv) ? uv.GetString() ?? "" : "";
                var r = p.Value.TryGetProperty("r", out var rv) ? rv.GetString() ?? "" : "";
                if (u.Length > 0) outMap[ep] = (u, r);
            }
            if (errs.Count > 0)
            {
                string Name(int c) => c switch { -1 => "网络", -2 => "无清单字段", 401 => "401未登录", 403 => "403拒绝", 429 => "429限流", _ => c.ToString() };
                session.Log.Debug("凭证", $"{a.Site}：本批 {vids.Count} 集，失败 "
                                            + string.Join(" · ", errs.Select(kv => $"{Name(kv.Key)}×{kv.Value}")));
            }
        }
        catch (Exception ex)
        {
            session.Log.Warn("凭证", $"{a.Site}：凭证结果解析失败 · {AnalysisLog.OneLine(ex.Message, 120)}");
        }
        return outMap;
    }

    /// <summary>把拿到的凭证清单按集号入库（带 Referer 与凭证头）。返回新增条数。</summary>
    public static int AddAll(MediaSniffer sniffer, GrantAdapter a,
                             IReadOnlyDictionary<int, (string Url, string Receipt)> got,
                             IReadOnlyDictionary<int, string> pageOf, string series)
    {
        var added = 0;
        foreach (var (ep, (url, receipt)) in got.OrderBy(x => x.Key))
        {
            var page = pageOf.TryGetValue(ep, out var pu) ? pu : "";
            var headers = new List<string>();
            if (page.Length > 0) headers.Add("Referer: " + page);
            if (a.ReceiptHeader.Length > 0 && receipt.Length > 0) headers.Add(a.ReceiptHeader + ": " + receipt);
            var name = series.Length > 0 ? $"{series} 第{ep:00}集" : $"第{ep:00}集";
            if (sniffer.Add("grant", url, headers, "播放凭证", name: name, pageUrl: page,
                            episode: ep, episodeTo: ep, epAuthoritative: true,
                            keyOverride: $"grant|{MediaSniffer.SeriesKeyOf(page)}|{ep}",
                            replaceUrlOnHit: true) is not null) added++;
        }
        return added;
    }
}
