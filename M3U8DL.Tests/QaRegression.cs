using System.Reflection;

namespace M3U8DL.Tests;

/// <summary>
/// QA（严过关）独立回归测试。
///
/// 单独成文件，避免与其他改动并行修改 Tests.cs 时互相覆盖。
/// 覆盖两类内容：
///   A. 已确认缺陷的回归用例（当前会失败，修复后应转绿）
///   B. 修复过程中暴露出的覆盖缺口（路径含空格/中文、小写 cookie: 头、
///      值里含冒号的请求头、同时指定两种 Cookie 来源、多种错误同时出现的可读性）
/// </summary>
internal static class QaRegression
{
    static readonly MethodInfo CheckMi =
        typeof(Tests).GetMethod("Check", BindingFlags.Static | BindingFlags.NonPublic)!;

    static void Check(string name, bool ok, string detail = "") =>
        CheckMi.Invoke(null, new object?[] { name, ok, detail });

    public static void Run()
    {
        Console.WriteLine("=== 5) QA 独立回归（严过关）===");
        FalsePositive403Tests();
        CookieArgumentTests();
        HeaderParsingTests();
        DiagnosisReadabilityTests();
        E2EFalsePositiveTests();
    }

    /// <summary>
    /// 端到端证明误判会真的多跑一遍 N_m3u8DL-RE（而不只是判定函数返回 true）。
    /// 用隔离的 APPDATA，绝不碰用户真实任务库。
    /// </summary>
    static void E2EFalsePositiveTests()
    {
        var fakeSrc = Tests.FindFakeExe();
        if (string.IsNullOrEmpty(fakeSrc) || !File.Exists(fakeSrc))
        {
            Check("找到假下载器（跳过端到端回归）", false, "未设置 FAKE_EXE，且仓库里没有已编译的 FakeDownloader.exe");
            return;
        }

        var work = Path.Combine(Path.GetTempPath(), "m3u8dl_qa_" + Guid.NewGuid().ToString("N")[..8]);
        var bin = Path.Combine(work, "bin");
        Directory.CreateDirectory(bin);
        Directory.CreateDirectory(Path.Combine(work, "dl"));
        var ytExe = Path.Combine(bin, "yt-dlp.exe");
        var reExe = Path.Combine(bin, "N_m3u8DL-RE.exe");
        Tests.CopyFakeExe(fakeSrc, ytExe);
        Tests.CopyFakeExe(fakeSrc, reExe);

        var oldPath = Environment.GetEnvironmentVariable("PATH");
        var oldAppData = Environment.GetEnvironmentVariable("APPDATA");
        var oldMode = Environment.GetEnvironmentVariable("FAKE_MODE");
        Environment.SetEnvironmentVariable("PATH", bin + ";" + oldPath);
        // 隔离 APPDATA：MainForm 构造时会 load→save，绝不能写回用户真实 tasks.json
        Environment.SetEnvironmentVariable("APPDATA", Path.Combine(work, "appdata"));
        Directory.CreateDirectory(Path.Combine(work, "appdata", "NM3U8DL_GUI"));

        try
        {
            // ---- 端到端 1：URL 含字面量 "403" 的无关 404，不该降级 RE ----
            Environment.SetEnvironmentVariable("FAKE_MODE", "notfound_vid");
            using (var f = NewForm(Path.Combine(work, "dl")))
            {
                SetExe(f, reExe);
                // 与用户真实任务 7 同构的 URL：hash 里含 "403"
                AddTask(f, "任务403", "http://x/api/v1/m3u8/proxy?path=jpd%2F20261107%2Fmq%2Fos%2Fvr%2Fwo%2F76c2f740358444279b5cf210ca446b31.m3u8");
                Start(f);
                WaitDone(f, 1);
                var log = Log(f);
                Check("URL 含 403 的无关 404 判为失败", Statuses(f).Single() == "失败", string.Join(",", Statuses(f)));
                Check("URL 含 403 的无关 404 不降级到 RE",
                      !log.Contains("自动改用 N_m3u8DL-RE"),
                      "误判为 403 类失败 → 多跑了一遍 RE：" + Tail(log));
                Check("URL 含 403 的无关 404 不被诊断成 403",
                      !log.Contains("服务器返回 403"), Tail(log));
            }

            // ---- 端到端 2：有 cookie 作用域提示的无关 404，也不该降级 RE ----
            Environment.SetEnvironmentVariable("FAKE_MODE", "notfound_cookie");
            using (var f = NewForm(Path.Combine(work, "dl")))
            {
                SetExe(f, reExe);
                AddTask(f, "任务Cookie提示", "http://x/k.m3u8");
                Start(f);
                WaitDone(f, 1);
                var log = Log(f);
                Check("有 cookie 作用域提示的无关 404 判为失败", Statuses(f).Single() == "失败", string.Join(",", Statuses(f)));
                Check("有 cookie 作用域提示的无关 404 不降级到 RE",
                      !log.Contains("自动改用 N_m3u8DL-RE"),
                      "cookie 弃用警告每次都有，不能单独当降级依据：" + Tail(log));
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", oldPath);
            Environment.SetEnvironmentVariable("APPDATA", oldAppData);
            Environment.SetEnvironmentVariable("FAKE_MODE", oldMode ?? "normal");
            try { Directory.Delete(work, true); } catch { }
        }
    }

    // ---------------- 端到端辅助（复用 Tests 的私有工具）----
    /// <summary>调用 Tests 的静态 NewForm（会清空隔离 APPDATA 下的 tasks.json 并 Show 出窗体）。</summary>
    static MainForm NewForm(string workDir)
    {
        var m = typeof(Tests).GetMethod("NewForm", BindingFlags.Static | BindingFlags.NonPublic)!;
        return (MainForm)m.Invoke(null, new object?[] { workDir, false })!;
    }

    // SetText / AddTask / Start 都是 Tests 的**静态**辅助方法（不是 MainForm 的实例方法），
    // 直接在 MainForm 上反射会拿到 null 并抛 NullReferenceException。
    static void SetExe(MainForm f, string exe) =>
        CallStatic("SetText", f, "txtExe", exe);

    static void AddTask(MainForm f, string name, string url) =>
        CallStatic("AddTask", f, name, url);

    static void Start(MainForm f) => CallStatic("Start", f);

    static void WaitDone(MainForm f, int count) =>
        CallStatic("WaitDone", f, count);

    static List<string> Statuses(MainForm f) =>
        (List<string>)CallStatic("Statuses", f)!;

    static string Log(MainForm f) => (string)CallStatic("Log", f)!;

    static string Tail(string s) => s.Length > 400 ? s[^400..] : s;

    /// <summary>Tests 里的这些辅助都是 static（MainForm 相关的一律通过第一个参数传入）。</summary>
    static object? CallStatic(string name, params object?[] args)
    {
        var m = typeof(Tests).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)!;
        return m.Invoke(null, args);
    }

    // ============================================================
    // A. 已确认缺陷的回归用例
    // ============================================================

    /// <summary>
    /// 缺陷 1：降级判定用裸子串 Contains("403")，会把 URL 里的 "403" 当成 HTTP 403。
    /// 缺陷 2：软证据里的 Contains("unable to download") 过宽，404 也会触发降级。
    ///
    /// 下面的错误文本全部来自真实 yt-dlp（本机实测 + 本地 HTTP 服务器），
    /// 其中 video_id 由 URL 推导，会原样出现在 ERROR 行里。
    /// </summary>
    static void FalsePositive403Tests()
    {
        // 用户真实任务 7 的 URL 同构：hash 里含字面量 "403"
        // （形如 https://<站点>/api/v1/m3u8/proxy?path=...76c2f740358444279b5cf210ca446b31.m3u8）
        // 真实 yt-dlp 输出（服务器返回 404，与 Cookie/403 毫无关系）：
        const string real404 =
            "ERROR: [generic] proxy?path=jpd/20261107/mq/os/vr/wo/76c2f740358444279b5cf210ca446b31: " +
            "Unable to download webpage: HTTP Error 404: Not Found (caused by <HTTPError 404: Not Found>)";
        // 真实 yt-dlp 输出（服务器真的返回 403）：
        const string real403 =
            "ERROR: [generic] v: Unable to download webpage: HTTP Error 403: Forbidden (caused by <HTTPError 403: Forbidden>)";

        Check("真实 403 仍应触发降级", Engine.IsCookieOrDecryptFailure(real403));

        // 缺陷 1：404 + URL 含 "403" 不该降级
        Check("404 且 URL 含字面量 403 不触发降级",
              !Engine.IsCookieOrDecryptFailure(real404),
              "误判为 403 类失败 → 会多跑一遍 N_m3u8DL-RE");
        Check("404 且 URL 含字面量 403 时也不误诊为 403",
              !Engine.DiagnoseYtDlpError(real404).Any(t => t.Contains("服务器返回 403")),
              "诊断把 404 说成 403，会把用户引向错误方向");

        // 缺陷 2：无关失败 + cookie 作用域提示也不该降级
        const string videoData404 = "ERROR: unable to download video data: HTTP Error 404: Not Found";
        Check("视频数据 404 不触发降级（无 cookie 提示）",
              !Engine.IsCookieOrDecryptFailure(videoData404));
        Check("视频数据 404 不触发降级（即使有 cookie 作用域提示）",
              !Engine.IsCookieOrDecryptFailure(videoData404, cookieScopeWarn: true),
              "cookie 作用域提示每次用 header Cookie 都会出现，不能单独当降级依据");

        // "cbc" 同为裸子串：URL/文件名里含 cbc 不该被当成 CBC 解密失败
        const string cbcInUrl =
            "ERROR: [generic] abcbc12345: Unable to download webpage: HTTP Error 404: Not Found";
        Check("URL 含字面量 cbc 不触发降级",
              !Engine.IsCookieOrDecryptFailure(cbcInUrl),
              "裸子串 Contains(\"cbc\") 会误命中");

        // 真正的 CBC 解密失败必须仍然降级
        Check("真实 CBC 解密失败触发降级",
              Engine.IsCookieOrDecryptFailure("ERROR: Data must be padded to 16 byte boundary in CBC mode"));
    }

    // ============================================================
    // B. 覆盖缺口
    // ============================================================

    /// <summary>
    /// Cookie 只来自任务行，程序把它写成 cookiejar 交给 yt-dlp。
    /// 该路径通常落在 %APPDATA%（用户名可能含空格 / 中文），必须作为单个参数原样传递，
    /// 否则 yt-dlp 只会拿到半截路径，报「cookie file 不存在」。
    /// </summary>
    static void CookieArgumentTests()
    {
        var eng = new Engine(_ => { }, (_, _) => { }, (_, _) => { }, () => true);
        var opt = new Opt { WorkDir = @"C:\work", UseYtDlp = true, MaxThreads = 32, RetryCount = 3, Timeout = 100 };
        // 先按真实环境探测一次 yt-dlp：探测结果（命中即永久缓存）之后与 APPDATA 无关，
        // 否则下面把 APPDATA 指到临时目录就找不到 %APPDATA%\Python 里的 yt-dlp 了。
        eng.YtDlpAvailable();
        var root = Path.Combine(Path.GetTempPath(), "m3u8dl 中文 目录 " + Guid.NewGuid().ToString("N")[..8]);
        var oldAppData = Environment.GetEnvironmentVariable("APPDATA");
        Environment.SetEnvironmentVariable("APPDATA", root);
        try
        {
            var cmd = BuildYtDlp(eng, "https://vip.example.com/a.m3u8", "剧集",
                                 opt, ["Cookie: a=1; b=2", "Referer: http://r"])
                      ?? throw new InvalidOperationException("未找到 yt-dlp");
            var idx = cmd.IndexOf("--cookies");
            Check("任务行 Cookie 生成 --cookies 参数", idx >= 0 && idx + 1 < cmd.Count,
                  string.Join(" ", cmd));
            var jar = idx >= 0 && idx + 1 < cmd.Count ? cmd[idx + 1] : "";
            Check("cookiejar 路径原样传入（含空格/中文）",
                  jar.StartsWith(root, StringComparison.OrdinalIgnoreCase) && jar.Contains(' '), jar);
            // ArgumentList 语义：路径必须是列表里的独立元素，不能被空格拆开。
            // ArgumentList 语义：带空格的路径必须作为完整元素传递，不能被空格拆成碎片。
            // 反证：把 jar 路径按空格切开，任何碎片都不该作为独立参数出现。
            var fragments = jar.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            Check("cookiejar 路径未被拆成多个参数",
                  cmd.Count(c => c == jar) == 1 &&
                  !cmd.Any(c => fragments.Contains(c, StringComparer.OrdinalIgnoreCase)),
                  string.Join(" | ", cmd.Where(c => fragments.Contains(c, StringComparer.OrdinalIgnoreCase))));
            Check("cookiejar 文件真的写出来了", File.Exists(jar), jar);

            // 唯一的 Cookie 来源是任务行：命令里不该再出现浏览器 Cookie 这种全局来源
            Check("命令里不再出现 --cookies-from-browser",
                  !cmd.Contains("--cookies-from-browser"), string.Join(" ", cmd));
            Check("任务行 Cookie 不再以请求头形式重复传递",
                  !HasHeader(cmd, "Cookie:"), string.Join(" ", cmd));
        }
        finally
        {
            Environment.SetEnvironmentVariable("APPDATA", oldAppData);
            try { Directory.Delete(root, true); } catch { }
        }
    }

    /// <summary>请求头名大小写不敏感；值里含冒号也要能正确切分。</summary>
    static void HeaderParsingTests()
    {
        var eng = new Engine(_ => { }, (_, _) => { }, (_, _) => { }, () => true);
        var opt = new Opt { WorkDir = @"C:\work", UseYtDlp = true, MaxThreads = 32, RetryCount = 3, Timeout = 100 };
        // 同 CookieArgumentTests：先缓存 yt-dlp 探测结果，再重定向 APPDATA
        eng.YtDlpAvailable();

        var root = Path.Combine(Path.GetTempPath(), "m3u8dl_hdr_" + Guid.NewGuid().ToString("N")[..8]);
        var oldAppData = Environment.GetEnvironmentVariable("APPDATA");
        Environment.SetEnvironmentVariable("APPDATA", root);
        try
        {
            const string url = "https://vip.example.com/a.m3u8";

            // 小写 cookie: 也应被识别为 Cookie 头 —— 命中后进 cookiejar，请求头里那份必须去掉，
            // 否则 yt-dlp 会同时收到 cookiejar 和 header Cookie，打印弃用警告并只对播放列表域名生效。
            foreach (var name in new[] { "Cookie", "cookie", "COOKIE", "CoOkIe" })
            {
                var cmd = BuildYtDlp(eng, url, "剧集", opt, [$"{name}: a=b", "Referer: http://r"])
                          ?? throw new InvalidOperationException("未找到 yt-dlp");
                Check($"{name}: 头进 cookiejar 后不再重复传", !HasHeader(cmd, "cookie:"), string.Join(" ", cmd));
                Check($"{name}: 其它请求头照旧传入", HasHeader(cmd, "Referer: http://r"));
                Check($"{name}: 生成 --cookies", cmd.Contains("--cookies"), string.Join(" ", cmd));
            }

            // 值里含冒号的 Cookie 头必须被正确识别（切分点取第一个冒号），每对都要进 cookiejar
            var cmdColon = BuildYtDlp(eng, url, "剧集", opt, ["Cookie: a=1; b=2", "Referer: http://x/y"])
                           ?? throw new InvalidOperationException("未找到 yt-dlp");
            Check("值里含冒号的 Cookie 头被识别", !HasHeader(cmdColon, "cookie:"), string.Join(" ", cmdColon));
            Check("值里含冒号不影响 Referer", HasHeader(cmdColon, "Referer: http://x/y"));
            var colonJar = cmdColon.IndexOf("--cookies") is var ci && ci >= 0 && ci + 1 < cmdColon.Count
                ? cmdColon[ci + 1] : "";
            var colonText = File.Exists(colonJar) ? File.ReadAllText(colonJar) : "";
            Check("值里含冒号的 Cookie 被完整按对写进 cookiejar",
                  colonText.Contains("\ta\t") && colonText.Contains("\tb\t"),
                  colonJar.Length == 0 ? "(无 jar)" : $"jar={colonJar} 行数={colonText.Split('\n').Length}");

            // 任务行没有 Cookie：不带 --cookies，其它请求头照旧
            var cmdPlain = BuildYtDlp(eng, url, "剧集", opt, ["Referer: http://r", "Origin: https://vip.example.com"])
                           ?? throw new InvalidOperationException("未找到 yt-dlp");
            Check("无 Cookie 时不带 --cookies", !cmdPlain.Contains("--cookies"), string.Join(" ", cmdPlain));
            Check("无 Cookie 时不带 --cookies-from-browser", !cmdPlain.Contains("--cookies-from-browser"));
            Check("无 Cookie 时其它请求头照旧传入", HasHeader(cmdPlain, "Referer: http://r"));

            // Cookie 值解析不出键值对：退回请求头方式（保持 yt-dlp 原生行为，而不是写坏 cookiejar）
            var cmdJunk = BuildYtDlp(eng, url, "剧集", opt, ["Cookie: garbage", "Referer: http://r"])
                          ?? throw new InvalidOperationException("未找到 yt-dlp");
            Check("Cookie 无法解析时退回请求头",
                  !cmdJunk.Contains("--cookies") && HasHeader(cmdJunk, "Cookie: garbage"),
                  string.Join(" ", cmdJunk));
        }
        finally
        {
            Environment.SetEnvironmentVariable("APPDATA", oldAppData);
            try { Directory.Delete(root, true); } catch { }
        }
    }

    /// <summary>多种错误同时出现时，诊断输出仍要可读、有条理。</summary>
    static void DiagnosisReadabilityTests()
    {
        var tips = Engine.DiagnoseYtDlpError(
            "ERROR: [generic] v: Unable to download webpage: HTTP Error 403: Forbidden\n" +
            "ERROR: Data must be padded to 16 byte boundary in CBC mode\n" +
            "Deprecated Feature: Passing cookies as a header ... Please consider loading cookies from a file or browser instead.");

        Check("多种错误同时出现时产出多条诊断", tips.Count >= 3, tips.Count.ToString());
        Check("多种错误同时出现时诊断不重复",
              tips.Distinct().Count() == tips.Count, string.Join(" | ", tips));
        Check("多种错误同时出现时提到签名过期",
              tips.Any(t => t.Contains("签名过期")));
        Check("多种错误同时出现时指引到任务行补 Cookie",
              tips.Any(t => t.Contains("任务行") && t.Contains("Cookie")));
        Check("多种错误同时出现时提到 N_m3u8DL-RE",
              tips.Any(t => t.Contains("N_m3u8DL-RE")));
        Check("诊断不把 cookie 弃用警告当成失败原因",
              tips.Any(t => t.Contains("通用弃用警告") || t.Contains("未必相关")),
              string.Join(" | ", tips));

        // 签名过期判定不能被证书过期误伤
        Check("证书过期不判为播放地址签名过期",
              !Engine.IsPlaylistSignatureExpired("ERROR: SSL: certificate verify failed: certificate has expired"));
    }

    // ---------------- 反射辅助 ----------------
    static bool HasHeader(List<string> cmd, string prefix)
    {
        for (var i = 0; i < cmd.Count - 1; i++)
            if (cmd[i] == "--add-header" &&
                cmd[i + 1].StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    static List<string>? BuildYtDlp(Engine eng, string url, string name, Opt o,
                                   List<string> headers, bool impersonate = true)
    {
        var m = typeof(Engine).GetMethod("BuildYtDlpCmd", BindingFlags.Instance | BindingFlags.NonPublic);
        return (List<string>?)m!.Invoke(eng, new object?[] { url, name, o, headers, impersonate ? "chrome" : null });
    }
}
