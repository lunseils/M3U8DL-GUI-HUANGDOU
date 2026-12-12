using System.Security.Cryptography;
using System.Text;

namespace M3U8DL;

/// <summary>
/// 把任务行里的 <c>Cookie:</c> 请求头转成 yt-dlp 能用的 Netscape cookiejar。
/// <para>
/// 程序不再提供「Cookie 文件 / 浏览器 Cookie」这类全局设置：Cookie 的唯一来源是任务行
/// （<c>name#url#完整请求</c> 第三段里的 <c>Cookie:</c> 头），复制任务、改任务、删任务
/// 都会连带改掉 Cookie，不会出现「设置里勾了浏览器 Cookie、任务行又带一份」的互相覆盖。
/// </para>
/// <para>
/// 为什么不能只把 Cookie 当 <c>--add-header</c> 传：yt-dlp 的请求头只作用于播放列表域名，
/// HLS 的 KEY 与分片通常在另一个 CDN 域名上，拿不到登录态就是 403 / 解密失败。
/// 写成 cookiejar 后 yt-dlp 会按域名作用域自动附带，含子域与父域。
/// </para>
/// </summary>
internal static class CookieJar
{
    /// <summary>临时 cookiejar 目录：%APPDATA%\NM3U8DL_GUI\cookies。</summary>
    public static string Dir => Path.Combine(AppPaths.ConfigDir, "cookies");

    /// <summary>
    /// 从任务行 Cookie 值生成 cookiejar，返回文件路径；没有可用 Cookie 或地址无效返回 null。
    /// 同样的「域名 + Cookie」会命中同一个文件名，重复任务不会堆积文件。
    /// </summary>
    public static string? Write(string url, string? cookieHeaderValue)
    {
        var pairs = ParsePairs(cookieHeaderValue);
        if (pairs.Count == 0) return null;

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        var host = uri.Host;
        if (string.IsNullOrEmpty(host)) return null;

        var secure = uri.Scheme == Uri.UriSchemeHttps;
        var lines = new List<string>
        {
            "# Netscape HTTP Cookie File",
            "# 由 M3U8DL 从任务行 Cookie 生成，仅用于本次下载",
            "",
        };
        foreach (var domain in Domains(host))
            foreach (var (name, value) in pairs)
                lines.Add(string.Join('\t',
                    domain,
                    domain.StartsWith('.') ? "TRUE" : "FALSE",
                    "/",
                    secure ? "TRUE" : "FALSE",
                    Expiry,
                    name,
                    value));

        try
        {
            Directory.CreateDirectory(Dir);
            ConfigGuard.Harden(Dir);
            var path = Path.Combine(Dir, Key(host, cookieHeaderValue!) + ".txt");
            File.WriteAllLines(path, lines, new UTF8Encoding(false));
            return path;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>解析 <c>a=1; b=2</c>；忽略没有等号或名字为空的对。</summary>
    internal static List<(string Name, string Value)> ParsePairs(string? value)
    {
        var list = new List<(string, string)>();
        if (string.IsNullOrWhiteSpace(value)) return list;
        foreach (var raw in value.Split(';'))
        {
            var item = raw.Trim();
            if (item.Length == 0) continue;
            var eq = item.IndexOf('=');
            if (eq <= 0) continue;
            var name = item[..eq].Trim();
            var val = item[(eq + 1)..].Trim();
            if (name.Length == 0) continue;
            // Cookie 名里不可能出现制表符 / 换行，出现就说明行数据被污染了，跳过而不是写出坏文件
            if (name.Any(ch => ch is '\t' or '\r' or '\n') || val.Any(ch => ch is '\t' or '\r' or '\n'))
                continue;
            list.Add((name, val));
        }
        return list;
    }

    /// <summary>
    /// Cookie 要覆盖的域名：请求主机本身 + 可注册父域（带前导点，表示包含子域）。
    /// KEY / 分片常在 cdn.example.com 或 example.com 上，只写主机名会漏掉。
    /// </summary>
    internal static IEnumerable<string> Domains(string host)
    {
        yield return host;

        if (System.Net.IPAddress.TryParse(host, out _)) yield break;   // IP 没有父子域可言

        var parent = ParentDomain(host);
        if (parent is not null && !string.Equals(parent, host, StringComparison.OrdinalIgnoreCase))
        {
            yield return "." + parent;
            yield break;
        }

        // 两级域名（example.com）本身就是可注册域，ParentDomain 会按「已经是父域」返回 null。
        // 但 cdn.example.com 这类子域同样要带上 Cookie —— 只写 example.com 时 cookiejar 的
        // domain 匹配不含子域，表现为 CDN 上的 KEY / 分片 403 或解密失败。补一条带前导点的父域。
        // 单标签主机（localhost）与 IP 不走这里，避免生成 ".localhost" 这种无意义条目。
        if (host.Count(c => c == '.') == 1)
            yield return "." + host;
    }

    // 常见二级后缀：只取最后两段会把 example.co.uk 变成 co.uk，反而把 Cookie 发给全英国站点。
    static readonly HashSet<string> SecondLevel = new(StringComparer.OrdinalIgnoreCase)
    {
        "co.uk", "org.uk", "ac.uk", "gov.uk", "co.jp", "ne.jp", "or.jp",
        "com.cn", "net.cn", "org.cn", "gov.cn", "com.hk", "com.tw",
        "com.au", "net.au", "co.nz", "com.br", "com.mx", "co.kr", "co.in",
    };

    static string? ParentDomain(string host)
    {
        if (System.Net.IPAddress.TryParse(host, out _)) return null;   // IP 没有父域
        var labels = host.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (labels.Length < 3) return null;                            // example.com 本身已经是父域
        var lastTwo = labels[^2] + "." + labels[^1];
        var take = SecondLevel.Contains(lastTwo) ? 3 : 2;
        if (labels.Length < take) return null;
        return string.Join('.', labels[^take..]);
    }

    /// <summary>Unix 秒。Cookie 本来多为会话级，这里给 30 天，避免 yt-dlp 把它当过期 Cookie 丢掉。</summary>
    static string Expiry => DateTimeOffset.UtcNow.AddDays(30).ToUnixTimeSeconds().ToString();

    static string Key(string host, string cookieValue)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(host + "\n" + cookieValue));
        return Convert.ToHexString(bytes, 0, 8).ToLowerInvariant();
    }

    /// <summary>清理上次运行留下的 cookiejar（里面就是凭据，不该长期留在磁盘上）。</summary>
    public static void CleanAll()
    {
        try
        {
            if (!Directory.Exists(Dir)) return;
            foreach (var f in Directory.GetFiles(Dir, "*.txt"))
                try { File.Delete(f); } catch { }
        }
        catch { }
    }

    /// <summary>删除单个 cookiejar（任务结束即删）。</summary>
    public static void Remove(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
