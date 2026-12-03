namespace M3U8DL;

/// <summary>
/// 浏览器插件推送的「一批任务」摘要。
///
/// 为什么需要它：插件抓一部剧是把每集逐条 POST 上来的，一集一条。
/// 程序如果每条都写日志、弹气泡，几十集就是几十条刷屏，用户根本看不出「这次到底抓了哪部剧、多少集」。
/// 所以这里做一次聚合：静默窗口内到达的推送并成一条 ——「《剧名》共 N 集 · 已加入 X 个任务」。
///
/// 纯逻辑，不碰 UI，便于单测（见 BridgeTests.DigestTests）。
/// </summary>
internal sealed class PushDigest
{
    /// <summary>按剧名归并；没有剧名（单条手动推送）时为空串。</summary>
    public string Title { get; private set; } = "";

    /// <summary>插件声明的总集数；手动推单条时为 0（表示不按集数结算）。</summary>
    public int Expect { get; private set; }

    public int Added { get; private set; }
    public int Skipped { get; private set; }

    /// <summary>已经处理过的条数（新增 + 跳过），用来判断这一批是否收齐。</summary>
    public int Got => Added + Skipped;

    public bool Empty => Got == 0 && Expect == 0;

    /// <summary>合并一次推送。title/total 来自插件，缺省时沿用已有值（不覆盖成空）。</summary>
    public void Add(string? title, int total, int added, int skipped)
    {
        var t = (title ?? "").Trim();
        if (t.Length > 0) Title = t;
        if (total > Expect) Expect = total;
        Added += added;
        Skipped += skipped;
    }

    /// <summary>
    /// 是否该结算了。
    /// <para>收齐了（Got ≥ Expect）→ 立刻结算；</para>
    /// <para>没声明集数（手动推单条）→ 静默窗口一过就结算；</para>
    /// <para>声明了集数但还没收齐 → 最多再等 <c>maxWait</c>，避免某几集抓失败时通知一直不来。</para>
    /// </summary>
    public bool ReadyToFlush(TimeSpan sinceLast, TimeSpan sinceFirst, TimeSpan quiet, TimeSpan maxWait)
    {
        if (Empty) return false;
        if (sinceLast < quiet) return false;                 // 后面还有推送在路上
        if (Expect > 0 && Got < Expect && sinceFirst < maxWait) return false;
        return true;
    }

    /// <summary>结算文案：一条里说清「哪部剧 / 共几集 / 进队几条 / 重复几条 / 漏了几集」。</summary>
    public string Message()
    {
        var head = Title.Length > 0 ? $"🧩 {Title} · 共 {Math.Max(Expect, Got)} 集" : "🧩 浏览器插件推送";
        var parts = new List<string> { head };

        if (Added > 0) parts.Add($"已加入 {Added} 个任务");
        if (Skipped > 0) parts.Add(Added > 0 ? $"{Skipped} 条重复已跳过" : $"全部已在队列中（{Skipped} 条重复）");
        if (Expect > Got && Added > 0) parts.Add($"{Expect - Got} 集没抓到");

        return string.Join(" · ", parts);
    }

    public void Reset()
    {
        Title = "";
        Expect = 0;
        Added = 0;
        Skipped = 0;
    }
}
