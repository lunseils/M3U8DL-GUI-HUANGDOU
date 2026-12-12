using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace M3U8DL.Browser;

/// <summary>一个站点的域名档案：最新发布的域名 + 历史 / 备用域名。</summary>
internal sealed class SiteDomainEntry
{
    public string Id { get; init; } = "";
    public string Name { get; set; } = "";
    /// <summary>当前认为「最新」的域名（裸主机名，不带协议）。</summary>
    public string Latest { get; set; } = "";
    /// <summary>
    /// 落地路径，默认 <c>/</c>。有些站的根路径是「正在进入…」中转页（JS 延迟跳转），
    /// 直达真正首页能省掉一次跳转、也免掉「分析跑在中转页上」的误判。
    /// 形如 <c>/home/</c>，必须以 <c>/</c> 开头。
    /// </summary>
    public string Entry { get; set; } = "";
    /// <summary>已知域名（含 latest），按可信度排序：latest 在最前，其余按发现顺序。</summary>
    public List<string> Mirrors { get; } = new();
    public DateTime CheckedAt { get; set; } = DateTime.MinValue;
    public string Note { get; set; } = "";

    public string Label => $"{Name}({Id}) · 最新 {Latest} · 共 {Mirrors.Count} 个域名";
}

/// <summary>
/// 站点域名归档 + 自动切换。
/// <para>
/// 需求：在当前站点查找并归档<b>所有最新发布域名及备用域名</b>，调试时按需自动切换。
/// 短剧站换域名很频繁（旧域名常常只留一个「本站已更换域名」的小页面），
/// 硬编码某个网址调试，今天能用、明天就「0 条结果」。
/// </para>
/// <para>
/// 数据来源三处（合并，后者补齐前者）：
/// <list type="number">
/// <item><c>browser-extension/config/site-domains.json</c>：本文件，运行时会把新发现的域名写回去；</item>
/// <item><c>site-profiles.json</c> 的 <c>hosts</c>：至少保证每个已适配站都有档案；</item>
/// <item><c>tools/domain_pool.json</c>（如果随仓库存在）：历史探测结果，含 <c>available</c> 名单。</item>
/// </list>
/// </para>
/// <para>
/// 切换策略（保守）：<b>当前域名能通就不动</b>；只有当前域名请求失败，或页面被判定为跳转/公告页时，
/// 才按「最新 → 备用」顺序探测并切换，保留原路径与查询串。这样不会因为「档案里有个更新的域名」
/// 就把用户正在用的、正常的会话踢走。
/// </para>
/// </summary>
internal static class SiteDomains
{
    static readonly object Gate = new();
    static List<SiteDomainEntry> _all = [];
    static string _source = "";
    static bool _loaded;
    static DateTime _fileStamp = DateTime.MinValue;

    static readonly HttpClient Http = CreateClient();

    static HttpClient CreateClient()
    {
        var c = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.All,
        })
        {
            Timeout = TimeSpan.FromSeconds(12),
            // 可达性探测只需要看状态码与几十 KB 正文；设上限避免被超大响应拖爆内存
            MaxResponseContentBufferSize = 4 * 1024 * 1024,
        };
        c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/154.0.0.0 Safari/537.36 Edg/154.0.0.0");
        c.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,*/*");
        return c;
    }

    public static IReadOnlyList<SiteDomainEntry> All
    {
        get { lock (Gate) { Load(); return _all; } }
    }

    /// <summary>实际加载到的档案文件路径（为空表示只有内存档案）。</summary>
    public static string Source
    {
        get { lock (Gate) { Load(); return _source; } }
    }

    public static void Reload()
    {
        lock (Gate) { _loaded = false; Load(); }
    }

    /// <summary>档案文件的候选路径：环境变量 → 配置目录 → 逐级向上找。</summary>
    public static IEnumerable<string> Candidates()
    {
        var env = Environment.GetEnvironmentVariable("M3U8DL_DOMAINS");
        if (!string.IsNullOrWhiteSpace(env)) yield return env;
        yield return Path.Combine(AppPaths.ConfigDir, "site-domains.json");
        foreach (var dir in SiteScriptLibrary.CandidateDirs())
            yield return Path.Combine(dir, "site-domains.json");
    }

    /// <summary>按地址 / 主机名找档案（支持子域：<c>www.57chigua.co</c> 命中 <c>57chigua.co</c>）。</summary>
    public static SiteDomainEntry? For(string urlOrHost)
    {
        var host = SiteScriptLibrary.HostOf(urlOrHost);
        if (host.Length == 0) host = (urlOrHost ?? "").Trim().ToLowerInvariant();
        if (host.Length == 0) return null;
        lock (Gate)
        {
            Load();
            SiteDomainEntry? best = null;
            var bestLen = 0;
            foreach (var e in _all)
                foreach (var m in e.Mirrors)
                {
                    if (!(host.Equals(m, StringComparison.OrdinalIgnoreCase) ||
                          host.EndsWith("." + m, StringComparison.OrdinalIgnoreCase))) continue;
                    if (m.Length > bestLen) { best = e; bestLen = m.Length; }
                }
            return best;
        }
    }

    /// <summary>该站点归档的最新域名（未归档返回空串）。</summary>
    public static string LatestFor(string urlOrHost) => For(urlOrHost)?.Latest ?? "";

    /// <summary>
    /// 记录一次「从旧域名发现了新域名」：加入档案、更新 latest、写盘。
    /// 返回 true 表示档案内容有变化。
    /// </summary>
    public static bool Record(string fromUrl, string discoveredUrl, string note = "")
    {
        var host = SiteScriptLibrary.HostOf(discoveredUrl);
        if (host.Length == 0 || host.Contains(' ')) return false;
        // 只归档「看起来是同一个站」的域名：同品牌关键字，或档案里已有该站
        var entry = For(fromUrl);
        lock (Gate)
        {
            Load();
            if (entry is null)
            {
                // 没档案：只有域名与当前站共享品牌词时才建新档，避免把广告域名收进来
                var fromHost = SiteScriptLibrary.HostOf(fromUrl);
                if (!LooksSameBrand(fromHost, host)) return false;
                entry = new SiteDomainEntry { Id = host, Name = host, Latest = host };
                _all.Add(entry);
            }
            var changed = false;
            if (!entry.Mirrors.Contains(host, StringComparer.OrdinalIgnoreCase))
            {
                entry.Mirrors.Add(host);
                changed = true;
            }
            if (!string.Equals(entry.Latest, host, StringComparison.OrdinalIgnoreCase))
            {
                // 新发现 = 站方在用的新域名：放到最前，旧的留作备用
                entry.Mirrors.Remove(host);
                entry.Mirrors.Insert(0, host);
                entry.Latest = host;
                entry.CheckedAt = DateTime.Now;
                changed = true;
            }
            if (note.Length > 0 && note != entry.Note) { entry.Note = note; changed = true; }
            if (changed) Save();
            return changed;
        }
    }

    /// <summary>
    /// 确保地址可达：当前域名通则原样返回；不通则按「最新 → 备用」探测并切到第一个能通的域名，
    /// 保留路径与查询串。返回最终应打开的地址（可能等于入参）。
    /// </summary>
    public static async Task<string> EnsureReachableAsync(string url, AnalysisLog? log, CancellationToken ct)
    {
        if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return url;
        var entry = For(url);
        if (entry is null) return url;

        var current = SiteScriptLibrary.HostOf(url);
        if (current.Length == 0) return url;

        // 当前域名正常就不动 —— 档案里有更新的域名不代表现在这个不能用
        if (await ProbeAsync(url, ct)) return url;

        var candidates = new List<string> { entry.Latest };
        candidates.AddRange(entry.Mirrors);
        foreach (var host in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (ct.IsCancellationRequested) break;
            if (host.Length == 0 || string.Equals(host, current, StringComparison.OrdinalIgnoreCase)) continue;
            var alt = ReplaceHost(url, host);
            if (alt.Length == 0) continue;
            if (!await ProbeAsync(alt, ct)) continue;
            log?.Info("域名", $"当前域名不可用，已切到归档域名：{current} → {host}");
            Record(url, alt, "当前域名不可达，自动切换");
            return alt;
        }
        log?.Warn("域名", $"当前域名与归档备用域名都不可达：{entry.Label}");
        return url;
    }

    /// <summary>探测一个地址是否可用（2xx/3xx 或 401/403 都算「站点活着」）。</summary>
    public static async Task<bool> ProbeAsync(string url, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(8));
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            using var res = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            var code = (int)res.StatusCode;
            // 403/401 说明域名指向了真实站点（只是要凭证），同样算可用；404 也可能是路径问题，但域名是通的
            return code is >= 200 and < 500 && code != 404 && code != 410;
        }
        catch (OperationCanceledException) { return false; }
        catch { return false; }
    }

    /// <summary>把 URL 的主机名换掉，保留协议之外的路径与查询串。</summary>
    public static string ReplaceHost(string url, string host)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return "";
        var b = new UriBuilder(u) { Host = host, Port = -1 };
        // 只保留 http/https：有些站只支持 https，退回有风险，按原协议试
        return b.Uri.ToString();
    }

    /// <summary>
    /// 换域名时把「当前页面的路径与查询串」带到新域名上。
    /// <para>
    /// 公告页 / canonical 给的经常只是域名本身（<c>https://新域名/</c>）。镜像站路径结构相同，
    /// 直接打开新域名首页会把用户从「某剧第 3 集」打回首页 —— 一键分析随后在首页上什么都识别不到，
    /// 还顺手清空了刚抓到的结果（黄果实测）。目标已带路径时原样返回。
    /// </para>
    /// </summary>
    public static string KeepPath(string currentUrl, string targetUrl)
    {
        if (!Uri.TryCreate(currentUrl, UriKind.Absolute, out var cur)) return targetUrl;
        if (!Uri.TryCreate(targetUrl, UriKind.Absolute, out var dst)) return targetUrl;
        if (dst.AbsolutePath.Trim('/').Length > 0) return targetUrl;
        if (cur.AbsolutePath.Trim('/').Length == 0) return targetUrl;
        var b = new UriBuilder(dst) { Path = cur.AbsolutePath, Query = cur.Query.TrimStart('?') };
        return b.Uri.ToString();
    }

    static bool LooksSameBrand(string a, string b)
    {
        static string Core(string h)
        {
            var s = h.Split(':')[0];
            var dot = s.IndexOf('.');
            if (dot > 0) s = s[..dot];
            return s.Replace("www", "").Replace("-", "").ToLowerInvariant();
        }
        var ca = Core(a);
        var cb = Core(b);
        if (ca.Length < 2 || cb.Length < 2) return false;
        return ca.StartsWith(cb, StringComparison.Ordinal) || cb.StartsWith(ca, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- 载入 / 落盘
    static void Load()
    {
        var path = Candidates().FirstOrDefault(File.Exists) ?? "";
        var stamp = DateTime.MinValue;
        if (path.Length > 0)
            try { stamp = File.GetLastWriteTimeUtc(path); } catch { }
        if (_loaded && path == _source && stamp == _fileStamp) return;
        _loaded = true;
        _source = path;
        _fileStamp = stamp;
        _all = [];

        if (path.Length > 0)
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
                if (doc.RootElement.TryGetProperty("sites", out var sites) && sites.ValueKind == JsonValueKind.Array)
                    foreach (var s in sites.EnumerateArray())
                    {
                        if (s.ValueKind != JsonValueKind.Object) continue;
                        var id = Str(s, "id");
                        var latest = Str(s, "latest");
                        var entry = new SiteDomainEntry
                        {
                            Id = id.Length > 0 ? id : latest,
                            Name = Str(s, "name"),
                            Latest = latest,
                            Entry = NormEntry(Str(s, "entry")),
                            Note = Str(s, "note"),
                        };
                        if (DateTime.TryParse(Str(s, "checkedAt"), out var dt)) entry.CheckedAt = dt;
                        if (s.TryGetProperty("mirrors", out var m) && m.ValueKind == JsonValueKind.Array)
                            foreach (var h in m.EnumerateArray())
                            {
                                var v = (h.GetString() ?? "").Trim().ToLowerInvariant();
                                if (v.Length > 0 && !entry.Mirrors.Contains(v)) entry.Mirrors.Add(v);
                            }
                        if (entry.Latest.Length > 0 && !entry.Mirrors.Contains(entry.Latest))
                            entry.Mirrors.Insert(0, entry.Latest);
                        if (entry.Mirrors.Count == 0) continue;
                        if (entry.Name.Length == 0) entry.Name = entry.Id;
                        _all.Add(entry);
                    }
            }
            catch { _all = []; }
        }

        MergeProfileHosts();
        MergeDomainPool();
    }

    /// <summary>用 site-profiles.json 的 hosts 补齐档案：已适配的站必须至少有一个可用域名。</summary>
    static void MergeProfileHosts()
    {
        foreach (var p in SiteProfiles.All)
        {
            if (p.Hosts.Count == 0) continue;
            var entry = _all.FirstOrDefault(e => string.Equals(e.Id, p.Id, StringComparison.OrdinalIgnoreCase));
            if (entry is null)
            {
                entry = new SiteDomainEntry { Id = p.Id, Name = p.Name, Latest = p.Hosts[0] };
                _all.Add(entry);
            }
            foreach (var h in p.Hosts)
            {
                var host = h.Trim().ToLowerInvariant();
                if (host.Length == 0 || entry.Mirrors.Contains(host)) continue;
                entry.Mirrors.Add(host);
            }
            if (entry.Latest.Length == 0) entry.Latest = entry.Mirrors[0];
            if (!entry.Mirrors.Contains(entry.Latest)) entry.Mirrors.Insert(0, entry.Latest);
        }
    }

    /// <summary>
    /// 合并 tools/domain_pool.json：那是历史上真跑过的域名探测结果，带 available 名单。
    /// 只取 available 与 config_hosts，不取 hosts 里的图床 / CDN / gitlab 之类的噪声。
    /// </summary>
    static void MergeDomainPool()
    {
        var file = UpwardFiles(Path.Combine("tools", "domain_pool.json")).FirstOrDefault();
        if (file is null) return;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file, Encoding.UTF8));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return;
            foreach (var site in doc.RootElement.EnumerateObject())
            {
                if (site.Value.ValueKind != JsonValueKind.Object) continue;
                var name = Str(site.Value, "name");
                var entry = _all.FirstOrDefault(e =>
                    string.Equals(e.Id, site.Name, StringComparison.OrdinalIgnoreCase) ||
                    (name.Length > 0 && string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase)));
                if (entry is null) continue;
                foreach (var key in new[] { "available", "config_hosts" })
                {
                    if (!site.Value.TryGetProperty(key, out var arr) || arr.ValueKind != JsonValueKind.Array) continue;
                    foreach (var h in arr.EnumerateArray())
                    {
                        var v = (h.GetString() ?? "").Trim().ToLowerInvariant();
                        if (v.Length == 0 || entry.Mirrors.Contains(v)) continue;
                        entry.Mirrors.Add(v);
                    }
                }
                var checkedAt = Str(site.Value, "checked_at");
                if (DateTime.TryParse(checkedAt, out var dt)) entry.CheckedAt = dt;
            }
        }
        catch { }
    }

    /// <summary>写盘：优先写回「已存在且可写」的档案，否则写配置目录。失败只记调试日志，不影响抓取。</summary>
    static void Save()
    {
        try
        {
            var path = _source.Length > 0 && CanWrite(_source)
                ? _source
                : Path.Combine(AppPaths.ConfigDir, "site-domains.json");
            var dir = Path.GetDirectoryName(path);
            if (dir is not null && dir.Length > 0 && !Directory.Exists(dir)) Directory.CreateDirectory(dir);

            var root = new JsonObject
            {
                ["//"] = "站点域名档案：latest = 目前最新发布域名，mirrors = 历史 / 备用域名。程序运行时会自动补充，可手工编辑。",
            };
            var arr = new JsonArray();
            foreach (var e in _all.OrderBy(x => x.Id, StringComparer.OrdinalIgnoreCase))
            {
                var node = new JsonObject
                {
                    ["id"] = e.Id,
                    ["name"] = e.Name,
                    ["latest"] = e.Latest,
                    ["mirrors"] = new JsonArray(e.Mirrors.Select(h => (JsonNode)JsonValue.Create(h)!).ToArray()),
                };
                if (e.CheckedAt > DateTime.MinValue) node["checkedAt"] = e.CheckedAt.ToString("yyyy-MM-dd HH:mm:ss");
                if (e.Entry.Length > 0) node["entry"] = e.Entry;
                if (e.Note.Length > 0) node["note"] = e.Note;
                arr.Add(node);
            }
            root["sites"] = arr;
            File.WriteAllText(path, root.ToJsonString(new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            }), Encoding.UTF8);
            _source = path;
            try { _fileStamp = File.GetLastWriteTimeUtc(path); } catch { }
        }
        catch { }
    }

    static bool CanWrite(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
            return true;
        }
        catch { return false; }
    }

    /// <summary>从程序目录向上找文件（<see cref="SiteScriptLibrary.UpwardPaths"/> 只找目录）。</summary>
    static IEnumerable<string> UpwardFiles(params string[] relPaths)
    {
        var dir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        for (var i = 0; i < 6 && dir.Length > 2; i++)
        {
            foreach (var rel in relPaths)
            {
                var combined = Path.Combine(dir, rel);
                if (File.Exists(combined)) yield return combined;
            }
            var parent = Path.GetDirectoryName(dir);
            if (parent is null || parent == dir) yield break;
            dir = parent;
        }
    }

    static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    /// <summary>
    /// 规范化入口路径：只接受以 <c>/</c> 开头的同站路径，防止配置文件里塞进
    /// <c>https://别的域名/</c> 把收藏夹入口带到外站去。空串 / 非法值一律当「根路径」。
    /// </summary>
    internal static string NormEntry(string? raw)
    {
        var v = (raw ?? "").Trim();
        if (v.Length == 0) return "";
        if (v[0] != '/') return "";
        if (v.StartsWith("//", StringComparison.Ordinal)) return "";   // 协议相对地址，指向别处
        if (v.Contains("://", StringComparison.Ordinal) || v.Contains(' ')) return "";
        return v;
    }
}
