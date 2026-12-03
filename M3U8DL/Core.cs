using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace M3U8DL;

/// <summary>队列中的一个下载任务。</summary>
internal sealed class DownloadTask
{
    /// <summary>
    /// 任务唯一 id（入队时发号，删除后不复用）。
    /// 下载中允许随时增删任务、调整顺序，行号会漂移，因此引擎回调、批次进度、
    /// 令牌守卫一律以 Id 为身份，绝不使用行号。
    /// 运行期状态，不参与持久化：每次启动由 AddTask 重新发号，写进 tasks.json 只会是
    /// 一排 "id": 0 的无意义字段。
    /// </summary>
    [JsonIgnore]
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";

    /// <summary>
    /// 判重用的流指纹（见 <see cref="TaskLines.UrlKey"/>），入队时算一次。
    /// 运行期缓存、不落盘：地址变了就重算，写进 tasks.json 只是冗余数据。
    /// </summary>
    [JsonIgnore]
    public string Fingerprint { get; set; } = "";
    public string Status { get; set; } = "待下载";
    public List<string> Headers { get; set; } = [];
}

/// <summary>yt-dlp 的指纹策略。任务行不再提供全局 Cookie，指纹策略是唯一与站点风控相关的选项。</summary>
internal enum ImpersonateMode
{
    /// <summary>按任务行 UA 选同家族 / 同平台 / 版本最接近的浏览器身份。</summary>
    Auto,
    /// <summary>始终使用本机可用的最新 Chrome 身份（UA 不可识别或站点只认 Chrome 时用）。</summary>
    Chrome,
    /// <summary>完全不带 --impersonate。</summary>
    Off,
}

/// <summary>界面选项快照：一次运行期间保持不变，交给工作线程使用。</summary>
internal sealed record Opt
{
    public string Executable { get; init; } = "";
    public string WorkDir { get; init; } = "";
    public string MuxFile { get; init; } = "";
    public bool DelAfterMerge { get; init; }
    public bool NoDateInName { get; init; }
    public bool OnlyParseM3u8 { get; init; }
    public bool MuxWhileDownload { get; init; }
    public bool NoMerge { get; init; }
    public bool BinaryMerge { get; init; }
    public bool NoLog { get; init; }
    public bool CheckSegmentsCount { get; init; }
    public bool ConcurrentDownload { get; init; }
    public bool AppendUrlParams { get; init; }
    public bool UseYtDlp { get; init; }
    public bool SkipExisting { get; init; }
    public bool CleanStaleParts { get; init; }
    public int MaxThreads { get; init; }
    public int RetryCount { get; init; }
    public int Timeout { get; init; }
    public int LimitSpeed { get; init; }

    /// <summary>
    /// 每次运行前清空本程序的 yt-dlp 缓存（对应 --rm-cache-dir）。默认关闭：
    /// 原实现无条件删除全局缓存目录，属于程序目录外的隐藏副作用。
    /// </summary>
    public bool YtDlpClearCache { get; init; }

    /// <summary>
    /// yt-dlp 指纹策略。默认按任务行 UA 自动匹配；关掉后完全不带 --impersonate
    /// （有些站对模拟指纹反而更敏感或降速）。
    /// </summary>
    public ImpersonateMode Impersonate { get; init; } = ImpersonateMode.Auto;

    /// <summary>分片并发下载（--concurrent-fragments = 下载线程数）。关闭后退化成逐片串行。</summary>
    public bool YtDlpConcurrentFragments { get; init; } = true;

    /// <summary>直链分块下载（--http-chunk-size 10M），把单连接变成多 Range 连接。</summary>
    public bool YtDlpChunked { get; init; } = true;
}

/// <summary>文件名规则与成品识别规则（与 Python 版行为完全一致）。</summary>
internal static class Naming
{
    public static readonly string[] MediaExts =
        [".mp4", ".mkv", ".ts", ".flv", ".avi", ".mov", ".webm",
         ".m4a", ".mp3", ".aac", ".flac", ".wav",
         ".srt", ".ass", ".vtt", ".ssa"];

    public static readonly string[] VideoExts =
        [".mp4", ".mkv", ".ts", ".flv", ".avi", ".mov", ".webm"];

    public static readonly string[] AudioExts =
        [".m4a", ".mp3", ".aac", ".flac", ".wav"];

    // 下载中间产物的后缀：.part / .ytdl / 分片缓存等
    static readonly string[] TempMarks =
        [".part", ".ytdl", ".temp", ".tmp", ".download", ".!qb"];

    // 只有 -Frag12 这种带编号的才算临时产物；
    // 用 "-frag" 子串判断会把 my-fragments.mp4 这种正常成品永久判为未完成
    static readonly Regex FragRe = new(@"-frag\d+", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // 清理时只认「任务名 + -fragN」这种自己产生的分片临时名；
    // 「任务名-4K.part」这种是兄弟任务的命名，不能因为前缀相同就删掉。
    static readonly Regex OwnFragRe = new(@"^-frag\d+", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // yt-dlp 音视频分离时的单流文件：Name.f137.mp4 / Name.f251.webm
    static readonly Regex StreamRestRe = new(@"^\.f[0-9A-Za-z_-]{1,24}\.[A-Za-z0-9]{2,5}$", RegexOptions.Compiled);

    static readonly HashSet<string> ReservedNames =
        ["CON", "PRN", "AUX", "NUL",
         ..Enumerable.Range(1, 9).Select(i => $"COM{i}"),
         ..Enumerable.Range(1, 9).Select(i => $"LPT{i}")];

    /// <summary>文件是否属于某个任务（任务名 + . _ - 空格 分隔的后缀）。</summary>
    public static bool Matches(string filename, string name)
    {
        // Windows 文件系统大小写不敏感；用 Ordinal 会把下载器写出的大小写差异误判为「不属于本任务」。
        if (string.IsNullOrEmpty(name) || !filename.StartsWith(name, StringComparison.OrdinalIgnoreCase))
            return false;
        var rest = filename[name.Length..];
        return rest.Length == 0 || rest[0] is '.' or '_' or '-' or ' ';
    }

    /// <summary>是否是未完成的中间产物，绝不能当成"下载完成"的证据。</summary>
    public static bool IsTempOutput(string filename)
    {
        var low = filename.ToLowerInvariant();
        foreach (var m in TempMarks)
            if (low.EndsWith(m, StringComparison.Ordinal)) return true;
        return FragRe.IsMatch(low);
    }

    /// <summary>是否是 yt-dlp 分离出来的单流文件（相对任务名判断，避免误伤）。</summary>
    public static bool IsPartialStream(string filename, string name)
    {
        if (string.IsNullOrEmpty(name) || !filename.StartsWith(name, StringComparison.OrdinalIgnoreCase))
            return false;
        return StreamRestRe.IsMatch(filename[name.Length..]);
    }

    /// <summary>
    /// 是否是**本任务自己**的临时文件。清理时不能用宽泛的 <see cref="Matches"/>：
    /// 它把「任务名 4K.part」「任务名-4K.part」也算作本任务，正在下载的兄弟任务会被误删。
    /// 这里只认两种形态：
    ///   1. 任务名后直接跟 '.'：任务名.mp4.part / 任务名.f137.mp4.part / 任务名.ytdl；
    ///   2. 任务名后跟 -fragN：任务名-Frag1.mp4.part。
    /// 若文件名同时匹配了更长的兄弟任务名，一律让给兄弟任务。
    /// </summary>
    public static bool IsOwnTempFile(string filename, string name, IReadOnlyList<string>? siblingNames = null)
    {
        if (string.IsNullOrEmpty(name) || !IsTempOutput(filename)) return false;
        if (!filename.StartsWith(name, StringComparison.OrdinalIgnoreCase)) return false;

        if (siblingNames is { Count: > 0 })
            foreach (var sibling in siblingNames)
                if (!string.IsNullOrEmpty(sibling) && sibling.Length >= name.Length && Matches(filename, sibling))
                    return false;   // 同名重复任务也算“别人”，宁可少清也不删正在写的分片

        var rest = filename[name.Length..];
        if (rest.Length == 0) return false;
        if (rest[0] == '.') return true;          // Name.xxx.part 永远属于自己的输出模板
        return OwnFragRe.IsMatch(rest);           // Name-Frag12.mp4.part
    }

    /// <summary>把任务名清洗成合法文件名，避免下载器创建文件时直接失败。</summary>
    public static string Sanitize(string? name, string fallback = "task")
    {
        var sb = new StringBuilder(name?.Length ?? 0);
        foreach (var ch in name ?? "")
            sb.Append(ch is < ' ' or '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*' ? '_' : ch);
        // 先截断再去尾：截断很可能刚好落在空格或点上，Windows 无法创建这种文件名
        var s = sb.ToString().Trim();
        s = s[..Math.Min(s.Length, 150)].TrimEnd(' ', '.');
        if (s.Length == 0) s = fallback;
        var head = s.Split('.')[0].Trim().ToUpperInvariant();
        if (ReservedNames.Contains(head)) s = "_" + s;
        return s;
    }

    public static string FmtSize(long n)
    {
        if (n <= 0) return "—";
        if (n < 1024) return $"{n} B";
        if (n < 1024 * 1024) return FormattableString.Invariant($"{n / 1024.0:0.0} KB");
        if (n < 1024L * 1024 * 1024) return FormattableString.Invariant($"{n / 1024.0 / 1024:0.00} MB");
        if (n < 1024L * 1024 * 1024 * 1024) return FormattableString.Invariant($"{n / 1024.0 / 1024 / 1024:0.00} GB");
        return FormattableString.Invariant($"{n / 1024.0 / 1024 / 1024 / 1024:0.00} TB");
    }

    /// <summary>
    /// 速度格式化（字节/秒）。&lt;=0 表示「还没测出速率」，返回占位符而不是 "0 B/s" ——
    /// 下载刚起步的那一两百毫秒里引擎给的就是 0，直接显示 0 B/s 会让人以为卡死了。
    /// </summary>
    public static string FmtSpeed(long bytesPerSec)
        => bytesPerSec <= 0 ? "—" : FmtSize(bytesPerSec) + "/s";
}

/// <summary>
/// 任务行格式的解析与还原。
/// <para>
/// 现行格式是<b>三段式</b>：<c>name#url#完整请求</c>。
/// 第三段是抓包得到的完整请求（请求头块 / DevTools 的「Copy as cURL」/ JSON 均可），
/// 程序按下载器各自的需要自动拆成参数：
/// N_m3u8DL-RE 用 <c>-H "Key: Value"</c>（每个头一条，Cookie 必须走头，RE 的
/// <c>--cookies</c> 只是 Netscape 文件的补充），yt-dlp 用
/// <c>--add-headers</c> + <c>--cookies</c>（cookiejar，让 KEY / 分片 CDN 也带上）
/// + <c>--impersonate</c>（按请求里的 UA 选同家族同平台的 TLS 指纹）。
/// </para>
/// <para>
/// 兼容旧格式 <c>name|url|referer|ua|cookie|origin|x-cdn-auth</c>：
/// 老剪贴板内容、旧版插件推送、用户手写的任务行仍然能进来，行为不变。
/// </para>
/// <para>
/// 剪贴板粘贴、拖放 .txt、手动输入、复制回剪贴板四条路径共用这一份实现 ——
/// 之前粘贴与导入各自写了一套，字段截断/补空/校验顺序各不相同，同一条数据走不同入口
/// 会得到不同结果（一个报「URL 无效」，另一个静默丢掉）。
/// </para>
/// </summary>
internal static class TaskLines
{
    /// <summary>旧格式的严格字段顺序。下标 0/1 是名称与地址，2 起映射成请求头。</summary>
    public static readonly string[] FieldOrder = ["name", "url", "referer", "ua", "cookie", "origin", "x-cdn-auth"];

    static readonly Dictionary<string, string> HeaderLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["referer"] = "Referer",
        ["ua"] = "User-Agent",
        ["cookie"] = "Cookie",
        ["origin"] = "Origin",
        ["x-cdn-auth"] = "x-cdn-auth",
    };

    internal sealed record Parsed(string Name, string Url, List<string> Headers);

    /// <summary>
    /// 整段文本 → 一条任务一项。
    /// <para>
    /// 用户经常直接粘贴一整段原始请求（DevTools 的「Copy request headers」就是多行），
    /// 那些裸请求头行如果按行切开，会变成几十行「解析失败」。这里把紧跟在三段式任务后面的
    /// <c>Key: Value</c> 行并回上一条（用真实换行连接），第三段解析器本来就支持多行。
    /// </para>
    /// <para>
    /// 判据是「当前行像请求头」且「上一行是 name#http… 三段式」。任务行里一定有 <c>#</c>，
    /// 而头名不允许出现 <c>#</c> 和空格，所以不会把下一条任务吞进来。
    /// </para>
    /// </summary>
    public static List<string> SplitTasks(string text)
    {
        var raw = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var lines = new List<string>(raw.Length);
        foreach (var line in raw)
        {
            // 原始请求的组成部分：请求行（GET /x HTTP/1.1）与请求头。两者都要并回上一条任务，
            // 否则请求行会单独成行、报一条「缺少分隔符」的假错误。
            if (lines.Count > 0 && LooksLikeRequestPart(line) && IsHashTask(lines[^1]))
                lines[^1] += "\n" + line.Trim();
            else
                lines.Add(line);
        }
        return lines;
    }

    static bool LooksLikeRequestPart(string line)
    {
        var l = line.Trim();
        if (l.Length == 0) return false;
        if (RequestText.IsRequestLine(l)) return true;
        var i = l.IndexOf(':');
        if (i <= 0 || i > 64) return false;
        return IsHeaderToken(l[..i]);
    }

    static bool IsHeaderToken(string name)
    {
        if (name.Length == 0) return false;
        foreach (var c in name)
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.')) return false;
        return true;
    }

    /// <summary>这一行是不是 <c>name#http(s)…</c>（三段式的头一行；第三段可以暂时为空）。</summary>
    static bool IsHashTask(string line)
    {
        var h1 = line.IndexOf('#');
        if (h1 <= 0) return false;
        var rest = line[(h1 + 1)..];
        var h2 = rest.IndexOf('#');
        // 已经并进来的多行文本里，rest 后面还带着请求头；只取到第二个 '#' 为止就是地址
        var url = (h2 >= 0 ? rest[..h2] : rest).Trim();
        return url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
               url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 解析一行任务文本。返回 false 时：<paramref name="reason"/> 为空表示「空行 / 注释」这种正常跳过，
    /// 非空则是需要提示用户的坏行原因。
    /// </summary>
    public static bool TryParse(string raw, int lineNo, out Parsed parsed, out string reason)
    {
        parsed = new Parsed("", "", []);
        reason = "";

        var line = raw.Trim();
        if (line.Length == 0 || line.StartsWith('#')) return false;

        // 三段式优先：name#url#完整请求。
        // 判定看第二段是不是 http(s) 地址 —— 名称里偶尔带 '#' 的旧格式行因此不会被误判。
        var h1 = line.IndexOf('#');
        if (h1 > 0)
        {
            var rest = line[(h1 + 1)..];
            var h2 = rest.IndexOf('#');
            var urlPart = (h2 >= 0 ? rest[..h2] : rest).Trim();
            if (urlPart.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                urlPart.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                if (!Uri.TryCreate(urlPart, UriKind.Absolute, out var u3) ||
                    (u3.Scheme != Uri.UriSchemeHttp && u3.Scheme != Uri.UriSchemeHttps))
                {
                    reason = $"第{lineNo}行：URL 无效";
                    return false;
                }
                var name3 = line[..h1].Trim();
                if (name3.Length == 0) name3 = DeriveName(urlPart);
                if (name3.Length == 0) name3 = $"task_{lineNo}";
                // 第三段可能为空（name#url#）：等价于「只给地址，不带任何请求头」
                var third = h2 >= 0 ? rest[(h2 + 1)..] : "";
                parsed = new Parsed(name3, urlPart, RequestText.Headers(third));
                return true;
            }
        }

        if (!line.Contains('|')) { reason = $"第{lineNo}行：缺少分隔符（应为 name#url#完整请求）"; return false; }

        // 最多切 FieldOrder.Length 段：Cookie/Referer 等最后一个字段本身可能含 '|'，
        // 无限制 Split 会把值截断并静默丢弃后续字段。
        var parts = line.Split('|', FieldOrder.Length);
        var name = parts[0].Trim();
        var url = parts[1].Trim();
        // StartsWith("http") 会把 "httpfoo://" 之类当成合法地址，必须做结构化校验。
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            reason = $"第{lineNo}行：URL 无效";
            return false;
        }
        if (name.Length == 0) name = DeriveName(url);
        if (name.Length == 0) name = $"task_{lineNo}";

        var headers = new List<string>();
        for (var k = 2; k < parts.Length && k < FieldOrder.Length; k++)
        {
            var val = parts[k].Trim();
            if (val.Length == 0) continue;
            if (!HeaderLabels.TryGetValue(FieldOrder[k], out var label)) continue;
            headers.Add($"{label}: {val}");
        }

        parsed = new Parsed(name, url, headers);
        return true;
    }

    /// <summary>
    /// 把任务还原成一行三段式文本（复制回剪贴板用），与 <see cref="TryParse"/> 互逆。
    /// <para>
    /// 请求头之间用<b>字面量</b> <c>\n</c> 连接：一条任务必须只占一行，否则粘贴 / 拖放
    /// 时会被按行切成「只有名字的一行 + 一堆解析不了的请求头行」。
    /// </para>
    /// </summary>
    public static string ToLine(DownloadTask t)
    {
        var name = (t.Name ?? "").Replace('#', '_').Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (name.Length == 0) name = "video";
        var url = (t.Url ?? "").Replace("\r", "").Replace("\n", "").Trim();
        var req = t.Headers
            .Where(h => !string.IsNullOrWhiteSpace(h))
            .Select(h => h.Replace('\r', ' ').Replace('\n', ' ').Trim())
            .Where(h => h.Length > 0);
        return $"{name}#{url}#{string.Join("\\n", req)}";
    }

    /// <summary>名称留空时用地址末段兜底：去掉查询串与末尾斜杠。</summary>
    static string DeriveName(string url) => url.TrimEnd('/').Split('/')[^1].Split('?')[0];

    /// <summary>
    /// 每次刷新都会变、或只跟本次会话有关的查询参数。判重时必须无视 —— 否则同一集换个
    /// token 就会被当成另一条任务（插件重跑一次脚本，队列里就会多出一整套同名任务）。
    /// 与插件侧 <c>signature()</c> 的名单保持一致，两边判重结果才不会打架。
    /// </summary>
    static readonly HashSet<string> VolatileParams = new(StringComparer.OrdinalIgnoreCase)
    {
        "token", "tk", "auth", "authorization", "auth_key", "authkey", "sign", "sig", "signature",
        "expire", "expires", "exp", "e", "t", "ts", "time", "timestamp", "nonce", "rand", "random",
        "r", "k", "key", "secret", "uk", "uid", "sid", "session", "hash", "h", "vkey", "playid",
        "wssecret", "wstime", "txsecret", "txtime", "st", "sk", "cdn", "domain", "client_id",
    };

    /// <summary>
    /// 判重用的「流指纹」：host + 路径 + 稳定参数（顺序无关），易变参数（token / 签名 / 时间戳）丢掉。
    /// <para>
    /// 存在的原因：短剧站的 m3u8 地址每抓一次就换一串签名，按完整 URL 判重等于没有判重。
    /// 实测一次 17 集的剧本被推进去两轮，队列里 31 条任务、每集都有两条同名项。
    /// </para>
    /// 不是合法 URL 时原样返回（保持老行为：宁可多一条，也不要误判成重复把用户的手动粘贴吞掉）。
    /// </summary>
    public static string UrlKey(string url)
    {
        var s = (url ?? "").Trim();
        if (s.Length == 0) return s;
        if (!Uri.TryCreate(s, UriKind.Absolute, out var uri)) return s;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return s;

        var keep = new List<string>();
        var query = uri.Query.Length > 1 ? uri.Query[1..] : "";
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var i = pair.IndexOf('=');
            var k = i < 0 ? pair : pair[..i];
            if (VolatileParams.Contains(Uri.UnescapeDataString(k))) continue;
            keep.Add(pair);
        }
        keep.Sort(StringComparer.Ordinal);
        return uri.Host.ToLowerInvariant() + uri.AbsolutePath + (keep.Count > 0 ? "?" + string.Join("&", keep) : "");
    }
}

/// <summary>
/// 「完整请求」→ 请求头列表。
/// <para>
/// 插件推送的第三段、以及用户从 DevTools 复制进来的内容，可能是三种形态，这里统一收口：
/// <list type="number">
/// <item>抓包得到的请求头块（行间用字面量 <c>\n</c> 或真实换行）；</item>
/// <item>整段原始请求（首行是 <c>GET /x.m3u8 HTTP/1.1</c>）；</item>
/// <item><c>curl 'https://…' -H 'Key: Value' …</c> 或 JSON 对象。</item>
/// </list>
/// </para>
/// <para>
/// 出来的列表直接喂给下载器：N_m3u8DL-RE 每条变成一个 <c>-H</c>；yt-dlp 每条变成一个
/// <c>--add-headers</c>（Cookie 另外写成 cookiejar 走 <c>--cookies</c>，UA 用来挑
/// <c>--impersonate</c> 指纹）。所以这里必须做「转发过滤」——把 HTTP 客户端自己生成、
/// 或会把下载变残的头摘掉。
/// </para>
/// </summary>
internal static class RequestText
{
    /// <summary>
    /// 不能转发的头：
    /// <list type="bullet">
    /// <item>Host / Content-Length / Connection / Transfer-Encoding / TE / Upgrade：
    /// 由 HTTP 客户端按实际连接生成，照抄会让请求畸形（RE 会直接抛协议异常）；</item>
    /// <item>Accept-Encoding：转发 br/zstd 后 RE 的 HttpClient 解不开清单，表现是「清单是乱码」；</item>
    /// <item>Range / If-Range：把整条流变成「只下第一段」；</item>
    /// <item>If-None-Match / If-Modified-Since：命中 304 时清单/分片直接没有响应体；</item>
    /// <item>HTTP/2 伪头（:authority 等）：不是合法头名，yt-dlp 会直接报错。</item>
    /// </list>
    /// </summary>
    static readonly HashSet<string> NotForwardable = new(StringComparer.OrdinalIgnoreCase)
    {
        "host", "content-length", "connection", "keep-alive", "proxy-connection",
        "transfer-encoding", "upgrade", "te", "trailer", "http2-settings", "priority",
        "accept-encoding", "range", "if-range", "if-none-match", "if-modified-since",
        "expect", "cookie2",
    };

    static readonly Regex CurlHeader = new(@"-H\s+(['""])(.*?)\1", RegexOptions.Compiled | RegexOptions.Singleline);
    static readonly Regex CurlCookie = new(@"-b\s+(['""])(.*?)\1", RegexOptions.Compiled | RegexOptions.Singleline);
    static readonly Regex CurlReferer = new(@"-e\s+(['""])(.*?)\1", RegexOptions.Compiled | RegexOptions.Singleline);
    static readonly Regex CurlUserAgent = new(@"-A\s+(['""])(.*?)\1", RegexOptions.Compiled | RegexOptions.Singleline);

    /// <summary>解析第三段，返回去重、过滤、合并过 Cookie 的请求头列表。</summary>
    public static List<string> Headers(string? text)
    {
        var raw = (text ?? "").Trim();
        if (raw.Length == 0) return [];

        if (raw.StartsWith('{') || raw.StartsWith('[')) return FromJson(raw);
        if (raw.StartsWith("curl ", StringComparison.OrdinalIgnoreCase) ||
            raw.StartsWith("curl.exe ", StringComparison.OrdinalIgnoreCase))
            return FromCurl(raw);

        return FromBlock(raw);
    }

    /// <summary>请求头块 / 原始请求。行分隔既支持真实换行，也支持字面量 <c>\n</c>。</summary>
    static List<string> FromBlock(string raw)
    {
        var list = new List<string>();
        foreach (var rawLine in Unescape(raw).Split('\n'))
        {
            var l = rawLine.TrimEnd('\r').Trim();
            if (l.Length == 0) continue;
            if (l.StartsWith(':')) continue;              // HTTP/2 伪头
            if (IsRequestLine(l)) continue;               // GET /x.m3u8 HTTP/1.1
            var i = l.IndexOf(':');
            if (i <= 0) continue;
            var k = l[..i].Trim();
            var v = l[(i + 1)..].Trim();
            if (k.Length == 0 || v.Length == 0) continue;
            list.Add($"{k}: {v}");
        }
        return Normalize(list);
    }

    static List<string> FromJson(string raw)
    {
        var list = new List<string>();
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(raw);
            if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object)
                ReadJsonObject(doc.RootElement, list);
            else if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Array)
                foreach (var e in doc.RootElement.EnumerateArray())
                    if (e.ValueKind == System.Text.Json.JsonValueKind.Object) ReadJsonObject(e, list);
        }
        catch { /* 不是合法 JSON 就当作空请求，别把整行判死 */ }
        return Normalize(list);
    }

    static void ReadJsonObject(System.Text.Json.JsonElement obj, List<string> list)
    {
        foreach (var p in obj.EnumerateObject())
        {
            if (p.Value.ValueKind == System.Text.Json.JsonValueKind.String)
            {
                var v = p.Value.GetString();
                if (!string.IsNullOrWhiteSpace(v)) list.Add($"{p.Name}: {v}");
            }
            else if (p.Value.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                foreach (var e in p.Value.EnumerateArray())
                    if (e.ValueKind == System.Text.Json.JsonValueKind.String)
                    {
                        var v = e.GetString();
                        if (!string.IsNullOrWhiteSpace(v)) list.Add($"{p.Name}: {v}");
                    }
            }
        }
    }

    /// <summary>DevTools「Copy as cURL」：只取 -H / -b / -e / -A，URL 与其它开关忽略（地址在第二段）。</summary>
    static List<string> FromCurl(string raw)
    {
        var list = new List<string>();
        foreach (System.Text.RegularExpressions.Match m in CurlHeader.Matches(raw))
            list.Add(m.Groups[2].Value);
        foreach (System.Text.RegularExpressions.Match m in CurlCookie.Matches(raw))
            list.Add("Cookie: " + m.Groups[2].Value);
        foreach (System.Text.RegularExpressions.Match m in CurlReferer.Matches(raw))
            list.Add("Referer: " + m.Groups[2].Value);
        foreach (System.Text.RegularExpressions.Match m in CurlUserAgent.Matches(raw))
            list.Add("User-Agent: " + m.Groups[2].Value);
        return Normalize(list);
    }

    /// <summary>字面量 \n / \r\n / \t 还原成真实字符（插件按单行编码推送）。</summary>
    static string Unescape(string s) => s.IndexOf('\\') < 0
        ? s
        : s.Replace("\\r\\n", "\n").Replace("\\n", "\n").Replace("\\r", "\n").Replace("\\t", "\t");

    internal static bool IsRequestLine(string line)
    {
        var sp = line.IndexOf(' ');
        if (sp <= 0) return false;
        var method = line[..sp];
        if (method is not ("GET" or "POST" or "PUT" or "HEAD" or "OPTIONS" or "DELETE" or "PATCH")) return false;
        return line.Contains(" HTTP/", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 去重 + 过滤 + Cookie 合并。
    /// 同名头保留最后一份（抓包时浏览器可能先发预检再发正式请求）；Cookie 例外 ——
    /// 多条要按 cookie 名合并，直接覆盖会丢登录态。
    /// </summary>
    static List<string> Normalize(List<string> headers)
    {
        var order = new List<string>();
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var cookies = new List<string>();

        foreach (var h in headers)
        {
            var i = h.IndexOf(':');
            if (i <= 0) continue;
            var k = h[..i].Trim();
            var v = h[(i + 1)..].Trim();
            if (k.Length == 0 || v.Length == 0) continue;
            if (!IsHeaderName(k)) continue;               // 第三段写成 URL 之类时，别造出 "https: //…" 这种假头
            if (k.StartsWith(':')) continue;
            if (NotForwardable.Contains(k)) continue;
            if (k.Equals("Cookie", StringComparison.OrdinalIgnoreCase)) { cookies.Add(v); continue; }
            if (!map.ContainsKey(k)) order.Add(k);
            map[k] = v;
        }

        var result = new List<string>(order.Count + 1);
        if (cookies.Count > 0) result.Add("Cookie: " + MergeCookies(cookies));
        foreach (var k in order) result.Add($"{k}: {map[k]}");
        return result;
    }

    /// <summary>合法头名（RFC 7230 token 的实用子集）：字母数字与 <c>- _ .</c>。</summary>
    static bool IsHeaderName(string name)
    {
        if (name.Length == 0 || name.Length > 64) return false;
        foreach (var c in name)
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.')) return false;
        return true;
    }

    /// <summary>把多份 Cookie 头按名合并：后出现的同名 cookie 覆盖前面的值。</summary>
    static string MergeCookies(List<string> values)
    {
        var order = new List<string>();
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var v in values)
            foreach (var part in v.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var p = part.Trim();
                if (p.Length == 0) continue;
                var eq = p.IndexOf('=');
                var name = eq > 0 ? p[..eq].Trim() : p;
                if (!map.ContainsKey(name)) order.Add(name);
                map[name] = p;
            }
        return string.Join("; ", order.Select(n => map[n]));
    }
}

/// <summary>
/// PATH 探测：进程 PATH → 注册表 PATH，并自动补 .exe。
/// <para>
/// 为什么单独成类：MainForm 与 Engine 原先各写了一份 —— MainForm 走注册表兜底，
/// Engine 只读进程 PATH。于是会出现「状态栏 yt-dlp 亮点着、点开始下载却说未找到」这种自相矛盾，
/// 根因就是同一件事有两份实现。现在两边都走这里。
/// </para>
/// <para>
/// 为什么必须查注册表：进程 PATH 是"登录时"从注册表拷贝的快照。用户新装了工具、
/// 往 PATH 里加了目录后，已经开着的 Explorer 仍然是旧环境 —— 从桌面快捷方式启动的程序
/// 继承的也是这份旧 PATH，于是"明明装了、明明在 PATH 里"却探测不到。
/// </para>
/// </summary>
internal static class PathProbe
{
    /// <summary>进程 PATH + 注册表 PATH 都查一遍。</summary>
    public static string? Find(string name) => FindOnProcessPath(name) ?? FindInRegistryPath(name);

    public static bool Exists(string name) => Find(name) is not null;

    public static string? FindOnProcessPath(string name)
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path)) return null;
        return Search(Environment.ExpandEnvironmentVariables(path)
                               .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries), name);
    }

    /// <summary>从注册表的机器级 / 用户级 PATH 里找。</summary>
    public static string? FindInRegistryPath(string name)
    {
        foreach (var (hive, sub) in new (Microsoft.Win32.RegistryKey, string)[]
                 {
                     (Microsoft.Win32.Registry.LocalMachine,
                      @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment"),
                     (Microsoft.Win32.Registry.CurrentUser, "Environment"),
                 })
        {
            try
            {
                using var key = hive.OpenSubKey(sub);
                if (key?.GetValue("Path") is not string raw || raw.Length == 0) continue;
                var expanded = Environment.ExpandEnvironmentVariables(raw);
                var hit = Search(expanded.Split(';', StringSplitOptions.RemoveEmptyEntries), name);
                if (hit is not null) return hit;
            }
            catch { }
        }
        return null;
    }

    /// <summary>
    /// 在目录里找文件。Windows 上 File.Exists 不做 PATHEXT 解析，
    /// 没带扩展名的名字（例如 "ffmpeg"）必须自己补 .exe，否则恒为 false。
    /// </summary>
    static string? Search(string[] dirs, string name)
    {
        // 原样优先，再补 .exe：避免误判同名无扩展名文件
        var names = Path.HasExtension(name) ? new[] { name } : new[] { name, name + ".exe" };
        foreach (var dir in dirs)
        {
            var t = dir.Trim().Trim('"');
            if (t.Length == 0) continue;
            foreach (var n in names)
            {
                try
                {
                    var full = Path.Combine(t, n);
                    if (File.Exists(full)) return full;
                }
                catch { }
            }
        }
        return null;
    }
}

/// <summary>保存目录里的成品 / 中间产物识别。</summary>
internal static class Outputs
{
    /// <summary>
    /// 找出该任务**已经下载完成**的成品路径，找不到返回 null。
    /// 不看 mtime，只看是否已落盘且不是中间产物，也不是 yt-dlp 的单流文件。
    /// </summary>
    public static string? FindFinished(string workDir, string name, IReadOnlyList<string> siblingNames)
    {
        if (string.IsNullOrEmpty(workDir) || string.IsNullOrEmpty(name) || !Directory.Exists(workDir))
            return null;

        var validExts = Naming.VideoExts.Concat(Naming.AudioExts).ToArray();
        // 只关心比自己长的名字：更短的本就是自己的前缀匹配
        var longer = siblingNames.Where(n => n.Length > name.Length).ToArray();

        string[] entries;
        try { entries = Directory.GetFiles(workDir); }
        catch { return null; }

        var hits = new List<string>();
        foreach (var full in entries)
        {
            var f = Path.GetFileName(full);
            var low = f.ToLowerInvariant();
            if (!validExts.Any(e => low.EndsWith(e, StringComparison.Ordinal))) continue;
            if (Naming.IsTempOutput(f)) continue;
            if (!Naming.Matches(f, name)) continue;
            if (Naming.IsPartialStream(f, name)) continue;
            // 别抢兄弟任务的文件（队列里有「S01E01」和「S01E01 4K」时）
            if (longer.Any(s => Naming.Matches(f, s))) continue;
            try { if (new FileInfo(full).Length <= 0) continue; }
            catch { continue; }
            hits.Add(full);
        }
        if (hits.Count == 0) return null;

        // 优先「去掉扩展名后正好等于任务名」，其次视频，最后多余字符最少
        return hits.OrderBy(p => Rank(p, name)).First();
    }

    static (int Exact, int Video, int Extra) Rank(string path, string name)
    {
        var file = Path.GetFileName(path);
        var baseName = Path.GetFileNameWithoutExtension(file);
        var exact = string.Equals(baseName, name, StringComparison.OrdinalIgnoreCase) ? 0 : 1;
        var video = Naming.VideoExts.Any(e => file.ToLowerInvariant().EndsWith(e, StringComparison.Ordinal)) ? 0 : 1;
        return (exact, video, baseName.Length - name.Length);
    }

    /// <summary>任务成品是否已落盘（可选按起始时间过滤，避免认成上次残留）。</summary>
    public static bool Exists(string workDir, string saveName, DateTime? startedAt = null)
    {
        if (string.IsNullOrEmpty(workDir) || string.IsNullOrEmpty(saveName) || !Directory.Exists(workDir))
            return false;
        var validExts = Naming.VideoExts.Concat(Naming.AudioExts).ToArray();
        try
        {
            foreach (var full in Directory.GetFiles(workDir))
            {
                var f = Path.GetFileName(full);
                if (!Naming.Matches(f, saveName)) continue;
                if (!validExts.Any(e => f.ToLowerInvariant().EndsWith(e, StringComparison.Ordinal))) continue;
                // -frag12.mp4 / *.part.tmp 等中间产物即使非零长度也不是成品，
                // 忽略它们会把「下载中断」误判为完成，并被 SkipExisting 永久跳过。
                if (Naming.IsTempOutput(f)) continue;
                // 分离的音视频流不是成品，合流失败时不能算成功
                if (Naming.IsPartialStream(f, saveName)) continue;
                var fi = new FileInfo(full);
                if (!fi.Exists || fi.Length <= 0) continue;
                // 只认本次任务开始之后写入的文件
                if (startedAt is not null && fi.LastWriteTime < startedAt.Value.AddSeconds(-2)) continue;
                return true;
            }
        }
        catch { }
        return false;
    }

    /// <summary>列出 yt-dlp 的单流残留（有流文件、却没有合流成品 = 合流失败）。</summary>
    public static List<string> FindPartialStreams(string workDir, string name)
    {
        var outp = new List<string>();
        if (string.IsNullOrEmpty(workDir) || string.IsNullOrEmpty(name) || !Directory.Exists(workDir))
            return outp;
        try
        {
            foreach (var full in Directory.GetFiles(workDir))
            {
                var f = Path.GetFileName(full);
                if (!Naming.IsPartialStream(f, name)) continue;
                try { if (new FileInfo(full).Length > 0) outp.Add(f); }
                catch { }
            }
        }
        catch { }
        return outp;
    }

    /// <summary>清理结果：删掉几个文件、释放多少字节。</summary>
    public readonly record struct CleanResult(int Removed, long Bytes);

    /// <summary>
    /// 「清空全部任务」的清理结果：临时文件 / 临时目录 / 缓存目录各删了多少，一共释放多少字节，
    /// 有几个因为被占用没删掉。
    /// </summary>
    public readonly record struct PurgeStats(int Files, int Dirs, long Bytes, int Failed)
    {
        public static PurgeStats operator +(PurgeStats a, PurgeStats b) =>
            new(a.Files + b.Files, a.Dirs + b.Dirs, a.Bytes + b.Bytes, a.Failed + b.Failed);
    }

    /// <summary>
    /// 清空队列时的现场清理：本批任务名下的 .part / -FragN、引擎的 .nm3u8dl-tmp、yt-dlp 私有缓存。
    /// <para>
    /// 只清队列不动现场，下次跑同名任务会踩两个坑：引擎把上次的半成品当「已有进度」复用，
    /// 卡在 0% 或者拼出坏文件；yt-dlp 缓存里过期的一次性地址被复用，直接 403。
    /// </para>
    /// 与 <see cref="CleanupStaleParts"/> 的区别：这里不做 2 秒年龄门槛，只在独占打开成功时删除，
    /// 因为调用前队列里的进程已经被 TerminateAll 杀干净了。
    /// </summary>
    public static PurgeStats PurgeTaskTemps(string workDir, IReadOnlyList<string> names)
    {
        var stats = new PurgeStats(0, 0, 0, 0);
        if (string.IsNullOrEmpty(workDir) || !Directory.Exists(workDir) || names.Count == 0) return stats;

        // 兄弟任务名要在删之前定格：边删边算会把已经删掉的自己算成「别人的文件」。
        // 逐个名字判断时必须把自己从兄弟里排除 —— 否则 IsOwnTempFile 会把「自己」当成
        // 同名兄弟任务（长度相等且 Matches），一个文件都不删。
        var all = names.Where(n => !string.IsNullOrEmpty(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        string[] files;
        try { files = Directory.GetFiles(workDir); } catch { return stats; }

        foreach (var full in files)
        {
            var f = Path.GetFileName(full);
            var mine = all.Any(n =>
                Naming.IsOwnTempFile(f, n, all.Where(x => !string.Equals(x, n, StringComparison.OrdinalIgnoreCase)).ToArray()));
            if (!mine) continue;

            long len = 0;
            try { len = new FileInfo(full).Length; } catch { }
            if (TryDeleteTemp(new FileInfo(full))) stats = stats with { Files = stats.Files + 1, Bytes = stats.Bytes + len };
            else stats = stats with { Failed = stats.Failed + 1 };
        }
        return stats;
    }

    /// <summary>递归删除一个目录，统计删掉的文件数与字节；目录本身也计入 <see cref="PurgeStats.Dirs"/>。</summary>
    public static PurgeStats PurgeDir(string dir) => DirStats(dir, delete: true);

    /// <summary>
    /// 统计（<paramref name="delete"/> = false）或删除一个目录的内容。
    /// 只统计时不改文件属性、不打开句柄，因此下载进行中也能安全扫一遍问用户「要不要清」。
    /// </summary>
    static PurgeStats DirStats(string dir, bool delete)
    {
        var stats = new PurgeStats(0, 0, 0, 0);
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return stats;
        try
        {
            foreach (var full in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
            {
                long len = 0;
                try { len = new FileInfo(full).Length; } catch { }
                if (!delete)
                {
                    stats = stats with { Files = stats.Files + 1, Bytes = stats.Bytes + len };
                    continue;
                }
                try
                {
                    File.SetAttributes(full, FileAttributes.Normal);
                    File.Delete(full);
                    stats = stats with { Files = stats.Files + 1, Bytes = stats.Bytes + len };
                }
                catch { stats = stats with { Failed = stats.Failed + 1 }; }
            }

            string[] subs;
            try { subs = Directory.GetDirectories(dir, "*", SearchOption.AllDirectories); }
            catch { subs = []; }

            if (!delete)
            {
                // 目录本身也算一个：.nm3u8dl-tmp 存在就说明有活干，哪怕里面是空的
                stats = stats with { Dirs = stats.Dirs + subs.Length + 1 };
                return stats;
            }

            // 自底向上删空目录，被占用的（正在被别的进程使用）留给下次
            foreach (var sub in subs.OrderByDescending(p => p.Length))
            {
                try { Directory.Delete(sub, false); stats = stats with { Dirs = stats.Dirs + 1 }; }
                catch { }
            }
            try { Directory.Delete(dir, false); stats = stats with { Dirs = stats.Dirs + 1 }; }
            catch { }
        }
        catch { }
        return stats;
    }

    /// <summary>「清除缓存」的预扫：只统计会删掉多少，不动任何文件。</summary>
    public static PurgeStats ScanOrphanTemps(string workDir) => PurgeOrphanTemps(workDir, delete: false);

    /// <summary>「清除缓存」：删掉保存目录里所有未完成的残留，再加上引擎与 yt-dlp 的临时目录。</summary>
    public static PurgeStats PurgeOrphanTemps(string workDir) => PurgeOrphanTemps(workDir, delete: true);

    /// <summary>
    /// 按文件名特征清理**未完成的残留**，不依赖任务名 —— 队列清空或任务从没加进来过时，
    /// 保存目录里照样会留下这些文件，靠任务名对照的 <see cref="PurgeTaskTemps"/> 一个都找不到。
    /// <para>
    /// 认的形态全部来自 <see cref="Naming.IsTempOutput"/>：<c>剧名.mp4.part</c>、
    /// <c>剧名.mp4.part-Frag42.part</c>、<c>剧名.mp4.part-Frag12</c>、<c>剧名.ytdl</c>、
    /// <c>.temp / .tmp / .download</c>。成品（.mp4/.mkv）与 <c>my-fragments.mp4</c> 这类
    /// 名字里带 frag 的正常文件不会被命中 —— 判定用的是 <c>-frag数字</c> 而不是子串。
    /// </para>
    /// 保存目录只扫顶层：子目录里的东西是用户自己的，除非它是本程序的 .nm3u8dl-tmp。
    /// </summary>
    static PurgeStats PurgeOrphanTemps(string workDir, bool delete)
    {
        var stats = new PurgeStats(0, 0, 0, 0);
        if (string.IsNullOrEmpty(workDir)) return stats;

        if (Directory.Exists(workDir))
        {
            string[] files;
            try { files = Directory.GetFiles(workDir); } catch { files = []; }

            foreach (var full in files)
            {
                if (!Naming.IsTempOutput(Path.GetFileName(full))) continue;
                var fi = new FileInfo(full);
                long len = 0;
                try { len = fi.Length; } catch { }

                if (!delete)
                {
                    stats = stats with { Files = stats.Files + 1, Bytes = stats.Bytes + len };
                    continue;
                }
                if (TryDeleteTemp(fi)) stats = stats with { Files = stats.Files + 1, Bytes = stats.Bytes + len };
                else stats = stats with { Failed = stats.Failed + 1 };
            }
        }

        stats += DirStats(Engine.TempDirOf(workDir), delete);
        stats += DirStats(AppPaths.YtDlpCacheDir, delete);
        return stats;
    }

    /// <summary>清空队列时的完整清理：任务临时文件 + 引擎临时目录 + yt-dlp 私有缓存。</summary>
    public static PurgeStats PurgeAll(string workDir, IReadOnlyList<string> names)
    {
        var stats = PurgeTaskTemps(workDir, names);
        if (!string.IsNullOrEmpty(workDir))
            stats += PurgeDir(Engine.TempDirOf(workDir));
        stats += PurgeDir(AppPaths.YtDlpCacheDir);
        return stats;
    }

    // 跳过/完成后清理时，至少放过刚创建 2 秒内的临时文件：
    // 重启队列时上一批进程可能还没完全退出，太新的 .part 仍有句柄。
    const int MinPartAgeSeconds = 2;

    /// <summary>
    /// 成品已存在（跳过）或本次已成功时，清理该任务遗留的 .part / 分片临时文件。
    /// 与旧实现的区别：
    ///   - 只删「任务名.xxx」与「任务名-FragN」两种自己的形态，不再误删「任务名 4K.part」；
    ///   - 显式排除队列里名字更长的兄弟任务；
    ///   - 不再用固定的 10 秒年龄门槛，而是用独占打开探测文件是否还被写；
    ///   - 返回删除数量与释放字节，日志能说清清理了什么。
    /// </summary>
    public static CleanResult CleanupStaleParts(string workDir, string name, IReadOnlyList<string>? siblingNames = null)
    {
        if (string.IsNullOrEmpty(workDir) || string.IsNullOrEmpty(name) || !Directory.Exists(workDir))
            return default;

        var removed = 0;
        long bytes = 0;
        var nowUtc = DateTime.UtcNow;
        try
        {
            foreach (var full in Directory.GetFiles(workDir))
            {
                var f = Path.GetFileName(full);
                if (!Naming.IsOwnTempFile(f, name, siblingNames)) continue;

                FileInfo fi;
                try { fi = new FileInfo(full); } catch { continue; }
                if (!fi.Exists) continue;

                // 太新的文件可能正是刚启动的另一进程写出来的
                if ((nowUtc - fi.LastWriteTimeUtc).TotalSeconds < MinPartAgeSeconds) continue;

                var len = fi.Length;
                if (!TryDeleteTemp(fi)) continue;
                removed++;
                bytes += len;
            }
        }
        catch { }
        return new CleanResult(removed, bytes);
    }

    /// <summary>
    /// 删除临时文件前先独占打开一次：能拿到 FileShare.None 说明没有别的进程在写；
    /// 杀软/索引器短暂占用时重试 3 次，仍失败就留给下次，绝不强行删正在写的分片。
    /// </summary>
    static bool TryDeleteTemp(FileInfo fi)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                using (new FileStream(fi.FullName, FileMode.Open, FileAccess.ReadWrite, FileShare.None, 1,
                                      FileOptions.None))
                { }
                fi.Delete();
                return true;
            }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
            catch (IOException) { Thread.Sleep(150); }
            catch (UnauthorizedAccessException) { return false; }
        }
        return false;
    }

    /// <summary>
    /// 重试前清理该任务自己的临时文件（.part / .ytdl / 分片缓存等），不留年龄限制。
    /// 重拉播放列表后分片地址（时效签名）会变，沿用上一次的残留会让 yt-dlp 接着用旧签名下载。
    /// 只删「任务名 + . 开头」的文件，避免误伤兄弟任务（如「任务A 4K」）。
    /// </summary>
    public static int CleanupTaskTemps(string workDir, string name, IReadOnlyList<string>? siblingNames = null)
    {
        if (string.IsNullOrEmpty(workDir) || string.IsNullOrEmpty(name) || !Directory.Exists(workDir))
            return 0;
        var removed = 0;
        try
        {
            foreach (var full in Directory.GetFiles(workDir))
            {
                var f = Path.GetFileName(full);
                // 只认「任务名.后缀」与「任务名-FragN」这种自己的文件；
                // 「任务A 4K.xxx」「任务A-4K.xxx」属于兄弟任务。
                if (!Naming.IsOwnTempFile(f, name, siblingNames)) continue;
                try { File.Delete(full); removed++; } catch { }
            }
        }
        catch { }
        return removed;
    }

    /// <summary>统计该任务名下所有媒体文件的总大小与数量。</summary>
    public static (long Size, int Count) OwnFilesSize(string workDir, string name,
                                                      IReadOnlyList<string>? siblingNames = null)
    {
        if (string.IsNullOrEmpty(workDir) || string.IsNullOrEmpty(name) || !Directory.Exists(workDir))
            return (0, 0);
        var longer = siblingNames?.Where(n => !string.IsNullOrEmpty(n) && n.Length > name.Length).ToArray() ?? [];
        (long Size, int Count) last = (0, 0);
        for (var attempt = 0; attempt < 5; attempt++)
        {
            long total = 0;
            var count = 0;
            try
            {
                var files = Directory.GetFiles(workDir);
                // 没有任何匹配文件时，后续轮询只会重复枚举同一目录，直接退出，
                // 避免每个失败任务都白等 1 秒并产生 5 次冗余 IO。
                if (files.Length == 0) return (0, 0);
                foreach (var full in files)
                {
                    var f = Path.GetFileName(full);
                    if (!Naming.Matches(f, name)) continue;
                    // 名字更长的兄弟任务优先：队列里的「剧集 4K」不能算进「剧集」的体积
                    if (longer.Any(s => Naming.Matches(f, s))) continue;
                    if (!Naming.MediaExts.Any(e => f.ToLowerInvariant().EndsWith(e, StringComparison.Ordinal))) continue;
                    // 分离的音视频流不是成品：合流失败时若算进来，UI 会显示一个虚高的体积/数量
                    if (Naming.IsTempOutput(f) || Naming.IsPartialStream(f, name)) continue;
                    try { total += new FileInfo(full).Length; count++; } catch { }
                }
                if (count == 0) return (0, 0);
            }
            catch { return (0, 0); }
            last = (total, count);
            if (total > 0) return last;
            Thread.Sleep(200);
        }
        return last;
    }

    /// <summary>
    /// 清掉下载过程在保存目录里留下的空临时目录（<see cref="Engine.TempDirName"/>）。
    /// RE 的 --del-after-done 只删目录里的文件，目录本身会留下；每个任务留一个空目录，
    /// 跑一段时间保存目录里就全是空壳。目录里还有别的任务在写时保持不动。
    /// </summary>
    public static void CleanupTmpDir(string workDir)
    {
        if (string.IsNullOrEmpty(workDir)) return;
        try
        {
            var dir = Engine.TempDirOf(workDir);
            if (!Directory.Exists(dir)) return;
            if (Directory.EnumerateFileSystemEntries(dir).Any()) return;   // 还有任务在用
            Directory.Delete(dir, false);
        }
        catch { }
    }

    /// <summary>在保存目录里找到与任务名匹配的成品文件（用于「定位文件位置」）。</summary>
    public static string? FindTaskFile(string workDir, string name)
    {
        if (string.IsNullOrEmpty(name) || !Directory.Exists(workDir)) return null;
        string[] entries;
        try { entries = Directory.GetFiles(workDir); } catch { return null; }

        var prefixHits = entries.Where(full =>
        {
            var f = Path.GetFileName(full);
            return Naming.MediaExts.Any(e => f.ToLowerInvariant().EndsWith(e, StringComparison.Ordinal))
                && Naming.Matches(f, name)
                && !Naming.IsTempOutput(f)
                && !Naming.IsPartialStream(f, name);
        }).ToList();
        if (prefixHits.Count > 0)
            // 「剧集.f137.mp4」这种分离流已排除；剩下按「去扩展名正好是任务名 → 视频 → 多余字符最少」挑，
            // 避免先枚举到 剧集.4K.mp4 就把它当成主成品。
            return prefixHits.OrderBy(full =>
            {
                var f = Path.GetFileName(full);
                var baseName = Path.GetFileNameWithoutExtension(f);
                var exact = string.Equals(baseName, name, StringComparison.OrdinalIgnoreCase) ? 0 : 1;
                var video = Naming.VideoExts.Any(e => f.ToLowerInvariant().EndsWith(e, StringComparison.Ordinal)) ? 0 : 1;
                return (exact, video, baseName.Length - name.Length);
            }).First();

        // 兜底：名字里包含任务名但不是标准输出模板的文件；同样排除临时文件与分离流
        var loose = entries.FirstOrDefault(full =>
        {
            var f = Path.GetFileName(full);
            return f.Contains(name, StringComparison.OrdinalIgnoreCase)
                && !Naming.IsTempOutput(f)
                && !Naming.IsPartialStream(f, name);
        });
        return loose;
    }
}
