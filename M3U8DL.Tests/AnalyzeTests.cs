using System.Reflection;
using System.Text;
using M3U8DL.Browser;

namespace M3U8DL.Tests;

/// <summary>
/// 一键分析重构的回归测试（纯函数，不开浏览器）：
/// 剧名只留书名号 / 作用域只收当前剧 / 换剧才清空 / 覆盖集号 / 57 的 /dramas→/events 映射 /
/// 域名档案与广告门脚本。
/// </summary>
internal static class AnalyzeScope
{
    static readonly MethodInfo CheckMi =
        typeof(Tests).GetMethod("Check", BindingFlags.Static | BindingFlags.NonPublic)!;

    static void Check(string name, bool ok, string detail = "") =>
        CheckMi.Invoke(null, new object?[] { name, ok, detail });

    public static void Run()
    {
        Console.WriteLine("=== 13) 一键分析：剧名 / 作用域 / 完整性 / 57 分集映射 ===");
        NameCleaning();
        ScopeTests();
        CoverageTests();
        FiftySevenMapping();
        DomainArchive();
        GateAndProbeScripts();
        PlayEntryPoint();
        FavoritesCatalog();
        PlaybackApi();
    }

    /// <summary>
    /// 接口型站点「逐集取址」适配器（学油猴脚本的播放接口直读）：
    /// 配置能加载、域名能命中、脚本能生成、返回能解析、域名档案覆盖得住。
    /// <para>
    /// 这是「第 1 集抓不到」的正面修法：这几站的 m3u8 只由播放接口下发，
    /// 逐集点播放器等发流永远差第 1 集（第 1 集页广告最凶）。
    /// </para>
    /// </summary>
    static void PlaybackApi()
    {
        var all = EpisodeApis.All;
        Check("播放接口：适配器已加载（episode-apis.json 随包落地）", all.Count >= 5,
              all.Count + " 个 · " + EpisodeApis.ConfigPath);

        foreach (var must in new[] { "黄桃短剧", "黄瓜短剧", "香蕉短剧", "妈妈短剧", "2048短剧", "野果短剧" })
            Check($"播放接口：含「{must}」", all.Any(a => a.Site == must),
                  string.Join(",", all.Select(a => a.Site)));

        // 域名命中要能吃子域：黄桃的实际入口是 bf4a33.mcdkghtu.cc，配置里写的是 mcdkghtu.cc
        var tao = EpisodeApis.For("https://bf4a33.mcdkghtu.cc/video/38244/");
        Check("播放接口：子域名命中（bf4a33.mcdkghtu.cc → 黄桃）", tao?.Site == "黄桃短剧",
              tao?.Site ?? "没命中");

        // 没有适配器的站必须返回 null —— 否则会对着 57/橙果 白打一堆接口请求
        // （野果原先在这条里，它现在有适配器了，换成仍未登记的 57 与橙果）
        Check("播放接口：未登记的站不命中（57 / 橙果 / 荔枝）",
              EpisodeApis.For("https://57duanju.net/dramas/2036/") is null &&
              EpisodeApis.For("https://chengguodj.com/drama/x") is null &&
              EpisodeApis.For("https://liz01.com/drama/x/ep-1/") is null,
              "有未登记站被误命中");

        // 三种 kind 的请求形态不同：edge 走信封、post 一集一问、season 一次给整季
        Check("播放接口：黄桃/黄瓜 edge · 香蕉/妈妈 post · 2048/野果 season",
              all.Count(a => a.Kind == "edge") == 2 &&
              all.Count(a => a.Kind == "post") == 2 &&
              all.Count(a => a.Kind == "season") == 2,
              string.Join(",", all.Select(a => a.Site + ":" + a.Kind)));

        // 野果的地址只能靠 POST 表单 + AES-CBC 解密的整季接口拿到：
        // 漏掉任一环的表现都是「静默 0 条」，所以三条配置各自钉一条断言。
        var yg = EpisodeApis.For("https://yeguodj.com/drama/detail/3483/");
        Check("播放接口：野果走 season + 表单 POST + 强制 HTTP 通道",
              yg is { Kind: "season", HttpMode: true } &&
              yg.SeasonMethod.Equals("POST", StringComparison.OrdinalIgnoreCase) &&
              yg.SeasonBody.Contains("playlet_id={id}") && yg.SeasonBody.Contains("host={host}"),
              yg is null ? "没命中" : $"{yg.Kind}/{yg.SeasonMethod}/{yg.HttpMode}");
        Check("播放接口：野果响应解密配置（CBC + Pkcs7 + 明文密钥）",
              yg?.Crypto is { Active: true } c &&
              c.Key.Length == 16 && c.Iv.Length == 16 && c.DataPath == "data",
              yg?.Crypto is null ? "没读到 crypto" : $"{yg.Crypto.Mode}/{yg.Crypto.Key.Length}");

        // 解密本身要能对上：用站点前端同一把钥匙加密再解回来（跑不通就是 key/iv/模式写错了）
        var probeText = "{\"data\":{\"episodeAll\":[{\"sort\":1}]}}";
        Check("播放接口：AES-CBC 解密往返（站点同款密钥）",
              yg?.Crypto is { } cr && RoundTrip(cr, probeText),
              "解密结果与原文不一致");

        // 香蕉的「全 1 集」详情页不渲染选集列表：page-data 里 player_episodes 是空数组，
        // 以前这里直接判 no-chapters → 0 条。接口对**空 chapter_id** 回的是第一个可播放集，
        // 所以单集剧第 1 集照样能要；多集却读不出章节时不能硬跑（空 id 每次都回第 1 集）。
        var banana = EpisodeApis.For("https://xjdj01.com/detail/0r830unec3on/");
        Check("播放接口：香蕉走 post + JSON body + 强制 HTTP 通道",
              banana is { Kind: "post", HttpMode: true } &&
              banana.Body.Contains("{chapterId}") && banana.Path.Contains("{id}"),
              banana is null ? "没命中" : $"{banana.Kind}/{banana.HttpMode}/{banana.Body}");

        Check("播放接口：选集为空时仍问第 1 集（单集剧），多集则放弃",
              EpisodeApiHttp.AskChapterlessFirst(true, 0, 1) &&
              EpisodeApiHttp.AskChapterlessFirst(true, 0, 0) &&
              !EpisodeApiHttp.AskChapterlessFirst(true, 0, 2) &&   // 补漏第 2 集：空 id 只会给第 1 集
              !EpisodeApiHttp.AskChapterlessFirst(true, 8, 1) &&    // 有章节列表，正常逐集问
              !EpisodeApiHttp.AskChapterlessFirst(false, 0, 1),     // 根本不需要 chapterId
              "判定矩阵不对");

        // id 提取：详情页 /drama/{id}/ 与播放页 /video/{id}/ 都要能抓到 id
        var taoPath = System.Text.RegularExpressions.Regex.Match("/video/38244/", tao!.IdPattern);
        var taoDetail = System.Text.RegularExpressions.Regex.Match("/drama/38244/", tao.IdFallbackPattern);
        Check("播放接口：id 可从 /video/{id}/ 与 /drama/{id}/ 取出",
              taoPath.Success && taoPath.Groups[1].Value == "38244" &&
              taoDetail.Success && taoDetail.Groups[1].Value == "38244",
              $"{taoPath.Success}/{taoDetail.Success}");

        // 生成的脚本：占位符必须全部替换掉（留一个 %CFG% 页面里就是语法错误，整块静默失败）
        var js = EpisodeApis.BuildScript(tao, 1, 20);
        Check("播放接口：脚本占位符已全部替换",
              !js.Contains("%CFG%") && !js.Contains("%FROM%") && !js.Contains("%TO%") &&
              js.Contains("38244") == false,   // id 运行时才取，不能把某一部剧的 id 焊死
              js.Length.ToString());

        Check("播放接口：脚本带区间与并发（1..20 / 3）",
              js.Contains("var from = 1, to = 20") && js.Contains("conc") && js.Contains("/api/edge/request"),
              "脚本结构不对");

        Check("播放接口：脚本在网络请求前会 abort 超时（不让一集卡死整块）",
              js.Contains("AbortController") && js.Contains("9000"),
              "缺超时保护");

        // 返回解析：正常 / 明确失败 / 垃圾输入三种都要能稳住
        var ok = EpisodeApis.ParseResult(
            "{\"ok\":true,\"id\":\"1\",\"items\":[{\"ep\":1,\"url\":\"https://cdn/x/1.m3u8\"},"
            + "{\"ep\":2,\"err\":\"no-m3u8\"},{\"ep\":3,\"url\":\"https://cdn/x/3.m3u8\"}]}",
            out var failed, out _);
        Check("播放接口：解析出成功集号，失败集单独计数",
              ok.Count == 2 && ok[0].Ep == 1 && ok[1].Ep == 3 && failed == 1,
              $"{ok.Count} 条 / 失败 {failed}");

        var noId = EpisodeApis.ParseResult("{\"ok\":false,\"reason\":\"no-id\"}", out _, out var why);
        Check("播放接口：取不到剧 ID 时明确返回失败原因（不抛异常）",
              noId.Count == 0 && why == "no-id", why);

        var junk = EpisodeApis.ParseResult("这不是 JSON", out _, out var whyJunk);
        Check("播放接口：返回非 JSON 时安全降级", junk.Count == 0 && whyJunk.Length > 0, whyJunk);

        // 换域名后适配器必须仍然命中：hosts 要能被域名档案或站点档案覆盖（否则换镜像域就静默失效）
        var uncovered = new List<string>();
        foreach (var a in all)
        {
            foreach (var h in a.Hosts)
            {
                var known = SiteDomains.All.Any(d =>
                    d.Latest.Equals(h, StringComparison.OrdinalIgnoreCase) ||
                    d.Mirrors.Any(m => m.Equals(h, StringComparison.OrdinalIgnoreCase)));
                var inProfile = SiteProfiles.All.Any(p => p.Hosts.Any(x =>
                    x.Equals(h, StringComparison.OrdinalIgnoreCase) ||
                    h.EndsWith("." + x, StringComparison.OrdinalIgnoreCase) ||
                    x.EndsWith("." + h, StringComparison.OrdinalIgnoreCase)));
                if (!known && !inProfile) uncovered.Add($"{a.Site}:{h}");
            }
        }
        Check("播放接口：每个适配器的域名都在域名档案 / 站点档案里（换镜像域仍命中）",
              uncovered.Count == 0, string.Join(", ", uncovered.Take(8)));

        // ── 「从页面 JSON 取 ID」通道 ──
        // 香蕉详情页没有 <video>（content_id 只在 #page-data 的 id 上），妈妈 URL 上只有 slug
        // （数字 dramaId 只在 Nuxt payload 里）。这条通道没接上，这两站永远只能退回逐集链路。
        var xj = EpisodeApis.For("https://xjdj01.com/detail/doymen4nriqd/");
        Check("播放接口：香蕉从 #page-data 取 content_id（详情页无 <video> 也能取）",
              xj?.IdJson == "page-data|id", xj?.IdJson ?? "没配");

        Check("播放接口：香蕉分集 ID 有选集网格兜底（页内 JSON 没分集表时）",
              xj is not null && xj.ChaptersDom.Contains("data-chapter-id") &&
              xj.ChaptersDomAttr == "data-chapter-id",
              xj?.ChaptersDom ?? "没配");

        var mama = EpisodeApis.For("https://mamatest.shop/drama/d43392/ep-1");
        Check("播放接口：妈妈从 Nuxt 扁平数组解引用取 dramaId",
              mama?.IdJson == "__NUXT_DATA__|@nuxt:episodes:id", mama?.IdJson ?? "没配");

        // 妈妈的 URL 只有 slug：一旦配了 idPattern 并把 slug 当 dramaId 用，接口必然空 data，
        // 而且失败得很安静（200 + 空对象），所以这两条必须同时成立
        Check("播放接口：妈妈不拿 slug 当 dramaId（必须没有 idPattern）",
              mama is not null && mama.IdPattern.Length == 0, mama?.IdPattern ?? "对象为空");

        Check("播放接口：idJson 优先于 URL 捕获（香蕉/妈妈的 URL 里没有可用 ID）",
              EpisodeApis.BuildScript(xj!, 1, 1).IndexOf("idFromJson(C.idJson)", StringComparison.Ordinal) <
              EpisodeApis.BuildScript(xj!, 1, 1).IndexOf("C.idPattern", StringComparison.Ordinal),
              "顺序反了：会先把 slug 当 ID 用");

        // ── season：2048 一次拿整季 + 解码代理改写 ──
        var d2048 = EpisodeApis.For("https://2048ai.vip/media/short-dramas/355/episodes/1");
        Check("播放接口：2048 走 season 整季清单（跨域 origin + 分集数组字段齐全）",
              d2048 is not null && d2048.Kind == "season" &&
              d2048.ApiOrigin.Contains("mdaiapi") &&
              d2048.EpisodesPath == "data.episodes" &&
              d2048.EpNoField == "episodeNo" && d2048.EpUrlField == "videoUrl",
              d2048?.Kind ?? "没命中");

        // 剧名也要从接口拿：2048 的 <title> 会被站点改写成站名（实测一次「2048 AI短剧」），
        // 而 data.episodes[0].title = 「小姨和妈妈一起欺负我：第1集」是稳定的。
        // 路径带数字下标，dig 必须支持数组索引（原先只认对象属性）。
        Check("播放接口：2048 从接口取剧名（titlePath 指向数组下标）",
              d2048 is not null && d2048.TitlePath == "data.episodes.0.title",
              d2048?.TitlePath ?? "空");

        // 剧名修正：接口名清洗后应得到「小姨和妈妈一起欺负我」，而不是站点名
        var titleFixed = M3U8DL.Browser.SeriesName.Clean("小姨和妈妈一起欺负我：第1集");
        Check("剧名清洗：接口给的「剧名：第N集」能还原成剧名",
              titleFixed == "小姨和妈妈一起欺负我", titleFixed);

        // 裸 CDN 地址（jpd/jpe/jpf，不带 query）直连必 403，必须改写成解码代理；
        // {path} 占位符丢了就等于把所有集都指向同一个地址
        Check("播放接口：2048 裸地址改写成解码代理（模板含 {path} 且匹配 jp*）",
              d2048 is not null && d2048.ProxyPath.Contains("decode/by/path") &&
              d2048.ProxyPath.Contains("{path}") &&
              d2048.ProxyMatch.Contains("jp") &&
              d2048.PreviewProxyPath.Contains("{path}"),
              d2048?.ProxyPath ?? "没配");

        var jsSeason = EpisodeApis.BuildScript(d2048!, 1, 6);
        Check("播放接口：season 脚本一次请求（带 origin、带代理改写、不做 20 集分块）",
              jsSeason.Contains("seasonOnce") && jsSeason.Contains("decode/by/path") &&
              jsSeason.Contains("encodeURIComponent") && jsSeason.Contains("mdaiapi") &&
              !jsSeason.Contains("%CFG%"),
              jsSeason.Length.ToString());

        // 相对地址（jpe/…）必须用同剧绝对地址推出的媒体域名拼，不能拼成当前播放页的路径
        Check("播放接口：season 脚本用同剧绝对地址推媒体域名（不按播放页拼相对地址）",
              jsSeason.Contains("mediaBase"), "缺 mediaBase 推导");

        // ── HTTP 直取通道（站点卡死渲染进程时的唯一出路）──
        // 香蕉的播放页会把主线程占死：Runtime.evaluate 与 Network.getResponseBody 一起超时，
        // 页内 fetch 压根发不出去。它的接口不需要会话，所以必须有一条 C# 侧的通路。
        Check("播放接口：香蕉走 HTTP 直取（httpMode），黄桃/黄瓜仍走页内",
              xj is not null && xj.HttpMode && tao is not null && !tao.HttpMode,
              $"香蕉={xj?.HttpMode} 黄桃={tao?.HttpMode}");

        Check("播放接口：HTTP 通道只接 post / season（edge 要页面补设备头，C# 补不出来）",
              EpisodeApiHttp.Supports(EpisodeApis.For("https://xjdj01.com/detail/x/")!) &&
              EpisodeApiHttp.Supports(d2048!) &&
              !EpisodeApiHttp.Supports(tao!),
              "支持范围不对");

        var baseRaw = "https://madou.ymkizv84.work/jpd/20261204/jj/rj/gy/j5/abc.m3u8";
        var rewritten = EpisodeApiHttp.RewriteForTest(d2048!, baseRaw, "");
        Check("播放接口：2048 裸 CDN 地址改写成解码代理（路径去掉前导斜杠并转义）",
              rewritten.StartsWith("https://gwbe.jw5cqzrc.work/api/resource-pool/m3u8/decode/by/path?path=") &&
              rewritten.Contains("jpd%2F20261204") && !rewritten.Contains("%2Fjpd"),
              rewritten);

        var relRewritten = EpisodeApiHttp.RewriteForTest(
            d2048!, "jpe/20261204/de/nd/yz/gy/x.m3u8", "https://madou.ymkizv84.work/");
        Check("播放接口：2048 相对地址直接按路径改写（不能拼成播放页路径）",
              relRewritten.Contains("decode/by/path?path=jpe%2F") &&
              !relRewritten.Contains("2048ai.vip") && !relRewritten.Contains("/media/"),
              relRewritten);

        Check("播放接口：2048 已经是代理地址的不再套一层，非 m3u8 的不动",
              EpisodeApiHttp.RewriteForTest(d2048!,
                  "https://gwbe.jw5cqzrc.work/api/resource-pool/m3u8/decode/by/path?path=jpd%2Fx.m3u8", "")
                  .Contains("decode/by/path?path=jpd") &&
              EpisodeApiHttp.RewriteForTest(d2048!, "https://cdn/x/seg-1.ts", "")
                  == "https://cdn/x/seg-1.ts",
              "重复套代理或误改分片");

        // ── 入库兜底：嗅探 / 补漏拿到的裸 CDN 也不能漏 ──
        // 接口通道自己会改写（上一条测的就是它），但 CDP 嗅探、响应体扫描、补漏拿到的是
        // 页面里的原始地址。2048 的裸链直连必 403 —— 一旦进表，用户点下载看到的就是「CDN 403」。
        var rwSn = new MediaSniffer { UrlRewriter = (u, p) => EpisodeApiHttp.RewriteForSite(u, p) };
        const string page2048 = "https://2048ai.vip/media/short-dramas/36/episodes/1";
        var rwItem = rwSn.Add("cdp", baseRaw, ["Referer: " + page2048], "CDP",
                              pageUrl: page2048, episode: 1);
        Check("入库兜底：裸 CDN 进 Add 后被改写成解码代理",
              rwItem is not null &&
              rwItem.Url.StartsWith("https://gwbe.jw5cqzrc.work/api/resource-pool/m3u8/decode/by/path?path=jpd%2F"),
              rwItem?.Url ?? "未入库");

        // 同一集：页面裸链 + 接口解码链 → 必须合并成一行（改写发生在算指纹之前）
        rwSn.Add("api", rwItem!.Url, ["Referer: " + page2048], "播放接口", pageUrl: page2048, episode: 1);
        Check("入库兜底：同集裸链与解码链合并为一行", rwSn.Count == 1, rwSn.Count.ToString());

        // ── 指纹：整季同路径、只有 ?t= 不同的清单 ──
        // 妈妈的接口每集返回 /api/hls/vod.m3u8?t=<token>，t 是易变参数、会被指纹丢掉。
        // 按 URL 判重的话 10 集会被压成 1 条（实测就是这样：接口拿到 10 集，表里只剩 1 条）。
        var sn = new MediaSniffer();
        for (var ep = 1; ep <= 10; ep++)
            sn.Add("api", $"https://mamatest.shop/api/hls/vod.m3u8?t=tok{ep}",
                   ["Referer: https://mamatest.shop/drama/d43392"], "播放接口",
                   name: $"有五个姐姐的我 第{ep:00}集", episode: ep,
                   keyOverride: $"api|mamatest.shop/@d43392|{ep}", replaceUrlOnHit: true);
        Check("播放接口：token 不同的整季清单不合并（按剧+集号定指纹）",
              sn.Count == 10, sn.Count + " 条");

        sn.Add("api", "https://mamatest.shop/api/hls/vod.m3u8?t=freshtoken",
               ["Referer: https://mamatest.shop/drama/d43392"], "播放接口",
               name: "有五个姐姐的我 第01集", episode: 1,
               keyOverride: "api|mamatest.shop/@d43392|1", replaceUrlOnHit: true);
        var first = sn.Snapshot().FirstOrDefault(m => m.EpisodeNo == 1);
        Check("播放接口：同集重跑只换地址不加行（token 刷新后签名不过期）",
              sn.Count == 10 && first is not null && first.Url.Contains("freshtoken"),
              $"{sn.Count} 条 · {first?.Url}");

        // 解码代理地址：真实扩展名藏在查询参数里（?path=jpd%2F…%2Fx.m3u8）。
        // 只按 path 判「像不像媒体」会把整季合法地址全部拒掉 —— 2048 实测 7 集一条都入不了库。
        Check("媒体判定：解码代理地址（扩展名在 query 里）算媒体",
              MediaSniffer.LooksLikeMedia(
                  "https://gwbe.jw5cqzrc.work/api/resource-pool/m3u8/decode/by/path?path=jpd%2F20261204%2Fx.m3u8") &&
              !MediaSniffer.LooksLikeMedia("https://gwbe.jw5cqzrc.work/api/resource-pool/m3u8/decode/by/path?path=abc"),
              "代理地址被误判");
    }

    /// <summary>
    /// 用适配器里的密钥把明文加密成「站点响应形状」（<c>{"errcode":0,"data":"&lt;base64&gt;"}</c>），
    /// 再走一遍 <see cref="ApiCrypto.TryDecrypt"/>。跑不通就说明 key/iv/模式/取值路径里有一个写错了 ——
    /// 这类错在真机上的表现只有一句「0 条」，很难反推。
    /// </summary>
    static bool RoundTrip(ApiCrypto c, string plain)
    {
        var key = Encoding.UTF8.GetBytes(c.Key);
        var iv = Encoding.UTF8.GetBytes(c.Iv);
        using var aes = System.Security.Cryptography.Aes.Create();
        aes.Key = key;
        aes.IV = iv;
        aes.Mode = System.Security.Cryptography.CipherMode.CBC;
        aes.Padding = System.Security.Cryptography.PaddingMode.PKCS7;
        using var enc = aes.CreateEncryptor();
        var raw = Encoding.UTF8.GetBytes(plain);
        var cipher = enc.TransformFinalBlock(raw, 0, raw.Length);
        var wrap = "{\"errcode\":0,\"data\":\"" + Convert.ToBase64String(cipher) + "\"}";
        return c.TryDecrypt(wrap, out var back) && back == plain;
    }

    /// <summary>剧名只保留书名号里的内容；没有书名号时剥掉「AI成人短剧」「合集」「第N集」等字样。</summary>
    static void NameCleaning()
    {
        Check("剧名：书名号优先，丢掉前后「AI成人短剧」「合集」与站名",
              SeriesName.Clean("AI成人短剧《某剧名》合集 -57吃瓜·短剧频道") == "某剧名",
              SeriesName.Clean("AI成人短剧《某剧名》合集 -57吃瓜·短剧频道"));

        Check("剧名：无书名号时按集号截断并去掉前缀推广词",
              SeriesName.Clean("AI成人短剧 某剧名 第6集 副标题写在这里") == "某剧名",
              SeriesName.Clean("AI成人短剧 某剧名 第6集 副标题写在这里"));

        Check("剧名：无书名号时按集号范围截断",
              SeriesName.Clean("某剧名 第1-3集 副标题") == "某剧名",
              SeriesName.Clean("某剧名 第1-3集 副标题"));

        Check("剧名：裸范围（57-59 集）也截断",
              SeriesName.Clean("某剧名 57-59 隔壁剧情") == "某剧名",
              SeriesName.Clean("某剧名 57-59 隔壁剧情"));

        Check("剧名：书名号后面的「在线观看」不影响结果",
              SeriesName.Clean("《某剧名》在线观看") == "某剧名",
              SeriesName.Clean("《某剧名》在线观看"));

        Check("剧名：「合集 / 全集」结尾被剥掉",
              SeriesName.Clean("某剧名 合集") == "某剧名" && SeriesName.Clean("某剧名全集") == "某剧名",
              SeriesName.Clean("某剧名 合集") + " | " + SeriesName.Clean("某剧名全集"));

        Check("剧名：正常剧名原样保留",
              SeriesName.Clean("某剧名") == "某剧名" && SeriesName.Clean("《某 剧 名》") == "某 剧 名",
              SeriesName.Clean("某剧名") + " | " + SeriesName.Clean("《某 剧 名》"));

        Check("剧名：集号解析支持单集与范围",
              SeriesName.ParseEpisode("某剧 第03集") == (3, 3) &&
              SeriesName.ParseEpisode("某剧 第1-2集") == (1, 2),
              SeriesName.ParseEpisode("某剧 第1-2集").ToString());

        // ── 本轮补充需求：集数前的那一段才是剧名，剧名空格前的一律丢弃 ──
        Check("剧名：集数前最后一段即剧名（双空格也不影响）",
              SeriesName.Clean("AI成人短剧  垃圾堆里的帝王  第7集") == "垃圾堆里的帝王",
              SeriesName.Clean("AI成人短剧  垃圾堆里的帝王  第7集"));
        Check("剧名：不认识的品牌前缀同样按「空格前丢弃」处理",
              SeriesName.Clean("麻豆传媒 垃圾堆里的帝王 第7集") == "垃圾堆里的帝王",
              SeriesName.Clean("麻豆传媒 垃圾堆里的帝王 第7集"));
        Check("剧名：剧名后的副标题不会被当成剧名",
              SeriesName.Clean("淫荡的妻子们 空姐、医生、女主播…… 第5集") == "淫荡的妻子们",
              SeriesName.Clean("淫荡的妻子们 空姐、医生、女主播…… 第5集"));
        Check("剧名：有书名号时仍以书名号为准（不受空格规则影响）",
              SeriesName.Clean("AI成人短剧《垃圾堆里的帝王》 第7集") == "垃圾堆里的帝王",
              SeriesName.Clean("AI成人短剧《垃圾堆里的帝王》 第7集"));

        // 2048 实测标题：站点品牌 + 「 - 」+ 剧名 + 第N集 + 站名后缀。
        // 分隔符规则会先切出「2048 原创」，所以「取集数前最后一段」必须排在分隔符截断之前。
        Check("剧名：站点品牌 - 剧名 第N集 - 站名（2048 实测）只留剧名",
              SeriesName.Clean("2048 原创 - 被同学强奸的巨乳妈妈 第1集 - AI短剧") == "被同学强奸的巨乳妈妈",
              SeriesName.Clean("2048 原创 - 被同学强奸的巨乳妈妈 第1集 - AI短剧"));
        Check("剧名：集数在前的标题（第1集 - 剧名）也能洗出剧名",
              SeriesName.Clean("第3集 - 西游释厄传") == "西游释厄传",
              SeriesName.Clean("第3集 - 西游释厄传"));

        // 实测 57 单集页标题（/events/15703/）的真实字符串：空格前后都是干扰项
        const string live = "AI成人短剧 妈妈的春梦 第6集 同一屋檐下的母子暧昧气息逐渐升温禁忌背德的肉欲激情交合释放 -57吃瓜·短剧频道";
        Check("剧名：实测单集页标题洗成「妈妈的春梦」", SeriesName.Clean(live) == "妈妈的春梦", SeriesName.Clean(live));

        // 单集发布页（57 /events/）与整剧详情页（/dramas/）要走两种流程
        var eventPage = new SeriesDetail("https://57duanju.net/events/15703/", "某剧", "h1", 0, "", [], []);
        var dramaPage = new SeriesDetail("https://57duanju.net/dramas/2005/", "某剧", "og", 6, "播放入口集号", [], []);
        Check("单集页识别：/events/ 判为单集发布页，/dramas/ 判为整剧详情页",
              eventPage.IsSingleEpisodePage && !dramaPage.IsSingleEpisodePage,
              $"{eventPage.IsSingleEpisodePage} / {dramaPage.IsSingleEpisodePage}");
    }

    /// <summary>结果表只显示当前剧；同剧重跑不清空；换剧才清空；/events/ 页靠别名并入。</summary>
    static void ScopeTests()
    {
        var sn = new MediaSniffer();
        var cleared = 0;
        sn.Cleared += () => cleared++;

        sn.SetSeries("x.test/dramas/2005", "某剧", 6, dropForeign: true);
        var mine = sn.Add("", "https://cdn.test/1/index.m3u8", [], "t",
                          pageUrl: "https://x.test/dramas/2005/", episode: 1);
        var foreign = sn.Add("", "https://cdn.test/2/index.m3u8", [], "t",
                             pageUrl: "https://x.test/dramas/2006/", episode: 1);
        Check("作用域：只收本剧的流，别的剧被挡掉",
              mine is not null && foreign is null && sn.Count == 1 && sn.OutOfScope >= 1,
              $"count={sn.Count} out={sn.OutOfScope}");
        Check("作用域：界面兜底判断 IsInScope 与写入端一致",
              sn.IsInScope(mine!) && !sn.IsInScope(new SniffedMedia
              {
                  Url = "https://cdn.test/9/index.m3u8",
                  PageUrl = "https://x.test/dramas/2007/",
                  Name = "别的剧 第01集",
              }));

        // 同一部剧重跑：dropForeign=false，已有结果必须还在（未爬全不清空）
        sn.SetSeries("x.test/dramas/2005", "某剧", 6, dropForeign: false);
        Check("作用域：同剧重跑不清空已有结果", sn.Count == 1 && cleared == 0, $"count={sn.Count} cleared={cleared}");

        // 57 的详情页与事件页：URL 不同源，靠别名并入同一作用域
        sn.SetSeries("x.test/dramas/2005", "某剧", 6, dropForeign: false,
                     aliases: ["x.test/events/15703"]);
        var fromEvent = sn.Add("", "https://cdn.test/3/index.m3u8", [], "t",
                               pageUrl: "https://x.test/events/15703/", episode: 6);
        Check("作用域：/events/ 分集发布页通过别名并入本剧",
              fromEvent is not null && sn.Count == 2, $"count={sn.Count}");

        // 真的换剧：清空并通知界面
        sn.SetSeries("x.test/dramas/2007", "别的剧", 8, dropForeign: true);
        Check("作用域：换剧才清空，并通知界面清表",
              sn.Count == 0 && cleared == 1, $"count={sn.Count} cleared={cleared}");

        // 剧键：/dramas/2005/ 与 /dramas/2006/ 必须是两部剧（以前数字段被当集号抹掉，全站一个键）
        var k5 = MediaSniffer.SeriesKeyOf("https://57duanju.net/dramas/2005/");
        var k6 = MediaSniffer.SeriesKeyOf("https://57duanju.net/dramas/2006/");
        Check("剧键：/dramas/{剧ID}/ 保留剧 ID，不同剧不同键",
              k5.EndsWith("dramas/2005") && k6.EndsWith("dramas/2006") && k5 != k6, k5 + " | " + k6);

        var ev = MediaSniffer.SeriesKeyOf("https://57duanju.net/events/15703/");
        Check("剧键：/events/{事件ID}/ 保留事件 ID", ev.EndsWith("events/15703"), ev);

        var ep1 = MediaSniffer.SeriesKeyOf("https://h.test/video/4668/");
        var ep2 = MediaSniffer.SeriesKeyOf("https://h.test/video/4668/2/");
        var ep2b = MediaSniffer.SeriesKeyOf("https://h.test/video/4668/ep-2/");
        Check("剧键：第 1 集根路径与第 N 集路径同键",
              ep1 == ep2 && ep2 == ep2b, ep1 + " | " + ep2 + " | " + ep2b);

        SlugPlayRoutes();
    }

    /// <summary>
    /// 橙果 <c>/drama/{slug}</c> + <c>/play/{slug}/{集}</c>：路由里没有 ep 字样，末段就是集号。
    /// 修之前整部剧 13 集全部抓到了却「0/13 集 · 缺 1..13」，还因为底部推荐卡
    /// <c>/play/3-1000-9466/8</c> 把总集数声明成 9466 集。
    /// </summary>
    static void SlugPlayRoutes()
    {
        Check("橙果：/play/{剧ID}/{集} 末段认成集号",
              MediaSniffer.EpisodeOfUrl("https://chengguodj.com/play/18-1955-9f8f/7") == 7,
              MediaSniffer.EpisodeOfUrl("https://chengguodj.com/play/18-1955-9f8f/7").ToString());

        Check("橙果：/play/{剧ID} 单段不当集号（那是「第 N 部剧」）",
              MediaSniffer.EpisodeOfUrl("https://chengguodj.com/play/12") == 0,
              MediaSniffer.EpisodeOfUrl("https://chengguodj.com/play/12").ToString());

        var k1 = MediaSniffer.SeriesKeyOf("https://chengguodj.com/play/18-1955-9f8f/1");
        var k13 = MediaSniffer.SeriesKeyOf("https://chengguodj.com/play/18-1955-9f8f/13");
        Check("橙果：slug 分集地址同剧键（否则每集都判成换剧、结果表被清空）",
              k1 == k13 && k1.EndsWith("@18-1955-9f8f"), k1 + " | " + k13);

        // 香蕉短剧：详情 /detail/{ID}/ 上只有「立即播放」一个入口，指向 /video/{ID}/。
        // 两条路由不同键时，这条播放链接会被当「别的剧」剔掉（实测保留 0 条、覆盖 0/N）。
        var bDetail = MediaSniffer.SeriesKeyOf("https://xjdj01.com/detail/6591/");
        var bPlay = MediaSniffer.SeriesKeyOf("https://xjdj01.com/video/6591/");
        Check("香蕉：详情页与播放入口同剧键",
              bDetail == bPlay && bDetail.EndsWith("@6591"), bDetail + " | " + bPlay);
        Check("香蕉：4 位纯数字剧 ID 仍能当令牌（以前被当集号排除）",
              MediaSniffer.DramaToken("https://xjdj01.com/detail/6591/") == "6591",
              MediaSniffer.DramaToken("https://xjdj01.com/detail/6591/"));
        Check("香蕉：同 ID 的推荐位（别的剧）令牌不同",
              MediaSniffer.DramaToken("https://xjdj01.com/detail/4767/") != "6591",
              MediaSniffer.DramaToken("https://xjdj01.com/detail/4767/"));

        // 黄桃（aihuangdou）：详情 /drama/{id}/、播放 /video/{id}/，与香蕉同形
        var hDetail = MediaSniffer.SeriesKeyOf("https://aihuangdou.com/drama/38246/");
        var hPlay = MediaSniffer.SeriesKeyOf("https://aihuangdou.com/video/38246/");
        Check("黄桃：详情页与播放入口同剧键",
              hDetail == hPlay && hDetail.EndsWith("@38246"), hDetail + " | " + hPlay);
        Check("黄桃：/video/{id}/{集}/ 的集号能认出来（第 1 集省略集号）",
              MediaSniffer.EpisodeOfUrl("https://bf4a33.mcdkghtu.cc/video/38244/2/") == 2
              && MediaSniffer.EpisodeOfUrl("https://bf4a33.mcdkghtu.cc/video/38244/") == 0,
              MediaSniffer.EpisodeOfUrl("https://bf4a33.mcdkghtu.cc/video/38244/2/") + " | "
              + MediaSniffer.EpisodeOfUrl("https://bf4a33.mcdkghtu.cc/video/38244/"));

        // AI不用钱：分集 /play/{剧ID}-{线路}-{集}/，详情 /detail/{剧ID}/
        var a1 = MediaSniffer.SeriesKeyOf("https://aibyq.cc/play/3690-1-1/");
        var a4 = MediaSniffer.SeriesKeyOf("https://aibyq.cc/play/3690-1-4/");
        var aD = MediaSniffer.SeriesKeyOf("https://aibyq.cc/detail/3690/");
        Check("AI不用钱：{ID}-{线路}-{集} 的分集地址同剧键、且与详情页同键",
              a1 == a4 && a1 == aD && a1.EndsWith("@3690"), $"{a1} | {a4} | {aD}");
        Check("AI不用钱：{ID}-{线路}-{集} 的集号能认出来、令牌取剧 ID",
              MediaSniffer.EpisodeOfUrl("https://aibyq.cc/play/3690-1-4/") == 4
              && MediaSniffer.DramaToken("https://aibyq.cc/play/3690-1-4/") == "3690"
              && MediaSniffer.DramaToken("https://aibyq.cc/detail/3690/") == "3690",
              MediaSniffer.EpisodeOfUrl("https://aibyq.cc/play/3690-1-4/") + " | "
              + MediaSniffer.DramaToken("https://aibyq.cc/play/3690-1-4/"));

        // 17RIP（苹果CMS）：详情 /voddetail/{id}.html、播放 /vodplay/{id}-{线路}-{集}.html
        var vd = MediaSniffer.SeriesKeyOf("https://17rip.com/voddetail/70913.html");
        var vp = MediaSniffer.SeriesKeyOf("https://17rip.com/vodplay/70913-1-3.html");
        Check("17RIP：详情页与播放页（带 .html 后缀）同剧键",
              vd == vp && vd.EndsWith("@70913"), vd + " | " + vp);
        Check("17RIP：/vodplay/{id}-{线路}-{集}.html 的集号能认出来",
              MediaSniffer.EpisodeOfUrl("https://17rip.com/vodplay/70913-1-3.html") == 3,
              MediaSniffer.EpisodeOfUrl("https://17rip.com/vodplay/70913-1-3.html").ToString());
        Check("17RIP：{ID}-{线路}-{集} 的剧 ID 令牌与详情页一致",
              MediaSniffer.DramaToken("https://17rip.com/vodplay/70913-1-1.html") == "70913"
              && MediaSniffer.DramaToken("https://17rip.com/voddetail/70913.html") == "70913",
              MediaSniffer.DramaToken("https://17rip.com/vodplay/70913-1-1.html") + " | "
              + MediaSniffer.DramaToken("https://17rip.com/voddetail/70913.html"));

        var dToken = MediaSniffer.DramaToken("https://chengguodj.com/drama/18-1955-9f8f");
        var pToken = MediaSniffer.DramaToken("https://chengguodj.com/play/18-1955-9f8f/1");
        var other = MediaSniffer.DramaToken("https://chengguodj.com/play/3-1000-9466/8");
        Check("剧 ID 令牌：详情页与分集页一致，推荐位（别的剧）不一致",
              dToken == "18-1955-9f8f" && pToken == dToken && other != dToken,
              $"{dToken} | {pToken} | {other}");

        Check("剧 ID 令牌：/dramas/{纯数字ID}/ 不猜（57 网走剧键 + 别名，不能误剔）",
              MediaSniffer.DramaToken("https://57duanju.net/dramas/2005/") == "",
              MediaSniffer.DramaToken("https://57duanju.net/dramas/2005/"));

        Check("剧 ID 令牌：黄果 /video/{集ID}/ 每集 ID 不同 → 不猜，走原有同键/选择器逻辑",
              MediaSniffer.DramaToken("https://huangguoai.com/video/10586/") == "10586" &&
              MediaSniffer.DramaToken("https://huangguoai.com/video/10999/") == "10999" &&
              MediaSniffer.DramaToken("https://huangguoai.com/video/10586/ep-2/") == "10586",
              MediaSniffer.DramaToken("https://huangguoai.com/video/10586/ep-2/"));

        // AI不用钱：每集都是 /huangguo.php?ac=media&t=<token>，靠 Content-Type 才认得出是 m3u8。
        // 地址判不出集 → 必须走内容指纹，否则第 2~8 集全撞成第 1 集（实测 8 集只入库 1 条）。
        Check("AI不用钱：接口式播放列表（无扩展名 + 只有签名参数）要按内容定身份",
              MediaSniffer.IsOpaquePlaylist("https://aibyq.cc/huangguo.php?ac=media&t=AAA", "application/vnd.apple.mpegurl")
              && MediaSniffer.IsOpaquePlaylist("https://aibyq.cc/huangguo.php?ac=media&t=BBB", "application/vnd.apple.mpegurl"),
              "两集的地址按 URL 完全相同，只能靠内容指纹区分");
        Check("接口式判定：带 .m3u8 / 带内容参数(id) / 非媒体 都不该走内容指纹",
              !MediaSniffer.IsOpaquePlaylist("https://cdn.test/s1/index.m3u8")
              && !MediaSniffer.IsOpaquePlaylist("https://aibyq.cc/api.php?id=14799&token=x", "application/vnd.apple.mpegurl")
              && !MediaSniffer.IsOpaquePlaylist("https://aibyq.cc/huangguo.php?ac=media&t=AAA", "binary/octet-stream"),
              "只有「无扩展名 + 查询串全是签名」的播放列表才算");

        var body1 = "#EXTM3U\n#EXT-X-KEY:METHOD=AES-128,URI=\"/huangguo.php?ac=media&t=AAA\"\n"
                    + "#EXTINF:5.600,\n/huangguo.php?ac=media&t=s1\n#EXTINF:4.767,\n/huangguo.php?ac=media&t=s2\n";
        var body1Again = body1.Replace("AAA", "ZZZ").Replace("t=s1", "t=q1").Replace("t=s2", "t=q2");
        var body2 = body1.Replace("5.600", "5.000").Replace("4.767", "4.100");
        var f1 = MediaSniffer.ContentFingerprint(body1);
        Check("内容指纹：换一批 token 重拉同一集 → 指纹不变；不同集（时长序列不同）→ 指纹不同",
              f1.Length == 16 && f1 == MediaSniffer.ContentFingerprint(body1Again)
              && f1 != MediaSniffer.ContentFingerprint(body2),
              $"{f1} | {MediaSniffer.ContentFingerprint(body1Again)} | {MediaSniffer.ContentFingerprint(body2)}");

        // 荔枝实测：真源被拦时播放器回落到 hls.js 官方 demo，页面照样能播、抓包也有一条 m3u8，
        // 于是「第 1 集抓到了」——下载下来是别人的测试片，还显示「完整」。
        var demoSink = new MediaSniffer();
        demoSink.SetPage("某剧", "https://liz01.com/drama/352/ep-1/");
        var demoAdded = demoSink.Add("", "https://test-streams.mux.dev/x36xhzz/x36xhzz.m3u8", [], "网络响应",
                                     pageUrl: "https://liz01.com/drama/352/ep-1/");
        Check("演示流不能入库：播放器回落的 hls.js demo 不是本剧的流",
              demoAdded is null && demoSink.Snapshot().Count == 0
              && MediaSniffer.IsDemoStream("https://test-streams.mux.dev/x36xhzz/x36xhzz.m3u8")
              && !MediaSniffer.IsDemoStream("https://cdn.test/vod/1/index.m3u8"),
              "test-streams.mux.dev 必须被判掉，真实 CDN 不受影响");
    }

    /// <summary>覆盖集号：单集、范围、同集多线路、名字回填都要算进完整性。</summary>
    static void CoverageTests()
    {
        var sn = new MediaSniffer();
        sn.SetPage("某剧", "https://x.test/dramas/2005/");
        sn.Add("", "https://cdn.test/s1/index.m3u8", [], "t",
               name: "某剧 第01集", pageUrl: "https://x.test/dramas/2005/", episode: 1);
        sn.Add("", "https://cdn.test/s2/index.m3u8", [], "t",
               name: "某剧 第1-2集", pageUrl: "https://x.test/dramas/2005/", episode: 1, episodeTo: 2);
        sn.Add("", "https://cdn.test/s6/index.m3u8", [], "t",
               name: "某剧 第06集", pageUrl: "https://x.test/dramas/2005/");
        var covered = sn.CoveredEpisodes();
        Check("覆盖集号：单集 + 范围 + 名字回填都算进完整性",
              covered.SetEquals([1, 2, 6]), string.Join(",", covered.OrderBy(x => x)));

        var noEp = new MediaSniffer();
        noEp.SetPage("某剧 第1集", "https://x.test/play/1");
        noEp.Add("", "https://cdn.test/n/index.m3u8", [], "t");
        var marked = noEp.AssignUnnumbered(1, "https://x.test/play/1");
        Check("覆盖集号：详情页即第 1 集时能把无集号的流补记为第01集",
              marked == 1 && noEp.CoveredEpisodes().Contains(1) &&
              (noEp.Snapshot()[0].Name.Contains("第01集")),
              noEp.Snapshot()[0].Name);

        // 同集多线路：按链接去重后仍保留多条，但集号不重复计数
        var multi = new MediaSniffer();
        multi.Add("", "https://cdn.test/a/index.m3u8", [], "t", name: "某剧 第03集", episode: 3);
        multi.Add("", "https://cdn.test/b/index.m3u8", [], "t", name: "某剧 第03集 线路2", episode: 3);
        Check("覆盖集号：同集多线路保留两条流，但只算 1 集",
              multi.Count == 2 && multi.CoveredEpisodes().Count == 1,
              $"count={multi.Count} eps={multi.CoveredEpisodes().Count}");

        // 按链接去重：同一个地址重复入库只留一条
        var dup = new MediaSniffer();
        dup.Add("", "https://cdn.test/dup/index.m3u8", [], "t", name: "某剧 第01集", episode: 1);
        dup.Add("", "https://cdn.test/dup/index.m3u8", [], "t", name: "某剧 第01集 线路2", episode: 1);
        Check("按链接地址去重：同地址只入库一次", dup.Count == 1, dup.Count.ToString());

        // 接口通道给的集号不被 Referer 归一顶掉：2048 实测 7 条整季地址全部 Referer=详情页，
        // 收尾按 Referer 重标把 7 集压成第 1 集，摘要从 7/7 崩成 1/7。
        var auth = new MediaSniffer();
        auth.SetPage("某剧", "https://x.test/short-dramas/355/episodes/1");
        for (var ep = 1; ep <= 3; ep++)
            auth.Add("", $"https://cdn.test/dec?path=e{ep}.m3u8", ["Referer: https://x.test/short-dramas/355/episodes/1"],
                     "播放接口", name: $"某剧 第{ep:00}集", episode: ep, keyOverride: $"api|x|{ep}",
                     epAuthoritative: true);
        var relabeled = auth.RelabelByReferer();
        Check("接口集号：Referer 归一不得改写接口按集给出的集号",
              relabeled == 0 && auth.CoveredEpisodes().SetEquals([1, 2, 3]),
              $"relabeled={relabeled} eps={string.Join(",", auth.CoveredEpisodes().OrderBy(x => x))}");

        // 同一批条目如果是 CDP 抓的（无权威标记），Referer 归一照常生效
        var cdp = new MediaSniffer();
        cdp.SetPage("某剧", "https://x.test/short-dramas/355/episodes/1");
        cdp.Add("", "https://cdn.test/cdp/e1.m3u8", ["Referer: https://x.test/short-dramas/355/episodes/3"],
                "响应体", name: "某剧 第01集", episode: 1);
        var cdpRelabel = cdp.RelabelByReferer();
        Check("接口集号：非接口来源仍按 Referer 纠正（不能误伤既有行为）",
              cdpRelabel == 1 && cdp.CoveredEpisodes().Contains(3),
              $"relabeled={cdpRelabel} eps={string.Join(",", cdp.CoveredEpisodes().OrderBy(x => x))}");
    }

    /// <summary>57 网：/dramas/ 的 data-play 按「集号范围 + 地址顺序」映射到第 1..N 集，Referer 用事件页。</summary>
    static void FiftySevenMapping()
    {
        var plays = new List<SeriesPlay>
        {
            new("某剧 1-2 副标题", 1, 2,
                ["https://cdn.test/e1.m3u8", "https://cdn.test/e2.m3u8"], "14755"),
            new("某剧 3-5集 副标题", 3, 5,
                ["https://cdn.test/e3.m3u8", "https://cdn.test/e4.m3u8", "https://cdn.test/e5.m3u8"], "14831"),
            new("某剧 第6集 副标题", 6, 6, ["https://cdn.test/e6.m3u8"], "15703"),
        };
        var detail = new SeriesDetail("https://57duanju.net/dramas/2005/", "某剧", "og", 6, "播放入口集号", plays, []);
        var mapped = SeriesDetailReader.MapPlays(detail);

        Check("57映射：3 个事件入口 → 6 集，集号连续",
              mapped.Count == 6 && mapped.Select(m => m.Ep).SequenceEqual([1, 2, 3, 4, 5, 6]),
              string.Join(",", mapped.Select(m => m.Ep)));
        Check("57映射：名称带剧名与集号（第01集…第06集）",
              mapped.All(m => m.Name.StartsWith("某剧 第")) && mapped[5].Name.Contains("第06集"),
              mapped[5].Name);
        Check("57映射：Referer 用事件页而不是详情页",
              mapped[0].Referer.Contains("/events/14755/") && mapped[5].Referer.Contains("/events/15703/"),
              mapped[0].Referer);

        var aliases = detail.ScopeAliases();
        Check("57映射：/events/ 地址全部并入作用域别名",
              aliases.Count == 3 && aliases.Any(a => a.EndsWith("events/14755")), string.Join(",", aliases));

        // 一个事件 1 个地址覆盖 2 集：一条流算 1-2 集，不能当成「缺第 2 集」
        var one = new SeriesDetail("https://57duanju.net/events/1/", "某剧", "title", 2, "播放入口集号",
            [new SeriesPlay("某剧 1-2集", 1, 2, ["https://cdn.test/one.m3u8"], "1")], []);
        var mappedOne = SeriesDetailReader.MapPlays(one);
        Check("57映射：一个地址覆盖 1-2 集时记成单条范围",
              mappedOne.Count == 1 && mappedOne[0].Ep == 1 && mappedOne[0].EpTo == 2 &&
              mappedOne[0].Name.Contains("第01-02集"), mappedOne[0].Name);

        // 地址比集数多：多出来的当同集线路，不算新集
        var extra = new SeriesDetail("https://57duanju.net/dramas/9/", "某剧", "og", 2, "播放入口集号",
            [new SeriesPlay("某剧 1-2集", 1, 2,
                ["https://cdn.test/x1.m3u8", "https://cdn.test/x2.m3u8", "https://cdn.test/x3.m3u8"], "9")], []);
        var mappedExtra = SeriesDetailReader.MapPlays(extra);
        Check("57映射：地址多于集数时算同集线路（集号仍为 1、2）",
              mappedExtra.Count == 3 && mappedExtra[2].Ep == 2 && mappedExtra[2].Name.Contains("线路2"),
              mappedExtra[2].Name);

        // 探针 JSON：书名号 → 剧名；numberOfEpisodes=3（事件数）不能盖过集号范围给出的 6
        const string json = """
            {"url":"https://57duanju.net/dramas/2005/","title":"AI成人短剧《某剧名》合集 -57吃瓜·短剧频道",
             "names":[{"v":"AI成人短剧《某剧名》合集 -57吃瓜·短剧频道","src":"og"},
                      {"v":"AI成人短剧 某剧名 第6集 副标题","src":"h1"}],
             "ldTotal":3,"bodyTotal":0,
             "plays":[{"t":"某剧名 1-2 副标题","e":"14755","s":["https://cdn.test/p1.m3u8","https://cdn.test/p2.m3u8"]},
                      {"t":"某剧名 3-5集","e":"14831","s":["https://cdn.test/p3.m3u8","https://cdn.test/p4.m3u8","https://cdn.test/p5.m3u8"]},
                      {"t":"某剧名 第6集","e":"15703","s":["https://cdn.test/p6.m3u8"]}],
             "links":[]}
            """;
        var parsed = SeriesDetailReader.Parse(json, "https://57duanju.net/dramas/2005/");
        Check("详情识别：剧名取书名号内容", parsed?.Title == "某剧名", parsed?.Title ?? "(null)");
        Check("详情识别：总集数取播放入口范围（6），不是 JSON-LD 的事件数（3）",
              parsed?.Total == 6 && parsed?.TotalSource == "播放入口集号",
              $"{parsed?.Total} / {parsed?.TotalSource}");

        // ── 实测形态：57 的入口标题大量是「剧名 1-3 副标题」，既没「第」也没「集」 ──
        // 实测 /dramas/1451/：1-3 / 4-5集 / 第6集 / 7-8 / 9-10 —— 真总集数 10，
        // 只认带「集」的写法会算成 6，完整性校验于是把 4 集当成「已完整」。
        var bare = new List<SeriesPlay>
        {
            new("某剧 1-3 副标题", SeriesName.ParseEpisode("某剧 1-3 副标题").Start,
                SeriesName.ParseEpisode("某剧 1-3 副标题").End,
                ["https://cdn.test/b1.m3u8", "https://cdn.test/b2.m3u8", "https://cdn.test/b3.m3u8"], "1"),
            new("某剧 4-5集 副标题", 4, 5, ["https://cdn.test/b4.m3u8", "https://cdn.test/b5.m3u8"], "2"),
            new("某剧 第6集", 6, 6, ["https://cdn.test/b6.m3u8"], "3"),
            new("某剧 7-8 副标题", SeriesName.ParseEpisode("某剧 7-8 副标题").Start,
                SeriesName.ParseEpisode("某剧 7-8 副标题").End, ["https://cdn.test/b7.m3u8", "https://cdn.test/b8.m3u8"], "4"),
            new("某剧 9-10 副标题", SeriesName.ParseEpisode("某剧 9-10 副标题").Start,
                SeriesName.ParseEpisode("某剧 9-10 副标题").End, ["https://cdn.test/b9.m3u8", "https://cdn.test/b10.m3u8"], "5"),
        };
        var bareDetail = new SeriesDetail("https://57duanju.net/dramas/1451/", "某剧", "og", 0, "", bare, []);
        var bareMapped = SeriesDetailReader.MapPlays(bareDetail);
        Check("集号解析：裸范围「1-3」「7-8」「9-10」都认（实测 57 标题无「第」「集」）",
              SeriesName.ParseEpisode("某剧 1-3 副标题") == (1, 3) &&
              SeriesName.ParseEpisode("某剧 9-10 高冷女总裁") == (9, 10) &&
              SeriesName.ParseEpisode("某剧 4-5集") == (4, 5) &&
              SeriesName.ParseEpisode("某剧 第6集") == (6, 6),
              $"{SeriesName.ParseEpisode("某剧 1-3 副标题")} / {SeriesName.ParseEpisode("某剧 9-10 高冷女总裁")}");
        Check("集号解析：年份/编号不会被当成集号范围（2024-2025 不算）",
              SeriesName.ParseEpisode("某剧 2024-2025 合集") == (0, 0),
              SeriesName.ParseEpisode("某剧 2024-2025 合集").ToString());
        Check("57映射：5 个入口覆盖 1..10 集（裸范围补齐后不再漏 4 集）",
              bareMapped.Count == 10 && bareMapped.Select(m => m.Ep).SequenceEqual(Enumerable.Range(1, 10)),
              string.Join(",", bareMapped.Select(m => m.Ep)));

        // ── 列表页 vs 详情页：分类页一页挂几十部剧，不能当成「这一部剧」抓 ──
        var listing = new SeriesDetail("https://57duanju.net/aichengduanju/", "成人AI短剧", "title", 0, "",
            [], Enumerable.Range(100, 8).Select(i => (1, 1, $"https://57duanju.net/events/{i}/")).ToList());
        Check("列表页识别：分类页（多剧链接 + 无播放入口）判为列表页",
              BrowserSession.LooksLikeListingPage(listing, "https://57duanju.net/aichengduanju/"),
              "listing");
        var detailPage = new SeriesDetail("https://57duanju.net/dramas/2005/", "某剧", "og", 6, "播放入口集号",
            [new SeriesPlay("某剧 1-2", 1, 2, ["https://cdn.test/q1.m3u8"], "14755")],
            Enumerable.Range(1, 6).Select(i => (i, i, $"https://57duanju.net/events/{i}/")).ToList());
        Check("列表页识别：详情页（有播放入口）不算列表页",
              !BrowserSession.LooksLikeListingPage(detailPage, "https://57duanju.net/dramas/2005/"),
              "detail");
        // 回归（野果实测）：主页/分类页的入口会被「剧键不同」整批剔掉，剩 0 条 ——
        // 只看剔完的条数，主页就会被当成「看不出是哪部剧的详情页」，还给出一句「总集数 80」。
        var wiped = new SeriesDetail("https://yeguodj.com/", "野果短剧官网", "title", 80, "分集链接",
            [], []) { RawLinks = 80 };
        Check("列表页识别：剔完链接的主页仍判为列表页（看 RawLinks）",
              BrowserSession.LooksLikeListingPage(wiped, "https://yeguodj.com/"),
              "listing");

        // 基址 = 第 1 集（野果 /drama/video/{id}/）：站点脚本里写的就是 ep===1 ? base : base+'ep-'+ep。
        // 不认这条规则，第 1 集的流永远没有集号 → 完整性校验一直报「缺 1」。
        Check("集号：野果基址 /drama/video/3935/ 判为第 1 集",
              BrowserSession.PageEpisodeOf("https://yeguodj.com/drama/video/3935/") == 1,
              BrowserSession.PageEpisodeOf("https://yeguodj.com/drama/video/3935/").ToString());
        Check("集号：野果 /ep-4/ 仍按地址取第 4 集",
              BrowserSession.PageEpisodeOf("https://yeguodj.com/drama/video/3935/ep-4/") == 4,
              BrowserSession.PageEpisodeOf("https://yeguodj.com/drama/video/3935/ep-4/").ToString());
        // 柚子：/dramas/{slug}/season-1/episode-3/ —— 剧 ID 是 slug，分集带 season 段。
        // 剧键必须把 season-1 一起抹掉，否则详情页的 56 条分集链接会被当「别剧」全剔掉。
        Check("剧键：分季站的 season-N 一起抹掉",
              MediaSniffer.SeriesKeyOf("https://youzidj.com/dramas/ipartment/season-1/episode-3/") ==
              MediaSniffer.SeriesKeyOf("https://youzidj.com/dramas/ipartment/"),
              MediaSniffer.SeriesKeyOf("https://youzidj.com/dramas/ipartment/season-1/episode-3/"));
        Check("剧键：不同剧的 slug 仍然是不同的键",
              MediaSniffer.SeriesKeyOf("https://youzidj.com/dramas/ipartment/season-1/episode-3/") !=
              MediaSniffer.SeriesKeyOf("https://youzidj.com/dramas/other-show/"),
              "keys differ");
        Check("路由匹配：{id} 支持 slug（柚果实测）",
              M3U8DL.Browser.SeriesDetailReader.RouteMatches("/dramas/{id}/", "https://youzidj.com/dramas/ipartment/"),
              "slug route");

        // 档案里写 /drama/{slug}/，妈妈站实际地址不带末尾斜杠（/drama/d43392）。
        // 带着尾巴拼出 /[^/]+//?$ 就永远匹配不上 → 真详情页被判成列表页，分析直接退出。
        Check("路由匹配：档案带末尾斜杠 / 实际地址不带，仍算命中（妈妈站实测）",
              M3U8DL.Browser.SeriesDetailReader.RouteMatches("/drama/{slug}/", "https://mamatest.shop/drama/d43392") &&
              M3U8DL.Browser.SeriesDetailReader.RouteMatches("/drama/{slug}", "https://mamatest.shop/drama/d43392/") &&
              !M3U8DL.Browser.SeriesDetailReader.RouteMatches("/drama/{slug}/", "https://mamatest.shop/drama/d43392/ep-1"),
              "末尾斜杠不兼容");

        Check("集号：详情页不是基址（/drama/detail/3935/）不补集号",
              BrowserSession.PageEpisodeOf("https://yeguodj.com/drama/detail/3935/") == 0,
              BrowserSession.PageEpisodeOf("https://yeguodj.com/drama/detail/3935/").ToString());


        // 并行预取（不开浏览器，直接 HTTP 拉分集页 HTML）也要认得 Nuxt 的 `\u002F` 转义：
        // 橙果实测 HTML 里就是 `https:\u002F\u002Fhls…m3u8?auth_key=…`，不还原的话
        // 「分集页 HTML 里挖不到地址」→ 整站退回逐集开浏览器播，13 集烧 130 秒。
        var found = new List<string>();
        BrowserSession.Extract(
            """
            {"url":"https:\u002F\u002Fhls.ohjzmm.cn\u002Fvideos5\u002Fabc\u002Fabc.m3u8?auth_key=1-2-0-3&v=3"}
            """, "https://chengguodj.com/play/18-1955-9f8f/3", found);
        Check("并行预取：分集页 HTML 里的 \\u002F 转义地址能被还原",
              found.Count == 1 && found[0].StartsWith("https://hls.ohjzmm.cn/videos5/abc/abc.m3u8?auth_key=1-2-0-3"),
              string.Join(" | ", found));
    }

    /// <summary>域名档案：57 的三个域名都归档；发现新域名后 latest 更新并落盘。</summary>
    static void DomainArchive()
    {
        var entry = SiteDomains.For("https://57duanju.net/dramas/2005/");
        Check("域名档案：57 站点有档案且包含最新域名 57chigua.co",
              entry is not null && entry.Mirrors.Contains("57chigua.co") &&
              entry.Mirrors.Contains("57duanju.net") && entry.Mirrors.Contains("57cg9.com"),
              entry?.Label ?? "(null)");

        var swapped = SiteDomains.ReplaceHost("https://57duanju.net/dramas/2005/?x=1", "57chigua.co");
        Check("域名档案：换域名保留路径与查询串",
              swapped.Contains("57chigua.co") && swapped.Contains("/dramas/2005/") && swapped.Contains("x=1"),
              swapped);

        // 用临时档案验证「发现新域名 → 写回文件」，不碰用户真实配置
        var dir = Path.Combine(Path.GetTempPath(), "m3u8dl-dom-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "site-domains.json");
        File.WriteAllText(file, """
            {"sites":[{"id":"t","name":"测试站","latest":"a.example","mirrors":["a.example"]}]}
            """, new UTF8Encoding(false));
        var oldEnv = Environment.GetEnvironmentVariable("M3U8DL_DOMAINS");
        try
        {
            Environment.SetEnvironmentVariable("M3U8DL_DOMAINS", file);
            SiteDomains.Reload();
            var changed = SiteDomains.Record("https://a.example/events/1/", "https://b.example/", "测试发现");
            var saved = File.ReadAllText(file);
            var after = SiteDomains.For("https://b.example/");
            Check("域名档案：发现新域名后更新 latest 并写回文件",
                  changed && saved.Contains("b.example") && after?.Latest == "b.example",
                  after?.Latest ?? "(null)");
        }
        finally
        {
            Environment.SetEnvironmentVariable("M3U8DL_DOMAINS", oldEnv);
            SiteDomains.Reload();
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    /// <summary>广告门 / 详情探针脚本：关键选择器与字段必须在，且注入的 JSON 不破坏脚本。</summary>
    static void GateAndProbeScripts()
    {
        var profile = SiteProfiles.For("https://57duanju.net/dramas/2005/");
        Check("站点配置：57 已登记 /dramas 详情路由与 data-play 选择器",
              profile is not null && profile.DetailRoute.Contains("/dramas/") &&
              profile.EpisodeSelector.Contains("data-play"),
              profile?.Label ?? "(null)");
        Check("站点配置：57 的年龄门按钮已登记", profile?.Ad.Click.Any(c => c.Contains("age-gate-enter")) == true,
              string.Join(",", profile?.Ad.Click ?? []));

        var js = SiteGates.Script(profile);
        Check("广告门脚本：包含年龄门按钮、点击计数与年龄标记",
              js.Contains("#age-gate-enter") && js.Contains("out.clicked") && js.Contains("age_verified"),
              js.Length.ToString());
        Check("广告门脚本：转义后的选择器是合法 JSON（注入不会断句）",
              js.Contains("[\"#age-gate-enter\"") || js.Contains("[\"#age-gate-enter\","), js[..Math.Min(160, js.Length)]);

        var probe = SeriesDetailReader.ProbeJs(null);
        Check("详情探针：覆盖 data-play / data-hls-src / JSON-LD 与正文集数",
              probe.Contains("data-play") &&
              probe.Contains("data-hls-src") &&
              probe.Contains("numberOfEpisodes") &&
              probe.Contains("更新"));

        // 站点配置的分集选择器必须真的注入到页面脚本里：黄果 / 黄瓜 / 2048 的分集入口
        // 是站点私有结构，通用选择器认不出来。
        var withSel = SeriesDetailReader.ProbeJs("[class*='episode'], a[href*='/video/']");
        Check("详情探针：站点配置的分集选择器被注入为 JSON 字符串数组",
              withSel.Contains("var EXTRA=[") && withSel.Contains("[class*='episode']") &&
              !withSel.Contains("__EXTRA__") && !probe.Contains("__EXTRA__"),
              withSel.Length.ToString());
        Check("详情探针：分集选择器里的引号不会破坏脚本（转义为合法 JSON）",
              SeriesDetailReader.ProbeJs("[data-x=\"a\"]").Contains("[data-x=\\\"a\\\"]"),
              SeriesDetailReader.ProbeJs("[data-x=\"a\"]")[..40]);

        // 无集号的站（黄果 /video/{id}/、野果 /drama/video/{id}/）只能按容器顺序编号
        Check("详情探针：容器内无集号的分集入口按 DOM 顺序编号，且只在容器里编号",
              probe.Contains("pend") && probe.Contains("groups") && probe.Contains("out.selTotal"));
        // 57 实测：6 个事件页挂 12 个锚点（封面/标题/播放各一个，href 相同），
        // 按顺序编号会编出 1~10 集，把 9 集的剧声明成 10 集 → 收尾去补不存在的第 10 集。
        Check("详情探针：按 DOM 顺序编号前按地址去重（同一集多个锚点只占一个集号）",
              probe.Contains("var pu=pick[i2].u,dup=false;") && probe.Contains("ord.push({u:pu,a:ord.length+1"), 
              "");
        Check("详情探针：URL 集号覆盖 /episodes/N（2048）与 /ep-N（荔枝 / 野果）",
              probe.Contains("episodes?") && probe.Contains("ep(?:isode)?[-_]?"),
              "episodes? / ep-");
        Check("详情探针：播放器就位标记用于区分详情页与列表页",
              probe.Contains("out.player") && probe.Contains("[class*=\"player\"]"));

        // 橙果第 7 集起入口写着「7 APP」：网页端点进去播放器一直 00:00，只能装 APP 看。
        // 探针必须把这类集标出来（g:1），否则它们会被当成「缺失」，还逐集白等 8 秒。
        Check("详情探针：分集入口的「APP / 会员专享」标记被识别（橙果第 7 集起）",
              probe.Contains("function gated(") && probe.Contains("g:gated(t)"));
        var gatedDetail = SeriesDetailReader.Parse(
            """
            {"url":"https://chengguodj.com/play/18-1955-9f8f/5","title":"某剧 第5集","names":[],"plays":[],
             "ldTotal":0,"bodyTotal":0,"selTotal":0,"player":1,
             "links":[{"u":"https://chengguodj.com/play/18-1955-9f8f/1","a":1,"b":1,"k":1,"g":0},
                      {"u":"https://chengguodj.com/play/18-1955-9f8f/7","a":7,"b":7,"k":1,"g":1},
                      {"u":"https://chengguodj.com/play/18-1955-9f8f/8","a":8,"b":8,"k":1,"g":1}]}
            """, "https://chengguodj.com/play/18-1955-9f8f/5");
        Check("详情解析：g=1 的分集进 GatedEps（不算缺失、不逐个导航）",
              gatedDetail?.GatedEps.SetEquals([7, 8]) == true,
              gatedDetail is null ? "(null)" : string.Join(",", gatedDetail.GatedEps));

        Check("跳转页识别：包含 canonical / meta refresh / 永久域名三类信号",
              SiteGates.AnnouncementJs.Contains("canonical") &&
              SiteGates.AnnouncementJs.Contains("refresh") &&
              SiteGates.AnnouncementJs.Contains("永久"));

        // 正片页的 canonical 常指向镜像域（57chigua.co ↔ 57duanju.net）：不加「是不是真的跳转页」
        // 这层判断，正片页会被当公告页处理，在两个镜像之间来回弹。
        Check("跳转页识别：canonical 只在「页面本身是空壳」时才认（不把正片页当公告页）",
              SiteGates.AnnouncementJs.Contains("isStub") &&
              SiteGates.AnnouncementJs.Contains("data-play"));
    }

    /// <summary>
    /// 播放起播点的定位：合成 play() 不起播时靠 CDP 真点击（isTrusted=true）补一手。
    /// <para>
    /// 荔枝 liz01.com 实测：&lt;video&gt; 有 <c>blob:</c> 源、<c>play()</c> 也不报错，但签名清单
    /// <c>/api/v1/cdn/video/{id}/manifest.m3u8</c> 只有真实点击播放键才会去拉 ——
    /// 不补这一手，整站「页面有播放器、一集都抓不到」。
    /// </para>
    /// </summary>
    static void PlayEntryPoint()
    {
        var js = BrowserSession.PlayPointProbe;
        Check("起播点：优先标准播放器的大播放键（player__play / vjs / xgplayer / dplayer）",
              js.Contains(".player__play") && js.Contains(".vjs-big-play-button") &&
              js.Contains(".xgplayer-start") && js.Contains(".dplayer-play-icon"));
        // 荔枝的控制条是 opacity:0 + pointer-events:none 的隐藏层：只看 offsetParent 会把它
        // 当成可点目标，点下去落在空气里（实测这一手让整轮分析 0 条）。
        Check("起播点：可点判定排除 opacity:0 / pointer-events:none 的隐藏控制条",
              js.Contains("function clickable(") && js.Contains("parseFloat(s.opacity)===0") &&
              js.Contains("pointerEvents==='none'"));
        Check("起播点：播放键必须落在播放器矩形内，且在竖向中间带（避开返回键与控制条）",
              js.Contains("function inside(") && js.Contains("yLo") && js.Contains("yHi"));
        // 荔枝播放器上盖着一层指向 yn2.top 的广告点击层，直接点会弹广告窗、一条流都不发。
        Check("起播点：点之前剥掉压在上面的站外广告层（不改播放键自己的祖先）",
              js.Contains("elementsFromPoint") && js.Contains("firstSafe") &&
              js.Contains("style.pointerEvents='none'"));
        Check("起播点：已在播放时不再补点（补点会把播放按停）",
              js.Contains("stage.currentTime>0.2") && js.Contains("play:playing"));

        var ok = BrowserSession.ParsePlayPoint(
            """{"x":493,"y":320,"why":"canon:.player__play","peeled":1,"play":0}""");
        Check("起播点解析：坐标 / 来源 / 剥层数 都取到",
              Math.Abs(ok.X - 493) < 0.5 && Math.Abs(ok.Y - 320) < 0.5 &&
              ok.Why == "canon:.player__play" && ok.Peeled == 1 && !ok.Playing,
              $"{ok.X},{ok.Y} {ok.Why} peeled={ok.Peeled} playing={ok.Playing}");

        var paused = BrowserSession.ParsePlayPoint(
            """{"x":10,"y":20,"why":"stage","peeled":0,"play":1}""");
        Check("起播点解析：play=1 表示播放器已在实际播放（不再补点）", paused.Playing);

        var bad = BrowserSession.ParsePlayPoint("not-json");
        Check("起播点解析：坏 JSON 一律判成「没有可点位置」，绝不盲点",
              bad.X < 0 && bad.Y < 0 && !bad.Playing, bad.Why);
    }

    /// 收藏夹顶部的「脚本网站」：每站一格、各带自己的图标。
    /// 这几条锁住三件事：① 清单不是空的、关键站都在；② 入口是**当前**域名（不是档案里排第一的旧域名）；
    /// ③ 每站都有图标文件 —— 少一张，抽屉里就又是一排灰字母块；
    /// ④ 站点档案的 hosts 覆盖脚本 @match —— 对不上时换了镜像域脚本根本不注入，收藏点开就是白页。
    /// </summary>
    static void FavoritesCatalog()
    {
        var all = SiteCatalog.All;
        Check("收藏夹站点：清单非空（站点档案 + 脚本库合并）", all.Count >= 10, all.Count.ToString());

        foreach (var must in new[] { "黄果短剧", "荔枝短剧", "57短剧", "香蕉短剧", "黄桃短剧" })
            Check($"收藏夹站点：含「{must}」", all.Any(t => t.Name == must),
                  string.Join(",", all.Select(t => t.Name)));

        Check("收藏夹站点：每格都有可用入口（https:// + 主机）",
              all.All(t => t.Url.StartsWith("https://", StringComparison.Ordinal) && t.Host.Length > 0),
              string.Join(",", all.Where(t => !t.Url.StartsWith("https://", StringComparison.Ordinal)).Select(t => t.Name)));

        // 黄豆按用户要求退出收藏夹目录（catalogHidden），但档案必须还在 ——
        // 它的域名命中、去广告、Flutter 语义树全绑在这条档案上，删档案就退化成未知站。
        Check("收藏夹站点：黄豆已退出目录（catalogHidden），档案仍在且能命中",
              all.All(t => t.Id != "huangdou") &&
              SiteProfiles.For("https://kkdrep8cb2.cc/")?.Id == "huangdou",
              all.Any(t => t.Id == "huangdou") ? "目录里还有黄豆" : "档案没匹配到");

        // 入口必须取域名档案里的 latest：黄豆的 hosts 首位 lyfxoxpf.cc 是旧落地页
        // （现在指着「扫码装 APP」），直接用就是把用户送去下载 APK。
        Check("收藏夹站点：入口取域名档案的最新域名（旧落地页不算）",
              SiteDomains.LatestFor("lyfxoxpf.cc") == "kkdrep8cb2.cc",
              SiteDomains.LatestFor("lyfxoxpf.cc"));

        // 入口路径：aibyq.cc 的根路径是「正在进入 AI短剧…」中转页（1.5 秒后 JS 跳 /home/），
        // 档案里写了 entry 就必须拼进收藏夹入口，否则点一格先落在一张空的中转页上。
        var ai = all.FirstOrDefault(t => t.Id == "aibyq");
        Check("收藏夹站点：入口拼上档案里的落地路径（AI不用钱直达 /home/，不经过中转页）",
              ai is not null && ai.Url == "https://aibyq.cc/home/", ai?.Url ?? "没有 AI不用钱这一格");

        // 没有 entry 的站必须仍然是 https://主机/，不能因为支持 entry 就把根路径弄丢
        Check("收藏夹站点：没有 entry 的站入口仍是 https://主机/",
              all.Where(t => t.Id != "aibyq").All(t => !t.Url.Contains("//home") && t.Url.EndsWith("/")),
              string.Join(",", all.Where(t => t.Id != "aibyq" && !t.Url.EndsWith("/")).Select(t => t.Name)));

        // entry 只接受同站绝对路径：配置写错（外站 URL、协议相对地址）不能被带到别处去
        Check("收藏夹站点：entry 只接受以 / 开头的同站路径",
              SiteDomains.NormEntry("/home/") == "/home/" &&
              SiteDomains.NormEntry("  /play/1-1-1/ ") == "/play/1-1-1/" &&
              SiteDomains.NormEntry("https://evil.example/") == "" &&
              SiteDomains.NormEntry("//evil.example/") == "" &&
              SiteDomains.NormEntry("home/") == "" &&
              SiteDomains.NormEntry("") == "",
              string.Join(" | ", new[] { "/home/", "https://evil.example/", "//evil.example/", "home/" }
                            .Select(s => s + "→" + SiteDomains.NormEntry(s))));

        var dir = SiteCatalog.IconDir;
        var missing = dir.Length == 0
            ? ["没找到 site-icons 目录"]
            : all.Where(t => !File.Exists(Path.Combine(dir, t.Id + ".png"))).Select(t => t.Id).ToList();
        Check("收藏夹图标：每站都有自己的 PNG（各网站前带各自图标）", missing.Count == 0,
              string.Join(",", missing));

        // 脚本库必须真的读到了（读不到时下面的覆盖度检查会「空对空」通过，等于没测）
        var scripts = SiteScriptLibrary.All;
        Check("站点档案：脚本库已加载（否则下面的域名覆盖检查是空对空）", scripts.Count >= 8, scripts.Count.ToString());

        var mismatched = new List<string>();
        foreach (var p in SiteProfiles.All)
        {
            var script = scripts.FirstOrDefault(s => s.File == p.Script);
            if (script is null) continue;
            foreach (var m in script.Matches)
            {
                var host = m.Replace("*://", "").Replace("https://", "").Replace("http://", "")
                            .Split('/')[0].TrimStart('*', '.').Trim().ToLowerInvariant();
                if (host.Length == 0 || host == "*") continue;
                var covered = p.Hosts.Any(h =>
                    host.Equals(h, StringComparison.OrdinalIgnoreCase) ||
                    host.EndsWith("." + h, StringComparison.OrdinalIgnoreCase) ||
                    h.EndsWith("." + host, StringComparison.OrdinalIgnoreCase));
                if (!covered) mismatched.Add($"{p.Name}:{host}");
            }
        }
        Check("站点档案：脚本 @match 的域名都在该站 hosts 里（换镜像域也能注入）",
              mismatched.Count == 0, string.Join(", ", mismatched.Take(8)));
    }
}
