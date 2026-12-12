using System.Collections.Concurrent;
using System.Drawing;

namespace M3U8DL.Browser;

/// <summary>收藏夹顶部「脚本网站」里的一格：站名 + 当前入口 + 自己的图标。</summary>
internal sealed record SiteTile(string Id, string Name, string Host, string Url, string Script)
{
    /// <summary>有没有逐站脚本。没有的站走适配器 / 通用 DOM 通路，界面上标一下免得用户以为是坏的。</summary>
    public bool HasScript => Script.Length > 0;
}

/// <summary>
/// 脚本站点目录：把「站点档案（<c>site-profiles.json</c>）」和「脚本库（<c>index.json</c> + 各 js 的
/// <c>@match</c>）」并成一份收藏夹能直接用的清单 —— 一个站一格，带自己的图标、当前可用域名。
/// <para>
/// 为什么要并：收藏夹原来只是「用户手动 ★ 过的页面」，与站点脚本没有任何关系，于是
/// ① 抽屉空的时候看不出这台机器支持哪些站；② 站点换了域名后，旧收藏点开就是一对广告页；
/// ③ 每个站连个图标都没有，一排灰字母块。这里把「脚本能跑的站」直接摆出来，
/// 入口取域名档案里的 <c>latest</c>（即当前发布域名），点一下就落到现有域。
/// </para>
/// <para>
/// 图标不联网抓：<c>config/site-icons/{id}.png</c> 随发布包落地（48×48，各站自己的 favicon）。
/// 短剧站换域名频繁，且不少站 <c>/favicon.ico</c> 是 404 —— 运行时再去抓只会得到一排字母块，
/// 抽屉打开瞬间还要闪一次。抓不到文件时返回 null，行控件再退回字母块。
/// </para>
/// </summary>
internal static class SiteCatalog
{
    /// <summary>图标缓存（一张 48×48 PNG 解出来约 9KB，几十个站全留也无所谓）。</summary>
    static readonly ConcurrentDictionary<string, Image?> Icons = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 目录里的所有站点。顺序＝站点档案里的顺序（人工排过：主力站在前），
    /// 档案里没有、但有逐站脚本的站补在末尾（脚本能跑却没档案，说明只差一条配置）。
    /// </summary>
    public static IReadOnlyList<SiteTile> All
    {
        get
        {
            var list = new List<SiteTile>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var profiles = SiteProfiles.All;
            // 「不想在收藏夹看到它」≠「删掉档案」：catalogHidden 只让这一格从目录里消失，
            // 档案照旧参与域名命中、去广告与 Flutter 语义树。所以这里只过滤展示，不删配置。
            var hidden = profiles
                .Where(p => p.CatalogHidden && p.Name.Length > 0)
                .Select(p => p.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var p in profiles)
            {
                if (p.Id.Length == 0 || p.Id == "default") continue;
                if (p.CatalogHidden) continue;
                if (!seen.Add(p.Id)) continue;
                list.Add(ToTile(p.Id, p.Name, p.Hosts, p.Script));
            }
            foreach (var s in SiteScriptLibrary.All)
            {
                // 有脚本、但档案里标了 catalogHidden 的站，同样不进目录
                if (hidden.Contains(s.Site)) continue;
                // 脚本库里的「站名」与档案里的「id」不是一个键（黄果短剧 / huangguo），
                // 这里按站名判重 —— 早先按 id 判，结果同一站在清单里出现两格（一格域名图标、一格字母块）。
                if (list.Any(t => string.Equals(t.Name, s.Site, StringComparison.OrdinalIgnoreCase))) continue;
                var hosts = s.Matches
                    .Select(m => m.Replace("*://", "").Replace("https://", "").Replace("http://", ""))
                    .Select(m => m.Split('/')[0].TrimStart('*', '.').Trim())
                    .Where(h => h.Length > 0 && h != "*")
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (hosts.Count == 0) continue;
                var id = SlugOf(hosts[0]);
                list.Add(ToTile(id, s.Site, hosts, s.File));
            }
            return list;
        }
    }

    /// <summary>主机对应的站点（收藏行用它把「域名图标」换成「站点图标」）。</summary>
    public static SiteTile? ForHost(string host)
    {
        if (string.IsNullOrWhiteSpace(host)) return null;
        var h = host.Trim().ToLowerInvariant();
        foreach (var t in All)
        {
            if (t.Host.Length == 0) continue;
            if (h.Equals(t.Host, StringComparison.OrdinalIgnoreCase) ||
                h.EndsWith("." + t.Host, StringComparison.OrdinalIgnoreCase)) return t;
        }
        return null;
    }

    static SiteTile ToTile(string id, string name, IReadOnlyList<string> hosts, string script)
    {
        // 入口优先用域名档案里的「最新发布域名」：档案里的 hosts 第一位可能是旧域名
        // （比如黄豆的 lyfxoxpf.cc 已经变成扫码落地页），latest 才是现在能打开的那个。
        // 入口路径同理取档案的 entry：aibyq.cc 的根路径是「正在进入 AI短剧…」中转页
        // （1.5 秒后 JS 跳 /home/），直达 /home/ 不会把分析跑在中转页上。
        var host = "";
        var entry = "";
        foreach (var h in hosts)
        {
            var d = SiteDomains.For(h);
            var latest = d?.Latest;
            if (!string.IsNullOrWhiteSpace(latest)) { host = latest; entry = d!.Entry; break; }
        }
        if (host.Length == 0)
        {
            host = hosts.FirstOrDefault(h => !string.IsNullOrWhiteSpace(h)) ?? "";
            if (host.Length > 0) entry = SiteDomains.For(host)?.Entry ?? "";
        }
        var url = host.Length > 0 ? "https://" + host + (entry.Length > 0 ? entry : "/") : "";
        return new SiteTile(id, name, host, url, script);
    }

    /// <summary>把主机名压成 id（脚本库兜底项用）：5t7duanju.net → 5t7duanju。</summary>
    static string SlugOf(string host)
    {
        var s = host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host[4..] : host;
        return s.Replace('.', '-');
    }

    /// <summary>图标目录：与站点档案同一个 <c>config</c> 目录下的 <c>site-icons</c>。</summary>
    public static string IconDir
    {
        get
        {
            var src = SiteProfiles.Source;
            var dir = src.Length > 0 ? Path.GetDirectoryName(src) : null;
            if (string.IsNullOrEmpty(dir)) dir = SiteScriptLibrary.ScriptDir;
            return string.IsNullOrEmpty(dir) ? "" : Path.Combine(dir, "site-icons");
        }
    }

    /// <summary>
    /// 取站点自己的图标（48×48 PNG）。读不到返回 null —— 调用方退回「按主机名定色的字母块」，
    /// 绝不能因为少一张图就让这一行画不出来。
    /// </summary>
    public static Image? Icon(string id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        if (Icons.TryGetValue(id, out var cached)) return cached;
        Image? img = null;
        try
        {
            var dir = IconDir;
            if (dir.Length > 0)
            {
                var path = Path.Combine(dir, id + ".png");
                if (File.Exists(path))
                {
                    // 先整块读进内存再解码：Bitmap 会惰性读流，流一关后续 DrawImage 就抛 generic error
                    var bytes = File.ReadAllBytes(path);
                    using var ms = new MemoryStream(bytes);
                    using var decoded = new Bitmap(ms);
                    img = new Bitmap(decoded);
                }
            }
        }
        catch { img = null; }
        if (Icons.Count >= 64) Icons.Clear();
        Icons[id] = img;
        return img;
    }
}
