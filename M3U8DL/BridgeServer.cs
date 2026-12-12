using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace M3U8DL;

/// <summary>
/// 一次推送的内容：任务行 + 插件附带的上下文（剧名、总集数）。
/// 有了 total，程序才能把逐条推送聚合成「《剧名》共 N 集」这一条通知，而不是每集刷一行。
/// </summary>
internal readonly record struct BridgePush(string Text, string Title, int Total);

/// <summary>
/// 浏览器插件 → 本程序的任务接收端。
///
/// 为什么不用 <see cref="HttpListener"/>：Windows 上它走 http.sys，绑定 <c>http://127.0.0.1:port/</c>
/// 在非管理员账号下要先 netsh urlacl，否则直接 503。用 TcpListener 自己解最简 HTTP 就没有这个门槛。
///
/// 安全边界（不指望这个端口做鉴权，只挡住“任意网页顺手塞任务”）：
/// <list type="bullet">
///   <item>只绑 127.0.0.1，不监听 0.0.0.0；</item>
///   <item>校验 Origin：只认扩展来源（chrome-extension:// / moz-extension://）与真正的回环地址，
///          任何公网域名一律 403 —— 否则一个普通网页就能往队列里塞任务；</item>
///   <item>请求体上限 256 KB、头部上限 8 KB、单连接 5 秒超时；</item>
///   <item>只认 GET /ping、POST /tasks、OPTIONS，其余 404。</item>
/// </list>
/// </summary>
internal sealed class BridgeServer : IDisposable
{
    public const int DefaultPort = 18923;

    /// <summary>中文按原样输出。默认编码器会把「已在队列中」写成 \u5DF2\u5728…，插件里没法看。</summary>
    static readonly JsonSerializerOptions JsonOpts = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
    const int PortSpan = 10;
    const int MaxHead = 8 * 1024;
    // 任务行现在是 name#url#完整请求，一条可能带几十个请求头；一次推 100+ 集时
    // 256KB 会被截断（表现是最后几集静默丢失）。1MB 足够，仍能挡住恶意大包。
    const int MaxBody = 1024 * 1024;
    const int IoTimeoutMs = 5000;

    readonly Func<BridgePush, (int Added, List<string> Skipped)> _ingest;
    readonly Action<string> _detail;
    readonly CancellationTokenSource _cts = new();
    /// <summary>
    /// 连接处理上限。旧实现每条连接都 Task.Run 且无上限：本机任意进程（或带缺陷的脚本）
    /// 建上千连接，每个持有 1 MB body 缓冲与 10 秒 I/O 窗口，线程与内存线性上涨。
    /// 饱和时直接拒绝，不排队 —— 排队的连接同样占着 socket 与缓冲。
    /// </summary>
    readonly SemaphoreSlim _connSlots = new(32, 32);

    TcpListener? _listener;
    Task? _loop;

    public int Port { get; private set; }
    public bool Running => Port > 0;

    /// <param name="ingest">把推送内容（任务行 + 剧名/集数）交给主窗体入队（内部会切到 UI 线程）。</param>
    /// <param name="detail">详细日志（只写文件）。</param>
    public BridgeServer(Func<BridgePush, (int Added, List<string> Skipped)> ingest, Action<string>? detail = null)
    {
        _ingest = ingest;
        _detail = detail ?? (_ => { });
    }

    /// <summary>从 preferred 起逐个端口尝试，返回实际端口；全部失败返回 0（不抛，调用方只提示）。</summary>
    public int Start(int preferred = DefaultPort)
    {
        if (Running) return Port;
        for (var port = preferred; port < preferred + PortSpan; port++)
        {
            var listener = new TcpListener(IPAddress.Loopback, port);
            try
            {
                listener.Start(8);
            }
            catch (SocketException)
            {
                try { listener.Stop(); } catch { }
                continue; // 端口被占，试下一个
            }
            _listener = listener;
            Port = port;
            _loop = Task.Run(() => AcceptLoopAsync(listener, _cts.Token));
            _detail($"插件接收端已监听 http://127.0.0.1:{port}/");
            return port;
        }
        _detail($"插件接收端启动失败：{preferred}~{preferred + PortSpan - 1} 全部被占用");
        return 0;
    }

    public void Stop()
    {
        try { _cts.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        _listener = null;
        Port = 0;
        _detail("插件接收端已停止");
    }

    async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) { continue; }

            // 单连接互不影响：某个坏请求不能拖垮整个接收端
            if (!_connSlots.Wait(0))
            {
                // 饱和时立刻断开：客户端的 fetch 会失败并重试，比排队把内存耗光更可控
                try { client.Dispose(); } catch { }
                continue;
            }
            _ = Task.Run(async () =>
            {
                try { await HandleAsync(client, ct).ConfigureAwait(false); }
                finally { try { _connSlots.Release(); } catch (ObjectDisposedException) { } }
            }, CancellationToken.None);
        }
    }

    async Task HandleAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                client.ReceiveTimeout = IoTimeoutMs;
                client.SendTimeout = IoTimeoutMs;
                using var stream = client.GetStream();

                // 读写单独设超时：半个请求卡住的连接不能一直挂着 worker。
                // 入队（ingest）不在此列 —— 它要等 UI 线程，可能比 5 秒长，用调用方的 ct。
                using var ioCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                ioCts.CancelAfter(IoTimeoutMs * 2);
                var io = ioCts.Token;

                var (head, leftover) = await ReadHeadAsync(stream, io).ConfigureAwait(false);
                if (head is null) return;

                var lines = head.Split("\r\n", StringSplitOptions.None);
                var requestLine = lines[0].Split(' ');
                if (requestLine.Length < 3) return;
                var method = requestLine[0].ToUpperInvariant();
                var path = requestLine[1].Split('?')[0];
                var headers = ParseHeaders(lines);
                var contentLength = int.TryParse(headers.GetValueOrDefault("content-length", "0"), out var cl) ? cl : 0;

                var origin = headers.GetValueOrDefault("origin", "");
                var allowOrigin = OriginAllowed(origin) ? origin : null;
                if (allowOrigin is null && origin.Length > 0)
                {
                    _detail($"拒绝来源不是扩展的请求：Origin={origin}");
                    // 不排空就直接 close，客户端还在写 body，收到的是连接重置而不是 403
                    await DrainAsync(stream, contentLength, leftover.Length, io).ConfigureAwait(false);
                    await WriteAsync(stream, 403, """{"ok":false,"error":"origin not allowed"}""", null, io);
                    return;
                }

                if (method == "OPTIONS")
                {
                    await WriteAsync(stream, 204, "", allowOrigin, io);
                    return;
                }

                if (method == "GET" && path.Equals("/ping", StringComparison.OrdinalIgnoreCase))
                {
                    var json = JsonSerializer.Serialize(new
                    {
                        ok = true,
                        app = "M3U8DL",
                        port = Port,
                        version = typeof(BridgeServer).Assembly.GetName().Version?.ToString() ?? "",
                    }, JsonOpts);
                    await WriteAsync(stream, 200, json, allowOrigin, io);
                    return;
                }

                if (method == "POST" && path.Equals("/tasks", StringComparison.OrdinalIgnoreCase))
                {
                    var len = contentLength;
                    if (len <= 0 || len > MaxBody)
                    {
                        // 与 403/404 保持一致：先排空再回状态码，否则客户端还在写 body 时连接被关，
                        // 它收到的是连接重置（RST），拿不到 413，插件侧只能报「推送失败」。
                        await DrainAsync(stream, contentLength, leftover.Length, io).ConfigureAwait(false);
                        await WriteAsync(stream, 413, """{"ok":false,"error":"bad length"}""", allowOrigin, io);
                        return;
                    }

                    var body = new byte[len];
                    var read = 0;
                    // 读头时多读进来的 body 字节先落进缓冲区，否则那段字节已经被消耗掉，
                    // 下面再从 socket 读就永远等不到（表现是请求卡到超时）
                    if (leftover.Length > 0)
                    {
                        read = Math.Min(leftover.Length, len);
                        Buffer.BlockCopy(leftover, 0, body, 0, read);
                    }
                    var complete = true;
                    while (read < len)
                    {
                        // 用 io：body 传输同样要有上限，不能靠不限时的 ct 让慢客户端占住连接
                        var n = await stream.ReadAsync(body.AsMemory(read, len - read), io).ConfigureAwait(false);
                        if (n <= 0) { complete = false; break; }
                        read += n;
                    }
                    if (!complete)
                    {
                        // 旧实现直接拿半截缓冲去解析：Content-Length 声明 4 KB、实收 2 KB 时，
                        // 后 2 KB 是 byte[] 的默认零值，按 UTF-8 解出 \0 后仍能切出一条「任务行」，
                        // 于是队列里出现 URL 被截断的任务，失败原因却是 404/超时，根本查不到传输问题。
                        _detail($"请求体不完整：Content-Length={len}，实收={read}，已拒绝入队");
                        await WriteAsync(stream, 400, """{"ok":false,"error":"incomplete body"}""", allowOrigin, io);
                        return;
                    }
                    var text = Encoding.UTF8.GetString(body, 0, read);
                    var push = ParseBody(text, headers.GetValueOrDefault("content-type", ""));

                    var (added, skipped) = _ingest(push);
                    _detail($"收到插件推送：新增 {added}，跳过 {skipped.Count}"
                            + (push.Title.Length > 0 ? $"，剧名《{push.Title}》，共 {push.Total} 集" : ""));
                    var json = JsonSerializer.Serialize(new { ok = true, added, skipped }, JsonOpts);
                    await WriteAsync(stream, 200, json, allowOrigin, io);
                    return;
                }

                await DrainAsync(stream, contentLength, leftover.Length, io).ConfigureAwait(false);
                await WriteAsync(stream, 404, """{"ok":false,"error":"not found"}""", allowOrigin, io);
            }
            catch (OperationCanceledException)
            {
                _detail("插件接收端：连接超时或程序退出，已断开");
            }
            catch (Exception e)
            {
                _detail($"插件接收端处理异常：{e.GetType().Name} {e.Message}");
            }
        }
    }

    /// <summary>
    /// 把请求体读掉丢弃。拒绝请求前必须做：否则客户端写一半时连接被关，看到的是 RST 而不是我们的状态码。
    /// <paramref name="alreadyRead"/> 是读头时顺带读进来的 body 字节数 —— 这段已经在内存里了，
    /// 若仍按 contentLength 全额去 socket 上等，会一直等到超时（客户端body早发完了）。
    /// </summary>
    static async Task DrainAsync(NetworkStream stream, int len, int alreadyRead, CancellationToken ct)
    {
        if (len <= 0) return;
        var buf = new byte[8192];
        var left = Math.Min(len, MaxBody) - Math.Min(Math.Max(alreadyRead, 0), len);
        if (left <= 0) return;
        try
        {
            while (left > 0)
            {
                var n = await stream.ReadAsync(buf.AsMemory(0, Math.Min(buf.Length, left)), ct).ConfigureAwait(false);
                if (n <= 0) break;
                left -= n;
            }
        }
        catch { /* 排空失败无所谓，连接马上关 */ }
    }

    /// <summary>
    /// 读请求头；返回 null 表示连接是空的/超长/超时，直接丢弃。
    /// 第二个返回值是「读头时顺带读进来的 body 字节」—— 必须交回调用方，不能丢。
    /// </summary>
    static async Task<(string? Head, byte[] Left)> ReadHeadAsync(NetworkStream stream, CancellationToken ct)
    {
        var buf = new byte[MaxHead];
        var len = 0;
        while (len < buf.Length)
        {
            // 整块读，不再一个字节一次 ReadAsync：原来读满 8KB 头要 8000 次系统调用，
            // 插件逐集推送时每个请求都白付一遍这个开销。
            var n = await stream.ReadAsync(buf.AsMemory(len, buf.Length - len), ct).ConfigureAwait(false);
            if (n <= 0) return (null, []);
            // 头结束符可能跨块，回退 3 字节重新扫，避免漏判
            var scanFrom = Math.Max(0, len - 3);
            len += n;
            var idx = buf.AsSpan(scanFrom, len - scanFrom).IndexOf("\r\n\r\n"u8);
            if (idx >= 0)
            {
                var headEnd = scanFrom + idx;
                var rest = len - (headEnd + 4);
                var left = rest > 0 ? buf.AsSpan(headEnd + 4, rest).ToArray() : [];
                return (Encoding.ASCII.GetString(buf, 0, headEnd), left);
            }
        }
        return (null, []);
    }

    static Dictionary<string, string> ParseHeaders(string[] lines)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; i < lines.Length; i++)
        {
            var idx = lines[i].IndexOf(':');
            if (idx <= 0) continue;
            var k = lines[i][..idx].Trim();
            if (k.Length > 0) map[k] = lines[i][(idx + 1)..].Trim();
        }
        return map;
    }

    /// <summary>
    /// 来源校验：扩展来源 + 真正的回环地址；空 Origin（curl/PowerShell）放行，方便排查。
    /// </summary>
    /// <remarks>
    /// 旧实现用 <c>StartsWith("http://localhost")</c> 做前缀匹配，<c>http://localhost.evil.com</c>、
    /// <c>http://127.0.0.1.evil.com</c> 都能命中 —— 一个普通网页就能往本机队列塞任务。
    /// 这里改成「解析成 Uri 后判 IsLoopback」，不做任何域名前后缀推断。
    /// </remarks>
    static bool OriginAllowed(string origin)
    {
        // 空 Origin 意味着「不是浏览器发起的」，与网页跨源是两件事，保留给命令行排查
        if (origin.Length == 0) return true;

        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)) return false;

        if (uri.Scheme.Equals("chrome-extension", StringComparison.OrdinalIgnoreCase) ||
            uri.Scheme.Equals("moz-extension", StringComparison.OrdinalIgnoreCase))
            return true;

        if (!uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return false;

        return uri.IsLoopback;
    }

    /// <summary>
    /// body 既接受纯文本（一行一条 7 字段），也接受
    /// <c>{"title":"剧名","total":8,"lines":[...]}</c> / <c>{"text":"..."}</c>。
    /// 插件批量抓取时用 JSON 带上剧名与总集数 —— 程序据此把逐条推送聚合成一条通知。
    /// 单条手动推送仍用纯文本（text/plain 属于 CORS 简单请求，不触发预检，省一次往返）。
    /// </summary>
    static BridgePush ParseBody(string body, string contentType)
    {
        if (contentType.Contains("json", StringComparison.OrdinalIgnoreCase) ||
            body.TrimStart().StartsWith('{'))
        {
            try
            {
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;

                var title = "";
                if (root.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String)
                    title = (t.GetString() ?? "").Trim();

                var total = 0;
                if (root.TryGetProperty("total", out var n) && n.ValueKind == JsonValueKind.Number)
                    n.TryGetInt32(out total);

                if (root.TryGetProperty("text", out var txt) && txt.ValueKind == JsonValueKind.String)
                    return new BridgePush(txt.GetString() ?? "", title, total);

                if (root.TryGetProperty("lines", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    // 非字符串元素（插件版本不一致时可能塞进对象）直接跳过：
                    // 原来 .GetString() 遇到非字符串会抛 InvalidOperationException，
                    // 它不在下面的 catch 里，整个请求会被当成异常丢掉
                    var parts = arr.EnumerateArray()
                                   .Where(e => e.ValueKind == JsonValueKind.String)
                                   .Select(e => e.GetString() ?? "")
                                   .ToList();
                    return new BridgePush(string.Join('\n', parts), title, total);
                }
            }
            catch (JsonException) { }
            catch (InvalidOperationException) { }
        }
        return new BridgePush(body, "", 0);
    }

    static async Task WriteAsync(NetworkStream stream, int status, string json, string? allowOrigin, CancellationToken ct)
    {
        var body = Encoding.UTF8.GetBytes(json);
        var sb = new StringBuilder();
        sb.Append("HTTP/1.1 ").Append(status).Append(' ').Append(status switch
        {
            200 => "OK",
            204 => "No Content",
            400 => "Bad Request",
            403 => "Forbidden",
            404 => "Not Found",
            413 => "Payload Too Large",
            _ => "OK",
        }).Append("\r\n");
        if (status != 204)
        {
            sb.Append("Content-Type: application/json; charset=utf-8\r\n");
            sb.Append("Content-Length: ").Append(body.Length).Append("\r\n");
        }
        // 只有「确实是浏览器扩展 / 回环页面」时才回 CORS 头。
        // 旧实现无条件写 `Access-Control-Allow-Origin: null`（Origin 为空时），
        // 那是一份既无用又不规范的头；真正的扩展请求一定带 Origin，不需要兜底值。
        if (!string.IsNullOrEmpty(allowOrigin))
            sb.Append("Access-Control-Allow-Origin: ").Append(allowOrigin).Append("\r\n");
        sb.Append("Access-Control-Allow-Methods: GET, POST, OPTIONS\r\n");
        sb.Append("Access-Control-Allow-Headers: Content-Type\r\n");
        // Chrome 121+ 的 Private Network Access：扩展页面访问 127.0.0.1 会先发预检，
        // 不回这个头请求会被直接拦掉（表现为 fetch 失败、没有任何响应）
        sb.Append("Access-Control-Allow-Private-Network: true\r\n");
        sb.Append("Access-Control-Max-Age: 600\r\n");
        sb.Append("Cache-Control: no-store\r\n");
        sb.Append("Connection: close\r\n\r\n");

        var head = Encoding.ASCII.GetBytes(sb.ToString());
        await stream.WriteAsync(head, ct).ConfigureAwait(false);
        if (status != 204 && body.Length > 0)
            await stream.WriteAsync(body, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    public void Dispose()
    {
        Stop();
        try { _cts.Dispose(); } catch { }
        try { _connSlots.Dispose(); } catch { }
    }
}
