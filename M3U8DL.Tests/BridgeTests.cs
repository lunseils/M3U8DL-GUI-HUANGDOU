using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Reflection;
using System.Text;

namespace M3U8DL.Tests;

/// <summary>
/// 浏览器插件接收端的回归：手写的 HTTP 解析 + 来源校验是自研代码，
/// 一旦解析错位，插件就永远连不上，所以这里必须真起监听、真发请求。
/// 端口从 21000 起，避开真实程序常用的 18923，测试之间也互不干扰。
/// </summary>
internal static class BridgeTests
{
    static readonly MethodInfo CheckMi =
        typeof(Tests).GetMethod("Check", BindingFlags.Static | BindingFlags.NonPublic)!;

    static void Check(string name, bool ok, string detail = "") =>
        CheckMi.Invoke(null, new object?[] { name, ok, detail });

    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(6) };

    public static void Run()
    {
        Console.WriteLine("=== 6) 浏览器插件接收端 ===");
        IngestTests();
        OriginTests();
        OriginSpoofTests();
        IncompleteBodyTests();
        FallbackTests();
        DigestTests();
        ActivationTests();
    }

    /// <summary>
    /// 自动唤醒的底座：命令行认得出 m3u8dl://、单实例抢得住、唤回事件送得到。
    /// 这三条任何一条坏了，插件那边就只剩「请手动打开程序」。
    /// </summary>
    static void ActivationTests()
    {
        Check("插件唤醒参数被识别", Activation.LooksLikeWake(new[] { "m3u8dl://wake" }));
        Check("协议名大小写不敏感", Activation.LooksLikeWake(new[] { "M3U8DL://wake" }));
        Check("普通启动不算唤醒", !Activation.LooksLikeWake(Array.Empty<string>()));
        Check("没有参数不算唤醒", !Activation.LooksLikeWake(null));
        Check("别的协议不算唤醒", !Activation.LooksLikeWake(new[] { "https://example.com/" }));
        Check("空白参数被忽略", !Activation.LooksLikeWake(new[] { "", "   " }));

        var cmd = Activation.CommandFor(@"D:\Tools\M3U8DL.exe");
        Check("协议命令行带引号且带 %1",
            cmd.StartsWith("\"") && cmd.Contains("M3U8DL.exe\"") && cmd.EndsWith("\"%1\""), cmd);

        // 用独一份的内核对象名字。否则用户正开着 M3U8DL 时，这里抢的就是他那份 Mutex、
        // 唤回事件也会被真程序先接走，两条断言会假报错（环境问题伪装成 bug）。
        Activation.Release();
        Activation.InstanceScope = $"M3U8DL.Tests.{Environment.ProcessId}";
        try
        {
            Check("第一个实例拿得到单实例锁", Activation.TryOwnInstance());
            Check("第二个实例拿不到（不会开出第二份程序）", !Activation.TryOwnInstance());

            var showed = new ManualResetEventSlim();
            Activation.ListenShow(() => showed.Set());
            var signaled = Activation.NotifyRunningInstance();
            var got = showed.Wait(2000);
            Check("唤回事件能送到已在跑的实例", got, $"set={signaled} listening={Activation.Listening} err={Activation.LastError}");
        }
        finally
        {
            Activation.Release();
            Activation.InstanceScope = "M3U8DL";
        }
    }

    /// <summary>正常推送：body 是 7 字段纯文本，ingest 必须收到原文，响应里带 added。</summary>
    static void IngestTests()
    {
        var got = "";
        var port = FreePort(21000);
        BridgePush last = default;
        using var server = new BridgeServer(push =>
        {
            got = push.Text;
            last = push;
            return (2, new List<string> { "第3行：该 URL 已在队列中，已跳过" });
        });
        var actual = server.Start(port);
        Check("接收端成功监听", actual == port, $"{actual} vs {port}");

        var line1 = "第01集|https://cdn.example.com/a.m3u8?auth=1|https://page.example/|Mozilla/5.0|sid=abc; t=1|https://page.example|x-cdn-auth-value";
        var line2 = "第02集|https://cdn.example.com/b.m3u8|https://page.example/||||";

        var res = Post(actual, $"/tasks", line1 + "\n" + line2, "text/plain;charset=UTF-8", "chrome-extension://abcdefghijklmnop");
        Check("POST /tasks 返回 200", res.Status == HttpStatusCode.OK, res.Status.ToString());
        Check("ingest 收到完整两行", got.Split('\n').Length == 2 && got.Contains("第02集"), got);
        Check("响应回带 added 计数", res.Body.Contains("\"added\":2"), res.Body);
        Check("响应回带 skipped 明细", res.Body.Contains("已在队列中"), res.Body);

        // 7 字段能被程序侧的解析器原样吃下（这是整条链路的关键契约）
        var ok1 = TaskLines.TryParse(line1, 1, out var p1, out var why1);
        Check("7 字段行可被 TaskLines 解析", ok1, why1);
        Check("x-cdn-auth 落到请求头", ok1 && p1.Headers.Contains("x-cdn-auth: x-cdn-auth-value"),
              string.Join(" | ", p1.Headers));

        // JSON 形式也要能用（便于用 curl 手工调试）
        var json = Post(actual, "/tasks", "{\"lines\":[\"第03集|https://cdn.example.com/c.m3u8\"]}",
                        "application/json", "");
        Check("JSON body 也能解析", json.Status == HttpStatusCode.OK && got.Contains("第03集"), got);

        // 批量推送带剧名/总集数：程序据此把逐条推送聚合成一条通知
        var meta = Post(actual, "/tasks",
                        "{\"title\":\"演示短剧\",\"total\":8,\"lines\":[\"第04集|https://cdn.example.com/d.m3u8\"]}",
                        "application/json", "");
        Check("JSON 带剧名/集数可解析", meta.Status == HttpStatusCode.OK && last.Title == "演示短剧" && last.Total == 8,
              $"{last.Title}/{last.Total}");

        // ping 给插件做连通性探测
        var ping = Get(actual, "/ping", "chrome-extension://abcdefghijklmnop");
        Check("GET /ping 返回 M3U8DL 标识", ping.Status == HttpStatusCode.OK && ping.Body.Contains("\"app\":\"M3U8DL\""), ping.Body);
        Check("CORS 头回显扩展来源", ping.Headers.Contains("chrome-extension://abcdefghijklmnop"), ping.Headers);

        var miss = Get(actual, "/nope", "chrome-extension://abcdefghijklmnop");
        Check("未知路径返回 404", miss.Status == HttpStatusCode.NotFound, miss.Status.ToString());

        // 超大包：服务端读完头就判 413 并断开，客户端此时可能还在写 body，
        // 拿到「连接被重置」也算正确拒绝 —— 关键是别把 1MB+ 收进来再处理。
        // 注意上限是 BridgeServer.MaxBody = 1MB（为了容纳 100+ 集的三段式任务行，
        // 每行可带几十个请求头），所以「超大」必须超过 1MB；300KB 现在属于合法请求。
        var bigRejected = false;
        try
        {
            var big = Post(actual, "/tasks", new string('x', 1200 * 1024), "text/plain",
                           "chrome-extension://abcdefghijklmnop");
            bigRejected = big.Status == HttpStatusCode.RequestEntityTooLarge;
        }
        catch (HttpRequestException) { bigRejected = true; }
        catch (IOException) { bigRejected = true; }
        catch (TaskCanceledException) { bigRejected = true; }   // 服务端直接断开连接
        Check("超大请求体被拒绝（>1MB）", bigRejected);

        server.Stop();
        Check("Stop 之后端口释放", server.Port == 0, server.Port.ToString());
    }

    /// <summary>
    /// 推送聚合：一集一条地推上来，程序只该说一句话 ——「《剧名》共 N 集 · 已加入 X 个任务」。
    /// 断言的是结算时机与文案，纯逻辑不碰 UI。
    /// </summary>
    static void DigestTests()
    {
        var quiet = TimeSpan.FromMilliseconds(1200);
        var maxWait = TimeSpan.FromSeconds(8);

        // 1) 手动推单条（没有剧名、没有集数）：静默窗口一过就结算
        var d1 = new PushDigest();
        d1.Add(null, 0, 1, 0);
        Check("单条推送：未静默完不结算", !d1.ReadyToFlush(TimeSpan.Zero, TimeSpan.Zero, quiet, maxWait));
        Check("单条推送：静默后结算", d1.ReadyToFlush(quiet, quiet, quiet, maxWait));
        Check("单条推送文案", d1.Message().Contains("已加入 1 个任务"), d1.Message());

        // 2) 8 集逐条推：没收齐时不结算（否则用户会看到半句话就结束）
        var d2 = new PushDigest();
        for (var ep = 1; ep <= 7; ep++) d2.Add("演示短剧", 8, 1, 0);
        Check("没抓齐：静默也不结算", !d2.ReadyToFlush(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5), quiet, maxWait));
        d2.Add("演示短剧", 8, 1, 0);
        Check("收齐后立刻结算", d2.ReadyToFlush(quiet, TimeSpan.FromSeconds(6), quiet, maxWait));
        Check("聚合文案带剧名与集数",
              d2.Message() == "🧩 演示短剧 · 共 8 集 · 已加入 8 个任务", d2.Message());
        Check("结算文案里没有逐条痕迹", !d2.Message().Contains("第0"), d2.Message());

        // 3) 重复也算收齐：8 集里 2 条重复被程序判掉
        var d3 = new PushDigest();
        d3.Add("演示短剧", 8, 6, 2);
        Check("重复也计入收齐", d3.ReadyToFlush(quiet, quiet, quiet, maxWait));
        Check("文案区分新增与重复",
              d3.Message().Contains("已加入 6 个任务") && d3.Message().Contains("2 条重复已跳过"), d3.Message());

        // 4) 某几集抓失败：等够兜底时间也得说话，并点出漏了几集
        var d4 = new PushDigest();
        d4.Add("演示短剧", 8, 6, 0);
        Check("未收齐且没超时：继续等", !d4.ReadyToFlush(TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(3), quiet, maxWait));
        Check("未收齐但超时：结算", d4.ReadyToFlush(TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(9), quiet, maxWait));
        Check("文案点出漏抓集数", d4.Message().Contains("2 集没抓到"), d4.Message());

        // 5) 整批都是重复：不该说「已加入 0 个任务」
        var d5 = new PushDigest();
        d5.Add("演示短剧", 3, 0, 3);
        Check("全重复文案", d5.Message() == "🧩 演示短剧 · 共 3 集 · 全部已在队列中（3 条重复）", d5.Message());

        // 6) 结算后清空，不影响下一批
        d5.Reset();
        Check("Reset 后为空", d5.Empty && !d5.ReadyToFlush(quiet, quiet, quiet, maxWait), d5.Message());
    }

    /// <summary>来源校验：网页（http origin）不能往这里塞任务，扩展可以，空 Origin（curl）放行。</summary>
    static void OriginTests()
    {
        var port = FreePort(21100);
        using var server = new BridgeServer(_ => (1, new List<string>()));
        var actual = server.Start(port);

        var evil = Post(actual, "/tasks", "x|https://a/b.m3u8", "text/plain", "https://evil.example");
        Check("普通网页来源被 403", evil.Status == HttpStatusCode.Forbidden, evil.Status.ToString());

        var ok = Post(actual, "/tasks", "x|https://a/b.m3u8", "text/plain", "chrome-extension://abc");
        Check("扩展来源放行", ok.Status == HttpStatusCode.OK, ok.Status.ToString());

        var none = Post(actual, "/tasks", "x|https://a/b.m3u8", "text/plain", "");
        Check("空 Origin（curl 调试）放行", none.Status == HttpStatusCode.OK, none.Status.ToString());

        // 预检请求必须回 204，否则将来改成 JSON 就会被浏览器拦
        var pre = Post(actual, "/tasks", "", "text/plain", "chrome-extension://abc", method: "OPTIONS");
        Check("OPTIONS 预检返回 204", pre.Status == HttpStatusCode.NoContent, pre.Status.ToString());
        Check("预检放行 Private Network Access", pre.Headers.Contains("Allow-Private-Network"), pre.Headers);
    }

    /// <summary>
    /// Origin 前缀绕过（P1-1）：旧实现用 StartsWith("http://localhost")，
    /// http://localhost.evil.com / http://127.0.0.1.evil.com 都能命中，普通网页即可推任务。
    /// 既测判定函数本身，也测真实监听下的响应码。
    /// </summary>
    static void OriginSpoofTests()
    {
        var allow = typeof(BridgeServer).GetMethod("OriginAllowed",
            BindingFlags.Static | BindingFlags.NonPublic)!;
        bool Ok(string origin) => (bool)allow.Invoke(null, [origin])!;

        Check("Origin 判定：扩展来源放行", Ok("chrome-extension://abcdefghijklmnop"));
        Check("Origin 判定：http 回环放行", Ok("http://127.0.0.1:3000"));
        Check("Origin 判定：localhost 回环放行", Ok("http://localhost:18923"));
        Check("Origin 判定：IPv6 回环放行", Ok("http://[::1]:3000"));
        Check("Origin 判定：空 Origin 放行（命令行调试）", Ok(""));
        Check("Origin 判定：localhost.evil.com 被拒", !Ok("http://localhost.evil.com"));
        Check("Origin 判定：127.0.0.1.evil.com 被拒", !Ok("http://127.0.0.1.evil.com"));
        Check("Origin 判定：公网域名被拒", !Ok("https://evil.example"));
        Check("Origin 判定：非 http 协议被拒", !Ok("ftp://127.0.0.1"));

        var port = FreePort(21300);
        using var server = new BridgeServer(_ => (1, new List<string>()));
        var actual = server.Start(port);
        var spoof = Post(actual, "/tasks", "x|https://a/b.m3u8", "text/plain", "http://localhost.evil.com");
        Check("Origin 伪造域名真实请求被 403", spoof.Status == HttpStatusCode.Forbidden, spoof.Status.ToString());
        var loop = Post(actual, "/tasks", "x|https://a/b.m3u8", "text/plain", "http://127.0.0.1:3000");
        Check("Origin 回环真实请求放行", loop.Status == HttpStatusCode.OK, loop.Status.ToString());
    }

    /// <summary>
    /// 半截请求体（P0-2）：Content-Length 声明 100，只发 40 字节后半关闭，
    /// 服务端必须回 400 且不调用 ingest —— 旧实现会拿零填充的缓冲解出一条截断任务。
    /// </summary>
    static void IncompleteBodyTests()
    {
        var ingested = 0;
        var port = FreePort(21400);
        using var server = new BridgeServer(_ => { Interlocked.Increment(ref ingested); return (1, new List<string>()); });
        var actual = server.Start(port);

        const string body = "第01集|https://cdn.example.com/a.m3u8";
        var head = "POST /tasks HTTP/1.1\r\n" +
                   "Host: 127.0.0.1\r\n" +
                   "Origin: chrome-extension://abc\r\n" +
                   "Content-Type: text/plain\r\n" +
                   $"Content-Length: {body.Length}\r\n" +
                   "Connection: close\r\n\r\n";
        var resp = RawRequest(actual, head, Encoding.UTF8.GetBytes(body[..20]));
        Check("不完整请求体返回 400", resp.Contains(" 400 "), resp.Split('\r').FirstOrDefault() ?? resp);
        Check("不完整请求体不入队", ingested == 0, ingested.ToString());

        // 超过上限的 body：旧实现不排空就关连接，客户端拿到的是 RST 而不是 413。
        // 这里用「声明 1.1MB、一个字节都不发」的报文验证：服务端排空后仍能正常写出状态码。
        var bigHead = "POST /tasks HTTP/1.1\r\n" +
                      "Host: 127.0.0.1\r\n" +
                      "Origin: chrome-extension://abc\r\n" +
                      "Content-Length: 1100000\r\n" +
                      "Connection: close\r\n\r\n";
        var bigResp = RawRequest(actual, bigHead, null);
        Check("超大请求体返回 413（不是连接重置）", bigResp.Contains(" 413 "),
              bigResp.Split('\r').FirstOrDefault() ?? bigResp);
    }

    /// <summary>裸 socket 发请求：用于模拟「声明长度 > 实际发送」这种 HttpClient 发不出来的报文。</summary>
    static string RawRequest(int port, string head, byte[]? body)
    {
        using var client = new TcpClient();
        client.Connect(IPAddress.Loopback, port);
        client.ReceiveTimeout = 5000;
        using var stream = client.GetStream();
        var headBytes = Encoding.ASCII.GetBytes(head);
        stream.Write(headBytes, 0, headBytes.Length);
        if (body is { Length: > 0 }) stream.Write(body, 0, body.Length);
        stream.Flush();
        // 半关闭发送方向：服务端 ReadAsync 会立刻拿到 0，才知道 body 提前结束
        try { client.Client.Shutdown(SocketShutdown.Send); } catch { }
        using var ms = new MemoryStream();
        var buf = new byte[4096];
        try
        {
            int n;
            while ((n = stream.Read(buf, 0, buf.Length)) > 0) ms.Write(buf, 0, n);
        }
        catch (IOException) { }
        return Encoding.ASCII.GetString(ms.ToArray());
    }

    /// <summary>端口被占时要顺延，而不是启动失败。</summary>
    static void FallbackTests()
    {
        var port = FreePort(21200);
        var blocker = new TcpListener(IPAddress.Loopback, port);
        blocker.Start();
        try
        {
            using var server = new BridgeServer(_ => (0, new List<string>()));
            var actual = server.Start(port);
            Check("端口被占时自动顺延", actual == port + 1, $"{actual} vs {port + 1}");
        }
        finally
        {
            blocker.Stop();
        }
    }

    static int FreePort(int start)
    {
        for (var p = start; p < start + 200; p++)
        {
            try
            {
                var l = new TcpListener(IPAddress.Loopback, p);
                l.Start();
                l.Stop();
                return p;
            }
            catch (SocketException) { }
        }
        return start;
    }

    readonly record struct Reply(HttpStatusCode Status, string Body, string Headers);

    static Reply Post(int port, string path, string body, string contentType, string origin, string method = "POST")
    {
        using var req = new HttpRequestMessage(new HttpMethod(method), $"http://127.0.0.1:{port}{path}");
        if (method != "OPTIONS")
        {
            req.Content = new StringContent(body, Encoding.UTF8);
            // StringContent 的 mediaType 参数不容忍 "text/plain;charset=UTF-8" 这种紧凑写法，
            // 这里手工拆 media type 与 charset，保证发出去的 Content-Type 与真实浏览器一致
            var parts = contentType.Split(';', 2);
            var mt = new System.Net.Http.Headers.MediaTypeHeaderValue(parts[0].Trim());
            if (parts.Length > 1 && parts[1].Contains('='))
                mt.CharSet = parts[1].Split('=', 2)[1].Trim();
            req.Content.Headers.ContentType = mt;
        }
        req.Headers.ConnectionClose = true;   // 服务端一律 Connection: close，客户端别复用池里的死连接
        if (origin.Length > 0) req.Headers.TryAddWithoutValidation("Origin", origin);
        using var res = Http.Send(req);
        var text = res.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        var headers = string.Join(";", res.Headers.SelectMany(h => h.Value.Select(v => h.Key + ":" + v)));
        return new Reply(res.StatusCode, text, headers);
    }

    static Reply Get(int port, string path, string origin)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{port}{path}");
        req.Headers.ConnectionClose = true;   // 服务端一律 Connection: close，客户端别复用池里的死连接
        if (origin.Length > 0) req.Headers.TryAddWithoutValidation("Origin", origin);
        using var res = Http.Send(req);
        var text = res.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        var headers = string.Join(";", res.Headers.SelectMany(h => h.Value.Select(v => h.Key + ":" + v)));
        return new Reply(res.StatusCode, text, headers);
    }
}
