using System.Net;
using System.Net.Http;
using System.Text;

namespace M3U8DL;

/// <summary>
/// 清单预检结果：在把链接交给引擎之前，先自己取一次 m3u8，回答三个问题：
/// <list type="number">
/// <item>这是不是真正的 HLS 清单（很多“下载失败”其实是链接过期返回的 HTML 错误页）；</item>
/// <item>是点播还是直播（直播要实时合并，结束前不会自己停）；</item>
/// <item>服务端到底拒绝在哪一步（403 防盗链 / TLS / DNS / 超时）。</item>
/// </list>
/// 预检只做提示，绝不阻断下载：引擎（尤其 yt-dlp 的 curl_cffi）有时能过去而 .NET 过不去。
/// 参考 Ghost-Downloader-3 的 m3u8 pack：先取清单判活、拿变体数量，再把结论写进日志。
/// </summary>
internal sealed record M3U8ProbeResult(
    string Url,
    string FinalUrl,
    int Status,
    bool IsHls,
    bool IsLive,
    int Variants,
    int Segments,
    string? Error,
    /// <summary>错误页正文片段（仅失败时保留，避免把带签名分片地址写进日志）。</summary>
    string Snippet,
    /// <summary>错误页是否明确写了 Referer 被拒（防盗链最硬的证据）。</summary>
    bool RefererBlocked = false,
    /// <summary>
    /// 清单里的分片 / KEY 地址本身是否已经带着签名参数（auth_key、token、sign…）。
    /// 是的话就绝不能再把清单的 query 追加过去 —— 同一个参数出现两次，
    /// CDN 取到哪一个都可能与签名不符，表现就是整片 403。
    /// </summary>
    bool UriSigned = false,
    /// <summary>
    /// <see cref="UriSigned"/> 是不是「真看到了分片写法」得出的结论。
    /// 只看过主清单（子清单没取到）时它是 false —— 那不代表分片没签名，只代表不知道，
    /// 调用方必须把「不知道」和「确定没有」分开处理，否则会拿猜测当证据。
    /// </summary>
    bool UriPolicyKnown = false)
{
    public bool Ok => Error is null && Status is >= 200 and < 300 && IsHls;
}

internal static class M3U8Probe
{
    const int MaxBodyBytes = 1 << 20;      // 清单本身很小，1 MB 足够，防被超大响应拖死
    const int MaxSnippet = 400;
    // 3 跳太紧：CDN 常见「边缘节点 → 源站 → 备用节点」的多次 302，加上 http→https 一跳就超了。
    // 超了以前是直接 return null（静默放弃预检），日志里连一行提示都没有，排查时像撞鬼。
    const int MaxRedirects = 8;

    /// <summary>
    /// 预检用的共享客户端。旧实现每次预检（含主清单 → 子清单的递归）都新建 handler + client，
    /// 一个任务 2~3 套，几百个任务就是上千次建连，本机端口很快进 TIME_WAIT。
    /// 超时按请求各自的 CancellationToken 控制，所以这里统一无限超时。
    /// </summary>
    static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,       // 自己跟，跨站时丢掉 Cookie，避免把登录态带到别的主机
        AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(5),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    })
    { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>只看 URL 判断该不该预检：扩展名或 query 里带 m3u8/m3u/mpd。</summary>
    public static bool LooksLikeManifest(string url)
    {
        try
        {
            var uri = new Uri(url);
            var path = uri.AbsolutePath.ToLowerInvariant();
            if (path.EndsWith(".m3u8") || path.EndsWith(".m3u") || path.EndsWith(".mpd")) return true;
            var query = uri.Query.ToLowerInvariant();
            return query.Contains("m3u8") || query.Contains(".m3u") || query.Contains(".mpd");
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 取清单并解析。不是清单链接、网络异常、超时都会返回 null（调用方只当没有预检）。
    /// </summary>
    public static async Task<M3U8ProbeResult?> FetchAsync(
        string url, IReadOnlyList<string> headers, int timeoutMs = 8000)
    {
        if (!LooksLikeManifest(url)) return null;
        try
        {
            return await FetchCoreAsync(url, headers, timeoutMs, 0);
        }
        catch (Exception e)
        {
            // 不吞掉网络错误：返回 Status=0 的结果，让调用方能把 TLS/DNS/超时翻译成人话。
            var error = e;
            while (error.InnerException is not null) error = error.InnerException;
            return new M3U8ProbeResult(url, url, 0, false, false, 0, 0, error.Message, "", false);
        }
    }

    static async Task<M3U8ProbeResult?> FetchCoreAsync(
        string url, IReadOnlyList<string> headers, int timeoutMs, int depth)
    {
        var originHost = SafeHost(url);

        // 不设 handler.Proxy：保持 UseProxy 默认值，走 .NET 的系统默认代理。
        // 代理由用户在本机解决（Clash 系统代理 / 旁路由），程序不做探测也不做改写。
        using var cts = new CancellationTokenSource(Math.Max(1000, timeoutMs));

        var current = url;
        for (var hop = 0; hop <= MaxRedirects; hop++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, current);
            var sameHost = string.Equals(SafeHost(current), originHost, StringComparison.OrdinalIgnoreCase);
            ApplyHeaders(req, headers, keepCredentials: sameHost);

            using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            if (resp.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found
                or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
            {
                var location = resp.Headers.Location;
                if (location is null) break;
                current = new Uri(new Uri(current), location).ToString();
                continue;
            }

            var (body, _) = await ReadBodyAsync(resp);
            var result = Parse(body, current, (int)resp.StatusCode);
            if (!result.IsHls && (int)resp.StatusCode is >= 200 and < 300)
                return result with { Error = "返回内容不是 HLS 清单" };

            // 主清单：再取第一路变体，才能判断点播/直播（主清单本身永远没有 #EXT-X-ENDLIST）
            if (result.IsHls && result.Variants > 0 && result.Segments == 0 && depth == 0)
            {
                var variant = FirstVariant(body, current);
                if (variant is not null)
                {
                    var sub = await FetchCoreAsync(CarryQuery(variant, current), headers,
                                                   Math.Min(timeoutMs, 6000), depth + 1);
                    if (sub is { Ok: true })
                        result = result with
                        {
                            IsLive = sub.IsLive,
                            Segments = sub.Segments,
                            FinalUrl = sub.FinalUrl,
                            // 签名判定在子清单上：主清单里只有子清单地址，看不出分片策略
                            UriSigned = sub.UriSigned,
                            UriPolicyKnown = sub.UriPolicyKnown,
                        };
                }
            }
            return result;
        }
        return new M3U8ProbeResult(url, current, 0, false, false, 0, 0,
                                   $"重定向次数超过上限（{MaxRedirects} 次），已停止跟随", "");
    }

    /// <summary>
    /// 子清单地址若不带参数，就把父清单的 query 带过去。
    /// </summary>
    /// <remarks>
    /// 主清单里的变体地址几乎都是相对路径（<c>index.m3u8</c>），而按 RFC 3986 解析相对引用
    /// 会丢掉基地址的 query —— 于是我们拿着一个没有 auth_key 的子清单地址去请求，被 CDN 403，
    /// 预检就永远看不到分片长什么样：既判不出点播/直播，也判不出分片是否自带签名，
    /// 上层的「要不要追加清单参数」只能瞎猜。
    /// 这里只做纯字符串拼接，避免 <see cref="UriBuilder"/> 对已百分号编码的参数二次编码。
    /// </remarks>
    static string CarryQuery(string child, string parent)
    {
        if (child.Contains('?')) return child;
        var q = parent.IndexOf('?');
        if (q < 0) return child;
        var hash = child.IndexOf('#');
        return hash < 0
            ? child + parent[q..]
            : child[..hash] + parent[q..] + child[hash..];
    }

    static void ApplyHeaders(HttpRequestMessage req, IReadOnlyList<string> headers, bool keepCredentials)
    {
        foreach (var h in headers)
        {
            var i = h.IndexOf(':');
            if (i <= 0) continue;
            var name = h[..i].Trim();
            var value = h[(i + 1)..].Trim();
            if (name.Length == 0 || value.Length == 0) continue;
            if (!keepCredentials && (name.Equals("Cookie", StringComparison.OrdinalIgnoreCase)
                                     || name.Equals("Authorization", StringComparison.OrdinalIgnoreCase)
                                     || name.Equals("Proxy-Authorization", StringComparison.OrdinalIgnoreCase)))
                continue;
            try { req.Headers.TryAddWithoutValidation(name, value); } catch { }
        }
        if (!req.Headers.Contains("User-Agent"))
            req.Headers.TryAddWithoutValidation("User-Agent",
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
    }

    static async Task<(string Body, bool Truncated)> ReadBodyAsync(HttpResponseMessage resp)
    {
        try
        {
            await using var stream = await resp.Content.ReadAsStreamAsync();
            using var ms = new MemoryStream();
            var buf = new byte[64 * 1024];
            int read;
            while (ms.Length < MaxBodyBytes && (read = await stream.ReadAsync(buf)) > 0)
                ms.Write(buf, 0, read);
            return (Encoding.UTF8.GetString(ms.ToArray()), ms.Length >= MaxBodyBytes);
        }
        catch
        {
            return ("", false);
        }
    }

    /// <summary>解析 HLS 清单文本（纯函数，方便单测）。</summary>
    public static M3U8ProbeResult Parse(string body, string url, int status, string? error = null)
    {
        var text = (body ?? "").Replace("\uFEFF", "").TrimStart();
        var low = text.ToLowerInvariant();
        var isHls = text.StartsWith("#EXTM3U", StringComparison.OrdinalIgnoreCase);
        var variants = CountTag(low, "#ext-x-stream-inf");
        var segments = CountTag(low, "#extinf");
        var hasEnd = low.Contains("#ext-x-endlist");
        var isEvent = low.Contains("#ext-x-playlist-type:event");
        var isDash = low.Contains("<mpd") || low.Contains("type=\"dynamic\"");

        var isLive = isHls && variants == 0 && (!hasEnd || isEvent);
        if (!isHls && isDash) isLive = low.Contains("type=\"dynamic\"");

        var snippet = status is >= 300 or 0 ? ErrorSnippet(text) : "";
        // 全量正文里找（Snippet 会截断，不能只看它）：403 防盗链页常把这句话放在 200 字符之后
        var refererBlocked = low.Contains("referer has been blocked")
                            || (low.Contains("referer") && low.Contains("blocked"));
        var uriSigned = DetectUriSigned(text, segments);
        return new M3U8ProbeResult(url, url, status, isHls, isLive, variants, segments, error, snippet,
                                   refererBlocked, uriSigned,
                                   // 只有真的数到了分片，才算「看过分片写法」；
                                   // 主清单（Variants>0, Segments=0）对分片策略一无所知。
                                   UriPolicyKnown: segments > 0);
    }

    /// <summary>分片 / KEY 地址里是否自带签名参数。</summary>
    /// <remarks>
    /// 只对媒体清单（有分片）判断：主清单里那些裸 URI 是子清单地址，不能代表分片策略。
    /// 认的是「参数名就是签名」，不是「URL 里有问号」—— 分片带 <c>?start=0</c> 这种普通参数
    /// 时仍然需要追加清单 query，判成签名会让所有分片都缺 auth_key。
    /// </remarks>
    static readonly System.Text.RegularExpressions.Regex ReUriSigned = new(
        @"[?&](?:auth_?key|authkey|token|access_token|sign|signature|sig|expire|expires)=",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase |
        System.Text.RegularExpressions.RegexOptions.Compiled);

    static bool DetectUriSigned(string text, int segments)
    {
        if (segments <= 0) return false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith("#EXT-X-KEY", StringComparison.OrdinalIgnoreCase))
            {
                if (ReUriSigned.IsMatch(line)) return true;
                continue;
            }
            if (line.StartsWith('#')) continue;
            // 第一条分片就代表整份清单的策略：它带签名，后面每片也都带
            return ReUriSigned.IsMatch(line);
        }
        return false;
    }

    static int CountTag(string low, string tag)
    {
        var count = 0;
        foreach (var line in low.Split('\n'))
            if (line.TrimStart().StartsWith(tag, StringComparison.Ordinal)) count++;
        return count;
    }

    static string ErrorSnippet(string text)
    {
        var oneLine = string.Join(' ', text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim()));
        return oneLine.Length <= MaxSnippet ? oneLine : oneLine[..MaxSnippet];
    }

    /// <summary>取主清单里的第一路变体地址（解析相对路径）。</summary>
    public static string? FirstVariant(string body, string baseUrl)
    {
        var lines = body.Split('\n');
        var seenStreamInf = false;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith("#EXT-X-STREAM-INF", StringComparison.OrdinalIgnoreCase))
            {
                seenStreamInf = true;
                continue;
            }
            if (!seenStreamInf || line.StartsWith('#')) continue;
            try { return new Uri(new Uri(baseUrl), line).ToString(); }
            catch { return null; }
        }
        return null;
    }

    static string? SafeHost(string url)
    {
        try { return new Uri(url).Host; } catch { return null; }
    }

    /// <summary>把预检失败翻译成可执行的中文提示；返回 null 表示无需额外提示。</summary>
    public static string? Explain(M3U8ProbeResult probe)
    {
        if (probe.Ok) return null;
        if (probe.Error is not null && probe.Status == 0)
        {
            var low = probe.Error.ToLowerInvariant();
            if (low.Contains("ssl") || low.Contains("tls"))
                return "TLS 握手失败：多为本机代理（Clash/V2Ray）握手失败或根证书不被信任；先在代理软件里换节点或关掉代理重试，系统时间异常也会导致同样错误。";
            if (low.Contains("no such host") || low.Contains("name or service not known") || low.Contains("dns"))
                return "域名解析失败：检查本机 DNS 与代理分流规则；如果该站需要走代理，请确认代理已生效。";
            if (low.Contains("timed out") || low.Contains("timeout") || low.Contains("canceled") || low.Contains("取消"))
                return "请求超时：该站可能被限速或需要代理；可加大超时或换网络后重试。";
            return null;
        }

        switch (probe.Status)
        {
            case 401:
            case 403:
                if (probe.RefererBlocked)
                    return "403 防盗链：服务器明确提示 Referer 被拒绝。请从播放页复制整页地址（不是站点首页）填进任务行「请求头」的 Referer，并按需补 Cookie。";
                var snippet = probe.Snippet.ToLowerInvariant();
                if (snippet.Contains("referer"))
                    return "403 防盗链：服务器明确提示 Referer 被拒绝。请从播放页复制整页地址（不是站点首页）填进任务行「请求头」的 Referer，并按需补 Cookie。";
                if (snippet.Contains("expire") || snippet.Contains("token") || snippet.Contains("signature"))
                    return "403：播放地址的时效签名已过期，回到播放页重新复制一条新的 m3u8 地址。";
                // 短时凭证站点（播放接口下发几分钟有效的 Cookie）会回中文原文，不含 expire 字样。
                // 程序已尝试用任务行 Cookie 自动续期（见 PlaybackRefresh），走到这里说明没换成。
                if (snippet.Contains("凭证已过期") || snippet.Contains("凭证过期") || snippet.Contains("session expired"))
                    return "403：播放凭证已过期（站点凭证只几分钟有效）。程序已尝试用任务行 Cookie 自动续期但没成功 —— " +
                           "多半是任务里缺登录态 Cookie：在播放入口重新抓一次该集，让插件把 Cookie 一并带上。";
                if (IsBareCdnDenied(probe))
                    return "403：这条是 CDN 裸地址（路径里没有 auth_key / token），站点播放器并不会直接用它 ——" +
                           "它先请求站内解码代理，换回一条分片带签名的清单。此类地址换 Referer / UA / Cookie 都不会通。" +
                           "请改抓播放器实际发出的那条地址（开发者工具 Network 里带 ?path= 或 auth_key 的那条），或让插件重新抓取。";
                return "403：先核对 Cookie / Referer / UA；若清单能打开但 KEY 或分片 403，检查播放页 Origin 是否被带到了另一个域名的 CDN（程序会自动移除跨域 Origin）。";
            case 404:
            case 410:
                return "404：播放地址不存在或已失效，请重新从播放页复制地址。";
            default:
                if (probe.Status is >= 500)
                    return $"服务端错误（HTTP {probe.Status}）：稍后重试或换 CDN 节点。";
                return probe.IsHls ? null : "返回的不是 HLS 清单，可能是 HTML 登录页 / 错误页，链接很可能已失效。";
        }
    }

    /// <summary>
    /// 判定「CDN 裸地址被拒」。特征：清单地址不带 query（路径里没有签名参数），
    /// 且拒绝页是 S3 / CloudFront 风格的结构化错误（<c>&lt;Error&gt;&lt;Code&gt;AccessDenied&lt;/Code&gt;</c>）。
    /// <para>
    /// 这和 Referer 防盗链是两回事：实测同一地址换遍 UA / Referer / Origin，甚至用真实浏览器
    /// 顶层导航都是 403，而同域图片却是 200 —— 说明被拒的是「这个路径必须经站点解码代理」，
    /// 不是请求头。给出正确指向，用户才不会在 Cookie 上反复打转。
    /// </para>
    /// </summary>
    static bool IsBareCdnDenied(M3U8ProbeResult probe)
    {
        if (probe.Status is not (401 or 403)) return false;
        try
        {
            var uri = new Uri(probe.FinalUrl);
            if (uri.Query.Length > 1) return false;             // 带了签名参数就不再是「裸地址」
        }
        catch { return false; }

        var body = probe.Snippet.ToLowerInvariant();
        return body.Contains("accessdenied") || body.Contains("<error") ||
               body.Contains("access denied");
    }
}
