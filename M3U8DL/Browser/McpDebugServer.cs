using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Forms;

namespace M3U8DL.Browser;

/// <summary>
/// 本机 MCP 调试服务（Streamable HTTP / JSON-RPC 2.0）。
/// 只监听 127.0.0.1，把内置浏览器的分析状态、嗅探结果与日志暴露给 AI 工具直接读取，
/// 便于「抓不到流」时不用手工导出日志、直接连上来查。
/// <para>
/// <b>安全边界</b>：这几个工具能执行页面表达式、能导航、能触发站点脚本，等于一个
/// 「任意网页操控本机浏览器」的入口。只绑回环地址并不够 —— 用户浏览器里任意一个标签页
/// 都能 POST 到 127.0.0.1。所以还加了三条，任何一条不过就 403：
/// <list type="bullet">
///   <item><b>Host 必须是回环</b>：挡住 DNS rebinding（攻击者域名解析到 127.0.0.1 时，
///         Host 头仍是他的域名）；</item>
///   <item><b>Origin 必须是回环或扩展</b>：真正的 MCP 客户端（本地进程）不发 Origin，
///         会被放行；网页发的 Origin 是公网域名，一律拒绝；</item>
///   <item><b>不回 <c>Access-Control-Allow-Origin: *</c></b>：以前那个星号让任意站点都能
///         读到响应，等于把本机浏览器的登录态一起交出去。</item>
/// </list>
/// </para>
/// </summary>
internal static partial class McpDebugServer
{
    /// <summary>默认端口。可在设置里改（存 settings.json 的 McpPort）。</summary>
    public const int DefaultPort = 18924;

    /// <summary>请求体上限。MCP 客户端发的都是小 JSON；没有上限时一个本机进程就能把内存打满。</summary>
    const int MaxBody = 1024 * 1024;

    /// <summary>并发处理上限：每条请求都会占一个线程与一段缓冲，不能无限接。</summary>
    static readonly SemaphoreSlim Slots = new(16, 16);

    static int _port = DefaultPort;
    static HttpListener? _listener;
    static CancellationTokenSource? _cts;
    static BrowserSession? _session;
    static readonly object Gate = new();

    /// <summary>当前（或即将使用的）端口。</summary>
    public static int Port => _port;

    public static string Endpoint => $"http://127.0.0.1:{_port}/mcp";
    public static bool IsRunning => _listener is { IsListening: true };

    static BrowserSession? Current { get { lock (Gate) return _session; } }

    /// <summary>内置浏览器会话就绪 / 关闭时挂接（MCP 工具读的就是它）。</summary>
    public static void Attach(BrowserSession session) { lock (Gate) _session = session; }

    public static void Detach(BrowserSession session)
    {
        lock (Gate) { if (ReferenceEquals(_session, session)) _session = null; }
    }

    /// <summary>开始监听。端口与当前监听不一致时会先停掉旧的，保证设置里改端口即时生效。</summary>
    public static void Start(int port = 0)
    {
        if (port > 0) _port = port;
        if (IsRunning)
        {
            if (_listener is not null && _listener.Prefixes.Count > 0 &&
                _listener.Prefixes.First().Contains($":{_port}/", StringComparison.Ordinal)) return;
            Stop();
        }
        try
        {
            var listener = new HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{_port}/");
            listener.Start();
            var cts = new CancellationTokenSource();
            _listener = listener;
            _cts = cts;
            _ = Task.Run(() => LoopAsync(listener, cts.Token));
        }
        catch
        {
            // 端口被占 / 系统拒绝监听都不影响主程序；内置浏览器照常可用
            _listener = null;
        }
    }

    public static void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); _listener?.Close(); } catch { }
        _listener = null;
        _cts = null;
    }

    static async Task LoopAsync(HttpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try { ctx = await listener.GetContextAsync(); }
            catch { break; }
            if (!Slots.Wait(0))
            {
                // 饱和时立刻回 503：排队同样占着连接与缓冲，而 MCP 客户端会自己重试
                try { ctx.Response.StatusCode = 503; ctx.Response.Close(); } catch { }
                continue;
            }
            _ = Task.Run(async () =>
            {
                try { await HandleAsync(ctx); }
                finally { try { Slots.Release(); } catch (ObjectDisposedException) { } }
            });
        }
    }

    /// <summary>Host 必须是回环（含端口）。DNS rebinding 的 Host 是攻击者域名，会在这里被挡下。</summary>
    static bool HostAllowed(string? host)
    {
        if (string.IsNullOrEmpty(host)) return false;
        var name = host;
        var colon = name.LastIndexOf(':');
        if (colon > 0 && !name.EndsWith(']')) name = name[..colon];
        return name.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("[::1]", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 只有「不是浏览器发起的」（无 Origin）或「来源是回环 / 扩展」才放行。
    /// 与 <see cref="global::M3U8DL.BridgeServer"/> 用同一条判定原则：解析成 Uri 判 IsLoopback，
    /// 不做任何域名前后缀推断（<c>127.0.0.1.evil.com</c> 这类前缀匹配是典型的绕过口子）。
    /// </summary>
    static bool OriginAllowed(string? origin)
    {
        if (string.IsNullOrEmpty(origin)) return true;   // 本地进程 / curl，不是网页

        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme.Equals("chrome-extension", StringComparison.OrdinalIgnoreCase) ||
            uri.Scheme.Equals("moz-extension", StringComparison.OrdinalIgnoreCase))
            return true;
        if (!uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return false;
        return uri.IsLoopback;
    }

    static async Task HandleAsync(HttpListenerContext ctx)
    {
        var res = ctx.Response;
        var origin = ctx.Request.Headers["Origin"];
        var allowedOrigin = OriginAllowed(origin);
        // 只对「允许的来源」回显 CORS 头；不再用 * —— 网页拿不到响应就读不到浏览器状态
        if (allowedOrigin && !string.IsNullOrEmpty(origin))
        {
            res.AddHeader("Access-Control-Allow-Origin", origin);
            res.AddHeader("Vary", "Origin");
            res.AddHeader("Access-Control-Allow-Headers", "Content-Type");
            res.AddHeader("Access-Control-Allow-Methods", "POST, OPTIONS");
        }
        try
        {
            if (!allowedOrigin || !HostAllowed(ctx.Request.Headers["Host"]))
            {
                res.StatusCode = 403;
                await WriteJson(res, """{"jsonrpc":"2.0","error":{"code":-32000,"message":"forbidden"}}""");
                return;
            }

            var path = ctx.Request.Url?.AbsolutePath ?? "";
            if (path is not ("/mcp" or "/mcp/")) { res.StatusCode = 404; return; }
            if (ctx.Request.HttpMethod == "OPTIONS") { res.StatusCode = 204; return; }
            if (ctx.Request.HttpMethod != "POST") { res.StatusCode = 405; return; }
            if (ctx.Request.ContentLength64 > MaxBody) { res.StatusCode = 413; return; }

            var body = await ReadBodyAsync(ctx.Request.InputStream, ctx.Request.ContentEncoding);
            if (body is null) { res.StatusCode = 413; return; }
            var reply = HandleRpc(body);
            if (reply.Length == 0) { res.StatusCode = 202; return; } // 客户端通知：无响应体
            await WriteJson(res, reply);
        }
        catch (Exception ex)
        {
            try { await WriteJson(res, RpcError(null, -32603, ex.Message)); } catch { }
        }
        finally { try { res.Close(); } catch { } }
    }

    /// <summary>按上限读请求体；超限返回 null（调用方回 413），避免无上限分配。</summary>
    static async Task<string?> ReadBodyAsync(Stream input, Encoding encoding)
    {
        var buf = new byte[8192];
        using var ms = new MemoryStream();
        while (true)
        {
            var n = await input.ReadAsync(buf);
            if (n <= 0) break;
            if (ms.Length + n > MaxBody) return null;
            ms.Write(buf, 0, n);
        }
        return encoding.GetString(ms.ToArray());
    }

    static async Task WriteJson(HttpListenerResponse res, string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        // 不动 StatusCode：调用方可能刚设了 403 / 413，这里再改成 200 就把拒绝变成成功了
        res.ContentType = "application/json; charset=utf-8";
        res.ContentLength64 = bytes.Length;
        await res.OutputStream.WriteAsync(bytes);
    }

    /// <summary>处理一条 JSON-RPC 消息；返回空串表示这是无需应答的通知。</summary>
    internal static string HandleRpc(string body)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(body); }
        catch { return RpcError(null, -32700, "Parse error"); }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("method", out var methodEl))
                return RpcError(null, -32600, "Invalid Request");
            var method = methodEl.GetString() ?? "";

            JsonNode? id = null;
            if (root.TryGetProperty("id", out var idEl) && idEl.ValueKind != JsonValueKind.Null)
            {
                try { id = JsonNode.Parse(idEl.GetRawText()); } catch { }
            }
            if (id is null) return ""; // notifications/initialized 等

            var p = root.TryGetProperty("params", out var pEl) ? pEl : default;
            JsonNode? result;
            try
            {
                result = method switch
                {
                    "initialize" => Initialize(),
                    "ping" => new JsonObject(),
                    "tools/list" => new JsonObject { ["tools"] = Tools() },
                    "tools/call" => CallTool(p),
                    "resources/list" => new JsonObject { ["resources"] = Resources() },
                    "resources/read" => ReadResource(p),
                    _ => null,
                };
            }
            catch (Exception ex) { return RpcError(id, -32603, ex.Message); }
            if (result is null) return RpcError(id, -32601, "Method not found");
            return new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result }.ToJsonString();
        }
    }

    static string RpcError(JsonNode? id, int code, string message) =>
        new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id ?? JsonValue.Create(0),
            ["error"] = new JsonObject { ["code"] = code, ["message"] = message },
        }.ToJsonString();

    static JsonObject Initialize() => new()
    {
        ["protocolVersion"] = "2025-06-18",
        ["capabilities"] = new JsonObject
        {
            ["tools"] = new JsonObject { ["listChanged"] = false },
            ["resources"] = new JsonObject { ["subscribe"] = false, ["listChanged"] = false },
        },
        ["serverInfo"] = new JsonObject { ["name"] = "m3u8dl-browser-debug", ["version"] = "1.1.0" },
        ["instructions"] =
            "读取内置浏览器的嗅探结果与日志；可用 navigate / analyze / stop_analysis 远程控制分析。"
            + "已内置开发者工具能力（Elements / Console / Network / Application / Performance / Emulation）："
            + "net_* 看网络事务与响应体、console_* 看脚本报错并能执行任意 JS、dom_* / computed_style 查页面结构、"
            + "app_storage 读 Cookie 与本地存储、screenshot 截图、perf_metrics 看渲染指标；"
            + "任何未覆盖的细节用 cdp_call 直接下发 CDP 命令。",
    };

    static JsonObject Tool(string name, string desc, JsonObject schema) => new()
    {
        ["name"] = name,
        ["description"] = desc,
        ["inputSchema"] = schema,
    };

    static JsonObject LimitSchema(string extra = "") => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["limit"] = new JsonObject { ["type"] = "integer", ["description"] = "最多返回条数" + extra },
        },
    };

    static JsonArray Tools()
    {
        var arr = new JsonArray(
        Tool("get_analysis_status", "获取内置浏览器状态：是否正在分析、当前网址、已抓流条数、日志条数。",
             new JsonObject { ["type"] = "object" }),
        Tool("series_info", "查看本轮「一键分析」的剧集上下文：剧名（已按书名号清洗）、总集数及其来源、作用域键与别名、已覆盖/缺失集号、详情页播放入口与分集链接、收尾结论。排查「抓错剧 / 集数不对 / 一直缺集」先看它。",
             new JsonObject { ["type"] = "object" }),
        Tool("list_media", "列出嗅探到的 m3u8 / mpd 地址、名称、来源与完整请求头。",
             LimitSchema("，默认 100")),
        Tool("get_log", "读取分析日志（最新在后）。默认返回全部详细日志（界面只显示关键信息，排障请看这里）。",
             new JsonObject
             {
                 ["type"] = "object",
                 ["properties"] = new JsonObject
                 {
                     ["limit"] = new JsonObject { ["type"] = "integer", ["description"] = "最多返回行数，默认 120" },
                     ["minLevel"] = new JsonObject { ["type"] = "string", ["description"] = "最低级别：debug/info/hit/warn/error" },
                     ["keyOnly"] = new JsonObject { ["type"] = "boolean", ["description"] = "true 时只返回界面也会显示的关键信息，默认 false（全部）" },
                 },
             }),
        Tool("navigate", "让内置浏览器打开指定网址（仅 http/https）。",
             new JsonObject
             {
                 ["type"] = "object",
                 ["required"] = new JsonArray("url"),
                 ["properties"] = new JsonObject
                 {
                     ["url"] = new JsonObject { ["type"] = "string", ["description"] = "要打开的完整网址" },
                 },
             }),
        Tool("open_browser", "打开或置前主界面的内置浏览器窗口，之后即可用 navigate / analyze 全程远程控制。",
             new JsonObject { ["type"] = "object" }),
        Tool("analyze", "在当前页面启动一键分析（当前页 CDP 嗅探 + 播放接口 / 预取）。", new JsonObject { ["type"] = "object" }),
        Tool("stop_analysis", "停止正在进行的一键分析。", new JsonObject { ["type"] = "object" }),
        Tool("clear_media", "清空已嗅探的媒体结果并同步清空结果列表。切换站点或开始新一轮爬取前必须调用，否则会把上一站的结果带进本轮。",
             new JsonObject { ["type"] = "object" }),
        Tool("probe_page", "读取当前页结构化信息：标题、地址、分集链接、下一集控件、页面指纹（不返回大段 HTML）。",
             new JsonObject { ["type"] = "object" }),
        Tool("eval_dom", "在当前页执行只读 DOM 表达式并取回字符串结果，用于逐条分析页面元素、播放器状态、JSON-LD 数据。禁止网络请求与写入类调用。",
             new JsonObject
             {
                 ["type"] = "object",
                 ["required"] = new JsonArray("expression"),
                 ["properties"] = new JsonObject
                 {
                     ["expression"] = new JsonObject { ["type"] = "string", ["description"] = "返回 JSON.stringify(...) 的只读 JS 表达式" },
                 },
             }),
        Tool("get_media_detail", "查看某一条已嗅探流的完整详情：请求头、来源、时间、三段式任务行。用 index 或 url 指定。",
             new JsonObject
             {
                 ["type"] = "object",
                 ["properties"] = new JsonObject
                 {
                     ["index"] = new JsonObject { ["type"] = "integer", ["description"] = "list_media 中的序号（从 0 开始）" },
                     ["url"] = new JsonObject { ["type"] = "string", ["description"] = "流地址包含的关键词" },
                 },
             }),
        Tool("site_scripts", "列出站点爬取脚本库（browser-extension/config）：文件名、站名、@name、@match、版本，以及当前页匹配结果与去广告脚本来源。",
             new JsonObject { ["type"] = "object" }),
        Tool("site_match", "只看当前页面的脚本匹配情况：命中哪份脚本、多少分、为什么命中；未命中时说明原因。",
             new JsonObject { ["type"] = "object" }),
        Tool("run_site_script", "在当前页注入匹配到的站点脚本并点它的「开始爬取」。默认隐藏脚本面板（showPanel=true 可展开看它的界面）。立即返回，进度用 site_status 查。",
             new JsonObject
             {
                 ["type"] = "object",
                 ["properties"] = new JsonObject
                 {
                     ["start"] = new JsonObject { ["type"] = "boolean", ["description"] = "是否点「开始爬取」，默认 true" },
                     ["showPanel"] = new JsonObject { ["type"] = "boolean", ["description"] = "是否显示脚本自己的面板，默认 false" },
                 },
             }),
        Tool("stop_site_script", "停止正在跑的站点脚本（等价于点它面板上的停止）。",
             new JsonObject { ["type"] = "object" }),
        Tool("site_status", "查看站点脚本运行状态：是否在跑、脚本摘要、面板行数、最近一次匹配与去广告开关。",
             new JsonObject { ["type"] = "object" }),
        Tool("site_topup", "补漏：先在浏览器里打开「缺的那一集」的播放页，再调它。程序嗅探当前页（优先走站点播放接口，其次点播放让播放器发流），按「剧名 · 集号 · 地址+请求头」入库，返回新增条数与集号。",
             new JsonObject { ["type"] = "object" }),
        Tool("site_profile", "查看当前站点在 site-profiles.json 里的配置：命中的站点、爬取通路、分集地址模板、并发与单集超时、广告规则条数。没配置的站点会明确说明走默认参数（并发 3 / 20 秒）。",
             new JsonObject { ["type"] = "object" }),
        Tool("adblock_stats", "读取当前页去广告脚本的运行统计：脚本版本、命中的站点规则、已覆盖的广告节点数、点掉的阻断型遮罩数、解除的播放器隐藏态。返回 installed=false 说明本页没注入（about:blank 或去广告被关）。",
             new JsonObject { ["type"] = "object" }),
        Tool("reload_profiles", "重新读取 site-profiles.json 与站点脚本库（改完配置/脚本不用重启程序）。返回实际加载的文件路径与条目数。",
             new JsonObject { ["type"] = "object" }),
        Tool("run_adapter", "诊断：不管当前站有没有 config 脚本，强制跑一次内置站点适配器（sites.js 的 plan），只读不写任务行。用于确认适配器认不认得当前页。",
             new JsonObject { ["type"] = "object" }),
        Tool("set_adblock", "开关网页去广告脚本（document-start 注入）。关闭会同时撤销当前页已注入的规则。",
             new JsonObject
             {
                 ["type"] = "object",
                 ["required"] = new JsonArray("enabled"),
                 ["properties"] = new JsonObject
                 {
                     ["enabled"] = new JsonObject { ["type"] = "boolean", ["description"] = "true = 开启去广告" },
                 },
             }),
        // 唯一一个「写」操作：用真鼠标点击复现问题。合成 click() 进不了跨域 iframe，
        // 而短剧站的播放按钮全在解析器 iframe 里 —— 没有它就复现不了「点播放就退出」。
        Tool("click_at", "在页面坐标处真实点击一次（CDP Input 域，可穿透到跨域 iframe 内部）。仅用于复现「点播放」类问题。",
             new JsonObject
             {
                 ["type"] = "object",
                 ["required"] = new JsonArray("x", "y"),
                 ["properties"] = new JsonObject
                 {
                     ["x"] = new JsonObject { ["type"] = "number", ["description"] = "页面 CSS 像素 X" },
                     ["y"] = new JsonObject { ["type"] = "number", ["description"] = "页面 CSS 像素 Y" },
                 },
             })
        );
        // 开发者工具面板（Elements / Console / Network / Application / Performance / Emulation）
        foreach (var t in DevToolsToolDefs()) arr.Add(t);
        return arr;
    }

    static JsonNode CallTool(JsonElement p)
    {
        var name = p.ValueKind == JsonValueKind.Object && p.TryGetProperty("name", out var n)
            ? n.GetString() ?? "" : "";
        var args = p.ValueKind == JsonValueKind.Object &&
                   p.TryGetProperty("arguments", out var a) && a.ValueKind == JsonValueKind.Object
            ? a : default;
        try
        {
            // 开发者工具工具集先分派：它们的返回可能是多段 content（截图要回图像本身），
            // 不能一律当纯文本包一层。
            var dev = CallDevToolsTool(name, args);
            if (dev is not null) return WrapResult(dev);

            var text = name switch
            {
                "get_analysis_status" => StatusText(),
                "series_info" => SeriesInfoText(),
                "list_media" => MediaText(ArgInt(args, "limit", 100)),
                "get_log" => LogText(ArgInt(args, "limit", 120), ArgStr(args, "minLevel", "debug"),
                                      ArgBool(args, "keyOnly", false)),
                "navigate" => Navigate(ArgStr(args, "url", "")),
                "open_browser" => OpenBrowser(),
                "analyze" => RunOnUi(s => _ = s.AnalyzeAsync(), "已触发一键分析"),
                "stop_analysis" => RunOnUi(s => s.Cancel(), "已发送停止指令"),
                "clear_media" => RunOnUi(s => s.Sniffer.Clear(), "已清空媒体结果与列表"),
                "probe_page" => RunOnUiRead(s => s.McpPageInfoAsync()),
                "eval_dom" => EvalDom(ArgStr(args, "expression", "")),
                "get_media_detail" => MediaDetail(ArgInt(args, "index", -1), ArgStr(args, "url", "")),
                "site_scripts" => SiteScriptsText(),
                "site_match" => SiteMatchText(),
                "run_site_script" => RunSiteScript(ArgBool(args, "start", true), ArgBool(args, "showPanel", false)),
                "stop_site_script" => StopSiteScript(),
                "site_status" => SiteStatusText(),
                "site_topup" => SiteTopUp(),
                "site_profile" => SiteProfileText(),
                "adblock_stats" => AdBlockStatsText(),
                "reload_profiles" => ReloadProfiles(),
                "run_adapter" => RunOnUiRead(s => s.ProbeAdaptersAsync()),
                "set_adblock" => SetAdBlock(ArgBool(args, "enabled", true)),
                "click_at" => ClickAt(ArgInt(args, "x", 0), ArgInt(args, "y", 0)),
                _ => throw new Exception($"未知工具：{name}"),
            };
            return WrapResult(text);
        }
        catch (Exception ex)
        {
            return new JsonObject
            {
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "错误：" + ex.Message }),
                ["isError"] = true,
            };
        }
    }

    /// <summary>
    /// 把工具返回值统一成 MCP 的 content 结构。已经自带 <c>content</c> 的对象原样返回
    /// （截图这类要回图像，不能再包成一段文本）；其余对象序列化、字符串直接当文本。
    /// </summary>
    static JsonObject WrapResult(object result) => result switch
    {
        JsonObject jo when jo.ContainsKey("content") => jo,
        JsonObject jo => new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = jo.ToJsonString() }),
        },
        _ => new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = result?.ToString() ?? "" }),
        },
    };

    static int ArgInt(JsonElement a, string key, int fallback)
    {
        if (a.ValueKind == JsonValueKind.Object && a.TryGetProperty(key, out var v) &&
            v.TryGetInt32(out var n)) return n;
        return fallback;
    }

    static string ArgStr(JsonElement a, string key, string fallback)
    {
        if (a.ValueKind == JsonValueKind.Object && a.TryGetProperty(key, out var v) &&
            v.ValueKind == JsonValueKind.String) return v.GetString() ?? fallback;
        return fallback;
    }

    static bool ArgBool(JsonElement a, string key, bool fallback)
    {
        if (a.ValueKind != JsonValueKind.Object || !a.TryGetProperty(key, out var v)) return fallback;
        return v.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => v.GetString() is "1" or "true" or "yes",
            _ => fallback,
        };
    }

    // ============================================================
    // 站点脚本（原项目 browser-extension/config 的爬取能力）
    // ============================================================
    static string SiteScriptsText()
    {
        var arr = new JsonArray();
        foreach (var s in SiteScriptLibrary.All)
            arr.Add(new JsonObject
            {
                ["file"] = s.File,
                ["site"] = s.Site,
                ["name"] = s.Title,
                ["version"] = s.Version,
                ["matches"] = new JsonArray(s.Matches.Select(m => (JsonNode)JsonValue.Create(m)!).ToArray()),
                ["size"] = s.Code.Length,
            });
        var s2 = Current;
        return new JsonObject
        {
            ["dir"] = SiteScriptLibrary.ScriptDir,
            ["count"] = arr.Count,
            ["scripts"] = arr,
            ["adBlock"] = PageScripts.AdBlockSource,
            ["adBlockEnabled"] = PageScripts.AdBlockEnabled,
            // autoRun 恒为 false：打开页面只匹配，开爬必须用户点胶囊 / 「一键分析」
            ["autoRun"] = false,
            ["currentMatch"] = new JsonObject
            {
                ["site"] = s2?.CurrentSiteScript?.Site ?? "",
                ["score"] = s2?.SiteMatchScore ?? 0,
                ["reason"] = s2?.SiteMatchReason ?? "",
            },
        }.ToJsonString();
    }

    static string SiteMatchText()
    {
        var s = Current ?? throw new Exception("内置浏览器尚未打开");
        var url = s.CurrentUrl;
        var hit = SiteScriptLibrary.Match(url);
        return new JsonObject
        {
            ["url"] = url,
            ["dir"] = SiteScriptLibrary.ScriptDir,
            ["matched"] = hit.Script is not null,
            ["site"] = hit.Script?.Site ?? "",
            ["file"] = hit.Script?.File ?? "",
            ["score"] = hit.Score,
            ["reason"] = hit.Reason,
            ["librarySize"] = SiteScriptLibrary.All.Count,
            ["sessionMatch"] = new JsonObject
            {
                ["site"] = s.CurrentSiteScript?.Site ?? "",
                ["score"] = s.SiteMatchScore,
                ["reason"] = s.SiteMatchReason,
            },
        }.ToJsonString();
    }

    // ============================================================
    // 站点配置与去广告统计
    // ============================================================
    /// <summary>
    /// 当前页命中的站点配置。<b>没命中也要正常返回</b>（matched=false + 默认参数）——
    /// 这条工具的用途就是回答「这个站到底有没有被单独调过」，把它做成报错反而问不出答案。
    /// </summary>
    static string SiteProfileText()
    {
        var url = Current?.CurrentUrl ?? "";
        var hit = SiteProfiles.For(url);
        var p = hit ?? SiteProfiles.Default;
        return new JsonObject
        {
            ["file"] = SiteProfiles.Source,
            ["configuredSites"] = SiteProfiles.All.Count,
            ["url"] = url,
            ["matched"] = hit is not null,
            ["id"] = p.Id,
            ["name"] = p.Name,
            ["strategy"] = p.Strategy,
            ["script"] = p.Script,
            ["detailRoute"] = p.DetailRoute,
            ["episodeRoute"] = p.EpisodeRoute,
            ["episodeSelector"] = p.EpisodeSelector,
            ["epStart"] = p.EpStart,
            // 两个「不导航取址」开关：排查「详情页为什么不出地址」时先看这两项
            ["prefetch"] = p.Prefetch,
            ["sourceHarvest"] = p.SourceHarvest,
            ["crawl"] = new JsonObject
            {
                ["concurrency"] = p.Concurrency,
                ["episodeTimeoutMs"] = p.EpisodeTimeoutMs,
                ["settleMs"] = p.SettleMs,
            },
            ["ad"] = new JsonObject
            {
                ["hide"] = p.Ad.Hide.Count,
                ["click"] = p.Ad.Click.Count,
                ["unmask"] = p.Ad.Unmask.Count,
                ["sample"] = new JsonArray(p.Ad.Hide.Concat(p.Ad.Click).Take(24)
                    .Select(x => (JsonNode)JsonValue.Create(x)!).ToArray()),
            },
            ["note"] = p.Note,
        }.ToJsonString();
    }

    /// <summary>读页面里 <c>window.__noad</c>（去广告脚本 v2 的统计对象）。</summary>
    static string AdBlockStatsText()
    {
        var s = Current ?? throw new Exception("内置浏览器尚未打开");
        var raw = RunOnUiRead(x => x.McpEvalAsync("JSON.stringify(window.__noad||{installed:false})"));
        JsonNode? page = null;
        try
        {
            page = JsonNode.Parse(raw);
            // ExecuteScriptAsync 有时回传「JSON 字符串的 JSON」，再解一层
            if (page is JsonValue jv && jv.TryGetValue<string>(out var inner) && inner.Length > 0)
                page = JsonNode.Parse(inner);
        }
        catch { page = null; }
        return new JsonObject
        {
            ["script"] = PageScripts.AdBlockSource,
            ["enabled"] = PageScripts.AdBlockEnabled,
            ["url"] = s.CurrentUrl,
            ["page"] = page ?? (JsonNode)JsonValue.Create(raw.Length > 0 ? raw : "(空)")!,
        }.ToJsonString();
    }

    /// <summary>重读配置与脚本库（改完 JSON 不用重启）。</summary>
    static string ReloadProfiles()
    {
        SiteProfiles.Reload();
        SiteScriptLibrary.Reload();
        return new JsonObject
        {
            ["profileFile"] = SiteProfiles.Source,
            ["sites"] = SiteProfiles.All.Count,
            ["scriptDir"] = SiteScriptLibrary.ScriptDir,
            ["scripts"] = SiteScriptLibrary.All.Count,
        }.ToJsonString();
    }

    static string SiteStatusText()
    {
        var s = Current ?? throw new Exception("内置浏览器尚未打开");
        return new JsonObject
        {
            ["running"] = s.SiteScriptRunning,
            ["site"] = s.CurrentSiteScript?.Site ?? "",
            ["status"] = s.SiteScriptStatus,
            ["summary"] = s.SiteScriptSummary,
            ["scriptRows"] = s.SiteScriptRows,
            ["mediaCount"] = s.Sniffer.Count,
            ["autoRun"] = false,
            ["adBlockEnabled"] = PageScripts.AdBlockEnabled,
            ["adBlockSource"] = PageScripts.AdBlockSource,
        }.ToJsonString();
    }

    static string RunSiteScript(bool start, bool showPanel)
    {
        var s = Current ?? throw new Exception("内置浏览器尚未打开");
        var view = s.View;
        if (view.IsDisposed) throw new Exception("内置浏览器窗口已关闭");
        void Act() => _ = s.RunSiteScriptAsync(start, showPanel);
        if (view.InvokeRequired) view.BeginInvoke(new Action(Act));
        else Act();
        // 注入 + 点击是异步的：这里只回报「已下达」，进度用 site_status 查
        return new JsonObject
        {
            ["accepted"] = true,
            ["start"] = start,
            ["showPanel"] = showPanel,
            ["site"] = s.CurrentSiteScript?.Site ?? "",
            ["hint"] = "用 site_status 观察 running / summary / scriptRows；结果会同步进 list_media",
        }.ToJsonString();
    }

    /// <summary>
    /// 补漏（当前页嗅探）：把「浏览器里现在打开的这一集播放页」按成功率最高的通道取址。
    /// 与界面上「补漏」按钮同一实现，用于远程/自动化验证。
    /// </summary>
    static string SiteTopUp()
    {
        var s = Current ?? throw new Exception("内置浏览器尚未打开");
        var view = s.View;
        if (view.IsDisposed) throw new Exception("内置浏览器窗口已关闭");
        var tcs = new TaskCompletionSource<(int Added, int Ep, string Series)>();
        void Act() => _ = s.HarvestCurrentPageAsync().ContinueWith(t =>
            tcs.TrySetResult(t.IsCompletedSuccessfully ? t.Result : (0, 0, "")));
        if (view.InvokeRequired) view.BeginInvoke(new Action(Act));
        else Act();
        var done = tcs.Task.Wait(TimeSpan.FromSeconds(90));
        (int Added, int Ep, string Series) r = done ? tcs.Task.Result : (0, 0, "");
        return new JsonObject
        {
            ["done"] = done,
            ["added"] = done ? r.Added : -1,
            ["episode"] = r.Ep,
            ["series"] = r.Series,
            ["mediaCount"] = s.Sniffer.Count,
            ["hint"] = done ? "新增条数见 added；结果同步进 list_media" : "仍在嗅探，稍后用 list_media 看结果",
        }.ToJsonString();
    }

    static string StopSiteScript()
    {
        var s = Current ?? throw new Exception("内置浏览器尚未打开");
        var view = s.View;
        void Act() => s.StopSiteScript();
        if (view.InvokeRequired) view.BeginInvoke(new Action(Act));
        else Act();
        return "已发送停止指令";
    }

    static string ClickAt(int x, int y) =>
        RunOnUiRead(async s =>
        {
            await s.ClickAtAsync(x, y);
            return $"已点击 ({x}, {y})";
        });

    static string SetAdBlock(bool enabled)
    {
        // 走设置面板的真实勾选，而不是只改 PageScripts.AdBlockEnabled。
        // 原因：SaveSettings 是从控件读状态的，只改静态开关的话，退出时旧值会被写回 settings.json，
        // 重启后又变回关闭 —— 调试时改的东西看起来"没记住"。
        var box = FindToggle("webAdBlock");
        if (box is not null)
        {
            void Act()
            {
                if (box.Checked != enabled) box.Checked = enabled; // 触发 CheckedChanged：静态开关 + 当前会话一起生效
                else
                {
                    PageScripts.AdBlockEnabled = enabled;
                    var live = Current;
                    if (live is not null) _ = live.SetAdBlockAsync(enabled);
                }
            }
            try
            {
                if (box.InvokeRequired) box.BeginInvoke(new Action(Act));
                else Act();
                return enabled
                    ? "去广告已开启（设置面板已同步，重启后仍生效）"
                    : "去广告已关闭（设置面板已同步，重启后仍关闭）";
            }
            catch (Exception ex) { return ("设置面板同步失败，已退回内存态：" + ex.Message); }
        }

        // 没有主窗体（测试环境 / 启动早期）：只改内存态，本次运行有效
        PageScripts.AdBlockEnabled = enabled;
        var s = Current;
        if (s is not null)
        {
            var view = s.View;
            void Act2() => _ = s.SetAdBlockAsync(enabled);
            if (view.InvokeRequired) view.BeginInvoke(new Action(Act2));
            else Act2();
        }
        return enabled ? "已开启（主窗体未就绪，仅本次运行有效）" : "已关闭（主窗体未就绪，仅本次运行有效）";
    }

    /// <summary>按控件名在已打开窗体里找设置开关。找不到返回 null（无 UI 的测试环境属正常）。</summary>
    static CheckBox? FindToggle(string name)
    {
        try
        {
            foreach (Form f in Application.OpenForms)
            {
                var hits = f.Controls.Find(name, true);
                if (hits.Length > 0 && hits[0] is CheckBox cb) return cb;
            }
        }
        catch { }
        return null;
    }

    static string StatusText()
    {
        var s = Current;
        return new JsonObject
        {
            ["analyzing"] = s?.IsAnalyzing ?? false,
            ["currentUrl"] = s?.CurrentUrl ?? "",
            ["mediaCount"] = s?.Sniffer.Count ?? 0,
            ["logCount"] = s?.Log.Count ?? 0,
            ["endpoint"] = Endpoint,
            // 站点脚本与去广告：AI 排查「为什么这站抓不到」时先看这两个字段
            ["siteScript"] = new JsonObject
            {
                ["site"] = s?.CurrentSiteScript?.Site ?? "",
                ["running"] = s?.SiteScriptRunning ?? false,
                ["rows"] = s?.SiteScriptRows ?? 0,
                ["status"] = s?.SiteScriptStatus ?? "",
            },
            ["adBlock"] = new JsonObject
            {
                ["enabled"] = PageScripts.AdBlockEnabled,
                ["source"] = PageScripts.AdBlockSource,
            },
            // 弹窗拦截计数：排查「点了播放弹出新标签页」时看它有没有涨
            ["popupBlocked"] = s?.PopupBlocked ?? 0,
        }.ToJsonString();
    }

    /// <summary>
    /// 「这一轮到底在抓哪部剧」的结构化输出。剧名走的是清洗后的值（书名号优先），
    /// 总集数同时给出 <c>declaredTotal</c>（作用域里记的）与 <c>detailTotal</c>（详情页识别的），
    /// 两者不一致时以 <c>covered</c> 的实际覆盖为准 —— 数字对不上正是要排查的点。
    /// </summary>
    static string SeriesInfoText()
    {
        var s = Current;
        if (s is null) return new JsonObject { ["open"] = false, ["hint"] = "内置浏览器尚未打开" }.ToJsonString();

        var covered = s.Sniffer.CoveredEpisodes();
        var total = s.Sniffer.DeclaredTotal;
        if (total <= 0 && covered.Count > 0) total = covered.Max();
        var missing = total > 0
            ? Enumerable.Range(1, total).Where(e => !covered.Contains(e)).ToList()
            : [];

        var d = s.LastDetail;
        var detail = d is null ? null : new JsonObject
        {
            ["url"] = d.Url,
            ["title"] = d.Title,
            ["titleSource"] = d.TitleSource,
            ["total"] = d.Total,
            ["totalSource"] = d.TotalSource,
            ["scopeKey"] = d.ScopeKey,
            ["plays"] = d.Plays.Count,
            ["links"] = d.Links.Count,
            ["playList"] = new JsonArray(d.Plays.Take(20).Select(p => (JsonNode)new JsonObject
            {
                ["title"] = p.Title,
                ["start"] = p.Start,
                ["end"] = p.End,
                ["sources"] = p.Sources.Count,
                ["event"] = p.EventId,
            }).ToArray()),
        };

        var aliases = new JsonArray();
        foreach (var a in s.Sniffer.ScopeAliases) aliases.Add(JsonValue.Create(a));

        return new JsonObject
        {
            ["open"] = true,
            ["analyzing"] = s.IsAnalyzing,
            ["url"] = s.CurrentUrl,
            ["seriesName"] = s.Sniffer.SeriesName,
            ["scopeKey"] = s.Sniffer.ScopeKey,
            ["scopeAliases"] = aliases,
            ["declaredTotal"] = s.Sniffer.DeclaredTotal,
            ["detailTotal"] = d?.Total ?? 0,
            ["covered"] = new JsonArray(covered.OrderBy(x => x).Take(200).Select(e => (JsonNode)JsonValue.Create(e)).ToArray()),
            ["coveredCount"] = covered.Count,
            ["missing"] = new JsonArray(missing.Take(200).Select(e => (JsonNode)JsonValue.Create(e)).ToArray()),
            ["missingCount"] = missing.Count,
            ["mediaCount"] = s.Sniffer.Count,
            ["outOfScope"] = s.Sniffer.OutOfScope,
            ["summary"] = s.LastAnalysisSummary,
            ["detail"] = detail,
        }.ToJsonString();
    }

    static string MediaText(int limit)
    {
        var s = Current;
        var arr = new JsonArray();
        foreach (var m in (s?.Sniffer.Snapshot() ?? []).Take(Math.Clamp(limit, 1, 500)))
        {
            var hs = new JsonArray();
            foreach (var h in m.Headers) hs.Add(JsonValue.Create(h));
            arr.Add(new JsonObject
            {
                ["name"] = m.Name,
                ["url"] = m.Url,
                ["source"] = m.Source,
                ["isMaster"] = m.IsMaster,
                ["headers"] = hs,
                ["seenAt"] = m.SeenAt.ToString("HH:mm:ss"),
            });
        }
        return arr.ToJsonString();
    }

    static string LogText(int limit, string level, bool keyOnly)
    {
        var s = Current;
        var min = level.ToLowerInvariant() switch
        {
            "info" => LogLevel.Info,
            "hit" => LogLevel.Hit,
            "warn" or "warning" => LogLevel.Warn,
            "error" => LogLevel.Error,
            _ => LogLevel.Debug,
        };
        // 默认返回全部详细日志 —— 界面只显示关键信息（需求），排障必须能看到全过程，
        // 所以这里不加筛选；需要与界面一致时用 keyOnly=true。
        var text = s?.Log.Text(min, keyOnly) ?? "";
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        return string.Join("\n", lines.TakeLast(Math.Clamp(limit, 1, 2000)).Select(x => x.TrimEnd('\r')));
    }

    static string OpenBrowser()
    {
        var form = System.Windows.Forms.Application.OpenForms
            .OfType<global::M3U8DL.MainForm>().FirstOrDefault();
        if (form is null) throw new Exception("主窗口不存在，程序可能正在退出");
        if (form.InvokeRequired) form.BeginInvoke(new Action(form.OpenBrowser));
        else form.OpenBrowser();
        return "内置浏览器已打开或置前";
    }

    /// <summary>在 UI 线程执行一个异步读取，等结果回来（WebView2 调用要求 UI 线程）。</summary>
    static T RunOnUiRead<T>(Func<BrowserSession, Task<T>> action)
    {
        var s = Current ?? throw new Exception("内置浏览器尚未打开，请先点主界面的「内置浏览器」");
        var view = s.View;
        if (view.IsDisposed) throw new Exception("内置浏览器窗口已关闭");
        if (view.InvokeRequired)
        {
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            view.BeginInvoke(new Action(async () =>
            {
                try { tcs.TrySetResult(await action(s)); }
                catch (Exception ex) { tcs.TrySetException(ex); }
            }));
            if (!tcs.Task.Wait(TimeSpan.FromSeconds(20)))
                throw new Exception("页面探测超时（20 秒），浏览器可能正忙或未就绪");
            return tcs.Task.GetAwaiter().GetResult();
        }
        // InvokeRequired 为 false 说明调用方就在 UI 线程上。这里绝不能同步等一个还没完成的
        // async —— 续体要回消息泵，而 UI 线程正卡在这一行，必然自死锁。MCP 请求线程走不到
        // 这里（它的 InvokeRequired 恒为 true），真走到了就是有调用方违规，直接报错。
        var task = action(s);
        if (!task.IsCompleted)
            throw new InvalidOperationException("不能在 UI 线程上同步等待页面探测（会死锁）");
        return task.GetAwaiter().GetResult();
    }

    static string EvalDom(string expression)
    {
        if (expression.Length == 0) throw new Exception("expression 不能为空");
        if (expression.Length > 20000) throw new Exception("表达式过长（上限 20000 字符）");
        var blocked = new[]
        {
            "fetch(", "XMLHttpRequest", "document.write", "document.cookie",
            "localStorage", "sessionStorage", "window.open", "location.href=",
            "location.assign", "location.replace", "eval(", "new Function(",
        };
        foreach (var b in blocked)
            if (expression.Contains(b, StringComparison.OrdinalIgnoreCase))
                throw new Exception("只读探测拒绝包含：" + b);
        return RunOnUiRead(s => s.McpEvalAsync(expression));
    }

    static string MediaDetail(int index, string url)
    {
        var items = Current?.Sniffer.Snapshot() ?? [];
        var at = index;
        if (url.Length > 0)
        {
            at = -1;
            for (var i = 0; i < items.Count; i++)
                if (items[i].Url.Contains(url, StringComparison.OrdinalIgnoreCase)) { at = i; break; }
        }
        if (at < 0 || at >= items.Count)
            throw new Exception("未找到对应流，请先用 list_media 查看序号或地址关键词");
        var m = items[at];
        var hs = new JsonArray();
        foreach (var h in m.Headers) hs.Add(JsonValue.Create(h));
        return new JsonObject
        {
            ["index"] = at,
            ["name"] = m.Name,
            ["url"] = m.Url,
            ["source"] = m.Source,
            ["isMaster"] = m.IsMaster,
            ["seenAt"] = m.SeenAt.ToString("HH:mm:ss.fff"),
            ["headers"] = hs,
            ["taskLine"] = m.TaskLine(),
        }.ToJsonString();
    }

    static string Navigate(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) ||
            u.Scheme is not ("http" or "https"))
            throw new Exception("只接受 http/https 完整网址：" + AnalysisLog.OneLine(url, 120));
        return RunOnUi(s => s.Go(url), "正在打开 " + url);
    }

    static string RunOnUi(Action<BrowserSession> action, string ok)
    {
        var s = Current ?? throw new Exception("内置浏览器尚未打开，请先点主界面的「内置浏览器」");
        var view = s.View;
        if (view.IsDisposed) throw new Exception("内置浏览器窗口已关闭");
        if (view.InvokeRequired)
            // UI 线程上抛出的异常不会回到 HTTP 调用方，会被 WinForms 的未处理异常通道吞掉；
            // 包一层记日志，否则「工具返回成功、界面毫无变化」这种状态根本无从排查。
            view.BeginInvoke(new Action(() =>
            {
                try { action(s); }
                catch (Exception ex) { s.Log.Error("MCP", $"{ok} 执行失败：{ex.GetType().Name} · {ex.Message}"); }
            }));
        else action(s);
        return ok;
    }

    static JsonArray Resources() => new(
        new JsonObject { ["uri"] = "mcp://m3u8dl/status", ["name"] = "当前分析状态", ["mimeType"] = "application/json" },
        new JsonObject { ["uri"] = "mcp://m3u8dl/log", ["name"] = "最近分析日志", ["mimeType"] = "text/plain" },
        new JsonObject { ["uri"] = "mcp://m3u8dl/media", ["name"] = "已嗅探媒体", ["mimeType"] = "application/json" }
    );

    static JsonNode ReadResource(JsonElement p)
    {
        var uri = p.ValueKind == JsonValueKind.Object && p.TryGetProperty("uri", out var u)
            ? u.GetString() ?? "" : "";
        var (mime, text) = uri switch
        {
            "mcp://m3u8dl/status" => ("application/json", StatusText()),
            "mcp://m3u8dl/log" => ("text/plain", LogText(200, "debug", false)),
            "mcp://m3u8dl/media" => ("application/json", MediaText(200)),
            _ => throw new Exception("未知资源：" + AnalysisLog.OneLine(uri, 100)),
        };
        return new JsonObject
        {
            ["contents"] = new JsonArray(new JsonObject
            {
                ["uri"] = uri,
                ["mimeType"] = mime,
                ["text"] = text,
            }),
        };
    }
}
