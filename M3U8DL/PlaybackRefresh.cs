using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;

namespace M3U8DL;

/// <summary>
/// 短时「播放凭证」自愈。
///
/// <para>
/// 有些站点的 <c>/media/...</c> 清单地址不接受裸请求，必须先调站内播放接口，
/// 由接口下发一张几分钟就过期的 Cookie（实测柚子短剧：<c>eden_play_*</c> 15 分钟）。
/// 浏览器里播放没问题，但插件推送是「抓取那一刻」取的 Cookie —— 用户抓完剧、过十几分钟
/// 才开始下载时，凭证早已过期，于是每一集都是 403「播放凭证已过期」。
/// </para>
///
/// <para>
/// 插件侧救不了这件事：它只能在推送时补 Cookie，管不到之后的下载时刻。所以由下载器
/// 在真正请求清单之前，用任务行里已有的 Cookie（长期的就够，例如 <c>eden_account</c>）
/// 重新换一次凭证。接口是站点约定的，不猜：只对 <c>/media/{id}/{版本}/…master.m3u8</c>
/// 这种形态的地址、且同源 <c>/api/playback/{id}</c> 存在时才发这一次 POST。
/// </para>
///
/// <para>
/// 刷新失败（接口不存在、返回 4xx、没下发新 Cookie）一律返回 null，调用方保持原样继续 ——
/// 这只是一次机会，不能因为它让本来能下载的任务失败。
/// </para>
/// </summary>
internal static class PlaybackRefresh
{
    /// <summary>清单路径里的「作品 id」。只认 uuid 形态，避免把普通 CDN 路径误当播放接口。</summary>
    static readonly Regex ReMediaPath = new(
        @"^/media/([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})/[^/]+/(?:master|index|main|playlist)\.m3u8$",
        RegexOptions.Compiled);

    const int TimeoutMs = 10000;

    /// <summary>
    /// 共享的 HTTP 客户端。<b>不要每次请求都 <c>new HttpClient</c></b>：旧实现每刷新一条任务
    /// 就新建一套 handler + client，几百集下来是几百次「建连 → 关闭」，本机进入 TIME_WAIT
    /// 的连接成百上千，后面反而连不上（表现为「下载到一半忽然全部超时」）。
    /// 超时改由每次请求自己的 CancellationToken 控制，所以这里统一给无限超时。
    /// </summary>
    static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        // 自己管 Cookie：Set-Cookie 要能读到，交给 handler 存就看不见了
        UseCookies = false,
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromMilliseconds(Math.Min(TimeoutMs, 5000)),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    })
    { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>这类地址对应的播放凭证接口；不像就返回 null。</summary>
    public static string? EndpointFor(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return null;

        var vid = VideoIdOf(url);
        if (vid.Length == 0) return null;

        return $"{uri.Scheme}://{uri.Authority}/api/playback/{vid}?mode=mse&startup=1";
    }

    /// <summary>清单路径里的作品 id；路径不像 <c>/media/{uuid}/{版本}/…m3u8</c> 时返回空串。</summary>
    static string VideoIdOf(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return "";
        var m = ReMediaPath.Match(uri.AbsolutePath);
        return m.Success ? m.Groups[1].Value : "";
    }

    /// <summary>
    /// 用现有请求头里的 Cookie 换一张新凭证。
    /// <para>成功返回「替换了 Cookie 头的新请求头列表」；不需要/没换成返回 null。</para>
    /// </summary>
    public static async Task<IReadOnlyList<string>?> TryAsync(
        string url, IReadOnlyList<string> headers,
        Action<string> log, Action<string>? detail = null)
    {
        detail ??= _ => { };
        var primary = EndpointFor(url);
        if (primary is null) return null;

        var cookie = ValueOf(headers, "Cookie");
        if (cookie.Length == 0)
        {
            // 没有身份 Cookie 就换不出新凭证：这类站点的播放接口要求账户/访客会话
            detail("播放凭证刷新：任务行没有 Cookie，跳过（无法换取新凭证）");
            return null;
        }

        // 先按清单地址自己的 origin 换；换不到时再按 Referer 的 origin 试一次 ——
        // 有些站的任务行给的是 CDN 域名（清单确实在那里），而播放接口只在主站上。
        foreach (var endpoint in Candidates(url, headers))
        {
            var refreshed = await TryEndpointAsync(url, endpoint, headers, cookie, log, detail);
            if (refreshed is not null) return refreshed;
        }
        return null;
    }

    /// <summary>候选播放接口：清单 origin 优先，其次是 Referer 的 origin（两者不同才加）。</summary>
    static IEnumerable<string> Candidates(string url, IReadOnlyList<string> headers)
    {
        var mediaOrigin = OriginOf(url);
        var refererOrigin = OriginOf(ValueOf(headers, "Referer"));

        var vid = VideoIdOf(url);
        if (vid.Length == 0) yield break;

        yield return $"{mediaOrigin}/api/playback/{vid}?mode=mse&startup=1";
        if (refererOrigin.Length > 0 && !string.Equals(refererOrigin, mediaOrigin, StringComparison.OrdinalIgnoreCase))
            yield return $"{refererOrigin}/api/playback/{vid}?mode=mse&startup=1";
    }

    static async Task<IReadOnlyList<string>?> TryEndpointAsync(
        string url, string endpoint, IReadOnlyList<string> headers, string cookie,
        Action<string> log, Action<string> detail)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, endpoint);
            req.Content = new StringContent("{}", Encoding.UTF8, "application/json");
            ApplyHeaders(req, endpoint, headers, cookie);

            // 超时挂在本次请求上（共享 client 是无限超时），连接照旧复用
            using var cts = new CancellationTokenSource(TimeoutMs);
            using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            if (!resp.IsSuccessStatusCode)
            {
                detail($"播放凭证刷新：{endpoint} 返回 {(int)resp.StatusCode}，按原请求头继续");
                return null;
            }

            var fresh = ReadSetCookies(resp);
            if (fresh.Count == 0)
            {
                detail($"播放凭证刷新：{endpoint} 2xx 但没有下发 Cookie，按原请求头继续");
                return null;
            }

            var merged = Merge(cookie, fresh);
            if (merged == cookie)
            {
                detail("播放凭证刷新：下发的 Cookie 与任务行一致，无需替换");
                return null;
            }

            log($"🔑 播放凭证已刷新（用任务行 Cookie 换了 {fresh.Count} 项新凭证，避免清单 403）");
            return Replace(headers, merged);
        }
        catch (Exception e)
        {
            detail($"播放凭证刷新失败（忽略，按原请求头继续）：{e.GetType().Name} {e.Message}");
            return null;
        }
    }

    /// <summary>
    /// 只带「换凭证」需要的头：UA / Referer / Cookie，以及同源 Origin。
    /// <para>
    /// Origin 必须由我们自己定：任务行里的 Origin 可能是播放页站点（甚至是跨域 Origin，
    /// 会连带打到 KEY / 分片而被 CDN 判 403），而播放接口校验的是「请求来自本站」。
    /// 剥离跨域 Origin 的处理原在 HeaderScope 中，现已内联于下载侧，本方法只负责重新指定。
    /// </para>
    /// </summary>
    static void ApplyHeaders(HttpRequestMessage req, string mediaUrl, IReadOnlyList<string> headers, string cookie)
    {
        var ua = ValueOf(headers, "User-Agent");
        if (ua.Length > 0) req.Headers.TryAddWithoutValidation("User-Agent", ua);

        var referer = ValueOf(headers, "Referer");
        if (referer.Length > 0) req.Headers.TryAddWithoutValidation("Referer", referer);

        req.Headers.TryAddWithoutValidation("Origin", OriginOf(mediaUrl));
        req.Headers.TryAddWithoutValidation("Cookie", cookie);
    }

    static string OriginOf(string url)
    {
        try
        {
            var uri = new Uri(url, UriKind.Absolute);
            return $"{uri.Scheme}://{uri.Authority}";
        }
        catch { return ""; }
    }

    /// <summary>响应里 Set-Cookie 的 <c>name=value</c> 部分（丢掉 Path/Expires 等属性）。</summary>
    static List<string> ReadSetCookies(HttpResponseMessage resp)
    {
        var list = new List<string>();
        if (!resp.Headers.TryGetValues("Set-Cookie", out var raw)) return list;
        foreach (var item in raw)
        {
            var pair = item.Split(';', 2)[0].Trim();
            var eq = pair.IndexOf('=');
            if (eq <= 0 || eq == pair.Length - 1) continue;
            list.Add(pair);
        }
        return list;
    }

    /// <summary>按名字合并：新值覆盖旧的同名项，旧的独有项留在后面。</summary>
    internal static string Merge(string cookie, List<string> fresh)
    {
        var order = new List<string>();
        var map = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var part in cookie.Split(';'))
        {
            var pair = part.Trim();
            var eq = pair.IndexOf('=');
            if (eq <= 0) continue;
            var name = pair[..eq].Trim();
            if (name.Length == 0) continue;
            if (!map.ContainsKey(name)) order.Add(name);
            map[name] = pair[(eq + 1)..].Trim();
        }

        foreach (var part in fresh)
        {
            var eq = part.IndexOf('=');
            if (eq <= 0) continue;
            var name = part[..eq].Trim();
            if (name.Length == 0) continue;
            if (!map.ContainsKey(name)) order.Add(name);
            map[name] = part[(eq + 1)..].Trim();
        }

        return string.Join("; ", order.Select(n => $"{n}={map[n]}"));
    }

    static IReadOnlyList<string> Replace(IReadOnlyList<string> headers, string cookie)
    {
        var outList = new List<string>(headers.Count + 1);
        foreach (var h in headers)
        {
            var colon = h.IndexOf(':');
            if (colon > 0 && h[..colon].Trim().Equals("Cookie", StringComparison.OrdinalIgnoreCase)) continue;
            outList.Add(h);
        }
        outList.Add("Cookie: " + cookie);
        return outList;
    }

    static string ValueOf(IReadOnlyList<string> headers, string name)
    {
        foreach (var h in headers)
        {
            var colon = h.IndexOf(':');
            if (colon <= 0) continue;
            if (h[..colon].Trim().Equals(name, StringComparison.OrdinalIgnoreCase))
                return h[(colon + 1)..].Trim();
        }
        return "";
    }
}
