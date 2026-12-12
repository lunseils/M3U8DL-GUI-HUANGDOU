using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace M3U8DL;

/// <summary>
/// 下载执行层：N_m3u8DL-RE 与 yt-dlp 两条路径，
/// 负责起进程、解析输出、折算进度、判断成品是否落盘。
/// </summary>
internal sealed class Engine
{
    const int TermWaitMs = 2000;
    const int KillWaitMs = 1000;
    const double ProgressMinDelta = 0.5;
    const double ProgressMinInterval = 0.3;

    /// <summary>签名过期 / CBC 解密失败后，重新拉取播放列表重试 yt-dlp 的次数。</summary>
    const int PlaylistRefreshRetries = 2;

    static readonly Encoding Gbk;

    /// <summary>yt-dlp（Python 3）的输出编码：UTF-8，不能用 GBK 解。</summary>
    /// <remarks>
    /// 用 GBK 解 UTF-8 的中文会得到「瓒呰兘鍔涘… 绗?1闆?」这种乱码——
    /// 日志里的片名、Destination、错误提示全部不可读，排障时等于瞎子。
    /// Python 3.14 起标准流默认 UTF-8，所以 yt-dlp 一律按 UTF-8 读；
    /// N_m3u8DL-RE 是 .NET 老程序，仍旧按 GBK 读，两者不能混。
    /// </remarks>
    static readonly Encoding Utf8 = new UTF8Encoding(false);

    static Engine()
    {
        // 启用 GBK 等传统代码页：N_m3u8DL-RE 的中文日志必须按 GBK 解码。
        // 放在这里而不是 Program 里，单独引用本类的其它程序也能正常工作。
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Gbk = Encoding.GetEncoding(936, EncoderFallback.ReplacementFallback, DecoderFallback.ReplacementFallback);
    }

    // 第 4 段（速率）是可选的：万一跑的是不认识 %(progress.speed)s 的老版本 yt-dlp，
    // 输出仍只有 3 段，此时进度照常解析，只是没有速率 —— 不能让整条进度帧失配。
    static readonly Regex ReProgress = new(@"PROGRESS\|([\d.]+)%?\|(\d+|NA|None)\|(\d+|NA|None)(?:\|([\d.]+|NA|None))?", RegexOptions.Compiled);
    static readonly Regex ReFormats = new(@"Downloading (\d+) format", RegexOptions.Compiled);
    static readonly Regex ReRatio = new(@"(\d+)\s*/\s*(\d+)\s+(\d+(?:\.\d+)?)\s*%", RegexOptions.Compiled);
    static readonly Regex RePctOnly = new(@"(\d+(?:\.\d+)?)\s*%", RegexOptions.Compiled);
    /// <summary>
    /// 直播录制进度：RE 输出的是 <c>00:12:34/02:00:00 (Recording) 45%</a> 这类形态，
    /// 没有「已下 / 总数 分片」，ReRatio 完全匹配不到。参考 Ghost 的 live 正则。
    /// </summary>
    static readonly Regex ReLiveProgress = new(
        @"\d+:\d{2}:\d{2}\s*/\s*\d+:\d{2}:\d{2}[^\r\n]*?(?:Recording|Waiting)\s*\)?\s*(\d+)%",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    /// <summary>RE 0.6.0 混流失败只打 "ERROR : Mux failed" 并以 0 退出，必须自己识别。</summary>
    static readonly Regex ReMuxFailed = new(@"mux\s+failed|混流失败", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    /// <summary>
    /// RE 进度行尾部的速率字段，实测形态：<c>2/6 33.33% 1.33MB/3.98MB646.63KBps00:00:03</c>。
    /// 注意不要加 <c>\b</c> 收尾 —— 后面紧跟的是 "00:00:03"，'s' 与 '0' 都算单词字符，边界不成立。
    /// </summary>
    static readonly Regex ReSpeed = new(@"(\d+(?:\.\d+)?)\s*([KMGT])?Bps", RegexOptions.Compiled);
    static readonly Regex ReFlag = new(@"--[a-zA-Z][\w-]*", RegexOptions.Compiled);

    /// <summary>URL 查询串里的时效签名 / Token：一旦写进日志就等于泄露凭据。</summary>
    static readonly Regex ReUrlSecret = new(
        @"([?&](?:auth_key|token|access_token|signature|sig|key|x-cdn-auth)=)[^&\s]+",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static readonly HashSet<string> SecretHeaders = new(StringComparer.OrdinalIgnoreCase)
        { "cookie", "authorization", "x-cdn-auth", "x-auth-token" };

    // ============================================================
    // HTTP 状态码识别
    // ============================================================
    // 绝不能用裸子串 Contains("403") 判断 403：用户的播放地址里经常出现 403 这类数字
    // （例如 .../76c2f740358444279b5cf210ca446b31.m3u8），会把 404 误判成 403，
    // 结果是白跑一遍 N_m3u8DL-RE，还把用户引向"补 Cookie"这个错误方向。
    static readonly Regex ReHttpStatus = new(
        @"(?:http\s*error|httperror|http\s*status|status\s*code)\s*[:=]?\s*(\d{3})\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // "403 Forbidden" 这种没有 HTTP 前缀的写法；前置断言避免命中 URL / 路径里的裸数字
    static readonly Regex ReBareStatus = new(
        @"(?<![\w./\-])(\d{3})\s+(forbidden|unauthorized|bad\s+request|not\s+found|gone)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    readonly Action<string> _log;
    /// <summary>
    /// 详细输出（命令行、引擎原始日志行、参数探测结果）。只写文件、不进界面 ——
    /// 界面上留给人看的操作与结论，排查时再打开「详细日志」。
    /// </summary>
    readonly Action<string> _detail;
    readonly Action<int, double> _progress;
    readonly Action<int, long>? _speed;
    readonly Func<bool> _isRunning;
    /// <summary>
    /// 是否在起引擎前先取一次 m3u8 清单（点播/直播判定、403 证据）。
    /// 默认关闭：单元测试与截图工具会构造大量不存在的假 URL，预检只会白等 DNS；
    /// 真实运行由 Program.Main 置 true。
    /// </summary>
    public static bool ManifestPreflight { get; set; }
    /// <summary>
    /// 正在运行的下载进程 → 所属任务 id（探测进程不入表）。
    /// 一张表同时承担两件事：TerminateAll 遍历全部进程，TerminateTask 按任务 id 精确杀。
    /// 早先拆成「进程集合 + 进程→任务」两张表，每次增删都要两处同步，漏一处就是孤儿进程或泄漏。
    /// </summary>
    readonly System.Collections.Concurrent.ConcurrentDictionary<Process, int> _procs = new();
    /// <summary>只保护 RE 参数表缓存；yt-dlp 探测不再经过这把锁（见下方 _ytDlpLock 注释）。</summary>
    readonly object _cmdLock = new();

    HashSet<string>? _supportedFlags;
    string? _flagsExe;

    /// <summary>
    /// yt-dlp 探测状态的独立锁：只保护字段读写，绝不在锁内等进程。
    /// 旧实现把 4 个候选 × 超时的 --version 全塞进 _cmdLock，构造期预热长期持锁，
    /// UI 线程一问 YtDlpAvailable() 就被按在那里 —— 最坏一分钟窗口假死。
    /// </summary>
    readonly object _ytDlpLock = new();
    /// <summary>null = 从未探测；空数组 = 探测过但没找到；非空 = 可执行命令。</summary>
    string[]? _ytDlpCmd;
    /// <summary>上次 yt-dlp 探测的时刻（TickCount64）。用于失效「找不到」的负缓存。</summary>
    long _ytDlpProbedAt;
    /// <summary>正在进行的探测（single-flight）：并发调用共享同一次探测，不重复起进程。</summary>
    Task<string[]?>? _ytDlpProbeTask;
    /// <summary>「使用 yt-dlp / 未找到」的日志只播报一次，避免批量任务刷屏。</summary>
    bool _ytDlpAnnounced;

    /// <summary>
    /// 已确认「RE 被 CDN 按 TLS 指纹拒绝、yt-dlp 能过」的媒体域名。
    /// 只记域名而不是全局开关：换一部剧（换站）后仍然先给 RE 机会。
    /// <para>
    /// 必须是<b>集合 + 锁</b>：Engine 是单实例，一批任务会并发跑（并发数可调到 8），
    /// 原来只存一个字符串，A 站写进去、B 站一覆盖，A 的捷径就丢了；更糟的是某条任务
    /// 走捷径失败后会把它置 null，把别的任务刚记下的结论一起清掉。
    /// </para>
    /// </summary>
    readonly HashSet<string> _reRejectedHosts = new(StringComparer.OrdinalIgnoreCase);
    readonly object _rejectGate = new();

    /// <summary>
    /// 已确认「<c>--append-url-params</c> 会被判签名不符」的媒体域名。
    /// 依据是实测：同一批分片，带上清单 query 全 403、原样请求全 200。
    /// 记下来是为了同批后续集数不用再白跑一次必然失败的 RE。
    /// </summary>
    readonly HashSet<string> _noAppendHosts = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>本次实例是否做清单预检。</summary>
    readonly bool _preflight;

    /// <summary>
    /// 当前任务的清单预检结果（直播标记、403 正文证据）；无预检时为 null。
    /// <para>
    /// <b>必须是 AsyncLocal</b>，不能是普通字段：一批任务并发跑时共用同一个 Engine 实例，
    /// 普通字段会被后来的任务覆盖 —— 于是 A 任务的「直播判定 / 分片是否自带签名」用的是
    /// B 任务那一页的结论，表现为随机漏掉 <c>--live-real-time-merge</c> 或多加
    /// <c>--append-url-params</c>（后者必 403）。AsyncLocal 随每个任务的 await 链走，互不干扰。
    /// </para>
    /// </summary>
    readonly AsyncLocal<M3U8ProbeResult?> _probeLocal = new();

    M3U8ProbeResult? _probe
    {
        get => _probeLocal.Value;
        set => _probeLocal.Value = value;
    }

    /// <summary>
    /// 可用的 impersonate 目标缓存。故意做成静态：同一台机器上 yt-dlp 很少换，
    /// 每个批次 / 每个窗口都重新跑一次 --list-impersonate-targets 只会把“点开始”后的首任务拖慢。
    /// null = 还没探测/探测失败；空表 = 探测成功但没有可用目标（缺 curl_cffi）。
    /// </summary>
    static readonly object ImpLock = new();
    static string? _impKey;
    static List<ImpersonateTarget>? _impTargets;
    static bool _impProbed;
    static bool _impAnnounced;
    /// <summary>上次探测时刻（TickCount64）。空结果只信 5 分钟：用户可能刚装好 curl_cffi。</summary>
    static long _impProbedAt;
    const int ImpNegativeCacheMs = 5 * 60_000;

    /// <summary>
    /// 让指纹探测缓存失效。下载时撞上「不支持 impersonate」就调用它：
    /// 换 yt-dlp / 刚装 curl_cffi 后不必重启程序。
    /// </summary>
    static void ResetImpersonateCache()
    {
        lock (ImpLock)
        {
            _impProbed = false;
            _impTargets = null;
            _impKey = null;
            _impAnnounced = false;
        }
    }

    /// <summary>「找不到 yt-dlp」的负缓存有效期：用户常常刚 pip install 完就点开始下载。</summary>
    const int YtDlpNegativeCacheMs = 30_000;

    /// <summary>RE 的临时目录名（落在保存目录内，理由见 <see cref="BuildReCmd"/>）。</summary>
    public const string TempDirName = ".nm3u8dl-tmp";

    /// <summary>速率回写的最小间隔（秒）。进度行每 100~200ms 一条，再密也没有显示意义。</summary>
    const double SpeedMinIntervalSec = 0.6;

    /// <summary>
    /// 速率回写的节流闸门：变化超过 1/8 或距上次回写满 <see cref="SpeedMinIntervalSec"/> 才放行。
    /// 30 并发时进度行每秒能有上百条，不节流会把 UI 线程刷满（表格重绘是同步的）。
    /// </summary>
    static bool ThrottleSpeed(ref long last, ref double lastEmit, long bps)
    {
        var now = Environment.TickCount64 / 1000.0;
        if (now - lastEmit < SpeedMinIntervalSec && Math.Abs(bps - last) < Math.Max(1024, last / 8))
            return false;
        last = bps;
        lastEmit = now;
        return true;
    }

    /// <summary>某个保存目录对应的 RE 临时目录。</summary>
    public static string TempDirOf(string workDir) => Path.Combine(workDir, TempDirName);

    /// <param name="status">
    /// 兼容保留：状态回写现在由 MainForm 自己按任务 id 反查行号完成（行号会随删除/排序漂移，
    /// 引擎只持有 id，没资格直接写表格），因此这里不再使用。
    /// </param>
    public Engine(Action<string> log, Action<int, string> status, Action<int, double> progress, Func<bool> isRunning)
        : this(log, status, progress, null, isRunning, null, null) { }

    /// <summary>带速率回写的构造重载（测试与截图工具走上面的 4 参版本即可）。</summary>
    /// <param name="speed">速率回写（字节/秒；&lt;=0 表示当前测不出）。</param>
    /// <param name="preflight">
    /// 是否做清单预检。只有真实运行（MainForm）置 true；测试用默认 false，
    /// 否则每条假 URL 都会先撞一次 DNS 超时。
    /// </param>
    /// <param name="detail">详细输出回调（写文件用）；为 null 时丢弃。</param>
    public Engine(Action<string> log, Action<int, string> status, Action<int, double> progress,
                  Action<int, long>? speed, Func<bool> isRunning, bool? preflight = null,
                  Action<string>? detail = null)
    {
        _log = log;
        _detail = detail ?? (_ => { });
        _ = status;
        _progress = progress;
        _speed = speed;
        _isRunning = isRunning;
        _preflight = preflight ?? ManifestPreflight;
    }

    /// <summary>
    /// 决策级日志：同时进界面日志与详细日志文件。
    /// 只有「选哪个引擎 / 参数怎么取舍 / 为什么回退」这类事后要复盘的信息才走这里。
    /// 详细日志是用户唯一会发出来的东西，缺了决策依据就只能靠猜 ——
    /// 「RE 全片 403」那次排查就卡在「看不出预检结论与回退判定」上。
    /// </summary>
    void Decision(string msg)
    {
        _log(msg);
        _detail("[决策] " + msg);
    }

    /// <summary>
    /// 解析直播录制进度（"00:00:10/01:00:00 (Recording) 16%"）。纯函数，便于单测。
    /// </summary>
    internal static bool TryParseLiveProgress(string line, out double pct)
    {
        pct = 0;
        var m = ReLiveProgress.Match(line ?? "");
        return m.Success &&
               double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out pct) &&
               pct is >= 0 and <= 100;
    }

    /// <summary>
    /// 把引擎输出里的速率记号换成字节/秒，识别不了返回 -1。
    /// 支持 "646.63KBps" / "1.20MBps" / "0.00Bps"，也接受整行进度文本（正则自己找第一个速率字段）。
    /// </summary>
    internal static long ParseSpeedToken(string text)
    {
        var m = ReSpeed.Match(text);
        if (!m.Success) return -1;
        if (!double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
            return -1;
        var unit = m.Groups[2].Value;
        var mul = unit switch
        {
            "K" => 1024d,
            "M" => 1024d * 1024,
            "G" => 1024d * 1024 * 1024,
            "T" => 1024d * 1024 * 1024 * 1024,
            _ => 1d,
        };
        var bps = v * mul;
        if (bps <= 0 || bps >= long.MaxValue || double.IsNaN(bps) || double.IsInfinity(bps)) return -1;
        return (long)Math.Round(bps);
    }

    public void TerminateAll()
    {
        // BUG-10：有界重试，避免 Kill 抛异常/进程树尚未退出时留下孤儿进程；最多 3 次 × 50ms。
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var anyAlive = false;
            foreach (var p in _procs.Keys)
            {
                try
                {
                    if (!p.HasExited) { p.Kill(entireProcessTree: true); anyAlive = true; }
                }
                catch { }
            }
            if (!anyAlive) break;
            Thread.Sleep(50);
        }
    }

    /// <summary>
    /// 只中止指定任务（任务 id）的下载进程。「下载中删除某一个任务」时用：
    /// 不能整批停掉，用户还要继续下其它任务。返回是否真的杀掉了进程。
    /// </summary>
    public bool TerminateTask(int taskId)
    {
        var killed = false;
        foreach (var kv in _procs)
        {
            if (kv.Value != taskId) continue;
            try
            {
                if (!kv.Key.HasExited) { kv.Key.Kill(entireProcessTree: true); killed = true; }
            }
            catch { }
        }
        return killed;
    }

    // ============================================================
    // 入口
    // ============================================================
    public async Task<bool> RunAsync(string url, string saveName, Opt o,
                                    IReadOnlyList<string> headers, int taskId, DateTime startedAt)
    {
        // RE / yt-dlp 的 -H 是全局头，会原样带到清单、KEY 和分片三个域名上。
        // 实测同一 KEY：带播放页的跨域 Origin 403，去掉 200（25 分钟后仍 200，说明 auth_key
        // 的时间段不是有效期）。这里只在 Origin 与媒体域名不同域时移除，同域保留。
        headers = ScopeMediaHeaders(url, headers, _log);

        // 短时播放凭证：这类站点的清单地址要靠播放接口下发的 Cookie（实测 15 分钟有效）。
        // 插件推送用的是「抓取那一刻」的 Cookie，用户抓完剧隔十几分钟才点下载时必然过期 ——
        // 表现就是每集都 403、而浏览器里刚刚还能播。所以真正请求清单之前，先用任务行里
        // 已有的长期 Cookie 换一张新凭证；换不到就按原样继续，不影响别的站点。
        if (PlaybackRefresh.EndpointFor(url) is not null)
        {
            var refreshed = await PlaybackRefresh.TryAsync(url, headers, _log, _detail);
            if (refreshed is not null) headers = refreshed;
        }

        _probe = await ProbeManifestAsync(url, headers, o);
        if (o.UseYtDlp && !o.OnlyParseM3u8)
            return await YtDlpAsync(url, saveName, o, headers, taskId, startedAt);

        // 同一站点确认过「RE 被 CDN 按指纹拒绝、yt-dlp 能过」之后，本批后续集数直接走 yt-dlp。
        // 否则整部剧每集都要先白跑一遍 RE（失败前要重试 3 次，5~10 秒），30 集就是好几分钟纯浪费。
        var host = HostOf(url);
        if (host.Length > 0 && !o.OnlyParseM3u8 && IsReRejected(host))
        {
            Decision($"本批次已确认 {host} 的 CDN 拒绝 RE（TLS 指纹），直接走 yt-dlp。");
            if (await YtDlpAsync(url, saveName, o with { UseYtDlp = true }, headers, taskId, startedAt,
                                 allowReFallback: false))
                return true;
            // 捷径没成（yt-dlp 临时抽风 / 被删）：忘掉这个站点的记忆，往下老老实实再试 RE
            ForgetReRejected(host);
            if (!_isRunning()) return false;
        }

        // 先记下这一轮到底有没有下发 --append-url-params：后面判断「要不要去掉它重试」全靠它，
        // 否则等到失败时 _probe / 记忆都可能已经变了，重试会退化成「一模一样再跑一遍」。
        var usedAppendParams = ShouldAppendUrlParams(o, url);

        var (ok, reTail) = await ReAsyncCore(url, saveName, o, headers, taskId, startedAt);
        if (ok) return true;
        if (!_isRunning()) return false;

        // 403 的第一嫌疑人其实是参数，而不是反爬：
        // 清单里若写着相对路径分片（seg000.ts 这种），加 --append-url-params 后 RE 会把清单自己的
        // query 贴上去，变成 seg000.ts?auth_key=<清单的签名>。而按路径逐条签名的 CDN 只认
        // 「这条路径」的签名 —— 拿别人的签名来反而必拒（缺参数时它还会退回去看 Referer）。
        // 这一步比切 yt-dlp 便宜得多（重跑一遍清单 + KEY，几秒钟），先给它一次机会。
        if (usedAppendParams && ShouldFallbackToYtDlp(reTail, o))
        {
            Decision("RE 报 403 / 取不到 KEY：先当「--append-url-params 把清单签名贴到了分片与 KEY 上」处理 → 去掉该参数重试一次");
            var cleaned = Outputs.CleanupTaskTemps(o.WorkDir, saveName);
            if (cleaned > 0) _detail($"   🧹 重试前清理 {cleaned} 个上次留下的临时文件");
            var (okNoAppend, tailNoAppend) = await ReAsyncCore(
                url, saveName, o with { AppendUrlParams = false }, headers, taskId, startedAt);
            if (okNoAppend)
            {
                if (host.Length > 0) { lock (_noAppendHosts) _noAppendHosts.Add(host); }
                Decision($"✅ 去掉 --append-url-params 后 RE 正常下载 → 记下 {host}，本批后续集数不再追加");
                return true;
            }
            if (!_isRunning()) return false;
            reTail = tailNoAppend;
        }

        // RE 走的是 .NET 的 HttpClient（SChannel TLS 指纹 + 原始 UA），部分 CDN 会按 TLS/HTTP2
        // 指纹判「不是浏览器」直接回 403 —— KEY 与分片全灭，但清单本身是 200，
        // 日志表现就是「获取KEY失败 → 无法识别的加密方式 → Download first segment failed」。
        // 这类失败 RE 自己无解（它没有 impersonate 能力），只有 yt-dlp 的 curl_cffi 能过。
        // 所以这里做一次跨引擎兜底；反过来 yt-dlp 失败时已有一条「改用 RE」的兜底，
        // 两边都只在「确实像反爬/拒绝」时才动，不做无条件重跑。
        if (!ShouldFallbackToYtDlp(reTail, o)) return false;
        if (await EnsureYtDlpAsync(quiet: false) is null)
        {
            Decision("ℹ RE 被 CDN 拒绝，但本机没有 yt-dlp，无法自动切换引擎");
            return false;
        }

        Decision("⚠ RE 被 CDN 拒绝（KEY / 分片 403，RE 无法伪装 TLS 指纹）→ 自动改用 yt-dlp 重试");
        // RE 的半成品留在临时目录里会污染 yt-dlp 的输出目录/成品识别，先清掉本任务的残留
        var cleanedYt = Outputs.CleanupTaskTemps(o.WorkDir, saveName);
        if (cleanedYt > 0) _detail($"   🧹 已清理 {cleanedYt} 个 RE 留下的临时文件");
        // allowReFallback:false —— 否则 yt-dlp 失败又会兜底回 RE，两个引擎来回跑死循环
        if (await YtDlpAsync(url, saveName, o with { UseYtDlp = true }, headers, taskId, startedAt,
                             allowReFallback: false))
        {
            // 只记站点：换一部剧（换站）后仍然先给 RE 机会，不能一次失败就永久降级
            RememberReRejected(host);
            return true;
        }

        Decision("❌ RE 与 yt-dlp 两个引擎都没能下载成功，请按上面的建议核对任务行里的 Referer / Cookie / UA");
        return false;
    }

    /// <summary>该站点是否已被本批次确认「RE 会被 CDN 按指纹拒绝」。线程安全。</summary>
    bool IsReRejected(string host)
    {
        if (host.Length == 0) return false;
        lock (_rejectGate) return _reRejectedHosts.Contains(host);
    }

    void RememberReRejected(string host)
    {
        if (host.Length == 0) return;
        lock (_rejectGate) _reRejectedHosts.Add(host);
    }

    /// <summary>只忘掉这一个站点（别的站的结论不能因为这一条任务失败而被一起清掉）。</summary>
    void ForgetReRejected(string host)
    {
        if (host.Length == 0) return;
        lock (_rejectGate) _reRejectedHosts.Remove(host);
    }

    /// <summary>URL 的 host（解析不了返回空串）。</summary>
    static string HostOf(string url)
    {
        try { return new Uri(url, UriKind.Absolute).Host; } catch { return ""; }
    }

    /// <summary>
    /// 这一轮该不该给 RE 下发 <c>--append-url-params</c>。
    /// </summary>
    /// <remarks>
    /// 三种「不该」：
    /// <list type="number">
    /// <item>清单里的分片 / KEY 已经自带签名 —— 再追加一遍就是 <c>?auth_key=A&amp;auth_key=B</c>；</item>
    /// <item>本批次已经实测过该站追加就会 403（见 <see cref="_noAppendHosts"/>）；</item>
    /// <item>预检根本没取到清单（或只取到主清单、看不到分片写法）—— 按 RE 的默认行为（不追加）走。
    ///       理由是两种猜错代价不对等：漏追加只是可能 403（还会退回看 Referer，且失败后能自动改策略），
    ///       错追加则是把「别的路径的签名」贴到分片上，CDN 必拒，且看起来像反爬，会把排查带偏。</item>
    /// </list>
    /// 注意这是纯决策函数：<see cref="BuildReCmd"/> 与 <see cref="RunAsync"/> 都调它，
    /// 只有两处结论一致，失败后「去掉参数重试」才不会是白跑一遍。
    /// </remarks>
    internal bool ShouldAppendUrlParams(Opt o, string url)
    {
        if (!o.AppendUrlParams) return false;
        if (_probe?.UriSigned == true) return false;
        if (_probe is null) return false;
        // 只看到过主清单 = 不知道分片怎么写的，按「不知道」处理（理由同上：错追加必 403）
        if (!_probe.UriPolicyKnown) return false;
        var host = HostOf(url);
        if (host.Length == 0) return true;
        lock (_noAppendHosts) return !_noAppendHosts.Contains(host);
    }

    /// <summary>跳过 <c>--append-url-params</c> 的人话原因（写日志用）。</summary>
    string AppendSkipReason(Opt o, string url)
    {
        if (!o.AppendUrlParams) return "未勾选「URL 参数附加到分片/KEY」";
        if (_probe?.UriSigned == true)
            return "清单里的分片 / KEY 已自带签名参数，重复追加会被判签名不符";
        if (_probe is null)
            return "清单预检没取到内容，先按 RE 默认（不追加）试，失败会自动改策略";
        if (!_probe.UriPolicyKnown)
            return "预检只取到主清单、没拿到分片写法，先按 RE 默认（不追加）试，失败会自动改策略";
        var host = HostOf(url);
        return host.Length > 0
            ? $"本批次已实测 {host} 追加清单参数就会被判签名不符"
            : "本批次已实测该站追加清单参数就会被判签名不符";
    }

    /// <summary>
    /// 新批次开始时清掉「某站已拒绝 RE」的记忆。
    /// 这个记忆只用于同批次内少白跑几遍 RE，不该跨批次变成永久降级。
    /// </summary>
    public void ResetEnginePreference()
    {
        lock (_rejectGate) _reRejectedHosts.Clear();
        lock (_noAppendHosts) _noAppendHosts.Clear();
    }

    /// <summary>
    /// 起引擎前的清单预检。失败只提示、不阻断 —— yt-dlp 的 curl_cffi 指纹有时能过 .NET 过不去的 TLS。
    /// </summary>
    async Task<M3U8ProbeResult?> ProbeManifestAsync(string url, IReadOnlyList<string> headers, Opt o)
    {
        if (!_preflight) return null;
        try
        {
            var probe = await M3U8Probe.FetchAsync(url, headers);
            if (probe is null) return null;

            if (probe.Ok)
            {
                // 结论要同时进详细日志：这份预检结论是后面「追加不追加参数 / 要不要切引擎」的唯一依据，
                // 只写在界面日志里，用户导出的详细日志就只剩「RE 403」这一句，没法复盘。
                if (probe.IsLive)
                    Decision($"ℹ 清单预检：直播流（已见 {probe.Segments} 个分片，无结束标记）。将按直播实时合并录制，需要手动停止才会收尾。");
                else if (probe.Variants > 0)
                    Decision($"ℹ 清单预检：点播 HLS，{probe.Variants} 路码率可选（引擎自动选最高）；" +
                             $"分片签名策略：{PolicyText(probe)}。");
                else
                    Decision($"ℹ 清单预检：点播 HLS，{probe.Segments} 个分片，清单已收尾；" +
                             $"分片签名策略：{PolicyText(probe)}。");
            }
            else if (probe.Status == 0)
            {
                var why = M3U8Probe.Explain(probe);
                Decision(why is null
                    ? $"⚠ 清单预检失败（网络层）：{probe.Error}。仍会交给引擎尝试。"
                    : $"⚠ 清单预检：{why}");
            }
            else
            {
                var why = M3U8Probe.Explain(probe);
                Decision(why is null
                    ? $"⚠ 清单预检未通过（HTTP {probe.Status}），仍会交给引擎尝试。"
                    : $"⚠ 清单预检：{why}");
            }
            return probe;
        }
        catch (Exception e)
        {
            Decision($"ℹ 清单预检异常（忽略，交给引擎）：{e.Message}");
            return null;
        }
    }

    /// <summary>把预检的签名结论翻成一句人话（写日志用）。</summary>
    static string PolicyText(M3U8ProbeResult probe) => probe switch
    {
        { UriPolicyKnown: false } => "不知道（没取到子清单，按不追加保守处理）",
        { UriSigned: true } => "分片/KEY 自带签名（不再追加清单参数）",
        _ => "分片是裸相对路径（可由清单参数补签名）",
    };

    // ============================================================
    // yt-dlp
    // ============================================================
    // ============================================================
    // yt-dlp 探测：异步 + single-flight
    // ============================================================
    // 旧实现在 _cmdLock 里同步跑「4 个候选 × 15 秒」的 --version，而构造期预热又会长期持有
    // 同一把锁：UI 线程只要问一次 YtDlpAvailable() 就会被按在那里等，最坏一分钟窗口假死。
    // 现在把候选枚举 + 进程等待全部改成异步（不持任何锁等进程），并发调用共享同一次探测；
    // 只有负缓存到期才重新探测（用户装好 yt-dlp 后不必重启程序）。

    /// <summary>缓存里是否已有可用结论。false = 从未探测过，或「找不到」的负缓存已过期。</summary>
    bool TryYtDlpCache(out string[]? cmd)
    {
        lock (_ytDlpLock)
        {
            cmd = _ytDlpCmd;
            if (_ytDlpCmd is null) return false;
            if (_ytDlpCmd.Length > 0) return true;
            return Environment.TickCount64 - _ytDlpProbedAt < YtDlpNegativeCacheMs;
        }
    }

    /// <summary>
    /// 拿 yt-dlp 命令（异步）。绝不阻塞调用线程，也绝不持锁等进程 —— UI 线程可以直接 await。
    /// </summary>
    async Task<string[]?> EnsureYtDlpAsync(bool quiet)
    {
        Task<string[]?> task;
        lock (_ytDlpLock)
        {
            if (_ytDlpCmd is not null &&
                (_ytDlpCmd.Length > 0 || Environment.TickCount64 - _ytDlpProbedAt < YtDlpNegativeCacheMs))
                return _ytDlpCmd.Length > 0 ? _ytDlpCmd : null;

            if (_ytDlpProbeTask is null)
            {
                _ytDlpAnnounced = false;
                // Task.Run 兜底：候选为空时探测会同步跑完，不能让它持锁执行（也不该让锁内干枚举目录这种慢活）
                _ytDlpProbeTask = Task.Run(ProbeYtDlpAsync);
            }
            task = _ytDlpProbeTask!;
        }

        var found = await task;
        if (!quiet) AnnounceYtDlp(found);
        return found;
    }

    /// <summary>同步入口：只服务后台线程 / 测试（UI 线程请走 <see cref="YtDlpAvailableAsync"/>）。</summary>
    string[]? FindYtDlp(bool quiet = false)
    {
        if (TryYtDlpCache(out var cached))
        {
            if (!quiet) AnnounceYtDlp(cached);
            return cached;
        }
        // 包一层 Task.Run：即使误在 UI 线程调用，探测也跑在线程池上，不会因为同步上下文互相等死
        return Task.Run(() => EnsureYtDlpAsync(quiet)).GetAwaiter().GetResult();
    }

    /// <summary>yt-dlp 是否可用（同步版本，保留给后台线程与测试）。</summary>
    public bool YtDlpAvailable() => FindYtDlp() is not null;

    /// <summary>yt-dlp 是否可用（异步版本，UI 线程用这个：不阻塞消息泵）。</summary>
    public async Task<bool> YtDlpAvailableAsync() => await EnsureYtDlpAsync(quiet: false) is not null;

    /// <summary>
    /// 构造期后台静默预热：只填充缓存，不写日志、不阻塞 UI。
    /// StartBatch 会 await 同一次探测（single-flight），所以不会重复起进程。
    /// </summary>
    public void PrewarmYtDlp() => _ = Task.Run(async () =>
    {
        try { await EnsureYtDlpAsync(quiet: true); } catch { }
    });

    async Task<string[]?> ProbeYtDlpAsync()
    {
        string[]? found = null;
        try
        {
            foreach (var c in YtDlpCandidates())
                if (await ProbeOkAsync(c)) { found = c; break; }
        }
        catch { found = null; }

        lock (_ytDlpLock)
        {
            _ytDlpCmd = found ?? [];
            _ytDlpProbedAt = Environment.TickCount64;
            _ytDlpProbeTask = null;
        }
        return found;
    }

    List<string[]> YtDlpCandidates()
    {
        var list = new List<string[]>();
        void AddExe(string? exe)
        {
            if (exe is null) return;
            if (!list.Any(x => x.Length == 1 && string.Equals(x[0], exe, StringComparison.OrdinalIgnoreCase)))
                list.Add([exe]);
        }

        // PathProbe 自带 .exe 补全，不必再分别试 "yt-dlp.exe" / "yt-dlp"
        AddExe(FindOnPath("yt-dlp"));

        // 发布包把引擎放在 exe 同级（含 tools\ / bin\）：只查 PATH 会让随包分发形同虚设
        foreach (var dir in new[] { AppContext.BaseDirectory,
                                    Path.Combine(AppContext.BaseDirectory, "tools"),
                                    Path.Combine(AppContext.BaseDirectory, "bin") })
        {
            try
            {
                var cand = Path.Combine(dir, "yt-dlp.exe");
                if (File.Exists(cand)) AddExe(cand);
            }
            catch { }
        }

        var appdata = Environment.GetEnvironmentVariable("APPDATA");
        if (!string.IsNullOrEmpty(appdata))
        {
            try
            {
                var pyRoot = Path.Combine(appdata, "Python");
                if (Directory.Exists(pyRoot))
                    foreach (var d in Directory.GetDirectories(pyRoot))
                    {
                        var cand = Path.Combine(d, "Scripts", "yt-dlp.exe");
                        if (File.Exists(cand)) AddExe(cand);
                    }
            }
            catch { }
        }

        var py = FindOnPath("py.exe");
        if (py is not null) list.Add([py, "-m", "yt_dlp"]);
        var python = FindOnPath("python.exe");
        if (python is not null) list.Add([python, "-m", "yt_dlp"]);
        return list;
    }

    async Task<bool> ProbeOkAsync(string[] cmd)
    {
        try
        {
            var (ok, exitCode) = await RunProbeAsync([.. cmd, "--version"], 5000);
            return ok && exitCode == 0;
        }
        catch { return false; }
    }

    /// <summary>
    /// 异步跑短命探测命令（--version / --help）。超时必须 Kill：
    /// 探测进程虽不入追踪表，泄漏出去同样会长期占着管道与句柄。
    /// </summary>
    async Task<(bool Ok, int ExitCode)> RunProbeAsync(string[] cmd, int timeoutMs)
    {
        Process? p = null;
        try
        {
            p = StartProc(cmd, Gbk, track: false); // 探测进程不纳入追踪
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            var exitTask = p.WaitForExitAsync();

            if (await Task.WhenAny(exitTask, Task.Delay(timeoutMs)) != exitTask)
            {
                try { p.Kill(entireProcessTree: true); } catch { }
                await Task.WhenAny(exitTask, Task.Delay(1000));
            }
            // 管道收尾也限时：进程被杀后读端若还在等 EOF，不能让探测一直悬着
            await Task.WhenAny(Task.WhenAll(outTask, errTask), Task.Delay(1000));

            var exited = p.HasExited;
            return (exited, exited ? p.ExitCode : -1);
        }
        finally
        {
            if (p is not null) { _procs.TryRemove(p, out _); p.Dispose(); }
        }
    }

    /// <summary>跑短命探测命令并带回 stdout / stderr（用于 --list-impersonate-targets）。</summary>
    async Task<(bool Ok, int ExitCode, string Out, string Err)> RunCaptureAsync(string[] cmd, int timeoutMs)
    {
        Process? p = null;
        try
        {
            p = StartProc(cmd, Gbk, track: false);
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            var exitTask = p.WaitForExitAsync();

            if (await Task.WhenAny(exitTask, Task.Delay(timeoutMs)) != exitTask)
            {
                try { p.Kill(entireProcessTree: true); } catch { }
                await Task.WhenAny(exitTask, Task.Delay(1000));
            }
            await Task.WhenAny(Task.WhenAll(outTask, errTask), Task.Delay(1000));

            var exited = p.HasExited;
            var stdout = outTask.IsCompletedSuccessfully ? outTask.Result : "";
            var stderr = errTask.IsCompletedSuccessfully ? errTask.Result : "";
            return (exited, exited ? p.ExitCode : -1, stdout, stderr);
        }
        catch
        {
            return (false, -1, "", "");
        }
        finally
        {
            if (p is not null) { _procs.TryRemove(p, out _); p.Dispose(); }
        }
    }

    /// <summary>
    /// 枚举 yt-dlp 实际可用的 impersonate 目标（一次探测，按命令缓存）。
    /// 返回 null = 没探测出结论（老版本 / 超时），空表 = 明确没有可用目标（缺 curl_cffi）。
    /// </summary>
    async Task<List<ImpersonateTarget>?> ImpersonateTargetsAsync(string[] baseCmd)
    {
        var key = string.Join(' ', baseCmd);
        lock (ImpLock)
        {
            var sameExe = _impProbed && string.Equals(_impKey, key, StringComparison.Ordinal);
            // 空结果是「本机缺 curl_cffi」的结论，用户往往装完就重试 —— 只信 5 分钟
            var staleEmpty = _impTargets is { Count: 0 } &&
                             Environment.TickCount64 - _impProbedAt > ImpNegativeCacheMs;
            if (sameExe && !staleEmpty) return _impTargets;
        }

        var (ok, exit, stdout, stderr) = await RunCaptureAsync(
            [.. baseCmd, "--list-impersonate-targets"], 15000);

        List<ImpersonateTarget>? targets;
        var saidNoTarget = stdout.Contains("No impersonate target", StringComparison.OrdinalIgnoreCase)
                           || stderr.Contains("No impersonate target", StringComparison.OrdinalIgnoreCase);
        var saidUnsupported = stdout.Contains("no such option", StringComparison.OrdinalIgnoreCase)
                              || stderr.Contains("no such option", StringComparison.OrdinalIgnoreCase)
                              || stdout.Contains("unrecognized", StringComparison.OrdinalIgnoreCase)
                              || stderr.Contains("unrecognized", StringComparison.OrdinalIgnoreCase);
        if (saidNoTarget || saidUnsupported)
            targets = [];
        else
        {
            var parsed = Fingerprint.ParseTargets(stdout);
            targets = parsed.Count > 0 ? parsed : null;
        }

        lock (ImpLock)
        {
            _impKey = key;
            _impTargets = targets;
            _impProbed = true;
            _impProbedAt = Environment.TickCount64;
        }

        if (targets is { Count: 0 } && !_impAnnounced)
        {
            _impAnnounced = true;
            _detail("指纹：本机 yt-dlp 没有可用目标（缺少 curl_cffi），本次不带 --impersonate。" +
                    "需要时执行 pip install \"yt-dlp[curl-cffi]\" 或换官方 yt-dlp.exe。");
        }
        else if (targets is { Count: > 0 } && !_impAnnounced)
        {
            _impAnnounced = true;
            _detail($"指纹：可用目标 {targets.Count} 个（{string.Join('、', targets.Take(6).Select(t => t.Spec))}）");
        }
        _ = ok; _ = exit;
        return targets;
    }

    /// <summary>「使用 yt-dlp / 未找到」只在同一次探测后播报一次，避免批量任务刷屏。</summary>
    void AnnounceYtDlp(string[]? found)
    {
        lock (_ytDlpLock)
        {
            if (_ytDlpAnnounced) return;
            _ytDlpAnnounced = true;
        }
        if (found is not null && found.Length > 0)
            _log($"✅ 使用 yt-dlp：{string.Join(' ', found)}");
        else
            _log("⚠ 未找到 yt-dlp。请执行 pip install \"yt-dlp[curl-cffi]\"，或把 yt-dlp.exe 放进程序目录 / tools / PATH。");
    }

    /// <summary>
    /// 跑一个短命探测命令（--version / --help）并收集输出。
    /// 超时必须 Kill：探测进程虽不入追踪表，泄漏出去同样会长期占着管道与句柄，
    /// 表现就是"点开始下载后卡住"——WaitForExit 超时返回 false 但进程还在跑，
    /// 随后的 ReadToEnd 会一直等到它自己退出。
    /// </summary>
    bool RunProbe(IReadOnlyList<string> cmd, int timeoutMs, out string output, out int exitCode)
    {
        output = "";
        exitCode = -1;
        Process? p = null;
        try
        {
            p = StartProc(cmd, Gbk, track: false); // 探测进程不纳入追踪
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(entireProcessTree: true); } catch { }
                p.WaitForExit(1000);
            }
            outTask.Wait(1000);
            errTask.Wait(1000);
            output = (outTask.IsCompletedSuccessfully ? outTask.Result : "") + "\n" +
                     (errTask.IsCompletedSuccessfully ? errTask.Result : "");
            exitCode = p.HasExited ? p.ExitCode : -1;
            return p.HasExited;
        }
        finally
        {
            if (p is not null) { _procs.TryRemove(p, out _); p.Dispose(); }
        }
    }

    List<string>? BuildYtDlpCmd(string url, string saveName, Opt o, IReadOnlyList<string> headers,
                                string? impersonateTarget)
    {
        var baseCmd = FindYtDlp();
        if (baseCmd is null) return null;

        // 任务名里的 % 在 yt-dlp 输出模板里是占位符，必须转义
        var safeName = saveName.Replace("%", "%%");
        var outTemplate = Path.Combine(o.WorkDir, $"{safeName}.%(ext)s");

        var cmd = new List<string>(baseCmd) { url };
        if (!string.IsNullOrEmpty(impersonateTarget))
        {
            // chrome-133:windows-10 这种写法来自 --list-impersonate-targets 的真实输出，
            // 不再写死 chrome：UA 是 Firefox / Safari / Android 时指纹与 UA 对得上，才不像机器人。
            cmd.Add("--impersonate");
            cmd.Add(impersonateTarget);
            cmd.Add("--extractor-args");
            cmd.Add("generic:impersonate");
        }
        cmd.AddRange(["-o", outTemplate, "--merge-output-format", "mp4",
                      "--no-playlist", "--newline", "--progress"]);
        cmd.Add("--progress-template");
        cmd.Add("download:PROGRESS|%(progress._percent)s|%(progress.downloaded_bytes)s|%(progress.total_bytes)s|%(progress.speed)s");
        cmd.Add("--no-warnings");

        // 分片并发数是 yt-dlp 侧最大的速度杠杆：默认 1 意味着 HLS/DASH 逐个分片串行下载，
        // 跑满带宽基本不可能。之前它被绑在「并发下载音视频」开关上，开关一关就退化成 1 ——
        // 但那个开关对 RE 的含义是"音视频多轨并行"（-mt），与分片并发是两件事，
        // 复用同一个开关会让「只想单轨下载」的用户连带丢掉分片并行。现在解耦，默认按线程数并发。
        if (o.YtDlpConcurrentFragments)
        {
            cmd.Add("--concurrent-fragments");
            cmd.Add(Math.Max(1, o.MaxThreads).ToString());
        }
        cmd.Add("--retries");
        cmd.Add(o.RetryCount.ToString());
        cmd.Add("--fragment-retries");
        cmd.Add(o.RetryCount.ToString());
        cmd.Add("--socket-timeout");
        cmd.Add(o.Timeout.ToString());
        // 直链（非 HLS/DASH 分片）默认是单连接下载，限速型 CDN 上单连接往往只有几百 KB/s。
        // 开分块后 yt-dlp 用 Range 请求多连接拉同一文件；服务器不支持 Range 时它会自动退回
        // 单连接，不会因此失败。
        if (o.YtDlpChunked)
        {
            cmd.Add("--http-chunk-size");
            cmd.Add("10M");
        }
        if (o.LimitSpeed > 0)
        {
            cmd.Add("--limit-rate");
            cmd.Add($"{o.LimitSpeed}K");
        }

        // Cookie 的唯一来源是任务行：把它写成 Netscape cookiejar 交给 yt-dlp，
        // 让 KEY / 分片所在 CDN 也能带上（--add-header 只对播放列表域名生效）。
        var cookieHeader = headers.FirstOrDefault(IsCookieHeader);
        string? jar = null;
        if (cookieHeader is not null)
        {
            var value = cookieHeader[(cookieHeader.IndexOf(':') + 1)..].Trim();
            jar = CookieJar.Write(url, value);
        }
        if (jar is not null)
        {
            cmd.Add("--cookies");
            cmd.Add(jar);
        }

        // 指纹模拟时 UA 必须与模拟身份一致：TLS 是 Chrome-136、UA 写 Chrome-120 就是破绽。
        // 只替换「能识别成浏览器」的 UA；自定义 UA（如某些客户端）原样保留，避免反而被站点拒绝。
        //
        // 参数名说明（对着 yt-dlp README / options.py 核过）：官方选项是 `--add-headers`，
        // `--add-header` 是它的唯一前缀（optparse 允许无歧义缩写），老版本 yt-dlp 干脆只有
        // `--add-header` —— 写单数两边都能用，所以这里保持单数，别"纠正"成复数。
        var uaWritten = false;
        var synthUa = impersonateTarget is null ? null : Fingerprint.BuildUserAgent(impersonateTarget);
        foreach (var h in headers)
            if (h.Contains(':'))
            {
                // Cookie 已经进了 cookiejar，就不要再以 header 形式传：否则会出现重复 Cookie 头
                if (jar is not null && IsCookieHeader(h)) continue;
                if (impersonateTarget is not null)
                {
                    // 开了指纹模拟时 Client Hints 由 curl_cffi 按目标身份生成；
                    // 用户自带的 sec-ch-ua / sec-fetch-* 版本号往往和模拟目标不一致，反而是破绽。
                    if (Fingerprint.IsClientHintHeader(h)) continue;
                    if (IsUserAgentHeader(h))
                    {
                        uaWritten = true;
                        var original = Fingerprint.ParseUa(h[(h.IndexOf(':') + 1)..].Trim());
                        cmd.Add("--add-header");
                        cmd.Add(synthUa is not null && original is not null ? "User-Agent: " + synthUa : h);
                        continue;
                    }
                }
                cmd.Add("--add-header");
                cmd.Add(h);
            }
        if (impersonateTarget is not null && !uaWritten && synthUa is not null)
        {
            cmd.Add("--add-header");
            cmd.Add("User-Agent: " + synthUa);
        }
        // 代理交由用户在本机解决（Clash 系统代理 / 旁路由），程序不读系统代理、不传 --proxy：
        // yt-dlp 自身只认 http_proxy/https_proxy 环境变量，不干预即是它的默认行为。
        if (o.NoMerge) cmd.Add("--keep-video");

        // 缓存目录改到程序私有位置：yt-dlp 默认缓存（%LOCALAPPDATA%\yt-dlp）是全局共享的，
        // 原实现每次下载都无条件带 --rm-cache-dir 把它整个删掉 —— 程序目录外的隐藏副作用，
        // 还会连带清掉别的工具/任务复用的缓存。现在默认保留，只有显式勾选才清空本程序的缓存。
        var cacheDir = AppPaths.YtDlpCacheDir;
        try { Directory.CreateDirectory(cacheDir); } catch { }
        cmd.AddRange(["--cache-dir", cacheDir]);
        if (o.YtDlpClearCache) cmd.Add("--rm-cache-dir");

        // 随包的 ffmpeg 不在 PATH 上：yt-dlp 只认 PATH 与 --ffmpeg-location，
        // 不显式指过去，合并音视频轨 / 转封装会直接失败（"You have requested merging..."）。
        var ffmpeg = BundledTools.FindFfmpeg();
        if (ffmpeg is not null)
            cmd.AddRange(["--ffmpeg-location", Path.GetDirectoryName(ffmpeg)!]);

        return cmd;
    }

    /// <summary>失败原因看起来是 impersonate / 参数不被支持时，值得降级重试。</summary>
    static bool ImpersonateRetryWorthy(string text)
    {
        var low = (text ?? "").ToLowerInvariant();
        return new[] { "impersonate", "curl_cffi", "curl-cffi", "unrecognized arguments", "no such option", "not a valid" }
               .Any(low.Contains);
    }

    /// <summary>请求头名是否为 Cookie（大小写不敏感）。</summary>
    static bool IsCookieHeader(string header)
    {
        var i = header.IndexOf(':');
        if (i <= 0) return false;
        return header[..i].Trim().Equals("cookie", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>请求头名是否为 User-Agent。</summary>
    static bool IsUserAgentHeader(string header)
    {
        var i = header.IndexOf(':');
        if (i <= 0) return false;
        return header[..i].Trim().Equals("user-agent", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 从 yt-dlp 的错误文本里取出真正的 HTTP 状态码；文本里没有则返回 null。
    /// </summary>
    /// <remarks>
    /// 只认 "HTTP Error 403" / "HTTPError 403" / "403 Forbidden" 这类带上下文的写法，
    /// 不认 URL、路径、任务名里的裸数字。
    /// 403 / 401 优先返回：它们才是 Cookie / 权限类的硬证据。
    /// </remarks>
    public static int? FindHttpStatus(string? errorText)
    {
        if (string.IsNullOrEmpty(errorText)) return null;

        var codes = new List<int>();
        foreach (Match m in ReHttpStatus.Matches(errorText))
            if (int.TryParse(m.Groups[1].Value, out var c)) codes.Add(c);
        foreach (Match m in ReBareStatus.Matches(errorText))
            if (int.TryParse(m.Groups[1].Value, out var c)) codes.Add(c);

        if (codes.Count == 0) return null;
        foreach (var c in codes)
            if (c is 401 or 403) return c;
        return codes[0];
    }

    /// <summary>
    /// 是否是 AES-128-CBC 解密失败。
    /// </summary>
    /// <remarks>
    /// 必须匹配"解密"语境，不能用裸子串 Contains("cbc")：
    /// URL / 路径 / 任务名里经常出现 cbc（例如 abcbc12345），会被误判成解密失败。
    /// </remarks>
    static bool IsCbcDecryptFailure(string low)
    {
        // 最强特征：解密时发现数据长度不是 16 的倍数（服务端返回的是错误页）
        if (low.Contains("padded to 16 byte boundary")) return true;
        if (!low.Contains("cbc")) return false;
        return low.Contains("decrypt") || low.Contains("解密")
            || low.Contains("cbc mode") || low.Contains("aes-128-cbc") || low.Contains("aes128")
            || low.Contains("cipher");
    }

    /// <summary>
    /// 判断 yt-dlp 的失败是否属于「Cookie / 解密 / 403」类。
    /// 这类错误用 N_m3u8DL-RE 再试一次有意义：RE 自己实现 AES-128-CBC 解密，且请求头对所有域名生效。
    /// </summary>
    /// <remarks>
    /// 判定依据是"失败本身"（CBC 解密失败 / 真正的 HTTP 401·403），
    /// 不是"cookie 作用域提示"本身 —— 那条提示每次用请求头 Cookie 都会打印，
    /// 成功下载时照样打印，拿它当失败依据会让无关失败也被降级。
    /// 错误文本里若带有明确的其它状态码（如 404），一律不降级：
    /// 那是地址失效 / 资源不存在，RE 再跑一遍同样会失败。
    /// </remarks>
    /// <param name="errorText">yt-dlp 的错误行（ERROR / WARNING）。</param>
    /// <param name="cookieScopeWarn">
    /// yt-dlp 是否提示过「header Cookie 会被限定在下载域名」。该提示在每次用 header Cookie 时都会出现，
    /// 单独拿它当失败依据会对无关失败也降级，所以必须与真正的失败行一起判断。
    /// </param>
    public static bool IsCookieOrDecryptFailure(string? errorText, bool cookieScopeWarn = false)
    {
        var low = (errorText ?? "").ToLowerInvariant();
        if (low.Length == 0) return false;

        // 硬证据 1：AES-128-CBC 解密失败
        if (IsCbcDecryptFailure(low)) return true;

        // 硬证据 2：真正的 HTTP 状态码
        var status = FindHttpStatus(low);
        if (status is 401 or 403) return true;
        // 明确的其它状态码（404 / 500 …）与 Cookie / 解密无关，不降级
        if (status is not null) return false;

        // 没有状态码、但明说 Forbidden / Unauthorized
        if (low.Contains("forbidden") || low.Contains("unauthorized")) return true;

        // 软证据：yt-dlp 已提示 header Cookie 的作用域问题，且确实是页面拉取失败
        if (cookieScopeWarn &&
            (low.Contains("unable to download webpage")
             || low.Contains("failed to parse")))
            return true;

        return false;
    }

    /// <summary>
    /// 判断失败是否属于「播放地址时效签名过期」类：重新拉一次播放列表就能拿到新签名。
    /// </summary>
    /// <remarks>
    /// 实测证据：这类 HLS 的分片地址带 auth_key 时效签名，签名过期后分片返回
    /// "403 Forbidden: expired"（纯文本错误页，长度不是 16 的倍数），
    /// yt-dlp 对它做 AES-128-CBC 解密就会抛 "Data must be padded to 16 byte boundary in CBC mode"，
    /// 且不会重试该分片 —— 一个坏分片就让整个任务失败。
    /// </remarks>
    public static bool IsPlaylistSignatureExpired(string? errorText)
    {
        var low = (errorText ?? "").ToLowerInvariant();
        if (low.Length == 0) return false;

        // 硬证据：解密时报「不是 16 字节对齐」—— 说明服务端返回的是错误页，而不是加密分片本体
        if (IsCbcDecryptFailure(low)) return true;

        // 硬证据：403 + 过期（服务端明说票据已过期）
        var status = FindHttpStatus(low);
        if (low.Contains("expired") &&
            (status is 401 or 403 || (status is null && low.Contains("forbidden"))))
            return true;

        // 硬证据：明说签名 / auth_key 过期
        if (low.Contains("expired") &&
            (low.Contains("signature") || low.Contains("auth_key") || low.Contains("签名")))
            return true;

        // 其余的 "expired"（如证书过期）与播放地址签名无关，不应触发重拉播放列表
        return false;
    }

    /// <summary>
    /// 把 yt-dlp 的英文报错翻译成可执行的中文排查建议（只输出建议，不改写原有的失败结论行）。
    /// </summary>
    public static List<string> DiagnoseYtDlpError(string? errorText)
    {
        var tips = new List<string>();
        var low = (errorText ?? "").ToLowerInvariant();
        if (low.Length == 0) return tips;

        var status = FindHttpStatus(low);
        var isCbc = IsCbcDecryptFailure(low);
        var isCookieHint = low.Contains("consider loading cookies") || low.Contains("cookies as a header");
        // 只有真正的 HTTP 401 / 403（或没有状态码但明说 Forbidden）才算 403；
        // URL 里恰好含 "403" 的 404 不能被说成 403
        var is403 = status is 401 or 403 ||
                    (status is null && (low.Contains("forbidden") || low.Contains("unauthorized")));
        var is404 = status == 404;
        var isParse = low.Contains("unable to download webpage") || low.Contains("failed to parse");
        var isCookieLoad = low.Contains("failed to load cookies") || low.Contains("cookiefile")
            || low.Contains("unable to open cookie") || low.Contains("cookie file");
        // 签名过期：分片地址里的 auth_key 之类的时效签名到期后，分片返回 403 错误页。
        // 必须同时出现"过期"与 403/签名 之一，
        // 否则像"证书已过期"这种无关错误会被误判成播放地址签名过期。
        var isExpired = low.Contains("expired") &&
                        (status is 401 or 403 || low.Contains("signature") || low.Contains("auth_key")
                         || (status is null && low.Contains("forbidden")));

        if (isCbc)
        {
            tips.Add("结论：服务端返回的不是加密分片本体，而是错误页（典型是 403 Forbidden: expired），因此 AES-128-CBC 解密失败。");
            tips.Add("根因：这类 HLS 的分片地址带时效签名（auth_key），签名过期后分片返回 403 错误页；yt-dlp 遇到解密失败不会重试分片，一个坏分片就会让整个任务失败。");
            tips.Add("建议 1：重新获取播放地址再重试（每次请求播放地址都会签发新的签名）——本程序已自动重新获取播放列表重试，仍失败请重新复制播放地址。");
            tips.Add("建议 2：任务行第三段补上完整请求（形如 name#url#完整请求，至少带 Cookie / Referer / User-Agent），程序会自动转成带域名作用域的 cookiejar。");
            tips.Add("建议 3：改用 N_m3u8DL-RE 引擎（本程序会自动降级重试一次）。");
        }
        if (isCookieHint)
        {
            tips.Add("注意：yt-dlp 打印的「Please consider loading cookies from a file or browser instead.」只是它对请求头 Cookie 的通用弃用警告，与本次失败未必相关，不要据此判断原因。");
        }
        if (isCookieLoad)
        {
            tips.Add("Cookie 读取失败：任务行里的 Cookie 格式可能已损坏（应为 a=1; b=2 形式），重新粘贴一条任务即可。");
        }
        // 已经是 CBC 解密失败时，上面已给出准确结论（签名过期），
        // 这里不能再补"缺少登录态 Cookie" —— 那是自相矛盾的错误归因
        if (is403 && !isCbc)
        {
            if (isExpired)
            {
                tips.Add("服务器返回 403 且提示签名过期：这是播放地址的时效签名（auth_key）到期，重新获取播放地址即可恢复。");
                tips.Add("建议：重新获取播放地址再重试（本程序会自动重新获取播放列表并重试）；若站点同时需要登录态，在任务行里补 Cookie。");
            }
            else
            {
                tips.Add("服务器返回 403：通常是缺少登录态 Cookie，或 Referer / User-Agent 与浏览器不一致。");
                tips.Add("建议：把浏览器里该请求的 Cookie / Referer / User-Agent 一起贴进任务行第三段（完整请求）。");
            }
        }
        if (is404)
        {
            tips.Add("服务器返回 404：播放地址不存在或已失效（与 Cookie / 解密无关），请核对并重新复制播放地址。");
        }
        else if (isParse && !isCbc)
        {
            tips.Add("无法下载或解析播放列表页面：多半被风控拦截，或缺少 Referer / User-Agent / Cookie。");
            tips.Add("建议：在任务行第三段补齐完整请求（Referer / User-Agent / Cookie）；仍失败可改用 N_m3u8DL-RE 引擎重试。");
        }
        if (tips.Count == 0)
            tips.Add("建议：打开「详细日志」查看引擎原始输出；常见处理是补齐 Referer / User-Agent / Cookie，或改用 N_m3u8DL-RE 引擎重试。");
        return tips;
    }

    async Task<bool> YtDlpAsync(string url, string saveName, Opt o,
                               IReadOnlyList<string> headers, int taskId, DateTime startedAt,
                               bool allowReFallback = true)
    {
        var filtered = headers.Where(h => !string.IsNullOrWhiteSpace(h)).ToArray();

        // Cookie 只认任务行：把它写成 cookiejar 交给 yt-dlp（域名作用域覆盖 KEY / 分片 CDN）。
        var cookieHeader = filtered.FirstOrDefault(IsCookieHeader);
        var jar = cookieHeader is null
            ? null
            : CookieJar.Write(url, cookieHeader[(cookieHeader.IndexOf(':') + 1)..].Trim());
        if (jar is not null)
        {
            var host = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : url;
            _log($"🍪 已从任务行读取 Cookie（{CookieJar.ParsePairs(cookieHeader).Count} 项，作用域 {host}）");
        }
        else if (cookieHeader is not null)
            _detail("Cookie：任务行带了 Cookie，但未能写成 cookiejar，本次退回请求头方式（只对播放列表域名生效）。");
        else
            _detail("Cookie：任务行未提供 Cookie；若站点有 Cloudflare 保护可能返回 403。");

        // 指纹：先问 yt-dlp 本机实际支持哪些 impersonate 目标，再按任务 UA 选最贴近的身份。
        // 阶梯：同家族同平台 → 同家族 → Chrome → 完全关闭；每级只在「不支持 impersonate」时降级。
        var baseCmd = FindYtDlp();
        if (baseCmd is null)
        {
            _log("❌ 无法使用 yt-dlp：未找到可执行文件");
            return false;
        }

        List<ImpersonateTarget>? targets = null;
        var attempts = new List<string?>();
        if (o.Impersonate != ImpersonateMode.Off)
        {
            targets = await ImpersonateTargetsAsync(baseCmd);
            var ua = Fingerprint.UserAgentOf(filtered);
            attempts.AddRange(Fingerprint.Candidates(ua, targets, o.Impersonate));
            if (attempts.Count > 0)
            {
                var id = Fingerprint.ParseUa(ua);
                var how = o.Impersonate == ImpersonateMode.Chrome
                    ? "固定 Chrome"
                    : id is null
                        ? "任务未带 UA，按默认桌面 Chrome"
                        : $"按 UA 匹配 {id.Value.Family}{(id.Value.Major is { } mv ? "/" + mv : "")}"
                          + (id.Value.Platform is { } p ? "·" + p : "");
                _log($"🎭 指纹：{attempts[0]}（{how}）");
                _detail($"指纹候选：{string.Join(" → ", attempts)}");
            }
            else
            {
                _log("ℹ 指纹模拟跳过（本机 yt-dlp 缺少 curl_cffi 指纹目标，不影响正常下载）");
            }
        }
        else
        {
            _detail("指纹：已按设置关闭。");
        }
        // 最后一级永远是「不带指纹」，保证指纹相关失败不会让任务直接判死。
        if (attempts.Count == 0) attempts.Add(null);
        else if (attempts[^1] is not null) attempts.Add(null);
        // 最多试 3 级，避免一次任务白跑四五遍
        if (attempts.Count > 3) attempts = attempts.Take(3).ToList();

        var lastErr = "";
        var cookieScopeWarn = false;
        string? lastImp = attempts[0];
        foreach (var imp in attempts)
        {
            var cmd = BuildYtDlpCmd(url, saveName, o, filtered, imp);
            if (cmd is null)
            {
                _log("❌ 无法使用 yt-dlp：未找到可执行文件");
                return false;
            }
            _log(imp is null ? "🚀 开始下载（不带指纹模拟）…" : "🚀 开始下载…");
            _detail($"yt-dlp 命令: {Quote(cmd)}");

            var (ok, err, scopeWarn) = await YtDlpAttemptAsync(cmd, o, saveName, taskId, startedAt);
            if (ok) return true;
            lastErr = err;
            cookieScopeWarn |= scopeWarn;
            lastImp = imp;
            if (!_isRunning()) return false;
            if (imp is not null && ImpersonateRetryWorthy(err))
            {
                ResetImpersonateCache();
                _log($"↩ 当前 yt-dlp 不支持指纹「{imp}」，已自动换一种方式重试…");
                continue;
            }
            break;
        }

        // 签名过期兜底：HLS 分片地址带时效签名（auth_key），过期后分片返回 403 错误页，
        // yt-dlp 对非 16 字节对齐的响应做 AES-128-CBC 解密就会抛
        // "Data must be padded to 16 byte boundary in CBC mode"，且不会重试分片 —— 一个坏分片即全盘失败。
        // 重新跑一次 yt-dlp 会重新请求播放列表 → 拿到新签名 → 往往就成功了。
        var refresh = 0;
        while (IsPlaylistSignatureExpired(lastErr) && refresh < PlaylistRefreshRetries && _isRunning())
        {
            refresh++;
            _log($"↻ 播放地址可能已过期，重新获取播放列表并重试（第 {refresh}/{PlaylistRefreshRetries} 次）");
            // 旧分片残留带着过期签名，必须清掉，否则重试会接着用旧地址下载
            var cleaned = Outputs.CleanupTaskTemps(o.WorkDir, saveName);
            if (cleaned > 0) _log($"   🧹 已清理 {cleaned} 个上次下载留下的临时文件");

            var cmd = BuildYtDlpCmd(url, saveName, o, filtered, lastImp);
            if (cmd is null) break;
            _detail("重新获取播放列表后重试。");
            _detail($"yt-dlp 命令: {Quote(cmd)}");

            var (ok, err, scopeWarn) = await YtDlpAttemptAsync(cmd, o, saveName, taskId, startedAt);
            if (ok) return true;
            cookieScopeWarn |= scopeWarn;
            if (!_isRunning()) return false;
            // BUG-11 短路：本轮错误与上一轮完全相同，说明重拉播放列表没有带来任何变化
            // （典型是纯 CBC 解密失败 —— 不是真的签名过期）。继续重试只是白跑 2 次。
            // 注意：不收窄 IsPlaylistSignatureExpired 的判定（Tests.cs:280-281 明确断言纯 CBC = 签名过期）。
            var sameAsLast = string.Equals(err, lastErr, StringComparison.Ordinal);
            lastErr = err;
            if (sameAsLast) break;
        }

        // 兜底：Cookie / 解密 / 403 类失败自动改用 N_m3u8DL-RE 再试一次（最多一次）。
        // RE 自己实现 AES-128-CBC 解密，且请求头对所有域名生效，对反爬更宽容。
        // allowReFallback=false 时跳过：说明本次就是「RE 失败后切到 yt-dlp」的回程，
        // 再兜底回去会两个引擎互相踢皮球，白跑一整天。
        if (allowReFallback &&
            IsCookieOrDecryptFailure(lastErr, cookieScopeWarn) &&
            !string.IsNullOrWhiteSpace(o.Executable) && File.Exists(o.Executable))
        {
            _log("⚠ yt-dlp 失败 → 自动改用 N_m3u8DL-RE 重试（RE 自带 AES-128-CBC 解密，对反爬更宽容）");
            // RE 不认识 cookiejar，但它的请求头对所有域名生效（含 CDN），任务行 Cookie 直接可用
            if (jar is null && cookieHeader is not null)
                _detail("RE 兜底：cookiejar 生成失败，改用任务行 Cookie 请求头。");
            if (await ReAsync(url, saveName, o, headers, taskId, startedAt)) return true;
            _log("❌ N_m3u8DL-RE 兜底重试同样失败，请按上面的建议调整任务行里的请求头后再试");
        }
        return false;
    }

    async Task<(bool Ok, string Err, bool CookieScopeWarn)> YtDlpAttemptAsync(List<string> cmd, Opt o, string saveName,
                                                                           int taskId, DateTime startedAt)
    {
        var errLines = new List<string>();
        var allLines = new List<string>();
        var cookieScopeWarn = false;
        double lastPct = -1, shownPct = -1, lastEmit = 0;
        long lastSpeed = -1;
        double lastSpeedEmit = 0;
        var totalStreams = 1;
        var streamIdx = 0;
        // 界面上只报 25 / 50 / 75% 三个里程碑，其余进度交给表格里的进度列
        var milestone = 0;

        try
        {
            using var proc = StartProc(cmd, Utf8, taskId, workingDir: o.WorkDir);
            var exitCode = await RunProcGuardedAsync(proc, line =>
            {
                var s = line.TrimEnd();
                if (s.Length == 0) return;

                var mf = ReFormats.Match(s);
                if (mf.Success && int.TryParse(mf.Groups[1].Value, out var nStreams))
                    totalStreams = Math.Max(totalStreams, nStreams);
                if (s.Contains("Destination:", StringComparison.Ordinal))
                {
                    streamIdx++;
                    if (streamIdx > totalStreams) totalStreams = streamIdx;
                    if (totalStreams > 1)
                        _log($"🎞 开始下载第 {streamIdx}/{totalStreams} 个流（音视频分离时属正常，不是从头重下）");
                }

                var m = ReProgress.Match(s);
                if (m.Success)
                {
                    if (!double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var raw))
                        return;
                    // ④ 速率（字节/秒）。yt-dlp 在还没测出速率时给 "NA"，跳过即可。
                    var speedNow = 0L;
                    if (taskId >= 0 && _speed is not null &&
                        double.TryParse(m.Groups[4].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var spd) &&
                        spd > 0 && ThrottleSpeed(ref lastSpeed, ref lastSpeedEmit, (long)spd))
                    {
                        speedNow = (long)spd;
                        _speed(taskId, speedNow);
                    }
                    // 把每个流的 0~100% 折算成整集的整体进度，
                    // 否则第 1 个流跑满后第 2 个流又从 0% 开始，看起来像"下载完成又重新下载"
                    raw = Math.Clamp(raw, 0, 100);
                    var stage = Math.Clamp(streamIdx - 1, 0, totalStreams - 1);
                    var pct = totalStreams > 1
                        ? (stage + raw / 100.0) / totalStreams * 100.0
                        : raw;
                    pct = Math.Round(Math.Min(pct, 99.0), 1);
                    if (pct < shownPct) pct = shownPct;

                    var now = Environment.TickCount64 / 1000.0;
                    if (Math.Abs(pct - lastPct) >= ProgressMinDelta || now - lastEmit >= ProgressMinInterval)
                    {
                        lastPct = pct;
                        shownPct = pct;
                        lastEmit = now;
                        if (taskId >= 0) _progress(taskId, pct);
                    }
                    var step = (int)(pct / 25) * 25;
                    if (step > milestone && step is > 0 and < 100)
                    {
                        milestone = step;
                        _log($"   ⏳ 已下载 {step}%" + (speedNow > 0 ? $" · {Naming.FmtSpeed(speedNow)}" : ""));
                    }
                    return;
                }
                if (s.Contains("PROGRESS|", StringComparison.Ordinal)) return;   // 解析不了的进度帧别刷屏

                _detail($"[yt-dlp] {RedactText(s)}");
                allLines.Add(s);
                // 系统级「批量删除确认」守卫（safe-delete）：yt-dlp 在合并前清理分片时会一次删掉
                // 几十个 .part-Frag 文件，守卫在阈值处打断进程 → 任务几秒就失败、反复重来，
                // 日志里只剩一条谁都看不懂的 JSON 警告。这里必须翻译成人话并**立即终止**：
                // 重试一万次也不会通过，真正要改的是那条安全策略或保存目录白名单。
                if (s.Contains("SAFE_DELETE", StringComparison.Ordinal))
                {
                    errLines.Add("SAFE_DELETE_BULK_CONFIRM_REQUIRED: 批量删除被系统安全策略拦截");
                    _log("⚠ 分片清理被系统安全策略拦截（safe-delete）：yt-dlp 删除临时分片时被打断，任务无法完成。");
                    _log("💡 这不是站点地址或下载器的问题，重试无效：请关闭该「批量删除确认」策略，"
                         + "或把保存目录加入白名单，再重试本任务。");
                    try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
                }
                // 大小写不敏感：不同 yt-dlp 版本可能输出 "ERROR:" / "Error:"
                if (s.Contains("ERROR", StringComparison.OrdinalIgnoreCase) || s.StartsWith("WARNING"))
                    errLines.Add(s);
                // yt-dlp 的 header Cookie 作用域提示（"Deprecated Feature: Passing cookies as a header..."）
                // 走 stderr 且不是 WARNING 行，单独记下来，不能混进错误行
                if (s.Contains("consider loading cookies", StringComparison.OrdinalIgnoreCase) ||
                    s.Contains("cookies as a header", StringComparison.OrdinalIgnoreCase))
                    cookieScopeWarn = true;
            }, TaskWatchdogMs(o));

            var output = string.Join('\n', allLines);
            if (!_isRunning())
            {
                _log("⏹ 任务已停止");
                return (false, string.Join('\n', errLines), cookieScopeWarn);
            }
            if (Outputs.Exists(o.WorkDir, saveName, startedAt))
            {
                if (taskId >= 0) _progress(taskId, 100.0);
                _detail("yt-dlp 下载完成，成品已落盘。");
                return (true, "", cookieScopeWarn);
            }

            var err = string.Join('\n', errLines);
            var partial = Outputs.FindPartialStreams(o.WorkDir, saveName);
            if (partial.Count > 0)
            {
                // 以前这种半成品会被当成"下载完成"，之后还会因为"成品已存在"永久跳过，
                // 用户拿到的是一堆废文件
                _log("❌ yt-dlp 未能合流成成品，只留下分离的音视频流：" + string.Join("、", partial.Take(3)));
                _log("💡 这是 FFmpeg 不可用的典型症状。请安装 FFmpeg 并确认 ffmpeg.exe 在 PATH 中，再重试该任务。");
            }
            else
            {
                _log($"❌ yt-dlp 下载失败：未检测到输出文件（退出码 {exitCode}）");
            }
            // 只有真正的 HTTP 401 / 403 才提示补 Cookie：
            // URL 里恰好含 "403" 的 404 会被这句话误导到错误方向
            var errStatus = FindHttpStatus(err);
            if (errStatus is 401 or 403)
                _log("💡 服务器返回 403。可尝试在任务行末尾追加 Cookie/Referer 等请求头。");
            // 中文诊断建议：追加在失败结论之后，不取代上面的结论行
            foreach (var tip in DiagnoseYtDlpError(output))
                _log("🔍 诊断：" + tip);
            return (false, err, cookieScopeWarn);
        }
        catch (Exception e)
        {
            _log($"⚠ yt-dlp 异常：{e.Message}");
            foreach (var tip in DiagnoseYtDlpError(e.Message))
                _log("🔍 诊断：" + tip);
            return (false, e.Message, false);
        }
    }

    // ============================================================
    // N_m3u8DL-RE
    // ============================================================
    HashSet<string> SupportedFlags(string exe)
    {
        lock (_cmdLock)
        {
            if (_supportedFlags is not null && _flagsExe == exe) return _supportedFlags;
            try
            {
                RunProbe([exe, "--help"], 20000, out var text, out _);
                _supportedFlags = [.. ReFlag.Matches(text).Select(m => m.Value).Distinct()];
                _flagsExe = exe;
                if (_supportedFlags.Count > 0) _detail($"RE 参数表：支持 {_supportedFlags.Count} 个参数");
            }
            catch (Exception e)
            {
                _supportedFlags = [];
                _flagsExe = exe;
                _log($"⚠ 参数探测失败，将按兼容模式构建命令：{e.Message}");
            }
            return _supportedFlags;
        }
    }

    /// <summary>
    /// 媒体请求（清单 / KEY / 分片）的请求头作用域修正。
    /// <c>Origin</c> 是浏览器发给「同源页面」的 CORS 头，不是媒体文件的鉴权头。
    /// RE / yt-dlp 只能全局传 <c>-H</c>，会把播放页的 Origin 带到另一个域名的 KEY/分片 CDN；
    /// 实测同一 KEY：带跨域 Origin 403，去掉 200。因此 Origin 与媒体 URL 不同域时移除，
    /// 同域时保留。返回新列表，不修改任务自身保存的头。
    /// </summary>
    internal static List<string> ScopeMediaHeaders(string url, IReadOnlyList<string> headers,
                                                   Action<string> log)
    {
        var copy = headers.Where(h => !string.IsNullOrWhiteSpace(h)).ToList();
        var origin = copy.FirstOrDefault(h => h.StartsWith("Origin:", StringComparison.OrdinalIgnoreCase));
        if (origin is null) return copy;

        Uri? media, page;
        try
        {
            media = new Uri(url, UriKind.Absolute);
            page = new Uri(origin[(origin.IndexOf(':') + 1)..].Trim(), UriKind.Absolute);
        }
        catch { return copy; }

        if (string.Equals(media.Host, page.Host, StringComparison.OrdinalIgnoreCase)) return copy;

        copy.RemoveAll(h => h.StartsWith("Origin:", StringComparison.OrdinalIgnoreCase));
        log($"⚠ Origin 属于播放页域名（{page.Host}），与媒体域名（{media.Host}）不同；" +
            "已移除该头，避免 RE 把它带到 KEY/分片 CDN 触发跨域 403。");
        return copy;
    }

    /// <summary>
    /// 构造 N_m3u8DL-RE 命令行。
    /// <para>
    /// <paramref name="supported"/> 为空集表示「没探测到参数表」，此时按兼容模式全部添加。
    /// 单独成方法是为了让测试能直接断言参数内容 —— ReAsync 内部要起进程、解析输出，
    /// 没法做纯函数式断言，参数一旦拼错只能靠真实下载才发现。
    /// </para>
    /// </summary>
    List<string> BuildReCmd(string url, string saveName, Opt o,
                            IReadOnlyList<string> headers, IReadOnlySet<string> supported)
    {
        var cmd = new List<string> { o.Executable, url };
        if (!string.IsNullOrEmpty(saveName)) cmd.AddRange(["--save-name", saveName]);
        if (!string.IsNullOrEmpty(o.WorkDir)) cmd.AddRange(["--save-dir", o.WorkDir]);

        var allHeaders = headers.Where(h => !string.IsNullOrWhiteSpace(h)).ToList();
        if (!allHeaders.Any(h => h.ToLowerInvariant().StartsWith("user-agent:")))
            allHeaders.Add("User-Agent: Mozilla/5.0 (Windows NT 10.0; Win64; x64) " +
                           "AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
        foreach (var h in allHeaders) cmd.AddRange(["-H", h]);

        void AddFlag(string flag, params string[] values)
        {
            if (supported.Count > 0 && !supported.Contains(flag))
            {
                _log($"⚠ 当前 RE 版本不支持参数 {flag}，已跳过");
                return;
            }
            cmd.Add(flag);
            cmd.AddRange(values);
        }
        void AddBool(string flag, bool value) => AddFlag(flag, value ? "true" : "false");

        // ---------------- 无条件开启：不是"可选优化"，是正确性 + 加速 ----------------
        //
        // 1) --auto-select：片源有多个轨道时（720p/1080p 并存是常态），RE 会弹
        //    Spectre.Console 的多选交互。GUI 进程没有控制台，读键会直接抛
        //    "Cannot see if a key has been pressed when either application does not have a console"，
        //    整个任务当场崩溃 —— 实测必现。带上它才会自动选最高码率轨道并跳过等待输入。
        AddBool("--auto-select", true);
        // 2) 每次启动都向 GitHub 查版本；网络被墙时每个任务都要白等一轮超时，批量跑时按任务数累加。
        AddBool("--disable-update-check", true);
        // 3) ANSI 色码会插进进度行，ReRatio / RePctOnly 的数字匹配被转义序列打断；
        //    日志里也全是乱码转义。关掉之后进度解析和日志可读性都更稳。
        AddBool("--no-ansi-color", true);
        // 4) 临时目录默认取「进程工作目录」，与 --save-dir 无关：会在程序目录里堆一堆
        //    <任务名>_<时间戳>，而且与保存目录跨盘时成品要整份复制（几个 GB 白等一遍 I/O）。
        //    固定到保存目录下的子目录，成品就退化成同盘 rename。
        if (!string.IsNullOrEmpty(o.WorkDir)) AddFlag("--tmp-dir", TempDirOf(o.WorkDir));

        if (!string.IsNullOrEmpty(o.MuxFile)) AddFlag("--mux-import", o.MuxFile);
        if (o.NoDateInName) AddFlag("--no-date-info");
        if (o.NoLog)
        {
            if (supported.Count > 0 && !supported.Contains("--no-log") && supported.Contains("--no-log-file"))
                AddFlag("--no-log-file");
            else
                AddFlag("--no-log");
        }
        // 代理不由本程序实现：不传 --use-system-proxy / --custom-proxy，RE 按自身默认
        // （--use-system-proxy true）跟随系统代理，用户开 Clash 或走旁路由即可生效。
        if (o.OnlyParseM3u8)
        {
            AddFlag("--skip-download");
        }
        else
        {
            AddBool("--del-after-done", o.DelAfterMerge);
            // 直播必须实时合并：RE 的直播模式不会自己「收工」，边录边合才能得到一个可播的成品。
            // 用户没有勾「边下边合并」时，按预检结论自动补上（预检失败则保持原样）。
            if (o.MuxWhileDownload || _probe?.IsLive == true)
            {
                AddFlag("--live-real-time-merge");
                AddFlag("--live-pipe-mux");
            }
            // 合并方式三选一：跳过 > 二进制 > concat 分离器。
            // 默认的 concat 协议会让 ffmpeg 一次性拿到全部片段路径，几千个分片时
            // 会撞上命令行长度 / 文件句柄上限，表现就是"下完了却合并失败"。
            if (o.NoMerge) AddFlag("--skip-merge");
            else if (o.BinaryMerge) AddFlag("--binary-merge");
            else AddFlag("--use-ffmpeg-concat-demuxer");
            if (o.ConcurrentDownload) AddFlag("--concurrent-download");
            if (o.AppendUrlParams)
            {
                // 分片 / KEY 本身就带 auth_key 这类签名时，再把清单 query 追加一遍就是
                // `?auth_key=A&auth_key=B`：CDN 取到哪一个都可能与签名不符 → 整片 403。
                // 清单里已经签好的地址原样用即可。判定与 RunAsync 共用 ShouldAppendUrlParams，
                // 保证「这轮到底加没加」在失败后能被准确回溯（决定要不要去掉重试）。
                if (ShouldAppendUrlParams(o, url))
                    AddFlag("--append-url-params");
                else
                    Decision("ℹ 跳过 --append-url-params：" + AppendSkipReason(o, url));
            }
            AddBool("--check-segments-count", o.CheckSegmentsCount);
            // 随包的 ffmpeg 不在 PATH 上，RE 需要显式路径（参数是否存在由 --help 探测结果决定）
            var ffmpeg = BundledTools.FindFfmpeg();
            if (ffmpeg is not null) AddFlag("--ffmpeg-binary-path", ffmpeg);
            AddFlag("--thread-count", o.MaxThreads.ToString());
            AddFlag("--download-retry-count", o.RetryCount.ToString());
            AddFlag("--http-request-timeout", o.Timeout.ToString());
            if (o.LimitSpeed > 0) AddFlag("--max-speed", $"{o.LimitSpeed}K");
        }
        return cmd;
    }

    async Task<bool> ReAsync(string url, string saveName, Opt o,
                             IReadOnlyList<string> headers, int taskId, DateTime startedAt)
        => (await ReAsyncCore(url, saveName, o, headers, taskId, startedAt)).Ok;

    /// <summary>
    /// RE 的实际执行体。额外返回输出「黑匣子」：上层要用它判断「是反爬拒绝 / 参数贴错了还是真语法错」，
    /// 决定要不要改参数重试、要不要切 yt-dlp；只返回 bool 时上层无从判断，只能瞎猜或无条件重跑。
    /// 黑匣子的取舍见 <see cref="ReTailBuffer"/>。
    /// </summary>
    async Task<(bool Ok, string Tail)> ReAsyncCore(string url, string saveName, Opt o,
                             IReadOnlyList<string> headers, int taskId, DateTime startedAt)
    {
        var supported = SupportedFlags(o.Executable);
        var cmd = BuildReCmd(url, saveName, o, headers, supported);
        _detail($"RE 命令: {Quote(cmd)}");

        var tail = new ReTailBuffer();
        double lastPct = -1, shownPct = -1, lastEmit = 0;
        long lastSpeed = -1;
        double lastSpeedEmit = 0;
        var muxFailed = false;
        var lastLiveBucket = -1;
        var milestone = 0;

        try
        {
            using var proc = StartProc(cmd, Gbk, taskId, workingDir: o.WorkDir);
            var exitCode = await RunProcGuardedAsync(proc, line =>
            {
                var s = line.TrimEnd();
                if (s.Length == 0) return;
                // 进度行（RE 用 \r 覆盖同一行，输出重定向后变成独立行，一秒能来好几条）
                // 不进「黑匣子」：否则真正的 403 / KEY 失败会被它们挤出窗口。
                var isProgress = s.Contains("----", StringComparison.Ordinal) || ReLiveProgress.IsMatch(s);
                // RE 0.6.0 混流失败仍然退出 0：不看这一行就会把失败任务当成功
                if (ReMuxFailed.IsMatch(s)) muxFailed = true;

                // 速率与进度在同一条行里（"…/6 33.33% 1.33MB/3.98MB646.63KBps00:00:03"），先取速率再看进度。
                var bps = ParseSpeedToken(s);
                if (bps > 0 && taskId >= 0 && _speed is not null &&
                    ThrottleSpeed(ref lastSpeed, ref lastSpeedEmit, bps))
                    _speed(taskId, bps);

                double? pct = null;
                if (TryParseLiveProgress(s, out var livePct))
                {
                    // 直播行一秒一条，按 5% 一档放行，否则一个晚上能刷几万行
                    pct = livePct;
                    var bucket = (int)(livePct / 5);
                    if (bucket == lastLiveBucket) return;
                    lastLiveBucket = bucket;
                }
                else
                {
                    var m = ReRatio.Match(s);
                    if (m.Success)
                    {
                        if (!double.TryParse(m.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) pct = null;
                        else pct = v;
                    }
                    else if (s.Contains("----", StringComparison.Ordinal))
                    {
                        var m2 = RePctOnly.Match(s);
                        if (m2.Success &&
                            double.TryParse(m2.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v2))
                            pct = v2;
                    }
                }

                if (pct is { } p && p is >= 0 and <= 100)
                {
                    var now = Environment.TickCount64 / 1000.0;
                    var capped = Math.Min(p, 99.0);
                    if (capped < shownPct) capped = shownPct;   // 音轨/视频流各自计数，防止回退
                    if (capped != lastPct &&
                        (Math.Abs(capped - lastPct) >= ProgressMinDelta || now - lastEmit >= ProgressMinInterval))
                    {
                        lastPct = capped;
                        shownPct = capped;
                        lastEmit = now;
                        if (taskId >= 0) _progress(taskId, capped);
                    }
                    var step = (int)(capped / 25) * 25;
                    if (step > milestone && step is > 0 and < 100)
                    {
                        milestone = step;
                        _log($"   ⏳ 已下载 {step}%" + (bps > 0 ? $" · {Naming.FmtSpeed(bps)}" : ""));
                    }
                    var residue = ReRatio.Replace(s, "");
                    residue = RePctOnly.Replace(residue, "");
                    residue = ReSpeed.Replace(residue, "").Trim(' ', '-', ':', '|', '\t');
                    if (residue.Length == 0) return;
                }
                tail.Add(s, isProgress);
                _detail($"[RE] {RedactText(s)}");
            }, TaskWatchdogMs(o));

            if (!_isRunning())
            {
                _log("⏹ 任务已停止");
                return (false, "");
            }
            if (muxFailed)
            {
                // RE 0.6.0 的已知坑：混流失败只打 ERROR : Mux failed，退出码仍是 0，
                // 文件可能只留下半成品甚至没有。这里必须判失败，不能靠退出码。
                _log("❌ 音视频合并失败（RE 报 Mux failed，退出码可能仍为 0）");
                foreach (var tip in DiagnoseReFailure("Mux failed", _probe)) _log("💡 " + tip);
                return (false, "Mux failed");
            }
            if (Outputs.Exists(o.WorkDir, saveName, startedAt))
            {
                if (taskId >= 0) _progress(taskId, 100.0);
                _detail(exitCode != 0
                    ? $"RE 退出码 {exitCode} 非 0，但成品已落盘。"
                    : "RE 下载完成，成品已落盘。");
                return (true, "");
            }
            var tailText = tail.Text;
            _log($"❌ RE 下载失败：未检测到输出文件（退出码 {exitCode}）");
            foreach (var tip in DiagnoseReFailure(tailText, _probe)) _log("💡 " + tip);
            return (false, tailText);
        }
        catch (Exception e)
        {
            _log($"异常：{e.Message}");
            return (false, e.Message);
        }
    }

    /// <summary>403 (Forbidden) / 401 (Unauthorized) 这类带括号原因的写法（.NET HttpClient 错误行）。</summary>
    static readonly Regex ReStatusWithReason = new(
        @"(?<![\w./-])(\d{3})\s*\(\s*(?:forbidden|unauthorized|not\s+found|gone)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static int? FindStatusWithReason(string? errorText)
    {
        if (string.IsNullOrEmpty(errorText)) return null;
        var m = ReStatusWithReason.Match(errorText);
        return m.Success && int.TryParse(m.Groups[1].Value, out var c) ? c : null;
    }

    /// <summary>
    /// RE 失败后是否值得改用 yt-dlp 再试一次。
    /// </summary>
    /// <remarks>
    /// 只认「服务器明确拒绝」这一类硬证据：401/403、KEY 请求被拒、首片下载失败、
    /// 识别不出加密方式（本质是 KEY 没拿到）。这些都是 CDN 按 TLS/HTTP2 指纹或防盗链拦人，
    /// 而 RE 走 .NET HttpClient，没有 impersonate 能力 —— 同一 URL、同一组请求头，
    /// 实测 RE 全片 403、yt-dlp（curl_cffi 指纹）正常下完。
    /// 参数拼错 / 缺 ffmpeg / 磁盘满这类失败换引擎也没用，不能被误触发。
    /// </remarks>
    internal static bool ShouldFallbackToYtDlp(string? reTail, Opt o)
    {
        if (o.UseYtDlp) return false;       // 本来就是 yt-dlp 路径
        if (o.OnlyParseM3u8) return false;  // 只解析不下载，RE 独占
        if (string.IsNullOrWhiteSpace(reTail)) return false;

        var status = FindHttpStatus(reTail) ?? FindStatusWithReason(reTail);
        if (status is 401 or 403) return true;

        var low = reTail.ToLowerInvariant();
        // RE 的中文日志链：KEY 拿不到 → 当未加密处理 → 首片必然失败
        if (low.Contains("获取key失败")) return true;
        if (low.Contains("download first segment failed")) return true;
        if (low.Contains("无法识别的加密方式")) return true;
        if (low.Contains("forbidden") || low.Contains("unauthorized")) return true;
        return false;
    }

    /// <summary>
    /// 把 RE 的最后 20 行 + 清单预检结果翻译成可执行建议。
    /// 参考 Ghost-Downloader-3 的 ERROR_HINTS：403（并区分 Referer 防盗链）、404、TLS、DNS、
    /// 超时、非播放列表、缺 ffmpeg、未知参数分别给不同方向，而不是一律「补 Cookie」。
    /// </summary>
    internal static List<string> DiagnoseReFailure(string tail, M3U8ProbeResult? probe)
    {
        var tips = new List<string>();
        var low = (tail ?? "").ToLowerInvariant();
        // RE/.NET 常见的两种写法：Status: 403 / 403 (Forbidden) / status code ...: 403
        var status = FindHttpStatus(tail) ?? FindStatusWithReason(tail);

        if (ReMuxFailed.IsMatch(tail ?? ""))
            tips.Add("混流失败：先看状态栏 FFmpeg 是否为绿（随包 tools/ffmpeg.exe 是否在）；仍失败就改用「二进制合并」或跳过合并，再用 ffmpeg 手动 remux。");

        if (status is 401 or 403)
        {
            var refererBlocked = probe?.RefererBlocked == true;
            tips.Add(refererBlocked
                ? "防盗链 403：服务器正文明确写了 Referer 被拒绝。请把播放页整页地址填进任务行「请求头」的 Referer（不是站点首页），并按需补 Cookie。"
                : "403：服务器拒绝。先确认 Cookie 是否过期、Referer/UA 是否与浏览器一致；也可切到 yt-dlp（TLS 指纹更接近浏览器）。");
        }
        else if (status is 404 or 410)
        {
            tips.Add("404：播放地址已失效，回播放页重新复制一条新的 m3u8。");
        }

        if (low.Contains("ssl") || low.Contains("tls") || low.Contains("certificate"))
            tips.Add("TLS 握手失败：多为本机代理（Clash/V2Ray）握手失败或证书链不被信任；在代理软件里换节点，或临时关掉代理直连再试。10 次重试全撞上 SSL 就是这种表现。");
        if (low.Contains("no such host") || low.Contains("name or service not known") || low.Contains("nodename"))
            tips.Add("域名解析失败：检查本机 DNS 与代理分流规则（引擎跟随系统代理），确认该域名能正常解析。");
        if (low.Contains("timed out") || low.Contains("timeout"))
            tips.Add("请求超时：调大「超时」设置，或确认本机网络/代理没有被限速。");
        if (low.Contains("notsupportedexception") || low.Contains("不是有效的播放列表") || low.Contains("failed to parse"))
            tips.Add("链接不是有效播放列表：多为地址过期、需要登录，或抓到的是网页而不是 m3u8。");
        if (low.Contains("filenotfoundexception"))
            tips.Add("缺少可执行文件：ffmpeg / mp4decrypt 不在 PATH、也没随包；检查状态栏依赖点是否为绿。");
        if (low.Contains("unrecognized command") || low.Contains("unrecognized option"))
            tips.Add("RE 不认识某个参数：RE 版本过旧；程序会按 --help 探测结果跳过，升级 tools 里的 RE 即可。");
        if (low.Contains("info : done") && tips.Count == 0)
            tips.Add("日志出现 Done 但成品缺失：常见于 FFmpeg 未安装/路径不对，或输出落在临时目录被过滤。");

        if (tips.Count == 0)
            tips.Add("未命中已知失败模式：把最后几行日志发给开发者；可先用另一个引擎（yt-dlp / RE）交叉验证。");
        return tips;
    }

    // ============================================================
    // 进程工具
    // ============================================================
    Process StartProc(IEnumerable<string> cmd, Encoding? enc, int taskId = -1, bool track = true,
                      string? workingDir = null)
    {
        var psi = new ProcessStartInfo
        {
            FileName = cmd.First(),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        // 工作目录必须钉在保存目录：RE 的临时目录、日志文件默认都取「进程工作目录」，
        // 不设的话会堆在 GUI 的启动目录（可能是 Program Files，还可能写不进去），
        // 而且与保存目录跨盘时成品要整份复制而不是 rename。
        if (!string.IsNullOrEmpty(workingDir) && Directory.Exists(workingDir))
            psi.WorkingDirectory = workingDir;
        foreach (var a in cmd.Skip(1)) psi.ArgumentList.Add(a);
        if (enc is not null)
        {
            psi.StandardOutputEncoding = enc;
            psi.StandardErrorEncoding = enc;
        }
        var p = Process.Start(psi)!;
        // BUG-10：探测类短命令不需要纳入 _procs 追踪（它们自己同步 Dispose），
        // 只有真正的下载进程才追踪，避免 TerminateAll 误杀/泄漏。
        // 记录归属：删单个任务时只杀它自己的进程
        if (track) _procs[p] = taskId;
        // BUG-10：启动后若队列已停止，立即杀掉刚起来的进程，避免残留孤儿进程继续下载。
        if (track && !_isRunning())
        {
            try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
        }
        return p;
    }

    /// <summary>
    /// 任务级看门狗：<see cref="Opt.Timeout"/> 只翻译成 <c>--http-request-timeout</c> /
    /// <c>--socket-timeout</c>，约束的是单次 HTTP 请求；引擎整体卡死（DNS 卡住、ffmpeg 挂起、
    /// 站点返回无限流）时没有任何东西会终止它，TerminateAll 只在用户点「停止」时触发。
    /// 下限 10 分钟，避免大文件 / 慢站点被误杀；Opt.Timeout 的 3 倍作为动态上限。
    /// </summary>
    static int TaskWatchdogMs(Opt o) => Math.Max(10 * 60_000, o.Timeout * 3_000);

    /// <summary>
    /// 包一层墙钟看门狗。<paramref name="watchdogMs"/> 到点仍未结束时杀掉整个进程树并返回 -2，
    /// 调用方已按「退出码异常」处理；若成品其实已落盘，RunOneTaskAsync 仍会按完成处理。
    /// </summary>
    async Task<int> RunProcGuardedAsync(Process proc, Action<string> onLine, int watchdogMs)
    {
        var run = ReadProcAsync(proc, onLine);
        if (await Task.WhenAny(run, Task.Delay(watchdogMs)) == run) return await run;

        try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
        await Task.WhenAny(run, Task.Delay(KillWaitMs + 1000));
        // 已经放弃等待读取任务，但要把它可能抛出的异常标记为已观察，避免 TaskScheduler 未观察异常
        _ = run.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
        _log($"⚠ 任务超过 {watchdogMs / 60_000} 分钟未结束，已强制终止（疑似引擎卡死）");
        return -2;
    }

    /// <summary>读取 stdout/stderr，合并成一条行流；返回退出码。</summary>
    /// <remarks>
    /// 旧实现串行执行「读完 stdout → 等进程退出」，有两条各自独立的永久挂起路径：
    /// <list type="number">
    /// <item>回调抛异常会打断 <c>while (ReadLineAsync())</c>，stdout 再没人读；子进程写满 64 KB
    /// 管道后阻塞在 Write，永远不会退出，<c>WaitForExitAsync</c> 就等不到头。</item>
    /// <item>yt-dlp / RE 调起的 ffmpeg 继承了 stdout 句柄时，父进程退出后 EOF 也不来，
    /// 读取循环死在 ReadLineAsync 上。</item>
    /// </list>
    /// 两者在界面上都一样：进度停住、任务永久「下载中」、并发槽被占满。现在改成：
    /// 回调异常就地隔离；stdout/stderr 各自独立泵；进程退出与管道 EOF 并发等待，
    /// 管道先结束时给进程 2 秒宽限再杀进程树，退出后最多再给管道 2 秒排空。
    /// </remarks>
    async Task<int> ReadProcAsync(Process proc, Action<string> onLine)
    {
        var stderrLines = new List<string>();

        // 回调异常绝不能让读循环退出：管道一停读，子进程就会写满缓冲并永久阻塞。
        void Emit(string line)
        {
            try { onLine(line); }
            catch (Exception e)
            {
                try { _detail($"输出回调异常（已隔离）：{e.GetType().Name} {e.Message}"); } catch { }
            }
        }

        var errTask = Task.Run(async () =>
        {
            try
            {
                var stderr = proc.StandardError;
                if (stderr is null) return;
                while (await stderr.ReadLineAsync() is { } line)
                    lock (stderrLines)
                    {
                        // 与 stdout 的 tail 一致只留最后 200 行：长直播任务里
                        // 无界 List 会随运行时长持续增长，这是实打实的内存泄漏。
                        stderrLines.Add(line);
                        while (stderrLines.Count > 200) stderrLines.RemoveAt(0);
                    }
            }
            catch { }
        });

        var stdoutDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stdoutTask = Task.Run(async () =>
        {
            try
            {
                var stdout = proc.StandardOutput;
                if (stdout is null) return;
                while (await stdout.ReadLineAsync() is { } line)
                {
                    Emit(line);
                    if (!_isRunning())
                    {
                        try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
                    }
                }
            }
            catch { }
            finally { stdoutDone.TrySetResult(); }
        });

        try
        {
            var exitTask = proc.WaitForExitAsync();

            // 不能先等 stdout EOF 再等进程退出：ffmpeg 这类孙进程持有管道句柄时 EOF 永不到来，
            // 旧写法会把「父进程其实早就退出了」误判成「任务还在跑」。
            await Task.WhenAny(exitTask, stdoutDone.Task);

            if (!exitTask.IsCompleted)
            {
                // stdout 已结束但进程没退：说明是孤儿进程在占着管道，给 2 秒宽限后杀掉，绝不把槽位留给它。
                if (await Task.WhenAny(exitTask, Task.Delay(2000)) != exitTask)
                {
                    try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
                    await Task.WhenAny(exitTask, Task.Delay(KillWaitMs));
                }
            }

            // 进程已退但管道仍被孙进程占着：最多再等 2 秒，之后交给 using 释放流。
            await Task.WhenAny(stdoutTask, Task.Delay(KillWaitMs));
            await Task.WhenAny(errTask, Task.Delay(500));

            lock (stderrLines)
                foreach (var l in stderrLines)
                    Emit("⚠ " + l);

            return proc.HasExited ? proc.ExitCode : -1;
        }
        finally
        {
            // BUG-10：无论中途如何异常，都必须从追踪表移除，避免 TerminateAll 遍历到已释放进程。
            _procs.TryRemove(proc, out _);
        }
    }

    /// <summary>
    /// PATH 探测入口（保留该名字：诊断与测试会反射它）。
    /// 走 <see cref="PathProbe"/>：与主窗体状态点亮的是同一份结果，含注册表兜底，
    /// 避免"状态点绿、下载说找不到"这种自相矛盾。
    /// </summary>
    static string? FindOnPath(string name) => PathProbe.Find(name);

    /// <summary>
    /// 写日志专用：Cookie、Authorization、x-cdn-auth 等请求头的值，以及 URL 里的
    /// auth_key / token / signature 参数，全部掩码。命令行本身不受影响。
    /// </summary>
    static string RedactArg(string arg)
    {
        var i = arg.IndexOf(':');
        if (i > 0 && SecretHeaders.Contains(arg[..i].Trim()))
            return string.Concat(arg.AsSpan(0, i + 1), " ***");
        return ReUrlSecret.Replace(arg, "$1***");
    }

    /// <summary>
    /// 写详细日志时用一个地址的掩码版本。
    /// 播放地址里常带 <c>auth_key</c> / <c>token</c> / <c>signature</c>，这些是「在有效期内可用的凭证」——
    /// 原样落进 %APPDATA% 的文本日志，等于把别人几分钟内可用的下载权限留在了磁盘上。
    /// </summary>
    public static string RedactUrl(string url) => RedactArg(url ?? "");

    /// <summary>
    /// 任意一行引擎输出 → 可落盘的脱敏文本。
    /// <para>
    /// 为什么需要它：<see cref="RedactArg"/> 只处理「整条就是一个头 / 一个地址」的情况，
    /// 而 RE / yt-dlp 的原始输出是自由文本，常见形态是
    /// <c>GET https://cdn/x.m3u8?auth_key=…</c>、<c>Cookie: SESSION=…</c>、
    /// <c>"headers": {"Authorization": "Bearer …"}</c>。以前这些行原样写进
    /// <c>%APPDATA%\NM3U8DL_GUI\Logs\*.log</c>，等于把还在有效期内的播放凭证落到了磁盘上。
    /// </para>
    /// <para>
    /// 只做「值替换」这种保守处理，不改变行结构（进度解析、错误关键字匹配都在落盘之前完成）。
    /// </para>
    /// </summary>
    public static string RedactText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var s = ReUrlSecret.Replace(text, "$1***");
        s = ReInlineSecret.Replace(s, "$1***");
        return s;
    }

    /// <summary>
    /// 自由文本里的敏感头：<c>Cookie: xxx</c> / <c>"Authorization": "xxx"</c> / <c>-H 'Cookie: xxx'</c>。
    /// 匹配到行尾或引号为止，够覆盖引擎/调试输出，又不会误吞后续内容。
    /// </summary>
    static readonly Regex ReInlineSecret = new(
        @"((?:cookie|authorization|proxy-authorization|x-cdn-auth|x-auth-token)\s*[""']?\s*[:=]\s*[""']?)([^""'\r\n]+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static string Quote(IEnumerable<string> cmd)
    {
        // 日志里显示命令时只显示掩码后的参数；引号/反斜杠转义避免含空格的路径产生误导。
        var parts = cmd.Select(c =>
        {
            var s = RedactArg(c);
            return s.Contains(' ') || s.Contains('"')
                ? "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\""
                : s;
        });
        return string.Join(' ', parts);
    }
}

/// <summary>
/// 引擎输出的「黑匣子」：只留最后若干行<b>真消息</b>，外加一栏错误信号行。
/// </summary>
/// <remarks>
/// 早先只留最后 20 行原始输出，实测完全不够：RE 失败时会连打三十多行 .NET 调用栈，
/// 真正的证据（<c>403 (Forbidden)</c> / <c>获取KEY失败</c> / <c>Download first segment failed</c>）
/// 全被挤出窗口，于是 <c>ShouldFallbackToYtDlp</c> 判成「不像反爬」，
/// 改参数重试与切 yt-dlp 都没触发 —— 用户看到的就是「五集全 403、一句提示都没有」。
/// 再叠上进度行刷屏（<c>\r</c> 覆盖同一行，重定向后变成独立行，一秒数条），20 行的窗口
/// 一两秒就被占满。所以拆成两栏：真消息留 40 行，命中错误关键字的再单独留 12 行兜底。
/// </remarks>
internal sealed class ReTailBuffer
{
    const int TailCap = 40;
    const int SignalCap = 12;

    static readonly System.Text.RegularExpressions.Regex ReSignal = new(
        @"error|warn|exception|fail|forbid|unauthori[sz]ed|\b(?:401|403|404|410)\b|失败|拒绝|超时|not indicate success",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase |
        System.Text.RegularExpressions.RegexOptions.Compiled);

    readonly Queue<string> _tail = new();
    readonly Queue<string> _signals = new();

    /// <summary>收一行；<paramref name="isProgress"/> 为 true 的进度行直接丢弃。</summary>
    public void Add(string line, bool isProgress)
    {
        if (isProgress || string.IsNullOrWhiteSpace(line)) return;
        _tail.Enqueue(line);
        while (_tail.Count > TailCap) _tail.Dequeue();
        if (!ReSignal.IsMatch(line)) return;
        _signals.Enqueue(line);
        while (_signals.Count > SignalCap) _signals.Dequeue();
    }

    /// <summary>
    /// 信号行在前、真消息在后。诊断只看「有没有这个证据」，不看顺序，也不在乎少量重复；
    /// 把信号放前面是为了即使后面又灌进几十行调用栈，403 那几行也不会再被推出去。
    /// </summary>
    public string Text => string.Join('\n', _signals.Concat(_tail));

    /// <summary>真消息行数（测试用）。</summary>
    public int Count => _tail.Count;
}
