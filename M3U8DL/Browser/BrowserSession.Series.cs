using System.Text.RegularExpressions;

namespace M3U8DL.Browser;

/// <summary>
/// 「一键分析」的剧集上下文：域名解析 → 广告/年龄门 → 详情识别 → 作用域 → 详情页播放源 →
/// 完整性校验与补抓。
/// <para>
/// 与 <c>BrowserSession.cs</c> 里逐集推进的主循环分开写：主循环只负责「翻页 + 嗅探」，
/// 这里负责「这一页到底是哪部剧、共几集、缺哪几集」。两者的失败模式完全不同 ——
/// 前者卡在播放器不发流，后者卡在标题/集数识别错，日志分开才好排查。
/// </para>
/// </summary>
internal sealed partial class BrowserSession
{
    /// <summary>上一次分析识别到的详情（MCP / 界面排障用）。</summary>
    public SeriesDetail? LastDetail { get; private set; }

    /// <summary>上一次分析收尾的一句话结论（「12/12 集 · 无缺失」）。界面直接显示。</summary>
    public string LastAnalysisSummary { get; private set; } = "";

    /// <summary>上一次分析的剧键。用来区分「换剧」（可以清空结果）与「同剧重跑」（不能清空）。</summary>
    string _lastScopeKey = "";

    /// <summary>本轮是不是在抓「单集发布页」（57 的 <c>/events/</c>）：只抓本页，不做整剧续跳与补漏。</summary>
    bool _singleEpisode;

    /// <summary>
    /// 本轮分析「播放接口已经把整季地址拿全了」。
    /// <para>
    /// 用来压掉重复的「接口分集」入库：2048 的详情接口同时会被页面自己调一次，
    /// 响应体扫描又会把 <c>data.episodes[].videoUrl</c> 按集号再入一遍 —— 但那份是
    /// <b>裸 CDN 地址</b>（直连 403），而接口通道给的是<b>解码代理</b>地址。
    /// 两个通道都入就会出现「同一集两行，一行能下、一行 403」，所以接口通道已覆盖全季时不再补。
    /// </para>
    /// </summary>
    bool _apiFullSeason;

    /// <summary>
    /// 域名解析：先看当前页是不是「本站已更换域名」的跳转/公告页，再看当前域名通不通。
    /// <para>
    /// 需求：调试不得依赖历史网址。旧域名常见两种死法 —— ① 直接打不开；② 打开的是一个
    /// 只有几行字 + 一个新域名链接的公告页（分析它永远 0 条）。两种都在这里兜住，
    /// 切到 <c>site-domains.json</c> 归档的最新域名，并把新发现的域名写回档案。
    /// </para>
    /// </summary>
    async Task ResolveDomainAsync(CancellationToken ct)
    {
        var url = CurrentUrl;
        if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return;

        // ① 公告/跳转页识别（只读 DOM，不改页面）
        try
        {
            var raw = await EvalAsync(SiteGates.AnnouncementJs, "跳转页识别");
            var target = (raw ?? "").Trim().Trim('"');
            if (target.StartsWith("http", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(SiteScriptLibrary.HostOf(target), SiteScriptLibrary.HostOf(url), StringComparison.OrdinalIgnoreCase))
            {
                // 公告页给的往往只是「新域名」本身（https://新域名/），而用户在某一集的详情页上：
                // 直接打开新域名首页等于把人从剧集页打回首页。镜像站的路径结构是一样的，
                // 所以目标地址没有实际路径时，把当前路径与查询串接过去（黄果实测踩到）。
                target = SiteDomains.KeepPath(url, target);
                if (SiteDomains.Record(url, target, "页面公告了最新域名"))
                    Log.Key("域名", $"发现并归档新域名：{SiteScriptLibrary.HostOf(target)}（来自 {SiteScriptLibrary.HostOf(url)} 的跳转页）");
                Log.Key("域名", $"当前页是跳转/公告页，改打开归档域名：{AnalysisLog.OneLine(target, 140)}");
                Say("检测到换域名公告，正在切到最新域名…");
                _navTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                Go(target);
                await Task.WhenAny(_navTcs.Task, Task.Delay(8000, ct));
                return;
            }
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) { Log.Debug("域名", "跳转页识别失败（继续按当前地址分析）：" + ex.Message); }

        // ② 当前域名不可达 → 按档案切换（内部会保留路径/查询串，并在成功后写回档案）
        //    先看浏览器里这一页有没有真内容：57duanju.net 就是「HttpClient 探测超时、浏览器却正常」的
        //    典型（实测），只信 HTTP 探测会把能用的域名换掉，白白清场一轮。
        try
        {
            if (await PageHasContentAsync()) return;
            var resolved = await SiteDomains.EnsureReachableAsync(url, Log, ct);
            if (!string.Equals(resolved, url, StringComparison.OrdinalIgnoreCase))
            {
                Say("当前域名不可达，已切到归档域名");
                _navTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                Go(resolved);
                await Task.WhenAny(_navTcs.Task, Task.Delay(8000, ct));
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Debug("域名", "可达性探测失败（继续按当前地址分析）：" + ex.Message); }
    }

    /// <summary>
    /// 浏览器里这一页是否已经渲染出真内容（不是跳转页/空壳/错误页）。
    /// 用来决定「要不要因为 HTTP 探测失败而换域名」—— 浏览器能显示内容就说明域名是活的。
    /// </summary>
    async Task<bool> PageHasContentAsync()
    {
        try
        {
            const string js = "(function(){var t=(document.body?document.body.innerText:'').length;"
                            + "var m=document.querySelectorAll('[data-play],[data-hls-src],video,a[href]').length;"
                            + "return JSON.stringify({t:t,m:m});})()";
            var raw = (await EvalAsync(js, "页面是否已渲染") ?? "").Trim().Trim('"');
            if (raw.Length == 0) return false;
            var t = Regex.Match(raw, "\"t\"\\s*:\\s*(\\d+)");
            var m = Regex.Match(raw, "\"m\"\\s*:\\s*(\\d+)");
            var textLen = t.Success ? int.Parse(t.Groups[1].Value) : 0;
            var nodes = m.Success ? int.Parse(m.Groups[1].Value) : 0;
            var alive = textLen >= 200 || nodes >= 20;
            if (alive) Log.Debug("域名", $"当前域名正常（正文 {textLen} 字 · 可点节点 {nodes} 个），不做可达性探测");
            return alive;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex)
        {
            Log.Debug("域名", "页面内容探测失败（继续按 HTTP 探测判断）：" + AnalysisLog.OneLine(ex.Message, 100));
            return false;
        }
    }

    /// <summary>
    /// 处理年龄门 / 广告弹窗 / 遮罩：点「我已满 18 岁」、关广告、藏广告位、解锁滚动。
    /// 返回 true 表示页面上确实有东西被处理（调用方据此重新探一次 DOM）。
    /// </summary>
    async Task<bool> DismissGatesAsync(CancellationToken ct)
    {
        try
        {
            var profile = SiteProfiles.For(PageUrlForProfile(), DocumentTitleSafe());
            var raw = await EvalAsync(SiteGates.Script(profile), "处理广告/年龄门");
            var s = (raw ?? "").Trim().Trim('"');
            if (s.Length == 0 || s == "null") return false;
            // 返回的是 JSON {clicked,hidden,ages}
            var clicked = Regex.Match(s, "\"clicked\"\\s*:\\s*(\\d+)");
            var ages = Regex.Match(s, "\"ages\"\\s*:\\s*(\\d+)");
            var n = clicked.Success ? int.Parse(clicked.Groups[1].Value) : 0;
            var a = ages.Success ? int.Parse(ages.Groups[1].Value) : 0;
            if (n > 0)
            {
                Log.Key("广告", $"已处理 {n} 处遮挡（年龄门按钮 {a} 个）· 站点 {profile?.Name ?? "默认"}");
                if (n > 1) await Task.Delay(260, ct);
                return true;
            }
            return false;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex)
        {
            Log.Debug("广告", "处理失败（不影响抓链）：" + AnalysisLog.OneLine(ex.Message, 120));
            return false;
        }
    }

    /// <summary>
    /// 读详情：剧名（书名号优先）、总集数、播放入口、分集链接。
    /// 探针拿不到时退回 DOM 里已有的标题与链接，保证「至少能命名、能逐集走」。
    /// </summary>
    async Task<SeriesDetail?> ReadSeriesAsync(PageProbe page, CancellationToken ct)
    {
        // 站点配置里的 episodeSelector：黄果 / 黄瓜 / 2048 的分集入口是站点私有结构，
        // 通用选择器认不出来，必须把配置喂给探针（否则只能抓到第 1 集，总集数也数不出来）。
        var profile = SiteProfiles.For(page.Url.Length > 0 ? page.Url : PageUrlForProfile(), DocumentTitleSafe());
        SeriesDetail? detail = null;
        try
        {
            var raw = await EvalAsync(SeriesDetailReader.ProbeJs(profile?.EpisodeSelector), "详情识别");
            detail = SeriesDetailReader.Parse(raw, page.Url);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Debug("详情", "探针失败：" + AnalysisLog.OneLine(ex.Message, 120)); }

        if (detail is null || detail.Url.Length == 0)
        {
            var url = page.Url.Length > 0 ? page.Url : CurrentUrl;
            var links = page.Links
                .Select(l =>
                {
                    var (a, b) = SeriesName.ParseEpisode(l.Text.Length > 0 ? l.Text : l.Url);
                    return (a, b > 0 ? b : a, l.Url);
                })
                .Where(l => l.Item1 > 0)
                .ToList();
            var total = links.Select(l => l.Item2).DefaultIfEmpty(0).Max();
            detail = new SeriesDetail(url, SeriesName.Clean(page.Title), "页面标题", total, total > 0 ? "分集链接" : "", [], links);
        }

        // 探针没给分集链接时，用结构探测的链接补齐（结构探测更宽松，能兜住老站点）
        if (detail.Links.Count <= 1 && page.Links.Count > 1)
        {
            var extra = page.Links
                .Select(l => { var (a, b) = SeriesName.ParseEpisode(l.Text.Length > 0 ? l.Text : l.Url); return (a, b > 0 ? b : a, l.Url); })
                .Where(l => l.Item1 > 0)
                .ToList();
            if (extra.Count > detail.Links.Count)
                detail = detail with { Links = extra, Total = Math.Max(detail.Total, extra.Max(x => x.Item2)) };
        }

        if (detail.Title.Length == 0) detail = detail with { Title = "video" };
        // 记下「剔除别剧之前」的链接条数：列表页判定要靠它（见 SeriesDetail.RawLinks 注释）
        detail = detail with { RawLinks = detail.Links.Count };

        // 先丢「孤零零的大集号」：探针会把「/play/{剧ID}-{线路}-{集}.html」拆成集号，
        // 橙果详情页底部那张推荐卡 <c>/play/3-1000-9466/8</c> 就被读成第 9466 集，
        // 一部 13 集的剧声明成 9466 集，补漏照着刷了几百集（实测 216 秒白跑）。
        // 判据：集号 > 300 且比第二大的集号大 10 倍以上 —— 正常的短剧集号不会这样跳。
        var pruned = DropEpisodeOutliers(detail.Links);
        if (pruned.Count != detail.Links.Count)
        {
            var prunedMax = pruned.Select(l => l.EpTo).DefaultIfEmpty(0).Max();
            Log.Warn("详情", $"丢弃 {detail.Links.Count - pruned.Count} 条集号明显异常的链接"
                             + $"（最高第 {detail.Links.Max(l => l.EpTo)} 集，其余最高 {prunedMax} 集）· 疑为推荐位集号误读");
            // 总集数必须跟着收缩：野果详情页的推荐卡把「2257」读成集号，链接虽被丢掉，
            // 声明值却留着 → 报「共 2257 集、缺 2257 集」，一键分析一集都不认。
            detail = prunedMax > 0 && prunedMax != detail.Total
                ? detail with { Links = pruned, Total = prunedMax, TotalSource = "分集链接（已丢弃异常集号）" }
                : detail with { Links = pruned };
        }

        // 分集清单里混着「别剧」的推荐位（2048 详情页底部 related 卡片也是 /episodes/1）：
        // 只保留「与本站详情页同剧键」或「来自站点分集配置」的链接，否则翻页会跑到别的剧上。
        if (detail.Links.Count > 0)
        {
            var ownKey = detail.ScopeKey;
            bool SameKey((int Ep, int EpTo, string Url) l)
                => ownKey.Length > 0 && string.Equals(MediaSniffer.SeriesKeyOf(l.Url), ownKey, StringComparison.OrdinalIgnoreCase);

            // 指向本页自己的链接不是「分集入口」：选集抽屉里那些「第4集 / 第15集」条目
            // 往往 href 就是 /video/{id}/（点了由 JS 切集），把它们当分集入口会把 3 集的剧算成 16 集。
            var selfKey = MediaSniffer.PageUrlKey(detail.Url);

            // ⓪ 最强的一条信号：「剧 ID 令牌」相同。橙果详情页 <c>/drama/{slug}</c>、分集
            // <c>/play/{slug}/{ep}</c> —— 路由不同，剧键永远不同，但 slug 一眼可辨。
            // 有 ≥2 条链接与详情页同 slug 时只留它们，推荐位（别的 slug）整批出局。
            var pageToken = MediaSniffer.DramaToken(detail.Url);
            var sameToken = pageToken.Length == 0
                ? new List<(int Ep, int EpTo, string Url)>()
                : detail.Links
                        .Where(l => string.Equals(MediaSniffer.DramaToken(l.Url), pageToken, StringComparison.OrdinalIgnoreCase)
                                    && MediaSniffer.PageUrlKey(l.Url) != selfKey)
                        .ToList();

            // 两段式：先看「和详情页同剧键」的链接够不够。
            // 够（≥2）就只留它们 —— 推荐位卡片与分集入口同形（黄果都是 /video/{id}/ep-N/），
            // 只按「配置选择器命中」放行会把别的剧的 ep-16 也算进来，总集数直接翻成 16。
            // 不够再用「配置选择器命中」的那批兜底：野果 /drama/video/{集ID}/、橙果 /play/{id}
            // 这类站每集是独立 ID，永远不可能同键。
            var byKey = ownKey.Length == 0 ? detail.Links.ToList() : detail.Links.Where(SameKey).ToList();
            byKey = byKey.Where(l => MediaSniffer.PageUrlKey(l.Url) != selfKey).ToList();

            var kept = sameToken.Count >= 2
                ? sameToken
                : byKey.Count >= 2
                    ? byKey
                    : detail.Links.Where(l => byKey.Contains(l)
                                              || sameToken.Contains(l)
                                              || (detail.TrustedLinks.Contains(l.Url) && MediaSniffer.PageUrlKey(l.Url) != selfKey))
                                  .ToList();

            if (kept.Count != detail.Links.Count)
            {
                var why = sameToken.Count >= 2
                    ? $"剧 ID 相同（{pageToken}）"
                    : byKey.Count < 2 ? "同键只 " + byKey.Count + " 条，改用配置选择器兜底" : "同剧键";
                Log.Info("详情", $"剔除 {detail.Links.Count - kept.Count} 条「别的剧」的链接（推荐位 / related）· 保留 {kept.Count} 条"
                                  + $"：{string.Join(" | ", kept.Take(6).Select(x => $"第{x.Ep}集 {AnalysisLog.OneLine(x.Url, 60)}"))}"
                                  + $"（{why}）");
                var linkMax = kept.Select(l => l.EpTo).DefaultIfEmpty(0).Max();
                // 总集数必须用剔完的链接重算：推荐位里的 /ep-42/ 会把一部 3 集的剧说成 42 集
                if (linkMax > 0 && linkMax != detail.Total)
                    detail = detail with { Total = linkMax, TotalSource = "分集链接（已剔除别剧）" };
                detail = detail with { Links = kept };
            }
            else if (kept.Count is > 0 and <= 2 && detail.Total > 0)
            {
                // 本页只有 1~2 个播放入口，声明的总集数却是它的数倍：声明值来自页面上的播放量
                // 或推荐卡（香蕉 /detail/6591/ 只有「立即播放」一个入口，页面上的「2257」被读成
                // 总集数，按 2257 集合成播放入口会白跑半小时）。
                // 判据放得很宽（>5 倍才算误读）：正常多集站的详情页至少挂着一半分集入口。
                var linkMax = kept.Select(l => l.EpTo).DefaultIfEmpty(0).Max();
                if (linkMax > 0 && linkMax != detail.Total && detail.Total > linkMax * 5)
                {
                    Log.Warn("详情", $"页面声明 {detail.Total} 集，本页却只有 {kept.Count} 个播放入口"
                                     + $"（最高第 {linkMax} 集）· 按 {linkMax} 集处理（疑为播放量/推荐位误读）");
                    detail = detail with { Total = linkMax, TotalSource = "播放入口（收缩误读的声明值）" };
                }
            }
        }

        // APP 专享的集（橙果实测：第 7 集起入口写着「7 APP」，网页端点进去播放器永远
        // 00:00、一个 m3u8 都不发，只能装 APP 看）。从分集清单里摘掉：
        // 逐个导航白等 8 秒 × N 集，补漏也永远补不上，最后报一整排「缺 7,8,9…」。
        if (detail.GatedEps.Count > 0 && detail.Links.Count > 0)
        {
            var freeLinks = detail.Links.Where(l => !detail.GatedEps.Contains(l.Ep)).ToList();
            if (freeLinks.Count < detail.Links.Count && freeLinks.Count > 0)
            {
                Log.Key("详情", $"第 {FormatEpisodes(detail.GatedEps.OrderBy(x => x).ToList())} 集入口标着「APP/会员专享」，"
                                  + $"网页端没有流 · 跳过 {detail.Links.Count - freeLinks.Count} 条，只爬 {freeLinks.Count} 集");
                detail = detail with { Links = freeLinks };
            }
        }

        // 分集入口只有按钮、没有链接（2048 的 <button data-testid="episode-3">）：
        // 按「末段换成集号」合成整季地址 —— 否则整部剧只能抓到当前这一集。
        // 注意：合成时要把 APP 专享的集剔掉，否则刚被「只爬 1 集」筛掉的那些又被加回来
        // （荔枝实测：第 3~9 集是 APP 专享，合成后又去补漏刷了 7 集空页）。
        if (detail.Links.Count < 2 && detail.Total > 1)
        {
            var built = SeriesDetailReader.BuildEpisodeUrls(detail.Url.Length > 0 ? detail.Url : page.Url, detail.Total);
            if (detail.GatedEps.Count > 0)
                built = built.Where(b => !detail.GatedEps.Contains(b.Ep)).ToList();
            if (built.Count > 1)
            {
                detail = detail with { Links = built };
                Log.Info("详情", $"分集入口无链接，已按地址末段合成 {built.Count} 集地址"
                                  + $"（{AnalysisLog.OneLine(built[0].Url, 80)} …）");
            }
        }

        // 主页 / 分类页：几十个入口全是「别的剧」，剔完一条不剩。这时把总集数照原样报出来
        // 只会误导（野果主页报「总集数 80」），所以单独一行说清楚「这一页不是哪一部剧」。
        var listingLike = detail.Plays.Count == 0 && !detail.PlayerHint && detail.RawLinks >= 3
                          && !SeriesDetailReader.RouteMatches(SiteProfiles.For(detail.Url)?.DetailRoute, detail.Url);
        if (listingLike)
            Log.Info("详情", $"这一页挂着 {detail.RawLinks} 个剧集入口、没有播放器 —— 是列表页/主页，"
                              + $"不是某一部剧的详情页（页面上的「{AnalysisLog.OneLine(detail.Title, 30)}」与总集数不作数）");
        else
            Log.Key("详情", $"《{AnalysisLog.OneLine(detail.Title, 50)}》（{detail.TitleSource}）· 总集数 {detail.Total}"
                              + $"{(detail.Total > 0 ? $"（{detail.TotalSource}）" : "")}"
                              + $" · 播放入口 {detail.Plays.Count} 处 · 分集链接 {detail.Links.Count} 条");
        return detail;
    }

    /// <summary>
    /// 丢掉「集号明显异常」的孤立链接。
    /// <para>
    /// 橙果实测：详情页第 1~13 集都在，底部推荐卡 <c>/play/3-1000-9466/8</c> 被探针读成
    /// 「第 9466 集」—— 整部剧声明成 9466 集，收尾补漏照着刷了几百集，216 秒全白跑。
    /// </para>
    /// <para>
    /// 判据要保守：只丢「> 300 集」且「比第二大的集号还大 10 倍以上」的。300 集以上的短剧几乎没有，
    /// 而「1~13 集里混一个 9466」这种十倍以上的跳跃只可能是地址误读，不可能是真分集。
    /// </para>
    /// </summary>
    static List<(int Ep, int EpTo, string Url)> DropEpisodeOutliers(IReadOnlyList<(int Ep, int EpTo, string Url)> links)
    {
        var list = links.ToList();
        if (list.Count < 3) return list;
        var top = list.Select(l => l.EpTo).OrderByDescending(x => x).Take(2).ToList();
        var max = top[0];
        var second = top.Count > 1 ? top[1] : 0;
        if (max <= 300) return list;
        if (second > 0 && max <= second * 10) return list;
        var floor = Math.Max(300, second * 10);
        var kept = list.Where(l => l.EpTo <= floor).ToList();
        return kept.Count > 0 ? kept : list;
    }

    /// <summary>
    /// 当前这一页是「第几集」：地址里有集号就用它；地址里没有、但命中站点分集路由的<b>基址</b>
    /// （野果 /drama/video/{id}/、黄果 /video/{id}/ 这类，站点自己约定「基址即第 1 集」——
    /// 野果的官方脚本里写的就是 <c>ep===1 ? base : base+'ep-'+ep</c>）时算第 1 集。
    /// <para>
    /// 为什么需要它：野果第 1 集的地址就是基址、页面上也没有任何「第1集」字样，
    /// 播放器发出来的 m3u8 因此没有集号，完整性校验永远认为「缺第 1 集」。
    /// </para>
    /// </summary>
    internal static int PageEpisodeOf(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return 0;
        var ep = MediaSniffer.EpisodeOfUrl(url);
        if (ep > 0) return ep;
        var profile = SiteProfiles.For(url);
        var route = profile?.EpisodeRoute;
        if (string.IsNullOrEmpty(route)) return 0;
        // 找「集号所在的最后一段」，基址 = 这一段之前的部分。
        // 不能死认 "ep-{ep}"：柚子写的是 /season-1/episode-{ep}/，黄瓜写 /ep-{ep}/。
        var idx = route.LastIndexOf("{ep}", StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return 0;
        var segStart = route.LastIndexOf('/', idx);
        if (segStart < 0) return 0;
        var baseRoute = route[..(segStart + 1)];
        if (baseRoute.Length <= 1) return 0;
        // /season-N/ 是分季目录、不是某一集：柚子第 1 集是 episode-1，没有「基址即第 1 集」这回事
        if (System.Text.RegularExpressions.Regex.IsMatch(baseRoute, @"/season-\d+/$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return 0;
        try
        {
            var path = new Uri(url).AbsolutePath.TrimEnd('/') + "/";
            // 先把 {id} 换成一个不可能出现在路径里的占位符再转义 —— 直接对转义结果做替换
            // 是不行的：Regex.Escape 只给 { 加反斜杠（} 是合法字面量），"\{id\}" 永远匹配不上。
            var placeholder = baseRoute.Replace("{id}", "\u0001");
            var pat = "^" + System.Text.RegularExpressions.Regex.Escape(placeholder)
                .Replace("\u0001", "[^/]+") + "$";
            return System.Text.RegularExpressions.Regex.IsMatch(path, pat,
                System.Text.RegularExpressions.RegexOptions.IgnoreCase) ? 1 : 0;
        }
        catch { return 0; }
    }

    /// <summary>
    /// 这一页像不像「列表页」而不是「某一部剧的详情页」。
    /// <para>
    /// 判据（按实测收紧，2026-12-11）：
    /// ① 有播放入口 → 详情页；
    /// ② 有播放器 / player 容器 → 详情页（详情页必带播放器，列表页不会）；
    /// ③ 命中站点配置的 <c>detailRoute</c> → 详情页（黄果 <c>/video/{id}/</c>、荔枝 <c>/drama/{id}/ep-1/</c>）；
    /// ④ 剩下「没播放器、不在详情路由、却挂着好几条像分集的链接」的就是列表页 / 分类页 / 主页。
    /// </para>
    /// <para>
    /// 为什么不能用「链接跨了几个剧键」当唯一判据：黄果、黄瓜每集都是 <c>/video/{集ID}/</c>，
    /// 一个详情页的分集链接天然跨十几个剧键，会被误判成列表页；反过来主页的分集链接也是同一形态。
    /// 唯一稳的分界是「有没有播放器 + 是不是详情路由」。
    /// </para>
    /// </summary>
    internal static bool LooksLikeListingPage(SeriesDetail detail, string pageUrl)
    {
        if (detail.Plays.Count > 0) return false;
        if (detail.PlayerHint) return false;
        var profile = SiteProfiles.For(pageUrl.Length > 0 ? pageUrl : detail.Url);
        if (SeriesDetailReader.RouteMatches(profile?.DetailRoute, pageUrl.Length > 0 ? pageUrl : detail.Url)) return false;
        // 没有任何「像分集」的入口、也没有播放器：不是详情页，但也不值得报「列表页跨多部剧」
        // 注意用 RawLinks：主页/分类页上的入口会被「剧键不同」整批剔掉，剔完只剩 0 条，
        // 只看 Links 就会把主页当成「看不出是哪部剧的详情页」（野果实测）。
        return Math.Max(detail.Links.Count, detail.RawLinks) >= 3;
    }

    /// <summary>
    /// 把详情写进嗅探器作用域：结果列表从这里开始「只收这一部剧」。
    /// <para>
    /// <b>清空规则（需求）</b>：只有剧键真的变了（换剧）才清空上一部的结果。
    /// 同一部剧重跑 / 分析中途翻页一律不清 —— 没抓到完整集数之前清空，
    /// 用户看到的就是「一直在抓、列表一直是空的」。
    /// </para>
    /// </summary>
    void ApplyScope(SeriesDetail detail, string pageUrl)
    {
        var key = detail.ScopeKey.Length > 0 ? detail.ScopeKey : MediaSniffer.SeriesKeyOf(pageUrl);
        if (key.Length == 0) return;
        var changed = !string.Equals(key, _lastScopeKey, StringComparison.OrdinalIgnoreCase);
        // 单集页不声明「整剧共 N 集」：页面上看到的总集数多半是别的剧/推荐位的，
        // 声明错了收尾校验就会去补一堆根本不存在的集。
        _sniffer.SetSeries(key, detail.Title, _singleEpisode ? 0 : detail.Total, changed, detail.ScopeAliases());
        // 分集页白名单：每集独立 ID 的站（黄果 /video/{id}/、野果 /drama/video/{id}/）
        // 只有靠「我们自己要跳的这些地址」才能把整季留在作用域里。
        _sniffer.AddScopePage(detail.Url);
        foreach (var l in detail.Links) _sniffer.AddScopePage(l.Url);
        _lastScopeKey = key;
        // 导航侧也记一份：否则「分析完 → 脚本自己翻到事件页」会被 IsNewSeries 当成换剧。
        _seriesKey = key;
        if (changed)
        {
            _visitedPages.Clear();
            Say($"开始抓取《{detail.Title}》{(detail.Total > 0 ? $" · 共 {detail.Total} 集" : "")}");
            Log.Key("剧集", $"作用域 {key} · 换剧，已清空上一部的结果");
        }
        else
        {
            Log.Key("剧集", $"作用域 {key} · 同剧重跑，保留已有结果（未抓全不清空）");
        }
        if (detail.ScopeAliases().Count > 0)
            Log.Debug("剧集", $"并入作用域别名 {detail.ScopeAliases().Count} 个（分集发布页）：{string.Join(",", detail.ScopeAliases().Take(6))}");
    }

    /// <summary>
    /// 补漏（需求变更后<b>唯一</b>的补抓通道）：把用户当前打开的播放页当成某一集，
    /// 用成功率最高的通道取址，并按「剧名 · 第N集 · 地址+请求头」三段式写入结果列表。
    /// <para>
    /// 为什么改成手动：一键分析取消逐集导航与收尾补漏后，缺的集只有两种可能 ——
    /// 站点把地址放在接口里（本程序已直读），或者播放器要真人点一下才发流。
    /// 后者只能在那一集的播放页上做，程序盲跑分集链接既慢又判不准集号。所以：
    /// <list type="number">
    /// <item>站点有播放接口适配器时，只问这一集（黄桃/黄瓜/香蕉/妈妈/2048 走这条，成功率最高）；</item>
    /// <item>否则点一次播放，让播放器自己发流，由常驻的 CDP 嗅探收下当前页的流；</item>
    /// <item>最后把集号钉在「当前页对应的集」上，命名统一成「剧名 第NN集」。</item>
    /// </list>
    /// </para>
    /// </summary>
    /// <returns>新增条数、识别到的集号、剧名（界面据此提示）。</returns>
    public async Task<(int Added, int Ep, string Series)> HarvestCurrentPageAsync(CancellationToken ct = default)
    {
        if (_view.CoreWebView2 is null || _disposed) return (0, 0, "");
        // 补漏是用户主动取址：必须显式开闸，否则下面点播放时发起的流会被媒体闸门一起挡掉
        using var gate = OpenMediaGate("补漏取址");
        var page = await EnsurePageReadyAsync(await ProbeAsync(), ct, 8000);
        var pageUrl = page.Url.Length > 0 ? page.Url : CurrentUrl;
        if (pageUrl.Length == 0) return (0, 0, "");
        await DismissGatesAsync(ct);

        // 剧名：作用域里已有就用它（一键分析识别过、已洗干净），否则从本页标题洗一遍
        var series = _sniffer.SeriesName.Length > 0 ? _sniffer.SeriesName : SeriesName.Clean(page.Title);
        if (series.Length == 0) series = SeriesName.Clean(DocumentTitleSafe());
        if (series.Length == 0) series = "video";

        // 集号：地址里带集号最可信；否则看这一页是不是详情页分集清单里的某一条
        var ep = PageEpisodeOf(pageUrl);
        if (ep <= 0 && LastDetail is not null)
            ep = LastDetail.Links
                .FirstOrDefault(l => string.Equals(NormUrl(l.Url), NormUrl(pageUrl), StringComparison.OrdinalIgnoreCase)).Ep;
        if (ep <= 0) ep = PageEpisodeOf(CurrentUrl);

        // 作用域：用户没先跑一键分析（直接翻到某一集点补漏）时在这里补一次，
        // 否则取到的流会被「不是本剧」挡掉，一条也进不来。
        var scope = _sniffer.ScopeKey.Length > 0 ? _sniffer.ScopeKey : MediaSniffer.SeriesKeyOf(pageUrl);
        if (_sniffer.ScopeKey.Length == 0 && scope.Length > 0)
            _sniffer.SetSeries(scope, series, LastDetail?.Total ?? 0, false);
        _sniffer.AddScopePage(pageUrl);
        _sniffer.SetPage(page.Title, pageUrl);
        if (_sniffer.SeriesName.Length > 0) series = _sniffer.SeriesName;

        Log.Key("补漏", ep > 0
            ? $"当前页《{AnalysisLog.OneLine(series, 40)}》第 {ep} 集 · 开始取址" +
              $"（{AnalysisLog.OneLine(pageUrl, 90)}）"
            : $"当前页《{AnalysisLog.OneLine(series, 40)}》认不出集号 · 只按本页标题命名" +
              $"（{AnalysisLog.OneLine(pageUrl, 90)}）");

        var before = _sniffer.Count;

        // ── ①a 凭证型站点（柚子）：本集页面 HTML 里有 videoId，换一张凭证就有清单 ──
        var grant = EpisodeGrants.For(pageUrl);
        if (grant is not null && ep > 0)
        {
            var n = await HarvestGrantsAsync(grant, [(ep, pageUrl)], series, ep, ct);
            if (n > 0) Log.Debug("补漏", $"{grant.Site}：凭证接口拿到第 {ep} 集 {n} 条");
            else Log.Debug("补漏", $"{grant.Site}：凭证接口没拿到第 {ep} 集，改用播放器嗅探");
        }

        // ── ① 成功率最高：站点播放接口直读，只问这一集 ──
        var adapter = EpisodeApis.For(pageUrl);
        if (adapter is not null && ep > 0)
        {
            var n = await HarvestOneEpisodeApiAsync(adapter, pageUrl, ep, series, ct);
            if (n > 0) Log.Debug("补漏", $"{adapter.Site}：接口直读第 {ep} 集拿到 {n} 条");
            else Log.Debug("补漏", $"{adapter.Site}：接口直读没拿到第 {ep} 集，改用播放器嗅探");
        }

        // ── ①b 本页 HTML 直取：苹果 CMS 一类的站把清单写在页面源码里 ──
        // 17RIP 实测：播放页的 `var player_aaaa={…"url":"https://cdn/…/index.m3u8"}` 就是真清单，
        // 但播放器本身跑在 jx.bfhsck.com 的解析器 iframe 里 —— 点「播放」按钮只会让那个 iframe
        // 自己去跑，本页一条请求都不发，CDP 永远等不到流（「本页没有发出新的播放地址」就是这么来的）。
        // 直接 HTTP 取一次本页源码 + 正则挖地址，既不必点、也不必等，而且不动用户的页面。
        if (_sniffer.Count == before && !ct.IsCancellationRequested)
        {
            var profile = SiteProfiles.For(pageUrl) ?? SiteProfiles.Default;
            var ua = _sniffer.DefaultUserAgent;
            var list = await FetchEpMediaAsync(pageUrl, ua, Math.Min(profile.EpisodeTimeoutMs, 12_000), ct);
            if (list.Count > 0)
            {
                var name = ep > 0 ? (series.Length > 0 ? $"{series} 第{ep:00}集" : $"第{ep:00}集") : null;
                var headers = new List<string> { "Referer: " + pageUrl };
                var got = 0;
                foreach (var u in list.Take(2))
                {
                    if (_sniffer.Add("html", u, headers, "本页直取", name: name, pageUrl: pageUrl,
                                     episode: ep > 0 ? ep : 0, episodeTo: ep > 0 ? ep : 0,
                                     epAuthoritative: ep > 0) is not null) got++;
                }
                Log.Debug("补漏", $"本页源码直取：挖到 {list.Count} 条地址，入库 {got} 条"
                                  + $"（{AnalysisLog.OneLine(list[0], 100)}）");
            }
            else Log.Debug("补漏", "本页源码里没有 m3u8（地址由播放器运行时下发），改用点击起播");
        }

        // ── ② 退路：点一次播放，让播放器自己发流（CDP 嗅探一直在后台跑）──
        if (_sniffer.Count == before && !ct.IsCancellationRequested)
        {
            var mark = _sniffer.Count;
            Log.Debug("补漏", "没有可用的播放接口，改为点击起播 + 等待本页发流");
            await ClickPlayAsync(ct, mark);
            await WaitForMediaAsync(mark, 5000, ct);
        }

        // ── ③ 集号收敛 + 三段式命名 ──
        if (ep > 0)
        {
            // 本页所有还没集号的流都算这一集（用户打开的就是第 N 集的播放页）
            _sniffer.AssignUnnumbered(ep, pageUrl);
            _sniffer.LabelEpisode(ep, series);
        }

        var added = Math.Max(0, _sniffer.Count - before);
        var summary = added > 0
            ? (ep > 0 ? $"补漏完成 · 第 {ep} 集新增 {added} 条" : $"补漏完成 · 新增 {added} 条（未识别集号）")
            : "补漏完成 · 本页没有发出新的播放地址（可先手动点一次播放再试）";
        if (added > 0) Log.Key("补漏", summary);
        else Log.Warn("补漏", summary);
        Say(summary);
        return (added, ep, series);
    }

    /// <summary>
    /// 抓一集页面 HTML（带 Cookie / UA / Referer）。凭证型站点取 videoId 用，不占用浏览器。
    /// 失败返回空串，不抛。
    /// </summary>
    async Task<string> FetchHtmlAsync(string url, string ua, int timeoutMs, CancellationToken ct)
    {
        try
        {
            var cookie = await CookiesForAsync(_view.CoreWebView2!, url);
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("User-Agent", string.IsNullOrWhiteSpace(ua) ? "Mozilla/5.0" : ua);
            req.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,*/*;q=0.8");
            if (cookie.Length > 0) req.Headers.TryAddWithoutValidation("Cookie", cookie);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(Math.Max(4000, timeoutMs));
            using var res = await TopUpHttp.SendAsync(req, cts.Token);
            if (!res.IsSuccessStatusCode)
            {
                Log.Debug("凭证", $"取分集页 HTTP {(int)res.StatusCode} · {AnalysisLog.OneLine(url, 90)}");
                return "";
            }
            return await res.Content.ReadAsStringAsync(cts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Log.Debug("凭证", $"取分集页超时（{timeoutMs}ms）· {AnalysisLog.OneLine(url, 90)}");
            return "";
        }
        catch (Exception ex)
        {
            Log.Debug("凭证", "取分集页失败：" + AnalysisLog.OneLine(ex.Message, 100));
            return "";
        }
    }

    /// <summary>
    /// 凭证型站点逐集取址（柚子短剧）。
    /// <para>
    /// 每集的 <c>videoId</c> 只写在那一集自己的页面上，所以先并发取分集页抠 ID，
    /// 再在页面上下文里一次换回全部凭证 —— 全程不导航、不点播放。
    /// </para>
    /// <para>
    /// <paramref name="onlyEp"/> &gt; 0 时只处理这一集（补漏用）。
    /// </para>
    /// </summary>
    async Task<int> HarvestGrantsAsync(GrantAdapter adapter, IReadOnlyList<(int Ep, string Url)> eps,
                                       string series, int onlyEp, CancellationToken ct)
    {
        if (eps.Count == 0) return 0;
        var profile = SiteProfiles.For(eps[0].Url) ?? SiteProfiles.Default;
        var ua = _sniffer.DefaultUserAgent;
        var timeout = Math.Min(profile.EpisodeTimeoutMs, 12_000);

        var vids = new Dictionary<int, string>();
        var pageOf = new Dictionary<int, string>();
        var gate = new SemaphoreSlim(Math.Max(2, profile.Concurrency));

        async Task FillAsync(IReadOnlyList<(int Ep, string Url)> batch)
        {
            var tasks = batch.Select(async e =>
            {
                await gate.WaitAsync(ct);
                try
                {
                    if (ct.IsCancellationRequested) return;
                    var html = await FetchHtmlAsync(e.Url, ua, timeout, ct);
                    if (html.Length == 0) return;
                    var (vid, _) = EpisodeGrants.ParseIds(html, adapter);
                    if (vid.Length == 0)
                    {
                        Log.Debug("凭证", $"{adapter.Site}：第 {e.Ep} 集页面里没有 {adapter.IdAttr}");
                        return;
                    }
                    lock (vids) { vids[e.Ep] = vid; pageOf[e.Ep] = e.Url; }
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { Log.Debug("凭证", $"第 {e.Ep} 集取 ID 失败：{AnalysisLog.OneLine(ex.Message, 90)}"); }
                finally { gate.Release(); }
            }).ToList();
            await Task.WhenAll(tasks);
        }

        await FillAsync(eps);

        // 第二轮只补没拿到 ID 的集：站点侧偶发超时/空页很常见（实测同一页第一次空、第二次正常），
        // 少一轮重试就会出现「43 集只入库 40 条、缺的还正好是最前面几集」这种看着像 bug 的结果。
        var missing = eps.Where(e => !vids.ContainsKey(e.Ep)).ToList();
        if (missing.Count > 0 && !ct.IsCancellationRequested)
        {
            Log.Debug("凭证", $"{adapter.Site}：{missing.Count} 集首轮没取到 ID，补一次"
                              + $"（{string.Join(",", missing.Take(8).Select(m => m.Ep))}）");
            foreach (var m in missing) await FillAsync([m]);
        }
        gate.Dispose();

        if (vids.Count == 0)
        {
            Log.Debug("凭证", $"{adapter.Site}：一集的 {adapter.IdAttr} 都没取到 · 跳过凭证取址");
            return 0;
        }
        Log.Debug("凭证", $"{adapter.Site}：{vids.Count} 集的 videoId 已就绪 · 开始换凭证"
                          + (onlyEp > 0 ? $"（只问第 {onlyEp} 集）" : ""));

        var got = await EpisodeGrants.AskAsync(this, adapter, vids);

        // 凭证接口也是逐个 fetch：站点抽风时会有几集空手而归（实测同一集重问就好），
        // 对没拿到的集再问一轮 —— 43 集的站一轮缺 10 集、补一轮基本能齐。
        var noGrant = vids.Where(kv => !got.ContainsKey(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
        if (noGrant.Count > 0 && !ct.IsCancellationRequested)
        {
            Log.Debug("凭证", $"{adapter.Site}：{noGrant.Count} 集首轮没换到凭证，补问一次"
                              + $"（{string.Join(",", noGrant.Keys.OrderBy(x => x).Take(8))}）");
            var again = await EpisodeGrants.AskAsync(this, adapter, noGrant);
            foreach (var kv in again) got[kv.Key] = kv.Value;
        }

        if (got.Count == 0)
        {
            Log.Warn("凭证", $"{adapter.Site}：凭证接口没返回可用地址（{vids.Count} 集）");
            return 0;
        }
        var added = EpisodeGrants.AddAll(_sniffer, adapter, got, pageOf, series);
        Log.Key("凭证", $"{adapter.Site}：{added}/{vids.Count} 集的清单已入库"
                        + $"（凭证接口逐集换址，取清单带 {adapter.ReceiptHeader}）");
        return added;
    }


    async Task<int> HarvestOneEpisodeApiAsync(EpisodeApiAdapter adapter, string pageUrl, int ep,
                                              string series, CancellationToken ct)
    {
        var got = new List<(int Ep, string Url)>();
        if (adapter.HttpMode && EpisodeApiHttp.Supports(adapter))
        {
            var (items, why, apiTitle) = await EpisodeApiHttp.RunAsync(
                adapter, pageUrl, ep, ep, TopUpHttp, _ua,
                u => CookiesForAsync(_view.CoreWebView2!, u), ct);
            if (apiTitle.Trim().Length > 0 && adapter.TitlePath.Length > 0) _sniffer.Retitle(apiTitle);
            got.AddRange(items.Where(x => x.Ep == ep));
            if (got.Count == 0 && why.Length > 0) Log.Debug("补漏", $"{adapter.Site}：HTTP 直取没拿到地址 · {why}");
        }
        else
        {
            var js = EpisodeApis.BuildScript(adapter, ep, ep);
            var (ok, val, err) = await EvalFullAsync(js, awaitPromise: true);
            if (!ok) Log.Debug("补漏", $"{adapter.Site}：页内求值失败 · {AnalysisLog.OneLine(err, 120)}");
            else
            {
                var list = EpisodeApis.ParseResult(val, out _, out var reason, out var apiTitle);
                if (apiTitle.Trim().Length > 0 && adapter.TitlePath.Length > 0) _sniffer.Retitle(apiTitle);
                got.AddRange(list.Where(x => x.Ep == ep));
                if (got.Count == 0 && reason.Length > 0) Log.Debug("补漏", $"{adapter.Site}：没拿到地址 · {reason}");
            }
        }
        if (got.Count == 0) return 0;

        var scope = _sniffer.ScopeKey.Length > 0 ? _sniffer.ScopeKey : MediaSniffer.SeriesKeyOf(pageUrl);
        var headers = new List<string> { "Referer: " + pageUrl };
        var name = series.Length > 0 ? $"{series} 第{ep:00}集" : $"第{ep:00}集";
        var added = 0;
        foreach (var (_, url) in got)
        {
            if (_sniffer.Add("api", url, headers, "补漏接口", name: name,
                             pageUrl: pageUrl, episode: ep, episodeTo: ep,
                             keyOverride: $"api|{scope}|{ep}", replaceUrlOnHit: true,
                             epAuthoritative: true) is not null) added++;
        }
        return added;
    }

    /// <summary>
    /// 详情页自带的播放入口直接入库（57 的 <c>data-play</c> / <c>data-hls-src</c>，以及其它站
    /// 详情页直接内嵌第 1 集播放地址的形态）。返回新增条数。
    /// <para>
    /// 为什么要在点「下一集」之前先做：详情页一次就把整部剧的地址给全了（57 的 /dramas/ 页
    /// 每个事件一个入口，入口里带 1~3 条 hls），根本不需要逐集打开播放器 —— 这是 57 网
    /// 「从 /dramas/ 自动爬取全部分集」的实现方式；而 /events/ 单页由同一个函数覆盖单集。
    /// </para>
    /// </summary>
    int HarvestDetailPlays(SeriesDetail detail)
    {
        var mapped = SeriesDetailReader.MapPlays(detail);
        if (mapped.Count == 0) return 0;
        _sniffer.SetPage(detail.Title, detail.Url);
        var added = 0;
        foreach (var m in mapped)
        {
            var headers = new List<string>();
            var referer = m.Referer.Length > 0 ? m.Referer : detail.Url;
            if (referer.Length > 0) headers.Add("Referer: " + referer);
            if (_sniffer.Add("detail", m.Url, headers, "详情页播放源", name: m.Name,
                             pageUrl: detail.Url, episode: m.Ep, episodeTo: m.EpTo) is not null)
                added++;
            else
                _sniffer.Enrich(m.Url, m.Name, headers, authoritative: true, episode: m.Ep, episodeTo: m.EpTo);
        }
        if (added > 0)
        {
            // 覆盖集号要按「入库后表里的真实集号」报：名字里已经带了集号时 Enrich 不会用传进来的
            // episode 覆盖它（预探测整季的保护），这时报 mapped 的集号就是假的 ——
            // 之前详情页明明给了第 1 集，日志却写着「覆盖集号 1」而表里是别的集号，排查时被带偏。
            var urls = mapped.Select(x => x.Url).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var landed = _sniffer.Snapshot()
                .Where(i => i.EpisodeNo > 0 && urls.Contains(i.Url))
                .Select(i => i.EpisodeNo)
                .Distinct().OrderBy(x => x).Take(12).ToList();
            Log.Key("详情", $"详情页播放源入库 {added} 条（{mapped.Count} 个入口，已按链接去重）"
                              + $" · 覆盖集号 {string.Join(",", landed)}");
            Say($"详情页已抓到 {added} 条（覆盖 {landed.Count} 集）");
        }
        return added;
    }

    /// <summary>详情页直取一次最多排几集（防呆：别把几千条入口全排进队列）。</summary>
    const int MaxSourceEps = 60;

    /// <summary>
    /// 详情页直取：把每一集「播放页」的源码用 HTTP 取回来，挖出清单入库。
    /// <para>
    /// <b>为什么需要它</b>：有一类站的真清单只写在播放页的播放配置里（17RIP 的
    /// <c>var player_aaaa={…"url":"…index.m3u8"}</c>），而详情页 HTML 里一条 m3u8 都没有；
    /// 更麻烦的是播放器跑在第三方解析器 iframe 里（<c>jx.*.com/m3u8/?url=…</c>），
    /// 点「播放」只会让那个 iframe 自己跑，本页一条请求都不发 —— CDP 嗅探永远等不到。
    /// 所以只能「自己去取播放页的源码」，全程不导航、不点播放：
    /// 用户停在详情页点一下「一键分析」，地址就该出来。
    /// </para>
    /// <para>
    /// 每集的 Referer 必须是<b>这一集自己的播放页</b>：CDN 按 Referer 校验盗链，统一填详情页会 403；
    /// 收尾的 <c>RelabelByReferer</c> 也靠它反推集号（统一填详情页会把整季压成第 1 集）。
    /// </para>
    /// </summary>
    async Task<int> HarvestEpisodeSourcesAsync(SeriesDetail detail, SiteProfile profile, CancellationToken ct)
    {
        var have = _sniffer.CoveredEpisodes();
        var eps = detail.Links
            .Where(l => l.Ep > 0 && l.Url.Length > 0)
            .GroupBy(l => l.Ep).Select(g => g.First())
            .Where(l => !have.Contains(l.Ep))
            .OrderBy(l => l.Ep)
            .Take(MaxSourceEps)
            .ToList();
        // 详情页自己就是第 1 集时不去取自己（那等于把已经打开的页面再下回来一遍）
        var self = NormUrl(detail.Url);
        eps.RemoveAll(l => NormUrl(l.Url) == self);
        if (eps.Count == 0) return 0;

        var series = _sniffer.SeriesName;
        var timeout = Math.Min(profile.EpisodeTimeoutMs, 15_000);
        // 站点并发上限给到 8，但这类「取一页 HTML」是纯 IO，仍然限制在 4 以内：
        // 再高只会把站点的风控/限速触发起来（实测 17RIP 并发 6 反而更容易拿到空页）
        var gate = new SemaphoreSlim(Math.Clamp(profile.Concurrency, 1, 4));
        var missed = new List<int>();
        var added = 0;

        Log.Debug("详情", $"详情页直取：按播放页源码取址 {eps.Count} 集"
                          + $"（{string.Join(",", eps.Take(10).Select(e => e.Ep))}{(eps.Count > 10 ? "…" : "")}）");

        var tasks = eps.Select(async e =>
        {
            await gate.WaitAsync(ct);
            try
            {
                if (ct.IsCancellationRequested) return;
                var urls = await FetchEpMediaAsync(e.Url, _sniffer.DefaultUserAgent, timeout, ct);
                if (urls.Count == 0) { lock (missed) missed.Add(e.Ep); return; }
                var name = series.Length > 0 ? $"{series} 第{e.Ep:00}集" : $"第{e.Ep:00}集";
                var n = 0;
                // 一页给多条（master + 子清单、多线路镜像）时只取前 2 条：再多也是同一集的镜像
                foreach (var u in urls.Take(2))
                    if (_sniffer.Add("html", u, ["Referer: " + e.Url], "详情直取", name: name,
                                     pageUrl: e.Url, episode: e.Ep, episodeTo: e.Ep,
                                     epAuthoritative: true) is not null)
                        n++;
                if (n == 0) lock (missed) missed.Add(e.Ep);
                Interlocked.Add(ref added, n);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                lock (missed) missed.Add(e.Ep);
                Log.Debug("详情", $"第 {e.Ep} 集播放页取源失败：{AnalysisLog.OneLine(ex.Message, 90)}");
            }
            finally { gate.Release(); }
        }).ToList();
        await Task.WhenAll(tasks);
        gate.Dispose();

        if (added > 0)
            Log.Key("详情", $"详情页直取：{eps.Count} 集播放页源码里取到 {added} 条地址"
                            + (missed.Count > 0
                                ? $"（{missed.Count} 集没挖到：{string.Join(",", missed.OrderBy(x => x).Take(8))}）"
                                : " · 已拿全"));
        else if (missed.Count > 0)
            Log.Debug("详情", $"详情页直取：{missed.Count} 集播放页源码里都没有 m3u8 · 需打开该页点「补漏」");
        return added;
    }

    /// <summary>
    /// ⑤b 播放接口逐集直读：把原项目油猴脚本那套「不碰播放器、直接问接口要地址」的做法
    /// 原生实现进一键分析（见 <see cref="EpisodeApis"/>）。返回新增条数。
    /// <para>
    /// 为什么这是修「第 1 集抓不到」的正解：黄桃 / 黄瓜 / 香蕉 / 妈妈这类站的 m3u8 全部由播放接口
    /// 下发，页面 HTML 里一条都没有。原来的链路是「打开分集页 → 等播放器发流 → CDP 嗅探」，
    /// 而第 1 集页恰好是广告插播 / 「点击播放」遮罩最集中的一页 —— 播放器不初始化就一条流都没有，
    /// 于是整部剧永远差第 1 集。直接问接口后，第 1 集和第 12 集完全等价，也不用点广告。
    /// </para>
    /// <para>
    /// 分块求值：一次问 <see cref="EpisodeApis.ChunkSize"/> 集，前一块的结果先入库，
    /// 后面某块超时也不会把已经拿到的集丢掉。
    /// </para>
    /// </summary>
    async Task<int> HarvestPlaybackApiAsync(SeriesDetail? detail, CancellationToken ct)
    {
        if (detail is null) return 0;
        var pageUrl = LiveUrl.Length > 0 ? LiveUrl : CurrentUrl;
        var adapter = EpisodeApis.For(pageUrl);
        if (adapter is null) return 0;

        // 集数：以详情识别为准；识别不出来就用已知分集入口数，仍然没有就别盲问（省得打 80 个空请求）
        var total = detail.Total > 0 ? detail.Total : detail.Links.Count;
        if (total <= 0)
        {
            Log.Debug("接口", $"{adapter.Site}：没识别出总集数，跳过接口直读");
            return 0;
        }
        total = Math.Min(total, adapter.MaxEps);

        var gated = detail.GatedEps;
        var have = _sniffer.CoveredEpisodes();
        var want = Enumerable.Range(1, total)
            .Where(ep => !have.Contains(ep) && !(gated is { Count: > 0 } && gated.Contains(ep)))
            .ToList();
        if (want.Count == 0) return 0;

        var series = _sniffer.SeriesName.Length > 0 ? _sniffer.SeriesName : detail.Title;

        // 接口顺手带回剧名时改用它（见 <see cref="EpisodeApiAdapter.TitlePath"/>）。
        // 必须在 Land 之前生效：Land 用 series 拼名字，改晚了这一批还是旧名。
        void ApplyApiTitle(string title)
        {
            if (adapter.TitlePath.Length == 0 || title.Trim().Length == 0) return;
            var n = _sniffer.Retitle(title);
            var now = _sniffer.SeriesName;
            if (now.Length == 0) return;
            if (now != series)
            {
                Log.Key("接口", $"{adapter.Site}：剧名按接口修正为「{now}」"
                                 + (n > 0 ? $" · 已重命名 {n} 条" : ""));
                series = now;
            }
        }

        Log.Key("接口", $"{adapter.Site}：播放接口逐集直读 {want.Count} 集"
                         + $"（{string.Join(",", want.Take(12))}{(want.Count > 12 ? "…" : "")}）· 并发 {EpisodeApis.Concurrency}");
        Say($"{adapter.Site}：按播放接口直读取址（第 {string.Join(",", want.Take(6))}{(want.Count > 6 ? "…" : "")} 集）");

        var added = 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var failedEps = new List<int>();
        var wantSet = new HashSet<int>(want);
        _apiFullSeason = false;

        // 把一批 (集号, 地址) 落到嗅探表：跨集去重 + 命名 + Referer。两条通道共用。
        // 指纹按「剧 + 集号」定，不按 URL：妈妈这类站整季清单同路径、只有 ?t= 不同，
        // 而 t 属于易变参数（指纹里会被丢掉）—— 按 URL 判重会把 10 集压成 1 条（实测）。
        var apiScope = _sniffer.ScopeKey.Length > 0 ? _sniffer.ScopeKey : MediaSniffer.SeriesKeyOf(pageUrl);

        // 每集的 Referer 要指向「这一集自己的页面」，不能统一用详情页：
        // ① 下载第 5 集却带第 1 集的 Referer，CDN 会按盗链 403；
        // ② 收尾的 RelabelByReferer 会拿这个 Referer 反推集号，统一填详情页等于把整季压成第 1 集
        //    （2048 实测：接口入库 7 条覆盖 7 集，收尾后被改写成 1/7）。
        string RefererOf(int ep)
        {
            foreach (var l in detail.Links)
            {
                var to = l.EpTo > l.Ep ? l.EpTo : l.Ep;
                if (l.Ep > 0 && ep >= l.Ep && ep <= to) return l.Url;
            }
            return detail.Url;
        }

        int Land(IEnumerable<(int Ep, string Url)> got)
        {
            var n = 0;
            foreach (var (ep, url) in got)
            {
                // season 一次回整季，可能顺带带回已经覆盖过的集：只认这一轮真正想要的，
                // 否则同一集会出现两条不同来源的行（表里看起来像「重复」）
                if (adapter.Kind == "season" && !wantSet.Contains(ep)) continue;
                // 跨集去重：同一地址被两集使用说明接口把签名复用了（或整季同一清单），
                // 只认第一次出现的集号 —— 与油猴脚本的「每集仅 1 条 + 跨集重复以第一条为准」一致。
                if (!seen.Add(url))
                {
                    Log.Debug("接口", $"第{ep:00}集 的地址已被前面的集用过，跳过（{url[..Math.Min(60, url.Length)]}…）");
                    continue;
                }
                var headers = new List<string> { "Referer: " + RefererOf(ep) };
                var name = series.Length > 0 ? $"{series} 第{ep:00}集" : "";
                if (_sniffer.Add("api", url, headers, "播放接口", name: name,
                                 pageUrl: detail.Url, episode: ep,
                                 keyOverride: $"api|{apiScope}|{ep}", replaceUrlOnHit: true,
                                 epAuthoritative: true) is not null) n++;
                failedEps.Remove(ep);
            }
            return n;
        }

        // ── 通道一：HTTP 直取 ──
        // 站点把渲染进程主线程占死时（香蕉），页内 fetch 连 evaluate 都回不来，
        // 只有从 C# 直接问接口才有救。这类站的接口通常不需要会话，裸 POST 就能拿到清单。
        if (adapter.HttpMode && EpisodeApiHttp.Supports(adapter))
        {
            var (items, why, apiTitle) = await EpisodeApiHttp.RunAsync(
                adapter, pageUrl, want[0], want[^1], TopUpHttp, _ua,
                u => CookiesForAsync(_view.CoreWebView2!, u), ct);
            ApplyApiTitle(apiTitle);
            if (items.Count > 0)
            {
                added += Land(items);
                Log.Debug("接口", $"{adapter.Site}：HTTP 直取样本 "
                                  + string.Join(" | ", items.Take(3).Select(x => $"第{x.Ep}集 {x.Url}")));
                Log.Key("接口", $"{adapter.Site}：HTTP 直取拿到 {items.Count} 集"
                                 + $"（第 {items[0].Ep}~{items[^1].Ep} 集，不走页内求值）");
            }
            else
            {
                Log.Warn("接口", $"{adapter.Site}：HTTP 直取也没拿到地址"
                                 + (why.Length > 0 ? $" · {why}" : "") + " · 剩余集交给「补漏」（打开那一集再点）");
            }
        }

        // season 型（2048）：一次请求就把整季清单拿回来了，再按 20 集切块等于把同一份清单重复拉几遍
        var chunkSize = adapter.Kind == "season" ? want.Count : EpisodeApis.ChunkSize;

        if (!adapter.HttpMode)
        for (var start = 0; start < want.Count; start += chunkSize)
        {
            if (ct.IsCancellationRequested) break;
            var chunk = want.Skip(start).Take(chunkSize).ToList();
            var js = EpisodeApis.BuildScript(adapter, chunk[0], chunk[^1]);

            string? raw = null;
            try
            {
                var (ok, val, err) = await EvalFullAsync(js, awaitPromise: true);
                if (!ok)
                {
                    Log.Warn("接口", $"{adapter.Site}：接口直读求值失败 · {AnalysisLog.OneLine(err, 120)}");
                    break;
                }
                raw = val;
            }
            catch (Exception ex)
            {
                Log.Warn("接口", $"{adapter.Site}：接口直读异常 · {AnalysisLog.OneLine(ex.Message, 120)}");
                break;
            }

            var got = EpisodeApis.ParseResult(raw, out var failed, out var reason, out var pageTitle);
            ApplyApiTitle(pageTitle);
            if (got.Count == 0)
            {
                Log.Warn("接口", $"{adapter.Site}：这一块（第 {chunk[0]}~{chunk[^1]} 集）没拿到地址"
                                 + (reason.Length > 0 ? $" · {reason}" : "") + " · 剩余集交给「补漏」（打开那一集再点）");
                break;
            }

            added += Land(got);
            foreach (var (ep, _) in got.Where(x => !_sniffer.CoveredEpisodes().Contains(x.Ep)))
                if (!failedEps.Contains(ep)) failedEps.Add(ep);
            if (failed > 0) Log.Debug("接口", $"这一块有 {failed} 集没返回 m3u8");
        }

        // ── 通道二兜底：页内那一轮一条都没拿到（多半是渲染进程被卡住），换 HTTP 再试一次 ──
        if (added == 0 && !adapter.HttpMode && EpisodeApiHttp.Supports(adapter) && !ct.IsCancellationRequested)
        {
            Log.Info("接口", $"{adapter.Site}：页内求值没拿到地址，改用 HTTP 直取再试一次");
            // 上一轮哪怕没入库也已经把地址塞进跨集去重表了（例如地址被判「不像媒体」整批丢弃时），
            // 这里必须清掉，否则第二条通道拿到的地址全被判成「前面的集用过」，一条也进不来。
            seen.Clear();
            var (items, why, apiTitle) = await EpisodeApiHttp.RunAsync(
                adapter, pageUrl, want[0], want[^1], TopUpHttp, _ua,
                u => CookiesForAsync(_view.CoreWebView2!, u), ct);
            ApplyApiTitle(apiTitle);
            if (items.Count > 0)
            {
                added += Land(items);
                Log.Key("接口", $"{adapter.Site}：HTTP 直取拿到 {items.Count} 集"
                                 + $"（第 {items[0].Ep}~{items[^1].Ep} 集）");
            }
            else if (why.Length > 0)
            {
                Log.Warn("接口", $"{adapter.Site}：HTTP 直取同样失败 · {why}");
            }
        }

        if (added > 0)
        {
            var cov = _sniffer.CoveredEpisodes();
            // 整季都拿到了：后面响应体扫描再往表里塞同一批「裸 CDN」地址纯属噪音
            _apiFullSeason = cov.Count >= total;
            Log.Key("接口", $"{adapter.Site}：接口直读新增 {added} 条 · 覆盖 {cov.Count} 集"
                             + (failedEps.Count > 0 ? $" · 未取到第 {FormatEpisodes(failedEps.Distinct().OrderBy(x => x).Take(10).ToList())} 集" : ""));
        }
        return added;
    }

    /// <summary>
    /// 详情页就是第 1 集播放页时，把这一页上未编号的流记成第 1 集。
    /// 只在该页地址里看不出集号、且详情显示不止 1 集时执行，避免把真正的第 3 集标成第 1 集。
    /// </summary>
    int MarkPageAsEpisodeOne(PageProbe page, SeriesDetail? detail)
    {
        if (detail is null || detail.Total <= 1) return 0;
        if (page.Url.Length == 0) return 0;
        if (MediaSniffer.EpisodeOfUrl(page.Url) > 0) return 0;
        var n = _sniffer.AssignUnnumbered(1, page.Url);
        if (n > 0) Log.Debug("详情", $"详情页即第 1 集：本页 {n} 条流已标记为第01集");
        return n;
    }

    /// <summary>
    /// 收尾校验：按总集数核对覆盖情况、按链接地址去重，最后给一句可读结论。
    /// <para>
    /// 需求变更：<b>不再自动补抓</b>。以前这里会自动重爬缺失集 + HTTP 预取补漏，
    /// 结果是「分析结束了还要再等一两分钟」，对接口型站点更是白跑。
    /// 现在缺集只报出来，由用户打开那一集的播放页后点「补漏」——CDP 嗅探当前页，
    /// 成功率远高于程序盲猜地址。
    /// </para>
    /// </summary>
    async Task VerifyAsync(SeriesDetail? detail, CancellationToken ct)
    {
        await Task.CompletedTask;   // 保持 async 签名：调用方按「可能等待」处理，后续加校验也不改接口
        // 单集发布页（57 的 /events/）：只核对「本页抓到了什么」，不按整剧算缺失。
        if (_singleEpisode)
        {
            var got = _sniffer.CoveredEpisodes();
            var epText = got.Count > 0 ? $"第{string.Join(",", got.OrderBy(x => x))}集" : "未识别集号";
            var nm = _sniffer.SeriesName.Length > 0 ? _sniffer.SeriesName : (detail?.Title ?? "video");
            LastAnalysisSummary = $"《{nm}》单集页 · {epText} · 共 {_sniffer.Count} 条"
                                  + (_sniffer.Count == 0 ? "（本页未发出可下载地址，可点播放或换播放器再试）" : "");
            Log.Key("校验", LastAnalysisSummary);
            Say(LastAnalysisSummary);
            return;
        }

        // 收尾前先按「这条流来自哪一集页」（Referer）把集号归一：
        // 播放器预取邻集、XHR 权威修正都会让集号漂移。接口通道写入的集号带权威标记，
        // RelabelByReferer 不会覆盖它们（否则 2048 的 7 集会被压成第 1 集）。
        var relabeled = _sniffer.RelabelByReferer();
        if (relabeled > 0) Log.Debug("校验", $"按分集页地址纠正 {relabeled} 条流的集号");

        var rawCovered = _sniffer.CoveredEpisodes();
        var total = _sniffer.DeclaredTotal;
        if (total <= 0 && detail is not null) total = detail.Total;
        if (total <= 0 && rawCovered.Count > 0) total = rawCovered.Max();
        // 越界集号：详情页说一共 7 集，结果里却出现「第08集」——一定是集号推错（地址里的十六进制
        // ID 被当成集号）。这种条目不参与「已覆盖」统计，否则摘要会自相矛盾：
        // 「7/7 集 · 缺 1」同时成立，用户根本看不出到底缺没缺。它们保留在结果表里（不静默丢条），
        // 只在这里点出来，让人知道那一条是错的。
        var beyond = total > 0 ? rawCovered.Where(e => e > total).OrderBy(x => x).ToList() : [];
        var covered = total > 0 ? rawCovered.Where(e => e >= 1 && e <= total).ToHashSet() : rawCovered;
        if (beyond.Count > 0)
            Log.Warn("校验", $"越界集号 {FormatEpisodes(beyond)} 超出总集数 {total} · 疑为集号误判，不计入覆盖");

        // 同集多线路：去重是按链接的，多个播放器/镜像会保留多条 —— 这不是错误，日志里说明即可
        var multi = _sniffer.Snapshot()
            .Where(i => i.EpisodeNo > 0)
            .GroupBy(i => i.EpisodeNo)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .OrderBy(x => x)
            .ToList();

        var missing = total > 0
            ? Enumerable.Range(1, total).Where(e => !covered.Contains(e)).ToList()
            : [];
        // APP 专享的集（橙果第 7 集起）网页端拿不到流，不算「缺失」
        var gatedEps = detail?.GatedEps ?? new HashSet<int>();
        var gatedMissing = missing.Where(gatedEps.Contains).OrderBy(x => x).ToList();
        if (gatedMissing.Count > 0)
        {
            missing = missing.Where(e => !gatedEps.Contains(e)).ToList();
            Log.Key("校验", $"第 {FormatEpisodes(gatedMissing)} 集是 APP 专享（页面入口标 APP），网页端没有流 · 不计入缺失");
        }
        var freeTotal = total > 0 ? Math.Max(0, total - gatedEps.Count(e => e <= total)) : 0;
        Log.Debug("校验", $"完整性：{covered.Count}/{total} 集 · 结果 {_sniffer.Count} 条"
                          + $"{(multi.Count > 0 ? $" · 同集多线路 {multi.Count} 集" : "")}"
                          + $"{(missing.Count > 0 ? $" · 缺 {missing.Count} 集（{FormatEpisodes(missing)}）" : " · 无缺失")}");

        var name = _sniffer.SeriesName.Length > 0 ? _sniffer.SeriesName : (detail?.Title ?? "video");
        var gatedNote = gatedMissing.Count > 0
            ? $"（第 {FormatEpisodes(gatedMissing)} 集为 APP 专享，网页端无流；可爬 {freeTotal} 集）"
            : "";
        // 缺集时给出「怎么补」的动作提示：补漏现在是手动的（打开那一集的播放页 → 点补漏）。
        var hint = missing.Count > 0 ? " · 可打开该集播放页后点「补漏」" : "";
        LastAnalysisSummary = total > 0
            ? (missing.Count == 0
                ? $"《{name}》完整 · {covered.Count}/{total} 集{gatedNote} · 共 {_sniffer.Count} 条"
                : $"《{name}》{covered.Count}/{total} 集 · 缺 {FormatEpisodes(missing)}{hint}{gatedNote} · 共 {_sniffer.Count} 条")
            : $"《{name}》共 {_sniffer.Count} 条（未能识别总集数，可按分集链接手动补漏）";
        if (missing.Count == 0) Log.Key("校验", LastAnalysisSummary);
        else Log.Warn("校验", LastAnalysisSummary);
        Say(LastAnalysisSummary);
    }

    /// <summary>
    /// 当前站是否允许「整季预取」。配置在 <c>site-profiles.json</c> 的 <c>prefetch</c> 字段，
    /// 目前只有 57 短剧、橙果短剧开启（它们的分集页 HTML 里直接带 hls 地址）。
    /// </summary>
    bool SiteProfilesPrefetchNow()
    {
        var profile = SiteProfiles.For(PageUrlForProfile(), DocumentTitleSafe());
        if (profile is null) return false;
        if (profile.Prefetch) return true;
        Log.Debug("预取", $"{profile.Name} 未开启整季预取（该站地址由接口/播放器下发，盲拉分集页挖不到东西）");
        return false;
    }

    static string FormatEpisodes(IReadOnlyList<int> eps)
    {
        if (eps.Count == 0) return "无";
        var shown = string.Join(",", eps.Take(12));
        return eps.Count > 12 ? shown + $"… 等 {eps.Count} 集" : shown;
    }
}
