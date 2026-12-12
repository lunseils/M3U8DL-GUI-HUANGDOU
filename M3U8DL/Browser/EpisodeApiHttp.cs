using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace M3U8DL.Browser;

/// <summary>
/// 播放接口的「HTTP 直取」通道：从 C# 侧直接问接口，不经过页内 fetch。
/// <para>
/// 为什么还需要第二条通道：页内 fetch 虽然最省事（同源、自动带 Cookie、站点自己补设备头），
/// 但它依赖 <c>Runtime.evaluate</c>。有些站（香蕉 xjdj01 就是）会在播放页加载几秒后
/// 把渲染进程主线程占死 —— 表现是 <c>Runtime.evaluate</c> 与 <c>Network.getResponseBody</c>
/// 一起 6 秒无响应、连续三次超时，整轮分析只能退回「逐集点播放器」，而这类站的播放器
/// 本来就不发 m3u8。实测香蕉的 <c>/api/web/content/{id}/play</c> <b>不需要会话</b>，
/// 裸 POST 就能拿到带签名的清单，于是改走 HTTP：ID 与分集 ID 从同一页的
/// <c>&lt;script id="page-data"&gt;</c> 里取，一次把整季问完。
/// </para>
/// <para>
/// 只支持 <c>post</c>（一集一问）与 <c>season</c>（一次整季）：<c>edge</c> 信封要靠页面里的
/// edge runtime 补设备头，C# 侧补不出来，硬来只会拿到 401/空 data。
/// </para>
/// </summary>
internal static class EpisodeApiHttp
{
    /// <summary>这条 HTTP 通道能不能跑这种适配器。</summary>
    public static bool Supports(EpisodeApiAdapter a) => a.Kind is "post" or "season";

    /// <summary>
    /// 跑一轮 HTTP 直取。返回拿到的 <c>(集号, 地址)</c> 与失败原因（成功时原因为空）。
    /// </summary>
    public static async Task<(List<(int Ep, string Url)> Items, string Reason, string Title)> RunAsync(
        EpisodeApiAdapter a, string pageUrl, int from, int to,
        HttpClient http, string ua, Func<string, Task<string>> cookieFor, CancellationToken ct)
    {
        var items = new List<(int, string)>();
        var title = "";
        var cookie = "";
        try { cookie = await cookieFor(pageUrl); } catch { }

        // ① 取当前页 HTML：ID 与分集 ID 都在页内的 <script id="…"> JSON 里
        var (html, pageErr) = await GetAsync(http, pageUrl, ua, referer: pageUrl, cookie, ct, html: true);
        // 站点偶发慢（首包被 CDN 冷启动拖住）时重试一次：这一失败会整条 HTTP 通道作废，
        // 而它正是香蕉这类「页内求值必然卡死」的站唯一的出路，代价太大。
        if (html.Length == 0 && !ct.IsCancellationRequested)
            (html, pageErr) = await GetAsync(http, pageUrl, ua, referer: pageUrl, cookie, ct, html: true);
        if (html.Length == 0) return (items, "page-fetch:" + pageErr, "");

        var id = ResolveId(a, html, pageUrl);
        if (id.Length == 0) return (items, "no-id", "");

        var chapters = ResolveChapters(a, html);
        var needsChapter = a.Path.Contains("{chapterId}") || a.Body.Contains("{chapterId}");
        // 单集剧的详情页不渲染选集列表 —— page-data 里 player_episodes 直接是空数组。
        // 香蕉这类站的接口对**空 chapter_id** 回的就是「第一个可播放集」，所以第 1 集照样能拿到；
        // 只有「明明多集却读不出章节」才是真没救（空 id 会反复给第 1 集，标错集号），留给补漏。
        var chapterlessFirst = AskChapterlessFirst(needsChapter, chapters.Count, from);
        if (needsChapter && chapters.Count == 0 && !chapterlessFirst)
            return (items, "no-chapters", "");

        var pageOrigin = OriginOf(pageUrl);

        if (a.Kind == "season")
        {
            var apiUrl = a.ApiOrigin.Length > 0 ? a.ApiOrigin.TrimEnd('/') + a.Path : pageOrigin + a.Path;
            apiUrl = Fill(apiUrl, id, from, chapters, HostOf(pageUrl));
            var (text, apiErr) = a.SeasonMethod.Equals("POST", StringComparison.OrdinalIgnoreCase)
                ? await PostFormAsync(http, apiUrl, Fill(a.SeasonBody, id, from, chapters, HostOf(pageUrl)),
                                      a, pageUrl, cookie, ct)
                : await GetAsync(http, apiUrl, ua, pageUrl, cookie, ct);
            if (text.Length == 0) return (items, "season-fetch:" + apiErr, "");

            // 野果这类站把响应整体加密后再塞进 data：先解，再按普通 JSON 走到底。
            // 解不开就当形状不对（而不是拿密文去正则兜底 —— 密文里不可能有 m3u8）。
            if (a.Crypto is { Active: true })
            {
                if (!a.Crypto.TryDecrypt(text, out var plainText)) return (items, "crypto-fail", "");
                text = plainText;
            }

            JsonDocument? doc = null;
            try { doc = JsonDocument.Parse(text); } catch { }
            if (doc is null) return (items, "season-shape", "");

            using (doc)
            {
                var arr = Dig(doc.RootElement, a.EpisodesPath);
                if (arr.ValueKind != JsonValueKind.Array) return (items, "season-shape", "");

                var mediaBase = "";
                foreach (var e in arr.EnumerateArray())
                {
                    var raw0 = StrOf(e, a.EpUrlField);
                    if (raw0.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                        raw0.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    {
                        mediaBase = OriginOf(raw0) + "/";
                        break;
                    }
                }

                var seen = new HashSet<int>();
                foreach (var e in arr.EnumerateArray())
                {
                    if (!e.TryGetProperty(a.EpNoField, out var epEl)) continue;
                    var ep = 0;
                    if (epEl.ValueKind == JsonValueKind.Number) epEl.TryGetInt32(out ep);
                    else int.TryParse(epEl.ValueKind == JsonValueKind.String ? epEl.GetString() : "", out ep);
                    if (ep <= 0 || ep < from || ep > to || !seen.Add(ep)) continue;

                    var url = ToPlayable(a, StrOf(e, a.EpUrlField), mediaBase);
                    if (url.Length == 0 || !IsM3u8(url)) continue;
                    items.Add((ep, url));
                }
                // 剧名顺手带回去：2048 的页面标题会被站点改写成站名，接口这里是稳定值
                if (a.TitlePath.Length > 0)
                {
                    var el = Dig(doc.RootElement, a.TitlePath);
                    if (el.ValueKind == JsonValueKind.String) title = el.GetString() ?? "";
                }
            }
            items.Sort((x, y) => x.Item1.CompareTo(y.Item1));
            return (items, "", title);
        }

        // ② post：一集一问。chapters 空时只问一集 —— 空 chapter_id 每问都回第 1 集，
        // 循环下去会把第 1 集的地址标到第 2、3… 集上，下出来的全是同一集。
        var postTo = chapterlessFirst ? Math.Min(to, from) : to;
        for (var ep = from; ep <= postTo; ep++)
        {
            if (ct.IsCancellationRequested) break;
            var path = Fill(a.Path, id, ep, chapters, HostOf(pageUrl));
            var url = path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                      path.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                ? path : pageOrigin + path;
            var body = Fill(a.Body, id, ep, chapters, HostOf(pageUrl));

            var (text, err) = await PostJsonAsync(http, url, body, a, pageUrl, cookie, ct);
            // 站点对连打敏感：并发 3 跑几十集时偶发直接断连（curl 同样会 000）。
            // 缺一集就得让用户手动「补漏」，代价太高，所以失败后隔一会儿再问一次。
            if (text.Length == 0 && !ct.IsCancellationRequested)
            {
                try { await Task.Delay(320, ct); } catch (OperationCanceledException) { break; }
                (text, err) = await PostJsonAsync(http, url, body, a, pageUrl, cookie, ct);
            }
            if (text.Length == 0) { _ = err; continue; }

            JsonDocument? doc = null;
            try { doc = JsonDocument.Parse(text); } catch { }
            var hit = "";
            if (doc is not null)
            {
                using (doc)
                {
                    foreach (var p in a.M3u8Paths)
                    {
                        hit = Pick(doc.RootElement, p).FirstOrDefault(u => IsM3u8(u)) ?? "";
                        if (hit.Length > 0) break;
                    }
                }
            }
            // 形状变了也别整集判死：响应原文里的 m3u8 一样能用
            if (hit.Length == 0)
            {
                var mm = Regex.Match(text, "https?://[^\"'\\s<>\\\\]+?\\.m3u8[^\"'\\s<>\\\\]*", RegexOptions.IgnoreCase);
                if (mm.Success) hit = mm.Value;
            }
            if (hit.Length == 0) continue;
            items.Add((ep, Absolutize(hit, pageUrl)));
        }
        items.Sort((x, y) => x.Item1.CompareTo(y.Item1));
        return (items, "", "");
    }

    /// <summary>
    /// 「选集列表是空的，还值不值得问一次接口」。单集剧（香蕉的「全 1 集」、野果/17rip 的一剧一集）
    /// 详情页根本不渲染选集，<c>player_episodes</c> 是空数组；而这类站的接口对空 <c>chapter_id</c>
    /// 回的就是第一个可播放集，所以第 1 集仍拿得到。多集却读不出章节时必须放弃 —— 空 id 每次都回
    /// 第 1 集，硬跑会把第 1 集的地址标到后面每一集上，下出来全是同一集。
    /// </summary>
    internal static bool AskChapterlessFirst(bool needsChapter, int chapterCount, int from) =>
        needsChapter && chapterCount == 0 && from <= 1;

    // ============================================================
    // 页内 JSON：取剧 ID / 分集 ID
    // ============================================================

    /// <summary>
    /// 从 <c>&lt;script id="X"&gt;</c> 里取出 JSON 文本。页面里这类数据块（page-data / __NUXT_DATA__）
    /// 都是 <c>type="application/json"</c> 或裸 <c>textContent</c>，单独抓 `<c>script</c>` 标签体最稳。
    /// </summary>
    static JsonDocument? Block(string html, string elementId)
    {
        if (elementId.Length == 0) return null;
        var m = Regex.Match(html,
            "<script[^>]*\\bid=[\"']" + Regex.Escape(elementId) + "[\"'][^>]*>(.*?)</script>",
            RegexOptions.Singleline | RegexOptions.IgnoreCase);
        if (!m.Success) return null;
        var body = m.Groups[1].Value.Trim();
        if (body.Length == 0) return null;
        try { return JsonDocument.Parse(body); } catch { return null; }
    }

    /// <summary>
    /// 取剧 ID。优先 <c>idJson</c>（香蕉的 content_id 是 19 位数字，只在 page-data 里；
    /// 妈妈是 slug 页面 + Nuxt payload），取不到再退回 URL 正则。
    /// </summary>
    static string ResolveId(EpisodeApiAdapter a, string html, string pageUrl)
    {
        if (a.IdJson.Length > 0)
        {
            var parts = a.IdJson.Split('|');
            var doc = Block(html, parts[0]);
            if (doc is not null)
            {
                using (doc)
                {
                    var how = parts.Length > 1 ? parts[1] : "";
                    if (how.StartsWith("@nuxt:", StringComparison.Ordinal))
                    {
                        // Nuxt(devalue) payload：扁平数组 + 下标引用，取值前先把下标解引用
                        var spec = how[6..].Split(':');
                        var anchor = spec[0];
                        var field = spec.Length > 1 ? spec[1] : "id";
                        if (doc.RootElement.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var it in doc.RootElement.EnumerateArray())
                            {
                                if (it.ValueKind != JsonValueKind.Object) continue;
                                if (!it.TryGetProperty(anchor, out var anchorEl)) continue;
                                if (!it.TryGetProperty(field, out var refEl)) continue;
                                if (!TryRef(doc.RootElement, refEl, out var v)) continue;
                                var s = Scalar(v);
                                if (s.Length > 0) return s;
                            }
                        }
                    }
                    else
                    {
                        var v = Dig(doc.RootElement, how);
                        var s = Scalar(v);
                        if (s.Length > 0) return s;
                    }
                }
            }
        }

        if (a.IdPattern.Length > 0)
        {
            var path = PathOf(pageUrl);
            var m = Regex.Match(path, a.IdPattern);
            if (!m.Success && a.IdFallbackPattern.Length > 0) m = Regex.Match(path, a.IdFallbackPattern);
            if (m.Success && m.Groups.Count > 1) return m.Groups[1].Value;
        }
        return "";
    }

    /// <summary>扁平数组的下标解引用（下标是数字就直接取，是对象就说明本身就是值）。</summary>
    static bool TryRef(JsonElement flat, JsonElement refEl, out JsonElement value)
    {
        value = default;
        if (refEl.ValueKind != JsonValueKind.Number || !refEl.TryGetInt32(out var idx)) return false;
        if (idx < 0 || idx >= flat.GetArrayLength()) return false;
        var v = flat[idx];
        // 落到对象/数组上说明这个下标只是容器，不是我们要的标量
        if (v.ValueKind is JsonValueKind.Object or JsonValueKind.Array) return false;
        value = v;
        return true;
    }

    /// <summary>分集 ID 表：<c>元素ID|数组键|字段名</c>（如 <c>page-data|player_episodes|id</c>）。</summary>
    static List<string> ResolveChapters(EpisodeApiAdapter a, string html)
    {
        var list = new List<string>();
        if (a.Chapters.Length == 0) return list;
        var parts = a.Chapters.Split('|');
        if (parts.Length < 3) return list;
        var doc = Block(html, parts[0]);
        if (doc is null) return list;
        using (doc)
        {
            var arr = Dig(doc.RootElement, parts[1]);
            if (arr.ValueKind != JsonValueKind.Array) return list;
            foreach (var it in arr.EnumerateArray())
                list.Add(it.ValueKind == JsonValueKind.Object ? Scalar(Dig(it, parts[2])) : "");
        }
        return list;
    }

    /// <summary>标量转字符串。数字用原文（<c>GetRawText</c> 保留全部位数），不走 double。</summary>
    static string Scalar(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.String => v.GetString() ?? "",
        JsonValueKind.Number => v.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => "",
    };

    // ============================================================
    // 地址改写：裸 CDN → 解码代理
    // ============================================================

    /// <summary>
    /// 把接口给的地址换成真正能下载的那个。2048 的 <c>jpd/jpe/jpf</c> 裸地址不带任何鉴权参数，
    /// 直连必 403 —— 站点播放器会先过 <c>/api/resource-pool/m3u8/decode/by/path</c> 换一张
    /// 分片带 auth_key 的清单，这里照抄同一规则。
    /// </summary>
    internal static string ToPlayable(EpisodeApiAdapter a, string raw, string mediaBase)
    {
        if (raw.Length == 0) return "";
        var bare = raw.TrimStart('/');
        var abs = raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                  raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

        if (!abs)
        {
            if (Matches(a.PreviewMatch, bare) && a.PreviewProxyPath.Length > 0) return ProxyOf(a.PreviewProxyPath, bare);
            if (Matches(a.ProxyMatch, bare) && a.ProxyPath.Length > 0) return ProxyOf(a.ProxyPath, bare);
            // 相对地址必须用「同剧任一绝对地址」推出的媒体域名来拼；
            // 按当前播放页拼会得到 /media/short-dramas/355/jpe/… 这种根本打不开的地址
            return mediaBase.Length > 0 ? mediaBase + bare : raw;
        }

        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri)) return raw;
        var path = uri.AbsolutePath.TrimStart('/');
        if (!path.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase)) return raw;
        if (Regex.IsMatch(path, "m3u8/decode/by/path$", RegexOptions.IgnoreCase) ||
            Regex.IsMatch(path, "m3u8/proxy$", RegexOptions.IgnoreCase)) return raw;   // 已经是代理地址
        if (Matches(a.PreviewMatch, path) && a.PreviewProxyPath.Length > 0) return ProxyOf(a.PreviewProxyPath, path);
        if (Matches(a.ProxyMatch, path) && a.ProxyPath.Length > 0 && uri.Query.Length == 0) return ProxyOf(a.ProxyPath, path);
        return raw;
    }

    /// <summary>
    /// 入库前的地址兜底：按站点适配器把「直连必 403 的裸 CDN」换成解码代理。
    /// <para>
    /// 接口通道（<see cref="RunAsync"/>）自己会调用 <see cref="ToPlayable"/>，但写结果表的通道
    /// 还有 CDP 嗅探、响应体扫描、补漏、站点脚本 这些 —— 它们拿到的是页面里<b>原始</b>地址。
    /// 2048 的第 1 集播放器请求的是解码代理，所以嗅探一般也能拿到好地址；可一旦接口通道失败、
    /// 只能靠嗅探（或站点把裸地址直接写进 <c>video.src</c>），进结果表的就会是那条
    /// <c>…/jpd/…m3u8</c> 裸链 —— 下载必 403。
    /// </para>
    /// <para>
    /// 放在 <see cref="MediaSniffer.Add"/> 唯一收口处改写，好处是任何通道（含以后新增的）
    /// 都自动免疫；而且改写发生在算指纹之前，同一集的「裸链」与「解码链」会合并成一条，
    /// 顺带消掉了「同集两行、一行能下一行 403」的老问题。
    /// </para>
    /// </summary>
    /// <param name="url">待入库地址。</param>
    /// <param name="pageUrl">当前页地址（用来命中站点适配器；裸 CDN 域名本身不在适配器里）。</param>
    public static string RewriteForSite(string? url, string? pageUrl)
    {
        if (string.IsNullOrWhiteSpace(url)) return url ?? "";
        var page = (pageUrl ?? "").Trim();
        var a = EpisodeApis.For(page.Length > 0 ? page : url!);
        if (a is null) return url!;
        if (a.ProxyPath.Length == 0 && a.PreviewProxyPath.Length == 0) return url!;
        // 绝对地址用不到 mediaBase；相对地址（极少）保持原样，交给上层按当前页拼
        return ToPlayable(a, url!, "");
    }

    static bool Matches(string pattern, string value)
    {
        if (pattern.Length == 0) return false;
        try { return Regex.IsMatch(value, pattern, RegexOptions.IgnoreCase); } catch { return false; }
    }

    static string ProxyOf(string tpl, string path) =>
        tpl.Replace("{path}", Uri.EscapeDataString(path));

    // ============================================================
    // 模板与 HTTP
    // ============================================================

    static string Fill(string tpl, string id, int ep, List<string> chapters, string host = "") =>
        tpl.Replace("{id}", id)
           .Replace("{ep}", ep.ToString())
           .Replace("{host}", host)
           .Replace("{chapterId}", ep >= 1 && ep <= chapters.Count ? chapters[ep - 1] : "");

    static bool IsM3u8(string url) =>
        url.Length > 0 && Regex.IsMatch(url, "\\.m3u8(?:[?#]|$)", RegexOptions.IgnoreCase);

    /// <summary>拉页面 HTML（<paramref name="html"/>=true）还是拉接口 JSON。</summary>
    /// <remarks>
    /// 页面必须按浏览器那样要 <c>text/html</c>：香蕉站的 CDN 对 <c>Accept: application/json</c>
    /// 的 GET 会走另一条慢路径，实测 15 秒都回不来（表现为 page-fetch 被取消）。
    /// </remarks>
    static async Task<(string Text, string Error)> GetAsync(
        HttpClient http, string url, string ua, string referer, string cookie, CancellationToken ct,
        bool html = false)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            Decorate(req, ua, referer, cookie, html ? HtmlAccept : "");
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(html ? 25 : 15));
            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseContentRead, cts.Token);
            var text = await resp.Content.ReadAsStringAsync(cts.Token);
            return resp.IsSuccessStatusCode ? (text, "") : ("", "HTTP " + (int)resp.StatusCode);
        }
        catch (Exception ex) { return ("", AnalysisLog.OneLine(ex.Message, 80)); }
    }

    static async Task<(string Text, string Error)> PostJsonAsync(
        HttpClient http, string url, string body, EpisodeApiAdapter a,
        string referer, string cookie, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, url);
            req.Content = new StringContent(body, Encoding.UTF8, "application/json");
            Decorate(req, "", referer, cookie);
            foreach (var h in a.Headers) req.Headers.TryAddWithoutValidation(h.Key, h.Value);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(12));
            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseContentRead, cts.Token);
            var text = await resp.Content.ReadAsStringAsync(cts.Token);
            return resp.IsSuccessStatusCode ? (text, "") : ("", "HTTP " + (int)resp.StatusCode);
        }
        catch (Exception ex) { return ("", AnalysisLog.OneLine(ex.Message, 80)); }
    }

    /// <summary>
    /// 表单 POST（<c>season</c> 专用）。野果的 <c>api.php</c> 接口只认
    /// <c>application/x-www-form-urlencoded</c>：发 JSON、或者少了站点自己的
    /// <c>bundleId/via/oauth_id</c> 那一串，都会回 <c>data</c> 为空的 200 或 404 页。
    /// </summary>
    static async Task<(string Text, string Error)> PostFormAsync(
        HttpClient http, string url, string body, EpisodeApiAdapter a,
        string referer, string cookie, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, url);
            req.Content = new StringContent(body, Encoding.UTF8, "application/x-www-form-urlencoded");
            Decorate(req, "", referer, cookie);
            var origin = OriginOf(referer);
            if (origin.Length > 0) req.Headers.TryAddWithoutValidation("Origin", origin);
            foreach (var h in a.Headers) req.Headers.TryAddWithoutValidation(h.Key, h.Value);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(15));
            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseContentRead, cts.Token);
            var text = await resp.Content.ReadAsStringAsync(cts.Token);
            return resp.IsSuccessStatusCode ? (text, "") : ("", "HTTP " + (int)resp.StatusCode);
        }
        catch (Exception ex) { return ("", AnalysisLog.OneLine(ex.Message, 80)); }
    }

    const string HtmlAccept =
        "text/html,application/xhtml+xml,application/xml;q=0.9,image/avif,image/webp,*/*;q=0.8";

    static void Decorate(HttpRequestMessage req, string ua, string referer, string cookie, string accept = "")
    {
        if (ua.Length > 0) req.Headers.TryAddWithoutValidation("User-Agent", ua);
        if (referer.Length > 0) req.Headers.TryAddWithoutValidation("Referer", referer);
        req.Headers.TryAddWithoutValidation("Accept",
            accept.Length > 0 ? accept : "application/json, text/plain, */*");
        if (cookie.Length > 0) req.Headers.TryAddWithoutValidation("Cookie", cookie);
    }

    static string PathOf(string url)
    {
        try { return new Uri(url).AbsolutePath; } catch { return url; }
    }

    static string HostOf(string url)
    {
        try { return new Uri(url).Host; } catch { return ""; }
    }

    static string OriginOf(string url)
    {
        try
        {
            var u = new Uri(url);
            return u.Scheme + "://" + u.Authority;
        }
        catch { return ""; }
    }

    static string Absolutize(string url, string baseUrl)
    {
        if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return url;
        try { return new Uri(new Uri(baseUrl), url).AbsoluteUri; } catch { return url; }
    }

    // ============================================================
    // JSON 取值（与页内脚本的 pick/dig 同语义）
    // ============================================================

    /// <summary>单值取值：<c>a.b.c</c>；数字段当下标用（<c>data.episodes.0.title</c>）。</summary>
    static JsonElement Dig(JsonElement node, string path)
    {
        var cur = node;
        foreach (var seg in path.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            if (cur.ValueKind == JsonValueKind.Array)
            {
                if (!int.TryParse(seg, out var idx) || idx < 0 || idx >= cur.GetArrayLength()) return default;
                cur = cur[idx];
                continue;
            }
            if (cur.ValueKind != JsonValueKind.Object || !cur.TryGetProperty(seg, out var next)) return default;
            cur = next;
        }
        return cur;
    }

    /// <summary>
    /// 多值取值：<c>*</c> 展开数组；节点是数组时对每个元素取同一字段。
    /// <c>data.sources.*.url</c> 与 <c>data.sources</c>（元素带 url）两种写法都能取到。
    /// </summary>
    static List<string> Pick(JsonElement node, string path)
    {
        var cur = new List<JsonElement> { node };
        foreach (var seg in path.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            var next = new List<JsonElement>();
            foreach (var c in cur)
            {
                if (c.ValueKind == JsonValueKind.Undefined || c.ValueKind == JsonValueKind.Null) continue;
                if (seg == "*")
                {
                    if (c.ValueKind == JsonValueKind.Array) next.AddRange(c.EnumerateArray());
                    else next.Add(c);
                    continue;
                }
                if (c.ValueKind == JsonValueKind.Array)
                {
                    foreach (var x in c.EnumerateArray())
                        if (x.ValueKind == JsonValueKind.Object && x.TryGetProperty(seg, out var v)) next.Add(v);
                    continue;
                }
                if (c.ValueKind == JsonValueKind.Object && c.TryGetProperty(seg, out var one)) next.Add(one);
            }
            cur = next;
        }
        var outList = new List<string>();
        foreach (var v in cur)
        {
            if (v.ValueKind == JsonValueKind.String)
            {
                var s = v.GetString() ?? "";
                if (s.Length > 0) outList.Add(s);
            }
            else if (v.ValueKind == JsonValueKind.Object &&
                     v.TryGetProperty("url", out var u) && u.ValueKind == JsonValueKind.String)
            {
                var s2 = u.GetString() ?? "";
                if (s2.Length > 0) outList.Add(s2);
            }
        }
        return outList;
    }

    static string StrOf(JsonElement obj, string field) =>
        field.Length > 0 && obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(field, out var v)
            ? Scalar(v) : "";

    /// <summary>
    /// 仅供测试：把「裸地址 → 可下载地址」的改写规则单独露出来。
    /// 这段规则错一条就是整季 403（裸 CDN 直连必失败），值得单测而不是只在真机上验。
    /// </summary>
    internal static string RewriteForTest(EpisodeApiAdapter a, string raw, string mediaBase) =>
        ToPlayable(a, raw, mediaBase);
}
