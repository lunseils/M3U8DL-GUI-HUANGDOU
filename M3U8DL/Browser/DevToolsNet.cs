using System.Text;
using System.Text.Json.Nodes;

namespace M3U8DL.Browser;

/// <summary>
/// 一条完整的网络事务，字段对齐 Chrome DevTools「Network」面板与 HAR 1.2。
/// <para>
/// 这里是网络面板的唯一数据源：保留**请求头、响应头、POST 体、响应体、时间线**，
/// 也就是开发者工具里点开某条请求后能看到的全部内容。
/// </para>
/// </summary>
internal sealed class NetEntry
{
    public string Id = "";
    public string Url = "";
    public string Method = "GET";
    /// <summary>CDP 资源类型：Document / XHR / Fetch / Script / Stylesheet / Image / Media / Font / Other。</summary>
    public string Type = "";
    /// <summary>发起该请求的文档地址（iframe 里的请求会指向 iframe 的 URL），用于判断归属页。</summary>
    public string Page = "";
    public string Mime = "";
    public string Protocol = "";
    public int Status;
    public string StatusText = "";
    public bool Failed;
    public string ErrorText = "";
    public bool FromCache;
    public bool FromDiskCache;
    /// <summary>Environment.TickCount64，毫秒。</summary>
    public long StartedMs;
    public long FinishedMs;
    public long EncodedLength = -1;
    public Dictionary<string, string> RequestHeaders { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> ResponseHeaders { get; } = new(StringComparer.OrdinalIgnoreCase);
    public string PostData = "";
    /// <summary>缓存的响应体（已按上限截断）。空串表示没抓到或该类型不缓存。</summary>
    public string Body = "";
    public bool BodyTruncated;
    public int BodyLength;

    public double DurationMs => FinishedMs > 0 && StartedMs > 0 ? FinishedMs - StartedMs : 0;
    public string Time => StartedMs > 0
        ? DateTime.Now.AddMilliseconds(StartedMs - Environment.TickCount64).ToString("HH:mm:ss.fff")
        : "";
}

/// <summary>
/// 网络事务环形缓冲 + 响应体缓存 + HAR 导出。
/// <para>
/// <b>只在 MCP 服务监听时记录</b>：一次页面加载就是几百条，
/// 每条都要抓两次头字典、可能还要取一次响应体，平时没人读的时候纯属白烧 CPU 和内存。
/// </para>
/// <para>
/// <b>为什么独立于 <c>_pending</c></b>：<c>_pending</c> 是嗅探用的在途表，非媒体请求一结束就被删掉，
/// 删掉之后 requestId 也拿不到响应体了。开发者工具需要的是「已经发生过的事」，
/// 生命周期完全不同，混在一起会把嗅探的内存治理搞坏。
/// </para>
/// </summary>
internal sealed class DevToolsNet
{
    /// <summary>保留的事务条数。Chrome 的 Network 面板也是滚动窗口，超出即丢最旧。</summary>
    public const int MaxEntries = 600;

    /// <summary>单条响应体的保留上限（字符）。接口返回的 m3u8 播放列表通常几 KB。</summary>
    public const int MaxBodyChars = 512 * 1024;

    /// <summary>响应体总预算。超过后按最旧优先淘汰，防止长时间浏览把内存吃光。</summary>
    const long BodyBudgetChars = 8L * 1024 * 1024;

    readonly object _gate = new();
    readonly List<NetEntry> _entries = new();
    readonly Dictionary<string, NetEntry> _byId = new(StringComparer.Ordinal);
    long _bodyChars;

    /// <summary>
    /// 是否记录。默认<b>跟随 MCP 服务状态</b>：没人在读的时候记录纯属白烧 CPU 与内存。
    /// 显式设置过（<c>devtools_record</c>）就以显式值为准 —— 那个开关的语义就是「我要它记」。
    /// </summary>
    public bool Enabled
    {
        get => _enabledOverride ?? McpDebugServer.IsRunning;
        set => _enabledOverride = value;
    }

    bool? _enabledOverride;

    public int Count { get { lock (_gate) return _entries.Count; } }

    public void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
            _byId.Clear();
            _bodyChars = 0;
        }
    }

    NetEntry? FindLocked(string id) => _byId.TryGetValue(id, out var e) ? e : null;

    /// <summary>按 requestId 查找或新建。已在表里就直接复用，不重复建。</summary>
    NetEntry GetOrAdd(string id, string url)
    {
        var e = FindLocked(id);
        if (e is not null)
        {
            if (url.Length > 0 && e.Url.Length == 0) e.Url = url;
            return e;
        }
        e = new NetEntry { Id = id, Url = url, StartedMs = Environment.TickCount64 };
        _entries.Add(e);
        _byId[id] = e;
        // 环形淘汰：一次只摘掉最旧的一批，避免每条请求都做一次 List.RemoveAt(0)
        if (_entries.Count > MaxEntries)
        {
            var drop = _entries.Count - MaxEntries;
            for (var i = 0; i < drop; i++)
            {
                var old = _entries[i];
                _byId.Remove(old.Id);
                _bodyChars -= Math.Min(old.Body.Length, MaxBodyChars);
            }
            _entries.RemoveRange(0, drop);
        }
        return e;
    }

    public void OnRequest(string id, string url, string method, string type, string page, string postData)
    {
        if (!Enabled || id.Length == 0) return;
        lock (_gate)
        {
            var e = GetOrAdd(id, url);
            if (method.Length > 0) e.Method = method;
            if (type.Length > 0) e.Type = type;
            if (page.Length > 0) e.Page = page;
            if (postData.Length > 0 && e.PostData.Length == 0)
                e.PostData = postData.Length > 64 * 1024 ? postData[..(64 * 1024)] : postData;
            if (e.StartedMs == 0) e.StartedMs = Environment.TickCount64;
        }
    }

    public void OnExtraHeaders(string id, Dictionary<string, string> headers)
    {
        if (!Enabled || id.Length == 0) return;
        lock (_gate)
        {
            var e = FindLocked(id);
            if (e is null) return;
            foreach (var kv in headers) e.RequestHeaders[kv.Key] = kv.Value;
        }
    }

    public void OnResponse(string id, int status, string statusText, string mime, string protocol,
                           Dictionary<string, string> headers, long encodedLength, bool fromCache, bool fromDiskCache)
    {
        if (!Enabled || id.Length == 0) return;
        lock (_gate)
        {
            var e = GetOrAdd(id, "");
            e.Status = status;
            if (statusText.Length > 0) e.StatusText = statusText;
            if (mime.Length > 0) e.Mime = mime;
            if (protocol.Length > 0) e.Protocol = protocol;
            e.FromCache = fromCache;
            e.FromDiskCache = fromDiskCache;
            if (encodedLength >= 0) e.EncodedLength = encodedLength;
            foreach (var kv in headers) e.ResponseHeaders[kv.Key] = kv.Value;
        }
    }

    public void OnFinished(string id, long encodedLength)
    {
        if (!Enabled || id.Length == 0) return;
        lock (_gate)
        {
            var e = FindLocked(id);
            if (e is null) return;
            e.FinishedMs = Environment.TickCount64;
            if (encodedLength >= 0) e.EncodedLength = encodedLength;
        }
    }

    public void OnFailed(string id, string error)
    {
        if (!Enabled || id.Length == 0) return;
        lock (_gate)
        {
            var e = FindLocked(id);
            if (e is null) return;
            e.Failed = true;
            e.ErrorText = error;
            e.FinishedMs = Environment.TickCount64;
        }
    }

    /// <summary>是否值得缓存响应体。只看能承载文本的 MIME，图片/视频/字体一律不存（体积大且无诊断价值）。</summary>
    public static bool BodyWorthCaching(string mime, string type) =>
        type is "XHR" or "Fetch" or "Document" or "Script" or "Stylesheet" or "Manifest" or "Other"
        && (mime.Length == 0 ||
            mime.Contains("json", StringComparison.OrdinalIgnoreCase) ||
            mime.Contains("html", StringComparison.OrdinalIgnoreCase) ||
            mime.Contains("xml", StringComparison.OrdinalIgnoreCase) ||
            mime.Contains("javascript", StringComparison.OrdinalIgnoreCase) ||
            mime.Contains("ecmascript", StringComparison.OrdinalIgnoreCase) ||
            mime.Contains("mpegurl", StringComparison.OrdinalIgnoreCase) ||
            mime.Contains("text/", StringComparison.OrdinalIgnoreCase));

    public void StoreBody(string id, string body, bool truncated)
    {
        if (!Enabled || id.Length == 0 || body.Length == 0) return;
        lock (_gate)
        {
            var e = FindLocked(id);
            if (e is null || e.Body.Length > 0) return;
            var text = body.Length > MaxBodyChars ? body[..MaxBodyChars] : body;
            e.Body = text;
            e.BodyTruncated = truncated || body.Length > MaxBodyChars;
            e.BodyLength = body.Length;
            _bodyChars += text.Length;
            if (_bodyChars <= BodyBudgetChars) return;
            // 超预算：从最旧的开始丢体（保留事务本身，列表仍然完整）
            foreach (var old in _entries)
            {
                if (_bodyChars <= BodyBudgetChars * 3 / 4) break;
                if (old.Body.Length == 0) continue;
                _bodyChars -= old.Body.Length;
                old.Body = "";
                old.BodyTruncated = true;
            }
        }
    }

    /// <summary>按条数 / 关键词 / 类型 / 失败态过滤，新的在前。</summary>
    public List<NetEntry> Query(int limit, string contains, string type, bool onlyFailed, bool onlyXhr)
    {
        List<NetEntry> all;
        lock (_gate) all = new List<NetEntry>(_entries);
        var q = contains.Trim();
        IEnumerable<NetEntry> seq = all;
        if (q.Length > 0)
            seq = seq.Where(x => x.Url.Contains(q, StringComparison.OrdinalIgnoreCase));
        if (type.Length > 0)
            seq = seq.Where(x => x.Type.Equals(type, StringComparison.OrdinalIgnoreCase));
        if (onlyFailed) seq = seq.Where(x => x.Failed || x.Status is < 200 or >= 400);
        if (onlyXhr) seq = seq.Where(x => x.Type is "XHR" or "Fetch");
        return seq.Reverse().Take(Math.Clamp(limit, 1, MaxEntries)).ToList();
    }

    public NetEntry? Find(string id, string urlKeyword)
    {
        lock (_gate)
        {
            if (id.Length > 0 && _byId.TryGetValue(id, out var hit)) return hit;
            if (urlKeyword.Length == 0) return null;
            for (var i = _entries.Count - 1; i >= 0; i--)
                if (_entries[i].Url.Contains(urlKeyword, StringComparison.OrdinalIgnoreCase))
                    return _entries[i];
            return null;
        }
    }

    /// <summary>导出 HAR 1.2（等价于 DevTools 的「Save all as HAR」）。</summary>
    public string ToHar(string urlFilter, bool includeBodies, out int entryCount)
    {
        List<NetEntry> all;
        lock (_gate) all = new List<NetEntry>(_entries);
        var q = urlFilter.Trim();
        if (q.Length > 0)
            all = all.Where(x => x.Url.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        entryCount = all.Count;

        var entries = new JsonArray();
        foreach (var e in all)
        {
            var started = new DateTimeOffset(
                DateTime.Now.AddMilliseconds(e.StartedMs - Environment.TickCount64)).ToString("o");

            var reqHeaders = new JsonArray();
            foreach (var kv in e.RequestHeaders)
                reqHeaders.Add(new JsonObject { ["name"] = kv.Key, ["value"] = kv.Value });

            var respHeaders = new JsonArray();
            foreach (var kv in e.ResponseHeaders)
                respHeaders.Add(new JsonObject { ["name"] = kv.Key, ["value"] = kv.Value });

            var request = new JsonObject
            {
                ["method"] = e.Method,
                ["url"] = e.Url,
                ["httpVersion"] = e.Protocol.Length > 0 ? e.Protocol : "HTTP/1.1",
                ["headers"] = reqHeaders,
                ["queryString"] = QueryPairs(e.Url),
                ["cookies"] = new JsonArray(),
                ["headersSize"] = -1,
                ["bodySize"] = Encoding.UTF8.GetByteCount(e.PostData),
            };
            if (e.PostData.Length > 0)
                request["postData"] = new JsonObject { ["mimeType"] = MimeOr(e, "application/x-www-form-urlencoded"), ["text"] = e.PostData };

            var content = new JsonObject
            {
                ["size"] = e.BodyLength > 0 ? e.BodyLength : Math.Max(0, e.EncodedLength),
                ["mimeType"] = e.Mime.Length > 0 ? e.Mime : "x-unknown",
            };
            if (includeBodies && e.Body.Length > 0) content["text"] = e.Body;

            entries.Add(new JsonObject
            {
                ["startedDateTime"] = started,
                ["time"] = Math.Max(0, e.DurationMs),
                ["request"] = request,
                ["response"] = new JsonObject
                {
                    ["status"] = e.Status,
                    ["statusText"] = e.StatusText.Length > 0 ? e.StatusText : (e.Failed ? e.ErrorText : ""),
                    ["httpVersion"] = e.Protocol.Length > 0 ? e.Protocol : "HTTP/1.1",
                    ["headers"] = respHeaders,
                    ["cookies"] = new JsonArray(),
                    ["content"] = content,
                    ["redirectURL"] = "",
                    ["headersSize"] = -1,
                    ["bodySize"] = Math.Max(0, e.EncodedLength),
                },
                ["cache"] = new JsonObject(),
                ["timings"] = new JsonObject
                {
                    ["blocked"] = -1, ["dns"] = -1, ["connect"] = -1, ["ssl"] = -1,
                    ["send"] = 0, ["wait"] = Math.Max(0, e.DurationMs), ["receive"] = 0,
                },
                ["_resourceType"] = e.Type,
                ["_page"] = e.Page,
            });
        }

        return new JsonObject
        {
            ["log"] = new JsonObject
            {
                ["version"] = "1.2",
                ["creator"] = new JsonObject { ["name"] = "M3U8DL DevTools MCP", ["version"] = "1.0" },
                ["entries"] = entries,
            },
        }.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = false });
    }

    static string MimeOr(NetEntry e, string fallback)
    {
        var ct = e.RequestHeaders.TryGetValue("content-type", out var v) ? v : "";
        return ct.Length > 0 ? ct : fallback;
    }

    static JsonArray QueryPairs(string url)
    {
        var arr = new JsonArray();
        try
        {
            var u = new Uri(url);
            var q = u.Query.TrimStart('?');
            if (q.Length == 0) return arr;
            foreach (var pair in q.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = pair.IndexOf('=');
                arr.Add(new JsonObject
                {
                    ["name"] = eq < 0 ? pair : pair[..eq],
                    ["value"] = eq < 0 ? "" : Uri.UnescapeDataString(pair[(eq + 1)..]),
                });
            }
        }
        catch { }
        return arr;
    }
}
