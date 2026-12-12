using System.Text;
using System.Text.Json;

namespace M3U8DL.Browser;

/// <summary>一条控制台记录（含未捕获异常）。对应 DevTools「Console」面板的一行。</summary>
internal sealed record ConsoleEntry(
    string At, string Kind, string Text, string Url, int Line, string Stack);

/// <summary>
/// 控制台与运行时异常环形缓冲，对应 Chrome DevTools 的 Console 面板。
/// <para>
/// <b>为什么必须有</b>：短剧站的播放器初始化失败、鉴权接口 401、CORS 拒绝，全部只出现在
/// 控制台里 —— 页面看上去正常，播放器就是不播。以前排查这类问题只能靠用户截图开发者工具，
/// AI 侧完全看不到。这里把 <c>Runtime.consoleAPICalled</c> 与 <c>Runtime.exceptionThrown</c>
/// 直接落到内存环形表，MCP 一条命令就能读到错误原文与堆栈。
/// </para>
/// </summary>
internal sealed class DevToolsConsole
{
    public const int MaxEntries = 500;

    readonly object _gate = new();
    readonly List<ConsoleEntry> _entries = new();

    /// <summary>
    /// 是否记录。与 <see cref="DevToolsNet"/> 同一策略：默认跟随 MCP 服务状态，
    /// 显式开关（<c>devtools_record</c>）后才以显式值为准。
    /// </summary>
    public bool Enabled
    {
        get => _enabledOverride ?? McpDebugServer.IsRunning;
        set => _enabledOverride = value;
    }

    bool? _enabledOverride;

    public int Count { get { lock (_gate) return _entries.Count; } }

    public void Clear() { lock (_gate) _entries.Clear(); }

    public void Add(string kind, string text, string url, int line, string stack)
    {
        if (!Enabled) return;
        var at = DateTime.Now.ToString("HH:mm:ss.fff");
        lock (_gate)
        {
            _entries.Add(new ConsoleEntry(at, kind, Clip(text, 8000), url, line, Clip(stack, 4000)));
            if (_entries.Count > MaxEntries) _entries.RemoveRange(0, _entries.Count - MaxEntries);
        }
    }

    /// <summary>按级别过滤，新的在前。level 为空表示全部；error 包含 exception。</summary>
    public List<ConsoleEntry> Query(int limit, string level, bool withExceptions)
    {
        List<ConsoleEntry> all;
        lock (_gate) all = new List<ConsoleEntry>(_entries);
        var lv = level.Trim().ToLowerInvariant();
        IEnumerable<ConsoleEntry> seq = all;
        if (lv.Length > 0)
        {
            seq = lv switch
            {
                "error" => seq.Where(x => x.Kind is "error" or "exception"),
                "warn" or "warning" => seq.Where(x => x.Kind is "warn" or "warning"),
                _ => seq.Where(x => x.Kind.Equals(lv, StringComparison.OrdinalIgnoreCase)),
            };
        }
        if (!withExceptions) seq = seq.Where(x => x.Kind != "exception");
        return seq.Reverse().Take(Math.Clamp(limit, 1, MaxEntries)).ToList();
    }

    /// <summary>把一条 <c>Runtime.consoleAPICalled</c> 的原始 JSON 转成可读文本。</summary>
    public void AddConsoleEvent(JsonElement root)
    {
        var kind = Prop(root, "type").ValueKind == JsonValueKind.String
            ? Prop(root, "type").GetString() ?? "log" : "log";
        var sb = new StringBuilder();
        var args = Prop(root, "args");
        if (args.ValueKind == JsonValueKind.Array)
        {
            var first = true;
            foreach (var a in args.EnumerateArray())
            {
                if (!first) sb.Append(' ');
                first = false;
                sb.Append(ArgText(a));
            }
        }
        var (url, line) = FrameOf(root);
        Add(kind, sb.ToString(), url, line, StackOf(root));
    }

    /// <summary>把一条 <c>Runtime.exceptionThrown</c> 转成可读文本（含堆栈）。</summary>
    public void AddExceptionEvent(JsonElement root)
    {
        var details = Prop(root, "exceptionDetails");
        var text = Str(details, "text");
        var desc = Str(Prop(details, "exception"), "description");
        var body = desc.Length > 0 ? desc : text;
        if (body.Length == 0) body = "(未知异常)";
        var url = Str(details, "url");
        var lineEl = Prop(details, "lineNumber");
        var line = lineEl.ValueKind == JsonValueKind.Number && lineEl.TryGetInt32(out var n) ? n + 1 : 0;
        Add("exception", body, url, line, StackOf(details));
    }

    static string ArgText(JsonElement a)
    {
        var t = Str(a, "type");
        if (a.ValueKind == JsonValueKind.Object)
        {
            if (a.TryGetProperty("value", out var v))
            {
                return v.ValueKind switch
                {
                    JsonValueKind.String => v.GetString() ?? "",
                    JsonValueKind.Null => "null",
                    JsonValueKind.True => "true",
                    JsonValueKind.False => "false",
                    _ => v.ToString(),
                };
            }
            var d = Str(a, "description");
            if (d.Length > 0) return d;
            var cls = Str(a, "className");
            if (cls.Length > 0) return cls;
        }
        return t.Length > 0 ? t : "";
    }

    static (string Url, int Line) FrameOf(JsonElement root)
    {
        var st = Prop(root, "stackTrace");
        var frames = Prop(st, "callFrames");
        if (frames.ValueKind == JsonValueKind.Array && frames.GetArrayLength() > 0)
        {
            var f = frames[0];
            var ln = Prop(f, "lineNumber");
            var line = ln.ValueKind == JsonValueKind.Number && ln.TryGetInt32(out var n) ? n + 1 : 0;
            return (Str(f, "url"), line);
        }
        return ("", 0);
    }

    static string StackOf(JsonElement root)
    {
        var st = Prop(root, "stackTrace");
        var frames = Prop(st, "callFrames");
        if (frames.ValueKind != JsonValueKind.Array) return "";
        var sb = new StringBuilder();
        foreach (var f in frames.EnumerateArray())
        {
            var fn = Str(f, "functionName");
            var url = Str(f, "url");
            var ln = Prop(f, "lineNumber");
            var line = ln.ValueKind == JsonValueKind.Number && ln.TryGetInt32(out var n) ? n + 1 : 0;
            if (url.Length == 0 && fn.Length == 0) continue;
            sb.Append("at ").Append(fn.Length > 0 ? fn : "(anonymous)").Append(" (")
              .Append(url).Append(':').Append(line).Append(")\n");
            if (sb.Length > 3000) break;
        }
        return sb.ToString();
    }

    static JsonElement Prop(JsonElement el, string name)
        => el.ValueKind == JsonValueKind.Object && el.TryGetProperty(name, out var v) ? v : default;

    static string Str(JsonElement el, string name)
    {
        var v = Prop(el, name);
        return v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    }

    static string Clip(string s, int max) => s.Length <= max ? s : s[..max] + "…";
}
