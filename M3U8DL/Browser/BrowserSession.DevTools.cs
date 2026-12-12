using System.Text.Json;
using System.Text.Json.Nodes;

namespace M3U8DL.Browser;

/// <summary>
/// 内置浏览器的「开发者工具」能力层。
/// <para>
/// 目标是把 Chrome DevTools 的五个面板（Elements / Console / Network / Application / Performance）
/// 与 Emulation 全部搬进 MCP，让 AI 不必依赖用户截图就能看到页面内部：
/// 网络事务细节、控制台报错、计算样式、Cookie 与本地存储、完整页截图、渲染指标。
/// </para>
/// <para>
/// <b>安全边界</b>：这些方法只在 <see cref="McpDebugServer"/> 的回环监听上暴露，
/// 调用方必须已经过 Host / Origin 两道校验（见 McpDebugServer 的注释）。
/// </para>
/// </summary>
internal sealed partial class BrowserSession
{
    /// <summary>网络事务日志（含完整请求头 / 响应头 / 响应体），对应 Network 面板。</summary>
    public DevToolsNet NetLog { get; } = new();

    /// <summary>控制台与未捕获异常，对应 Console 面板。</summary>
    public DevToolsConsole ConsoleLog { get; } = new();

    /// <summary>原始 CDP 通道。DevTools 的任何面板能力最终都落在这一个方法上。</summary>
    public Task<string> CdpAsync(string method, string parametersJson)
        => Call(method, parametersJson.Length == 0 ? "{}" : parametersJson);

    /// <summary>
    /// 在页面里执行任意 JS（等价于 Console 面板输入框）。与只读的 <c>eval_dom</c> 不同，
    /// 这里允许 fetch / cookie / storage 等写操作 —— 复现登录态、注入测试桩都需要它。
    /// </summary>
    public async Task<(bool Ok, string Value, string Error)> EvalFullAsync(string expression, bool awaitPromise)
    {
        var payload = JsonSerializer.Serialize(new
        {
            expression,
            returnByValue = true,
            awaitPromise,
            userGesture = true,
            allowUnsafeEvalBlockedByCSP = true,
            timeout = 15000,
        });
        var raw = await Call("Runtime.evaluate", payload);
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            if (root.TryGetProperty("exceptionDetails", out var ex))
            {
                var text = Prop(ex, "text").ValueKind == JsonValueKind.String
                    ? Prop(ex, "text").GetString() ?? "" : "";
                var desc = Str(Prop(ex, "exception"), "description");
                return (false, "", desc.Length > 0 ? desc : text.Length > 0 ? text : "脚本执行异常");
            }
            var res = Prop(root, "result");
            if (res.ValueKind == JsonValueKind.Object && res.TryGetProperty("value", out var v))
            {
                return (true, v.ValueKind switch
                {
                    JsonValueKind.String => v.GetString() ?? "",
                    JsonValueKind.Null => "null",
                    JsonValueKind.Undefined => "undefined",
                    _ => v.GetRawText(),
                }, "");
            }
            var d = Str(res, "description");
            return (true, d.Length > 0 ? d : "", "");
        }
        catch (Exception ex) { return (false, "", "解析 CDP 返回失败：" + ex.Message); }
    }

    /// <summary>
    /// 截图（Page.captureScreenshot）。返回 base64 图像数据，由 MCP 层决定是回图片还是落盘。
    /// <paramref name="fullPage"/> 用 captureBeyondViewport 取整页，等价于 DevTools 的「完整尺寸截图」。
    /// </summary>
    public async Task<string> ScreenshotAsync(string format, int quality, bool fullPage, string selector)
    {
        var fmt = format.Equals("jpeg", StringComparison.OrdinalIgnoreCase) ||
                  format.Equals("jpg", StringComparison.OrdinalIgnoreCase) ? "jpeg" : "png";

        // 节点级截图：先按选择器量出该元素的盒子，再裁切。DevTools 的「Capture node screenshot」同款。
        if (selector.Length > 0)
        {
            var (ok, rectJson, err) = await EvalFullAsync(
                "(function(){var e=document.querySelector(" + JsonSerializer.Serialize(selector) + ");" +
                "if(!e)return '';var r=e.getBoundingClientRect();" +
                "return JSON.stringify({x:r.x,y:r.y,w:r.width,h:r.height});})()", false);
            if (!ok) throw new Exception("定位截图节点失败：" + err);
            if (rectJson.Length == 0 || rectJson == "null") throw new Exception("页面上找不到该选择器：" + selector);
            using var rd = JsonDocument.Parse(rectJson);
            var x = Num(rd.RootElement, "x");
            var y = Num(rd.RootElement, "y");
            var w = Num(rd.RootElement, "w");
            var h = Num(rd.RootElement, "h");
            if (w < 1 || h < 1) throw new Exception("节点尺寸为 0，无法截图（可能被隐藏）");
            var clip = JsonSerializer.Serialize(new
            {
                x, y, width = w, height = h, scale = 1,
            });
            var payload = $"{{\"format\":\"{fmt}\",\"clip\":{clip},\"captureBeyondViewport\":true"
                        + (fmt == "jpeg" ? $",\"quality\":{Math.Clamp(quality, 10, 100)}" : "") + "}";
            return DataOf(await Call("Page.captureScreenshot", payload));
        }

        string Params(bool beyond) =>
            $"{{\"format\":\"{fmt}\",\"captureBeyondViewport\":{(beyond ? "true" : "false")}"
            + (fmt == "jpeg" ? $",\"quality\":{Math.Clamp(quality, 10, 100)}" : "") + "}";

        var json = await Call("Page.captureScreenshot", Params(fullPage));
        var data = DataOf(json);
        if (data.Length > 0) return data;
        // captureBeyondViewport 在部分显卡/合成路径上直接返回空，退回视口内截图
        return DataOf(await Call("Page.captureScreenshot", Params(false)));
    }

    static string DataOf(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return Str(doc.RootElement, "data");
        }
        catch { return ""; }
    }

    /// <summary>
    /// 导出 Cookie / localStorage / sessionStorage，对应 DevTools「Application」面板。
    /// <para>
    /// Cookie 走 <c>Storage.getCookies</c>，能拿到 HttpOnly —— 短剧站的鉴权 Cookie 基本都是 HttpOnly，
    /// 用 <c>document.cookie</c> 永远读不到，这也是以前「Cookie 明明有、请求就是 401」的根源。
    /// </para>
    /// </summary>
    public async Task<string> StorageAsync(string kind, string origin, bool allDomains)
    {
        var k = kind.Trim().ToLowerInvariant();
        var o = origin.Trim();
        var result = new JsonObject();

        if (k is "" or "all" or "cookies" or "cookie")
        {
            // DevTools 的 Application 面板只列当前站点的 Cookie。默认照此收敛：
            // 浏览器 profile 里存着这个用户所有站点的登录凭据，无关站点的 cookie
            // 既没有诊断价值，也不该被一次调试调用顺手带出去。
            var host = HostOf(o);
            var raw = await Call("Storage.getCookies", "{}");
            var all = CookiesOf(raw);
            result["cookieScope"] = allDomains ? "all-domains" : (host.Length > 0 ? host : "unknown");
            result["cookieTotal"] = all.Count;
            result["cookies"] = allDomains || host.Length == 0 ? all : FilterCookies(all, host);
        }

        if (k is "" or "all" or "local" or "localstorage" or "session" or "sessionstorage")
        {
            if (o.Length == 0)
            {
                var (ok, val, _) = await EvalFullAsync("location.origin", false);
                o = ok ? val : "";
            }
            result["origin"] = o;
            if (k is not ("session" or "sessionstorage"))
                result["localStorage"] = await DomStorageAsync(o, true);
            if (k is not ("local" or "localstorage"))
                result["sessionStorage"] = await DomStorageAsync(o, false);
        }

        return result.ToJsonString();
    }

    async Task<JsonObject> DomStorageAsync(string origin, bool local)
    {
        var node = new JsonObject();
        if (origin.Length == 0 || origin == "null")
        {
            node["error"] = "取不到页面 origin（可能是 about:blank）";
            return node;
        }
        var storageId = JsonSerializer.Serialize(new { securityOrigin = origin, isLocalStorage = local });
        try
        {
            await Call("DOMStorage.enable", "{}");
            var raw = await Call("DOMStorage.getDOMStorageItems",
                "{\"storageId\":" + storageId + "}");
            using var doc = JsonDocument.Parse(raw);
            var items = new JsonObject();
            var entries = Prop(doc.RootElement, "entries");
            if (entries.ValueKind == JsonValueKind.Array)
            {
                foreach (var pair in entries.EnumerateArray())
                {
                    if (pair.ValueKind != JsonValueKind.Array || pair.GetArrayLength() < 2) continue;
                    var key = pair[0].ValueKind == JsonValueKind.String ? pair[0].GetString() ?? "" : "";
                    var val = pair[1].ValueKind == JsonValueKind.String ? pair[1].GetString() ?? "" : "";
                    if (key.Length > 0) items[key] = val.Length > 4096 ? val[..4096] + "…" : val;
                }
            }
            node["items"] = items;
            node["count"] = items.Count;
        }
        catch (Exception ex) { node["error"] = ex.Message; }
        return node;
    }

    /// <summary>从 origin（或当前页地址）里取 host；取不到返回空串。</summary>
    string HostOf(string origin)
    {
        var candidates = new List<string>();
        if (origin.Length > 0) candidates.Add(origin);
        var live = LiveUrl;
        if (live.Length > 0) candidates.Add(live);
        foreach (var c in candidates)
        {
            if (Uri.TryCreate(c, UriKind.Absolute, out var u) && u.Host.Length > 0) return u.Host;
            // origin 形如 https://a.com，LiveUrl 形如 https://a.com/ep-1/
        }
        return "";
    }

    /// <summary>按当前站点过滤 Cookie：域名相同，或 Cookie 的域是当前 host 的父域（.a.com ← www.a.com）。</summary>
    static JsonArray FilterCookies(JsonArray all, string host)
    {
        var kept = new JsonArray();
        foreach (var node in all)
        {
            if (node is not JsonObject c) continue;
            var domain = c["domain"]?.GetValue<string>() ?? "";
            var d = domain.TrimStart('.');
            if (d.Length == 0 ||
                host.Equals(d, StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith("." + d, StringComparison.OrdinalIgnoreCase))
                kept.Add(c.DeepClone());
        }
        return kept;
    }

    static JsonArray CookiesOf(string raw)
    {
        var arr = new JsonArray();
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var cookies = Prop(doc.RootElement, "cookies");
            if (cookies.ValueKind != JsonValueKind.Array) return arr;
            foreach (var c in cookies.EnumerateArray())
            {
                var name = Str(c, "name");
                var value = Str(c, "value");
                arr.Add(new JsonObject
                {
                    ["name"] = name,
                    ["value"] = value.Length > 2000 ? value[..2000] + "…" : value,
                    ["domain"] = Str(c, "domain"),
                    ["path"] = Str(c, "path"),
                    ["httpOnly"] = Prop(c, "httpOnly").ValueKind == JsonValueKind.True,
                    ["secure"] = Prop(c, "secure").ValueKind == JsonValueKind.True,
                    ["session"] = Prop(c, "session").ValueKind == JsonValueKind.True,
                    ["expires"] = Prop(c, "expires").ValueKind == JsonValueKind.Number ? c.GetProperty("expires").GetDouble() : 0,
                });
            }
        }
        catch { }
        return arr;
    }

    /// <summary>
    /// 计算样式（DevTools「Computed」标签页）。只回传请求的属性；不传属性则回传常用布局/可见性一组。
    /// </summary>
    public async Task<string> ComputedStyleAsync(string selector, string[] props)
    {
        if (selector.Length == 0) throw new Exception("selector 不能为空");
        var nodeId = await ResolveNodeIdAsync(selector);
        if (nodeId == 0) throw new Exception("页面上找不到该选择器：" + selector);

        await Call("CSS.enable", "{}");
        var raw = await Call("CSS.getComputedStyleForNode", "{\"nodeId\":" + nodeId + "}");
        var wanted = props.Length == 0
            ? new HashSet<string>(new[]
              {
                  "display", "visibility", "opacity", "position", "z-index", "overflow",
                  "width", "height", "top", "left", "transform", "pointer-events",
                  "background-color", "color", "font-size", "cursor",
              }, StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(props, StringComparer.OrdinalIgnoreCase);

        var map = new JsonObject();
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var list = Prop(doc.RootElement, "computedStyle");
            if (list.ValueKind == JsonValueKind.Array)
                foreach (var item in list.EnumerateArray())
                {
                    var name = Str(item, "name");
                    if (name.Length == 0 || !wanted.Contains(name)) continue;
                    map[name] = Str(item, "value");
                }
        }
        catch { }

        return new JsonObject
        {
            ["selector"] = selector,
            ["nodeId"] = nodeId,
            ["style"] = map,
            ["requested"] = props.Length,
            ["returned"] = map.Count,
        }.ToJsonString();
    }

    static int NodeId(JsonElement el)
    {
        var v = Prop(el, "nodeId");
        return v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : 0;
    }

    /// <summary>按 CSS 选择器解析出 DOM 域的 nodeId；找不到返回 0。</summary>
    async Task<int> ResolveNodeIdAsync(string selector)
    {
        var rootRaw = await Call("DOM.getDocument", "{\"depth\":0,\"pierce\":true}");
        int rootId;
        try
        {
            using var d = JsonDocument.Parse(rootRaw);
            rootId = NodeId(Prop(d.RootElement, "root"));
        }
        catch { rootId = 0; }
        if (rootId == 0) return 0;

        var q = await Call("DOM.querySelector",
            "{\"nodeId\":" + rootId + ",\"selector\":" + JsonSerializer.Serialize(selector) + "}");
        try
        {
            using var d = JsonDocument.Parse(q);
            return NodeId(d.RootElement);
        }
        catch { return 0; }
    }

    /// <summary>
    /// 高亮元素（DevTools「Elements」里选中节点时页面上的那块浮层）。
    /// 配合 <see cref="ScreenshotAsync"/> 就能把「到底哪个元素在挡播放按钮」直接拍给 AI 看。
    /// </summary>
    public async Task<string> HighlightAsync(string selector, string color)
    {
        var nodeId = await ResolveNodeIdAsync(selector);
        if (nodeId == 0) throw new Exception("页面上找不到该选择器：" + selector);
        await Call("Overlay.enable", "{}");
        var rgba = string.IsNullOrWhiteSpace(color) ? "rgba(255,80,0,0.45)" : color;
        var payload = new JsonObject
        {
            ["highlightConfig"] = new JsonObject
            {
                ["showInfo"] = true,
                ["contentColor"] = new JsonObject { ["r"] = 255, ["g"] = 80, ["b"] = 0, ["a"] = 0.45 },
                ["paddingColor"] = new JsonObject { ["r"] = 0, ["g"] = 160, ["b"] = 255, ["a"] = 0.25 },
                ["borderColor"] = new JsonObject { ["r"] = 255, ["g"] = 0, ["b"] = 0, ["a"] = 0.8 },
            },
            ["nodeId"] = nodeId,
        };
        await Call("Overlay.highlightNode", payload.ToJsonString());
        return new JsonObject
        {
            ["selector"] = selector,
            ["nodeId"] = nodeId,
            ["color"] = rgba,
            ["hint"] = "浮层只存在于页面上，截图后才看得到；用完调 clear_emulation 之外无需处理，重新导航即消失。",
        }.ToJsonString();
    }

    /// <summary>把元素滚到视口内（DevTools 右键「Scroll into view」）。定位点击坐标前必做。</summary>
    public async Task<string> ScrollIntoViewAsync(string selector)
    {
        var nodeId = await ResolveNodeIdAsync(selector);
        if (nodeId == 0) throw new Exception("页面上找不到该选择器：" + selector);
        await Call("DOM.scrollIntoViewIfNeeded", "{\"nodeId\":" + nodeId + "}");
        // 顺手取一次盒子，便于紧接着 click_at
        var box = await Call("DOM.getBoxModel", "{\"nodeId\":" + nodeId + "}");
        var center = new JsonObject();
        try
        {
            using var d = JsonDocument.Parse(box);
            var quad = Prop(Prop(d.RootElement, "model"), "content");
            if (quad.ValueKind == JsonValueKind.Array && quad.GetArrayLength() >= 8)
            {
                var xs = new List<double>();
                var ys = new List<double>();
                for (var i = 0; i < 8; i += 2)
                {
                    xs.Add(quad[i].GetDouble());
                    ys.Add(quad[i + 1].GetDouble());
                }
                center["x"] = Math.Round(xs.Average(), 1);
                center["y"] = Math.Round(ys.Average(), 1);
            }
        }
        catch { }
        return new JsonObject
        {
            ["selector"] = selector,
            ["nodeId"] = nodeId,
            ["center"] = center,
            ["hint"] = "center 可直接作为 click_at 的坐标。",
        }.ToJsonString();
    }

    /// <summary>
    /// 网络条件模拟（DevTools「Network conditions」：离线 / 限速）。
    /// 排查「同一地址在弱网下播放器直接放弃」这类问题时，这是唯一能复现的手段。
    /// </summary>
    public async Task<string> ThrottleAsync(bool offline, int latencyMs, int downloadKbps, int uploadKbps)
    {
        var payload = new JsonObject
        {
            ["offline"] = offline,
            ["latency"] = Math.Max(0, latencyMs),
            // CDP 用字节/秒，-1 表示不限制
            ["downloadThroughput"] = downloadKbps <= 0 ? -1 : downloadKbps * 1024 / 8,
            ["uploadThroughput"] = uploadKbps <= 0 ? -1 : uploadKbps * 1024 / 8,
        };
        await Call("Network.emulateNetworkConditions", payload.ToJsonString());
        var restored = !offline && latencyMs <= 0 && downloadKbps <= 0 && uploadKbps <= 0;
        return new JsonObject
        {
            ["offline"] = offline,
            ["latencyMs"] = latencyMs,
            ["downloadKbps"] = downloadKbps,
            ["uploadKbps"] = uploadKbps,
            ["restored"] = restored,
            ["hint"] = restored ? "已恢复正常网络" : "条件已生效，重新加载页面才会全部命中",
        }.ToJsonString();
    }

    /// <summary>URL 拦截（DevTools「Block request URL」）。验证「哪个接口其实可有可无」时非常有效。</summary>
    public async Task<string> BlockUrlsAsync(string[] patterns)
    {
        var list = new JsonArray();
        foreach (var p in patterns) list.Add(JsonValue.Create(p));
        await Call("Network.setBlockedURLs", "{\"urls\":" + list.ToJsonString() + "}");
        return new JsonObject
        {
            ["blocked"] = list.Count,
            ["patterns"] = list.DeepClone(),
            ["hint"] = "支持 * 通配（如 *ads*）。传空数组即全部解除。",
        }.ToJsonString();
    }

    /// <summary>设备/UA 模拟（DevTools 的 Device Toolbar）。</summary>
    public async Task<string> EmulateAsync(string userAgent, string platform, string language,
                                           int width, int height, double scale, bool mobile)
    {
        var applied = new JsonObject();
        if (userAgent.Length > 0 || platform.Length > 0 || language.Length > 0)
        {
            var ua = userAgent.Length > 0 ? userAgent : "";
            var payload = new JsonObject
            {
                ["userAgent"] = ua,
                ["platform"] = platform,
            };
            if (language.Length > 0) payload["acceptLanguage"] = language;
            await Call("Emulation.setUserAgentOverride", payload.ToJsonString());
            applied["userAgent"] = ua;
            applied["platform"] = platform;
            applied["language"] = language;
        }
        if (width > 0 && height > 0)
        {
            await Call("Emulation.setDeviceMetricsOverride", JsonSerializer.Serialize(new
            {
                width,
                height,
                deviceScaleFactor = scale <= 0 ? 1 : scale,
                mobile,
            }));
            applied["viewport"] = $"{width}x{height}";
            applied["scale"] = scale <= 0 ? 1 : scale;
            applied["mobile"] = mobile;
        }
        return applied.ToJsonString();
    }

    /// <summary>撤销全部模拟（UA / 视口），回到真实环境。</summary>
    public async Task<string> ClearEmulationAsync()
    {
        await Call("Emulation.clearDeviceMetricsOverride", "{}");
        await Call("Emulation.setUserAgentOverride", "{\"userAgent\":\"\"}");
        return "已撤销 UA 与视口模拟";
    }

    /// <summary>渲染与运行时指标（DevTools「Performance」面板的 Metrics 一栏）。</summary>
    public async Task<string> MetricsAsync()
    {
        await Call("Performance.enable", "{}");
        var raw = await Call("Performance.getMetrics", "{}");
        var map = new JsonObject();
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var metrics = Prop(doc.RootElement, "metrics");
            if (metrics.ValueKind == JsonValueKind.Array)
                foreach (var m in metrics.EnumerateArray())
                {
                    var name = Str(m, "name");
                    var val = Prop(m, "value");
                    if (name.Length == 0) continue;
                    map[name] = val.ValueKind == JsonValueKind.Number
                        ? JsonValue.Create(Math.Round(val.GetDouble(), 3))
                        : JsonValue.Create(val.ToString());
                }
        }
        catch { }
        return new JsonObject
        {
            ["metrics"] = map,
            ["note"] = "Nodes / Documents / Frames / JSEventListeners / LayoutCount / RecalcStyleCount / "
                     + "ScriptDuration / TaskDuration / JSHeapUsedSize 是排查卡顿与泄漏的关键项",
        }.ToJsonString();
    }

    /// <summary>元素查询（DevTools「Elements」面板的检索能力），返回结构化摘要而不是整段 HTML。</summary>
    public async Task<string> DomQueryAsync(string selector, int limit, bool withHtml, bool inFrames)
    {
        if (selector.Length == 0) throw new Exception("selector 不能为空");
        var lim = Math.Clamp(limit, 1, 200);
        var sel = JsonSerializer.Serialize(selector);
        // inFrames：跨域 iframe 的 DOM 取不到，同源 iframe 可以。短剧站播放器多在 iframe 里。
        var expr =
            "(function(){var sel=" + sel + ";var lim=" + lim + ";var withHtml=" + (withHtml ? "true" : "false") + ";" +
            "function pack(e){var r;try{r=e.getBoundingClientRect();}catch(x){r={x:0,y:0,width:0,height:0};}" +
            "var cs;try{cs=getComputedStyle(e);}catch(x){cs=null;}" +
            "var a={};for(var i=0;i<e.attributes.length;i++){a[e.attributes[i].name]=e.attributes[i].value;}" +
            "var t=(e.textContent||'').replace(/\\s+/g,' ').trim();" +
            "return {tag:(e.tagName||'').toLowerCase(),id:e.id||'',cls:(typeof e.className==='string'?e.className:'')," +
            "text:t.slice(0,300),attrs:a,rect:{x:Math.round(r.x),y:Math.round(r.y),w:Math.round(r.width),h:Math.round(r.height)}," +
            "visible:!!(cs&&cs.display!=='none'&&cs.visibility!=='hidden'&&r.width>0&&r.height>0)," +
            "value:(e.value===undefined?'':String(e.value)).slice(0,200)," +
            "html:withHtml?(e.outerHTML||'').slice(0,20000):''};}" +
            "var out=[];var docs=[document];" +
            (inFrames ? "var fs=document.querySelectorAll('iframe');for(var f=0;f<fs.length;f++){try{var d=fs[f].contentDocument;if(d)docs.push(d);}catch(e){}}" : "") +
            "for(var k=0;k<docs.length;k++){var els;try{els=docs[k].querySelectorAll(sel);}catch(e){continue;}" +
            "for(var i=0;i<els.length&&out.length<lim;i++)out.push(pack(els[i]));}" +
            "return JSON.stringify({count:out.length,frames:docs.length,items:out});})()";
        var (ok, val, err) = await EvalFullAsync(expr, false);
        if (!ok) throw new Exception("DOM 查询失败：" + err);
        return val;
    }

    /// <summary>取元素 outerHTML（DevTools「Copy outerHTML」）。selector 为空时取整页文档。</summary>
    public async Task<string> DomHtmlAsync(string selector, int maxChars)
    {
        var max = Math.Clamp(maxChars, 1000, 400000);
        var expr = selector.Length == 0
            ? "document.documentElement.outerHTML.slice(0," + max + ")"
            : "(function(){var e=document.querySelector(" + JsonSerializer.Serialize(selector) + ");" +
              "return e?e.outerHTML.slice(0," + max + "):'';})()";
        var (ok, val, err) = await EvalFullAsync(expr, false);
        if (!ok) throw new Exception("取 HTML 失败：" + err);
        return val;
    }

    static double Num(JsonElement el, string name)
    {
        var v = Prop(el, name);
        return v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
    }

    // ---------------- CDP 事件入口（由 BrowserSession 的 Network/Runtime 处理器转进来） ----------------

    void DevToolsOnRequest(JsonElement root, string id, string url, string page)
    {
        var req = Prop(root, "request");
        NetLog.OnRequest(id, url, Str(req, "method"), Str(root, "type"), page, Str(req, "postData"));
    }

    void DevToolsOnResponse(JsonElement root, string id)
    {
        var resp = Prop(root, "response");
        var statusEl = Prop(resp, "status");
        var status = statusEl.ValueKind == JsonValueKind.Number && statusEl.TryGetInt32(out var s) ? s : 0;
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        MergeHeaders(headers, Prop(resp, "headers"));
        var len = HeaderNumber(Prop(resp, "headers"), "content-length");
        NetLog.OnResponse(id, status, Str(resp, "statusText"), Str(resp, "mimeType"),
                          Str(resp, "protocol"), headers, len,
                          Prop(resp, "fromCache").ValueKind == JsonValueKind.True,
                          Prop(resp, "fromDiskCache").ValueKind == JsonValueKind.True);
    }

    void OnConsoleApi(object? sender, Microsoft.Web.WebView2.Core.CoreWebView2DevToolsProtocolEventReceivedEventArgs e)
    {
        if (!ConsoleLog.Enabled) return;
        try
        {
            using var doc = ToDoc(e.ParameterObjectAsJson);
            ConsoleLog.AddConsoleEvent(doc.RootElement);
        }
        catch { }
    }

    void OnExceptionThrown(object? sender, Microsoft.Web.WebView2.Core.CoreWebView2DevToolsProtocolEventReceivedEventArgs e)
    {
        if (!ConsoleLog.Enabled) return;
        try
        {
            using var doc = ToDoc(e.ParameterObjectAsJson);
            ConsoleLog.AddExceptionEvent(doc.RootElement);
            // 未捕获异常也要进主日志：用户看到的「程序没反应」常常就是这里报错
            var d = Prop(doc.RootElement, "exceptionDetails");
            var text = Str(d, "text");
            var desc = Str(Prop(d, "exception"), "description");
            Log.Warn("控制台", AnalysisLog.OneLine(desc.Length > 0 ? desc : text, 200));
        }
        catch { }
    }
}
