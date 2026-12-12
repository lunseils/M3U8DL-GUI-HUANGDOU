using System.Text;
using System.Text.Json;

namespace M3U8DL.Browser;

/// <summary>一份站点爬取脚本（来自 <c>browser-extension/config/*.js</c>，与浏览器插件共用）。</summary>
internal sealed record SiteScript(
    string File,        // 文件名（不含目录）
    string Site,        // 站名，索引里登记的名字，缺省用文件名
    string Title,       // 脚本 @name
    IReadOnlyList<string> Matches,   // 头部 @match 列表
    int Version,
    string Code)
{
    /// <summary>脚本头部的版本行，日志里用来区分「加载的是哪一份」。</summary>
    public string Label => $"{Site}（{File}）";
}

/// <summary>
/// 站点脚本库：读 <c>config/index.json</c> + 每个 <c>.js</c> 的油猴头，按域名 / 站名匹配当前页。
/// <para>
/// 为什么要复用「原项目」的脚本：那些脚本是逐站调好的（播放器选择器、m3u8 拼法、
/// iframe 并发抓取、JSON-LD 兜底），对具体站点比通用 DOM 嗅探准得多。
/// 内置浏览器不再自己发明规则，而是「按域名挑脚本 → 注入 → 读它画出来的结果面板」。
/// </para>
/// <para>
/// 目录查找顺序：环境变量 <c>M3U8DL_SCRIPTS</c> → exe 同级 <c>browser-extension\config</c>
/// → exe 同级 <c>config</c> → 仓库布局（<c>..\browser-extension\config</c>）。
/// 找不到就返回空表：功能降级为「纯 CDP 嗅探」，不影响其它一切。
/// </para>
/// </summary>
internal static class SiteScriptLibrary
{
    static readonly object Gate = new();
    static List<SiteScript> _all = [];
    static string _dir = "";
    static string _signature = "";
    static bool _loaded;
    /// <summary>
    /// 上次做「目录签名」检查的时间。签名检查要枚举 config 目录下所有 .js 并逐个 stat
    /// （10 个脚本 = 十几次文件系统调用），而 <see cref="Match"/> 在**每次导航完成**都会调一次。
    /// 以前这里没有任何节流：每翻一页就在 UI 线程上做一轮磁盘 IO + 24 次 Directory.Exists
    /// （<see cref="CandidateDirs"/> 会把向上 6 级的两个相对路径都探一遍）。
    /// 现在签名最多 2 秒检查一次 —— 换脚本文件后最多 2 秒生效，肉眼无感。
    /// </summary>
    static long _lastSigCheck;
    const int SignatureIntervalMs = 2000;

    /// <summary>脚本目录（找不到时为空串）。首次访问会顺带加载一次脚本库。</summary>
    public static string ScriptDir
    {
        get { lock (Gate) { Load_NoLock(); return _dir; } }
    }

    /// <summary>脚本目录候选，按优先级排。</summary>
    public static IEnumerable<string> CandidateDirs()
    {
        var env = Environment.GetEnvironmentVariable("M3U8DL_SCRIPTS");
        if (!string.IsNullOrWhiteSpace(env)) yield return env;
        // 程序目录 → 逐级往上的父目录：发布包里是 exe 同级，开发 / 测试时是 build 输出目录往上数
        foreach (var p in UpwardPaths("browser-extension/config", "config")) yield return p;
    }

    /// <summary>
    /// 解析「真正要用的脚本目录」。会走两轮 <see cref="CandidateDirs"/>（先找带 index.json 的，
    /// 再退回第一个存在的），每轮最多 12 次 Directory.Exists —— 所以只应在签名检查时调用一次。
    /// </summary>
    static string ResolveDir()
        => CandidateDirs().FirstOrDefault(d => File.Exists(Path.Combine(d, "index.json")))
           ?? CandidateDirs().FirstOrDefault(Directory.Exists) ?? "";

    /// <summary>
    /// 从程序目录起向上找若干级的相对路径。发布包只需第 0 级；开发（bin/Release/net10.0-windows）
    /// 与测试 exe 需要往上 3~4 级才能看到仓库根目录的 browser-extension。
    /// </summary>
    internal static IEnumerable<string> UpwardPaths(params string[] relPaths)
    {
        var dir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        for (var i = 0; i < 6 && dir.Length > 2; i++)
        {
            foreach (var rel in relPaths)
            {
                var combined = Path.Combine(dir, rel);
                if (Directory.Exists(combined)) yield return combined;
            }
            var parent = Path.GetDirectoryName(dir);
            if (parent is null || parent == dir) yield break;
            dir = parent;
        }
    }

    /// <summary>所有脚本（首次访问时加载；目录内容变了会自动重载）。</summary>
    public static IReadOnlyList<SiteScript> All
    {
        get
        {
            lock (Gate)
            {
                Load_NoLock();
                return _all;
            }
        }
    }

    /// <summary>强制重读（用户替换了脚本文件时用）。</summary>
    public static void Reload()
    {
        lock (Gate)
        {
            _loaded = false;
            _signature = "";
            Load_NoLock();
        }
    }

    static void Load_NoLock()
    {
        // 高频路径（每次导航一次 Match → 每次 Match 一次 All）在这里就直接返回：
        // 只做一次整数比较，不碰文件系统。真正决定要不要重读的签名检查按 2 秒节流。
        var now = Environment.TickCount64;
        if (_loaded && now - _lastSigCheck < SignatureIntervalMs) return;
        _lastSigCheck = now;

        var dir = ResolveDir();
        var sig = Signature(dir);
        if (_loaded && dir == _dir && sig == _signature) return;
        _dir = dir;
        _signature = sig;
        _loaded = true;
        _all = [];
        if (dir.Length == 0) return;

        // 索引里登记的文件名；读不到 index.json 就退化为「目录里所有 .js 都收」
        var files = new List<(string File, string Site)>();
        try
        {
            var indexFile = Path.Combine(dir, "index.json");
            if (File.Exists(indexFile))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(indexFile, Encoding.UTF8));
                if (doc.RootElement.TryGetProperty("scripts", out var arr) && arr.ValueKind == JsonValueKind.Array)
                    foreach (var item in arr.EnumerateArray())
                    {
                        if (item.TryGetProperty("enabled", out var en) && en.ValueKind == JsonValueKind.False) continue;
                        var f = item.TryGetProperty("file", out var fv) ? fv.GetString() ?? "" : "";
                        if (f.Length == 0) continue;
                        var site = item.TryGetProperty("site", out var sv) ? sv.GetString() ?? "" : "";
                        files.Add((f, site.Length > 0 ? site : Path.GetFileNameWithoutExtension(f)));
                    }
            }
            if (files.Count == 0)
                foreach (var path in Directory.EnumerateFiles(dir, "*.js"))
                    files.Add((Path.GetFileName(path), Path.GetFileNameWithoutExtension(path)));
        }
        catch { /* 索引坏了就当作没有脚本，功能降级不报错 */ }

        foreach (var (file, site) in files)
        {
            try
            {
                var path = Path.Combine(dir, file);
                if (!File.Exists(path)) continue;
                var code = File.ReadAllText(path, Encoding.UTF8);
                if (code.Length < 200) continue;
                var head = Header(code);
                var name = Meta(head, "name");
                var matches = MetaAll(head, "match");
                var ver = int.TryParse(Meta(head, "version").Split('.')[0], out var v) ? v : 0;
                _all.Add(new SiteScript(file, site, name.Length > 0 ? name : site, matches, ver, code));
            }
            catch { }
        }
    }

    /// <summary>目录签名：index.json + 各 js 的修改时间与大小，用于判断要不要重读。</summary>
    static string Signature(string dir)
    {
        if (dir.Length == 0) return "";
        try
        {
            var sb = new StringBuilder(dir);
            foreach (var f in Directory.EnumerateFiles(dir, "*.js").Take(64))
            {
                var fi = new FileInfo(f);
                sb.Append('|').Append(fi.Name).Append(':').Append(fi.Length).Append('@').Append(fi.LastWriteTimeUtc.Ticks);
            }
            var idx = Path.Combine(dir, "index.json");
            if (File.Exists(idx)) sb.Append("|idx:").Append(new FileInfo(idx).LastWriteTimeUtc.Ticks);
            return sb.ToString();
        }
        catch { return dir; }
    }

    /// <summary>油猴头（两个 <c>==UserScript==</c> 之间的部分）。</summary>
    static string Header(string code)
    {
        var a = code.IndexOf("==UserScript==", StringComparison.Ordinal);
        if (a < 0) return "";
        var b = code.IndexOf("==/UserScript==", a, StringComparison.Ordinal);
        if (b < 0) b = Math.Min(code.Length, a + 4000);
        return code[a..b];
    }

    static string Meta(string header, string key)
    {
        foreach (var line in header.Split('\n'))
        {
            var s = line.Trim();
            if (!s.StartsWith("//", StringComparison.Ordinal)) continue;
            s = s[2..].Trim();
            if (!s.StartsWith("@" + key, StringComparison.Ordinal)) continue;
            return s[("@".Length + key.Length)..].Trim();
        }
        return "";
    }

    static List<string> MetaAll(string header, string key)
    {
        var list = new List<string>();
        foreach (var line in header.Split('\n'))
        {
            var s = line.Trim();
            if (!s.StartsWith("//", StringComparison.Ordinal)) continue;
            s = s[2..].Trim();
            if (!s.StartsWith("@" + key, StringComparison.Ordinal)) continue;
            var v = s[("@".Length + key.Length)..].Trim();
            if (v.Length > 0) list.Add(v);
        }
        return list;
    }

    /// <summary>命中结果。score 语义与浏览器插件一致：100 域名 / 90 站名 / 75 近似 / 60 脚本名兜底。</summary>
    internal readonly record struct Hit(SiteScript? Script, int Score, string Reason);

    /// <summary>
    /// 给当前页面挑脚本。与插件同一套打分：域名 &gt; 站名 &gt; 站名近似 &gt; @name 里的域名主体；
    /// 同分时选「规则更少」的那份（单站脚本优先于一个文件挂几十条 @match 的合集）。
    /// </summary>
    public static Hit Match(string url, string title = "")
    {
        var host = HostOf(url);
        if (host.Length == 0) return new Hit(null, 0, "地址为空");
        var body = host.Split('.')[0];
        var best = new Hit(null, 0, "未匹配");
        foreach (var s in All)
        {
            var (score, reason) = Score(s, host, body, title);
            if (score == 0) continue;
            if (score > best.Score || (score == best.Score && best.Script is not null &&
                                       s.Matches.Count < best.Script.Matches.Count))
                best = new Hit(s, score, reason);
        }
        return best;
    }

    static (int Score, string Reason) Score(SiteScript s, string host, string body, string title)
    {
        foreach (var m in s.Matches)
        {
            if (MatchDomain(m, host)) return (100, "域名命中 " + Short(m));
        }
        if (title.Contains(s.Site, StringComparison.OrdinalIgnoreCase) ||
            body.Equals(s.Site, StringComparison.OrdinalIgnoreCase))
            return (90, "站名命中 " + s.Site);
        if (s.Site.Length >= 3 && body.Length >= 3 &&
            !IsGeneric(s.Site) && !IsGeneric(body) &&
            (s.Site.Contains(body, StringComparison.OrdinalIgnoreCase) ||
             body.Contains(s.Site, StringComparison.OrdinalIgnoreCase)))
            return (75, "站名近似 " + s.Site);
        if (s.Title.Contains(body, StringComparison.OrdinalIgnoreCase)) return (60, "脚本名含域名 " + body);
        return (0, "");
    }

    /// <summary>「短剧 / 在线 / 免费」这类通用词不参与近似匹配，否则会张冠李戴。</summary>
    static bool IsGeneric(string s) =>
        s.Contains("短剧", StringComparison.Ordinal) || s.Contains("在线", StringComparison.Ordinal) ||
        s.Contains("免费", StringComparison.Ordinal) || s.Contains("影视", StringComparison.Ordinal);

    static string Short(string match)
    {
        // "*://*.youzidj.com/*" → "youzidj.com"
        var s = match.Replace("*://", "").Replace("*.", "").TrimEnd('*').TrimEnd('/');
        return s.Length == 0 ? match : s;
    }

    /// <summary>@match 与 host 比对：支持 <c>*://*.x.com/*</c> / <c>*://x.com/*</c> / 纯域名。</summary>
    internal static bool MatchDomain(string pattern, string host)
    {
        if (pattern.Length == 0) return false;
        var p = pattern;
        var schemeIdx = p.IndexOf("://", StringComparison.Ordinal);
        if (schemeIdx >= 0) p = p[(schemeIdx + 3)..];
        var slash = p.IndexOf('/');
        if (slash >= 0) p = p[..slash];
        p = p.Trim().ToLowerInvariant();
        if (p.Length == 0) return false;
        if (p == "*") return true;
        if (p.StartsWith("*.", StringComparison.Ordinal)) p = p[2..];
        return host.Equals(p, StringComparison.OrdinalIgnoreCase) ||
               host.EndsWith("." + p, StringComparison.OrdinalIgnoreCase);
    }

    public static string HostOf(string url)
    {
        try
        {
            return Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host.ToLowerInvariant() : "";
        }
        catch { return ""; }
    }
}
