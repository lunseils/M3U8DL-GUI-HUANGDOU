using System.Text.RegularExpressions;

namespace M3U8DL.Browser;

/// <summary>
/// 剧名清洗：把页面标题 / og:title / h1 里混着的站名、推广词、集号尾巴剥掉，只留剧名。
/// <para>
/// 需求（本轮）：57 网和其他站的剧名<b>只保留书名号里的内容</b>，不得带「AI成人短剧」「合集」
/// 等字样。实测页面标题长这样：
/// <c>AI成人短剧《妈妈的春梦》合集 -57吃瓜·短剧频道</c>、
/// <c>AI成人短剧 妈妈的春梦 第6集 同一屋檐下…</c>、
/// <c>剧名 第1-3集 副标题</c>。
/// </para>
/// <para>
/// 规则顺序（前一条命中就不再往下切，避免把合法剧名里的分隔符当噪声）：
/// ① 有《》→ 取书名号内文本（这是作者/站方给的正式剧名，最可信）；
/// ② 否则按站名后缀 / 分隔符 / 集号尾巴 / 更新进度依次截断；
/// ③ 最后统一剥掉开头「AI成人短剧 / 短剧」与结尾「合集 / 全集 / 在线观看」等推广词。
/// </para>
/// <para>
/// 纯函数、无 IO：详情识别、嗅探器命名、站点脚本兜底都走这一份，保证同一个剧只有一种名字。
/// </para>
/// </summary>
internal static class SeriesName
{
    /// <summary>书名号：允许书名号里带空格（「《某 剧》」）。</summary>
    static readonly Regex Book = new(@"《\s*([^》]{1,60}?)\s*》", RegexOptions.Compiled);

    /// <summary>集号范围：第1-3集 / 第 3 ~ 5 话 / 57-59集。</summary>
    static readonly Regex EpisodeRange = new(
        @"第?\s*\d{1,4}\s*[-–~—─至到]\s*\d{1,4}\s*[集话話期]",
        RegexOptions.Compiled);

    /// <summary>单集：第6集 / 第 12 话 / 第3期。</summary>
    static readonly Regex EpisodeOne = new(@"第\s*\d{1,4}\s*[集话話期]", RegexOptions.Compiled);

    /// <summary>裸范围（没有「第」「集」）：「剧名 57-59 副标题」。前面必须是分隔符，避免误伤 2024-2025 这类剧名。</summary>
    static readonly Regex BareRange = new(
        @"(?<=[\s\-_·|])第?\s*\d{1,3}\s*[-–~—]\s*\d{1,3}(?=[\s\-_·|]|$)",
        RegexOptions.Compiled);

    /// <summary>
    /// 裸范围但带边界：「剧名 1-3 副标题」「剧名 57-59 隔壁熟女」。前面必须是开头或分隔符，
    /// 数字限 1~3 位，避免把 2024-2025 这类年份/ID 当成集号。
    /// </summary>
    static readonly Regex BareRangeLoose = new(
        @"(?:^|[\s\-_·|第])\s*(\d{1,3})\s*[-–~—─至到]\s*(\d{1,3})(?=[\s\-_·|]|$)",
        RegexOptions.Compiled);

    /// <summary>「更新至12集 / 更新到第8集」属于状态，不是剧名。</summary>
    static readonly Regex UpdateTail = new(@"更新(?:至|到).*$", RegexOptions.Compiled);

    /// <summary>站名后缀：<c>-57吃瓜·短剧频道</c>、<c> - 57短剧</c>、<c>|57cg9</c>。只认已知短剧站品牌，别乱切。</summary>
    static readonly Regex SiteSuffix = new(
        @"\s*[-–|·]\s*(?:57(?:cg\d*|duanju|chigua)?[^\s]*|黄果短剧|黄桃短剧|黄瓜短剧|野果短剧|柚子短剧|香蕉短剧|荔枝短剧|橙果短剧|2048短剧)\s*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>常见标题分隔符：<c>剧名 - 副标题</c>、<c>剧名 | 站名</c>、<c>剧名_分类</c>。</summary>
    static readonly Regex Separator = new(@"\s(?:[-–—|｜]|_)\s|\s\|\s|_", RegexOptions.Compiled);

    /// <summary>开头推广词（可重复出现：「AI成人短剧 短剧 剧名」）。</summary>
    static readonly Regex PrefixNoise = new(
        @"^(?:AI\s*成人短剧|AI\s*短剧|成人短剧|AI\s*漫剧|短剧|网剧|新剧|热播剧)(?=[\s:：\-·|]|$)[\s:：\-·|]*",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>结尾推广词：「…合集」「…全集」「…在线观看」「…高清完整版」，以及列表页的「共 4490 条」。</summary>
    static readonly Regex SuffixNoise = new(
        @"[\s\-·|]*(?:合集|全集|完结|在线观看|免费观看|高清完整版|高清|完整版|未删减版?|无删减|抢先版?|HD|共\s*\d+\s*[条部集])\s*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>开头的方括号标签：【短剧】【高清】【合集】。只切含推广词的，不动【某剧名】。</summary>
    static readonly Regex BracketPrefix = new(
        @"^[【\[（(]\s*(?:AI\s*)?(?:成人)?(?:短剧|漫剧|高清|合集|推荐|完结|热播)\s*[】\]）)][\s\-·:：|]*",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>文件名非法字符（剧名会直接当输出文件名 / 任务名用）。</summary>
    static readonly Regex InvalidFileChars = new(@"[\\/:*?""<>|]", RegexOptions.Compiled);

    static readonly Regex Spaces = new(@"\s+", RegexOptions.Compiled);

    static readonly char[] TrimChars =
        [' ', '\t', '-', '–', '—', '_', '·', '，', ',', '。', '.', '、', ':', '：', '|', '｜', '/', '\\', '+', '~', '"', '\'', '“', '”', '《', '》', '#', '＊', '*', '【', '】'];

    /// <summary>剧名上限：太长会撑爆任务名与文件名，40 个字符足够覆盖短剧名。</summary>
    const int MaxLength = 40;

    /// <summary>
    /// 清洗剧名。空输入返回空串；实在洗不出东西时退回「原文前 40 字」，保证调用方永远有名字可用。
    /// </summary>
    public static string Clean(string? raw)
    {
        var text = (raw ?? "").Trim();
        if (text.Length == 0) return "";

        var book = Book.Match(text);
        if (book.Success)
        {
            // 书名号里的内容就是剧名：不再往里切分隔符（「《A - B》」是合法剧名）
            text = book.Groups[1].Value;
        }
        else
        {
            // 先按「集数前的最后一段」取剧名（需求：剧名空格前的部分一律丢弃）。
            // 这一步必须排在分隔符截断之前：2048 的标题是
            // 「2048 原创 - 被同学强奸的巨乳妈妈 第1集 - AI短剧」，
            // 先按分隔符切会只切出站方品牌「2048 原创」，剧名反而丢了。
            var byMarker = NameBeforeMarker(text);
            if (byMarker is not null)
            {
                text = byMarker;
            }
            else
            {
                // 集号在标题最前面（「第3集 - 剧名」）：先把集号切掉，再按分隔符取后半段
                text = CutAllMarkers(text);
                text = CutAt(text, SiteSuffix);
                text = CutAt(text, Separator);
            }
        }

        // 推广词可能叠着出现（「AI成人短剧 短剧 剧名 合集 高清」），循环剥到稳定为止
        for (var i = 0; i < 4; i++)
        {
            var before = text;
            text = PrefixNoise.Replace(text, "");
            text = SuffixNoise.Replace(text, "");
            text = BracketPrefix.Replace(text, "");
            text = text.Trim(TrimChars);
            if (text == before) break;
        }

        text = InvalidFileChars.Replace(text, "_");
        text = Spaces.Replace(text, " ").Trim(TrimChars);

        // 洗空了（标题只有推广词）：退回原文，至少别让任务名变成空
        if (text.Length == 0) text = Spaces.Replace(raw!.Trim(), " ").Trim(TrimChars);
        if (text.Length > MaxLength) text = text[..MaxLength].Trim(TrimChars);
        return text;
    }

    /// <summary>在第一个匹配处截断并保留前半段；匹配在开头时整段丢掉该匹配（避免留下空串）。</summary>
    static string CutAt(string text, Regex re)
    {
        var m = re.Match(text);
        if (!m.Success) return text;
        if (m.Index <= 0) return text[(m.Index + m.Length)..].TrimStart();
        return text[..m.Index];
    }

    /// <summary>
    /// 取「集数标记」前的那一段当剧名；没有集数标记时返回 null（交给 <see cref="CutAllMarkers"/>）。
    /// <para>
    /// 需求原话：「AI成人短剧 垃圾堆里的帝王 第7集，中间有两个空格，在集数前的就是剧名，
    /// 剧名空格前的丢弃」。实测标题也确实是这个形状，只是前缀品牌千奇百怪
    /// （AI成人短剧 / 麻豆传媒 / 某某影视…），不可能靠白名单一个个列。
    /// </para>
    /// <para>
    /// 从后往前挑：跳过明显是副标题的段（太长、带省略号/顿号/逗号），取第一个像剧名的段。
    /// 这样「剧名 副标题 第N集」也能退回到剧名，而不是把副标题当剧名。
    /// </para>
    /// </summary>
    static string? NameBeforeMarker(string text)
    {
        var idx = FirstMarkerIndex(text);
        if (idx is null) return null;
        var head = text[..idx.Value];
        var segs = Spaces.Split(head).Where(s => s.Length > 0).ToArray();
        if (segs.Length == 0) return null;
        if (segs.Length == 1) return segs[0];
        for (var i = segs.Length - 1; i >= 0; i--)
        {
            var s = segs[i].Trim(TrimChars);
            if (s.Length < 2) continue;
            // 副标题特征：超长、带省略号、带列举标点 —— 往前退一段
            if (s.Length > 24 || s.Contains('…') || s.Contains('、') || s.Contains('，') || s.Contains('。')) continue;
            return s;
        }
        return segs[^1].Trim(TrimChars);
    }

    /// <summary>最早的集数标记位置（四种写法同一优先级，比谁更靠前）。</summary>
    static int? FirstMarkerIndex(string text)
    {
        int best = -1;
        foreach (var re in new[] { EpisodeRange, EpisodeOne, UpdateTail, BareRange })
        {
            var m = re.Match(text);
            if (!m.Success) continue;
            if (best < 0 || m.Index < best) best = m.Index;
        }
        return best < 0 ? null : best;
    }

    /// <summary>没有可用集数标记时，把各种「集号尾巴」依次切掉（保持原有行为）。</summary>
    static string CutAllMarkers(string text)
    {
        text = CutAt(text, EpisodeRange);
        text = CutAt(text, EpisodeOne);
        text = CutAt(text, UpdateTail);
        text = CutAt(text, BareRange);
        return text;
    }

    /// <summary>
    /// 从「剧名 第NN集」里取集号；也认范围「第1-3集」（返回 start/end）。
    /// 供结果表补集号与完整性校验共用，避免两处正则写法不一致。
    /// </summary>
    public static (int Start, int End) ParseEpisode(string? name)
    {
        var s = name ?? "";
        if (s.Length == 0) return (0, 0);
        var range = EpisodeRange.Match(s);
        if (range.Success)
        {
            var nums = Regex.Matches(range.Value, @"\d{1,4}");
            if (nums.Count >= 2 &&
                int.TryParse(nums[0].Value, out var a) &&
                int.TryParse(nums[1].Value, out var b) && a > 0 && b >= a)
                return (a, b);
        }
        var one = EpisodeOne.Match(s);
        if (one.Success && int.TryParse(Regex.Match(one.Value, @"\d{1,4}").Value, out var n) && n > 0)
            return (n, n);

        // 57 的播放入口标题大量是「剧名 1-3 副标题」「剧名 7-8 怨恨员工…」：
        // 既没有「第」也没有「集」，前两条正则都命不中，会把 10 集只认出 6 集。
        var bare = BareRangeLoose.Match(s);
        if (bare.Success &&
            int.TryParse(bare.Groups[1].Value, out var ba) &&
            int.TryParse(bare.Groups[2].Value, out var bb) && ba > 0 && bb >= ba)
            return (ba, bb);
        return (0, 0);
    }
}
