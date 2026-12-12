using System.Text;

namespace M3U8DL.Browser;

/// <summary>分析日志级别。数值越大越严重，界面筛选按「级别 ≥ 所选」过滤。</summary>
internal enum LogLevel
{
    Debug = 0,
    Info = 1,
    Hit = 2,
    Warn = 3,
    Error = 4,
}

/// <summary>一条分析日志。Line 是给界面和导出文件共用的单行格式。</summary>
internal sealed record AnalysisLogEntry(DateTime Time, LogLevel Level, string Category, string Message, bool Key = false)
{
    public string Label => Level switch
    {
        LogLevel.Debug => "调试",
        LogLevel.Info => "信息",
        LogLevel.Hit => "命中",
        LogLevel.Warn => "警告",
        _ => "错误",
    };

    /// <summary>
    /// 这条日志要不要出现在<b>用户看到的</b>日志面板里。
    /// <para>
    /// 需求：界面日志只显示关键信息，详细过程（每个请求、每集耗时、每次判重）留给
    /// MCP 的 <c>get_log</c> 读取。判据只有两条：显式标记的关键节点（<see cref="AnalysisLog.Key"/>），
    /// 以及警告 / 错误（用户必须知道出事了）。
    /// </para>
    /// </summary>
    public bool UserVisible => Key || Level >= LogLevel.Warn;

    public string Line => $"[{Time:HH:mm:ss.fff}] [{Label,-2}] [{Category}] {Message}";
}

/// <summary>
/// 内置浏览器的一键分析日志：线程安全、环形有界（默认 2000 条）、支持按级别导出。
/// 与下载器的文件日志完全独立，只记录浏览器分析过程，便于定位「为什么没抓到流」。
/// </summary>
internal sealed class AnalysisLog
{
    public const int DefaultCapacity = 2000;
    const int MaxMessageLength = 1200;

    readonly object _gate = new();
    readonly Queue<AnalysisLogEntry> _items = new();
    readonly int _capacity;

    public event Action<AnalysisLogEntry>? EntryAdded;

    public AnalysisLog(int capacity = DefaultCapacity)
        => _capacity = Math.Max(1, capacity);

    public int Count { get { lock (_gate) return _items.Count; } }

    public AnalysisLogEntry Add(LogLevel level, string category, string message)
        => Add(level, category, message, key: false);

    AnalysisLogEntry Add(LogLevel level, string category, string message, bool key)
    {
        var entry = new AnalysisLogEntry(DateTime.Now, level, OneLine(category),
                                         OneLine(message, MaxMessageLength), key);
        lock (_gate)
        {
            _items.Enqueue(entry);
            while (_items.Count > _capacity) _items.Dequeue();
        }
        EntryAdded?.Invoke(entry);   // 锁外回调，避免界面重入时死锁
        return entry;
    }

    public void Debug(string category, string message) => Add(LogLevel.Debug, category, message);
    public void Info(string category, string message) => Add(LogLevel.Info, category, message);
    public void Hit(string category, string message) => Add(LogLevel.Hit, category, message);
    public void Warn(string category, string message) => Add(LogLevel.Warn, category, message);
    public void Error(string category, string message) => Add(LogLevel.Error, category, message);

    /// <summary>
    /// 关键信息：写进日志表（MCP 也能读到），并<b>一定会显示在界面日志面板</b>。
    /// <para>
    /// 用途是「用户需要知道的那几行」：开始 / 剧名与总集数 / 接口命中 / 预取结果 /
    /// 校验结论 / 缺哪几集 / 补漏结果。其余 <see cref="Info"/> 属于详细过程，只在 MCP 里看。
    /// </para>
    /// </summary>
    public void Key(string category, string message) => Add(LogLevel.Info, category, message, key: true);

    public IReadOnlyList<AnalysisLogEntry> Snapshot(LogLevel min = LogLevel.Debug, bool keyOnly = false)
    {
        lock (_gate)
            return _items
                .Where(x => x.Level >= min && (!keyOnly || x.UserVisible))
                .ToList();
    }

    /// <summary>按当前筛选输出为文本，供界面回填与导出复用。</summary>
    public string Text(LogLevel min = LogLevel.Debug, bool keyOnly = false)
        => string.Join(Environment.NewLine, Snapshot(min, keyOnly).Select(x => x.Line));

    public void Export(string path, LogLevel min = LogLevel.Debug, bool keyOnly = false)
    {
        // 只取一次快照：以前 AppendLine 里 Snapshot().Count 和 Text() 里的 Snapshot 各取一遍，
        // 导出 2000 条时要复制两次整表（并且两次之间日志还可能变，行数对不上）。
        var items = Snapshot(min, keyOnly);
        var sb = new StringBuilder();
        sb.AppendLine($"内置浏览器 · 一键分析日志");
        sb.AppendLine($"导出时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}    条数：{items.Count}");
        sb.AppendLine(new string('-', 72));
        foreach (var e in items) sb.AppendLine(e.Line);
        File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
    }

    public void Clear()
    {
        lock (_gate) _items.Clear();
    }

    /// <summary>日志必须是一行一条，否则界面和导出都会错位。</summary>
    internal static string OneLine(string? text, int max = 200)
    {
        var s = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n')
                            .Replace('\n', ' ').Replace('\t', ' ').Trim();
        return s.Length <= max ? s : s[..max] + "…";
    }
}
