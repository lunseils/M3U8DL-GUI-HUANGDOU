using System.Text.RegularExpressions;

namespace M3U8DL.Browser;

/// <summary>
/// 播放地址归一：把「解析器 / 中转壳」还原成真正的清单地址。
/// <para>
/// 为什么需要：苹果 CMS 一类的站常把真清单塞进一个中间页的参数里，
/// 例如 17RIP 的播放页有两层 —— <c>player_aaaa.url</c> 是直链
/// <c>https://hsm3.…/index.m3u8</c>，而播放器 iframe 的 src 是
/// <c>https://jx.bfhsck.com/m3u8/?url=https://hsm3.…/index.m3u8</c>。
/// 两个地址都「包含 .m3u8」，正则一扫两条都会进来；但外层那个是人看的播放页
/// （返回 text/html），下载器拿去请求只会得到一页 HTML —— 于是「抓到地址了，
/// 却下载失败」。归一放在入库前，能保证结果表里每一条都是真的清单。
/// </para>
/// <para>
/// 只做「解一层壳」，不猜测、不拼地址：解不出来就返回空串，由调用方丢掉。
/// 宁可少一条，也不要留一条下载必败的死链。
/// </para>
/// </summary>
internal static class PlayerUrl
{
    /// <summary>外壳页常用的参数名（按优先级）。</summary>
    static readonly string[] WrapKeys = ["url", "u", "m3u8", "hls", "src", "v", "vid", "link", "target"];

    static readonly Regex MediaPath = new(@"\.(?:m3u8|mpd|mp4)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>这个地址本身就是可直接下载的媒体清单/文件（看路径后缀，不看查询串）。</summary>
    public static bool IsMedia(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return false;
        if (u.Scheme is not ("http" or "https")) return false;
        return MediaPath.IsMatch(u.AbsolutePath);
    }

    /// <summary>
    /// 归一：已经是媒体地址就原样返回；是外壳就解出内层地址；解不出来返回空串。
    /// <para>最多解三层（见过「解析器 → 中转 → 清单」的站），避免自引用死循环。</para>
    /// </summary>
    public static string Normalize(string? url, int depth = 0)
    {
        var s = (url ?? "").Trim().Trim('"', '\'', '\\');
        if (s.Length == 0) return "";
        // 协议相对：//host/path → https:
        if (s.StartsWith("//", StringComparison.Ordinal)) s = "https:" + s;
        if (IsMedia(s)) return s;
        if (depth >= 3) return "";

        if (!Uri.TryCreate(s, UriKind.Absolute, out var u)) return "";
        var q = u.Query;
        if (q.Length <= 1) return "";

        string? best = null;
        foreach (var key in WrapKeys)
        {
            var val = QueryValue(q, key);
            if (val.Length == 0) continue;
            var inner = Normalize(val, depth + 1);
            if (inner.Length == 0) continue;
            // 优先取「看起来就是清单」的那个；同一层出现多个时取第一个可用的
            best = inner;
            break;
        }
        return best ?? "";
    }

    static string QueryValue(string query, string key)
    {
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var i = pair.IndexOf('=');
            if (i <= 0) continue;
            if (!pair.AsSpan(0, i).Equals(key, StringComparison.OrdinalIgnoreCase)) continue;
            var raw = pair[(i + 1)..];
            // 内层地址可能是 URL 编码的（%3A%2F%2F…），也可能被再套一层转义
            raw = Uri.UnescapeDataString(raw.Replace("\\/", "/"));
            if (raw.Length > 0 && !raw.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                                && !raw.StartsWith("//", StringComparison.Ordinal))
            {
                // 少数中转把内层地址只写域名（缺 scheme）
                raw = raw.Contains("://", StringComparison.Ordinal) ? raw : "";
            }
            if (raw.Length > 0) return raw;
        }
        return "";
    }
}
