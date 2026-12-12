using System.Text.Json;
using System.Text.Json.Nodes;

namespace M3U8DL.Browser;

/// <summary>
/// MCP 的「开发者工具」工具集：对齐 Chrome DevTools 的面板划分
/// （Elements / Console / Network / Application / Performance + Emulation），
/// 外加一条原始 CDP 通道，保证「DevTools 里能做的事，这里都能做」。
/// <para>
/// 与 <see cref="McpDebugServer"/> 同属一个 partial 类：鉴权、限流、JSON-RPC 封装只写一份，
/// 这里只负责「有哪些工具」与「怎么执行」。
/// </para>
/// </summary>
internal static partial class McpDebugServer
{
    /// <summary>DevTools 工具集。追加进 <c>tools/list</c> 的总表。</summary>
    static IEnumerable<JsonObject> DevToolsToolDefs()
    {
        yield return Tool("devtools_status",
            "开发者工具总览：网络事务条数、控制台条数、是否在记录，以及本机可用的面板能力清单。",
            new JsonObject { ["type"] = "object" });

        yield return Tool("devtools_record",
            "开关网络/控制台记录（默认随 MCP 服务开启）。关闭可省内存，但会丢掉期间发生的请求与控制台消息。",
            new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["net"] = new JsonObject { ["type"] = "boolean", ["description"] = "是否记录网络事务" },
                    ["console"] = new JsonObject { ["type"] = "boolean", ["description"] = "是否记录控制台" },
                },
            });

        yield return Tool("cdp_call",
            "直接调用 Chrome DevTools Protocol（等价于开发者工具的底层通道）。domain.method + params。"
            + "禁止 Browser/Target 域（会关闭或新建浏览器目标）。",
            new JsonObject
            {
                ["type"] = "object",
                ["required"] = new JsonArray("method"),
                ["properties"] = new JsonObject
                {
                    ["method"] = new JsonObject { ["type"] = "string", ["description"] = "如 Network.getResponseBody / DOM.getDocument / CSS.getComputedStyleForNode" },
                    ["params"] = new JsonObject { ["type"] = "object", ["description"] = "CDP 参数对象，原样透传" },
                },
            });

        // ---------------- Network 面板 ----------------
        yield return Tool("net_list",
            "Network 面板：列出网络事务（新的在前）。带状态文本、传输字节、耗时、requestId、发起页。",
            new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["limit"] = new JsonObject { ["type"] = "integer", ["description"] = "最多返回条数，默认 60（上限 600）" },
                    ["contains"] = new JsonObject { ["type"] = "string", ["description"] = "URL 包含的文字（忽略大小写）" },
                    ["type"] = new JsonObject { ["type"] = "string", ["description"] = "资源类型：XHR / Fetch / Document / Script / Media 等" },
                    ["onlyFailed"] = new JsonObject { ["type"] = "boolean", ["description"] = "只看失败（网络错误或状态码非 2xx/3xx）" },
                    ["onlyXhr"] = new JsonObject { ["type"] = "boolean", ["description"] = "只看 XHR / Fetch 接口" },
                },
            });

        yield return Tool("net_detail",
            "Network 面板详情：某条事务的完整请求头、响应头、POST 体、时间线、响应体摘要。用 id 或 url 关键词指定。",
            new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["id"] = new JsonObject { ["type"] = "string", ["description"] = "net_list 返回的 requestId" },
                    ["url"] = new JsonObject { ["type"] = "string", ["description"] = "URL 关键词（取最近一条匹配）" },
                    ["bodyPreview"] = new JsonObject { ["type"] = "integer", ["description"] = "正文预览字符数，默认 2000" },
                },
            });

        yield return Tool("net_body",
            "取某条请求的响应体全文。优先用已缓存正文，没有再向浏览器实时取（Network.getResponseBody）。",
            new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["id"] = new JsonObject { ["type"] = "string", ["description"] = "requestId" },
                    ["url"] = new JsonObject { ["type"] = "string", ["description"] = "URL 关键词" },
                    ["maxChars"] = new JsonObject { ["type"] = "integer", ["description"] = "最多返回字符数，默认 8000" },
                },
            });

        yield return Tool("net_har",
            "导出 HAR 1.2（等价于开发者工具「Save all as HAR」）。默认只回摘要，savePath 可落盘完整文件。",
            new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["contains"] = new JsonObject { ["type"] = "string", ["description"] = "只导出 URL 含此文字的条目" },
                    ["includeBodies"] = new JsonObject { ["type"] = "boolean", ["description"] = "是否内联响应体，默认 false" },
                    ["savePath"] = new JsonObject { ["type"] = "string", ["description"] = "保存到的绝对路径（.har）；不填则返回摘要与 JSON 片段" },
                },
            });

        yield return Tool("net_clear", "清空 Network 面板记录（不影响已嗅探的媒体结果）。",
            new JsonObject { ["type"] = "object" });

        yield return Tool("net_throttle",
            "网络条件（Network conditions）：离线 / 加延迟 / 限速。用于复现弱网下播放器放弃加载的问题。全 0 即恢复。",
            new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["offline"] = new JsonObject { ["type"] = "boolean", ["description"] = "是否断网，默认 false" },
                    ["latencyMs"] = new JsonObject { ["type"] = "integer", ["description"] = "附加延迟毫秒" },
                    ["downloadKbps"] = new JsonObject { ["type"] = "integer", ["description"] = "下行限制 KB/s，0 为不限" },
                    ["uploadKbps"] = new JsonObject { ["type"] = "integer", ["description"] = "上行限制 KB/s，0 为不限" },
                },
            });

        yield return Tool("block_urls",
            "拦截指定 URL（Network → Block request URL），支持 * 通配。用于验证「哪个接口其实可有可无」。",
            new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["patterns"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["items"] = new JsonObject { ["type"] = "string" },
                        ["description"] = "URL 匹配串，如 */ads/*；空数组表示解除全部拦截",
                    },
                },
            });

        // ---------------- Console 面板 ----------------
        yield return Tool("console_list",
            "Console 面板：脚本 console.* 输出与未捕获异常（含堆栈），新的在前。播放器静默失败先看这里。",
            new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["limit"] = new JsonObject { ["type"] = "integer", ["description"] = "最多返回条数，默认 80" },
                    ["level"] = new JsonObject { ["type"] = "string", ["description"] = "级别：error / warn / info / log / debug" },
                    ["withExceptions"] = new JsonObject { ["type"] = "boolean", ["description"] = "是否包含未捕获异常，默认 true" },
                },
            });

        yield return Tool("console_eval",
            "在页面执行任意 JavaScript（等价于控制台输入框）。允许 fetch / cookie / storage 写入，可等待 Promise。"
            + "只读探测请优先用 eval_dom。",
            new JsonObject
            {
                ["type"] = "object",
                ["required"] = new JsonArray("expression"),
                ["properties"] = new JsonObject
                {
                    ["expression"] = new JsonObject { ["type"] = "string", ["description"] = "要执行的 JS；用 return 或在末尾写值" },
                    ["awaitPromise"] = new JsonObject { ["type"] = "boolean", ["description"] = "表达式返回 Promise 时是否等待，默认 true" },
                },
            });

        yield return Tool("console_clear", "清空控制台记录。", new JsonObject { ["type"] = "object" });

        // ---------------- Elements 面板 ----------------
        yield return Tool("dom_query",
            "Elements 面板检索：按 CSS 选择器查询元素，返回标签、属性、文本、盒模型、可见性（可选 outerHTML）。",
            new JsonObject
            {
                ["type"] = "object",
                ["required"] = new JsonArray("selector"),
                ["properties"] = new JsonObject
                {
                    ["selector"] = new JsonObject { ["type"] = "string", ["description"] = "CSS 选择器，如 video, .play-btn, iframe" },
                    ["limit"] = new JsonObject { ["type"] = "integer", ["description"] = "最多返回节点数，默认 20" },
                    ["withHtml"] = new JsonObject { ["type"] = "boolean", ["description"] = "是否附带每个节点的 outerHTML，默认 false" },
                    ["inFrames"] = new JsonObject { ["type"] = "boolean", ["description"] = "是否同时查同源 iframe 内部，默认 true" },
                },
            });

        yield return Tool("dom_html",
            "取元素 outerHTML（选择器为空则取整页）。对应开发者工具的 Copy outerHTML。",
            new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["selector"] = new JsonObject { ["type"] = "string", ["description"] = "CSS 选择器；留空取 documentElement" },
                    ["maxChars"] = new JsonObject { ["type"] = "integer", ["description"] = "最多字符数，默认 20000" },
                },
            });

        yield return Tool("computed_style",
            "计算样式（Elements → Computed）：返回元素最终生效的 CSS 属性值。",
            new JsonObject
            {
                ["type"] = "object",
                ["required"] = new JsonArray("selector"),
                ["properties"] = new JsonObject
                {
                    ["selector"] = new JsonObject { ["type"] = "string", ["description"] = "CSS 选择器" },
                    ["props"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["items"] = new JsonObject { ["type"] = "string" },
                        ["description"] = "要取的属性名；留空返回布局/可见性常用一组",
                    },
                },
            });

        yield return Tool("dom_highlight",
            "在页面上高亮某个元素（Elements 选中节点的浮层），配合 screenshot 可直接看到「谁挡住了播放按钮」。",
            new JsonObject
            {
                ["type"] = "object",
                ["required"] = new JsonArray("selector"),
                ["properties"] = new JsonObject
                {
                    ["selector"] = new JsonObject { ["type"] = "string", ["description"] = "CSS 选择器" },
                    ["color"] = new JsonObject { ["type"] = "string", ["description"] = "标注色，如 rgba(255,80,0,0.45)" },
                },
            });

        yield return Tool("dom_scroll",
            "把元素滚进视口并返回其中心坐标（可直接喂给 click_at）。",
            new JsonObject
            {
                ["type"] = "object",
                ["required"] = new JsonArray("selector"),
                ["properties"] = new JsonObject
                {
                    ["selector"] = new JsonObject { ["type"] = "string", ["description"] = "CSS 选择器" },
                },
            });

        // ---------------- Application 面板 ----------------
        yield return Tool("app_storage",
            "Application 面板：Cookie（含 HttpOnly）、localStorage、sessionStorage。",
            new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["kind"] = new JsonObject { ["type"] = "string", ["description"] = "cookies / local / session / all，默认 all" },
                    ["origin"] = new JsonObject { ["type"] = "string", ["description"] = "localStorage 的 origin；留空取当前页" },
                    ["allDomains"] = new JsonObject { ["type"] = "boolean", ["description"] = "Cookie 是否返回所有站点，默认 false（只当前站点，对齐开发者工具）" },
                },
            });

        // ---------------- 截图 / 模拟 / 性能 ----------------
        yield return Tool("screenshot",
            "页面截图（Page.captureScreenshot）。返回图片本身；过大或指定 savePath 时落盘并返回路径。",
            new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["format"] = new JsonObject { ["type"] = "string", ["description"] = "png（默认）/ jpeg" },
                    ["quality"] = new JsonObject { ["type"] = "integer", ["description"] = "jpeg 质量 10~100，默认 75" },
                    ["fullPage"] = new JsonObject { ["type"] = "boolean", ["description"] = "是否整页截图，默认 false" },
                    ["selector"] = new JsonObject { ["type"] = "string", ["description"] = "只截某个元素（CSS 选择器）" },
                    ["savePath"] = new JsonObject { ["type"] = "string", ["description"] = "保存到的绝对路径（.png/.jpg）" },
                },
            });

        yield return Tool("set_emulation",
            "设备模拟（DevTools 设备工具栏）：覆写 UA / 平台 / 语言 / 视口尺寸。改完可重新加载页面验证移动版。",
            new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["userAgent"] = new JsonObject { ["type"] = "string", ["description"] = "完整 UA 字符串" },
                    ["platform"] = new JsonObject { ["type"] = "string", ["description"] = "如 iPhone / Android / Win32" },
                    ["language"] = new JsonObject { ["type"] = "string", ["description"] = "如 zh-CN" },
                    ["width"] = new JsonObject { ["type"] = "integer", ["description"] = "视口宽度（与 height 同时给出才生效）" },
                    ["height"] = new JsonObject { ["type"] = "integer", ["description"] = "视口高度" },
                    ["scale"] = new JsonObject { ["type"] = "number", ["description"] = "devicePixelRatio，默认 1" },
                    ["mobile"] = new JsonObject { ["type"] = "boolean", ["description"] = "是否移动端模式" },
                },
            });

        yield return Tool("clear_emulation", "撤销 UA 与视口模拟，回到真实环境。",
            new JsonObject { ["type"] = "object" });

        yield return Tool("perf_metrics",
            "性能指标（Performance 面板 Metrics）：DOM 节点数、JS 堆、布局与脚本耗时、事件监听器数量。",
            new JsonObject { ["type"] = "object" });
    }

    /// <summary>
    /// DevTools 工具的调用分派。返回 null 表示不是本工具集的名字。
    /// 返回 <see cref="JsonObject"/> 是完整的 MCP 结果（需要多段 content 时用），string 是纯文本。
    /// </summary>
    static object? CallDevToolsTool(string name, JsonElement args)
    {
        switch (name)
        {
            case "devtools_status": return DevToolsStatus();
            case "devtools_record": return DevToolsRecord(args);
            case "cdp_call": return CdpCall(args);
            case "net_list": return NetList(args);
            case "net_detail": return NetDetail(args);
            case "net_body": return NetBody(args);
            case "net_har": return NetHar(args);
            case "net_clear": return ClearNetLog();
            case "net_throttle": return NetThrottle(args);
            case "block_urls": return BlockUrls(args);
            case "console_list": return ConsoleList(args);
            case "console_eval": return ConsoleEval(args);
            case "console_clear": return ClearConsoleLog();
            case "dom_query": return DomQuery(args);
            case "dom_html": return DomHtml(args);
            case "computed_style": return ComputedStyle(args);
            case "dom_highlight": return DomHighlight(args);
            case "dom_scroll": return DomScroll(args);
            case "app_storage": return AppStorage(args);
            case "screenshot": return Screenshot(args);
            case "set_emulation": return SetEmulation(args);
            case "clear_emulation": return OnUiReadLong(
                s => s.ClearEmulationAsync(), 20, "撤销模拟");
            case "perf_metrics": return OnUiReadLong(s => s.MetricsAsync(), 20, "读取性能指标");
            default: return null;
        }
    }

    // ============================================================
    // 执行层
    // ============================================================

    /// <summary>
    /// 在 UI 线程上跑一个异步 DevTools 调用并等结果。
    /// <para>
    /// 与 <see cref="RunOnUiRead"/> 的区别是超时可配：整页截图、DOM 深查询在低配机器上
    /// 经常超过 20 秒，用同一个上限会把正常的慢操作误报成「浏览器未就绪」。
    /// </para>
    /// </summary>
    static string OnUiReadLong(Func<BrowserSession, Task<string>> action, int timeoutSec, string what)
    {
        var s = Current ?? throw new Exception("内置浏览器尚未打开，请先点主界面的「内置浏览器」");
        var view = s.View;
        if (view.IsDisposed) throw new Exception("内置浏览器窗口已关闭");
        if (!view.InvokeRequired)
        {
            var t = action(s);
            if (!t.IsCompleted) throw new InvalidOperationException($"不能在 UI 线程上同步等待{what}（会死锁）");
            return t.GetAwaiter().GetResult();
        }
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        view.BeginInvoke(new Action(async () =>
        {
            try { tcs.TrySetResult(await action(s)); }
            catch (Exception ex) { tcs.TrySetException(ex); }
        }));
        if (!tcs.Task.Wait(TimeSpan.FromSeconds(timeoutSec)))
            throw new Exception($"{what}超时（{timeoutSec} 秒），浏览器可能正忙");
        return tcs.Task.GetAwaiter().GetResult();
    }

    /// <summary>清空网络/控制台记录。两个缓冲都自带锁，不需要切 UI 线程。</summary>
    static string ClearNetLog()
    {
        Current?.NetLog.Clear();
        return "已清空网络事务记录（已嗅探的媒体结果不受影响）";
    }

    static string ClearConsoleLog()
    {
        Current?.ConsoleLog.Clear();
        return "已清空控制台记录";
    }

    static string DevToolsStatus()
    {
        var s = Current;
        return new JsonObject
        {
            ["endpoint"] = Endpoint,
            ["browser"] = new JsonObject
            {
                ["open"] = s is not null,
                ["url"] = s?.LiveUrl ?? "",
                ["title"] = s?.LiveTitle ?? "",
            },
            ["recording"] = new JsonObject
            {
                ["network"] = s?.NetLog.Enabled ?? false,
                ["console"] = s?.ConsoleLog.Enabled ?? false,
            },
            ["counts"] = new JsonObject
            {
                ["netEntries"] = s?.NetLog.Count ?? 0,
                ["consoleEntries"] = s?.ConsoleLog.Count ?? 0,
                ["media"] = s?.Sniffer.Count ?? 0,
            },
            ["panels"] = new JsonObject
            {
                ["elements"] = new JsonArray("dom_query", "dom_html", "computed_style", "dom_highlight", "dom_scroll"),
                ["console"] = new JsonArray("console_list", "console_eval", "console_clear"),
                ["network"] = new JsonArray("net_list", "net_detail", "net_body", "net_har", "net_clear",
                                            "net_throttle", "block_urls"),
                ["application"] = new JsonArray("app_storage"),
                ["performance"] = new JsonArray("perf_metrics"),
                ["emulation"] = new JsonArray("set_emulation", "clear_emulation", "screenshot"),
                ["raw"] = new JsonArray("cdp_call"),
            },
            ["note"] = "Sources / Coverage / Memory / Rendering 等其余面板用 cdp_call 可达"
                     + "（Debugger.* / Profiler.* / HeapProfiler.* / Emulation.setEmulatedMedia 等）；"
                     + "Browser / Target / SystemInfo 域已禁用。",
        }.ToJsonString();
    }

    static string DevToolsRecord(JsonElement args)
    {
        var s = Current ?? throw new Exception("内置浏览器尚未打开");
        // 只有显式传了参数才改（并把该项从「跟随 MCP 服务」切成「按显式值」）：
        // 不传参数时只回报当前状态，否则一次「看看现在记不记」的查询会把自动跟随永久钉死。
        var hasNet = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("net", out _);
        var hasConsole = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("console", out _);
        var net = hasNet ? ArgBool(args, "net", true) : s.NetLog.Enabled;
        var con = hasConsole ? ArgBool(args, "console", true) : s.ConsoleLog.Enabled;
        if (hasNet) s.NetLog.Enabled = net;
        if (hasConsole) s.ConsoleLog.Enabled = con;
        if (!net) s.NetLog.Clear();
        if (!con) s.ConsoleLog.Clear();
        return new JsonObject
        {
            ["network"] = net,
            ["console"] = con,
            ["followsMcp"] = !hasNet && !hasConsole,
            ["note"] = hasNet || hasConsole
                ? (net || con ? "已按显式设置记录（不再随 MCP 服务自动开关）" : "已停止并清空，期间发生的请求与控制台消息不再保留")
                : "未改任何设置；不传参数时记录状态跟随 MCP 服务（开则记、关则不记）",
        }.ToJsonString();
    }

    static string CdpCall(JsonElement args)
    {
        var method = ArgStr(args, "method", "").Trim();
        if (method.Length == 0) throw new Exception("method 不能为空");
        var dot = method.IndexOf('.');
        if (dot <= 0) throw new Exception("method 必须形如 Domain.method，例如 Network.getResponseBody");
        var domain = method[..dot];
        if (domain is "Browser" or "Target" or "SystemInfo")
            throw new Exception($"{domain} 域已禁用（会关闭 / 新建浏览器目标，破坏当前会话）");

        var paramsJson = "{}";
        if (args.ValueKind == JsonValueKind.Object && args.TryGetProperty("params", out var p) &&
            p.ValueKind == JsonValueKind.Object)
            paramsJson = p.GetRawText();

        var raw = OnUiReadLong(s => s.CdpAsync(method, paramsJson), 30, "CDP " + method);
        // 结果原样返回：CDP 的响应结构千变万化，任何裁剪都会让调用方拿不到需要的字段
        return raw.Length == 0 ? "{}" : raw;
    }

    static string NetList(JsonElement args)
    {
        var s = Current ?? throw new Exception("内置浏览器尚未打开");
        var list = s.NetLog.Query(
            ArgInt(args, "limit", 60),
            ArgStr(args, "contains", ""),
            ArgStr(args, "type", ""),
            ArgBool(args, "onlyFailed", false),
            ArgBool(args, "onlyXhr", false));
        var arr = new JsonArray();
        foreach (var e in list)
            arr.Add(new JsonObject
            {
                ["id"] = e.Id,
                ["time"] = e.Time,
                ["method"] = e.Method,
                ["status"] = e.Status,
                ["statusText"] = e.StatusText,
                ["type"] = e.Type,
                ["mime"] = e.Mime,
                ["url"] = e.Url,
                ["page"] = e.Page,
                ["bytes"] = e.EncodedLength,
                ["ms"] = Math.Round(e.DurationMs, 1),
                ["fromCache"] = e.FromCache || e.FromDiskCache,
                ["failed"] = e.Failed,
                ["error"] = e.ErrorText,
                ["hasBody"] = e.Body.Length > 0,
                ["hasPost"] = e.PostData.Length > 0,
            });
        return new JsonObject
        {
            ["count"] = arr.Count,
            ["total"] = s.NetLog.Count,
            ["entries"] = arr,
            ["hint"] = "用 net_detail 看某条的请求头/响应头/正文，用 net_body 取全文。",
        }.ToJsonString();
    }

    static string NetDetail(JsonElement args)
    {
        var s = Current ?? throw new Exception("内置浏览器尚未打开");
        var e = s.NetLog.Find(ArgStr(args, "id", ""), ArgStr(args, "url", ""))
                ?? throw new Exception("未找到该事务，请先用 net_list 查看 id 或 URL");
        var preview = Math.Clamp(ArgInt(args, "bodyPreview", 2000), 0, 60000);

        JsonObject Headers(IReadOnlyDictionary<string, string> h)
        {
            var o = new JsonObject();
            foreach (var kv in h) o[kv.Key] = kv.Value.Length > 4096 ? kv.Value[..4096] + "…" : kv.Value;
            return o;
        }

        return new JsonObject
        {
            ["id"] = e.Id,
            ["url"] = e.Url,
            ["method"] = e.Method,
            ["type"] = e.Type,
            ["page"] = e.Page,
            ["status"] = e.Status,
            ["statusText"] = e.StatusText,
            ["mime"] = e.Mime,
            ["protocol"] = e.Protocol,
            ["time"] = e.Time,
            ["ms"] = Math.Round(e.DurationMs, 1),
            ["bytes"] = e.EncodedLength,
            ["fromCache"] = e.FromCache,
            ["fromDiskCache"] = e.FromDiskCache,
            ["failed"] = e.Failed,
            ["error"] = e.ErrorText,
            ["requestHeaders"] = Headers(e.RequestHeaders),
            ["responseHeaders"] = Headers(e.ResponseHeaders),
            ["postData"] = e.PostData.Length > 8000 ? e.PostData[..8000] + "…" : e.PostData,
            ["bodyChars"] = e.BodyLength,
            ["bodyCached"] = e.Body.Length,
            ["bodyTruncated"] = e.BodyTruncated,
            ["bodyPreview"] = preview == 0 ? "" : (e.Body.Length > preview ? e.Body[..preview] + "…" : e.Body),
        }.ToJsonString();
    }

    static string NetBody(JsonElement args)
    {
        var s = Current ?? throw new Exception("内置浏览器尚未打开");
        var max = Math.Clamp(ArgInt(args, "maxChars", 8000), 1, 400000);
        var id = ArgStr(args, "id", "");
        var e = s.NetLog.Find(id, ArgStr(args, "url", ""))
                ?? throw new Exception("未找到该事务，请先用 net_list 查看 id 或 URL");

        if (e.Body.Length > 0)
            return e.Body.Length > max ? e.Body[..max] + "\n…（已截断，共 " + e.Body.Length + " 字符）" : e.Body;

        // 缓存里没有：向浏览器实时要。CDP 只为「近期」请求保留正文，早期记录会失败。
        var targetId = id.Length > 0 ? id : e.Id;
        var raw = OnUiReadLong(s2 => s2.CdpAsync("Network.getResponseBody",
            "{\"requestId\":" + JsonSerializer.Serialize(targetId) + "}"), 20, "读取响应体");
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var body = doc.RootElement.TryGetProperty("body", out var b) && b.ValueKind == JsonValueKind.String
                ? b.GetString() ?? "" : "";
            if (doc.RootElement.TryGetProperty("base64Encoded", out var b64) &&
                b64.ValueKind == JsonValueKind.True && body.Length > 0)
                body = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(body));
            if (body.Length == 0)
                return "（浏览器没有保留这条请求的响应体：可能是图片/视频等二进制，或已被回收。"
                     + "对接口类请求可在页面重放一次后再取。）";
            return body.Length > max ? body[..max] + "\n…（已截断，共 " + body.Length + " 字符）" : body;
        }
        catch (Exception ex) { return "读取失败：" + ex.Message + "\n原始返回：" + AnalysisLog.OneLine(raw, 400); }
    }

    /// <summary>
    /// 校验「MCP 要落盘到哪里」。
    /// <para>
    /// <b>为什么必须有</b>：<c>savePath</c> 是调用方给的任意字符串，原来的实现直接
    /// <c>Directory.CreateDirectory + WriteAllBytes</c>，等于给本机任意进程一个
    /// 「用截图内容覆盖任意文件」的原语（把 <c>D:\资料.docx</c> 写成 PNG，文件就废了）。
    /// 这里把可写根目录收窄到「临时目录 / 本程序配置目录 / 程序自身目录」三处，
    /// 其它路径一律拒绝并说明该往哪里写。
    /// </para>
    /// <para>
    /// 只做「根目录归属」判断，不重命名用户给的文件名 —— 工具的价值就在于让人指定一个
    /// 记得住的位置；越界时报错比静默改写路径更容易排查。
    /// </para>
    /// </summary>
    static string SafeWritePath(string path, string requiredExt)
    {
        if (!Path.IsPathRooted(path))
            throw new Exception($"savePath 必须是绝对路径：{path}");
        var full = Path.GetFullPath(path);
        if (requiredExt.Length > 0 && !full.EndsWith(requiredExt, StringComparison.OrdinalIgnoreCase))
            throw new Exception($"savePath 的扩展名必须是 {requiredExt}：{full}");

        var roots = new[]
        {
            Path.GetTempPath(),
            AppPaths.ConfigDir,
            AppContext.BaseDirectory,
        };
        foreach (var root in roots)
        {
            try
            {
                var r = Path.GetFullPath(root);
                if (!r.EndsWith(Path.DirectorySeparatorChar)) r += Path.DirectorySeparatorChar;
                if (full.StartsWith(r, StringComparison.OrdinalIgnoreCase))
                {
                    var dir = Path.GetDirectoryName(full);
                    if (dir is { Length: > 0 }) Directory.CreateDirectory(dir);
                    return full;
                }
            }
            catch { }
        }
        throw new Exception(
            "savePath 只能写到这几个目录之内：" + string.Join("；", roots) +
            "。写到别处等于允许外部进程借截图/HAR 覆盖任意文件，已拒绝：" + full);
    }

    static string NetHar(JsonElement args)    {
        var s = Current ?? throw new Exception("内置浏览器尚未打开");
        var har = s.NetLog.ToHar(ArgStr(args, "contains", ""), ArgBool(args, "includeBodies", false), out var count);
        var savePath = ArgStr(args, "savePath", "").Trim();
        if (savePath.Length > 0)
        {
            savePath = SafeWritePath(savePath, ".har");
            File.WriteAllText(savePath, har, System.Text.Encoding.UTF8);
            return new JsonObject
            {
                ["saved"] = savePath,
                ["entries"] = count,
                ["bytes"] = System.Text.Encoding.UTF8.GetByteCount(har),
                ["hint"] = "可直接拖进 Chrome DevTools 的 Network 面板或 HAR Analyzer 查看。",
            }.ToJsonString();
        }
        // 不回整份 HAR：几百条事务带正文时能到几 MB，等于把一次工具调用变成一次大文件传输
        return new JsonObject
        {
            ["entries"] = count,
            ["bytes"] = System.Text.Encoding.UTF8.GetByteCount(har),
            ["preview"] = har.Length > 2000 ? har[..2000] + "…" : har,
            ["hint"] = "需要完整文件就再调一次并给 savePath。",
        }.ToJsonString();
    }

    static string ConsoleList(JsonElement args)
    {
        var s = Current ?? throw new Exception("内置浏览器尚未打开");
        var list = s.ConsoleLog.Query(
            ArgInt(args, "limit", 80),
            ArgStr(args, "level", ""),
            ArgBool(args, "withExceptions", true));
        var arr = new JsonArray();
        foreach (var c in list)
            arr.Add(new JsonObject
            {
                ["time"] = c.At,
                ["level"] = c.Kind,
                ["text"] = c.Text,
                ["url"] = c.Url,
                ["line"] = c.Line,
                ["stack"] = c.Stack,
            });
        return new JsonObject
        {
            ["count"] = arr.Count,
            ["total"] = s.ConsoleLog.Count,
            ["entries"] = arr,
        }.ToJsonString();
    }

    static string ConsoleEval(JsonElement args)
    {
        var expr = ArgStr(args, "expression", "");
        if (expr.Length == 0) throw new Exception("expression 不能为空");
        if (expr.Length > 100000) throw new Exception("表达式过长（上限 100000 字符）");
        var awaitPromise = ArgBool(args, "awaitPromise", true);

        var s = Current ?? throw new Exception("内置浏览器尚未打开");
        var view = s.View;
        if (view.IsDisposed) throw new Exception("内置浏览器窗口已关闭");
        if (!view.InvokeRequired)
            throw new InvalidOperationException("不能在 UI 线程上同步等待脚本执行（会死锁）");

        var tcs = new TaskCompletionSource<(bool Ok, string Value, string Error)>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        view.BeginInvoke(new Action(async () =>
        {
            try { tcs.TrySetResult(await s.EvalFullAsync(expr, awaitPromise)); }
            catch (Exception ex) { tcs.TrySetException(ex); }
        }));
        if (!tcs.Task.Wait(TimeSpan.FromSeconds(30)))
            throw new Exception("脚本执行超时（30 秒）");
        var (ok, val, err) = tcs.Task.GetAwaiter().GetResult();
        if (!ok) return new JsonObject { ["ok"] = false, ["error"] = err }.ToJsonString();
        return new JsonObject { ["ok"] = true, ["value"] = val }.ToJsonString();
    }

    static string DomQuery(JsonElement args)
    {
        var selector = ArgStr(args, "selector", "");
        if (selector.Length == 0) throw new Exception("selector 不能为空");
        var limit = ArgInt(args, "limit", 20);
        var withHtml = ArgBool(args, "withHtml", false);
        var inFrames = ArgBool(args, "inFrames", true);
        return OnUiReadLong(s => s.DomQueryAsync(selector, limit, withHtml, inFrames), 30, "DOM 查询");
    }

    static string DomHtml(JsonElement args)
    {
        var selector = ArgStr(args, "selector", "");
        var max = ArgInt(args, "maxChars", 20000);
        return OnUiReadLong(s => s.DomHtmlAsync(selector, max), 30, "读取 HTML");
    }

    static string ComputedStyle(JsonElement args)
    {
        var selector = ArgStr(args, "selector", "");
        var props = ArgStrArray(args, "props");
        return OnUiReadLong(s => s.ComputedStyleAsync(selector, props), 30, "读取计算样式");
    }

    static string AppStorage(JsonElement args)
    {
        var kind = ArgStr(args, "kind", "all");
        var origin = ArgStr(args, "origin", "");
        var allDomains = ArgBool(args, "allDomains", false);
        return OnUiReadLong(s => s.StorageAsync(kind, origin, allDomains), 30, "读取存储");
    }

    static string DomHighlight(JsonElement args)
    {
        var selector = ArgStr(args, "selector", "");
        if (selector.Length == 0) throw new Exception("selector 不能为空");
        var color = ArgStr(args, "color", "");
        return OnUiReadLong(s => s.HighlightAsync(selector, color), 30, "高亮元素");
    }

    static string DomScroll(JsonElement args)
    {
        var selector = ArgStr(args, "selector", "");
        if (selector.Length == 0) throw new Exception("selector 不能为空");
        return OnUiReadLong(s => s.ScrollIntoViewAsync(selector), 30, "滚动到元素");
    }

    static string NetThrottle(JsonElement args)
    {
        var offline = ArgBool(args, "offline", false);
        var latency = ArgInt(args, "latencyMs", 0);
        var down = ArgInt(args, "downloadKbps", 0);
        var up = ArgInt(args, "uploadKbps", 0);
        return OnUiReadLong(s => s.ThrottleAsync(offline, latency, down, up), 20, "设置网络条件");
    }

    static string BlockUrls(JsonElement args)
    {
        var patterns = ArgStrArray(args, "patterns");
        return OnUiReadLong(s => s.BlockUrlsAsync(patterns), 20, "设置 URL 拦截");
    }

    /// <summary>
    /// 截图。体积小就直接回图片（MCP 的 image content，AI 能直接看画面）；
    /// 体积大或用户指定了路径就落盘，避免一次工具调用搬几 MB 的 base64。
    /// </summary>
    static JsonObject Screenshot(JsonElement args)
    {
        var format = ArgStr(args, "format", "png");
        var quality = ArgInt(args, "quality", 75);
        var fullPage = ArgBool(args, "fullPage", false);
        var selector = ArgStr(args, "selector", "");
        var savePath = ArgStr(args, "savePath", "").Trim();

        var b64 = OnUiReadLong(s => s.ScreenshotAsync(format, quality, fullPage, selector), 60, "页面截图");
        if (b64.Length == 0) throw new Exception("截图失败：浏览器没有返回图像数据");

        var isJpeg = format.Equals("jpeg", StringComparison.OrdinalIgnoreCase) ||
                     format.Equals("jpg", StringComparison.OrdinalIgnoreCase);
        var mime = isJpeg ? "image/jpeg" : "image/png";
        var ext = isJpeg ? ".jpg" : ".png";

        if (savePath.Length == 0 && b64.Length > 2_000_000)   // ≈1.5MB 二进制
        {
            var dir = Path.Combine(Path.GetTempPath(), "m3u8dl-shots");
            Directory.CreateDirectory(dir);
            savePath = Path.Combine(dir, $"shot-{DateTime.Now:yyyyMMdd-HHmmss}{ext}");
        }
        if (savePath.Length > 0)
        {
            savePath = SafeWritePath(savePath, ext);
            File.WriteAllBytes(savePath, Convert.FromBase64String(b64));
            return new JsonObject
            {
                ["content"] = new JsonArray(
                    new JsonObject { ["type"] = "text", ["text"] = $"截图已保存：{savePath}" },
                    new JsonObject { ["type"] = "image", ["data"] = b64, ["mimeType"] = mime }),
            };
        }
        return new JsonObject
        {
            ["content"] = new JsonArray(
                new JsonObject { ["type"] = "image", ["data"] = b64, ["mimeType"] = mime }),
        };
    }

    static string SetEmulation(JsonElement args)
    {
        var ua = ArgStr(args, "userAgent", "");
        var platform = ArgStr(args, "platform", "");
        var lang = ArgStr(args, "language", "");
        var width = ArgInt(args, "width", 0);
        var height = ArgInt(args, "height", 0);
        var scaleEl = ArgDouble(args, "scale", 0);
        var mobile = ArgBool(args, "mobile", false);
        if (ua.Length == 0 && platform.Length == 0 && lang.Length == 0 && (width <= 0 || height <= 0))
            throw new Exception("至少给出 userAgent / platform / language 之一，或同时给出 width 与 height");
        return OnUiReadLong(
            s => s.EmulateAsync(ua, platform, lang, width, height, scaleEl, mobile), 20, "设置模拟");
    }

    static double ArgDouble(JsonElement a, string key, double fallback)
    {
        if (a.ValueKind == JsonValueKind.Object && a.TryGetProperty(key, out var v) &&
            v.ValueKind == JsonValueKind.Number) return v.GetDouble();
        return fallback;
    }

    static string[] ArgStrArray(JsonElement a, string key)
    {
        if (a.ValueKind != JsonValueKind.Object || !a.TryGetProperty(key, out var v)) return [];
        if (v.ValueKind == JsonValueKind.Array)
            return v.EnumerateArray()
                    .Where(x => x.ValueKind == JsonValueKind.String)
                    .Select(x => x.GetString() ?? "")
                    .Where(x => x.Length > 0)
                    .ToArray();
        if (v.ValueKind == JsonValueKind.String)
            return (v.GetString() ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return [];
    }
}
