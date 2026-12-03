using System.Text.RegularExpressions;

namespace M3U8DL;

/// <summary>
/// 一个可用的 yt-dlp impersonate 目标（来自 <c>yt-dlp --list-impersonate-targets</c>）。
/// 形如 <c>Chrome-133  Macos-15  curl_cffi</c>；传给 <c>--impersonate</c> 时写作
/// <c>chrome-133:macos-15</c>。
/// </summary>
internal sealed record ImpersonateTarget(string Client, string Family, int[] Version, string Os)
{
    public int Major => Version.Length > 0 ? Version[0] : 0;

    /// <summary>yt-dlp 接受的完整写法：client:os（大小写不敏感，这里统一小写）。</summary>
    public string Spec => $"{Client.ToLowerInvariant()}:{Os.ToLowerInvariant()}";
}

/// <summary>从任务请求头的 User-Agent 提取出来的身份特征。</summary>
internal readonly record struct UaIdentity(string Family, int? Major, string? Platform);

/// <summary>
/// yt-dlp 的 TLS/HTTP2 指纹模拟（impersonate）辅助。
/// <para>
/// 参考 Ghost-Downloader-3 的 <c>app/client.py</c>（wreq 版）：它不是简单写死一个
/// <c>chrome</c>，而是
/// <list type="number">
/// <item>从来源 User-Agent 解析浏览器家族 / 主版本 / 平台；</item>
/// <item>枚举本机实际可用的模拟身份（curl_cffi 提供哪些 profile）；</item>
/// <item>挑同家族、同平台、版本不超过 UA 主版本的最新一个；</item>
/// <item>模拟开启时丢掉用户自带的 <c>sec-ch-ua</c>，避免和模拟身份自带的 Client Hints 打架。</item>
/// </list>
/// 搬到这里后，UA 写 Firefox/Safari 的任务不会再被强行套 Chrome 指纹；UA 写 Android 的
/// 也能选到 Android 版 Chrome，而不是桌面 Chrome。
/// </para>
/// </summary>
internal static class Fingerprint
{
    static readonly Regex ReTargetRow = new(@"^\s*([A-Za-z]+)-([0-9][0-9.]*)\s{2,}([A-Za-z]+-[0-9.]+)\s{2,}\S",
                                          RegexOptions.Compiled);

    /// <summary>解析 <c>--list-impersonate-targets</summary> 的表格输出；无法识别返回空表。</summary>
    public static List<ImpersonateTarget> ParseTargets(string? output)
    {
        var list = new List<ImpersonateTarget>();
        if (string.IsNullOrWhiteSpace(output)) return list;
        foreach (var raw in output.Split('\n'))
        {
            var m = ReTargetRow.Match(raw.TrimEnd('\r'));
            if (!m.Success) continue;
            var client = m.Groups[1].Value + "-" + m.Groups[2].Value;
            var family = m.Groups[1].Value.ToLowerInvariant();
            var version = ParseVersion(m.Groups[2].Value);
            if (version.Length == 0) continue;
            list.Add(new ImpersonateTarget(client, family, version, m.Groups[3].Value));
        }
        return list;
    }

    static int[] ParseVersion(string text)
    {
        try
        {
            return text.Split('.').Select(int.Parse).ToArray();
        }
        catch
        {
            return [];
        }
    }

    /// <summary>
    /// 从 User-Agent 判断浏览器家族 / 主版本 / 平台。识别不了返回 null。
    /// 顺序很关键：Edge / Opera / 国产壳浏览器都带 Chrome/ 字样，必须先于 Chrome 判断；
    /// 移动端 Chrome 用 CriOS/、Firefox 用 FxiOS/、Edge 用 EdgiOS/·EdgA/，这些都不能漏。
    /// </summary>
    public static UaIdentity? ParseUa(string? ua)
    {
        if (string.IsNullOrWhiteSpace(ua)) return null;

        string? family = null;
        var major = (int?)null;
        foreach (var (fam, pattern) in new (string, string)[]
                 {
                     ("edge", @"Edg(?:e|A|iOS)?/(\d+)"),
                     ("opera", @"OPR/(\d+)"),
                     ("firefox", @"(?:Firefox|FxiOS)/(\d+)"),
                     ("chrome", @"(?:Chrome|CriOS)/(\d+)"),
                     ("safari", @"Version/(\d+).+Safari/"),
                 })
        {
            var m = Regex.Match(ua, pattern, RegexOptions.IgnoreCase);
            if (!m.Success) continue;
            family = fam;
            major = int.TryParse(m.Groups[1].Value, out var v) ? v : null;
            break;
        }
        if (family is null) return null;

        var platform = PlatformOf(ua);
        // Opera / Vivaldi / Yandex / 三星浏览器没有独立的 curl_cffi 目标，统一按 Chromium 处理
        if (family == "opera") family = "chrome";
        return new UaIdentity(family, major, platform);
    }

    static string? PlatformOf(string ua)
    {
        if (ua.Contains("Android", StringComparison.OrdinalIgnoreCase)) return "android";
        if (ua.Contains("iPhone", StringComparison.OrdinalIgnoreCase)
            || ua.Contains("iPad", StringComparison.OrdinalIgnoreCase)
            || ua.Contains("iPod", StringComparison.OrdinalIgnoreCase)) return "ios";
        if (ua.Contains("Windows", StringComparison.OrdinalIgnoreCase)) return "windows";
        if (ua.Contains("Mac OS X", StringComparison.OrdinalIgnoreCase)
            || ua.Contains("Macintosh", StringComparison.OrdinalIgnoreCase)) return "macos";
        if (ua.Contains("Linux", StringComparison.OrdinalIgnoreCase)) return "linux";
        return null;
    }

    /// <summary>
    /// 选一个最贴近任务 UA 的 impersonate 目标。
    /// <paramref name="available"/> 为 null（未探测 / 探测失败）时只给家族名（如 <c>chrome</c>）；
    /// 为空表（探测成功但 curl_cffi 没装）时返回 null，表示这次不要 impersonate。
    /// </summary>
    public static string? ChooseTarget(string? ua, IReadOnlyList<ImpersonateTarget>? available)
        => Candidates(ua, available, ImpersonateMode.Auto).FirstOrDefault();

    /// <summary>
    /// 按策略给出**有序候选**，供引擎逐个尝试：
    /// <list type="number">
    /// <item>同家族 + 同平台 + 版本不超过 UA 主版本的最新目标（最自然的身份）；</item>
    /// <item>同家族其它平台（站点只校验引擎，不校验平台时仍可用）；</item>
    /// <item>Chrome 最新目标（绝大多数站点只认 Chrome）。</item>
    /// </list>
    /// 返回空表表示「不要 impersonate」：策略关闭、或本机确实没有可用目标。
    /// </summary>
    public static List<string> Candidates(string? ua, IReadOnlyList<ImpersonateTarget>? available, ImpersonateMode mode)
    {
        var result = new List<string>();
        if (mode == ImpersonateMode.Off) return result;

        var id = ParseUa(ua);
        // 固定 Chrome 模式忽略 UA 家族，但仍用 UA 主版本避免选到比浏览器新的指纹
        var family = mode == ImpersonateMode.Chrome ? "chrome" : id?.Family ?? "chrome";

        // 未探测（老版本 / 超时）：只能给家族名，让 yt-dlp 自己挑该家族里的最新版
        if (available is null)
        {
            result.Add(family);
            if (family != "chrome") result.Add("chrome");
            return result;
        }
        if (available.Count == 0) return result;   // 缺 curl_cffi：带 --impersonate 必然失败

        void Add(string? spec)
        {
            if (spec is not null && !result.Contains(spec, StringComparer.OrdinalIgnoreCase))
                result.Add(spec);
        }

        Add(PickBest(family, id?.Major, id?.Platform, available));
        Add(PickBest("chrome", id?.Major, id?.Platform, available));
        return result;
    }

    static string? PickBest(string family, int? major, string? platform,
                            IReadOnlyList<ImpersonateTarget> available)
    {
        var famTargets = available.Where(t => t.Family == family).ToList();
        if (famTargets.Count == 0) return null;

        var samePlatform = platform is null
            ? []
            : famTargets.Where(t => t.Os.StartsWith(platform, StringComparison.OrdinalIgnoreCase)).ToList();
        var pool = samePlatform.Count > 0 ? samePlatform : famTargets;

        // 版本不超过 UA 主版本的最新一个；UA 主版本高于全部目标时取目标里最新的
        var notNewer = major is { } m ? pool.Where(t => t.Major <= m).ToList() : [];
        var best = notNewer.Count > 0 ? notNewer.MaxBy(t => t.Major) : pool.MaxBy(t => t.Major);
        return best?.Spec;
    }

    /// <summary>
    /// 按模拟目标生成与该身份一致的 User-Agent。
    /// <para>
    /// 为什么必须换 UA：TLS 指纹是 Chrome-136，UA 却写着 Chrome-120（或 <c>curl/8</c>），
    /// 这种自相矛盾比不模拟更容易被风控识别。目标里没有版本时返回 null，交给 yt-dlp 自己处理。
    /// </para>
    /// </summary>
    public static string? BuildUserAgent(string? spec)
    {
        if (string.IsNullOrWhiteSpace(spec)) return null;
        var parts = spec.Split(':', 2);
        var client = parts[0].Trim();
        var os = parts.Length > 1 ? parts[1].Trim() : "";

        var dash = client.LastIndexOf('-');
        var family = (dash > 0 ? client[..dash] : client).ToLowerInvariant();
        // 版本号可能是 136 / 17.0 两种写法：只取数字前缀，否则 "17.0" 会让 int.TryParse 失败
        var versionText = dash > 0 ? client[(dash + 1)..] : "";
        var digits = new string(versionText.TakeWhile(char.IsDigit).ToArray());
        var version = int.TryParse(digits, out var v) ? v : 0;
        if (version <= 0) return null;

        var osFamily = os.Split('-')[0].ToLowerInvariant();
        var platformToken = osFamily switch
        {
            "windows" => "Windows NT 10.0; Win64; x64",
            "macos" => "Macintosh; Intel Mac OS X 10_15_7",
            "linux" => "X11; Linux x86_64",
            "android" => "Linux; Android 14; Pixel 8",
            "ios" => "iPhone; CPU iPhone OS 17_0 like Mac OS X",
            _ => "Windows NT 10.0; Win64; x64",
        };
        var mobile = osFamily is "android" or "ios";

        return family switch
        {
            "firefox" => $"Mozilla/5.0 ({platformToken}; rv:{version}.0) Gecko/20100101 Firefox/{version}.0",
            "safari" => $"Mozilla/5.0 ({platformToken}) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/{version}.0 Safari/605.1.15",
            "edge" => $"Mozilla/5.0 ({platformToken}) AppleWebKit/537.36 (KHTML, like Gecko) " +
                      $"Chrome/{version}.0.0.0 Safari/537.36 Edg/{version}.0.0.0",
            _ => mobile && osFamily == "ios"
                ? $"Mozilla/5.0 ({platformToken}) AppleWebKit/605.1.15 (KHTML, like Gecko) " +
                  $"CriOS/{version}.0.0.0 Mobile/15E148 Safari/604.1"
                : $"Mozilla/5.0 ({platformToken}) AppleWebKit/537.36 (KHTML, like Gecko) " +
                  $"Chrome/{version}.0.0.0{(mobile ? " Mobile" : "")} Safari/537.36",
        };
    }

    /// <summary>Client Hint 头：模拟身份会自己生成，用户再传一份只会互相矛盾。</summary>
    public static bool IsClientHintHeader(string header)
    {
        var i = header.IndexOf(':');
        var name = (i > 0 ? header[..i] : header).Trim().ToLowerInvariant();
        return name.StartsWith("sec-ch-ua", StringComparison.Ordinal)
               || name is "sec-fetch-site" or "sec-fetch-mode" or "sec-fetch-dest";
    }

    /// <summary>从请求头列表里取 User-Agent 值。</summary>
    public static string? UserAgentOf(IReadOnlyList<string> headers)
    {
        for (var i = headers.Count - 1; i >= 0; i--)
        {
            var h = headers[i];
            if (h.Length < 11 || !h.StartsWith("User-Agent", StringComparison.OrdinalIgnoreCase)) continue;
            var colon = h.IndexOf(':');
            if (colon > 0) return h[(colon + 1)..].Trim();
        }
        return null;
    }
}
