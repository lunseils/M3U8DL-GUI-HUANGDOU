using System.Reflection;
using System.Text;
using System.Windows.Forms;

namespace M3U8DL.Tests;

/// <summary>
/// 本批 Bug 修复新增的回归测试（独立文件，不改动 Tests.cs / QaRegression.cs 的任何既有断言）。
/// 由 Tests.Main() 末尾显式调用。所有涉及 MainForm 的用例都先把 APPDATA 指向隔离目录，
/// 绝不触碰用户真实任务库 %APPDATA%\NM3U8DL_GUI\tasks.json。
/// </summary>
internal static class RegressionAdditions
{
    static readonly MethodInfo CheckMi =
        typeof(Tests).GetMethod("Check", BindingFlags.Static | BindingFlags.NonPublic)!;

    static void Check(string name, bool ok, string detail = "") =>
        CheckMi.Invoke(null, new object?[] { name, ok, detail });

    static object GetField(object o, string name) =>
        o.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(o)!;

    static object? Call(object o, string name, params object?[] args) =>
        o.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!
         .Invoke(o, args);

    static string GuiDir(string root) => Path.Combine(root, "appdata", "NM3U8DL_GUI");

    public static void Run()
    {
        Console.WriteLine("=== 6) 新增回归（Bug 修复验证）===");
        RenameRegression();
        NoDirtyLoadRegression();
        DirtyLoadRegression();
        LogLinesRegression();
        S5Regression();
        RefactorRegression();
        DownloadSpeedRegression();
        SpeedColumnRegression();
        SecretsAndAsyncRegression();
        M3U8ManifestRegression();
        MuxFailedRegression();
        FingerprintRegression();
        OriginScopeRegression();
        ReToYtDlpFallbackRegression();
        AutoShutdownRegression();
        Review20261205Regression();
        PlaybackRefreshRegression();
    }

    /// <summary>
    /// 2026-12-05 工程审查（P0-1 / P1-4 / P2-2 / P2-3）的回归。
    /// P0-2 / P1-1 / P1-2 属桥接层，用例放在 BridgeTests。
    /// </summary>
    static void Review20261205Regression()
    {
        // ---- P0-1：输出回调抛异常不能把读取任务挂死 ----
        // 旧实现把回调直接放在读循环里，回调一抛异常循环就退出，stdout 再没人读；
        // 子进程写满 64KB 管道缓冲后阻塞在 Write，WaitForExitAsync 永远等不到 → 任务永久「下载中」。
        // 这里让子进程输出 2 万行（约 200KB，远超管道缓冲），并在第一行就抛异常。
        var eng = new Engine(_ => { }, (_, _) => { }, (_, _) => { }, null, () => true);
        var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add("/c");
        psi.ArgumentList.Add("for /l %i in (1,1,20000) do @echo line%i");
        using (var proc = System.Diagnostics.Process.Start(psi)!)
        {
            var readProc = typeof(Engine).GetMethod("ReadProcAsync",
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            var seen = 0;
            Action<string> boom = _ => { seen++; throw new InvalidOperationException("回调故意抛异常"); };
            var task = (Task<int>)readProc.Invoke(eng, [proc, boom])!;
            var finished = task.Wait(TimeSpan.FromSeconds(30));
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            Check("P0-1 输出回调抛异常不再挂死读取任务", finished, "30 秒内未返回");
            Check("P0-1 回调异常后仍继续读完全部输出", finished && seen > 1000, $"seen={seen}");
        }

        // ---- P1-4：看门狗阈值 ----
        var wd = typeof(Engine).GetMethod("TaskWatchdogMs", BindingFlags.Static | BindingFlags.NonPublic)!;
        Check("P1-4 看门狗下限 10 分钟（Timeout=100 时不按 5 分钟误杀）",
              (int)wd.Invoke(null, [new Opt { Timeout = 100 }])! == 600_000);
        Check("P1-4 看门狗按 Timeout 三倍放大",
              (int)wd.Invoke(null, [new Opt { Timeout = 3600 }])! == 3_600 * 3_000);

        // ---- P2-3：两级域名要补带前导点的父域 ----
        Check("P2-3 example.com 生成 .example.com",
              CookieJar.Domains("example.com").Contains(".example.com"),
              string.Join(",", CookieJar.Domains("example.com")));
        Check("P2-3 三级域名仍生成可注册父域",
              CookieJar.Domains("vip.example.com").Contains(".example.com"),
              string.Join(",", CookieJar.Domains("vip.example.com")));
        Check("P2-3 IP 不生成域名条目",
              CookieJar.Domains("10.0.0.1").Count() == 1,
              string.Join(",", CookieJar.Domains("10.0.0.1")));
        Check("P2-3 单标签主机不生成 .localhost",
              CookieJar.Domains("localhost").Count() == 1,
              string.Join(",", CookieJar.Domains("localhost")));

        // ---- P2-2：主文件被删除时从 .bak 恢复 ----
        var dir = Path.Combine(Path.GetTempPath(), "m3u8dl_bak_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(GuiDir(dir));
        var oldAppData = Environment.GetEnvironmentVariable("APPDATA");
        Environment.SetEnvironmentVariable("APPDATA", Path.Combine(dir, "appdata"));
        try
        {
            var tasksFile = Path.Combine(AppPaths.ConfigDir, "tasks.json");
            using (var f = new MainForm())
            {
                f.Show();
                Application.DoEvents();
                Call(f, "AddTask", "备份任务", "http://x/bak.m3u8", "待下载", new List<string>(), false);
                Call(f, "SaveTasks");
                Call(f, "SaveTasks");   // 第二次落盘才会生成 .bak
            }
            Check("P2-2 已生成 .bak", File.Exists(tasksFile + ".bak"));
            try { File.Delete(tasksFile); } catch { }   // 模拟主文件被误删 / 被杀软隔离
            using (var f = new MainForm())
            {
                f.Show();
                Application.DoEvents();
                var queue = (System.Collections.IEnumerable)GetField(f, "queue");
                var names = queue.Cast<DownloadTask>().Select(t => t.Name).ToList();
                Check("P2-2 主文件缺失时从 .bak 恢复任务", names.Contains("备份任务"), string.Join(",", names));
                Check("P2-2 恢复后把内容写回主文件", File.Exists(tasksFile));
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("APPDATA", oldAppData);
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    /// <summary>
    /// 「下载完成后自动关机」：触发条件、默认状态与持久化。
    /// 真实的关机动作不可能在测试里执行（会关掉整台机器），所以只验证决策函数与设置项。
    /// </summary>
    static void AutoShutdownRegression()
    {
        // ---- 决策矩阵：四个条件的每一种"该关 / 不该关" ----
        Check("自动关机：勾选 + 有任务 + 自然跑完 → 触发",
              MainForm.ShouldAutoShutdown(true, hadJobs: true, stoppedByUser: false, exiting: false));
        Check("自动关机：未勾选 → 不触发",
              !MainForm.ShouldAutoShutdown(false, true, false, false));
        Check("自动关机：空队列（一个任务都没跑）→ 不触发",
              !MainForm.ShouldAutoShutdown(true, false, false, false));
        Check("自动关机：手动点「停止下载」→ 不触发",
              !MainForm.ShouldAutoShutdown(true, true, stoppedByUser: true, exiting: false));
        Check("自动关机：程序正在退出 → 不触发",
              !MainForm.ShouldAutoShutdown(true, true, false, exiting: true));
        // 新增：失败任务还在自动重试 / 轮询里时不能关机
        Check("自动关机：仍有任务未终态（重试轮询中）→ 不触发",
              !MainForm.ShouldAutoShutdown(true, true, false, false, allTasksFinished: false));
        Check("自动关机：全部终态 + 其余条件满足 → 触发",
              MainForm.ShouldAutoShutdown(true, true, false, false, allTasksFinished: true));

        // ---- 队列终态判定：待下载 / 排队中 / 下载中都不算完；失败是终态 ----
        Check("终态判定：空队列算完", MainForm.AllTasksSettled([]));
        Check("终态判定：完成 / 失败 / 已取消都算完", MainForm.AllTasksSettled([
            new DownloadTask { Status = "完成" },
            new DownloadTask { Status = "失败" },
            new DownloadTask { Status = "已取消" },
        ]));
        foreach (var busy in new[] { "待下载", "排队中", "下载中", "" })
            Check($"终态判定：{busy} 不算完", !MainForm.AllTasksSettled([
                new DownloadTask { Status = "完成" }, new DownloadTask { Status = busy },
            ]));

        // ---- 倒计时 30 秒 + 弹窗确实在问「是否关机」 ----
        var seconds = (int)typeof(MainForm)
            .GetField("AutoShutdownDelaySeconds", BindingFlags.Static | BindingFlags.NonPublic)!
            .GetRawConstantValue()!;
        Check("自动关机倒计时为 30 秒", seconds == 30, seconds.ToString());
        var dlgType = typeof(MainForm).GetNestedType("ShutdownCountdownDialog", BindingFlags.NonPublic);
        Check("关机弹窗类型存在", dlgType is not null);
        if (dlgType is not null)
        {
            using var dlg = (Form)Activator.CreateInstance(dlgType,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                null, new object[] { seconds, 2, 1 }, null)!;
            var texts = dlg.Controls.Cast<Control>().Select(c => c.Text).ToArray();
            Check("弹窗标题询问是否关机", dlg.Text.Contains("是否关机"), dlg.Text);
            Check("弹窗正文询问是否关机", texts.Any(t => t.Contains("是否关机")));
            Check("弹窗提供「不关机」按钮", texts.Any(t => t.Contains("不关机")), string.Join(" | ", texts));
            Check("弹窗提示 30 秒", texts.Any(t => t.Contains("30 秒后自动关机")), string.Join(" | ", texts));
        }

        // ---- 默认关闭 + 勾选后随 settings.json 落盘 ----
        var dir = Path.Combine(Path.GetTempPath(), "m3u8dl_shutdown_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(GuiDir(dir));
        var old = Environment.GetEnvironmentVariable("APPDATA");
        Environment.SetEnvironmentVariable("APPDATA", Path.Combine(dir, "appdata"));
        try
        {
            using (var f = new MainForm())
            {
                f.Show();
                Application.DoEvents();
                var chk = (Dictionary<string, CheckBox>)GetField(f, "chk");
                Check("自动关机开关已注册", chk.TryGetValue("autoShutdown", out var box));
                Check("自动关机默认关闭", chk.TryGetValue("autoShutdown", out var b2) && !b2.Checked);
                if (chk.TryGetValue("autoShutdown", out var b3))
                {
                    b3.Checked = true;
                    Call(f, "SaveSettings");
                    var settingsFile = Path.Combine(AppPaths.ConfigDir, "settings.json");
                    var json = File.Exists(settingsFile) ? File.ReadAllText(settingsFile) : "";
                    Check("自动关机勾选后写入 settings.json",
                          json.Contains("\"autoShutdown\": true"), json);
                }
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("APPDATA", old);
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    /// <summary>
    /// 2026-11-26 第二份日志的真实 403 根因：RE 的 -H 是全局头，播放页的 Origin 被原样带到
    /// 另一个域名的 KEY/分片 CDN，CDN 直接判跨域 403。实测同一 KEY：带 Origin 403、去掉 200。
    /// </summary>
    static void OriginScopeRegression()
    {
        var log = "";
        var stripped = Engine.ScopeMediaHeaders(
            "https://media.example/hls/a.m3u8",
            ["Referer: https://page.example/watch/1", "Origin: https://page.example", "x-cdn-auth: abc"],
            s => log = s);
        Check("Origin 作用域：跨域时移除 Origin",
              stripped.Count == 2 &&
              !stripped.Any(h => h.StartsWith("Origin:", StringComparison.OrdinalIgnoreCase)),
              string.Join(" | ", stripped));
        Check("Origin 作用域：日志写明移除原因",
              log.Contains("播放页域名") && log.Contains("跨域 403"), log);

        var kept = Engine.ScopeMediaHeaders(
            "https://page.example/hls/a.m3u8",
            ["Referer: https://page.example/watch/1", "Origin: https://page.example"],
            _ => { });
        Check("Origin 作用域：同域时保留 Origin",
              kept.Any(h => h.StartsWith("Origin:", StringComparison.OrdinalIgnoreCase)),
              string.Join(" | ", kept));
    }

    /// <summary>
    /// 2026-11-23 指纹模拟改造（参考 Ghost-Downloader-3 的 app/client.py）：
    /// - UA → 浏览器家族 / 主版本 / 平台；
    /// - 从 --list-impersonate-targets 的真实表格里选同家族、同平台、版本不超过 UA 的目标；
    /// - 模拟开启时不再把用户自带的 Sec-CH-UA / Sec-Fetch-* 传给 yt-dlp；
    /// - 没有可用目标（缺 curl_cffi）时直接跳过 impersonate，不再先白跑一遍必然失败的下载。
    /// </summary>
    static void FingerprintRegression()
    {
        Check("指纹：默认自动匹配任务 UA", new Opt().Impersonate == ImpersonateMode.Auto,
              new Opt().Impersonate.ToString());

        var chromeWin = Fingerprint.ParseUa(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) " +
            "Chrome/131.0.0.0 Safari/537.36");
        Check("UA：Chrome/131 桌面",
              chromeWin is { Family: "chrome", Major: 131, Platform: "windows" },
              chromeWin?.ToString() ?? "null");
        var edgeWin = Fingerprint.ParseUa(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) " +
            "Chrome/131.0.0.0 Safari/537.36 Edg/131.0.0.0");
        Check("UA：Edge 必须先于 Chrome 识别", edgeWin is { Family: "edge" }, edgeWin?.ToString() ?? "null");
        var firefoxMac = Fingerprint.ParseUa("Mozilla/5.0 (Macintosh; Intel Mac OS X 10.15; rv:147.0) Gecko/20100101 Firefox/147.0");
        Check("UA：Firefox/macOS", firefoxMac is { Family: "firefox", Platform: "macos" },
              firefoxMac?.ToString() ?? "null");
        var safariIos = Fingerprint.ParseUa(
            "Mozilla/5.0 (iPhone; CPU iPhone OS 17_2 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) " +
            "Version/17.2 Mobile/15E148 Safari/604.1");
        Check("UA：Safari/iOS", safariIos is { Family: "safari", Platform: "ios" },
              safariIos?.ToString() ?? "null");
        var chromeAndroid = Fingerprint.ParseUa(
            "Mozilla/5.0 (Linux; Android 14; Pixel 8) AppleWebKit/537.36 (KHTML, like Gecko) " +
            "Chrome/131.0.0.0 Mobile Safari/537.36");
        Check("UA：Chrome/Android", chromeAndroid is { Family: "chrome", Platform: "android" },
              chromeAndroid?.ToString() ?? "null");
        Check("UA：无法识别返回 null", Fingerprint.ParseUa("curl/8.0") is null);

        const string table = """
            [info] Available impersonate targets
            Client          OS           Source
            --------------------------------------
            Chrome-133      Macos-15     curl_cffi
            Chrome-136      Macos-15     curl_cffi
            Chrome-131      Android-14   curl_cffi
            Chrome-152      Windows-10   curl_cffi
            Chrome-116      Windows-10   curl_cffi
            Edge-101        Windows-10   curl_cffi
            Firefox-133     Macos-14     curl_cffi
            Firefox-147     Windows-10   curl_cffi
            Safari-17.0     Macos-14     curl_cffi
            """;
        var targets = Fingerprint.ParseTargets(table);
        Check("目标表：解析出 9 个目标", targets.Count == 9, targets.Count.ToString());
        Check("目标表：Chrome-116/Windows 写法", targets.Any(t => t.Spec == "chrome-116:windows-10"));

        Check("选目标：Chrome/131 Windows → 同平台不超过主版本的最新",
              Fingerprint.ChooseTarget(
                  "Mozilla/5.0 (Windows NT 10.0; Win64; x64) Chrome/131.0.0.0 Safari/537.36", targets)
              == "chrome-116:windows-10");
        Check("选目标：Chrome/140 Windows → 跳过 152（比 UA 新）",
              Fingerprint.ChooseTarget(
                  "Mozilla/5.0 (Windows NT 10.0; Win64; x64) Chrome/140.0.0.0 Safari/537.36", targets)
              == "chrome-116:windows-10");
        Check("选目标：Chrome/131 Android → Android 版",
              Fingerprint.ChooseTarget(
                  "Mozilla/5.0 (Linux; Android 14; Pixel 8) Chrome/131.0.0.0 Mobile Safari/537.36", targets)
              == "chrome-131:android-14");
        Check("选目标：Edge 用 Edge 目标",
              Fingerprint.ChooseTarget(
                  "Mozilla/5.0 (Windows NT 10.0; Win64; x64) Chrome/131.0.0.0 Safari/537.36 Edg/101.0.0.0", targets)
              == "edge-101:windows-10");
        Check("选目标：Firefox 不再被套 Chrome",
              Fingerprint.ChooseTarget(
                  "Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:147.0) Gecko/20100101 Firefox/147.0", targets)
              == "firefox-147:windows-10");
        Check("选目标：Safari/iOS 用 Safari 目标",
              Fingerprint.ChooseTarget(
                  "Mozilla/5.0 (iPhone; CPU iPhone OS 17_2 like Mac OS X) Version/17.2 Mobile/15E148 Safari/604.1", targets)
              is { } s && s.StartsWith("safari-", StringComparison.Ordinal));
        Check("选目标：无 UA 默认桌面 Chrome",
              Fingerprint.ChooseTarget(null, targets) == "chrome-152:windows-10");
        Check("选目标：未探测时退回家族名",
              Fingerprint.ChooseTarget("Mozilla/5.0 (Windows NT 10.0) Firefox/147.0", null) == "firefox");
        Check("选目标：明确没有可用目标 → null",
              Fingerprint.ChooseTarget("Mozilla/5.0 Chrome/131.0.0.0", []) is null);

        // ---- 候选阶梯：一次失败能自动换下一个身份，而不是整轮直接放弃 ----
        const string chromeUa131Win = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) Chrome/131.0.0.0 Safari/537.36";
        var ladder = Fingerprint.Candidates(chromeUa131Win, targets, ImpersonateMode.Auto);
        Check("候选：首选同家族同平台", ladder.Count > 0 && ladder[0] == "chrome-116:windows-10",
              string.Join(" → ", ladder));
        Check("候选：不超过 2 个（避免无限重试）", ladder.Count <= 2, ladder.Count.ToString());

        var ffLadder = Fingerprint.Candidates(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:147.0) Gecko/20100101 Firefox/147.0",
            targets, ImpersonateMode.Auto);
        Check("候选：Firefox 首选 Firefox 目标", ffLadder[0] == "firefox-147:windows-10",
              string.Join(" → ", ffLadder));
        Check("候选：Firefox 兜底 Chrome 目标",
              ffLadder.Skip(1).Any(s => s.StartsWith("chrome-", StringComparison.Ordinal)),
              string.Join(" → ", ffLadder));

        Check("候选：固定 Chrome 模式忽略 UA 家族",
              Fingerprint.Candidates(
                  "Mozilla/5.0 (Windows NT 10.0; rv:147.0) Gecko/20100101 Firefox/147.0",
                  targets, ImpersonateMode.Chrome)[0] == "chrome-116:windows-10",
              string.Join(" → ", Fingerprint.Candidates(
                  "Mozilla/5.0 (Windows NT 10.0; rv:147.0) Gecko/20100101 Firefox/147.0",
                  targets, ImpersonateMode.Chrome)));
        Check("候选：关闭模式一律为空",
              Fingerprint.Candidates(chromeUa131Win, targets, ImpersonateMode.Off).Count == 0);
        Check("候选：未探测时给家族名并在必要时兜底 chrome",
              Fingerprint.Candidates("Mozilla/5.0 (Windows NT 10.0) Firefox/147.0", null, ImpersonateMode.Auto)
                  is ["firefox", "chrome"]);

        // ---- UA 必须与模拟身份自洽：TLS 是 Chrome-136、UA 写 120 就是最明显的破绽 ----
        var ua136 = Fingerprint.BuildUserAgent("chrome-136:windows-10");
        Check("UA 合成：Chrome/Windows 版本与平台一致",
              ua136 is not null && ua136.Contains("Chrome/136.0.0.0") && ua136.Contains("Windows NT 10.0"),
              ua136 ?? "null");
        Check("UA 合成结果能被自己解析回来（族/版本/平台闭环）",
              Fingerprint.ParseUa(ua136) is { Family: "chrome", Major: 136, Platform: "windows" },
              Fingerprint.ParseUa(ua136)?.ToString() ?? "null");
        var ff147 = Fingerprint.BuildUserAgent("firefox-147:windows-10");
        Check("UA 合成：Firefox 带 rv: 版本",
              ff147 is not null && ff147.Contains("rv:147.0") && ff147.Contains("Firefox/147.0"),
              ff147 ?? "null");
        Check("UA 合成：Android 版 Chrome 带 Mobile 标记",
              Fingerprint.BuildUserAgent("chrome-131:android-14")?.Contains("Mobile") == true,
              Fingerprint.BuildUserAgent("chrome-131:android-14") ?? "null");
        Check("UA 合成：Safari 用 Version/ 而不是 Chrome/",
              Fingerprint.BuildUserAgent("safari-17.0:macos-14") is { } safariUa &&
              safariUa.Contains("Version/17.0") && !safariUa.Contains("Chrome/"),
              Fingerprint.BuildUserAgent("safari-17.0:macos-14") ?? "null");
        Check("UA 合成：Edge 同时带 Chrome/ 与 Edg/",
              Fingerprint.BuildUserAgent("edge-101:windows-10") is { } edgeUa &&
              edgeUa.Contains("Edg/101"),
              Fingerprint.BuildUserAgent("edge-101:windows-10") ?? "null");
        Check("UA 合成：无版本号的家族名返回 null（交给 yt-dlp 自己挑）",
              Fingerprint.BuildUserAgent("chrome") is null && Fingerprint.BuildUserAgent(null) is null);

        Check("Client Hint：Sec-CH-UA 系列识别",
              Fingerprint.IsClientHintHeader("Sec-CH-UA-Platform: \"Windows\"")
              && Fingerprint.IsClientHintHeader("Sec-Fetch-Site: same-origin"));
        Check("Client Hint：普通 UA 不算", !Fingerprint.IsClientHintHeader("User-Agent: x"));

        // 命令构造：目标精确下发；UA 换成与模拟身份自洽的那一份；Client Hints 丢弃
        var eng = new Engine(_ => { }, (_, _) => { }, (_, _) => { }, () => true);
        var opt = new Opt { Executable = @"C:\tools\N_m3u8DL-RE.exe", WorkDir = @"C:\out" };
        var headers = new List<string>
        {
            "User-Agent: Mozilla/5.0 (Windows NT 10.0; Win64; x64) Chrome/131.0.0.0 Safari/537.36",
            "Sec-CH-UA: \"Chromium\";v=\"131\"",
            "Sec-Fetch-Site: same-origin",
            "Referer: https://example.com/",
        };
        var m = typeof(Engine).GetMethod("BuildYtDlpCmd", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var cmd = (List<string>?)m.Invoke(eng, new object?[]
        {
            "http://x/a.m3u8", "剧集", opt, headers, "chrome-116:windows-10",
        });
        if (cmd is null)
        {
            Check("指纹命令（yt-dlp 不可用，跳过）", true, "未找到 yt-dlp");
        }
        else
        {
            var ii = cmd.IndexOf("--impersonate");
            Check("命令：--impersonate 使用匹配到的完整目标",
                  ii >= 0 && ii + 1 < cmd.Count && cmd[ii + 1] == "chrome-116:windows-10",
                  ii >= 0 && ii + 1 < cmd.Count ? cmd[ii + 1] : "(缺)");
            // TLS 是 Chrome-116，UA 却写着 Chrome-131 —— 这种自相矛盾最容易被风控认出来，
            // 所以模拟身份确定版本时必须把 UA 一起换掉。
            var uaArg = cmd.FirstOrDefault(a => a.StartsWith("User-Agent:", StringComparison.OrdinalIgnoreCase));
            Check("命令：UA 换成与模拟身份一致的版本",
                  uaArg is not null && uaArg.Contains("Chrome/116.0.0.0") && uaArg.Contains("Windows NT 10.0"),
                  uaArg ?? "(缺)");
            Check("命令：UA 不再保留与指纹矛盾的旧版本号",
                  uaArg is not null && !uaArg.Contains("Chrome/131"), uaArg ?? "(缺)");
            Check("命令：丢弃 Sec-CH-UA", !cmd.Any(a => a.StartsWith("Sec-CH-UA", StringComparison.OrdinalIgnoreCase)));
            Check("命令：丢弃 Sec-Fetch-*", !cmd.Any(a => a.StartsWith("Sec-Fetch", StringComparison.OrdinalIgnoreCase)));
            Check("命令：保留 Referer", cmd.Contains("Referer: https://example.com/"));

            // 探测失败只有家族名（没有版本）时无法合成 UA，此时必须原样保留任务 UA
            var bare = (List<string>?)m.Invoke(eng, new object?[]
            {
                "http://x/a.m3u8", "剧集", opt, headers, "chrome",
            });
            Check("命令：只给家族名时保留任务 UA",
                  bare is not null && bare.Contains(
                      "User-Agent: Mozilla/5.0 (Windows NT 10.0; Win64; x64) Chrome/131.0.0.0 Safari/537.36"),
                  bare is null ? "(null)" : string.Join(" ", bare.Where(a => a.StartsWith("User-Agent", StringComparison.OrdinalIgnoreCase))));


            var off = (List<string>?)m.Invoke(eng, new object?[]
            {
                "http://x/a.m3u8", "剧集", opt, headers, null,
            });
            Check("命令：目标为 null 时完全不带 --impersonate", off is not null && !off.Contains("--impersonate"));
        }
    }

    /// <summary>
    /// 2026-11-23 从 Ghost-Downloader-3 的 m3u8 pack 借鉴的清单预检：
    /// - 点播/直播判定、变体数量、403 防盗链正文识别；
    /// - 直播进度（Recording/Waiting NN%）单独解析，不被分片进度正则误吃；
    /// - 失败诊断分型（403 Referer / TLS / DNS / 非播放列表 / Mux failed）。
    /// <para>代理相关能力已于 2026-12 整体移除，改由用户在本机（Clash / 旁路由）解决。</para>
    /// </summary>
    static void M3U8ManifestRegression()
    {
        // ---- 清单解析 ----
        var media = "#EXTM3U\n#EXT-X-VERSION:3\n#EXTINF:9.9,\nseg1.ts\n#EXTINF:9.9,\nseg2.ts\n#EXT-X-ENDLIST\n";
        var r = M3U8Probe.Parse(media, "https://cdn/a.m3u8", 200);
        Check("预检：点播清单分片计数", r.Ok && !r.IsLive && r.Segments == 2 && r.Variants == 0);

        var master = "#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=800000,RESOLUTION=1280x720\n720/index.m3u8\n" +
                     "#EXT-X-STREAM-INF:BANDWIDTH=1600000,RESOLUTION=1920x1080\n1080/index.m3u8\n";
        var m = M3U8Probe.Parse(master, "https://cdn/master.m3u8", 200);
        Check("预检：主清单变体计数", m.Variants == 2 && m.Segments == 0);
        Check("预检：取第一路变体并解析相对路径",
              M3U8Probe.FirstVariant(master, "https://cdn/hls/master.m3u8") == "https://cdn/hls/720/index.m3u8");

        var html = "<html><head><title>403 Forbidden</title></head><body><p>The referer has been blocked.</p></body></html>";
        var blocked = M3U8Probe.Parse(html, "https://s.chigua.media/hls/x/index.m3u8", 403);
        Check("预检：403 HTML 判为非清单", !blocked.Ok && !blocked.IsHls);
        Check("预检：403 正文识别防盗链标记", blocked.RefererBlocked);
        Check("预检：403 提示点名 Referer", (M3U8Probe.Explain(blocked) ?? "").Contains("Referer"));

        // CDN 裸地址（无签名参数）+ CloudFront 风格拒绝页 → 不能只说「核对 Cookie」，
        // 要指向站点解码代理：这类地址换任何请求头都不会通（实测浏览器顶层导航同样 403）。
        var bare = M3U8Probe.Parse("<Error><Code>AccessDenied</Code><Message>Access Denied</Message></Error>",
                                   "https://madou.example.work/jpd/2026/x.m3u8", 403);
        var bareWhy = M3U8Probe.Explain(bare) ?? "";
        Check("预检：裸 CDN 403 指向解码代理", bareWhy.Contains("解码代理"));
        Check("预检：裸 CDN 403 不再让人去核对 Cookie", !bareWhy.Contains("核对 Cookie"));
        var signed403 = M3U8Probe.Parse("<Error><Code>AccessDenied</Code></Error>",
                                        "https://cdn.example.work/jpd/x.m3u8?auth_key=1-2-3-4", 403);
        Check("预检：带签名参数的 403 不误判为裸地址",
              !(M3U8Probe.Explain(signed403) ?? "").Contains("解码代理"));

        var noEnd = media.Replace("#EXT-X-ENDLIST\n", "");
        Check("预检：无结束标记判为直播", M3U8Probe.Parse(noEnd, "https://cdn/live.m3u8", 200).IsLive);

        // ---- 直播进度 ----
        Check("直播进度：Recording 行",
              Engine.TryParseLiveProgress("00:12:34/02:00:00 (Recording) 45%", out var lv) && lv == 45);
        Check("直播进度：Waiting 行",
              Engine.TryParseLiveProgress("00:12:34/02:00:00 (Waiting) 45%", out var lw) && lw == 45);
        Check("直播进度：普通分片进度行不误判",
              !Engine.TryParseLiveProgress("2/6 33.33% 1.33MB/3.98MB", out _));

        // ---- 失败诊断 ----
        var t403 = Engine.DiagnoseReFailure(
            "System.Net.Http.HttpRequestException: Response status code does not indicate success: 403 (Forbidden).", blocked);
        Check("诊断：403 + 防盗链正文 → 指向 Referer", t403.Any(t => t.Contains("Referer")));
        var tSsl = Engine.DiagnoseReFailure("The SSL connection could not be established, see inner exception.", null);
        Check("诊断：SSL → 提示代理/证书", tSsl.Any(t => t.Contains("代理")));
        var netSsl = new M3U8ProbeResult("https://cdn/a.m3u8", "https://cdn/a.m3u8", 0, false, false, 0, 0,
                                         "The SSL connection could not be established", "");
        Check("预检：网络异常不吞 SSL 线索", (M3U8Probe.Explain(netSsl) ?? "").Contains("TLS"));
        var tDns = Engine.DiagnoseReFailure("No such host is known. (s.chigua.media:443)", null);
        Check("诊断：DNS → 提示解析", tDns.Any(t => t.Contains("解析")));
        var tNot = Engine.DiagnoseReFailure("System.NotSupportedException: 不是有效的播放列表", null);
        Check("诊断：非播放列表 → 指向地址过期/登录",
              tNot.Any(t => t.Contains("过期") || t.Contains("有效播放列表")));
        var tMux = Engine.DiagnoseReFailure("ERROR : Mux failed", null);
        Check("诊断：Mux failed → 指向 ffmpeg/合并方式", tMux.Any(t => t.Contains("合并")));
    }

    /// <summary>
    /// RE 0.6.0 混流失败仍退出 0：引擎必须按日志判失败，不能只看退出码/文件。
    /// 依赖 FAKE_EXE（假下载器）；未设置时跳过，不阻塞其它用例。
    /// </summary>
    static void MuxFailedRegression()
    {
        var fake = Tests.FindFakeExe();
        if (string.IsNullOrEmpty(fake) || !File.Exists(fake))
        {
            Check("Mux failed 判失败（未设置 FAKE_EXE，跳过）", true, "设置 FAKE_EXE 后此用例生效");
            return;
        }

        var dir = Path.Combine(Path.GetTempPath(), "m3u8dl_mux_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var oldMode = Environment.GetEnvironmentVariable("FAKE_MODE");
        Environment.SetEnvironmentVariable("FAKE_MODE", "muxfail");
        try
        {
            var logs = new List<string>();
            var eng = new Engine(logs.Add, (_, _) => { }, (_, _) => { }, () => true);
            var ok = eng.RunAsync("https://example.com/a.m3u8", "剧集",
                                  new Opt { Executable = fake, WorkDir = dir }, [], -1, DateTime.Now)
                       .GetAwaiter().GetResult();
            Check("RE 退出码 0 但 Mux failed → 判失败", !ok);
            Check("Mux failed 有明确失败日志", logs.Any(l => l.Contains("Mux failed")));
        }
        finally
        {
            Environment.SetEnvironmentVariable("FAKE_MODE", oldMode);
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    /// <summary>
    /// 2026-11-23 审查后续修复的回归：
    /// - H4：tasks.json 里敏感请求头必须是 DPAPI 密文，重启后还原为明文；
    /// - M11：默认不再带 --rm-cache-dir，缓存改到程序私有目录，显式勾选才清空；
    /// - M5：yt-dlp 探测异步化后结论仍与同步版本一致（不会"异步了但找不到"）。
    /// </summary>
    static void SecretsAndAsyncRegression()
    {
        var dir = Path.Combine(Path.GetTempPath(), "m3u8dl_sec_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(GuiDir(dir));
        var tasksFile = Path.Combine(GuiDir(dir), "tasks.json");
        var old = Environment.GetEnvironmentVariable("APPDATA");
        Environment.SetEnvironmentVariable("APPDATA", Path.Combine(dir, "appdata"));
        try
        {
            var headers = new List<string> { "Cookie: SESS=verysecret123", "Referer: http://r" };
            using (var f = new MainForm())
            {
                f.Show();
                Application.DoEvents();
                Call(f, "AddTask", "加密任务", "http://x/s.m3u8", "待下载", headers, false);
                Call(f, "SaveTasks");
                var json = File.Exists(tasksFile) ? File.ReadAllText(tasksFile) : "";
                Check("H4 敏感请求头不再明文落盘", json.Length > 0 && !json.Contains("verysecret123"), json);
                Check("H4 敏感请求头以 DPAPI 密文落盘", json.Contains("dpapi1:"), json);
                Check("H4 非敏感请求头保持明文可读", json.Contains("Referer: http://r"), json);
            }
            using (var f = new MainForm())
            {
                f.Show();
                Application.DoEvents();
                var q = (List<DownloadTask>)GetField(f, "queue");
                var first = q.FirstOrDefault();
                var h = first?.Headers ?? [];
                Check("H4 重启后加密请求头还原为明文",
                      h.Contains("Cookie: SESS=verysecret123"), string.Join(" / ", h));
                Check("H4 重启后非敏感请求头原样", h.Contains("Referer: http://r"), string.Join(" / ", h));
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("APPDATA", old);
            try { Directory.Delete(dir, true); } catch { }
        }

        // ---- M11：缓存目录与 --rm-cache-dir ----
        var eng = new Engine(_ => { }, (_, _) => { }, (_, _) => { }, () => true);
        var opt = new Opt { WorkDir = @"C:\work", UseYtDlp = true, MaxThreads = 8, RetryCount = 3, Timeout = 100 };
        var cmd = BuildYtDlp(eng, "http://x/a.m3u8", "剧集", opt, []);
        if (cmd is null)
        {
            Check("M11 / M5 需要 yt-dlp 可用（本机无则跳过）", true, "本机无 yt-dlp");
            return;
        }
        Check("M11 默认不再删除 yt-dlp 缓存", !cmd.Contains("--rm-cache-dir"), string.Join(" ", cmd));
        var ci = cmd.IndexOf("--cache-dir");
        Check("M11 缓存目录指向程序私有目录",
              ci >= 0 && ci + 1 < cmd.Count && cmd[ci + 1].Contains("NM3U8DL_GUI"),
              ci >= 0 && ci + 1 < cmd.Count ? cmd[ci + 1] : "(缺 --cache-dir)");
        var cmdClear = BuildYtDlp(eng, "http://x/a.m3u8", "剧集", opt with { YtDlpClearCache = true }, []);
        Check("M11 显式勾选后才清空缓存", cmdClear is not null && cmdClear.Contains("--rm-cache-dir"));

        // ---- M5：异步探测结论与同步实现一致 ----
        // 必须在无 UI 上下文的线程上等，否则 GetResult 会把续体憋在 WinForms 同步上下文里（死锁）
        var asyncOk = System.Threading.Tasks.Task.Run(() => eng.YtDlpAvailableAsync()).GetAwaiter().GetResult();
        var syncOk = eng.YtDlpAvailable();
        Check("M5 异步探测结论与同步一致", asyncOk == syncOk, $"async={asyncOk} sync={syncOk}");

        // ---- S1：程序目录 / tools\ 下的随包工具必须能被找到（与 PATH 无关）----
        var toolsDir = Path.Combine(AppContext.BaseDirectory, "tools");
        Directory.CreateDirectory(toolsDir);
        var probeExe = Path.Combine(toolsDir, "m3u8dl-bundled-probe.exe");
        try
        {
            File.WriteAllText(probeExe, "");
            Check("S1 随包 tools\\ 目录可被识别",
                  string.Equals(BundledTools.Find("m3u8dl-bundled-probe.exe"), probeExe, StringComparison.OrdinalIgnoreCase),
                  BundledTools.Find("m3u8dl-bundled-probe.exe") ?? "(未找到)");
        }
        finally
        {
            try { File.Delete(probeExe); } catch { }
        }
    }

    /// <summary>反射调用 Engine.BuildYtDlpCmd（与 QaRegression / Tests 里的同名辅助保持同一签名）。</summary>
    static List<string>? BuildYtDlp(Engine eng, string url, string name, Opt o,
                                   List<string> headers, bool impersonate = true)
    {
        var m = typeof(Engine).GetMethod("BuildYtDlpCmd", BindingFlags.Instance | BindingFlags.NonPublic);
        return (List<string>?)m!.Invoke(eng, [url, name, o, headers, impersonate ? "chrome" : null]);
    }

    /// <summary>
    /// 2026-11-18 下载加速回归。四类断言：
    /// <list type="number">
    /// <item>RE 必须带 --auto-select —— 多轨道片源会弹 Spectre 交互选单，GUI 无控制台直接抛
    ///       "Cannot see if a key has been pressed"，这是崩溃级问题，不是优化项；</item>
    /// <item>临时目录必须钉在保存目录内 —— 默认取进程工作目录（会在程序目录堆时间戳目录，
    ///       且跨盘时成品要整份复制）；</item>
    /// <item>合并方式互斥：跳过 / 二进制 / concat 分离器三选一，不能同时下发；</item>
    /// <item>yt-dlp 分片并发与「并发下载音视频」开关解耦，并带直链分块下载。</item>
    /// </list>
    /// </summary>
    static void DownloadSpeedRegression()
    {
        var eng = new Engine(_ => { }, (_, _) => { }, (_, _) => { }, () => true);
        var o = new Opt
        {
            Executable = @"C:\tools\N_m3u8DL-RE.exe",
            WorkDir = @"C:\out",
            MaxThreads = 32,
            RetryCount = 3,
            Timeout = 100,
        };

        List<string> Build(Opt opt, HashSet<string> supported) =>
            (List<string>)Call(eng, "BuildReCmd", "http://x/a.m3u8", "剧集", opt,
                               new List<string>(), supported)!;

        // 空集合 = 「没探测到参数表」，兼容模式下所有参数都下发（覆盖老版本 RE）
        var cmd = Build(o, []);
        Check("RE 必带 --auto-select（多轨道时免交互，否则崩溃）", cmd.Contains("--auto-select"));
        Check("RE 关闭版本更新检查", cmd.Contains("--disable-update-check"));
        Check("RE 关闭 ANSI 颜色（否则进度正则被转义序列打断）", cmd.Contains("--no-ansi-color"));
        // 代理不由本程序实现：兼容模式（supported 为空 = 全量下发）下也不应出现任何代理参数，
        // RE 默认 --use-system-proxy true，用户开 Clash / 走旁路由即可
        Check("RE 不带代理参数（--use-system-proxy / --custom-proxy 均已移除）",
              !cmd.Any(a => a.Contains("proxy", StringComparison.OrdinalIgnoreCase)));

        var ti = cmd.IndexOf("--tmp-dir");
        Check("RE 临时目录钉在保存目录内",
              ti >= 0 && ti + 1 < cmd.Count && cmd[ti + 1] == Engine.TempDirOf(@"C:\out"),
              ti >= 0 && ti + 1 < cmd.Count ? cmd[ti + 1] : "(缺 --tmp-dir)");
        Check("临时目录名固定为 .nm3u8dl-tmp",
              Engine.TempDirOf(@"C:\out") == Path.Combine(@"C:\out", ".nm3u8dl-tmp"));

        // 合并方式互斥
        Check("默认合并走 concat 分离器",
              cmd.Contains("--use-ffmpeg-concat-demuxer") && !cmd.Contains("--binary-merge"));
        var binCmd = Build(o with { BinaryMerge = true }, []);
        Check("二进制合并时不带 concat 分离器",
              binCmd.Contains("--binary-merge") && !binCmd.Contains("--use-ffmpeg-concat-demuxer"));
        var noMerge = Build(o with { NoMerge = true }, []);
        Check("跳过合并时不带任何合并参数",
              noMerge.Contains("--skip-merge")
              && !noMerge.Contains("--binary-merge")
              && !noMerge.Contains("--use-ffmpeg-concat-demuxer"));

        // 受限参数表：不支持的参数必须跳过，不能硬塞导致 RE 报未知参数
        var oldRe = Build(o, ["--thread-count", "--save-dir"]);
        Check("老版本 RE 不支持时跳过 --auto-select", !oldRe.Contains("--auto-select"));
        Check("受支持参数照常下发", oldRe.Contains("--thread-count"));

        // ---- yt-dlp ----
        var y = BuildYtDlp(eng, "http://x/a.m3u8", "剧集",
                           o with { UseYtDlp = true, ConcurrentDownload = false, MaxThreads = 24 },
                           []);
        if (y is null)
        {
            Check("yt-dlp 可用（加速断言跳过）", true, "未找到 yt-dlp，本机无 yt-dlp 时不阻塞其它用例");
        }
        else
        {
            var ci = y.IndexOf("--concurrent-fragments");
            Check("分片并发不受「并发下载音视频」开关影响",
                  ci >= 0 && ci + 1 < y.Count && y[ci + 1] == "24",
                  ci >= 0 && ci + 1 < y.Count ? y[ci + 1] : "(缺 --concurrent-fragments)");
            var hi = y.IndexOf("--http-chunk-size");
            Check("直链分块下载已开启",
                  hi >= 0 && hi + 1 < y.Count && y[hi + 1] == "10M");
        }
    }

    /// <summary>
    /// 2026-11-18 代码审查回归（框架整理后的行为契约）：
    /// - DownloadTask.Id 是运行期身份，不参与持久化；
    /// - 停止批次后「排队中 / 下载中」必须落到「已取消」终态，不能永远停在排队中；
    /// - 任务行解析只剩一份实现：合法行与非法行混排时，合法行照常入队并如实统计跳过数。
    /// </summary>
    static void RefactorRegression()
    {
        var dir = Path.Combine(Path.GetTempPath(), "m3u8dl_rf_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(GuiDir(dir));
        var tasksFile = Path.Combine(GuiDir(dir), "tasks.json");
        var old = Environment.GetEnvironmentVariable("APPDATA");
        Environment.SetEnvironmentVariable("APPDATA", Path.Combine(dir, "appdata"));
        try
        {
            using var f = new MainForm();
            f.Show();
            Application.DoEvents();

            List<DownloadTask> Q() => (List<DownloadTask>)GetField(f, "queue");
            List<string> St() => Q().Select(t => t.Status).ToList();
            string Log() => ((RichTextBox)GetField(f, "txtLog")).Text;

            // ---- 1) 运行期 id 不落盘：tasks.json 里出现 "id" 说明快照把内部身份写进了用户文件 ----
            Call(f, "AddTask", "持久化任务", "http://x/p.m3u8", "待下载", new List<string>(), false);
            var json = File.Exists(tasksFile) ? File.ReadAllText(tasksFile) : "";
            Check("tasks.json 不含运行期 id 字段", json.Length > 0 && !json.Contains("\"id\""), json);

            // ---- 2) 停止批次：排队中/下载中必须落终态，否则界面会永远停在「排队中」 ----
            Call(f, "AddTask", "排队任务", "http://x/q.m3u8", "排队中", new List<string>(), false);
            typeof(MainForm).GetField("batchRunning", BindingFlags.Instance | BindingFlags.NonPublic)!
                            .SetValue(f, true);
            Call(f, "StopBatch");
            Application.DoEvents();
            Check("停止批次后「排队中」转为已取消", St().Contains("已取消"), string.Join(",", St()));
            Check("停止批次后不再残留排队中", !St().Contains("排队中"), string.Join(",", St()));
            Check("停止批次后按钮恢复为「开始下载」", ((Button)GetField(f, "btnStart")).Text == "开始下载",
                  ((Button)GetField(f, "btnStart")).Text);

            // ---- 3) 粘贴/导入共用同一份解析：坏行跳过、好行入队、日志如实统计 ----
            Call(f, "AddTasksFromText",
                 "合法任务|http://x/ok.m3u8\n坏任务|ftp://x/bad.m3u8\n#注释行\n没有分隔符的行");
            var names = Q().Select(t => t.Name).ToList();
            Check("统一解析：合法行入队", names.Contains("合法任务"), string.Join(",", names));
            Check("统一解析：非 http 地址不入队", !names.Contains("坏任务"), string.Join(",", names));
            Check("统一解析：跳过行数写入日志", Log().Contains("跳过 2 行"), Log().Split('\n').LastOrDefault() ?? "");
        }
        finally
        {
            Environment.SetEnvironmentVariable("APPDATA", old);
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    /// <summary>
    /// S5 回归：
    /// - BUG-8 批量粘贴期间 bulkSave=true 抑制每条写盘，循环结束统一落盘一次且内容完整；
    /// - BUG-9 构造期后台预热不污染启动日志（无"未找到 yt-dlp"这类探测日志）；
    /// - BUG-10 Engine.TerminateAll 在空进程表上调用安全不抛。
    /// </summary>
    static void S5Regression()
    {
        var dir = Path.Combine(Path.GetTempPath(), "m3u8dl_s5_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(GuiDir(dir));
        var tasksFile = Path.Combine(GuiDir(dir), "tasks.json");
        var old = Environment.GetEnvironmentVariable("APPDATA");
        Environment.SetEnvironmentVariable("APPDATA", Path.Combine(dir, "appdata"));
        try
        {
            using (var f = new MainForm())
            {
                f.Show();
                Application.DoEvents();

                // BUG-9：构造期静默预热，启动日志不应出现探测类文案
                var log = ((RichTextBox)GetField(f, "txtLog")).Text;
                Check("BUG-9 预热不污染启动日志", !log.Contains("未找到 yt-dlp") && !log.Contains("探测 "), log);

                // BUG-8：模拟批量——bulkSave=true 时连续 AddTask 不应每条落盘，
                // 结束显式 SaveTasks 后文件应包含全部条目。
                var bulkField = typeof(MainForm).GetField("bulkSave", BindingFlags.Instance | BindingFlags.NonPublic)!;
                bulkField.SetValue(f, true);
                try
                {
                    for (var i = 1; i <= 30; i++)
                        Call(f, "AddTask", $"批量{i}", $"http://x/bulk{i}.m3u8", "待下载", new List<string>(), false);
                    // bulkSave 期间不应产生任何落盘
                    Check("BUG-8 批量期间抑制单条写盘", !File.Exists(tasksFile),
                          File.Exists(tasksFile) ? "文件在批量期间已出现" : "ok");
                }
                finally { bulkField.SetValue(f, false); }

                Call(f, "SaveTasks");
                var json = File.Exists(tasksFile) ? File.ReadAllText(tasksFile) : "";
                Check("BUG-8 批量结束统一落盘全部条目",
                      json.Contains("批量1") && json.Contains("批量30"), json.Length.ToString());
            }

            // BUG-10：空进程表 TerminateAll 安全
            var eng = new Engine(_ => { }, (_, _) => { }, (_, _) => { }, () => false);
            var terminated = true;
            try { eng.TerminateAll(); } catch { terminated = false; }
            Check("BUG-10 TerminateAll 空表安全", terminated);
        }
        finally
        {
            Environment.SetEnvironmentVariable("APPDATA", old);
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    /// <summary>BUG-1：ApplyRename 后 queue 与 grid 同步、且落盘到 tasks.json。</summary>
    static void RenameRegression()
    {
        var dir = Path.Combine(Path.GetTempPath(), "m3u8dl_ren_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(GuiDir(dir));
        var old = Environment.GetEnvironmentVariable("APPDATA");
        Environment.SetEnvironmentVariable("APPDATA", Path.Combine(dir, "appdata"));
        try
        {
            using var f = new MainForm();
            f.Show();
            Application.DoEvents();
            Call(f, "AddTask", "原名", "http://x/rename.m3u8", "待下载", new List<string>(), false);
            var queue = (List<DownloadTask>)GetField(f, "queue");
            var grid = (DataGridView)GetField(f, "grid");
            Check("BUG-1 重命名前基线就绪", queue.Count == 1 && queue[0].Name == "原名", queue.Count.ToString());

            Call(f, "ApplyRename", 0, "新名称");

            Check("BUG-1 重命名后模型更新", queue.Count == 1 && queue[0].Name == "新名称",
                  queue.Count > 0 ? queue[0].Name : "empty");
            Check("BUG-1 重命名后表格同步",
                  Convert.ToString(grid.Rows[0].Cells[0].Value) == "新名称",
                  Convert.ToString(grid.Rows[0].Cells[0].Value) ?? "null");
            var tasksFile = Path.Combine(GuiDir(dir), "tasks.json");
            Check("BUG-1 重命名后落盘",
                  File.Exists(tasksFile) && File.ReadAllText(tasksFile).Contains("新名称"));

            // 同名/空名不得改动
            Call(f, "ApplyRename", 0, "新名称");
            Call(f, "ApplyRename", 0, "   ");
            Check("BUG-1 同值与空名不改动", queue[0].Name == "新名称", queue[0].Name);
        }
        finally
        {
            Environment.SetEnvironmentVariable("APPDATA", old);
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    /// <summary>BUG-2：干净的 tasks.json 载入不应被回写（字节与 mtime 均不变）。</summary>
    static void NoDirtyLoadRegression()
    {
        var dir = Path.Combine(Path.GetTempPath(), "m3u8dl_nodirty_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(GuiDir(dir));
        var tasksFile = Path.Combine(GuiDir(dir), "tasks.json");
        const string json = """
        [
          { "name": "任务甲", "url": "http://x/j.m3u8", "status": "完成", "headers": [] },
          { "name": "任务乙", "url": "http://x/y.m3u8", "status": "待下载", "headers": [] }
        ]
        """;
        File.WriteAllText(tasksFile, json, new UTF8Encoding(false));
        var oldTime = DateTime.UtcNow.AddMinutes(-10);
        File.SetLastWriteTimeUtc(tasksFile, oldTime);
        var beforeBytes = File.ReadAllBytes(tasksFile);
        var beforeMtime = File.GetLastWriteTimeUtc(tasksFile);

        var old = Environment.GetEnvironmentVariable("APPDATA");
        Environment.SetEnvironmentVariable("APPDATA", Path.Combine(dir, "appdata"));
        try
        {
            using var f = new MainForm();
            f.Show();
            Application.DoEvents();
            Check("BUG-2 无 dirty 时内容不变", beforeBytes.SequenceEqual(File.ReadAllBytes(tasksFile)));
            Check("BUG-2 无 dirty 时 mtime 不变",
                  File.GetLastWriteTimeUtc(tasksFile) == beforeMtime,
                  $"{beforeMtime:O} vs {File.GetLastWriteTimeUtc(tasksFile):O}");
            var queue = (List<DownloadTask>)GetField(f, "queue");
            Check("BUG-2 历史任务仍正常载入", queue.Count == 2, queue.Count.ToString());
        }
        finally
        {
            Environment.SetEnvironmentVariable("APPDATA", old);
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    /// <summary>
    /// BUG-2 + BUG-13：含清洗后同名（A:B 与 A/B）的 tasks.json 载入后应去重回写，
    /// 并生成 .bak 备份。验证 dirty 场景确实落盘、且去重键使用 Sanitize 后的名称。
    /// </summary>
    static void DirtyLoadRegression()
    {
        var dir = Path.Combine(Path.GetTempPath(), "m3u8dl_dirty_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(GuiDir(dir));
        var tasksFile = Path.Combine(GuiDir(dir), "tasks.json");
        const string json = """
        [
          { "name": "A:B", "url": "http://x/same.m3u8", "status": "待下载", "headers": [] },
          { "name": "A/B", "url": "http://x/same.m3u8", "status": "待下载", "headers": [] }
        ]
        """;
        File.WriteAllText(tasksFile, json, new UTF8Encoding(false));

        var old = Environment.GetEnvironmentVariable("APPDATA");
        Environment.SetEnvironmentVariable("APPDATA", Path.Combine(dir, "appdata"));
        try
        {
            using var f = new MainForm();
            f.Show();
            Application.DoEvents();
            var queue = (List<DownloadTask>)GetField(f, "queue");
            Check("BUG-13 清洗后同名被去重", queue.Count == 1, queue.Count.ToString());
            Check("BUG-13 去重后名称已 Sanitize",
                  queue.Count == 1 && queue[0].Name == "A_B",
                  queue.Count > 0 ? queue[0].Name : "empty");
            Check("BUG-2 dirty 场景生成 .bak 备份", File.Exists(tasksFile + ".bak"));
            var after = File.ReadAllText(tasksFile);
            var urlHits = System.Text.RegularExpressions.Regex.Matches(after, "http://x/same.m3u8").Count;
            Check("BUG-2 dirty 场景落盘为 1 条", urlHits == 1, urlHits.ToString());
        }
        finally
        {
            Environment.SetEnvironmentVariable("APPDATA", old);
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    /// <summary>BUG-12：AppendLog 的 logLines 按实际行数累加（多行文本不再只算 1 行）。</summary>
    static void LogLinesRegression()
    {
        var dir = Path.Combine(Path.GetTempPath(), "m3u8dl_log_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(GuiDir(dir));
        var old = Environment.GetEnvironmentVariable("APPDATA");
        Environment.SetEnvironmentVariable("APPDATA", Path.Combine(dir, "appdata"));
        try
        {
            using var f = new MainForm();
            f.Show();
            Application.DoEvents();
            var linesField = typeof(MainForm).GetField("logLines", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var txtLog = (RichTextBox)GetField(f, "txtLog");
            // 用相对基线：启动时可能已有「插件接收端已开启」之类的日志，绝对行数会漂
            var baseline = (int)linesField.GetValue(f)!;
            Call(f, "AppendLog", "第一行\n第二行\n第三行");
            var counted = (int)linesField.GetValue(f)! - baseline;
            Check("BUG-12 多行日志按实际行数计数", counted == 3, counted.ToString());
            Check("BUG-12 日志文本完整", txtLog.Text.Contains("第三行"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("APPDATA", old);
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    /// <summary>
    /// 队列「速度」列回归。样例字符串取自真实输出，不是编出来的：
    /// RE 的进度行形如 <c>2/6 33.33% 1.33MB/3.98MB646.63KBps00:00:03</c>（速率紧跟已下载/总量，
    /// 后面那段 "00:00:03" 没有空格分隔，所以解析不能依赖 \b 或空白）。四类断言：
    /// <list type="number">
    /// <item>格式化：0 显示占位符而不是 "0 B/s"（刚起步时引擎给 0，显示 0 会像卡死）；</item>
    /// <item>解析：KBps/MBps/Bps 三种单位换算，以及 0 值判为「测不出」；</item>
    /// <item>列序：速度在进度与文件大小之间，加列不能破坏既有列偏移；</item>
    /// <item>生命周期：写入生效、归零回占位符、终态必须清空。</item>
    /// </list>
    /// </summary>
    static void SpeedColumnRegression()
    {
        Check("速度格式化：0 显示占位符", Naming.FmtSpeed(0) == "—", Naming.FmtSpeed(0));
        Check("速度格式化：负数显示占位符", Naming.FmtSpeed(-5) == "—", Naming.FmtSpeed(-5));
        Check("速度格式化：KB 档", Naming.FmtSpeed(1536) == "1.5 KB/s", Naming.FmtSpeed(1536));
        Check("速度格式化：MB 档", Naming.FmtSpeed(5 * 1024 * 1024) == "5.00 MB/s", Naming.FmtSpeed(5 * 1024 * 1024));

        var parse = typeof(Engine).GetMethod("ParseSpeedToken", BindingFlags.Static | BindingFlags.NonPublic)!;
        long P(string s) => (long)parse.Invoke(null, [s])!;

        const string reLine = "Vid 1280x720 | 2000 Kbps ------ 2/6 33.33% 1.33MB/3.98MB646.63KBps00:00:03";
        Check("RE 整行进度里取出速率（单位 KBps）", P(reLine) == 662149, P(reLine).ToString());
        Check("速率解析：MBps", P("1.20MBps") == 1258291, P("1.20MBps").ToString());
        Check("速率解析：裸 Bps", P("512Bps") == 512, P("512Bps").ToString());
        Check("速率解析：0.00Bps 视为测不出", P("0.00Bps") == -1, P("0.00Bps").ToString());
        Check("速率解析：无速率字段返回 -1", P("INFO : Done") == -1, P("INFO : Done").ToString());

        // yt-dlp 侧必须把 speed 塞进进度模板，否则拿不到速率
        var eng = new Engine(_ => { }, (_, _) => { }, (_, _) => { }, () => true);
        var o = new Opt
        {
            Executable = @"C:\tools\N_m3u8DL-RE.exe",
            WorkDir = @"C:\out",
            UseYtDlp = true,
            MaxThreads = 8,
            RetryCount = 3,
            Timeout = 100,
        };
        var y = BuildYtDlp(eng, "http://x/a.m3u8", "剧集", o, []);
        if (y is null)
        {
            Check("yt-dlp 可用（速率模板断言跳过）", true, "本机无 yt-dlp");
        }
        else
        {
            var ti = y.IndexOf("--progress-template");
            var tpl = ti >= 0 && ti + 1 < y.Count ? y[ti + 1] : "";
            Check("yt-dlp 进度模板带速率字段", tpl.Contains("%(progress.speed)s"), tpl);
        }

        // 端到端：真起一个子进程产出 4 段进度帧，验证「解析 → 回调」这段真的通了
        // （只测正则是不够的，回调没接上照样不显示）
        var fake = Tests.FindFakeExe() ?? "";
        if (!File.Exists(fake))
        {
            Check("FakeDownloader 可用（速率端到端断言跳过）", true, "未设置 FAKE_EXE");
        }
        else
        {
            var work = Path.Combine(Path.GetTempPath(), "m3u8dl_spd_e2e_" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(work);
            try
            {
                long got = -1;
                var eng2 = new Engine(_ => { }, (_, _) => { }, (_, _) => { }, (_, bps) => got = bps, () => true);
                var opt = o with { WorkDir = work };
                var cmd = new List<string> { fake, "-o", Path.Combine(work, "e2e.%(ext)s"), "--newline" };
                var mi = typeof(Engine).GetMethod("YtDlpAttemptAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var t = (Task)mi.Invoke(eng2, [cmd, opt, "e2e", 7, DateTime.Now])!;
                t.Wait(20000);
                Check("yt-dlp 进度帧里的速率到达回调", got > 0, got.ToString());
            }
            finally { try { Directory.Delete(work, true); } catch { } }
        }

        // ---- UI：列序与写入/清空 ----
        var dir = Path.Combine(Path.GetTempPath(), "m3u8dl_spd_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(GuiDir(dir));
        var old = Environment.GetEnvironmentVariable("APPDATA");
        Environment.SetEnvironmentVariable("APPDATA", Path.Combine(dir, "appdata"));
        try
        {
            using var f = new MainForm();
            f.Show();
            Application.DoEvents();
            var grid = (DataGridView)GetField(f, "grid");
            var headers = string.Join("|", grid.Columns.Cast<DataGridViewColumn>().Select(c => c.HeaderText));
            Check("速度列位于进度与文件大小之间",
                  grid.Columns.Count == 5
                  && Convert.ToString(grid.Columns[3].HeaderText) == "速度"
                  && Convert.ToString(grid.Columns[4].HeaderText) == "文件大小",
                  headers);

            Call(f, "AddTask", "示例", "http://x/speed.m3u8", "下载中", new List<string>(), false);
            var queue = (List<DownloadTask>)GetField(f, "queue");
            var id = queue[0].Id;
            Call(f, "SetSpeed", id, 5L * 1024 * 1024);
            Check("速率写入表格", Convert.ToString(grid.Rows[0].Cells[3].Value) == "5.00 MB/s",
                  Convert.ToString(grid.Rows[0].Cells[3].Value) ?? "null");
            Call(f, "SetSpeed", id, 0);
            Check("速率为 0 时回到占位符", Convert.ToString(grid.Rows[0].Cells[3].Value) == "—",
                  Convert.ToString(grid.Rows[0].Cells[3].Value) ?? "null");

            Call(f, "SetSpeed", id, 3L * 1024 * 1024);
            Call(f, "SetStatus", id, "完成");
            Check("完成后速度列清空（不留上一帧数值）",
                  Convert.ToString(grid.Rows[0].Cells[3].Value) == "—",
                  Convert.ToString(grid.Rows[0].Cells[3].Value) ?? "null");
            var speeds = (System.Collections.IDictionary)GetField(f, "speeds");
            Check("终态后不再计入总速度", speeds.Count == 0, speeds.Count.ToString());
        }
        finally
        {
            Environment.SetEnvironmentVariable("APPDATA", old);
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    /// <summary>
    /// 2026-12-03 的真实日志：同一 URL、同一组请求头，N_m3u8DL-RE 的 KEY 与分片全 403
    /// （.NET HttpClient 的 TLS 指纹），yt-dlp 带 impersonate 一次就下完。
    /// 要求：RE 失败后能自动切 yt-dlp；且两个引擎的回退不能互相踢皮球。
    /// </summary>
    static void ReToYtDlpFallbackRegression()
    {
        var o = new Opt { Executable = @"C:\tools\N_m3u8DL-RE.exe", WorkDir = @"C:\out" };

        // 日志原文（去时间戳），顺序与内容照抄
        var reTail = string.Join('\n',
            "WARN : Response status code does not indicate success: 403 (Forbidden). retryCount: 0",
            "ERROR: 获取KEY失败，忽略读取.: Response status code does not indicate success: 403 (Forbidden).",
            "WARN : 检测到无法识别的加密方式，自动开启二进制合并",
            "ERROR: Vid 处理失败",
            "Unhandled exception: System.Exception: Download first segment failed!");

        Check("RE 403 → 切 yt-dlp", Engine.ShouldFallbackToYtDlp(reTail, o));
        Check("只报 KEY 失败也切", Engine.ShouldFallbackToYtDlp("ERROR: 获取KEY失败，忽略读取.", o));
        Check("只报首片失败也切", Engine.ShouldFallbackToYtDlp("System.Exception: Download first segment failed!", o));
        Check("只报 403 (Forbidden) 也切",
              Engine.ShouldFallbackToYtDlp("Response status code does not indicate success: 403 (Forbidden).", o));
        Check("识别不出加密方式也切", Engine.ShouldFallbackToYtDlp("WARN : 检测到无法识别的加密方式", o));

        // 反例：换引擎解决不了的失败不能触发，否则白跑一遍还会把真实原因盖掉
        Check("混流失败不切（ffmpeg 问题）", !Engine.ShouldFallbackToYtDlp("ERROR : Mux failed", o));
        Check("DNS 失败不切", !Engine.ShouldFallbackToYtDlp("No such host is known. (cdn.example:443)", o));
        Check("缺 ffmpeg 不切", !Engine.ShouldFallbackToYtDlp("FileNotFoundException: ffmpeg not found", o));
        Check("空结尾不切", !Engine.ShouldFallbackToYtDlp("", o));
        Check("已经是 yt-dlp 路径不切", !Engine.ShouldFallbackToYtDlp(reTail, o with { UseYtDlp = true }));
        Check("只解析不下载不切", !Engine.ShouldFallbackToYtDlp(reTail, o with { OnlyParseM3u8 = true }));

        // ---- 清单里分片/KEY 自带签名 → 不能再追加清单 query（否则 auth_key 重复 → 403）----
        var signed = M3U8Probe.Parse("""
            #EXTM3U
            #EXT-X-VERSION:3
            #EXT-X-KEY:METHOD=AES-128,URI="https://cdn.example/key?auth_key=1-2-3"
            #EXTINF:5.0,
            seg-1.ts?auth_key=1-2-3
            """, "https://cdn.example/a.m3u8", 200);
        Check("分片/KEY 自带 auth_key → UriSigned", signed.UriSigned);

        var plain = M3U8Probe.Parse("""
            #EXTM3U
            #EXT-X-VERSION:3
            #EXTINF:5.0,
            seg-1.ts
            """, "https://cdn.example/a.m3u8", 200);
        Check("相对路径分片不带签名 → 仍然要追加清单参数", !plain.UriSigned);

        var plainParam = M3U8Probe.Parse("""
            #EXTM3U
            #EXTINF:5.0,
            seg-1.ts?start=0
            """, "https://cdn.example/a.m3u8", 200);
        Check("普通参数（start=0）不算签名", !plainParam.UriSigned);

        var keySigned = M3U8Probe.Parse("""
            #EXTM3U
            #EXT-X-KEY:METHOD=AES-128,URI="key.bin?token=abc"
            #EXTINF:5.0,
            seg-1.ts
            """, "https://cdn.example/a.m3u8", 200);
        Check("KEY 地址自带 token → UriSigned", keySigned.UriSigned);

        // ---- 「要不要下发 --append-url-params」的完整决策表 ----
        // 2026-12-03 22:34 那份详细日志：五集全 403，而预检结论、参数取舍、回退判定一个字都没留下。
        // 其中一条根因就是把「不知道」当成了「没有签名」：只取到主清单时也照样追加。
        var eng = new Engine(_ => { }, (_, _) => { }, (_, _) => { }, () => true);
        // _probe 已改为 AsyncLocal（并发批次互不覆盖），这里要直接操作它的后备字段；
        // 测试与 BuildReCmd 在同一线程上跑，AsyncLocal.Value 的读写是同一个上下文。
        var probeField = typeof(Engine).GetField("_probeLocal", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var probeLocal = (AsyncLocal<M3U8ProbeResult?>)probeField.GetValue(eng)!;

        List<string> Build(Opt opt, string url = "https://cdn.example/a.m3u8?auth_key=1-2-3")
            => (List<string>)Call(eng, "BuildReCmd", url, "剧集", opt, new List<string>(), new HashSet<string>())!;

        // 1) 预检彻底失败（生产里等于没有结论）：不追加 —— 错追加必 403，漏追加还有救
        probeLocal.Value = null;
        Check("预检没结果时不追加（保守）",
              !Build(o with { AppendUrlParams = true }).Contains("--append-url-params"));

        // 2) 只看到主清单（子清单没取到）：同样按「不知道分片写法」处理
        probeLocal.Value = M3U8Probe.Parse("""
            #EXTM3U
            #EXT-X-STREAM-INF:BANDWIDTH=1,JRESOLUTION=1x1
            index.m3u8?auth_key=9-9-9
            """, "https://cdn.example/a.m3u8", 200);
        Check("只取到主清单时不追加（不知道分片写法）",
              !Build(o with { AppendUrlParams = true }).Contains("--append-url-params"));

        // 3) 拿到分片且是裸相对路径：该追加（这类站靠清单参数给分片补签名）
        var plainProbe = M3U8Probe.Parse("""
            #EXTM3U
            #EXTINF:4.0,
            seg000.ts
            """, "https://cdn.example/a.m3u8", 200);
        probeLocal.Value = plainProbe;
        Check("分片是裸相对路径时追加清单参数",
              Build(o with { AppendUrlParams = true }).Contains("--append-url-params"));

        // 4) 分片自带签名：不追加
        probeLocal.Value = M3U8Probe.Parse("""
            #EXTM3U
            #EXTINF:4.0,
            seg000.ts?auth_key=7-7-7
            """, "https://cdn.example/a.m3u8", 200);
        Check("分片自带签名时不追加",
              !Build(o with { AppendUrlParams = true }).Contains("--append-url-params"));

        // 5) 本批已实测「该站追加就被判签名不符」：同站后续集数直接不追加，但不跨站降级
        probeLocal.Value = plainProbe;
        ((HashSet<string>)GetField(eng, "_noAppendHosts")).Add("cdn.example");
        Check("已实测该站追加会被拒 → 同站不再追加",
              !Build(o with { AppendUrlParams = true }).Contains("--append-url-params"));
        Check("换站仍按预检结论追加（不做永久降级）",
              Build(o with { AppendUrlParams = true }, "https://other.example/a.m3u8")
                  .Contains("--append-url-params"));

        // 6) 用户没勾这个开关：预检说什么都不追加
        Check("未勾选该开关时不追加",
              !Build(o with { AppendUrlParams = false }).Contains("--append-url-params"));

        // ---- 输出黑匣子：进度刷屏 + 三十行调用栈，都不能把 403 挤掉 ----
        var bag = new ReTailBuffer();
        for (var i = 0; i < 200; i++)
            bag.Add($"Vid ------------------------------ 0/66 0.00% - 0.00Bps({i}) --:--:--", true);
        bag.Add("ERROR: 获取KEY失败，忽略读取.: Response status code does not indicate success: 403 (Forbidden).", false);
        for (var i = 0; i < 40; i++)
            bag.Add($"   at N_m3u8DL_RE.DownloadManager.SimpleDownloadManager.<StartDownloadAsync>d__20.MoveNext() + 0x{i}", false);
        var bagText = bag.Text;
        Check("进度行不进黑匣子（窗口不被刷屏占满）", bag.Count <= 41, bag.Count.ToString());
        Check("调用栈之后 403 仍在黑匣子里", bagText.Contains("403 (Forbidden)"));
        Check("调用栈之后 KEY 失败仍在黑匣子里", bagText.Contains("获取KEY失败"));
        Check("黑匣子足以触发回退判定", Engine.ShouldFallbackToYtDlp(bagText, o));
    }

    /// <summary>
    /// 短时播放凭证自愈（柚子短剧 403「播放凭证已过期」）的回归。
    /// 纯逻辑用例：真站接口是否可用不适合放进离线断言，见 .ext_test/probe-yz*.js。
    /// </summary>
    static void PlaybackRefreshRegression()
    {
        const string vid = "fce26b53-79ca-41a1-859e-b38310959be5";
        const string ver = "0347d075-2b2a-4bf1-aaf8-da42be1f3e06";
        var master = $"https://yzdju.cc/media/{vid}/{ver}/master.m3u8";

        // 1) 认得出「清单地址 → 播放凭证接口」，且保留原站 origin（凭证只对本站 Cookie 生效）
        Check("凭证接口：/media/{id}/…/master.m3u8 换出同源 playback 地址",
              PlaybackRefresh.EndpointFor(master) ==
              $"https://yzdju.cc/api/playback/{vid}?mode=mse&startup=1",
              PlaybackRefresh.EndpointFor(master) ?? "null");

        // 2) 清单带 query 时仍按路径识别（签名参数不影响判据）
        Check("凭证接口：带 query 的清单地址照样识别",
              PlaybackRefresh.EndpointFor(master + "?auth_key=1") ==
              $"https://yzdju.cc/api/playback/{vid}?mode=mse&startup=1");

        // 3) 不像的地址一律不动：普通 CDN / 非 uuid 路径 / 子清单
        Check("凭证接口：普通 CDN 地址不触发",
              PlaybackRefresh.EndpointFor("https://cdn.example/hls/abc/index.m3u8") is null);
        Check("凭证接口：子清单（1280/playlist.m3u8）不触发",
              PlaybackRefresh.EndpointFor($"https://yzdju.cc/media/{vid}/{ver}/1280/playlist.m3u8") is null);
        Check("凭证接口：非 http(s) 不触发",
              PlaybackRefresh.EndpointFor("file:///tmp/a.m3u8") is null);

        // 4) 合并：新值覆盖同名，旧的独有项（登录态）必须留下 —— 只带新凭证是 403，
        //    实测要 eden_account + eden_play + eden_free_play 三个一起才 200
        var merged = PlaybackRefresh.Merge(
            "eden_account=old-acct; eden_play_x=stale; _ga=GA1", ["eden_play_x=fresh", "_ym_uid=9"]);
        Check("凭证合并：过期凭证被新值覆盖", merged.Contains("eden_play_x=fresh") && !merged.Contains("stale"));
        Check("凭证合并：登录态 Cookie 保留", merged.Contains("eden_account=old-acct"));
        Check("凭证合并：接口新下发的 Cookie 一并带上", merged.Contains("_ym_uid=9"));
        Check("凭证合并：原有顺序不被搅乱", merged.StartsWith("eden_account=old-acct; eden_play_x=fresh"));

        // 5) 没有 Cookie 就不发请求（换不出凭证，别白白打一次接口）
        var noCookie = PlaybackRefresh.TryAsync(master, ["Referer: https://yzdju.cc/x"], _ => { })
                                    .GetAwaiter().GetResult();
        Check("凭证刷新：任务行没有 Cookie 时直接放弃", noCookie is null);
    }
}

