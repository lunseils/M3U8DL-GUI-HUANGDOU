using System.Globalization;

namespace M3U8DL;

/// <summary>
/// 任务请求头的「媒体作用域」处理。
/// 任务行里的 <c>Origin</c> 是播放页的来源（例如 cloudfront 页面），很多任务会原样交给
/// RE / yt-dlp，而引擎会把它带到所有 KEY、分片请求上。KEY 和分片常在另一个 CDN 域名，
/// 跨域 Origin 会被 CDN 直接判 403（实测同一个 KEY：带 Origin 403，去掉 Origin 200）。
/// 这里只在 Origin 的 host 与媒体 URL 的 host 不一致时剥离 Origin；同源保留。
/// </summary>
internal static class HeaderScope
{
    public sealed record Scoped(List<string> Headers, string? Note);

    public static Scoped ForMedia(string url, IReadOnlyList<string> headers)
    {
        var kept = headers.Where(h => !string.IsNullOrWhiteSpace(h)).ToList();
        var origins = kept.Where(IsOrigin).ToList();
        if (origins.Count == 0) return new Scoped(kept, null);

        var targetHost = HostOf(url);
        var originHost = OriginHost(origins[0]);
        if (targetHost.Length == 0 || originHost.Length == 0) return new Scoped(kept, null);

        if (string.Equals(targetHost, originHost, StringComparison.OrdinalIgnoreCase))
            return new Scoped(kept, null);

        kept.RemoveAll(IsOrigin);
        return new Scoped(kept,
            $"Origin 与媒体域名不同（Origin: {originHost} ≠ 媒体: {targetHost}），" +
            "已从请求头中移除 Origin，避免 KEY/分片 CDN 因跨域来源返回 403。");
    }

    static bool IsOrigin(string header)
    {
        var colon = header.IndexOf(':');
        return colon > 0 && header[..colon].Trim().Equals("Origin", StringComparison.OrdinalIgnoreCase);
    }

    static string OriginHost(string header)
    {
        var colon = header.IndexOf(':');
        if (colon <= 0) return "";
        var value = header[(colon + 1)..].Trim();
        return HostOf(value);
    }

    static string HostOf(string url)
    {
        try { return new Uri(url, UriKind.Absolute).Host; }
        catch { return ""; }
    }
}
