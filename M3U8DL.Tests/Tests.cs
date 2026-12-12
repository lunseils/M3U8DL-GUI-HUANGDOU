using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;
using M3U8DL.Browser;

namespace M3U8DL.Tests;

/// <summary>
/// C# 版回归测试：
///   1) 文件名规则与成品识别（对应 Python 版 test_audit_fixes.py 的用例）
///   2) 引擎命令构造
///   3) 用假下载器真跑一遍队列（yt-dlp / RE / 跳过成品 / 合流失败 / 降级重试）
/// </summary>
internal static class Tests
{
    static int _fail;
    static int _pass;
    /// <summary>WebView2 参数实验里统计到的子进程崩溃次数（给退出码用）。</summary>
    static int _probeFails;

    static void Check(string name, bool ok, string? detail = "")
    {
        if (ok) { _pass++; Console.WriteLine($"  ✅ {name}"); }
        else { _fail++; Console.WriteLine($"  ❌ {name}  {detail}"); }
    }

    /// <summary>
    /// 等收藏夹刷出期望行数。抽屉的搜索是 120ms 防抖的，测试里设完 Filter.Text
    /// 立刻数控件必然数到旧值；这里泵消息 + 短睡，等到预期或超时为止。
    /// </summary>
    static void WaitForDrawer(M3U8DL.Browser.FavoritesDrawer drawer, int expect, int timeoutMs = 1200)
    {
        for (var t = 0; t < timeoutMs; t += 30)
        {
            Application.DoEvents();
            if (drawer.RowCountForTest == expect) return;
            Thread.Sleep(30);
        }
        Application.DoEvents();
    }

    static string Root => Path.GetDirectoryName(Environment.GetCommandLineArgs()[0])!;

    /// <summary>
    /// 用给定启动参数拉起一个真实 WebView2，跑 <paramref name="seconds"/> 秒，统计子进程崩溃。
    /// 目的：本机兼容模式（--no-sandbox）下观察到「就绪后整 60 秒，Utility 连崩 8 次 exit 0x5」，
    /// 加哪些开关能压住它、哪些没用，必须用真浏览器对照，不能靠猜。
    /// </summary>
    static void WvProbe(string extraArgs, int seconds = 80)
    {
        // 默认用全新空目录；--wvdir= 可指向主程序正在用的那个目录，
        // 用来区分「是参数问题」还是「这份历史数据/缓存的问题」。
        var dirArg = Environment.GetCommandLineArgs()
            .FirstOrDefault(a => a.StartsWith("--wvdir=", StringComparison.OrdinalIgnoreCase));
        var dir = dirArg is null
            ? Path.Combine(Path.GetTempPath(), "wvprobe-" + Guid.NewGuid().ToString("N")[..8])
            : dirArg["--wvdir=".Length..].Trim('"');
        Directory.CreateDirectory(dir);
        Console.WriteLine($"参数：{(extraArgs.Length == 0 ? "(空)" : extraArgs)}");
        Console.WriteLine($"数据目录：{dir}");

        var view = new Microsoft.Web.WebView2.WinForms.WebView2 { Dock = DockStyle.Fill };
        var f = new Form { Width = 900, Height = 600, Text = "wvprobe" };
        f.Controls.Add(view);

        var fails = 0;
        var sw = Stopwatch.StartNew();

        // 必须在带消息泵的线程里 await：EnsureCoreWebView2Async 的完成回调走 UI 消息循环，
        // 在 UI 线程上 .GetAwaiter().GetResult() 会直接死锁（第一次写就踩了，卡了 5 分钟）。
        f.Shown += async (_, _) =>
        {
            try
            {
                var env = await Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateAsync(
                    userDataFolder: dir,
                    options: new Microsoft.Web.WebView2.Core.CoreWebView2EnvironmentOptions
                    {
                        AdditionalBrowserArguments = extraArgs,
                    });
                await view.EnsureCoreWebView2Async(env);
                view.CoreWebView2.ProcessFailed += (_, e) =>
                {
                    fails++;
                    Console.WriteLine($"  [!] {sw.Elapsed.TotalSeconds,5:0.0}s {e.ProcessFailedKind} · {e.Reason} · 0x{e.ExitCode:X8}");
                };
                // 主程序还额外启用了 CDP 抓包：只开浏览器不加 DevTools 域时本机并不崩，
                // 所以这一项必须能单独开关，否则实验结论会漏掉真正的触发条件。
                if (Environment.GetCommandLineArgs().Contains("--wvcdp"))
                {
                    await view.CoreWebView2.CallDevToolsProtocolMethodAsync("Network.enable", "{}");
                    await view.CoreWebView2.CallDevToolsProtocolMethodAsync("Page.enable", "{}");
                    await view.CoreWebView2.CallDevToolsProtocolMethodAsync("Runtime.enable", "{}");
                    foreach (var ev in new[] { "Network.requestWillBeSent", "Network.responseReceived", "Network.loadingFinished" })
                        view.CoreWebView2.GetDevToolsProtocolEventReceiver(ev);
                    if (Environment.GetCommandLineArgs().Contains("--wvcache"))
                    {
                        await view.CoreWebView2.CallDevToolsProtocolMethodAsync("Network.setCacheDisabled", "{\"cacheDisabled\":true}");
                        Console.WriteLine("  · 已禁用缓存（setCacheDisabled）");
                    }
                    Console.WriteLine("  · 已启用 CDP（Network/Page/Runtime）");
                }
                // 主程序会在 document-start 注册脚本（去广告 / iframe 桥）。这个 API 在本机
                // 有过「几字节脚本都不返回」的前科，怀疑它才是跨站导航被 abort 的原因，
                // 所以单独开一个开关来复现。
                if (Environment.GetCommandLineArgs().Contains("--wvscript"))
                {
                    var t0 = sw.Elapsed.TotalSeconds;
                    await view.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync("window.__probe=1;");
                    Console.WriteLine($"  · 已注册 document-start 脚本（耗时 {sw.Elapsed.TotalSeconds - t0:0.00}s）");
                }
                var urlArg = Environment.GetCommandLineArgs()
                    .FirstOrDefault(a => a.StartsWith("--wvurl=", StringComparison.OrdinalIgnoreCase));
                var target = urlArg is null ? "https://www.baidu.com/" : urlArg["--wvurl=".Length..].Trim('"');
                // 第二个地址：用来验证「首个导航能通、之后跨站被丢弃」到底是环境限制还是程序代码导致。
                var url2Arg = Environment.GetCommandLineArgs()
                    .FirstOrDefault(a => a.StartsWith("--wvurl2=", StringComparison.OrdinalIgnoreCase));
                var target2 = url2Arg?["--wvurl2=".Length..].Trim('"');
                Console.WriteLine($"  · 导航目标：{target}" + (target2 is null ? "" : $" → 之后 {target2}"));
                var navCount = 0;
                view.CoreWebView2.NavigationCompleted += async (_, e) =>
                {
                    Console.WriteLine($"  · [{++navCount}] NavigationCompleted IsSuccess={e.IsSuccess} " +
                                      $"Status={e.WebErrorStatus} Source={view.CoreWebView2.Source}");
                    try
                    {
                        var probe = await view.CoreWebView2.ExecuteScriptAsync(
                            "(document.body ? document.body.innerText.trim().slice(0,160) : '(无 body)') + ' ||| ' + document.title");
                        Console.WriteLine($"  · 页面内容探测（正文长度|标题）：{probe}");
                    }
                    catch (Exception ex) { Console.WriteLine("  · 内容探测失败：" + ex.Message); }
                    if (navCount == 1 && target2 is not null)
                    {
                        Console.WriteLine($"  · 4 秒后发起第二次跨站导航：{target2}");
                        var t2 = new System.Windows.Forms.Timer { Interval = 4000 };
                        t2.Tick += (_, _) =>
                        {
                            t2.Stop();
                            t2.Dispose();
                            try { view.CoreWebView2.Navigate(target2); }
                            catch (Exception ex) { Console.WriteLine("  · 第二次导航抛错：" + ex.Message); }
                        };
                        t2.Start();
                    }
                };
                view.CoreWebView2.Navigate(target);
                Console.WriteLine($"  · 浏览器已就绪（{sw.Elapsed.TotalSeconds:0.0}s），开始计时");
            }
            catch (Exception ex)
            {
                Console.WriteLine("初始化失败：" + ex.GetType().Name + " " + ex.Message);
                f.Close();
            }
        };

        var tick = new System.Windows.Forms.Timer { Interval = 5_000 };
        tick.Tick += (_, _) =>
        {
            Console.WriteLine($"  · {sw.Elapsed.TotalSeconds,3:0}s 崩溃累计 {fails}");
            if (sw.Elapsed.TotalSeconds < seconds) return;
            tick.Stop();
            var title = "(取不到)";
            // 用 DocumentTitle 而不是 ExecuteScriptAsync：后者同样要消息泵，在 Tick 里同步等会死锁
            try { title = view.CoreWebView2?.DocumentTitle ?? "(无页面)"; } catch { }
            Console.WriteLine($"结论：{seconds}s 内崩溃 {fails} 次 · 页面标题 {title}");
            _probeFails = fails;
            // 先把控件拆掉再关窗：WebView2 的 Dispose 需要消息泵，Application.Run 返回后
            // 就没有泵了，直接 Dispose 会卡在那里，被外部当成进程没退出。
            try { f.Controls.Remove(view); view.Dispose(); } catch { }
            f.Close();
        };

        f.Shown += (_, _) => tick.Start();
        try { Application.Run(f); }
        catch (Exception ex) { Console.WriteLine("运行期异常：" + ex.GetType().Name + " " + ex.Message); }
        // 实验工具：不纠缠后台残留线程，拿到结论就退，免得守着一个不结束的进程干等。
        Environment.Exit(_probeFails == 0 ? 0 : 2);
    }

    static string FakeExe { get; set; } = "";

    /// <summary>
    /// 复刻主程序的启动路径：先用带沙箱的参数建一个环境（本机渲染进程起不来）→ 换控件换目录重建兼容模式。
    /// 主程序每次启动都会白建一个坏环境，怀疑那 8 条 Utility 崩溃就来自被丢弃的旧环境。
    /// </summary>
    static void WvProbeTwice(string compatArgs, int seconds)
    {
        var baseDir = Path.Combine(Path.GetTempPath(), "wvtwice-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(baseDir);
        Console.WriteLine($"第一次目录：{baseDir}");
        Console.WriteLine($"第二次目录：{baseDir}-compat");
        Console.WriteLine($"兼容参数：{compatArgs}");

        var f = new Form { Width = 900, Height = 600, Text = "wvtwice" };
        var view = new Microsoft.Web.WebView2.WinForms.WebView2 { Dock = DockStyle.Fill };
        f.Controls.Add(view);

        var fails = 0;
        var sw = new Stopwatch();
        Microsoft.Web.WebView2.WinForms.WebView2? live = null;

        f.Shown += async (_, _) =>
        {
            try
            {
                // ---- 第一次：带沙箱（本机渲染进程会以 0x5 退出）----
                var env1 = await Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateAsync(
                    userDataFolder: baseDir,
                    options: new Microsoft.Web.WebView2.Core.CoreWebView2EnvironmentOptions
                    {
                        AdditionalBrowserArguments = "--disable-features=CalculateNativeWinOcclusion",
                    });
                await view.EnsureCoreWebView2Async(env1);
                var pid1 = "(本 SDK 无 BrowserProcessId)";
                var ok = false;
                try
                {
                    var t = view.CoreWebView2.ExecuteScriptAsync("1");
                    ok = await Task.WhenAny(t, Task.Delay(3000)) == t;
                }
                catch { }
                Console.WriteLine($"第一次环境：渲染可用={ok} · browserPid={pid1}（复刻主程序的坏环境）");

                // ---- 复刻 RestartViewAsync：换控件、Dispose 旧控件、换目录 ----
                f.Controls.Remove(view);
                try { view.Dispose(); } catch { }
                live = new Microsoft.Web.WebView2.WinForms.WebView2 { Dock = DockStyle.Fill };
                f.Controls.Add(live);

                var env2 = await Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateAsync(
                    userDataFolder: baseDir + "-compat",
                    options: new Microsoft.Web.WebView2.Core.CoreWebView2EnvironmentOptions
                    {
                        AdditionalBrowserArguments = compatArgs,
                    });
                await live.EnsureCoreWebView2Async(env2);
                live.CoreWebView2.ProcessFailed += (_, e) =>
                {
                    fails++;
                    Console.WriteLine($"  [!] {sw.Elapsed.TotalSeconds,5:0.0}s {e.ProcessFailedKind} · {e.Reason} · 0x{e.ExitCode:X8}");
                };
                await live.CoreWebView2.CallDevToolsProtocolMethodAsync("Network.enable", "{}");
                live.CoreWebView2.Navigate("https://www.baidu.com/");
                sw.Restart();
                Console.WriteLine("  · 第二次环境已就绪，开始计时");
            }
            catch (Exception ex)
            {
                Console.WriteLine("初始化失败：" + ex.GetType().Name + " " + ex.Message);
                f.Close();
            }
        };

        var tick = new System.Windows.Forms.Timer { Interval = 5_000 };
        tick.Tick += (_, _) =>
        {
            if (!sw.IsRunning) return;
            Console.WriteLine($"  · {sw.Elapsed.TotalSeconds,3:0}s 崩溃累计 {fails}");
            if (sw.Elapsed.TotalSeconds < seconds) return;
            tick.Stop();
            Console.WriteLine($"结论：{seconds}s 内崩溃 {fails} 次 · 页面标题 {(live?.CoreWebView2?.DocumentTitle ?? "?")}");
            _probeFails = fails;
            try { if (live is not null) { f.Controls.Remove(live); live.Dispose(); } } catch { }
            f.Close();
        };
        f.Shown += (_, _) => tick.Start();

        try { Application.Run(f); }
        catch (Exception ex) { Console.WriteLine("运行期异常：" + ex.GetType().Name + " " + ex.Message); }
        Environment.Exit(_probeFails == 0 ? 0 : 2);
    }


    [STAThread]
    private static int Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        // 自动化环境里 WebView2 子进程起不来：浏览器页不自动初始化，失败也不弹窗，
        // 否则无人值守的测试会被一个模态框卡住。真实运行不受影响。
        M3U8DL.Browser.BrowserPage.AutoInitDefault = false;
        // 真站探针：给一个地址，按生产链路跑一遍并把中间值摊开（排障用，不影响任何回归）
        if (Environment.GetCommandLineArgs().Any(a => a.StartsWith("--probe=", StringComparison.OrdinalIgnoreCase)))
            return SiteProbe.Run();
        // 端到端全量测试（默认入口，见 E2E.cs）：真浏览器开站点 → 爬取 → 推送 → 下载 → 结果校验
        if (Environment.GetCommandLineArgs().Contains("--e2e"))
            return E2E.Run();
        if (Environment.GetCommandLineArgs().Contains("--shot"))
        {
            ShotMode();
            return 0;
        }
        // 像素级探针：把地址栏胶囊单独搭一遍并渲染成字符画（排查圆角重影）
        if (Environment.GetCommandLineArgs().Contains("--roundprobe"))
        {
            RoundProbe.Run(null);
            return 0;
        }
        // 参数实验：用指定启动参数拉起一个真实 WebView2，统计子进程崩溃次数。
        // 本机兼容模式下会出现「启动 60 秒后 utility 连崩 8 次」，改参数是否有效只能靠它对照。
        var probeArgs = Environment.GetCommandLineArgs()
            .FirstOrDefault(a => a.StartsWith("--wvprobe=", StringComparison.OrdinalIgnoreCase));
        if (probeArgs is not null)
        {
            var sec = Environment.GetCommandLineArgs()
                .FirstOrDefault(a => a.StartsWith("--wvsec=", StringComparison.OrdinalIgnoreCase));
            var seconds = sec is null ? 80 : int.TryParse(sec["--wvsec=".Length..], out var s) ? s : 80;
            var args = probeArgs["--wvprobe=".Length..].Trim('"');
            if (Environment.GetCommandLineArgs().Contains("--wvtwice")) WvProbeTwice(args, seconds);
            else WvProbe(args, seconds);
            return _probeFails == 0 ? 0 : 2;
        }
        // 定点验证：只跑指定分组，不跑全量（dotnet run -- --only=browser）
        var only = Environment.GetCommandLineArgs()
            .FirstOrDefault(a => a.StartsWith("--only=", StringComparison.OrdinalIgnoreCase));
        if (only is not null)
        {
            var what = only["--only=".Length..].Trim();
            Console.WriteLine($"=== 定点验证：{what} ===");
            if (what.Equals("browser", StringComparison.OrdinalIgnoreCase)) { McpGuardTests(); SiteProfileTests(); BrowserSnifferTests(); AnalyzeScope.Run(); }
            else if (what.Equals("ui", StringComparison.OrdinalIgnoreCase)) { AddressBarTests(); PageSwitchTests(); AnalyzeToolbarTests(); }
            else if (what.Equals("layout", StringComparison.OrdinalIgnoreCase))
            {
                LayoutTests();
                BrowserSplitTests();   // 浏览器页分栏比例（默认 / 全屏 / 缩回）
            }
            else if (what.Equals("perf", StringComparison.OrdinalIgnoreCase)) _fail += SettingsPerf.Run();
            else if (what.Equals("grid", StringComparison.OrdinalIgnoreCase)) GridSafetyTests();
            else if (what.Equals("trace", StringComparison.OrdinalIgnoreCase)) RunTraceTests();
            else Console.WriteLine("  （未知分组，未执行任何用例）");
            Console.WriteLine($"\n==== 通过 {_pass} / 失败 {_fail} ====");
            return _fail == 0 ? 0 : 1;
        }

        // 默认入口 = 新的端到端全量测试（见 E2E.cs）：
        // 真浏览器开站点 → 爬取 → 推送 → 下载 → 结果校验。
        // 旧的单元全量仍在，用 --units 显式调用（它覆盖的是纯函数与装配关系，
        // 与端到端互补，但不再作为验收主流程）。
        if (!Environment.GetCommandLineArgs().Contains("--units"))
            return E2E.Run();

        StartDialogWatchdog();
        PrepareFakeOnPath();
        Console.WriteLine("=== 1) 文件名与成品识别 ===");
        NamingTests();
        OutputsTests();
        Console.WriteLine("=== 2) 引擎命令构造 ===");
        EngineTests();
        Console.WriteLine("=== 3) 界面布局 ===");
        LayoutTests();
        Console.WriteLine("=== 3.2) 队列鼠标操作与增删改 ===");
        QueueOpsTests();
        Console.WriteLine("=== 3.5) 可执行文件探测（RE / FFmpeg）===");
        PathDetectTests();
        Console.WriteLine("=== 4) 端到端（真跑队列）===");
        E2ETests();
        QaRegression.Run();
        RegressionAdditions.Run();
        BridgeTests.Run();
        Console.WriteLine("=== 12) 内置浏览器 CDP 嗅探 ===");
        McpGuardTests();
        SiteProfileTests();
        BrowserSnifferTests();
        AnalyzeScope.Run();
        RunTraceTests();
        Console.WriteLine($"\n==== 通过 {_pass} / 失败 {_fail} ====");
        return _fail == 0 ? 0 : 1;
    }

    /// <summary>表格渲染兜底：格式化失败不再弹 WinForms 默认对话框，只记一条日志。</summary>
    static void GridSafetyTests()
    {
        using var grid = new ProbeGrid();
        var got = new List<string>();
        M3U8DL.GridSafety.Attach(grid, got.Add, "队列");

        // 用户截图里的真实异常：单文件包体失效时按名字取不到 System.ObjectModel
        var missing = new FileNotFoundException(
            "Could not load file or assembly 'System.ObjectModel, Version=10.0.0.0'.",
            "System.ObjectModel, Version=10.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a");

        var first = new DataGridViewDataErrorEventArgs(missing, 2, 5, DataGridViewDataErrorContexts.Formatting);
        grid.Fire(first);
        Check("表格：格式化异常被吞掉（不再弹默认对话框）", !first.ThrowException);
        Check("表格：日志点明「缺程序集 + 请重启」",
              got.Count == 1 && got[0].Contains("System.ObjectModel") && got[0].Contains("重新启动"),
              string.Join(" | ", got));

        // 勾选一列、滚动一下会连续触发同一个原因：只留第一条，别把日志刷满
        grid.Fire(new DataGridViewDataErrorEventArgs(missing, 2, 6, DataGridViewDataErrorContexts.Formatting));
        Check("表格：同一原因只记一条", got.Count == 1, $"共 {got.Count} 条");

        grid.Fire(new DataGridViewDataErrorEventArgs(new InvalidCastException("boom"), 0, 1, DataGridViewDataErrorContexts.Formatting));
        Check("表格：不同原因照常记录", got.Count == 2, string.Join(" | ", got));
    }

    /// <summary>把 OnDataError 暴露出来，好在测试里直接触发一次格式化失败。</summary>
    sealed class ProbeGrid : DataGridView
    {
        // displayErrorDialogIfNoHandler 传 false：断言的是「处理完 ThrowException=false」，
        // 万一托管失效也不至于在无人值守的测试里卡出一个模态框。
        public void Fire(DataGridViewDataErrorEventArgs e) => OnDataError(false, e);
    }

    /// <summary>
    /// 地址栏几何：文字排版上边必须跟着控件高度连续走，且整行留在控件内。
    /// 锁住两个已修过的老 bug：① 单行框贴顶；② 用 (高 - 字体高)/2 居中行盒 → 字偏高 4px。
    /// </summary>
    static void AddressBarTests()
    {
        Console.WriteLine("=== 3.6) 地址栏：文字垂直居中 ===");
        using var f = new Form
        {
            FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual,
            Location = new Point(-6000, -6000), Size = new Size(640, 120), ShowInTaskbar = false,
        };
        var box = new M3U8DL.Browser.PlaceholderBox
        {
            Dock = DockStyle.Top, Height = 32, Multiline = true, WordWrap = false,
            BorderStyle = BorderStyle.None, Font = new Font("Microsoft YaHei UI", 10F),
            Placeholder = "输入网址，回车打开", TabStop = false,
        };
        f.Controls.Add(box);
        f.Show();
        Application.DoEvents();

        var h = box.ClientSize.Height;
        var top = M3U8DL.Browser.TextBoxLayout.TextTop(box.Font, h);
        var lineH = box.Font.Height;
        Check("占位文字走同一个排版矩形", box.Placeholder.Length > 0);
        Check($"上边留白 > 0（不是贴顶）：top={top}", top > 0);
        Check($"整行不出框：{top}+{lineH} <= {h}", top + lineH <= h);
        var taller = M3U8DL.Browser.TextBoxLayout.TextTop(box.Font, h + 10);
        Check($"控件高 +10 → 上边 +5（按中线走，不写死像素）：{top} → {taller}",
            Math.Abs(taller - top - 5) <= 1);
        // 提示与文字的水平起点一致，否则输入后首字会横向跳一下
        Check($"左右内缩一致：SidePad={box.SidePad}", box.SidePad is > 0 and <= 6);
        f.Close();
    }

    /// <summary>
    /// 顶部工具条（需求 2026-12-12）：脚本爬取 / 补漏收进「一键分析 ▾」抽屉，
    /// 工具条右侧只剩「收藏夹 + 一键分析」两格 —— 收藏夹因此紧贴地址框。
    /// <para>
    /// 锁住三件事：① 脚本 / 补漏不能再是工具条上的独立按钮（否则收藏夹又被顶远）；
    /// ② 收藏夹与地址胶囊之间不能有大缝；③ 抽屉条目顺序与「分析中补漏变灰」。
    /// </para>
    /// </summary>
    static void AnalyzeToolbarTests()
    {
        Console.WriteLine("=== 3.7) 顶部工具条：一键分析 ▾ 抽屉 ===");
        var appdata = Path.Combine(Path.GetTempPath(), "m3u8dl-tb-" + Guid.NewGuid().ToString("N")[..8]);
        var old = Environment.GetEnvironmentVariable("APPDATA");
        Directory.CreateDirectory(appdata);
        Environment.SetEnvironmentVariable("APPDATA", appdata);
        try
        {
            using var f = new MainForm();
            f.Show();
            f.ClientSize = new Size(1280, 800);
            Application.DoEvents();
            f.SelectPage(0);            // 懒创建浏览器页；AutoInitDefault=false 不会拉起 WebView2
            Application.DoEvents();

            var page = GetField(f, "browserPage");
            var fav = GetField(page, "_favToggle") as M3U8DL.Browser.PillButton;
            var analyze = GetField(page, "_analyze") as Control;
            var omni = GetField(page, "_omni") as Control;
            if (fav is null || analyze is null || omni is null)
            {
                Check("工具条：控件就绪", false);
                return;
            }

            Check("工具条：一键分析是复合按钮（主区 + ▾）",
                  analyze is M3U8DL.Browser.AnalyzeSplitButton, analyze.GetType().Name);
            // 需求 2026-12-13：收藏夹按钮改成一键分析那套胶囊外观 —— 同一基类、同高 34、
            // 同字体，且不分段（整块一个动作），只在右端画 ▾ 作提示。
            Check("工具条：收藏夹与一键分析同一套胶囊样式（同高 / 同字号 / 不分段）",
                  fav.Height == analyze.Height && fav.Font.Size == ((Control)analyze).Font.Size &&
                  fav.SplitWidth == 0 && fav.Caret,
                  $"h={fav.Height}/{analyze.Height} font={fav.Font.Size}/{((Control)analyze).Font.Size} " +
                  $"split={fav.SplitWidth} caret={fav.Caret}");

            // 需求 2026-12-13 第二轮：收藏夹改白底（浅色样式）+ 文字前一个文件夹图标；
            // 一键分析仍是主色实心 —— 一主一次，才分得清哪个是当前页的主动作。
            Check("工具条：收藏夹是白底浅色胶囊", fav.Light && !((M3U8DL.Browser.PillButton)analyze).Light,
                  $"fav.Light={fav.Light} analyze.Light={((M3U8DL.Browser.PillButton)analyze).Light}");
            Check("工具条：收藏夹文字前是文件夹图标（矢量，不用字体字形）",
                  fav.FolderIcon, fav.FolderIcon.ToString());
            Check("工具条：收藏夹的文案里不再夹 ▾ 字符（箭头是画出来的）",
                  fav.Text == "收藏夹", fav.Text);

            var right = fav.Parent;
            var texts = right is null ? [] : right.Controls.Cast<Control>().Select(c => c.Text).ToList();
            Check("工具条：右侧只剩收藏夹 + 一键分析两格", right?.Controls.Count == 2,
                  string.Join(" | ", texts));
            Check("工具条：补漏 / 脚本不再是独立按钮",
                  !texts.Any(t => t.Contains("补漏") || t.Contains("脚本")),
                  string.Join(" | ", texts));

            // 收藏夹紧贴地址框：两个控件分属不同容器，改比屏幕坐标。
            // 上限 6px：再大就说明工具条右侧又塞进了别的按钮，把收藏夹顶远了。
            var gap = fav.PointToScreen(Point.Empty).X
                      - omni.PointToScreen(new Point(omni.Width, 0)).X;
            Check("收藏夹紧贴地址框（缝隙 0~6px）", gap is >= 0 and <= 6, $"{gap}px");

            // ▾ 的朝向跟着抽屉走：文字固定、只翻箭头，宽度不跳。
            Call(page, "ToggleFavorites");
            Check("收藏夹 ▾：抽屉展开时箭头朝上", fav.CaretUp, fav.CaretUp.ToString());
            Call(page, "ToggleFavorites");
            Check("收藏夹 ▾：抽屉收起后箭头复位朝下", !fav.CaretUp, fav.CaretUp.ToString());

            // ---- 需求 2026-12-13 第二轮：图一 / 图二位置互换 ----
            // 底栏（整窗宽）显示浏览器自己的状态；分析日志条右端那一格改显示下载队列状态。
            Call(page, "OnStatus", "内置浏览器就绪 · 已打开主页 https://example.com/");
            Application.DoEvents();
            var lblBottom = (Label)GetField(f, "lblStatus");
            Check("互换：浏览器页底栏显示浏览器状态",
                  lblBottom.Text.Contains("已打开主页"), lblBottom.Text);
            var queueSlot = (string)GetProp(page, "QueueStatusForTest")!;
            Check("互换：日志条右端显示队列状态（就绪 · 共 0 个任务）",
                  queueSlot.Contains("共 0 个任务"), queueSlot);

            f.SelectPage(1);
            Application.DoEvents();
            Check("互换：切到下载页后底栏换回队列状态（不残留浏览器状态）",
                  lblBottom.Text.Contains("共 0 个任务") && !lblBottom.Text.Contains("已打开主页"),
                  lblBottom.Text);
            f.SelectPage(0);
            Application.DoEvents();

            // ---- 需求：结果底栏「已抓 N 条 · 已选 M 条」要垂直居中 ----
            // 原来 Margin.Top 写死 9px，48px 的底栏里文字重心偏上 5~6px。
            var cnt = (Label)GetField(page, "_count");
            var barHost = (Control)GetField(page, "_barPanel");
            var textMid = cnt.PointToScreen(Point.Empty).Y + cnt.Height / 2;
            var barMid = barHost.PointToScreen(Point.Empty).Y + barHost.Height / 2;
            Check("底栏计数文字垂直居中（偏差 ≤2px）", Math.Abs(textMid - barMid) <= 2,
                  $"文字中线 {textMid} vs 底栏中线 {barMid}");

            var items = ((System.Collections.IEnumerable)Call(page, "BuildAnalyzeItems")!)
                        .Cast<M3U8DL.Browser.AnalyzeDrawerItem>().ToList();
            Check("抽屉：三项且顺序为 一键分析 / 脚本爬取 / 补漏",
                  string.Join("/", items.Select(i => i.Title)) == "一键分析/脚本爬取/补漏",
                  string.Join("/", items.Select(i => i.Title)));
            Check("抽屉：三项都可点（空闲态）", items.All(i => i.Enabled),
                  string.Join("/", items.Select(i => $"{i.Title}:{i.Enabled}")));

            // 分析进行中：第一项变「停止分析」，补漏变灰（空 id 只会给第 1 集，标错集号）
            page.GetType().GetField("_analyzing", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(page, true);
            var busy = ((System.Collections.IEnumerable)Call(page, "BuildAnalyzeItems")!)
                       .Cast<M3U8DL.Browser.AnalyzeDrawerItem>().ToList();
            Check("抽屉：分析中第一项变「停止分析」", busy[0].Title == "停止分析", busy[0].Title);
            Check("抽屉：分析中补漏变灰且写明原因",
                  !busy[2].Enabled && busy[2].Hint.Contains("分析"),
                  $"{busy[2].Enabled} / {busy[2].Hint}");
            page.GetType().GetField("_analyzing", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(page, false);

            // 补漏忙碌中：脚本项与补漏项一起变灰，避免两个动作抢同一个 CDP 会话
            page.GetType().GetField("_topupBusy", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(page, true);
            var topup = ((System.Collections.IEnumerable)Call(page, "BuildAnalyzeItems")!)
                        .Cast<M3U8DL.Browser.AnalyzeDrawerItem>().ToList();
            Check("抽屉：补漏进行中脚本/补漏都变灰", !topup[1].Enabled && !topup[2].Enabled,
                  $"{topup[1].Enabled}/{topup[2].Enabled}");
            page.GetType().GetField("_topupBusy", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(page, false);
        }
        finally
        {
            Environment.SetEnvironmentVariable("APPDATA", old);
        }
    }

    /// <summary>双页 UI：首页 = 浏览器、第二页 = 下载队列，切页只切可见性，且不拉 WebView2。</summary>
    static void PageSwitchTests()
    {
        var appdata = Path.Combine(Path.GetTempPath(), "m3u8dl-ui-" + Guid.NewGuid().ToString("N"));
        var old = Environment.GetEnvironmentVariable("APPDATA");
        Directory.CreateDirectory(appdata);
        Environment.SetEnvironmentVariable("APPDATA", appdata);
        try
        {
            using var f = new MainForm();
            f.Show();
            // === 布局一致性：默认窗口 vs 全屏 ===
            // 回归：左栏宽度原先被 clamp 到 460 —— 1920 宽的全屏下只占 24%，而默认 1280 窗口是
            // 27.8%，全屏后左栏明显"瘦"一圈、右边内容区突然变宽，就是「两种布局不一致」的来源。
            {
                var lp = (Panel)GetField(f, "leftColPanel")!;
                var logRow = (Panel)GetField(f, "logHostPanel")!;
                static double Ratio(double a, double b) => b <= 0 ? 0 : a / b;
                void SizeTo(int w, int h) { f.ClientSize = new Size(w, h); Application.DoEvents(); }

                SizeTo(1280, 800);
                var leftDefault = lp.Width;
                SizeTo(1920, 1040);
                var leftFull = lp.Width;
                // 日志条：默认窗口按 23.4% 起算；再高的窗口不再涨高（纵向增量全给队列区）
                SizeTo(1400, 1050);
                var logBase = logRow.Height;
                var bodyBase = logRow.Parent?.ClientSize.Height ?? 0;
                SizeTo(1400, 1450);
                var logTall = logRow.Height;

                SizeTo(1280, 800);   // 复原：后面的用例都按默认尺寸断言

                Check("默认窗口左栏占 27.8%", Math.Abs(Ratio(leftDefault, 1280) - 0.278) < 0.005,
                      $"{leftDefault}px = {Ratio(leftDefault, 1280):0.000}");
                Check("全屏左栏维持同一比例（不再被 460 封顶）",
                      Math.Abs(Ratio(leftFull, 1920) - 0.278) < 0.005,
                      $"{leftFull}px = {Ratio(leftFull, 1920):0.000}");
                Check("两种尺寸下左栏占比一致（差 < 0.5%）",
                      Math.Abs(Ratio(leftDefault, 1280) - Ratio(leftFull, 1920)) < 0.005,
                      $"{Ratio(leftDefault, 1280):0.000} vs {Ratio(leftFull, 1920):0.000}");
                Check("日志通栏占内容区 ≈23.4%（±2%）",
                      Math.Abs(Ratio(logBase, bodyBase) - 0.234) < 0.02, $"{logBase}/{bodyBase}");
                Check("更高的窗口：日志条不再涨高（差 ≤ 1px）", Math.Abs(logTall - logBase) <= 1,
                      $"1450 高 {logTall}px vs 1050 高 {logBase}px");
                Check("改回默认尺寸后布局复原（幂等）", lp.Width == leftDefault,
                      $"{lp.Width} / 期望 {leftDefault}");
            }

            // === 需求 2026-12-13：左右两张卡片等高、上下边界对齐 ===
            // 剧集队列（左）/ 下载队列（右）现在都吃到整列高度（日志改成两栏下方通栏），
            // 一旦有人再往右栏里塞一行标题或工具栏，两张卡立刻又会一高一矮 —— 这里锁死。
            {
                Control? FindCard(string title)
                {
                    var stack = new Stack<Control>();
                    var root = (Control?)GetField(f, "downloadPage");
                    if (root is null) return null;
                    stack.Push(root);
                    while (stack.Count > 0)
                    {
                        var c = stack.Pop();
                        if (c is Label l && l.Text == title)
                            return l.Parent?.Parent?.Parent;   // 标题 → 卡片头 → CardPanel → ShadowHost
                        foreach (Control k in c.Controls) stack.Push(k);
                    }
                    return null;
                }

                var series = FindCard("剧集队列");
                var queue = FindCard("下载队列");
                if (series is null || queue is null)
                {
                    Check("队列卡片：两张卡片都在", false,
                          $"series={(series is null ? "缺" : "有")} queue={(queue is null ? "缺" : "有")}");
                }
                else
                {
                    var sTop = series.PointToScreen(Point.Empty).Y;
                    var qTop = queue.PointToScreen(Point.Empty).Y;
                    Check("两卡顶端对齐（同一水平线，差 ≤ 1px）", Math.Abs(sTop - qTop) <= 1, $"左 {sTop} / 右 {qTop}");
                    Check("两卡等高（剧集队列 = 下载队列，差 ≤ 1px）",
                          Math.Abs(series.Height - queue.Height) <= 1,
                          $"左 {series.Height}px / 右 {queue.Height}px");
                    Check("两卡底端对齐", Math.Abs((sTop + series.Height) - (qTop + queue.Height)) <= 1,
                          $"左底 {sTop + series.Height} / 右底 {qTop + queue.Height}");
                }

                // 「③」序号角标取消：两卡是并列的两块，不是一个三步流程里的第 3 步
                var texts = new List<string>();
                void Collect(Control c)
                {
                    if (c is Label or Button) texts.Add(c.Text ?? "");
                    foreach (Control k in c.Controls) Collect(k);
                }
                Collect((Control)GetField(f, "downloadPage")!);
                Check("下载队列标题前不再有「③」序号角标",
                      !texts.Any(t => t.Contains('③')), string.Join(" | ", texts.Where(t => t.Contains('③'))));
            }
            var download = (Control?)GetField(f, "downloadPage") as Panel;
            var browser = (Control?)GetField(f, "browserPage");
            Check("双页：自动化环境默认停在下载页（不拉 WebView2 子进程）",
                  download is { Visible: true } && browser is null,
                  $"download={download?.Visible}, browser={(browser is null ? "未创建" : "已创建")}");
            Check("双页：顶栏有「浏览器 / 下载队列」两个页签",
                  GetField(f, "tabBrowser") is Button && GetField(f, "tabDownload") is Button);

            f.SelectPage(0);
            browser = (Control?)GetField(f, "browserPage");
            // 2026-12-12 起切页不再用 Visible 开关：WebView2 一旦 Visible=false，Chromium 会把
            // 该页降频甚至暂停渲染，正在跑的一键分析会卡住。两个页面现在都常驻可见，
            // 谁在前靠 Z 序（GetChildIndex 越小越靠前）。
            static bool InFront(Control? front, Control? back) =>
                front is not null && back is not null && front.Parent is not null &&
                ReferenceEquals(front.Parent, back.Parent) &&
                front.Parent.Controls.GetChildIndex(front) < front.Parent.Controls.GetChildIndex(back);

            Check("双页：切到浏览器页时懒创建，两页都保持可见、浏览器页在前",
                  browser is { Visible: true } && download is { Visible: true } && InFront(browser, download),
                  $"browser={browser?.Visible}, download={download?.Visible}");

            f.SelectPage(1);
            Check("双页：切回下载页后两页仍可见、队列页在前",
                  browser is { Visible: true } && download is { Visible: true } && InFront(download, browser),
                  $"browser={browser?.Visible}, download={download?.Visible}");

            // 切到下载页不应销毁浏览器页：再切回去还是同一个对象（不重新初始化 WebView2）
            var same = ReferenceEquals(browser, GetField(f, "browserPage"));
            Check("双页：来回切换复用同一个浏览器页实例", same);

            // === 需求 3：浏览器页 ↔ 下载页 的提交闭环 ===
            // 旧行为：再点一次「提交下载」时，队列按流指纹把每一条都判重跳过，
            // 浏览器页却照样切到下载页、状态栏写「已提交 0 条」—— 用户以为提交失败。
            // 现在：已在队列的先剔出来，全都在就不切页；真入队的行取消勾选。
            using (var host = new Form { Size = new Size(1200, 820) })
            {
                var pushes = new List<M3U8DL.BridgePush>();
                var submits = new List<M3U8DL.Browser.BrowserSubmit>();
                var queued = new HashSet<string>(StringComparer.Ordinal) { "https://cdn.example/old/2/index.m3u8" };
                using var bpage = new M3U8DL.Browser.BrowserPage(
                    p => { pushes.Add(p); return (1, new List<string>()); },
                    r => submits.Add(r),
                    url => queued.Contains(url))
                { Dock = DockStyle.Fill };
                host.Controls.Add(bpage);
                host.Show();
                bpage.CreateControl();
                Application.DoEvents();

                // 设置项「日志栏默认收起」：构造时传 true，日志条一创建就只剩工具栏一行。
                // 面板自己不会在后续布局里被撑回去（FitHeight 对收起态直接跳过）。
                using (var collapsedPage = new M3U8DL.Browser.BrowserPage(
                           _ => (0, new List<string>()), null, _ => false, logCollapsed: true))
                {
                    var barPanel = (Control?)GetField(collapsedPage, "_logPanel");
                    Check("日志栏默认收起：构造时即为收起态（高度 = 工具栏一行）",
                          barPanel is { Height: 34 }, $"h={barPanel?.Height}");
                }

                // 两条流：old 已在队列里，new 是新的
                bpage.Session.Sniffer.Add("r1", "https://cdn.example/old/2/index.m3u8", [], "网络请求",
                                         name: "测试剧 第2集");
                bpage.Session.Sniffer.Add("r2", "https://cdn.example/new/3/index.m3u8", [], "网络请求",
                                         name: "测试剧 第3集");
                Application.DoEvents();
                Check("提交闭环：结果表收到 2 行", bpage.RowCountForTest == 2, bpage.RowCountForTest.ToString());

                bpage.CheckAllForTest(true);
                Check("提交闭环：全选后勾选 2 条", bpage.CheckedCountForTest == 2, bpage.CheckedCountForTest.ToString());

                var picked = bpage.PickedMedia();
                var r1 = bpage.SubmitPickedAsync(picked).GetAwaiter().GetResult();
                Check("提交闭环：已在队列的那条不再重复入队（只提交 1 条）",
                      pushes.Count == 1 && pushes[0].Total == 1, $"pushes={pushes.Count}");
                Check("提交闭环：入队 1 条、跳过 0 条、回调触发 1 次",
                      r1.Added == 1 && r1.Skipped == 0 && submits.Count == 1,
                      $"{r1.Added}/{r1.Skipped}/{submits.Count}");
                Check("提交闭环：状态栏同时报出「已提交」与「已在队列」",
                      bpage.StatusForTest.Contains("已提交 1 条") && bpage.StatusForTest.Contains("已在队列"),
                      bpage.StatusForTest);
                Check("提交闭环：入队的行取消勾选（避免重复点提交）",
                      bpage.CheckedCountForTest == 0, bpage.CheckedCountForTest.ToString());

                // 再点一次：把刚入队的那条也登记进「已在队列」，此时两条都应在队列里
                // → 不切页、不再入队、状态栏直说原因
                queued.Add("https://cdn.example/new/3/index.m3u8");
                bpage.CheckAllForTest(true);
                var r2 = bpage.SubmitPickedAsync(bpage.PickedMedia()).GetAwaiter().GetResult();
                Check("提交闭环：全部已在队列时不再入队、不触发切页",
                      r2.Added == 0 && pushes.Count == 1 && submits.Count == 1,
                      $"added={r2.Added}, pushes={pushes.Count}, submits={submits.Count}");
                Check("提交闭环：全部已在队列时状态栏直说「已经在下载队列里」",
                      bpage.StatusForTest.Contains("已经在下载队列里"), bpage.StatusForTest);
                Check("提交闭环：被判重复时不动用户已勾选的行（不替用户清空）",
                      bpage.CheckedCountForTest == 2, bpage.CheckedCountForTest.ToString());

                bpage.CheckAllForTest(false);
                Check("提交闭环：没有勾选时提交路径为空（不弹窗、不入队）",
                      bpage.PickedMedia().Count == 0 && bpage.RowCountForTest == 2);
            }

            // ---------------- 本轮 UI 需求 ----------------
            // 1) 顶栏红框 1 整块取消：图标 / 产品名 / 副标题一个都不许留
            static bool HasText(Control root, string keyword)
            {
                foreach (Control c in root.Controls)
                {
                    if (c.Text.Contains(keyword, StringComparison.Ordinal)) return true;
                    if (HasText(c, keyword)) return true;
                }
                return false;
            }
            var topBar = f.Controls.OfType<Panel>().FirstOrDefault(p => p.Dock == DockStyle.Top);
            var hasTitleBlock = topBar is not null && HasText(topBar, "M3U8 批量下载器");
            var hasSubtitle = topBar is not null && HasText(topBar, "粘贴链接，批量下载");
            Check("顶栏：产品名 / 副标题整块取消（红框1）", !hasTitleBlock && !hasSubtitle,
                  topBar is null ? "未找到顶栏" : $"title={hasTitleBlock}, subtitle={hasSubtitle}");

            // 2) 页签字号 10 → 12（+2 号）
            var tabB = (Button?)GetField(f, "tabBrowser");
            var tabD = (Button?)GetField(f, "tabDownload");
            Check("页签：字号 12（原 10，+2 号）",
                  tabB is not null && tabD is not null &&
                  Math.Abs(tabB.Font.Size - 12f) < 0.1f && Math.Abs(tabD.Font.Size - 12f) < 0.1f,
                  $"browser={tabB?.Font.Size}, download={tabD?.Font.Size}");

            // 3) 页签真的能点：上一版只画了样式、没接 Click
            f.SelectPage(0);
            tabD!.PerformClick();
            var downloadPage2 = (Control?)GetField(f, "downloadPage");
            var browserPage2 = (Control?)GetField(f, "browserPage");
            Check("页签：点「下载队列」从浏览器页切回去（此前点不动）",
                  downloadPage2 is { Visible: true } && browserPage2 is { Visible: true } &&
                  downloadPage2.Parent is not null && ReferenceEquals(downloadPage2.Parent, browserPage2?.Parent) &&
                  downloadPage2.Parent.Controls.GetChildIndex(downloadPage2) <
                  downloadPage2.Parent.Controls.GetChildIndex(browserPage2!),
                  $"download={downloadPage2?.Visible}, browser={browserPage2?.Visible}");

            // 3b) 两个页签在顶栏水平居中（需求 2026-12-13 第四轮：原来固定贴左 16px）
            var tabHost = (Panel?)GetField(f, "tabHost");
            if (tabHost is null || topBar is null)
            {
                Check("页签：水平居中（容器就绪）", false, "tabHost / topBar 未找到");
            }
            else
            {
                int Gap() => tabHost.Left + tabHost.Width / 2 - topBar.ClientSize.Width / 2;
                Check("页签：默认窗口下水平居中（中线差 ≤ 2px）", Math.Abs(Gap()) <= 2,
                      $"host={tabHost.Left}+{tabHost.Width / 2}, 顶栏中线={topBar.ClientSize.Width / 2}");

                f.ClientSize = new Size(1920, 1040);
                Application.DoEvents();
                Check("页签：窗口拉宽后仍保持居中（不靠左漂）", Math.Abs(Gap()) <= 2,
                      $"host={tabHost.Left}+{tabHost.Width / 2}, 顶栏中线={topBar.ClientSize.Width / 2}");

                f.ClientSize = new Size(1400, 1050);
                Application.DoEvents();
                Check("页签：缩回默认尺寸后居中复位", Math.Abs(Gap()) <= 2,
                      $"host={tabHost.Left}+{tabHost.Width / 2}, 顶栏中线={topBar.ClientSize.Width / 2}");
            }

            // 4) 收藏夹是抽屉（常驻面板 + 搜索过滤），不是被裁切的右键菜单
            f.SelectPage(0);
            var page = (Control?)GetField(f, "browserPage") as M3U8DL.Browser.BrowserPage;
            if (page is not null)
            {
                page.Drawer.OpenWith(
                [
                    new M3U8DL.Browser.Favorite { Title = "柚子短剧", Url = "https://youzidj.com/" },
                    new M3U8DL.Browser.Favorite { Title = "示例站点", Url = "https://example.com/a" },
                ]);
                // 单文件夹：不再画分组标题，2 条就是 2 行（行控件池化，控件数 = 可见行数）
                var total = page.Drawer.RowCountForTest;
                Check("收藏夹：抽屉式打开（条目复用行控件）",
                      page.Drawer.Visible && total == 2, $"visible={page.Drawer.Visible}, rows={total}");

                // 顶部「脚本网站」：站点档案 + 脚本库并成一份清单，一格一站、各带自己的图标。
                // 这两条防的是「清单读不到」与「图标文件漏打包」—— 两种都会静默退化成空区 / 一排字母块。
                var tiles = M3U8DL.Browser.SiteCatalog.All.Count;
                Check("收藏夹：顶部列出脚本网站（一格一站，覆盖所有已适配站）",
                      tiles >= 10 && page.Drawer.SiteTileCountForTest == tiles,
                      $"tiles={tiles}, shown={page.Drawer.SiteTileCountForTest}");
                Check("收藏夹：每站前面是各自的图标（不是字母块）",
                      page.Drawer.SiteIconCountForTest == tiles,
                      $"withIcon={page.Drawer.SiteIconCountForTest}, tiles={tiles}");

                // 右键：条目上要有「修改 / 删除」，空白处要有「添加」—— 标准收藏夹的三件套。
                // 之前只有 ★ 一条路能加，抽屉里右键连"添加"都没有，只能先去关掉抽屉再点 ★。
                var rowMenu = page.Drawer.RowMenuItemsForTest;
                var blankMenu = page.Drawer.BlankMenuItemsForTest;
                Check("收藏夹：条目右键有打开 / 修改 / 复制网址 / 添加 / 删除",
                      rowMenu.Contains("打开") && rowMenu.Contains("修改…") &&
                      rowMenu.Contains("复制网址") && rowMenu.Contains("添加…") &&
                      rowMenu.Contains("删除"),
                      string.Join("|", rowMenu));
                Check("收藏夹：空白处右键有「添加当前页…」与「添加…」",
                      blankMenu.Contains("添加当前页…") && blankMenu.Contains("添加…"),
                      string.Join("|", blankMenu));

                // 需求变更：抽屉里的搜索框（含防抖过滤）整个取消，条目直接全列出来
                static IEnumerable<Control> All(Control root)
                {
                    foreach (Control c in root.Controls)
                    {
                        yield return c;
                        foreach (var d in All(c)) yield return d;
                    }
                }
                var hasSearch = All(page.Drawer).Any(c => c is TextBox);
                Check("收藏夹：抽屉里已无搜索框", !hasSearch);
                Check("收藏夹：没有搜索框时条目全显示", page.Drawer.RowCountForTest == 2,
                      $"rows={page.Drawer.RowCountForTest}");

                // 需求（2026-12-13 补充）：抽屉打开时把「结果列表栏」整列盖住，一点表格都不该露。
                // 上一版是固定 384px 贴右边缘：结果列比它宽就漏出左边两列，比它窄又反过来压住网页。
                {
                    // 真实入口是 ToggleFavorites：先摆位置再显示。这里直接 OpenWith（要控制条目），
                    // 摆放得手动补一次，否则量到的是上一次布局留下的旧矩形。
                    Call(page, "LayoutDrawer");
                    Application.DoEvents();
                    var split = (SplitContainer)GetField(page, "_split");
                    var col = page.RectangleToClient(
                        split.Panel2.RectangleToScreen(split.Panel2.ClientRectangle));
                    var db = page.Drawer.Bounds;
                    Check("收藏夹：抽屉完全覆盖结果列表栏（左右上下都不露）",
                          db.Left <= col.Left && db.Right >= col.Right &&
                          db.Top <= col.Top && db.Bottom >= col.Bottom,
                          $"drawer={db} column={col}");

                    // 结果列被拖窄 / 拉宽后仍要盖满（比例是用户可拖的）
                    var widthBefore = page.Drawer.Width;
                    split.SplitterDistance = Math.Max(split.Panel1MinSize, split.SplitterDistance - 120);
                    Application.DoEvents();
                    var col2 = page.RectangleToClient(
                        split.Panel2.RectangleToScreen(split.Panel2.ClientRectangle));
                    var db2 = page.Drawer.Bounds;
                    Check("收藏夹：分隔条拖动后抽屉仍盖满结果列",
                          db2.Right >= col2.Right && db2.Left <= col2.Left && db2.Bottom >= col2.Bottom,
                          $"drawer={db2} column={col2}");
                    Check("收藏夹：结果列变宽时抽屉跟着变宽（不是固定 384）",
                          page.Drawer.Width != widthBefore || col2.Width == col.Width,
                          $"{widthBefore} → {page.Drawer.Width}, column {col.Width} → {col2.Width}");
                }

                page.Drawer.Close();
                Check("收藏夹：抽屉可收起", !page.Drawer.Visible);

                // 右键 ≠ 点开。Control 的 Click 对右键也会触发（只有 ButtonBase 那类按左右键分流），
                // 上一版「点一条收藏就打开网址」用的是 Click：右键一松手，菜单刚弹出，
                // 页面已经跳到该收藏的网址、抽屉被导航顺手收起，菜单悬在半空。
                using (var host = new Form { ClientSize = new Size(420, 560), ShowInTaskbar = false })
                {
                    var drawer = new M3U8DL.Browser.FavoritesDrawer { Dock = DockStyle.Fill, Visible = true };
                    host.Controls.Add(drawer);
                    host.Show();
                    Application.DoEvents();
                    drawer.OpenWith([new M3U8DL.Browser.Favorite { Title = "示例站点", Url = "https://example.com/a" }]);
                    Application.DoEvents();

                    var opened = 0;
                    var sites = 0;
                    var edited = 0;
                    var deleted = 0;
                    drawer.OpenRequested += _ => opened++;
                    drawer.SiteRequested += _ => sites++;
                    drawer.EditRequested += _ => edited++;
                    drawer.DeleteRequested += _ => deleted++;

                    var row = drawer.RowRootForTest(0);
                    var tile = drawer.SiteTileForTest(0);
                    if (row is null || tile is null)
                    {
                        Check("收藏夹：右键手势（控件就绪）", false,
                              $"row={row is not null}, tile={tile is not null}");
                    }
                    else
                    {
                        ClickControl(row, right: true);
                        Application.DoEvents();
                        Check("收藏夹：条目上右键只弹菜单，不打开该收藏",
                              opened == 0 && edited == 0 && deleted == 0,
                              $"open={opened} edit={edited} del={deleted}");
                        Check("收藏夹：条目右键后抽屉仍开着（不再被导航收起）", drawer.Visible);
                        Check("收藏夹：条目右键确实弹出了菜单", drawer.MenuOpenForTest);
                        drawer.CloseMenusForTest();

                        // 行尾 ✎ / × 也是 Label：右键它们同样不能触发「修改 / 删除」
                        var pencil = row.Controls.OfType<Label>().FirstOrDefault(c => c.Text == "\uE70F");
                        var cross = row.Controls.OfType<Label>().FirstOrDefault(c => c.Text == "\uE711");
                        if (pencil is not null) { ClickControl(pencil, right: true); Application.DoEvents(); drawer.CloseMenusForTest(); }
                        if (cross is not null) { ClickControl(cross, right: true); Application.DoEvents(); drawer.CloseMenusForTest(); }
                        Check("收藏夹：右键行尾 ✎ / × 不触发修改、删除",
                              edited == 0 && deleted == 0, $"edit={edited} del={deleted}");

                        ClickControl(tile, right: true);
                        Application.DoEvents();
                        drawer.CloseMenusForTest();
                        Check("收藏夹：站点格上右键不打开该站（抽屉也还开着）",
                              sites == 0 && drawer.Visible, $"site={sites}");

                        // 左键必须照旧：点一下就是打开
                        ClickControl(row, right: false);
                        Application.DoEvents();
                        Check("收藏夹：左键点条目仍然打开该收藏", opened == 1, $"open={opened}");
                        ClickControl(tile, right: false);
                        Application.DoEvents();
                        Check("收藏夹：左键点站点格仍然打开该站", sites == 1, $"site={sites}");
                    }
                }

                // 结果表「来源」列：内容实际是「站点适配器 · 主清单 · 含Cookie」，原来钉死 92px 会被裁。
                // 三条锁住：窄栏给名称列留位置、宽栏按内容给足、极窄栏不塌成 0。
                var narrow = M3U8DL.Browser.BrowserPage.SourceColumnWidth(300, 180);
                Check("结果表：窄侧栏（300px）来源列加宽但给名称列留够 ≥118px",
                      narrow == 138 && 300 - 30 - narrow >= 118, $"src={narrow}");
                Check("结果表：宽侧栏（800px）来源列按内容给足（不再被 92 锁死）",
                      M3U8DL.Browser.BrowserPage.SourceColumnWidth(800, 180) == 180,
                      M3U8DL.Browser.BrowserPage.SourceColumnWidth(800, 180).ToString());
                Check("结果表：极窄栏来源列仍保底 92px（不会算出负数/0 宽）",
                      M3U8DL.Browser.BrowserPage.SourceColumnWidth(200, 180) == 92,
                      M3U8DL.Browser.BrowserPage.SourceColumnWidth(200, 180).ToString());
            }

            // === 分析日志：有界裁剪（不再「每 200 条全量重建」）===
            // 回归：旧实现每写 200 条就 Clear + 把 2000 条重写一遍，整部剧分析下来
            // 要重建十几次、几万次 AppendText，正好卡在最忙的时候。
            {
                var log = new M3U8DL.Browser.AnalysisLog(4000);
                using var panel = new M3U8DL.Browser.AnalysisLogPanel(log) { Dock = DockStyle.Fill };
                f.Controls.Add(panel);
                panel.CreateControl();
                Application.DoEvents();

                // 默认筛选是「关键信息」：普通 Info 属于详细过程，只进日志表不进界面（需求 2）。
                log.Info("测试", "普通 Info 不该显示");
                panel.Append(log.Snapshot()[^1]);
                Application.DoEvents();
                Check("分析日志：默认「关键信息」筛选挡掉普通 Info",
                      panel.LineCountForTest == 0, panel.LineCountForTest.ToString());

                // 关键节点与警告/错误必须显示 —— 切回默认筛选验证 UserVisible 判据
                log.Key("测试", "关键一行");
                log.Warn("测试", "警告一行");
                panel.Append(log.Snapshot()[^2]);
                panel.Append(log.Snapshot()[^1]);
                Application.DoEvents();
                // Lines.Length 把末尾换行后的空段也算一行，所以非空时 = 实际行数 + 1
                Check("分析日志：关键标记与警告必定显示（普通 Info 仍被挡）",
                      panel.LineCountForTest - 1 == 2, panel.LineCountForTest.ToString());

                // 切到「全部日志」再灌，走真实的有界裁剪路径
                panel.SetFilterForTest(1);
                var total = M3U8DL.Browser.AnalysisLogPanel.MaxLinesForTest + 500;
                for (var i = 0; i < total; i++) log.Info("测试", $"第 {i} 条");
                // EntryAdded 在测试里没有界面订阅，直接逐条灌进面板走真实追加路径
                foreach (var e in log.Snapshot()) panel.Append(e);
                Application.DoEvents();

                var lines = panel.LineCountForTest;
                Check("分析日志：行数被裁剪到上限以内（不会无限增长）",
                      lines <= M3U8DL.Browser.AnalysisLogPanel.MaxLinesForTest + 2,
                      $"{lines} 行 / 上限 {M3U8DL.Browser.AnalysisLogPanel.MaxLinesForTest}");
                Check("分析日志：裁剪后仍保留最新一条",
                      panel.LineCountForTest > 100, lines.ToString());

                // 设置项「日志栏默认收起」走的就是 SetCollapsed：只能改日志条自身高度，
                // 不能把面板藏成 0 高（否则用户再也点不到「展开」按钮，日志就永久看不见了）。
                // 注意用「不挂进窗体」的实例：Dock=Fill 的面板设 Height 会被停靠布局立刻改回去，
                // 断言就永远看不到收起态（真实面板是 Dock=Bottom，高度由自己说了算）。
                using var bar = new M3U8DL.Browser.AnalysisLogPanel(log);
                Check("分析日志：默认是展开态", !bar.IsCollapsed && bar.Height > 34, $"h={bar.Height}");
                bar.SetCollapsed(true);
                Check("分析日志：SetCollapsed(true) 收成工具栏一行",
                      bar.IsCollapsed && bar.Height == 34, $"{bar.IsCollapsed} / h={bar.Height}");
                bar.SetCollapsed(false);
                Check("分析日志：SetCollapsed(false) 恢复展开（高度 > 工具栏）",
                      !bar.IsCollapsed && bar.Height > 34, $"{bar.IsCollapsed} / h={bar.Height}");
            }

            f.Close();
        }
        finally
        {
            Environment.SetEnvironmentVariable("APPDATA", old);
            try { Directory.Delete(appdata, true); } catch { }
        }
    }

    /// <summary>
    /// 本机 MCP 调试服务的来源校验。这些工具能执行页面表达式、能导航，等于「任意网页操控本机浏览器」，
    /// 所以三条边界必须守住：公网网页来源拒绝、伪造 Host（DNS rebinding）拒绝、超大请求体拒绝；
    /// 本地 MCP 客户端（不带 Origin）与回环页面照常可用。
    /// </summary>
    static void McpGuardTests()
    {
        const int port = 19024;
        M3U8DL.Browser.McpDebugServer.Start(port);
        if (!M3U8DL.Browser.McpDebugServer.IsRunning)
        {
            // 非管理员账户下 http.sys 可能不给绑定：这是环境限制，不该算代码回归
            Console.WriteLine("  （MCP 端口不可用，跳过来源校验用例）");
            return;
        }
        const string init = """{"jsonrpc":"2.0","id":1,"method":"initialize"}""";
        var url = $"http://127.0.0.1:{port}/mcp";
        try
        {
            Check("MCP：本地客户端（无 Origin）可用", McpPost(url, init, null, null) == 200);
            Check("MCP：公网网页来源被拒（403）",
                  McpPost(url, init, "https://evil.example", null) == 403);
            Check("MCP：回环页面来源放行", McpPost(url, init, $"http://127.0.0.1:{port}", null) == 200);
            Check("MCP：伪造 Host（DNS rebinding）被拒（403）",
                  McpPost(url, init, null, "evil.example") == 403);
            Check("MCP：超大请求体被拒（413）",
                  McpPost(url, new string('x', 1024 * 1024 + 64), null, null) == 413);

            var ok = McpPostBody(url, init, null, null);
            Check("MCP：正常请求仍返回 JSON-RPC 结果",
                  ok.Contains("protocolVersion", StringComparison.Ordinal), ok.Length.ToString());
        }
        finally { M3U8DL.Browser.McpDebugServer.Stop(); }
    }

    static int McpPost(string url, string body, string? origin, string? host) =>
        McpPostCore(url, body, origin, host, out _);

    static string McpPostBody(string url, string body, string? origin, string? host)
    {
        McpPostCore(url, body, origin, host, out var text);
        return text;
    }

    static int McpPostCore(string url, string body, string? origin, string? host, out string reply)
    {
        reply = "";
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            using var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            if (origin is not null) req.Headers.TryAddWithoutValidation("Origin", origin);
            if (host is not null) req.Headers.Host = host;
            using var res = http.Send(req);
            reply = res.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            return (int)res.StatusCode;
        }
        catch (Exception e)
        {
            reply = e.Message;
            return -1;
        }
    }

    /// <summary>
    /// 运行痕迹：区分「正常退出」和「被外部强杀」。
    /// <para>
    /// 这组用例直接动 <c>RunLog.Dir</c> 下的 run-state.json，必须先隔离 APPDATA
    /// （与 QaRegression 同一套做法），否则会覆盖用户真实的运行痕迹，
    /// 让下一次真实启动误报「上次未正常结束」。
    /// </para>
    /// </summary>
    static void RunTraceTests()
    {
        Console.WriteLine("=== 14) 运行痕迹（闪退归因） ===");
        var oldAppData = Environment.GetEnvironmentVariable("APPDATA");
        var work = Path.Combine(Path.GetTempPath(), "m3u8dl-trace-" + Guid.NewGuid().ToString("N")[..8]);
        Environment.SetEnvironmentVariable("APPDATA", work);
        try
        {
            var dir = RunLog.Dir;
            var stateFile = Path.Combine(dir, "run-state.json");

            // ① 首次运行没有痕迹，不该谎报「上次未正常结束」
            var first = RunTrace.Begin();
            Check("运行痕迹：首次启动不误报", first is null, first ?? "");
            Check("运行痕迹：启动即写下自己的 PID",
                  File.Exists(stateFile) && File.ReadAllText(stateFile).Contains(Environment.ProcessId.ToString()));

            // ② 正常退出：痕迹清掉，下一次启动依然安静
            RunTrace.End();
            Check("运行痕迹：正常退出后痕迹文件被删除", !File.Exists(stateFile));
            Check("运行痕迹：正常退出后下次启动仍不误报", RunTrace.Begin() is null);

            // ③ 模拟被强杀：残留一份「已经不存在的 PID」的痕迹
            Directory.CreateDirectory(dir);
            File.WriteAllText(stateFile,
                "{\"Pid\":999999,\"StartedAt\":\"" +
                DateTime.Now.AddMinutes(-5).ToString("yyyy-MM-dd HH:mm:ss") + "\",\"Version\":\"test\"}");
            var stale = RunTrace.Begin();
            Check("运行痕迹：残留痕迹识别为「未正常结束」", stale is not null && stale.Contains("未正常结束"), stale ?? "null");
            Check("运行痕迹：说明里点明「不是崩溃」", stale is not null && stale.Contains("不是程序崩溃"), stale ?? "null");
            Check("运行痕迹：说明里带上被杀的 PID 与存活时长",
                  stale is not null && stale.Contains("999999") && stale.Contains("存活约"), stale ?? "null");

            // ④ 反向：痕迹里的 PID 就是本进程（名含 M3U8DL）时属于「还活着」，不能误判成被杀
            File.WriteAllText(stateFile,
                "{\"Pid\":" + Environment.ProcessId + ",\"StartedAt\":\"" +
                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\",\"Version\":\"test\"}");
            var self = RunTrace.Begin();
            Check("运行痕迹：PID 仍存活时不误判为被杀", self is null, self ?? "");

            RunTrace.End();
            Check("运行痕迹：收尾后不留痕迹文件", !File.Exists(stateFile));
        }
        finally
        {
            Environment.SetEnvironmentVariable("APPDATA", oldAppData);
            try { if (Directory.Exists(work)) Directory.Delete(work, true); } catch { }
        }
    }

    /// <summary>内置浏览器：纯 CDP 嗅探的识别 / 判重 / JSON 响应体提取 / 三段式生成。</summary>
    /// <summary>
    /// 每站点爬取配置（<c>site-profiles.json</c>）与去广告脚本的覆盖度。
    /// <para>
    /// 这组断言盯的是「全量」和「不误伤」两件事，不是「配置文件读得进来」这种低价值检查：
    /// 少一个站点域名 → 那个站会静默退回默认并发，用户看到的是「这站特别慢」；
    /// 多一条 <c>[class*=ad]</c> → 荔枝的选集抽屉被藏，直接抓不到集。
    /// </para>
    /// </summary>
    static void SiteProfileTests()
    {
        Console.WriteLine("=== 13) 站点配置与去广告覆盖 ===");

        Check("配置文件已加载", SiteProfiles.Source.Length > 0, SiteProfiles.Source);
        // 站点数会随「新登记一站」增长（本轮补了妈妈短剧），这里守下限、不钉死数字：
        // 钉死会让「加一站配置」这种正当改动永远红一条，久而久之就没人看这个断言了。
        Check($"配置里的站点数 ≥ 14（实际 {SiteProfiles.All.Count}）", SiteProfiles.All.Count >= 14);

        // 收藏夹里的 14 个域名（含镜像写法）：每个都必须命中独立配置
        var hosts = new[]
        {
            "huangguoai.com", "lyfxoxpf.cc", "2048ai.vip", "57duanju.net", "yeguodj.com",
            "91crdj.com", "17rip.com", "aihuangdou.com", "youzidj.com", "xactandhit.aibyq.cc",
            "11.vraufytk.cc", "hgaihub.com", "xjdj01.com", "lzweifwfs.cc",
        };
        var missing = hosts.Where(h => SiteProfiles.For("https://" + h + "/") is null).ToList();
        Check("14 个收藏域名全部命中独立配置", missing.Count == 0, string.Join(",", missing));

        Check("镜像子域命中同一份配置（11.vraufytk.cc → chengguo）",
            SiteProfiles.For("https://11.vraufytk.cc/play/x/1")?.Id == "chengguo",
            SiteProfiles.For("https://11.vraufytk.cc/play/x/1")?.Id ?? "(null)");
        Check("未收录的域名不报错，调用方回退默认参数",
            SiteProfiles.For("https://unknown-site.example/") is null);
        Check($"默认参数为并发 {SiteProfiles.Default.Concurrency} / 超时 {SiteProfiles.Default.EpisodeTimeoutMs}ms（与改造前一致）",
            SiteProfiles.Default.Concurrency == 3 && SiteProfiles.Default.EpisodeTimeoutMs == 20000);

        // 整季预取白名单（需求：预取只给 57 与橙果）
        // 为什么只留这两站：它们的详情页 HTML 里直接带 hls 地址，盲拉一遍就能拿全；
        // 其余站的地址由播放接口/播放器下发，预取既拿不到又可能把邻集标成当前集。
        Check("整季预取：57 短剧开着（/dramas/）",
            SiteProfiles.For("https://57chigua.co/dramas/1728/")?.Prefetch == true,
            SiteProfiles.For("https://57chigua.co/dramas/1728/")?.Prefetch.ToString() ?? "(null)");
        Check("整季预取：橙果开着",
            SiteProfiles.For("https://11.vraufytk.cc/play/x/1")?.Prefetch == true,
            SiteProfiles.For("https://11.vraufytk.cc/play/x/1")?.Prefetch.ToString() ?? "(null)");
        Check("整季预取：黄桃没开（地址由播放接口下发，盲拉只会白烧预算）",
            SiteProfiles.For("https://aihuangdou.com/drama/34190/")?.Prefetch == false,
            SiteProfiles.For("https://aihuangdou.com/drama/34190/")?.Prefetch.ToString() ?? "(null)");
        Check("整季预取：默认档位是关闭（新登记的站点不会意外开预取）",
            SiteProfiles.Default.Prefetch == false);

        // 详情页直取（sourceHarvest）：真清单只写在「播放页源码」里的站，
        // 详情页 HTML 一条 m3u8 都没有，播放器还跑在第三方解析器 iframe 里（点播放本页不发流）。
        // 这类站只能在详情页用 HTTP 把播放页取回来挖地址 —— 需求「在详情页就可以获取链接」。
        Check("详情页直取：17RIP 开着（清单写在播放页的 var player_aaaa 里）",
            SiteProfiles.For("https://17rip.com/voddetail/70995.html")?.SourceHarvest == true,
            SiteProfiles.For("https://17rip.com/voddetail/70995.html")?.SourceHarvest.ToString() ?? "(null)");
        Check("详情页直取：黄桃没开（地址由播放接口下发，取播放页源码也挖不到）",
            SiteProfiles.For("https://aihuangdou.com/drama/34190/")?.SourceHarvest == false,
            SiteProfiles.For("https://aihuangdou.com/drama/34190/")?.SourceHarvest.ToString() ?? "(null)");
        Check("详情页直取：默认档位是关闭（新登记的站点不会意外多打一轮请求）",
            SiteProfiles.Default.SourceHarvest == false);

        // 分集模板：黄桃是 /video/{id}/{ep}/，第 1 集省略集号
        const string htPage = "https://aihuangdou.com/drama/34190/";
        var ht = SiteProfiles.For(htPage);
        var eps = ht is null ? new List<(int Ep, string Url)>()
                             : SiteProfiles.SynthesizeEpisodes(ht, htPage, 3);
        Check("黄桃：按模板补出 3 个分集页地址", eps.Count == 3, eps.Count.ToString());
        Check("黄桃：第 1 集地址省略集号 → /video/34190/",
            eps.Count > 0 && eps[0].Url == "https://aihuangdou.com/video/34190/",
            eps.Count > 0 ? eps[0].Url : "(空)");
        Check("黄桃：第 2 集地址带集号 → /video/34190/2/",
            eps.Count > 1 && eps[1].Url == "https://aihuangdou.com/video/34190/2/",
            eps.Count > 1 ? eps[1].Url : "(空)");

        // 苹果 CMS：/voddetail/70842.html → /vodplay/70842-1-{ep}.html
        const string ripPage = "https://17rip.com/voddetail/70842.html";
        var rip = SiteProfiles.For(ripPage);
        var reps = rip is null ? new List<(int Ep, string Url)>()
                               : SiteProfiles.SynthesizeEpisodes(rip, ripPage, 2);
        Check("17RIP：按模板补出播放页地址",
            reps.Count == 2 && reps[1].Url == "https://17rip.com/vodplay/70842-1-2.html",
            reps.Count > 1 ? reps[1].Url : "(空)");

        // 荔枝：/drama/1038/ep-1/ + 模板 /drama/{id}/ep-{ep}/
        const string lzPage = "https://lzweifwfs.cc/drama/1038/ep-1/";
        var lz = SiteProfiles.For(lzPage);
        var leps = lz is null ? new List<(int Ep, string Url)>()
                              : SiteProfiles.SynthesizeEpisodes(lz, lzPage, 3);
        Check("荔枝：补出的第 3 集地址正确",
            leps.Count == 3 && leps[2].Url == "https://lzweifwfs.cc/drama/1038/ep-3/",
            leps.Count > 2 ? leps[2].Url : "(空)");

        // 无模板的站不能凭空造地址（返回空 = 保持原行为，不引入错链接）
        var noTpl = SiteProfiles.All.FirstOrDefault(p => p.EpisodeRoute.Length == 0);
        Check("没有分集模板的站返回空列表（不猜地址）",
            noTpl is not null && SiteProfiles.SynthesizeEpisodes(noTpl, "https://x.example/a/1", 5).Count == 0,
            noTpl?.Id ?? "(无此类站点)");

        // 线路 / 中转入口：野果的「线路一/二/三」是 target=_blank 跳到 *.zqpjyyqv.cc，
        // 一刀切拦掉就是「点了正门没反应」—— 必须按配置放行并在当前页打开。
        Check("野果中转入口页命中配置（ygdj34.com → yeguo）",
            SiteProfiles.For("https://ygdj34.com/")?.Id == "yeguo",
            SiteProfiles.For("https://ygdj34.com/")?.Id ?? "(null)");
        Check("线路入口域名被判为可放行（552fda.zqpjyyqv.cc）",
            SiteProfiles.PopupAllowed("https://552fda.zqpjyyqv.cc"));
        Check("同域名其它线路子域也放行（11f9c7.zqpjyyqv.cc）",
            SiteProfiles.PopupAllowed("https://11f9c7.zqpjyyqv.cc/"));
        Check("未登记的站外广告域名仍然拦截",
            !SiteProfiles.PopupAllowed("https://ad-tracker.example.xyz/x"));
        Check("站内地址不靠 popupAllow 放行（由同站判定负责，避免规则重叠）",
            !SiteProfiles.PopupAllowed("https://yeguodj.com/drama/video/4732/"));
        Check("非法地址不抛异常、直接判不可放行",
            !SiteProfiles.PopupAllowed("not-a-url"));

        // 去广告脚本：必须覆盖全部收藏域名，且不能有宽泛规则
        var scriptPath = "";
        foreach (var dir in SiteScriptLibrary.UpwardPaths("userscripts"))
        {
            var p = Path.Combine(dir, "短剧站去广告.user.js");
            if (File.Exists(p)) { scriptPath = p; break; }
        }
        Check("找到去广告脚本", scriptPath.Length > 0, scriptPath);
        if (scriptPath.Length > 0)
        {
            var js = File.ReadAllText(scriptPath);
            var notCovered = hosts.Where(h => !js.Contains(h, StringComparison.OrdinalIgnoreCase)).ToList();
            Check("去广告脚本覆盖全部 14 个收藏域名", notCovered.Count == 0, string.Join(",", notCovered));
            // 只看「写成规则」的形式（带引号）：注释里会提到这些反例，不能把说明文字当成规则。
            Check("去广告脚本没有宽泛的 [class*=ad] 规则（会误伤选集）",
                !js.Contains("'[class*=\"ad\"]'", StringComparison.Ordinal) &&
                !js.Contains("'[class*=ad]'", StringComparison.Ordinal) &&
                !js.Contains("\"[class*='ad'", StringComparison.Ordinal));
            Check("去广告脚本显式保护选集抽屉 .ad-h5-recommend",
                js.Contains(".ad-h5-recommend", StringComparison.Ordinal));
            // 预卷容器不能进隐藏规则：2048 只有等预卷走完（点跳过 / 倒计时）才把
            // mediaHidden 置 false 渲染 __stage，容器被 display:none 就等于正片永不加载。
            // 素材、「广告」角标、「3s 后可跳过」都可以藏（用户看到的就是这几行字），
            // 容器改为 fade（opacity:0），布局/计时器照常跑。
            Check("去广告脚本只藏预卷素材、容器改为透明（2048 靠容器放行正片）",
                js.Contains("'.v32-preroll__image'", StringComparison.Ordinal) &&
                js.Contains("'.v32-preroll__skip'", StringComparison.Ordinal) &&
                js.Contains("fade: ['.v32-preroll']", StringComparison.Ordinal) &&
                !js.Contains("'.v32-preroll',", StringComparison.Ordinal));
            Check("去广告脚本不删除节点（无 el.remove / innerHTML 清空）",
                !js.Contains(".remove()", StringComparison.Ordinal) &&
                !js.Contains("innerHTML=''", StringComparison.Ordinal) &&
                !js.Contains("innerHTML = ''", StringComparison.Ordinal));
        }
    }

    static void BrowserSnifferTests()    {
        var s = new M3U8DL.Browser.MediaSniffer();
        var got = new List<M3U8DL.Browser.SniffedMedia>();
        s.Added += got.Add;
        s.SetPage("短剧名 第3集 - 某站", "https://site.example/play/42/ep-3/");

        s.Add("r1", "https://cdn.example/v/42/3/index.m3u8?token=aaa",
              ["Referer: https://site.example/"], "网络请求");
        Check("CDP 嗅探：识别 m3u8 并推断「剧名 第NN集」",
              got.Count == 1 && got[0].Name == "短剧名 第03集",
              string.Join("|", got.Select(x => x.Name)));

        s.Add("r2", "https://cdn.example/v/42/3/index.m3u8?token=bbb",
              ["Referer: https://site.example/"], "网络请求");
        Check("CDP 嗅探：签名变化按流指纹判重", got.Count == 1, got.Count.ToString());

        var line = got[0].TaskLine();
        Check("CDP 嗅探：生成 name#url#请求头 三段式",
              line.Contains("#https://cdn.example") && line.Contains("Referer:"), line);

        // 回归：集号曾被 m3u8 地址里的视频 ID 顶掉（实际抓到「第655集」「第579集」这种错名）。
        // 页面地址的 /episode-N/ 必须优先于媒体文件名里的裸数字。
        var ep = new M3U8DL.Browser.MediaSniffer();
        ep.SetPage("我的美艳岳母 第1季第3集AI短剧免费在线观看｜某站",
                   "https://youzidj.com/dramas/my-hot-mother-in-law/season-1/episode-3/");
        var idName = ep.DeriveName("https://cdn.example/v/655/playlist.m3u8?token=abc");
        Check("集号推断：页面 /episode-3/ 优先于媒体文件名 655",
              idName.Contains("第03集") && !idName.Contains("655"), idName);

        var ep2 = new M3U8DL.Browser.MediaSniffer();
        ep2.SetPage("某剧 第2季第7集 - 某站", "https://site.example/watch?id=9");
        var titleName = ep2.DeriveName("https://cdn.example/xxx/master.m3u8");
        Check("集号推断：从标题取「第7集」，不把「第2季」当集号",
              titleName.Contains("第07集"), titleName);

        var ep3 = new M3U8DL.Browser.MediaSniffer();
        ep3.SetPage("某剧", "https://site.example/watch");
        var noEp = ep3.DeriveName("https://cdn.example/v/655/playlist.m3u8");
        Check("集号推断：无集号线索时不硬猜（避免 655 这类视频 ID）",
              !noEp.Contains("655集") && !noEp.Contains("第655"), noEp);

        // ---- 通用性：不只是「第N集」 ----
        // 动漫站写「第3话」、部分站只给 ?ep=5、海外源用 E07 —— 这三种以前全都推不出集号，
        // 整部剧于是都叫同一个名字，按名字去重时会被当成重复丢掉。
        var hua = new M3U8DL.Browser.MediaSniffer();
        hua.SetPage("某番 第3话 - 动漫站", "https://anime.example/play/9");
        var huaName = hua.DeriveName("https://cdn.example/x/master.m3u8");
        Check("集号推断：认「第3话」", huaName.Contains("第03集"), huaName);

        var qi = new M3U8DL.Browser.MediaSniffer();
        qi.SetPage("某剧", "https://site.example/watch");
        var qiName = qi.DeriveName("https://cdn.example/v/master.m3u8?ep=5");
        Check("集号推断：认 ?ep=5", qiName.Contains("第05集"), qiName);

        var e7 = new M3U8DL.Browser.MediaSniffer();
        e7.SetPage("某剧", "https://site.example/watch");
        var e7Name = e7.DeriveName("https://cdn.example/v/E07/index.m3u8");
        Check("集号推断：认英文 E07", e7Name.Contains("第07集"), e7Name);

        // 回归（黄果实测）：详情页 /video/10586/ 自身没有集号，兜底逻辑会去媒体地址里找英文集号，
        // auth_key 签名串里的 ...a9e8d9f... 被当成第 8 集 —— 7 集的剧只出「第08集」，
        // 详情页给的真正第 1 集反被算作缺失。英文集号只认路径，且必须落在路径分隔符/季号之后。
        var sign = new M3U8DL.Browser.MediaSniffer();
        sign.SetPage("任意门 - 短剧视频在线观看 | 黄果短剧", "https://huangguoai.com/video/10586/");
        var signUrl = "https://yd-lphu-hls.tjyyjk.cn/videos5/9277bda8a9c5fff8d07f4af766db4ab0/" +
                      "9277bda8a9c5fff8d07f4af766db4ab0.m3u8?auth_key=1796926584-150.0.web." +
                      "9c0059361a9e8d9f-0-f6c7d9aefac0f43e93cbba5e452c1656&v=3&time=0&via=dx150";
        var signName = sign.DeriveName(signUrl);
        Check("集号推断：签名串里的 e8 / e93 不算集号",
              !signName.Contains("第08集") && !signName.Contains("第93集"), signName);
        Check("集号推断：签名串推不出集号时按 0 处理",
              M3U8DL.Browser.MediaSniffer.EpisodeOfUrl(signUrl) == 0,
              M3U8DL.Browser.MediaSniffer.EpisodeOfUrl(signUrl).ToString());
        // 收紧边界后，真正的英文集号形态必须还能认
        Check("集号推断：/vod/x-e03.html 仍认作第 3 集",
              M3U8DL.Browser.MediaSniffer.EpisodeOfUrl("https://site.example/vod/x-e03.html") == 3,
              M3U8DL.Browser.MediaSniffer.EpisodeOfUrl("https://site.example/vod/x-e03.html").ToString());
        Check("集号推断：S01E05 仍认作第 5 集",
              M3U8DL.Browser.MediaSniffer.EpisodeOfUrl("https://site.example/show/S01E05/index.m3u8") == 5,
              M3U8DL.Browser.MediaSniffer.EpisodeOfUrl("https://site.example/show/S01E05/index.m3u8").ToString());

        // 剧名缓存必须跟着页面标题失效：同一个 sniffer 换页后不能还叫上一部的名字
        var cache = new M3U8DL.Browser.MediaSniffer();
        cache.SetPage("甲剧 第1集", "https://a.example/e/1");
        var n1 = cache.DeriveName("https://cdn.example/a/master.m3u8");
        cache.SetPage("乙剧 第2集", "https://a.example/e/2");
        var n2 = cache.DeriveName("https://cdn.example/b/master.m3u8");
        Check("剧名缓存：换页后立即失效",
              n1.StartsWith("甲剧", StringComparison.Ordinal) &&
              n2.StartsWith("乙剧", StringComparison.Ordinal), n1 + " / " + n2);

        // 通用文本扫描（ScanText）已按需求取消：结果表只认 CDP 真实请求与站点接口给出的地址。
        Check("嗅探器：不再提供 ScanText（通用文本扫描已取消）",
              typeof(M3U8DL.Browser.MediaSniffer).GetMethod("ScanText") is null);

        // 补漏链路的两块地基：页面地址能认出集号 + 能把「这一轮新抓到的流」统一命名成第 N 集
        Check("补漏：/ep/3 这类路径能认出集号 3",
              M3U8DL.Browser.BrowserSession.PageEpisodeOf("http://127.0.0.1:8080/ep/3") == 3,
              M3U8DL.Browser.BrowserSession.PageEpisodeOf("http://127.0.0.1:8080/ep/3").ToString());
        Check("补漏：可省略集号的首集地址不会误报成其他集",
              M3U8DL.Browser.BrowserSession.PageEpisodeOf("https://x.example/drama/1/") != 9);
        {
            var lab = new M3U8DL.Browser.MediaSniffer();
            // 补漏的顺序是「先 AssignUnnumbered 认集号，再 LabelEpisode 统一命名」，
            // 所以这里模拟两个已经带上集号 5 的流（同一集的第 2 条算线路 2）。
            var m1 = lab.Add("r1", "https://cdn.example/v/5/index.m3u8", [], "网络请求", episode: 5);
            var m2 = lab.Add("r2", "https://cdn.example/v/5/line2/index.m3u8", [], "网络请求", episode: 5);
            var renamed = lab.LabelEpisode(5, "某剧");
            var names = lab.Snapshot().Select(x => x.Name).ToList();
            Check("补漏：新抓到的流被统一命名「剧名 第NN集」（多线路带后缀）",
                  m1 is not null && m2 is not null && renamed == 2 &&
                  names.Contains("某剧 第05集") && names.Contains("某剧 第05集 线路2"),
                  string.Join(" | ", names));
            Check("补漏：命名同时写入集号（完整性校验只看这个字段）",
                  lab.Snapshot().All(x => x.EpisodeNo == 5 && x.EpisodeTo == 5),
                  string.Join(",", lab.Snapshot().Select(x => x.EpisodeNo)));
        }

        // 回归：SplitContainer 曾在构造阶段就设 SplitterDistance=760，
        // 此时控件还没布局、Width 仅约 100px，直接抛 InvalidOperationException。
        // （原来用 BrowserForm 包装窗口验这条；那个窗口已无入口，改为直接构造页面本身）
        try
        {
            using var page = new M3U8DL.Browser.BrowserPage(_ => (0, new List<string>()));
            Check("内置浏览器页：构造不抛 SplitterDistance 异常", page is not null);
        }
        catch (Exception ex)
        {
            Check("内置浏览器页：构造不抛 SplitterDistance 异常", false, ex.Message);
        }

        // 分析日志：有界队列、实时事件、级别筛选、单行化与导出
        var log = new M3U8DL.Browser.AnalysisLog(5);
        var entries = new List<M3U8DL.Browser.AnalysisLogEntry>();
        log.EntryAdded += entries.Add;
        for (var i = 1; i <= 7; i++) log.Info("测试", $"日志{i}");
        var snap = log.Snapshot();
        Check("分析日志：有界队列只留最新 5 条、事件全量通知",
              log.Count == 5 && entries.Count == 7 &&
              snap[0].Message == "日志3" && snap[snap.Count - 1].Message == "日志7",
              $"count={log.Count}, events={entries.Count}");

        log.Add(M3U8DL.Browser.LogLevel.Warn, "诊断", "第一行\r\n第二行\t尾");
        var one = log.Snapshot(M3U8DL.Browser.LogLevel.Warn);
        Check("分析日志：多行消息压成单行并带中文级别标签",
              one.Count == 1 && one[0].Line.Contains("第一行 第二行 尾") && one[0].Line.Contains("[警告]"),
              one.Count > 0 ? one[0].Line : "空");
        Check("分析日志：按级别筛选后不含低级别日志",
              !log.Text(M3U8DL.Browser.LogLevel.Warn).Contains("日志7"));

        var logPath = Path.Combine(Path.GetTempPath(), $"m3u8dl-log-test-{Guid.NewGuid():N}.log");
        try
        {
            log.Export(logPath);
            var exported = File.ReadAllText(logPath);
            Check("分析日志：导出文件含标题与全部日志",
                  exported.Contains("内置浏览器 · 一键分析日志") &&
                  exported.Contains("导出时间") && exported.Contains("日志7"));
        }
        finally { try { File.Delete(logPath); } catch { } }
        log.Clear();
        Check("分析日志：清空后计数归零", log.Count == 0);

        // 回归：浏览器侧指纹必须保留 playid，否则同一路径不同集会被全部判重（只抓到第一集）
        var bs = new M3U8DL.Browser.MediaSniffer();
        var bgot = new List<M3U8DL.Browser.SniffedMedia>();
        bs.Added += bgot.Add;
        bs.SetPage("短剧", "https://site.example/play/42");
        bs.Add("a", "https://cdn.example/42/index.m3u8?playid=1&token=aaa", [], "网络请求");
        bs.Add("b", "https://cdn.example/42/index.m3u8?playid=2&token=bbb", [], "网络请求");
        bs.Add("c", "https://cdn.example/42/index.m3u8?playid=1&token=ccc", [], "网络请求");
        Check("逐集判重：playid 不同的两集都保留，仅签名变化才去重",
              bgot.Count == 2, string.Join("|", bgot.Select(x => x.Url)));
        Check("无扩展名接口：按响应头识别播放列表",
              M3U8DL.Browser.MediaSniffer.LooksLikeMedia(
                  "https://api.example/play?id=88", "application/vnd.apple.mpegurl"));

        // 页面指纹：MCP probe_page 会把它回给调用方，用来判断「这一页是否换过」
        var s1 = new M3U8DL.Browser.PageStamp("https://s/ep1", "剧 第1集", "https://cdn/1.m3u8");
        var s2 = new M3U8DL.Browser.PageStamp("https://s/ep2", "剧 第2集", "https://cdn/2.m3u8");
        Check("页面指纹：同页为真、换集为假", s1.SameAs(s1) && !s1.SameAs(s2));

        // MCP 调试服务：JSON-RPC 协议、工具清单与参数校验
        using (var r = JsonDocument.Parse(M3U8DL.Browser.McpDebugServer.HandleRpc(
                   "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{}}")))
        {
            var result = r.RootElement.GetProperty("result");
            Check("MCP：initialize 返回协议版本与服务信息",
                  result.GetProperty("protocolVersion").GetString() == "2025-06-18" &&
                  result.GetProperty("serverInfo").GetProperty("name").GetString() == "m3u8dl-browser-debug");
        }
        using (var r = JsonDocument.Parse(M3U8DL.Browser.McpDebugServer.HandleRpc(
                   "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/list\",\"params\":{}}")))
        {
            var tools = r.RootElement.GetProperty("result").GetProperty("tools");
            var names = tools.EnumerateArray().Select(x => x.GetProperty("name").GetString()).ToArray();
            Check("MCP：工具清单含状态/媒体/日志/导航/分析/停止",
                  names.Contains("get_analysis_status") && names.Contains("list_media") &&
                  names.Contains("get_log") && names.Contains("navigate") &&
                  names.Contains("analyze") && names.Contains("stop_analysis") &&
                  names.Contains("open_browser") && names.Contains("probe_page") && names.Contains("eval_dom") &&
                  names.Contains("get_media_detail") && names.Contains("site_topup") &&
                  !names.Contains("list_requests"),
                  string.Join(",", names));
        }
        Check("MCP：客户端通知无需应答", M3U8DL.Browser.McpDebugServer.HandleRpc(
              "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}") == "");
        using (var r = JsonDocument.Parse(M3U8DL.Browser.McpDebugServer.HandleRpc(
                   "{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/call\",\"params\":{\"name\":\"navigate\",\"arguments\":{\"url\":\"javascript:alert(1)\"}}}")))
        {
            var c = r.RootElement.GetProperty("result");
            Check("MCP：导航工具拒绝非 http/https 地址",
                  c.GetProperty("isError").ValueKind == JsonValueKind.True &&
                  c.GetProperty("content")[0].GetProperty("text").GetString()!.Contains("只接受"),
                  c.GetProperty("content")[0].GetProperty("text").GetString());
        }
        using (var r = JsonDocument.Parse(M3U8DL.Browser.McpDebugServer.HandleRpc(
                   "{\"jsonrpc\":\"2.0\",\"id\":4,\"method\":\"no/such/method\"}")))
            Check("MCP：未知方法返回标准错误码 -32601",
                  r.RootElement.GetProperty("error").GetProperty("code").GetInt32() == -32601);
        using (var r = JsonDocument.Parse(M3U8DL.Browser.McpDebugServer.HandleRpc(
                   "{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"tools/call\",\"params\":{\"name\":\"scan_text\",\"arguments\":{\"text\":\"x\"}}}")))
        {
            // 通用文本扫描已按需求取消：MCP 工具也必须一起消失，否则远程调用还能把杂地址灌进结果表
            var c = r.RootElement.GetProperty("result");
            Check("MCP：scan_text 已取消（调用报错）",
                  c.GetProperty("isError").ValueKind == JsonValueKind.True,
                  c.GetProperty("content")[0].GetProperty("text").GetString());
        }
        using (var r = JsonDocument.Parse(M3U8DL.Browser.McpDebugServer.HandleRpc(
                   "{\"jsonrpc\":\"2.0\",\"id\":6,\"method\":\"tools/call\",\"params\":{\"name\":\"eval_dom\",\"arguments\":{\"expression\":\"fetch('https://x')\"}}}")))
        {
            var c = r.RootElement.GetProperty("result");
            Check("MCP：eval_dom 拒绝网络请求类表达式",
                  c.GetProperty("isError").ValueKind == JsonValueKind.True &&
                  c.GetProperty("content")[0].GetProperty("text").GetString()!.Contains("只读"),
                  c.GetProperty("content")[0].GetProperty("text").GetString());
        }

        // 回归（403）：requestWillBeSent 常常不带 Cookie，Cookie 要等 extraInfo 才到。
        // 旧实现把补头后的候选「换成新对象」，界面行还指着旧对象，于是「接管下载」
        // 拿到的是没有 Cookie 的三段式，下载端每一集都 403。补头必须原地生效。
        var cs = new M3U8DL.Browser.MediaSniffer();
        var cgot = new List<M3U8DL.Browser.SniffedMedia>();
        var cupdated = new List<M3U8DL.Browser.SniffedMedia>();
        cs.Added += cgot.Add;
        cs.Updated += cupdated.Add;
        cs.SetPage("剧 第1集", "https://youzidj.com/dramas/x/season-1/episode-1/");
        var first = cs.Add("p1", "https://youzidj.com/media/a/b/master.m3u8",
                           ["User-Agent: UA-1", "Referer: https://youzidj.com/page"], "网络请求");
        Check("补头：首次命中没有 Cookie", first is not null && !first.HasCookie);
        cs.Add("p1", "https://youzidj.com/media/a/b/master.m3u8",
               ["User-Agent: UA-1", "Referer: https://youzidj.com/page", "Cookie: eden_account=v1"],
               "网络请求");
        Check("补头：extraInfo 到了以后原地补上 Cookie（行对象不换）",
              cgot.Count == 1 && ReferenceEquals(cgot[0], first) && first!.HasCookie &&
              first.TaskLine().Contains("Cookie: eden_account=v1"),
              first!.TaskLine());
        Check("补头：补全时发出 Updated 事件供界面刷新",
              cupdated.Count == 1 && ReferenceEquals(cupdated[0], first));

        first.MergeCookie("eden_account=v2; eden_play=p9");
        var merged = first.TaskLine();
        Check("补头：Cookie 罐里的新值覆盖同名、且并入新 cookie",
              merged.Contains("eden_account=v2") && merged.Contains("eden_play=p9") &&
              !merged.Contains("eden_account=v1"), merged);

        // ---- 三段式：站点接口 / 脚本给出的地址原本一条请求头都没有，必须自动补齐 ----
        var threes = new M3U8DL.Browser.MediaSniffer { DefaultUserAgent = "UA-TEST" };
        threes.SetPage("剧 第2集", "https://site.example/play/2");
        var got3 = new List<M3U8DL.Browser.SniffedMedia>();
        threes.Added += got3.Add;
        threes.Add("r-page", "https://cdn.example/v/2/index.m3u8", [], "页面DOM");
        var line3 = got3.Count > 0 ? got3[0].TaskLine() : "";
        Check("三段式：无请求头的地址自动补 Referer/UA，第三段不为空",
              got3.Count == 1 && line3.Count(c => c == '#') >= 2 &&
              line3.Contains("Referer: https://site.example/play/2") &&
              line3.Contains("User-Agent: UA-TEST"), line3);

        // ---- 收藏夹：只保留「AI短剧」文件夹（不再导入 Edge 的其它分组）----
        Check("收藏夹：唯一文件夹是「AI短剧」", M3U8DL.Browser.Favorites.Folder == "AI短剧",
              M3U8DL.Browser.Favorites.Folder);
        // 判重按归一化地址：尾斜杠 / fragment 不同视为同一条
        Check("收藏夹：判重忽略尾斜杠与 fragment",
              M3U8DL.Browser.Favorites.Normalize("https://a.com/x/#top") ==
              M3U8DL.Browser.Favorites.Normalize("https://A.com/x"),
              M3U8DL.Browser.Favorites.Normalize("https://a.com/x/#top"));

        Check("MCP：默认端口 18924，地址以 /mcp 结尾",
              M3U8DL.Browser.McpDebugServer.DefaultPort == 18924 &&
              M3U8DL.Browser.McpDebugServer.Endpoint.EndsWith("/mcp", StringComparison.Ordinal),
              M3U8DL.Browser.McpDebugServer.Endpoint);

        // ---- 多 CDN 归一 + 脚本名权威（「6 集跑出 24 条、全是第 1 集」）----
        // 短剧播放器会对同一视频并发试多个 CDN 域名，path 与内容 ID 完全相同。
        // 指纹一旦带域名，同一集就记成 4 条；6 集 × 4 = 24 条。
        var idA = M3U8DL.Browser.MediaSniffer.Identity(
            "https://op.orwebn.cn/videos5/bea5e1fa99bb17339b5e2b1a3bac9af2/bea5e1fa99bb17339b5e2b1a3bac9af2.m3u8?auth_key=1796817640-6b1942e8f1214-0-aa&v=2");
        var idB = M3U8DL.Browser.MediaSniffer.Identity(
            "https://op.micgqv.cn/videos5/bea5e1fa99bb17339b5e2b1a3bac9af2/bea5e1fa99bb17339b5e2b1a3bac9af2.m3u8?auth_key=999-other-0-bb&v=2");
        Check("多 CDN：内容 ID 相同时不同域名算同一条", idA == idB && idA.Length > 0, idA + " vs " + idB);

        var idC = M3U8DL.Browser.MediaSniffer.Identity(
            "https://op.orwebn.cn/videos5/c00d43c406a0b47902c355203a4b770b/c00d43c406a0b47902c355203a4b770b.m3u8?v=2");
        Check("多 CDN：不同集的内容 ID 不能被合并", idA != idC, idC);

        // 通用文件名（index.m3u8）沿用带域名的指纹：不同站/不同频道同名文件不是同一份内容
        var genA = M3U8DL.Browser.MediaSniffer.Identity("https://a.example/live/index.m3u8");
        var genB = M3U8DL.Browser.MediaSniffer.Identity("https://b.example/live/index.m3u8");
        Check("通用文件名：不同域名仍算不同流", genA != genB, genA + " vs " + genB);
        Check("通用文件名：保留域名前缀（不被内容 ID 规则误伤）",
              genA.Contains("a.example"), genA);

        // 端到端：4 个 CDN 各抓一次，只应有 1 条
        var multi = new M3U8DL.Browser.MediaSniffer();
        foreach (var host in new[] { "op.orwebn.cn", "op.rfcbyf.cn", "op.micgqv.cn", "op.mlqqin.cn" })
            multi.Add("", $"https://{host}/videos5/bea5e1fa99bb17339b5e2b1a3bac9af2/bea5e1fa99bb17339b5e2b1a3bac9af2.m3u8?v=2",
                      ["Referer: https://site.example/drama/video/4668/"], "网络请求");
        Check("多 CDN：4 个域名同一文件只入表 1 条", multi.Count == 1, multi.Count.ToString());

        // 脚本名字必须能盖掉 CDP 推出来的名字：
        // CDP 看到的是播放器预探测请求，页面地址停在第一集 ⇒ 十几条全叫「第01集」；
        // 而「妈妈的春梦 第01集」含「第」字，不是通用名，旧逻辑会拒绝被「第02集」覆盖。
        var naming = new M3U8DL.Browser.MediaSniffer();
        naming.SetPage("妈妈的春梦", "https://site.example/drama/video/4668/");
        naming.Add("", "https://op.rfcbyf.cn/videos5/c00d43c406a0b47902c355203a4b770b/c00d43c406a0b47902c355203a4b770b.m3u8?v=2",
                   ["Referer: https://site.example/drama/video/4668/"], "网络请求");
        Check("脚本名权威：CDP 先入库时名字是第01集",
              naming.Count == 1, naming.Count.ToString());
        naming.Enrich("https://op.micgqv.cn/videos5/c00d43c406a0b47902c355203a4b770b/c00d43c406a0b47902c355203a4b770b.m3u8?v=2",
                      "妈妈的春梦 第02集",
                      ["Referer: https://site.example/drama/video/4668/ep-2/"], authoritative: true);
        var fixedName = naming.Snapshot().FirstOrDefault()?.Name ?? "";
        Check("脚本名权威：非通用名也能被脚本名覆盖（第01集 → 第02集）",
              fixedName.Contains("第02集"), fixedName);

        var fixedRef = naming.Snapshot().FirstOrDefault()?.Headers
            .FirstOrDefault(h => h.StartsWith("Referer:", StringComparison.OrdinalIgnoreCase)) ?? "";
        Check("脚本名权威：Referer 同步换成该集自己的播放页",
              fixedRef.Contains("/ep-2/"), fixedRef);

        // 反向保护：非权威来源（普通 CDP 补头）不能乱改已有名字
        naming.Enrich("https://op.micgqv.cn/videos5/c00d43c406a0b47902c355203a4b770b/c00d43c406a0b47902c355203a4b770b.m3u8?v=2",
                      "随便什么名字", ["Cookie: a=b"]);
        Check("脚本名权威：非权威来源不改写已有集名",
              (naming.Snapshot().FirstOrDefault()?.Name ?? "").Contains("第02集"),
              naming.Snapshot().FirstOrDefault()?.Name ?? "");

        // ---- 清空必须通知界面（否则字典 6 条、界面 12 行）----
        var clearer = new M3U8DL.Browser.MediaSniffer();
        var clearedHits = 0;
        clearer.Cleared += () => clearedHits++;
        clearer.SetPage("某剧 第1集", "https://site.example/play/1");
        clearer.Add("", "https://cdn.example/v/1/index.m3u8", [], "网络请求");
        Check("清空前确实有 1 条", clearer.Count == 1, clearer.Count.ToString());
        clearer.Clear();
        Check("Clear() 会通知界面清表（否则同一批流显示两遍）",
              clearedHits == 1 && clearer.Count == 0, $"hits={clearedHits} count={clearer.Count}");

        // ---- 集号按「发起请求的页面」推，而不是全局当前页 ----
        var byPage = new M3U8DL.Browser.MediaSniffer();
        byPage.SetPage("妈妈的春梦 第1集 - 某站", "https://site.example/drama/video/4668/ep-1/");
        var nmEp1 = byPage.DeriveName("https://cdn.example/v/hash1/index.m3u8", "https://site.example/drama/video/4668/ep-1/");
        var nmEp4 = byPage.DeriveName("https://cdn.example/v/hash4/index.m3u8", "https://site.example/drama/video/4668/ep-4/");
        Check("集号：按请求来源页推（整季预取不会全算成一集）",
              nmEp1.Contains("第01集") && nmEp4.Contains("第04集"), nmEp1 + " | " + nmEp4);
        var nFallback = byPage.DeriveName("https://cdn.example/v/hash9/index.m3u8");
        Check("集号：不传来源页时回落到当前页", nFallback.Contains("第01集"), nFallback);

        SiteScriptTests();
    }

    /// <summary>
    /// 站点脚本库 + 去广告脚本：只验证「能加载、能按域名挑对、脚本本身没被改坏」，
    /// 不真的开浏览器（那属于真机验证）。
    /// </summary>
    static void SiteScriptTests()
    {
        var dir = M3U8DL.Browser.SiteScriptLibrary.ScriptDir;
        var all = M3U8DL.Browser.SiteScriptLibrary.All;
        Check("脚本库：找到 browser-extension/config 并读到脚本",
              dir.Length > 0 && all.Count >= 9, $"dir={dir}, count={all.Count}");

        // ---- 内置适配器（sites.js）：无 config 脚本的站的兜底解析 ----
        var adJs = M3U8DL.Browser.SiteAdapters.Script;
        Check("适配器：找到 sites.js 并读到正文",
              adJs.Length > 2000 && adJs.Contains("M3U8DL_SITES"),
              $"len={adJs.Length}, src={M3U8DL.Browser.SiteAdapters.Source}");
        // 尾部那句 module.exports 在浏览器里必须短路掉，否则注入页面会抛 ReferenceError
        Check("适配器：module.exports 有 typeof 保护（浏览器里不会抛）",
              adJs.Contains("typeof module !== 'undefined'"), adJs.Length.ToString());

        // plan() 的 JSON 契约：episodes 是集页、streams 是流，不能混
        var planJson = """
            {"ok":true,"adapterId":"huangdou","title":"示例短剧","total":3,"curEp":2,
             "episodes":[{"n":1,"url":"https://s.com/v/7/"},{"n":2,"url":"https://s.com/v/7/2/"}],
             "streams":{"1":"https://cdn.s.com/hls/1.m3u8","2":"https://cdn.s.com/hls/2.m3u8"}}
            """;
        var plan = M3U8DL.Browser.SiteAdapters.Parse(planJson);
        Check("适配器：plan 解析出剧名与集数",
              plan is not null && plan.Title == "示例短剧" && plan.Total == 3 && plan.CurEp == 2,
              $"title={plan?.Title}, total={plan?.Total}, cur={plan?.CurEp}");
        Check("适配器：plan 区分集页与流（集页不是 m3u8）",
              plan is not null && plan.Episodes.Count == 2 &&
              plan.Episodes[1].Url == "https://s.com/v/7/2/" &&
              !plan.Episodes[1].Url.Contains(".m3u8"),
              plan is null ? "null" : string.Join(" | ", plan.Episodes.Select(e => e.Url)));
        Check("适配器：plan 的 streams 按集号索引",
              plan is not null && plan.Streams.Count == 2 &&
              plan.Streams[2] == "https://cdn.s.com/hls/2.m3u8",
              plan is null ? "null" : string.Join(",", plan.Streams.Keys));
        Check("适配器：Recognized 要求有集页", plan is not null && plan.Recognized);

        // 认不出来 / 脏数据不能抛，只能返回 null —— 这条路在页面里跑，抛异常会打断整轮分析
        Check("适配器：空串 → null", M3U8DL.Browser.SiteAdapters.Parse("") is null);
        Check("适配器：非对象 JSON → null", M3U8DL.Browser.SiteAdapters.Parse("[1,2]") is null);
        Check("适配器：坏 JSON → null", M3U8DL.Browser.SiteAdapters.Parse("{oops") is null);
        var noEps = M3U8DL.Browser.SiteAdapters.Parse("""{"ok":false,"total":0,"episodes":[]}""");
        Check("适配器：没认出剧时 Recognized 为假",
              noEps is not null && !noEps.Recognized, noEps?.Total.ToString() ?? "null");

        var yz = M3U8DL.Browser.SiteScriptLibrary.Match("https://youzidj.com/dramas/x/season-1/episode-1/");
        Check("脚本库：youzidj.com → 柚子短剧（域名 100 分）",
              yz.Script is not null && yz.Score == 100 && yz.Script.Site.Contains("柚子"),
              $"site={yz.Script?.Site}, score={yz.Score}, reason={yz.Reason}");

        var hg = M3U8DL.Browser.SiteScriptLibrary.Match("https://huangguoai.com/play/1-1-1.html");
        Check("脚本库：huangguoai.com → 黄果短剧",
              hg.Script is not null && hg.Score == 100 && hg.Script.Site.Contains("黄果"),
              $"site={hg.Script?.Site}, score={hg.Score}");

        var none = M3U8DL.Browser.SiteScriptLibrary.Match("https://example.com/");
        Check("脚本库：无关域名不瞎猜", none.Script is null && none.Score == 0,
              $"site={none.Script?.Site}, score={none.Score}, reason={none.Reason}");

        // @match 通配：*.youzidj.com 也要算命中（站点常见 www / m 子域）
        Check("脚本库：@match 通配子域命中",
              M3U8DL.Browser.SiteScriptLibrary.MatchDomain("*://*.youzidj.com/*", "www.youzidj.com") &&
              M3U8DL.Browser.SiteScriptLibrary.MatchDomain("*://*.youzidj.com/*", "youzidj.com") &&
              !M3U8DL.Browser.SiteScriptLibrary.MatchDomain("*://*.youzidj.com/*", "fakeyouzidj.com"),
              "通配规则");

        var ad = M3U8DL.Browser.PageScripts.AdBlock;
        Check("去广告：加载了 userscripts 里的脚本",
              ad.Length > 2000 && M3U8DL.Browser.PageScripts.AdBlockSource.Contains("去广告"),
              $"len={ad.Length}, src={M3U8DL.Browser.PageScripts.AdBlockSource}");
        Check("去广告：带 localStorage 开关（设置里关掉后新页面不生效）",
              ad.Contains(M3U8DL.Browser.PageScripts.AdBlockFlagKey, StringComparison.Ordinal), "");
        // 设计约束：只改样式，不 hook 网络 —— 否则抓链会变少
        Check("去广告：没有 hook 网络请求（不碰 fetch / XHR）",
              !ad.Contains("XMLHttpRequest.prototype", StringComparison.Ordinal) &&
              !ad.Contains("window.fetch", StringComparison.Ordinal), "");

        var shim = M3U8DL.Browser.PageScripts.GmShim;
        Check("GM 垫片：补齐脚本用到的 4 个 API",
              shim.Contains("GM_getValue") && shim.Contains("GM_setValue") &&
              shim.Contains("GM_registerMenuCommand") && shim.Contains("GM_xmlhttpRequest"), "");

        // 面板契约：脚本画的行与插件读的选择器必须一致，否则脚本跑完一条也读不到
        var panel = M3U8DL.Browser.PageScripts.ReadPanel;
        Check("面板契约：读取脚本用 #duanju-panel + .duanju-video-row",
              panel.Contains("duanju-panel") && panel.Contains("duanju-video-row") &&
              panel.Contains("data-video-url") && panel.Contains("duanju-summary"), "");

        SiteTopUpTests();
    }

    /// <summary>
    /// 补漏（脚本抓不到的集由程序自己补）里那几段纯逻辑：
    /// 集号识别、JSON-LD 里的转义地址、data-video/data-version 拼链。
    /// 这几处一错就是「补了但补成别的集」或「一条都补不到」，必须钉死。
    /// </summary>
    static void SiteTopUpTests()
    {
        var m1 = M3U8DL.Browser.BrowserSession.EpInHref.Match("https://x.com/dramas/a/season-1/episode-12/");
        Check("补漏：从分集地址认出集号 12", m1.Success && m1.Groups[1].Value == "12",
              m1.Success ? m1.Groups[1].Value : "未匹配");

        var m2 = M3U8DL.Browser.BrowserSession.EpInName.Match("我的美艳岳母 第07集");
        Check("补漏：从已有行名认出集号 7（判断哪几集还缺）",
              m2.Success && m2.Groups[1].Value == "07", m2.Success ? m2.Groups[1].Value : "未匹配");

        // HTML 里的 JSON-LD 地址是 https:\/\/… 这种转义写法，必须先还原再匹配
        var jsonLd = """<script type="application/ld+json">{"contentUrl":"https:\/\/youzidj.com\/media\/a\/b\/master.m3u8"}</script>""";
        var found = new List<string>();
        M3U8DL.Browser.BrowserSession.Extract(jsonLd, "https://youzidj.com/dramas/a/season-1/episode-3/", found);
        Check("补漏：JSON-LD 里转义的 m3u8 能还原成完整地址",
              found.Count == 1 && found[0] == "https://youzidj.com/media/a/b/master.m3u8",
              string.Join(" | ", found));

        // 页面把地址拆成 data-video / data-version 两个属性时，HTML 里没有字面 m3u8
        var split = """<div id="player" data-video="vid123456" data-version="ver789"></div>""";
        var found2 = new List<string>();
        M3U8DL.Browser.BrowserSession.Extract(split, "https://youzidj.com/dramas/a/season-1/episode-5/", found2);
        Check("补漏：data-video + data-version 能拼出 master.m3u8",
              found2.Count == 1 && found2[0] == "https://youzidj.com/media/vid123456/ver789/master.m3u8",
              string.Join(" | ", found2));
    }

    /// <summary>
    /// 截图模式（QA 用）：M3U8DL.Tests.exe --shot，输出到 SHOT_DIR（默认 %TEMP%\m3u8dl_shots）。
    /// 只读地构造主界面、塞几条示例任务、开一次设置浮层，用于人工核对视觉与排版。
    /// </summary>
    static void ShotMode()
    {
        var dir = Environment.GetEnvironmentVariable("SHOT_DIR")
                  ?? Path.Combine(Path.GetTempPath(), "m3u8dl_shots");
        Directory.CreateDirectory(dir);
        var appdata = Path.Combine(dir, "appdata");
        Directory.CreateDirectory(Path.Combine(appdata, "NM3U8DL_GUI"));
        Environment.SetEnvironmentVariable("APPDATA", appdata);
        // 每次截图都从空队列开始，避免把上一轮的示例任务叠加进来
        try { File.Delete(Path.Combine(appdata, "NM3U8DL_GUI", "tasks.json")); } catch { }

        // 放在屏幕右半区：左上角常被其它窗口（看图器 / 编辑器）挡住，CopyFromScreen 会拍成别人的界面
        using var f = new MainForm { StartPosition = FormStartPosition.Manual, Location = new Point(1240, 260) };
        f.Show();
        // 屏幕截图（ShotScreen）抓的是真实像素：不置顶的话，别的窗口浮在上面就拍成别人的界面
        f.TopMost = true;
        f.Activate();
        Application.DoEvents();
        f.Text = "M3U8 批量下载器";
        Call(f, "AddTask", "示例·第01集 4K", "https://example.com/a.m3u8", "完成", null, false);
        Call(f, "AddTask", "示例·第02集 4K", "https://example.com/b.m3u8", "下载中", null, false);
        Call(f, "AddTask", "示例·第03集 4K", "https://example.com/c.m3u8", "待下载", null, false);
        Call(f, "AddTask", "示例·第04集 4K", "https://example.com/d.m3u8", "失败", null, false);
        Application.DoEvents();
        var grid = (DataGridView)GetField(f, "grid");
        grid.Rows[0].Cells[2].Value = "100%";
        grid.Rows[1].Cells[2].Value = "43.5%";
        grid.Rows[1].Cells[3].Value = "1.28 MB/s";
        grid.Rows[1].Cells[3].Style.ForeColor = Theme.Primary;
        grid.Rows[0].Cells[4].Value = "1.28 GB";
        grid.Rows[1].Cells[4].Value = "612 MB";
        grid.Rows[1].Selected = true;

        Shot(f, Path.Combine(dir, "01_main.png"));
        ShotScreen(f, Path.Combine(dir, "01_main_screen.png"));
        // 浏览器页 + 收藏夹抽屉：截图环境里 WebView2 子进程起不来（左栏会是空白），
        // 这里核对的是工具条 / 结果表 / 抽屉的排版，真机效果仍以用户手动运行为准。
        Call(f, "SelectPage", 0);
        Application.DoEvents();
        Thread.Sleep(200);
        Application.DoEvents();
        if (GetField(f, "browserPage") is M3U8DL.Browser.BrowserPage page)
        {
            page.Drawer.OpenWith(
            [
                new M3U8DL.Browser.Favorite { Title = "柚子短剧 · 我的美艳岳母", Url = "https://youzidj.com/dramas/my-hot-mother-in-law/", Group = "书签栏" },
                new M3U8DL.Browser.Favorite { Title = "示例站点", Url = "https://example.com/", Group = "书签栏" },
                new M3U8DL.Browser.Favorite { Title = "短剧站首页", Url = "https://short.example/", Group = "其它收藏" },
                // 一条真实可连通的站点：截图里才能看到「站点自己的图标」是不是真的画出来了
                // （之前 favicon 解码漏了复制，DrawImage 会抛 GDI+ generic error，整块界面崩掉）
                new M3U8DL.Browser.Favorite { Title = "百度（图标实测）", Url = "https://www.baidu.com/", Group = "书签栏" },
            ]);
            // favicon 是后台抓的：等一拍再截图，否则拍到的是「还没回来」的字母占位块
            for (var i = 0; i < 30; i++) { Application.DoEvents(); Thread.Sleep(60); }
            Application.DoEvents();
            Console.WriteLine($"  [browser] 抽屉 {page.Drawer.Bounds} · 页面 {page.ClientSize}");
            // 抽屉单独拍一张：整窗截图里它常被后面的切页动作关掉，看不到站点图标的效果
            if (page.Drawer.Width > 0 && page.Drawer.Height > 0)
            {
                using var dbmp = new Bitmap(page.Drawer.Width, page.Drawer.Height);
                page.Drawer.DrawToBitmap(dbmp, new Rectangle(0, 0, page.Drawer.Width, page.Drawer.Height));
                dbmp.Save(Path.Combine(dir, "05_favdrawer.png"), System.Drawing.Imaging.ImageFormat.Png);
            }
        }
        Shot(f, Path.Combine(dir, "05_browser.png"));
        ShotScreen(f, Path.Combine(dir, "05_browser_screen.png"));

        // 分栏比例三态：默认 / 全屏 / 缩回。除了上面的数值断言，这里再各拍一张，
        // 人工核对时能直接看出分栏是不是停在同一比例（列宽、表头都会跟着变，肉眼对照更直观）。
        if (GetField(f, "browserPage") is M3U8DL.Browser.BrowserPage bpage &&
            GetField(bpage, "_split") is SplitContainer bsplit)
        {
            var restoreW = f.ClientSize.Width;
            var restoreH = f.ClientSize.Height;
            double Ratio() => bsplit.Width <= 0 ? 0 : (double)bsplit.SplitterDistance / bsplit.Width;
            Console.WriteLine($"  [split] 默认 {bsplit.Width}px -> {bsplit.SplitterDistance}px = {Ratio():0.000}");
            f.ClientSize = new Size(1920, 1040);
            Application.DoEvents();
            Thread.Sleep(120);
            Application.DoEvents();
            Console.WriteLine($"  [split] 全屏 {bsplit.Width}px -> {bsplit.SplitterDistance}px = {Ratio():0.000}");
            Shot(f, Path.Combine(dir, "05b_browser_1920.png"));
            f.ClientSize = new Size(restoreW, restoreH);
            Application.DoEvents();
            Thread.Sleep(120);
            Application.DoEvents();
            Console.WriteLine($"  [split] 缩回 {bsplit.Width}px -> {bsplit.SplitterDistance}px = {Ratio():0.000}");
            Shot(f, Path.Combine(dir, "05c_browser_restored.png"));

            // 结果表底部操作条到底需要多宽：分栏比例必须让这一条完整放得下，
            // 否则「清空结果 / 全不选 / 全选」会被裁掉（窄结果表时就是这个表现）。
            if (bsplit.Panel2.Controls.OfType<Panel>().FirstOrDefault(x => x.Dock == DockStyle.Bottom) is { } bar)
            {
                var need = 0;
                foreach (Control c in bar.Controls)
                {
                    need += c.PreferredSize.Width;
                    Console.WriteLine($"  [bar] {c.GetType().Name} dock={c.Dock} w={c.Width} pref={c.PreferredSize.Width}");
                }
                Console.WriteLine($"  [bar] panel={bar.Width} need≈{need}");
            }
        }
        Console.WriteLine($"  screen={Screen.PrimaryScreen?.Bounds}");
        // 几何自检：改布局时先读这些数字，比盯截图快（DPI、卡片高度、Region 是否真的设了）
        Console.WriteLine($"  dpi={f.DeviceDpi} scale={f.DeviceDpi / 96f:0.##} client={f.ClientSize}");
        foreach (var name in new[] { "optsGroup", "perfGroup" })
            if (GetField(f, name) is Control c)
                Console.WriteLine($"  {name}: h={c.Height} w={c.Width} top={c.Top} region={(c.Region is null ? "null" : "ok")}");
        // 性能行：标签与数字框的实测几何（垂直居中差了 4px 时靠这两行定位）
        foreach (var name in new[] { "nudConc", "nudAutoRetry" })
            if (GetField(f, name) is NumericUpDown nud && nud.Parent is TableLayoutPanel tlp0)
            {
                var lbl0 = tlp0.Controls.Cast<Control>().OfType<Label>()
                                .FirstOrDefault(l => tlp0.GetRow(l) == tlp0.GetRow(nud));
                Console.WriteLine($"  {name}: nud={nud.Bounds} anchor={nud.Anchor} row={tlp0.GetRow(nud)} " +
                                  $"rowH={tlp0.GetRowHeights()[tlp0.GetRow(nud)]} lbl={lbl0?.Bounds}");
            }
        Call(f, "OpenSettings");
        Application.DoEvents();
        // 设置浮层是半透明遮罩面板：DrawToBitmap 对 Alpha 背景无效，连子控件一起丢掉，
        // 于是拍整窗只能得到主界面。这里单独把 settingsCard 拍下来 —— QA 要核对的就是它。
        var settingsCard = (Control)GetField(f, "settingsCard")!;
        using (var bmp = new Bitmap(settingsCard.Width, settingsCard.Height))
        {
            settingsCard.DrawToBitmap(bmp, new Rectangle(0, 0, settingsCard.Width, settingsCard.Height));
            bmp.Save(Path.Combine(dir, "02_settings.png"), System.Drawing.Imaging.ImageFormat.Png);
        }
        var compat = (Control)GetField(f, "compatHost")!;
        // 设置内容（842）比卡片（660）高，滚到底再拍一张，
        // 否则「内置浏览器」「MCP」两组永远在可视区外，排版问题看不见
        var scrollHost = settingsCard.Controls.Cast<Control>().OfType<Panel>().FirstOrDefault(p => p.AutoScroll);
        if (scrollHost is not null)
        {
            scrollHost.AutoScrollPosition = new Point(0, scrollHost.VerticalScroll.Maximum);
            Application.DoEvents();
            using var bmp2 = new Bitmap(settingsCard.Width, settingsCard.Height);
            settingsCard.DrawToBitmap(bmp2, new Rectangle(0, 0, settingsCard.Width, settingsCard.Height));
            bmp2.Save(Path.Combine(dir, "02_settings_bottom.png"), System.Drawing.Imaging.ImageFormat.Png);
        }
        foreach (var g in compat.Controls.OfType<GroupBox>())
            Console.WriteLine($"  [settings] {g.Text}: top={g.Top} h={g.Height}");
        Call(f, "CloseSettings");
        // 右键菜单：直接弹出菜单截图
        // 右键菜单是独立顶层窗口，DrawToBitmap 拍不到，只能屏幕截图
        var menu = grid.ContextMenuStrip;
        if (menu is not null)
        {
            menu.Show(f, new Point(grid.Left + 140, grid.Top + 96));
            Application.DoEvents();
            Thread.Sleep(250);
            Application.DoEvents();
            var r = menu.Bounds;
            using var bmp = new Bitmap(r.Width + 8, r.Height + 8);
            using (var g = Graphics.FromImage(bmp))
                g.CopyFromScreen(r.Left - 4, r.Top - 4, 0, 0, new Size(r.Width + 8, r.Height + 8));
            bmp.Save(Path.Combine(dir, "03_menu.png"), System.Drawing.Imaging.ImageFormat.Png);
            menu.Close();
        }
        Console.WriteLine("shots -> " + dir);
        // 自动关机倒计时弹窗：只构造、只截图，绝不真的去调用 shutdown（那会关掉整台机器）
        var dlgType = typeof(MainForm).GetNestedType("ShutdownCountdownDialog", BindingFlags.NonPublic);
        if (dlgType is not null)
        {
            var dlg = (Form)Activator.CreateInstance(dlgType,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                null, new object[] { 30, 12, 1 }, null)!;
            dlg.StartPosition = FormStartPosition.Manual;
            dlg.Location = new Point(40, 40);
            dlg.Show(f);
            Shot(dlg, Path.Combine(dir, "04_shutdown.png"));
            dlg.Close();
            dlg.Dispose();
        }
    }

    static void Shot(Form f, string path)
    {
        Application.DoEvents();
        Thread.Sleep(300);
        Application.DoEvents();
        // DrawToBitmap 不依赖屏幕分辨率（屏幕比窗口小时 CopyFromScreen 会把底部裁掉）
        using var bmp = new Bitmap(f.Width, f.Height);
        f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
        bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
    }

    /// <summary>
    /// 真实屏幕像素截图。
    /// 为什么还要这一份：<see cref="Control.DrawToBitmap"/> 走 WM_PRINT，打印时不套用窗口 Region，
    /// 圆角控件在图上会露出直角白块 —— 那是截图伪影，屏幕上并不存在。核对圆角/抗锯齿必须看真屏。
    /// </summary>
    static void ShotScreen(Form f, string path)
    {
        Application.DoEvents();
        Thread.Sleep(250);
        Application.DoEvents();
        using var bmp = new Bitmap(f.Width, f.Height);
        using (var g = Graphics.FromImage(bmp))
            g.CopyFromScreen(f.Left, f.Top, 0, 0, new Size(f.Width, f.Height));
        bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
    }

    /// <summary>
    /// 假下载器路径：优先环境变量 FAKE_EXE，其次自动找仓库里编译好的 FakeDownloader.exe。
    /// 自动发现是为了让 e2e 用例默认真的跑起来，而不是永远「跳过」——
    /// 那种跳过在统计里是隐形的，回归就白做了。
    /// </summary>
    public static string? FindFakeExe()
    {
        var env = Environment.GetEnvironmentVariable("FAKE_EXE");
        if (!string.IsNullOrEmpty(env) && File.Exists(env)) return env;

        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var fakeRoot = Path.Combine(dir.FullName, "Fake", "bin");
            if (!Directory.Exists(fakeRoot)) continue;
            try
            {
                return Directory.GetFiles(fakeRoot, "FakeDownloader.exe", SearchOption.AllDirectories)
                                .OrderByDescending(File.GetLastWriteTimeUtc)
                                .FirstOrDefault();
            }
            catch { }
        }
        return null;
    }

    /// <summary>
    /// 复制假下载器并改名（yt-dlp.exe / N_m3u8DL-RE.exe）。
    /// 框架依赖产物的 apphost 里写死了 "FakeDownloader.dll"、"FakeDownloader.runtimeconfig.json"
    /// 这些相对路径，只改 exe 名字没用 —— 必须把同目录的兄弟文件原样带过去。
    /// 单文件发布版（publish）只有 exe 一个文件，循环自然就跳过了。
    /// </summary>
    public static void CopyFakeExe(string src, string dstExe)
    {
        var srcDir = Path.GetDirectoryName(src)!;
        var dstDir = Path.GetDirectoryName(dstExe)!;
        Directory.CreateDirectory(dstDir);
        foreach (var f in Directory.GetFiles(srcDir))
        {
            if (f.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)) continue;
            if (string.Equals(f, src, StringComparison.OrdinalIgnoreCase)) continue;
            File.Copy(f, Path.Combine(dstDir, Path.GetFileName(f)), true);
        }
        File.Copy(src, dstExe, true);
    }

    /// <summary>把假下载器放到 PATH 上，引擎才能找到 yt-dlp。</summary>
    static void PrepareFakeOnPath()
    {
        var fakeSrc = FindFakeExe();
        if (string.IsNullOrEmpty(fakeSrc) || !File.Exists(fakeSrc)) return;
        var bin = Path.Combine(Path.GetTempPath(), "m3u8dl_fakebin");
        Directory.CreateDirectory(bin);
        CopyFakeExe(fakeSrc, Path.Combine(bin, "yt-dlp.exe"));
        CopyFakeExe(fakeSrc, Path.Combine(bin, "N_m3u8DL-RE.exe"));
        Environment.SetEnvironmentVariable("PATH", bin + ";" + Environment.GetEnvironmentVariable("PATH"));
    }

    // ============================================================
    // 模态对话框看门狗
    // ============================================================
    // MainForm 在剪贴板被独占时会弹模态 MessageBox（标题「提示」），
    // 自动化测试里没人去点确定，UI 线程会被永久卡住，整个测试进程挂死。
    // 这里起一个后台线程，自动关掉本进程弹出的这类对话框，保证测试不会挂死。
    const int WM_CLOSE = 0x0010;

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    /// <summary>启动看门狗：自动关闭本进程弹出的模态对话框。</summary>
    static void StartDialogWatchdog()
    {
        var th = new Thread(() =>
        {
            var myPid = (uint)Environment.ProcessId;
            // 后台线程：进程一退出就自动结束，不需要停止开关（原来那个字段从没被置过）。
            while (true)
            {
                try
                {
                    // WinForms 的 MessageBox 是类名 "#32770" 的对话框窗口
                    var h = FindWindow("#32770", "提示");
                    if (h != IntPtr.Zero)
                    {
                        GetWindowThreadProcessId(h, out var pid);
                        // 只关自己进程的弹窗，绝不碰别的程序
                        if (pid == myPid) PostMessage(h, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                    }
                }
                catch { }
                Thread.Sleep(200);
            }
        })
        { IsBackground = true, Name = "DialogWatchdog" };
        th.Start();
    }

    // ============================================================
    // 1) 命名规则
    // ============================================================
    static void NamingTests()
    {
        Check("同名文件匹配", Naming.Matches("剧集.mp4", "剧集"));
        Check("带后缀匹配", Naming.Matches("剧集.f137.mp4", "剧集"));
        Check("前缀相同但非分隔符不匹配", !Naming.Matches("剧集X.mp4", "剧集"));
        Check("不同名不匹配", !Naming.Matches("别的.mp4", "剧集"));

        Check(".part 是中间产物", Naming.IsTempOutput("剧集.mp4.part"));
        Check(".ytdl 是中间产物", Naming.IsTempOutput("剧集.ytdl"));
        Check("-Frag12 是中间产物", Naming.IsTempOutput("剧集-Frag12.mp4"));
        Check("含 frag 的正常成品不算中间产物", !Naming.IsTempOutput("my-fragments.mp4"));
        Check("正常成品不是中间产物", !Naming.IsTempOutput("剧集.mp4"));

        Check("分离流 .f137.mp4 被识别", Naming.IsPartialStream("剧集.f137.mp4", "剧集"));
        Check("分离流 .f251.webm 被识别", Naming.IsPartialStream("剧集.f251.webm", "剧集"));
        Check("合流成品不是分离流", !Naming.IsPartialStream("剧集.mp4", "剧集"));
        Check("任务名本身带 .f137 不误伤", !Naming.IsPartialStream("A.f137.mp4", "A.f137"));

        Check("非法字符被替换", Naming.Sanitize("a/b:c*d") == "a_b_c_d", Naming.Sanitize("a/b:c*d"));
        Check("保留设备名加前缀", Naming.Sanitize("CON") == "_CON", Naming.Sanitize("CON"));
        Check("空名用兜底", Naming.Sanitize("", "task") == "task");
        var longName = Naming.Sanitize(new string('x', 200));
        Check("超长名截断到 150", longName.Length == 150, longName.Length.ToString());
        var trailing = Naming.Sanitize(new string('y', 149) + "  ");
        Check("截断后不留尾随空格", !trailing.EndsWith(' '), $"'{trailing[^3..]}'");
        Check("大小写保留", Naming.Sanitize("AbC") == "AbC");

        Check("大小格式化 B", Naming.FmtSize(512) == "512 B");
        Check("大小格式化 KB", Naming.FmtSize(2048) == "2.0 KB", $"[{Naming.FmtSize(2048)}]");
        Check("大小格式化 MB", Naming.FmtSize(5 * 1024 * 1024) == "5.00 MB", $"[{Naming.FmtSize(5 * 1024 * 1024)}]");
        Check("0 显示为破折号", Naming.FmtSize(0) == "—");
    }

    // ============================================================
    // 2) 成品检测
    // ============================================================
    static void OutputsTests()
    {
        var dir = Path.Combine(Path.GetTempPath(), "m3u8dl_out_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllBytes(Path.Combine(dir, "剧集.mp4"), new byte[100]);
            File.WriteAllBytes(Path.Combine(dir, "剧集.mp4.part"), new byte[100]);
            File.WriteAllBytes(Path.Combine(dir, "剧集.f137.mp4"), new byte[100]);
            File.WriteAllBytes(Path.Combine(dir, "剧集2.mp4"), new byte[100]);

            Check("找到成品", Outputs.FindFinished(dir, "剧集", []) == Path.Combine(dir, "剧集.mp4"));
            Check("中间产物不算成品", Outputs.FindFinished(dir, "剧集.part", []) is null);
            Check("分离流不算成品", Outputs.FindFinished(dir, "剧集.f", []) is null);
            File.WriteAllBytes(Path.Combine(dir, "剧集 4K.mp4"), new byte[100]);
            Check("兄弟任务的文件不被抢占",
                  Outputs.FindFinished(dir, "剧集", ["剧集 4K", "剧集2"]) == Path.Combine(dir, "剧集.mp4"),
                  Outputs.FindFinished(dir, "剧集", ["剧集 4K", "剧集2"]) ?? "null");
            Check("没有任务时返回 null", Outputs.FindFinished(dir, "不存在", []) is null);

            Check("Exists 识别成品", Outputs.Exists(dir, "剧集"));
            Check("Exists 排除分离流", !Outputs.Exists(dir, "剧集.f"));

            var streams = Outputs.FindPartialStreams(dir, "剧集");
            Check("列出分离流", streams.Contains("剧集.f137.mp4"), string.Join(",", streams));

            var (size, count) = Outputs.OwnFilesSize(dir, "剧集", ["剧集 4K", "剧集2"]);
            Check("统计文件大小", size == 100, size.ToString());
            Check("统计文件数量", count >= 1, count.ToString());

            // 过期残留清理（mtime 回拨 60 秒）
            var stale = Path.Combine(dir, "剧集-Frag1.mp4.part");
            File.WriteAllBytes(stale, new byte[10]);
            File.SetLastWriteTime(stale, DateTime.Now.AddSeconds(-60));
            var clean = Outputs.CleanupStaleParts(dir, "剧集");
            Check("清理过期 .part", clean.Removed == 1 && !File.Exists(stale), clean.Removed.ToString());
            Check("清理统计释放字节", clean.Bytes == 10, clean.Bytes.ToString());
            Check("刚创建的 .part 不碰（可能还在写）",
                  File.Exists(Path.Combine(dir, "剧集.mp4.part")));

            // 兄弟任务：名字只差分隔符/后缀，不能被本任务的清理误删
            var sibling1 = Path.Combine(dir, "剧集 4K.mp4.part");
            var sibling2 = Path.Combine(dir, "剧集2.mp4.part");
            File.WriteAllBytes(sibling1, new byte[20]);
            File.WriteAllBytes(sibling2, new byte[20]);
            File.SetLastWriteTime(sibling1, DateTime.Now.AddSeconds(-60));
            File.SetLastWriteTime(sibling2, DateTime.Now.AddSeconds(-60));
            var clean2 = Outputs.CleanupStaleParts(dir, "剧集", ["剧集 4K", "剧集2"]);
            Check("不删「任务名 4K」的 .part", clean2.Removed == 0 && File.Exists(sibling1),
                  clean2.Removed.ToString());
            Check("不删「任务名2」的 .part", File.Exists(sibling2));

            // 队列里出现同名重复任务时，归属无法区分，宁可不清
            var sameName = Path.Combine(dir, "剧集.mp4.part");
            File.SetLastWriteTime(sameName, DateTime.Now.AddSeconds(-60));
            var cleanSame = Outputs.CleanupStaleParts(dir, "剧集", ["剧集"]);
            Check("同名重复任务不清 .part", cleanSame.Removed == 0 && File.Exists(sameName),
                  cleanSame.Removed.ToString());
            File.Delete(sameName);

            // 自己的 yt-dlp 分离流残留可以清，成品 .mp4 不能清
            var ownStream = Path.Combine(dir, "剧集.f137.mp4.part");
            File.WriteAllBytes(ownStream, new byte[30]);
            File.SetLastWriteTime(ownStream, DateTime.Now.AddSeconds(-60));
            var clean3 = Outputs.CleanupStaleParts(dir, "剧集");
            Check("清理自己的分离流 .part", clean3.Removed == 1 && !File.Exists(ownStream),
                  clean3.Removed.ToString());
            Check("成品不被清理", File.Exists(Path.Combine(dir, "剧集.mp4")));

            // 被别的进程独占的文件不清
            var locked = Path.Combine(dir, "剧集.ytdl");
            File.WriteAllBytes(locked, new byte[40]);
            File.SetLastWriteTime(locked, DateTime.Now.AddSeconds(-60));
            using (var hold = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var clean4 = Outputs.CleanupStaleParts(dir, "剧集");
                Check("被占用的临时文件跳过", clean4.Removed == 0 && File.Exists(locked),
                      clean4.Removed.ToString());
            }
            var clean5 = Outputs.CleanupStaleParts(dir, "剧集");
            Check("释放后可清理", clean5.Removed == 1 && !File.Exists(locked), clean5.Removed.ToString());

            Check("定位任务文件", Outputs.FindTaskFile(dir, "剧集") == Path.Combine(dir, "剧集.mp4"));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    // ============================================================
    // 3) 引擎命令构造
    // ============================================================
    static void EngineTests()
    {
        var logs = new List<string>();
        var eng = new Engine(logs.Add, (_, _) => { }, (_, _) => { }, () => true);

        var opt = new Opt
        {
            WorkDir = @"C:\work",
            UseYtDlp = true,
            ConcurrentDownload = true,
            MaxThreads = 32,
            RetryCount = 3,
            Timeout = 100,
            LimitSpeed = 500,
            NoMerge = true,
        };
        var findM = typeof(Engine).GetMethod("FindOnPath", BindingFlags.Static | BindingFlags.NonPublic);
        var found = (string?)findM!.Invoke(null, new object?[] { "yt-dlp.exe" });
        Console.WriteLine($"    [诊断] FindOnPath -> {found ?? "(null)"}");
        var cmd = BuildYtDlp(eng, "http://x/a.m3u8", "剧集 100%特别版", opt, ["Referer: http://r"])
                  ?? throw new InvalidOperationException("未找到 yt-dlp");
        Check("yt-dlp 命令含 -o", cmd.Contains("-o"));
        Check("yt-dlp 模板转义 %", cmd.Any(c => c.Contains("剧集 100%%特别版")));
        Check("yt-dlp 含 impersonate", cmd.Contains("--impersonate"));
        Check("yt-dlp 含并发分片", cmd.Contains("--concurrent-fragments") && cmd.Contains("32"));
        Check("yt-dlp 含重试次数", cmd.Contains("--retries") && cmd.Contains("3"));
        Check("yt-dlp 含超时", cmd.Contains("--socket-timeout") && cmd.Contains("100"));
        Check("yt-dlp 含限速", cmd.Contains("--limit-rate") && cmd.Contains("500K"));
        Check("yt-dlp 含请求头", cmd.Contains("--add-header"));
        // 代理不由本程序实现（用户自行用 Clash / 旁路由），命令里不应出现任何代理参数
        Check("yt-dlp 不带代理参数",
              !cmd.Any(a => a.Contains("proxy", StringComparison.OrdinalIgnoreCase)));
        Check("yt-dlp 含 --keep-video", cmd.Contains("--keep-video"));
        Check("yt-dlp 参数顺序正确（URL 在模板前）",
              cmd.IndexOf("http://x/a.m3u8") < cmd.IndexOf("-o"));

        var cmd2 = BuildYtDlp(eng, "http://x/a.m3u8", "剧集", opt, ["Referer: http://r"], impersonate: false)
                   ?? throw new InvalidOperationException("未找到 yt-dlp");
        Check("降级模式不带 impersonate", !cmd2.Contains("--impersonate"));

        // ---- Cookie 唯一来源：任务行 → 带域名作用域的 Netscape cookiejar ----
        // 需求：设置里不再有「Cookie 文件 / 浏览器 Cookie」，一切 Cookie 都由任务行提供。
        // 回归重点：必须变成 --cookies <jar>，不能只当 --add-header "Cookie:" 传——
        // 请求头只对播放列表域名生效，KEY / 分片所在 CDN 拿不到登录态就是 403。
        var cookieRoot = Path.Combine(Path.GetTempPath(), "m3u8dl_jar_" + Guid.NewGuid().ToString("N")[..8]);
        var oldAppData = Environment.GetEnvironmentVariable("APPDATA");
        Environment.SetEnvironmentVariable("APPDATA", cookieRoot);
        try
        {
            const string vipUrl = "https://vip.example.com/a.m3u8";
            var cmdJar = BuildYtDlp(eng, vipUrl, "剧集", opt, ["Cookie: sid=abc; token=xyz", "Referer: http://r"])
                         ?? throw new InvalidOperationException("未找到 yt-dlp");
            var jarIdx = cmdJar.IndexOf("--cookies");
            Check("任务行 Cookie 生成 --cookies 参数", jarIdx >= 0, string.Join(" ", cmdJar));
            var jarPath = jarIdx >= 0 && jarIdx + 1 < cmdJar.Count ? cmdJar[jarIdx + 1] : "";
            Check("cookiejar 文件真的落盘", File.Exists(jarPath), jarPath);
            Check("cookiejar 位于程序私有 cookie 目录",
                  jarPath.StartsWith(CookieJar.Dir, StringComparison.OrdinalIgnoreCase), jarPath);
            Check("生成 cookiejar 后不再传 header Cookie", !HasHeader(cmdJar, "Cookie:"));
            Check("生成 cookiejar 后其它请求头照旧传入", HasHeader(cmdJar, "Referer: http://r"));

            var jarText = File.Exists(jarPath) ? File.ReadAllText(jarPath) : "";
            Check("cookiejar 为 Netscape 格式", jarText.StartsWith("# Netscape HTTP Cookie File"), jarText[..Math.Min(40, jarText.Length)]);
            Check("cookiejar 含请求主机", jarText.Contains("vip.example.com"));
            Check("cookiejar 含可注册父域（前导点，覆盖分片 CDN 子域）",
                  jarText.Contains("\t.example.com\t") || jarText.Contains(".example.com"));
            Check("cookiejar 含全部 Cookie 名", jarText.Contains("\tsid\t") && jarText.Contains("\ttoken\t"));
            Check("cookiejar 含全部 Cookie 值", jarText.Contains("abc") && jarText.Contains("xyz"));
            Check("https 地址的 Cookie 标记 secure", jarText.Split('\n').Any(l => l.Contains(".example.com") && l.Contains("\tTRUE\t")));

            // 同域名 + 同 Cookie 复用同一个文件：重复任务不会把目录堆满
            var again = CookieJar.Write(vipUrl, "sid=abc; token=xyz");
            Check("相同 Cookie 命中同一个 cookiejar 文件", again == jarPath, $"{again} vs {jarPath}");
            Check("不同 Cookie 生成不同 cookiejar",
                  CookieJar.Write(vipUrl, "sid=abc") != jarPath);

            // 任务行没 Cookie：不凭空造 --cookies，也不能去读浏览器
            var cmdNoCookie = BuildYtDlp(eng, vipUrl, "剧集", opt, ["Referer: http://r"])
                              ?? throw new InvalidOperationException("未找到 yt-dlp");
            Check("任务行无 Cookie 时不带 --cookies", !cmdNoCookie.Contains("--cookies"));
            Check("任务行无 Cookie 时不带 --cookies-from-browser",
                  !cmdNoCookie.Contains("--cookies-from-browser"));

            // Cookie 值解析不出键值对（只有名字没有等号）时退回请求头，而不是写坏 cookiejar
            var cmdBadCookie = BuildYtDlp(eng, vipUrl, "剧集", opt, ["Cookie: garbage"])
                               ?? throw new InvalidOperationException("未找到 yt-dlp");
            Check("Cookie 无法解析时退回请求头",
                  !cmdBadCookie.Contains("--cookies") && HasHeader(cmdBadCookie, "Cookie: garbage"),
                  string.Join(" ", cmdBadCookie));

            // 清理：任务结束即删，凭据不该长期留盘
            CookieJar.Remove(jarPath);
            Check("cookiejar 可被单独删除", !File.Exists(jarPath));
            CookieJar.CleanAll();
            Check("CleanAll 清空整个 cookie 目录",
                  !Directory.Exists(CookieJar.Dir) || Directory.GetFiles(CookieJar.Dir, "*.txt").Length == 0);
        }
        finally
        {
            Environment.SetEnvironmentVariable("APPDATA", oldAppData);
            try { Directory.Delete(cookieRoot, true); } catch { }
        }

        // ---- 中文诊断建议 ----
        var tips = Engine.DiagnoseYtDlpError("ERROR: Data must be padded to 16 byte boundary in CBC mode");
        Check("CBC 错误产出诊断建议", tips.Count > 0);
        Check("CBC 诊断指引到任务行补 Cookie", tips.Any(t => t.Contains("任务行") && t.Contains("Cookie")));
        Check("CBC 诊断不再提 Cookie 文件 / 浏览器 Cookie",
              !tips.Any(t => t.Contains("Cookie 文件") || t.Contains("cookie 文件") || t.Contains("浏览器 Cookie")));
        Check("CBC 诊断提到 N_m3u8DL-RE", tips.Any(t => t.Contains("N_m3u8DL-RE")));
        // 归因必须落在「播放地址的时效签名过期」上，而不是 Cookie 作用域
        Check("CBC 诊断指出签名过期", tips.Any(t => t.Contains("签名过期")));
        Check("CBC 诊断给出重新获取播放地址的建议", tips.Any(t => t.Contains("重新获取播放地址")));
        Check("CBC 诊断不含 Cookie 域名作用域的错误归因",
              !tips.Any(t => t.Contains("限定在") || t.Contains("CDN 侧拿不到")));
        var tips2 = Engine.DiagnoseYtDlpError("Please consider loading cookies from a file or browser instead.");
        Check("cookie 警告产出诊断建议", tips2.Count > 0);
        Check("cookie 警告被标注为通用弃用警告",
              tips2.Any(t => t.Contains("通用弃用警告") || t.Contains("未必相关")));
        var tips3 = Engine.DiagnoseYtDlpError("ERROR: HTTP Error 403: Forbidden");
        Check("403 产出诊断建议", tips3.Any(t => t.Contains("403")));
        var tipsExp = Engine.DiagnoseYtDlpError("ERROR: HTTP Error 403: Forbidden: expired");
        Check("403 expired 产出签名过期诊断", tipsExp.Any(t => t.Contains("签名过期")));
        Check("403 expired 产出重新获取播放地址建议", tipsExp.Any(t => t.Contains("重新获取播放地址")));
        var tips4 = Engine.DiagnoseYtDlpError("ERROR: Unable to download webpage");
        Check("网页解析失败产出诊断建议", tips4.Any(t => t.Contains("Referer")));
        var tips5 = Engine.DiagnoseYtDlpError("ERROR: failed to load cookies");
        Check("Cookie 读取失败产出诊断建议", tips5.Any(t => t.Contains("任务行") && t.Contains("Cookie")));
        Check("空错误不产出建议", Engine.DiagnoseYtDlpError("").Count == 0);
        // 证书过期与播放地址签名无关，不能被说成"签名过期"
        var tipsCert = Engine.DiagnoseYtDlpError("ERROR: SSL: certificate verify failed: certificate has expired");
        Check("证书过期不被误判为签名过期", !tipsCert.Any(t => t.Contains("签名过期")));

        // ---- 签名过期判定：只有播放地址签名过期才该重拉播放列表 ----
        Check("CBC 报错判定为签名过期",
              Engine.IsPlaylistSignatureExpired("ERROR: Data must be padded to 16 byte boundary in CBC mode"));
        Check("403 Forbidden: expired 判定为签名过期",
              Engine.IsPlaylistSignatureExpired("ERROR: 403 Forbidden: expired"));
        Check("HTTP 403 + expired 判定为签名过期",
              Engine.IsPlaylistSignatureExpired("ERROR: HTTP Error 403: expired"));
        Check("普通 403 不算签名过期",
              !Engine.IsPlaylistSignatureExpired("ERROR: HTTP Error 403: Forbidden"));
        Check("无关错误不算签名过期",
              !Engine.IsPlaylistSignatureExpired("ERROR: unable to download video data: HTTP Error 404: Not Found"));
        Check("证书过期不算播放地址签名过期",
              !Engine.IsPlaylistSignatureExpired("ERROR: SSL: certificate verify failed: certificate has expired"));
        Check("空错误不算签名过期", !Engine.IsPlaylistSignatureExpired(""));

        // ---- 降级判定：只对 Cookie / 解密 / 403 类失败降级 ----
        Check("CBC 错误触发降级", Engine.IsCookieOrDecryptFailure("ERROR: Data must be padded to 16 byte boundary in CBC mode"));
        Check("403 触发降级", Engine.IsCookieOrDecryptFailure("ERROR: HTTP Error 403: Forbidden"));
        Check("Forbidden 触发降级", Engine.IsCookieOrDecryptFailure("ERROR: Forbidden"));
        Check("无关错误不触发降级", !Engine.IsCookieOrDecryptFailure("ERROR: unable to download video data: HTTP Error 404: Not Found"));
        Check("普通错误不触发降级", !Engine.IsCookieOrDecryptFailure("ERROR: ffmpeg not found"));
        Check("空错误不触发降级", !Engine.IsCookieOrDecryptFailure(""));
        // 只有 cookie 作用域提示、没有硬证据时不该降级（该提示每次用 header Cookie 都会出现）
        Check("cookie 作用域提示 + 无关错误不触发降级",
              !Engine.IsCookieOrDecryptFailure("ERROR: ffmpeg not found", cookieScopeWarn: true));
        Check("cookie 作用域提示 + 网页失败触发降级",
              Engine.IsCookieOrDecryptFailure("ERROR: unable to download webpage", cookieScopeWarn: true));
    }

    /// <summary>命令行里是否存在 --add-header 后跟指定前缀的请求头。</summary>
    static bool HasHeader(List<string> cmd, string prefix)
    {
        for (var i = 0; i < cmd.Count - 1; i++)
            if (cmd[i] == "--add-header" &&
                cmd[i + 1].StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    /// <summary>命令行里是否存在 --flag value 这一对。</summary>
    static bool HasArg(List<string> cmd, string flag, string value)
    {
        for (var i = 0; i < cmd.Count - 1; i++)
            if (cmd[i] == flag && cmd[i + 1] == value) return true;
        return false;
    }

    static List<string>? BuildYtDlp(Engine eng, string url, string name, Opt o,
                                   List<string> headers, bool impersonate = true)
    {
        var m = typeof(Engine).GetMethod("BuildYtDlpCmd", BindingFlags.Instance | BindingFlags.NonPublic);
        return (List<string>?)m!.Invoke(eng, new object?[] { url, name, o, headers, impersonate ? "chrome" : null });
    }

    // ============================================================
    // 3) 界面布局（新增的 Cookie 控件不能被裁切）
    // ============================================================
    static void LayoutTests()
    {
        var logs = new List<string>();
        var dir = Path.Combine(Path.GetTempPath(), "m3u8dl_layout_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var appdata = Path.Combine(dir, "appdata");
        Directory.CreateDirectory(Path.Combine(appdata, "NM3U8DL_GUI"));
        var oldAppData = Environment.GetEnvironmentVariable("APPDATA");
        Environment.SetEnvironmentVariable("APPDATA", appdata);
        // 依赖状态点那组断言的前提是「设置里已配好 RE 路径」。临时 APPDATA 里没有 settings.json，
        // 空配置下 txtExe 会退化成 DetectReExecutable()，断言就变成「本机装没装 RE」的环境依赖。
        // 这里先塞一份指向确定存在文件的设置，把前提固定下来。
        var seededRe = Environment.ProcessPath!;
        File.WriteAllText(
            Path.Combine(appdata, "NM3U8DL_GUI", "settings.json"),
            "{\"executable\":" + System.Text.Json.JsonSerializer.Serialize(seededRe) + "}",
            new System.Text.UTF8Encoding(false));
        try
        {
            using var f = new MainForm();
            f.Show();
            Application.DoEvents();
            ForceDesignSize(f);

            // ---- 设置浮层：五组（通用 / 下载选项 / 性能设置 / RE 引擎 / yt-dlp 引擎）----
            // 下载选项与性能设置原本在左栏，现在整体并入浮层并排摆一行；左栏只剩剧集队列。
            // 浮层平时隐藏，Visible=false 会让所有子控件也读成不可见，所以先打开再校验。
            Call(f, "OpenSettings");
            Application.DoEvents();

            var optGroup = GetField(f, "optGroup") as GroupBox;
            Check("通用设置分组存在", optGroup is not null && optGroup.Text == "通用设置",
                  optGroup?.Text ?? "(null)");

            var root = optGroup?.Parent;
            // 下载选项与性能设置并排（Top 相同），只按 Top 排会拿到不确定的次序，必须再按 Left 兜底
            var groups = root?.Controls.OfType<GroupBox>()
                              .OrderBy(g => g.Top).ThenBy(g => g.Left).ToList() ?? [];
            // 分组数从 5 涨到 7：本轮把「内置浏览器（脚本 / 去广告）」与「MCP 调试服务」
            // 也做成了独立分组 —— 它们各有自己的开关与状态，混进「通用设置」会找不到。
            Check("设置浮层恰好七个分组", groups.Count == 7,
                  string.Join(" | ", groups.Select(g => g.Text)));
            Check("分组顺序为 通用 → 下载选项 → 性能设置 → RE → yt-dlp → 浏览器 → MCP",
                  groups.Count == 7 &&
                  groups[0].Text == "通用设置" &&
                  groups[1].Text == "下载选项" &&
                  groups[2].Text == "性能设置" &&
                  groups[3].Text.StartsWith("RE 引擎设置") &&
                  groups[4].Text == "yt-dlp 引擎设置" &&
                  groups[5].Text.StartsWith("内置浏览器") &&
                  groups[6].Text.StartsWith("MCP 调试服务"),
                  string.Join(" | ", groups.Select(g => g.Text)));

            // ---- 设置页「内置浏览器」栏：位置连续 + 含主页输入框 ----
            // 回归：删掉中间一个组后没把坐标收回来，「内置浏览器」被排到 y=710，
            // 而 yt-dlp 组底部在 596 —— 中间空出一条 114px 白带，看着像内容丢了。
            if (groups.Count >= 7)
            {
                var gWeb = groups[5];
                var gMcp = groups[6];
                Check("内置浏览器组紧接 yt-dlp 组（间距 4px）",
                      gWeb.Top - (groups[4].Top + groups[4].Height) == 4,
                      $"gap={gWeb.Top - (groups[4].Top + groups[4].Height)}");
                Check("MCP 组紧接内置浏览器组（间距 4px）",
                      gMcp.Top - (gWeb.Top + gWeb.Height) == 4,
                      $"gap={gMcp.Top - (gWeb.Top + gWeb.Height)}");
                var txtHomeBox = (TextBox)GetField(f, "txtHome");
                Check("内置浏览器组含主页输入框",
                      AllControls(gWeb).OfType<TextBox>().Contains(txtHomeBox));
                Check("内置浏览器组含去广告开关",
                      AllControls(gWeb).OfType<CheckBox>().Any(c => c.Text.Contains("去广告")));
                Check("不再提供「自动运行站点爬取脚本」开关",
                      !AllControls(gWeb).OfType<CheckBox>().Any(c => c.Text.Contains("自动运行")));
                Check("内置浏览器组含「日志栏默认收起」开关",
                      AllControls(gWeb).OfType<CheckBox>().Any(c => c.Text.Contains("日志栏默认收起")));

                // 新开关放在去广告同一行的右半列：既不能压到左边那个，也不能顶出分组右边界
                var cbAd = AllControls(gWeb).OfType<CheckBox>().First(c => c.Text.Contains("去广告"));
                var cbLog = AllControls(gWeb).OfType<CheckBox>().First(c => c.Text.Contains("日志栏默认收起"));
                var rowWidth = cbLog.Parent?.ClientSize.Width ?? 0;
                Check("「日志栏默认收起」不压去广告、不顶出分组边界",
                      rowWidth <= 0 || (cbAd.Right <= cbLog.Left && cbLog.Right <= rowWidth),
                      $"ad.Right={cbAd.Right}, log=[{cbLog.Left},{cbLog.Right}], w={rowWidth}");
            }

            // 日志栏默认收起：默认不勾（保持原来的展开态）→ 勾上能持久化 → 另一实例读回
            {
                var toggles = (Dictionary<string, CheckBox>)GetField(f, "chk");
                Check("日志栏默认收起开关默认不勾（保持展开）", !toggles["webLogCollapsed"].Checked,
                      toggles["webLogCollapsed"].Checked.ToString());
                toggles["webLogCollapsed"].Checked = true;
                Call(f, "SaveSettings");
                using var reloadedLog = new MainForm();
                reloadedLog.Show();
                Application.DoEvents();
                var logBack = ((Dictionary<string, CheckBox>)GetField(reloadedLog, "chk"))["webLogCollapsed"].Checked;
                Check("日志栏默认收起能持久化并读回", logBack, logBack.ToString());
                toggles["webLogCollapsed"].Checked = false;
                Call(f, "SaveSettings");
            }

            // 主页设置：存盘后另一实例能原样读回（房子按钮跳的就是这个值）
            {
                var txtHomeBox = (TextBox)GetField(f, "txtHome");
                txtHomeBox.Text = "https://example.com/home";
                Call(f, "SaveSettings");
                using var reloadedHome = new MainForm();
                reloadedHome.Show();
                Application.DoEvents();
                var homeBack = ((TextBox)GetField(reloadedHome, "txtHome")).Text;
                Check("主页地址能持久化并读回", homeBack == "https://example.com/home", homeBack);
                txtHomeBox.Text = "";
                Call(f, "SaveSettings");

                // 老存档里 homeUrl 是空串（这轮之前还没有默认主页）——必须回落到默认 Google，
                // 否则升级上来的用户点房子按钮只会看到「还没设置主页」。
                using var fresh = new MainForm();
                fresh.Show();
                Application.DoEvents();
                var homeDefault = ((TextBox)GetField(fresh, "txtHome")).Text;
                Check("主页留空时回落到默认 Google 主页（.com.hk）",
                      homeDefault == "https://www.google.com.hk/", homeDefault);
            }

            // 前五组是核心配置，索引写死在前面的断言里；后面两组只校验存在与顺序
            if (groups.Count >= 5)
            {
                var gGeneral = groups[0];
                var gOpts = groups[1];
                var gPerf = groups[2];
                var gRe = groups[3];
                var gYt = groups[4];
                var txtWork = (TextBox)GetField(f, "txtWorkDir");
                var txtExeNow = (TextBox)GetField(f, "txtExe");
                var txtMuxBox = (TextBox)GetField(f, "txtMux");
                var cmbFinger = (ComboBox)GetField(f, "cmbFingerprint");

                string ChkText(GroupBox g) =>
                    string.Join(" ", AllControls(g).OfType<CheckBox>().Select(c => c.Text));

                // 通用：只有路径 + 全局行为
                Check("通用设置含保存目录与 RE 可执行路径",
                      AllControls(gGeneral).OfType<TextBox>().Contains(txtWork) &&
                      AllControls(gGeneral).OfType<TextBox>().Contains(txtExeNow));
                // 7 个：6 个全局行为 + 浏览器插件接收 + 下载完成后自动关机
                Check("通用设置含 7 个全局开关",
                      AllControls(gGeneral).OfType<CheckBox>().Count() == 7, ChkText(gGeneral));
                Check("通用设置含「下载完成后自动关机」且默认关闭",
                      AllControls(gGeneral).OfType<CheckBox>()
                          .Any(c => c.Text.Contains("自动关机") && !c.Checked),
                      ChkText(gGeneral));
                Check("通用设置不混入引擎专属开关",
                      !ChkText(gGeneral).Contains("分片并发") &&
                      !ChkText(gGeneral).Contains("边下边看"),
                      ChkText(gGeneral));

                // 下载选项：原左栏 5 个开关去掉「使用 yt-dlp」，剩 4 个；引擎开关已在工具栏
                Check("下载选项含 4 个开关",
                      AllControls(gOpts).OfType<CheckBox>().Count() == 4, ChkText(gOpts));
                Check("下载选项不再含 yt-dlp 引擎开关",
                      !ChkText(gOpts).Contains("yt-dlp"), ChkText(gOpts));
                Check("下载选项四类开关齐全",
                      ChkText(gOpts).Contains("跳过已下载成品") &&
                      ChkText(gOpts).Contains("并发下载音视频") &&
                      ChkText(gOpts).Contains("仅解析不下载") &&
                      ChkText(gOpts).Contains("失败自动重试"),
                      ChkText(gOpts));

                // 性能设置：6 行数值框（同时下载数 / 线程 / 重试 / 超时 / 限速 / 自动重试轮数）
                Check("性能设置含 6 个数值框",
                      AllControls(gPerf).OfType<NumericUpDown>().Count() == 6,
                      AllControls(gPerf).OfType<NumericUpDown>().Count().ToString());
                Check("性能设置与下载选项并排（同一行）", gOpts.Top == gPerf.Top,
                      $"{gOpts.Top} vs {gPerf.Top}");

                // RE：混流文件 + 7 个只在 RE 路径生效的开关
                Check("RE 引擎设置含混流文件路径",
                      AllControls(gRe).OfType<TextBox>().Contains(txtMuxBox));
                Check("RE 引擎设置含 7 个 RE 专属开关",
                      AllControls(gRe).OfType<CheckBox>().Count() == 7, ChkText(gRe));
                Check("RE 引擎设置标题标注生效条件", gRe.Text.Contains("yt-dlp"), gRe.Text);
                Check("RE 引擎设置不含展开/收起键",
                      !AllControls(gRe).OfType<LinkLabel>().Any(),
                      string.Join(",", AllControls(gRe).OfType<LinkLabel>().Select(l => l.Text)));

                // yt-dlp：指纹策略 + 3 个 yt-dlp 专属开关，且不再有 Cookie 输入
                Check("yt-dlp 引擎设置含指纹策略下拉",
                      AllControls(gYt).OfType<ComboBox>().Contains(cmbFinger));
                Check("yt-dlp 引擎设置含 3 个 yt-dlp 专属开关",
                      AllControls(gYt).OfType<CheckBox>().Count() == 3, ChkText(gYt));
                Check("yt-dlp 引擎设置不再有 Cookie 输入框",
                      !AllControls(gYt).OfType<TextBox>().Any());
                Check("指纹下拉给出三种策略",
                      cmbFinger.Items.Count == 3 &&
                      cmbFinger.Items[0]!.ToString()!.Contains("自动") &&
                      cmbFinger.Items[1]!.ToString()!.Contains("Chrome") &&
                      cmbFinger.Items[2]!.ToString()!.Contains("关闭"),
                      string.Join(" | ", cmbFinger.Items.Cast<object>()));

                // 分组之间不许叠压，最后一组必须落在内容区内（否则最后一行被裁掉）。
                // 下载选项与性能设置是并排的（Top 相同），逐对比 Bottom 会误判成重叠，
                // 所以按「排」比较：同一排只取最小 Top，跟上一排的最大 Bottom 比。
                var rowsOfGroups = groups.GroupBy(g => g.Top).OrderBy(r => r.Key).ToList();
                for (var i = 1; i < rowsOfGroups.Count; i++)
                {
                    var prevBottom = rowsOfGroups[i - 1].Max(g => g.Bottom);
                    var curTop = rowsOfGroups[i].Min(g => g.Top);
                    Check($"第 {i + 1} 排分组与上一排不重叠", curTop >= prevBottom,
                          $"{prevBottom} -> {curTop}");
                }
                Check("最后一排分组未越出内容区",
                      rowsOfGroups[^1].Max(g => g.Bottom) <= root!.Height,
                      $"bottom={rowsOfGroups[^1].Max(g => g.Bottom)} host={root.Height}");

                // 每个控件都要完整落在所属分组可视范围内
                foreach (var g in groups)
                {
                    var area = g.RectangleToScreen(g.DisplayRectangle);
                    var clipped = AllControls(g)
                        .Where(c => c is TextBox or ComboBox or CheckBox or Button)
                        .Where(c => c.Visible && c.Parent is not null &&
                                    !area.Contains(c.Parent.RectangleToScreen(c.Bounds)))
                        .Select(c => c.Text)
                        .ToList();
                    Check($"「{g.Text}」内控件未被裁切", clipped.Count == 0, string.Join(",", clipped));
                }
            }

            // Cookie 不再是设置项：窗体里不该再有 Cookie 相关控件或字段
            var cookieCtl = AllControls(f)
                .Where(c => c.Name.Contains("ookie", StringComparison.OrdinalIgnoreCase) ||
                            c.Text.Contains("cookies.txt", StringComparison.OrdinalIgnoreCase) ||
                            c.Text.Contains("Cookie 文件", StringComparison.OrdinalIgnoreCase))
                .ToList();
            Check("界面已无 Cookie 相关控件", cookieCtl.Count == 0,
                  string.Join(",", cookieCtl.Select(c => c.GetType().Name + ":" + c.Name + "/" + c.Text)));
            var cookieFields = typeof(MainForm)
                .GetFields(BindingFlags.Instance | BindingFlags.NonPublic)
                .Select(x => x.Name)
                .Where(n => n.Contains("ookie", StringComparison.OrdinalIgnoreCase))
                .ToList();
            Check("MainForm 已无 Cookie 字段", cookieFields.Count == 0, string.Join(",", cookieFields));

            // ---- 指纹策略 → 快照 ----
            // Call 返回 object?，强转必须是 Opt? —— 反射拿不到时会返回 null，
            // 用 ?. 取值会让断言自然失败并打印 "null"，而不是在取值时 NRE。
            var cmbFp = (ComboBox)GetField(f, "cmbFingerprint");
            cmbFp.SelectedIndex = 0;
            var optSnap = (Opt?)Call(f, "Snapshot");
            Check("指纹策略默认/自动 → Auto", optSnap?.Impersonate == ImpersonateMode.Auto,
                  optSnap?.Impersonate.ToString());
            cmbFp.SelectedIndex = 1;
            optSnap = (Opt?)Call(f, "Snapshot");
            Check("指纹策略选「固定 Chrome」→ Chrome", optSnap?.Impersonate == ImpersonateMode.Chrome,
                  optSnap?.Impersonate.ToString());
            cmbFp.SelectedIndex = 2;
            optSnap = (Opt?)Call(f, "Snapshot");
            Check("指纹策略选「关闭」→ Off", optSnap?.Impersonate == ImpersonateMode.Off,
                  optSnap?.Impersonate.ToString());
            cmbFp.SelectedIndex = 0;

            // ---- 详细日志：界面只留结论，原始输出落到「详细日志」文件 ----
            var txtLog = (RichTextBox)GetField(f, "txtLog");
            var logCardLinks = AllControls(f).OfType<LinkLabel>()
                .Where(l => l.Text.Contains("详细日志")).ToList();
            Check("日志卡右上角有「详细日志」入口", logCardLinks.Count == 1,
                  logCardLinks.Count.ToString());
            if (logCardLinks.Count == 1)
            {
                var lk = logCardLinks[0];
                var cardHeader = lk.Parent;
                Check("「详细日志」入口位于日志卡标题行",
                      cardHeader is not null && cardHeader.Dock == DockStyle.Top,
                      cardHeader?.Dock.ToString() ?? "(null)");
                Check("「详细日志」入口位于标题行右侧",
                      cardHeader is not null && lk.Left > cardHeader.Width / 2,
                      cardHeader is null ? "(null)" : $"left={lk.Left} width={cardHeader.Width}");
            }

            var before = txtLog.Text;
            Call(f, "AppendDetail", "[yt-dlp] fragment 37 of 92 downloaded");
            Application.DoEvents();
            Check("详细日志内容不进界面日志框", txtLog.Text == before,
                  txtLog.Text.Length > 40 ? txtLog.Text[^40..] : txtLog.Text);
            var runLogObj = GetField(f, "runLog");
            var logFile = runLogObj?.GetType().GetProperty("FilePath")?.GetValue(runLogObj) as string;
            Check("详细日志写入独立文件", !string.IsNullOrEmpty(logFile) && File.Exists(logFile),
                  logFile ?? "(null)");
            Check("详细日志文件里能读到原始行",
                  logFile is not null && File.Exists(logFile) &&
                  ReadShared(logFile).Contains("fragment 37 of 92"), logFile ?? "(null)");
            // 日志文件必须允许外部同时读：下载还在跑的时候用户点「详细日志」也要能打开
            try
            {
                using var fs = new FileStream(logFile!, FileMode.Open, FileAccess.Read,
                                              FileShare.ReadWrite | FileShare.Delete);
                Check("运行中的日志文件可被外部读取", fs.Length > 0, fs.Length.ToString());
            }
            catch (IOException e)
            {
                Check("运行中的日志文件可被外部读取", false, e.Message);
            }

            Call(f, "CloseSettings");
            Application.DoEvents();

            // ---- 「失败自动重试」：轮数框落在性能设置分组内 + 0 能被持久化 ----
            var nudAuto = (NumericUpDown)GetField(f, "nudAutoRetry");
            var perfGroup = nudAuto.Parent?.Parent as GroupBox;
            Check("自动重试轮数框位于性能设置分组内",
                  perfGroup is not null && perfGroup.Text == "性能设置", perfGroup?.Text ?? "(null)");
            if (perfGroup is not null)
            {
                var area = perfGroup.RectangleToScreen(perfGroup.DisplayRectangle);
                var ctl = nudAuto.Parent!.RectangleToScreen(nudAuto.Bounds);
                Check("自动重试轮数框在分组可视范围内", area.Contains(ctl), $"ctl={ctl} area={area}");
            }
            Check("自动重试轮数范围为 0..5", nudAuto.Minimum == 0 && nudAuto.Maximum == 5,
                  $"{nudAuto.Minimum}..{nudAuto.Maximum}");
            Check("失败自动重试开关已创建",
                  ((Dictionary<string, CheckBox>)GetField(f, "chk")).ContainsKey("autoRetryFailed"));

            // 0 = 关闭是有效值：SetNud 把 ≤0 一律当缺省值，所以载入路径不能复用它，这里锁死行为
            foreach (var v in new decimal[] { 0, 4 })
            {
                SetNud(f, "nudAutoRetry", v);
                Call(f, "SaveSettings");
                using var reloaded = new MainForm();
                reloaded.Show();
                Application.DoEvents();
                var back = ((NumericUpDown)GetField(reloaded, "nudAutoRetry")).Value;
                Check($"自动重试轮数 {v} 能持久化并原样读回", back == v, back.ToString());
            }

            // ---- 右下角依赖状态点：刷新时机 / 视觉顺序 / 基线对齐 ----
            var txtExeBox = (TextBox)GetField(f, "txtExe");
            var dotRe = (Label)GetField(f, "dotRe");

            // 回归：BuildUi 尾部的 RefreshDependencyDots() 跑在 LoadSettings 之前，
            // 那时 txtExe 还是空串 → 右下角会一直显示灰色「RE 不可用」，即使路径已探测到。
            var exePath = txtExeBox.Text.Trim();
            Check("RE 路径已填充", exePath.Length > 0, exePath);
            Check("RE 状态点与路径实际存在性一致",
                  (dotRe.ForeColor == Theme.DotOn) == File.Exists(exePath),
                  $"dot={dotRe.ForeColor} exists={File.Exists(exePath)}");

            // 用户手选/清空 RE 路径后，状态点必须立刻跟随
            var exeBackup = txtExeBox.Text;
            txtExeBox.Text = Path.Combine(dir, "definitely-missing.exe");
            Application.DoEvents();
            Check("RE 路径失效后状态点变灰", dotRe.ForeColor == Theme.DotOff, dotRe.ForeColor.ToString());
            txtExeBox.Text = exeBackup;
            Application.DoEvents();
            Check("RE 路径恢复后状态点重新变绿",
                  (dotRe.ForeColor == Theme.DotOn) == File.Exists(exeBackup), dotRe.ForeColor.ToString());

            // 视觉顺序：流布局是 RightToLeft，先添加的排最右，写反了就成了 yt-dlp → RE → FFmpeg
            var depFlow = dotRe.Parent!.Parent!;
            string[] visualOrder = depFlow.Controls.Cast<Control>()
                .OrderBy(c => c.Left)
                .Select(c => c.Controls.Cast<Control>().OfType<Label>().Last(l => l.Text != "●").Text)
                .ToArray();
            Check("依赖状态点视觉顺序为 FFmpeg → N_m3u8DL-RE → yt-dlp",
                  visualOrder.SequenceEqual(["FFmpeg", "N_m3u8DL-RE", "yt-dlp"]),
                  string.Join(" | ", visualOrder));

            // 11pt 的「●」曾比 8pt 文字高出 2px，肉眼可见不齐
            foreach (var chip in depFlow.Controls.Cast<Control>())
            {
                var dot = chip.Controls.Cast<Control>().OfType<Label>().First(l => l.Text == "●");
                var lbl = chip.Controls.Cast<Control>().OfType<Label>().Last(l => l.Text != "●");
                var dr = dot.RectangleToScreen(dot.Bounds);
                var lr = lbl.RectangleToScreen(lbl.Bounds);
                var delta = dr.Top + dr.Height / 2 - (lr.Top + lr.Height / 2);
                Check($"圆点与文字「{lbl.Text}」垂直居中对齐", delta == 0, $"Δ={delta}");
            }

            // ---- 状态栏左侧文案：启动时也必须反映已载入的任务数 ----
            // 回归：初始 Text 写死「就绪」，而唯一会更新的 AddTask 只在 batchRunning 时刷新，
            // 于是正常启动永远只显示「就绪」两个字。
            // 2026-12-13 第二轮：底栏文字改成「当前页决定」—— 浏览器页显示浏览器状态、
            // 下载页显示队列状态，所以这里核的是队列那一路（QueueStatusForTest）。
            var lblStatus = (Label)GetField(f, "lblStatus");
            Check("启动后队列状态是「就绪 · 共 0 个任务」",
                  ((string)GetProp(f, "QueueStatusForTest")!) == "就绪 · 共 0 个任务",
                  (string)GetProp(f, "QueueStatusForTest")!);
            Check("启动后底栏有状态文案（队列 或 浏览器）",
                  lblStatus.Text.Contains("共 0 个任务") || lblStatus.Text.Contains("内置浏览器就绪"),
                  lblStatus.Text);

            Call(f, "AddTask", "状态栏计数任务", "http://example.com/a.m3u8", "待下载", null, false);
            Call(f, "SaveTasks");
            using (var f2 = new MainForm())
            {
                f2.Show();
                Application.DoEvents();
                var queueText = (string)GetProp(f2, "QueueStatusForTest")!;
                Check("重启后状态栏反映已载入的任务数", queueText.Contains("共 1 个任务"), queueText);
            }

            // ---- 顶栏：设置入口必须在右上角，且顶栏本身真的挂到了窗体上 ----
            // 回归：topBar 构造完从未 Controls.Add，导致标题区、快捷键提示、
            // 右上角设置按钮全都不显示，用户只能在左栏找「更多设置 ▸」。
            var topBar = f.Controls.Cast<Control>().FirstOrDefault(c => c.Dock == DockStyle.Top);
            Check("顶栏已挂载到窗体", topBar is not null);
            if (topBar is not null)
            {
                // 顶栏高度必须与 MainForm.Layout.cs 的 topBarHeight 常量一致 ——
                // 两者一旦不同，ApplyProportionalLayout 算内容区高度就会差一截。
                Check("顶栏高度为 56（与 topBarHeight 常量一致）", topBar.Height == 56, topBar.Height.ToString());
                var gear = topBar.Controls.Cast<Control>()
                    .SelectMany(c => c.Controls.Cast<Control>().Prepend(c))
                    .OfType<Button>()
                    .FirstOrDefault(b => b.Text == "\uE713");
                Check("右上角存在齿轮设置按钮", gear is not null);
                if (gear is not null)
                {
                    var gs = gear.RectangleToScreen(gear.Bounds);
                    Check("齿轮按钮位于顶栏右侧",
                          gs.Left > topBar.Width / 2, $"gearLeft={gs.Left} barWidth={topBar.Width}");
                    Check("齿轮按钮可见且尺寸合理",
                          gear.Visible && gear.Width >= 32 && gear.Height >= 28,
                          $"{gear.Width}x{gear.Height} visible={gear.Visible}");

                    // 入口要真的能打开浮层，而不只是摆在那里
                    gear.PerformClick();
                    Application.DoEvents();
                    var overlay = (Control)GetField(f, "settingsOverlay");
                    Check("点击齿轮能打开设置浮层", overlay.Visible);
                    Call(f, "CloseSettings");
                    Application.DoEvents();
                    Check("关闭后设置浮层隐藏", !overlay.Visible);
                }
            }

            // 左栏的「更多设置 ▸」次级入口应已删除（入口唯一化）
            var staleLink = AllControls(f).OfType<LinkLabel>()
                .FirstOrDefault(l => l.Text.Contains("更多设置"));
            Check("左栏「更多设置」链接已移除", staleLink is null, staleLink?.Text ?? "(none)");

            // 「清空全部任务」曾经是左栏底部一个红色文字链接，已并入工具栏按钮流
            var staleClearLink = AllControls(f).OfType<LinkLabel>()
                .FirstOrDefault(l => l.Text.Contains("清空全部任务"));
            Check("左栏「清空全部任务」链接已移除", staleClearLink is null, staleClearLink?.Text ?? "(none)");

            // ---- 并发：状态栏与设置浮层双向同步，并立即作用于调度 ----
            var nudInline = (NumericUpDown)GetField(f, "nudConcInline");
            var nudConcBox = (NumericUpDown)GetField(f, "nudConc");
            Check("状态栏并发框已创建", nudInline is not null);
            Check("状态栏并发框在状态栏内可见",
                  nudInline!.Visible && nudInline.Parent is not null, nudInline.Parent?.GetType().Name ?? "");

            nudInline.Value = 6;
            Application.DoEvents();
            Check("状态栏改并发 → 设置里同步", nudConcBox.Value == 6, nudConcBox.Value.ToString());
            Check("状态栏改并发 → 调度上限同步",
                  (int)GetField(f, "concurrentLimit")! == 6,
                  GetField(f, "concurrentLimit")!.ToString()!);
            nudConcBox.Value = 2;
            Application.DoEvents();
            Check("设置改并发 → 状态栏同步", nudInline.Value == 2, nudInline.Value.ToString());
            Check("设置改并发 → 调度上限同步",
                  (int)GetField(f, "concurrentLimit")! == 2,
                  GetField(f, "concurrentLimit")!.ToString()!);

            // ---- 拖放入口：原「① 添加任务」卡片取消后，拖放改挂到队列表格与窗体本身 ----
            var gridBox = (DataGridView)GetField(f, "grid")!;
            Check("队列表格接受文件拖放", gridBox.AllowDrop);
            Check("窗体本身接受文件拖放", f.AllowDrop);
            var staleFields = typeof(MainForm).GetFields(BindingFlags.Instance | BindingFlags.NonPublic)
                .Select(x => x.Name).ToList();
            Check("「① 添加任务」卡片已取消",
                  !staleFields.Contains("dropZone") && !staleFields.Contains("manualInput"),
                  string.Join(",", staleFields.Where(n => n is "dropZone" or "manualInput")));

            // ---- 左栏：只剩剧集队列；下载选项与性能设置已整体并入设置浮层 ----
            var optsGroup = GetField(f, "optsGroup") as GroupBox;
            var perfGroupBox = GetField(f, "perfGroup") as GroupBox;
            var compatNow = (Control)GetField(f, "compatHost")!;
            Check("下载选项已并入设置浮层", optsGroup?.Parent == compatNow,
                  optsGroup?.Parent?.GetType().Name ?? "(null)");
            Check("性能设置已并入设置浮层", perfGroupBox?.Parent == compatNow,
                  perfGroupBox?.Parent?.GetType().Name ?? "(null)");
            Check("下载选项标题不再带序号", optsGroup?.Text == "下载选项", optsGroup?.Text ?? "(null)");
            Check("性能设置标题不再带序号", perfGroupBox?.Text == "性能设置",
                  perfGroupBox?.Text ?? "(null)");
            Check("下载选项与性能设置在浮层里并排",
                  optsGroup is not null && perfGroupBox is not null &&
                  optsGroup.Top == perfGroupBox.Top && optsGroup.Right <= perfGroupBox.Left,
                  $"{optsGroup?.Bounds} / {perfGroupBox?.Bounds}");

            // 左栏被剧集队列独占：seriesGrid 必须落在窗口左半边。
            // 注意用「窗口内相对坐标」而不是屏幕绝对坐标：窗口在屏幕上的位置随显示器 / 居中策略变化，
            // 拿 RectangleToScreen().Left 去比 ClientSize.Width / 2 只在窗口贴着 (0,0) 时才成立。
            var seriesNow = (DataGridView)GetField(f, "seriesGrid")!;
            var seriesInForm = f.PointToClient(seriesNow.PointToScreen(Point.Empty));
            Check("剧集队列占据左栏",
                  seriesInForm.X < f.ClientSize.Width / 2,
                  $"在窗内 {seriesInForm}，窗口 {f.ClientSize}");

            // ---- 浮层里两组卡片是绝对定位的固定尺寸，拉高窗口不能变（否则会撑破内容区）----
            float sc = f.DeviceDpi / 96f;
            var optChecks = optsGroup is null ? 0 : AllControls(optsGroup).OfType<CheckBox>().Count();
            Check("下载选项用 4 个复选框承载 4 个开关", optChecks == 4, optChecks.ToString());
            // 代理能力已整体移除：界面上不允许再残留任何与之相关的开关/文字
            var proxyGhosts = AllControls(f)
                .Where(c => c.Text.Contains("代理", StringComparison.Ordinal))
                .Select(c => $"{c.GetType().Name}:{c.Text}")
                .ToList();
            Check("界面不再出现「不使用系统代理」等代理选项", proxyGhosts.Count == 0,
                  string.Join(" | ", proxyGhosts));
            if (optsGroup is not null && perfGroupBox is not null)
            {
                var beforeOpts = optsGroup.Height;
                var beforePerf = perfGroupBox.Height;
                // 拉高 240px：卡片高度必须纹丝不动
                f.Height += 240;
                Application.DoEvents();
                Check("拉高窗口后下载选项卡片高度不变", optsGroup.Height == beforeOpts,
                      $"{beforeOpts} → {optsGroup.Height}");
                Check("拉高窗口后性能设置卡片高度不变", perfGroupBox.Height == beforePerf,
                      $"{beforePerf} → {perfGroupBox.Height}");
                f.Height -= 240;
                Application.DoEvents();
                // 两组在浮层里互不叠压
                Check("下载选项与性能设置不重叠", optsGroup.Right <= perfGroupBox.Left,
                      $"{optsGroup.Right} / {perfGroupBox.Left}");
            }

            // ---- 需求：性能设置 6 行标签与输入框严格对齐 ----
            var perfNames = new[] { "nudConc", "nudThreads", "nudRetry", "nudTimeout", "nudSpeed", "nudAutoRetry" };
            var perfNuds = perfNames.Select(n => (NumericUpDown)GetField(f, n)!).ToArray();
            var nudLefts = perfNuds.Select(n => n.Parent!.RectangleToScreen(n.Bounds).Left).Distinct().ToArray();
            Check("6 个性能输入框左边缘在同一条竖线上", nudLefts.Length == 1, string.Join(",", nudLefts));
            var nudWidths = perfNuds.Select(n => n.Width).Distinct().ToArray();
            Check("6 个性能输入框宽度一致", nudWidths.Length == 1, string.Join(",", nudWidths));
            var badRows = new List<string>();
            foreach (var n in perfNuds)
            {
                var tlp = (TableLayoutPanel)n.Parent!;
                var lbl = tlp.Controls.Cast<Control>().OfType<Label>()
                             .FirstOrDefault(l => tlp.GetRow(l) == tlp.GetRow(n));
                if (lbl is null) { badRows.Add($"{n.Name}:缺少标签"); continue; }
                // Bounds 是父容器坐标：必须用父容器的 RectangleToScreen 换算，
                // 直接用控件自己的 RectangleToScreen(Bounds) 会把控件自身偏移再加一遍（差值正好翻倍）。
                var lr = tlp.RectangleToScreen(lbl.Bounds);
                var nr = tlp.RectangleToScreen(n.Bounds);
                var delta = lr.Top + lr.Height / 2 - (nr.Top + nr.Height / 2);
                if (Math.Abs(delta) > 2) badRows.Add($"{lbl.Text}Δ={delta} lbl={lr} nud={nr}");
            }
            Check("性能设置 6 行标签与输入框垂直居中且不错行", badRows.Count == 0, string.Join(";", badRows));

            // ---- 需求：卡片圆角必须真裁出来（只画圆角路径时四角会留白色直角块）----
            foreach (var (name, g) in new (string, GroupBox?)[] { ("下载选项", optsGroup), ("性能设置", perfGroupBox) })
            {
                if (g is null) { Check($"{name}卡片已应用圆角 Region", false, "(null)"); continue; }
                var reg = g.Region;
                var cornerCut = reg is not null && !reg.IsVisible(new Point(1, 1));
                var edgeKept = reg is not null && reg.IsVisible(new Point(g.Width / 2, 2));
                Check($"{name}卡片已应用圆角 Region（四角被裁掉、边线保留）", cornerCut && edgeKept,
                      reg is null ? "(null)" : $"corner={!cornerCut} edgeKept={edgeKept}");
            }

            // ---- 需求：运行日志下方的 N_m3u8DL-RE 链接移除，链接语义并入底边依赖标签 ----
            var strayLinks = AllControls(f).OfType<LinkLabel>()
                                    .Where(l => l.Text.Contains("N_m3u8DL-RE")).ToList();
            Check("运行日志下方不再有 N_m3u8DL-RE 独立链接", strayLinks.Count == 0,
                  string.Join(",", strayLinks.Select(l => l.Text)));
            var reChipLabel = AllControls(f).OfType<Label>()
                                     .FirstOrDefault(l => l.Text == "N_m3u8DL-RE");
            Check("底边 N_m3u8DL-RE 是可点击的文字链接",
                  reChipLabel is not null && reChipLabel.Cursor == Cursors.Hand && reChipLabel.Font.Underline,
                  reChipLabel is null ? "(null)" : $"{reChipLabel.Cursor}/{reChipLabel.Font.Underline}");

            // ---- 工具栏：六个动作按钮同尺寸同顺序；主按钮「开始下载」停在工具栏最右 ----
            // 回归：「打开目录」原本是 96×32 的实心 Accent 孤块，比旁边 AutoSize 的
            // Ghost 按钮大一圈，还挡在主按钮该在的位置；「开始下载」则孤立地压左栏底部。
            var startBtn = (Button)GetField(f, "btnStart")!;
            // btnStart 现在嵌在 runRow（3 列：引擎开关 / 标签 / 按钮）里，比原来多一层：
            //   btnStart → runRow → startHost → toolBar
            // 仍然写「逐层找父控件」而不是硬编码层数，避免再包一层就全线失效。
            var startHost = startBtn.Parent?.Parent;          // runRow → startHost
            var bar = startHost?.Parent;                      // startHost → toolBar
            Check("开始下载按钮已移入工具栏", bar is not null && bar.Height == 44,
                  $"{startHost?.Parent?.GetType().Name} h={bar?.Height}");
            if (bar is not null)
            {
                var flow = bar.Controls.Cast<Control>().OfType<FlowLayoutPanel>().FirstOrDefault();
                var acts = flow is null ? new List<Button>() : flow.Controls.Cast<Button>().ToList();
                // 8 个：「清除缓存」上一轮从左栏设置区搬到了「清空全部任务」后面
                Check("工具栏动作按钮共 8 个", acts.Count == 8, acts.Count.ToString());
                Check("按钮顺序：粘贴/复制/重试/删除/定位/打开目录/清空/清除缓存",
                      string.Join("/", acts.Select(b => b.Text)) ==
                      "粘贴/复制选中/重试失败/删除选中/定位文件/打开目录/清空全部任务/清除缓存",
                      string.Join("/", acts.Select(b => b.Text)));
                // 需求：粘贴按钮必须排在「复制选中」之前
                if (acts.Count >= 2)
                    Check("「粘贴」排在「复制选中」之前",
                          acts[0].Text == "粘贴" && acts[1].Text == "复制选中",
                          $"{acts[0].Text}/{acts[1].Text}");

                // 宽度改成按文字实测（ButtonBase.PreferredSize 有 75px 假下限，会把「粘贴」这种
                // 短按钮撑得和长按钮一样宽）。所以只锁「高度一致」+「都容得下自己的文字」。
                var heights = acts.Select(b => b.Height).Distinct().ToList();
                Check("八个动作按钮高度一致", heights.Count == 1, string.Join(",", heights));
                var tooNarrow = acts
                    .Where(b => b.Width < TextRenderer.MeasureText(b.Text, b.Font).Width + (int)(8 * sc))
                    .Select(b => $"{b.Text}:{b.Width}")
                    .ToList();
                Check("八个动作按钮都容得下自己的文字", tooNarrow.Count == 0, string.Join(",", tooNarrow));
                if (acts.Count == 8)
                {
                    Check("「打开目录」不再比前面按钮大",
                          acts[4].Height == acts[3].Height &&
                          acts[4].Width <= acts[3].Width + (int)(8 * sc),
                          $"{acts[4].Width}x{acts[4].Height} vs {acts[3].Width}x{acts[3].Height}");
                    Check("「打开目录」与前面按钮同为浅色描边样式",
                          acts[4].BackColor == acts[3].BackColor &&
                          acts[4].ForeColor == acts[3].ForeColor && acts[4].Font.Size == acts[3].Font.Size,
                          $"{acts[4].BackColor}/{acts[4].ForeColor} vs {acts[3].BackColor}/{acts[3].ForeColor}");
                    // 「清空全部任务」已从左栏文字链接并入按钮流：同尺寸、危险色、与浏览类动作拉开间距
                    var clearAct = acts[6];
                    var normalGap = acts[4].Left - acts[3].Right;
                    Check("「清空全部任务」已并入按钮流",
                          clearAct.Text == "清空全部任务" && clearAct.AutoSize == false,
                          clearAct.Text);
                    Check("「清空全部任务」保留危险色",
                          clearAct.ForeColor == Theme.Danger, clearAct.ForeColor.ToString());
                    Check("「清空全部任务」与前一个按钮拉开间距",
                          clearAct.Left - acts[5].Right >= normalGap * 2,
                          $"{clearAct.Left - acts[5].Right}px (普通间距 {normalGap}px)");
                    // 「清除缓存」紧跟在「清空全部任务」后面，同属清理组（不是浏览组）
                    var purgeAct = acts[7];
                    Check("「清除缓存」紧跟在「清空全部任务」之后",
                          purgeAct.Text == "清除缓存" && purgeAct.ForeColor == Theme.Danger,
                          $"{purgeAct.Text}/{purgeAct.ForeColor}");
                }

                var centers = acts
                    .Select(b => b.Parent!.RectangleToScreen(b.Bounds).Top + b.Height / 2)
                    .ToList();
                centers.Add(startBtn.Parent!.RectangleToScreen(startBtn.Bounds).Top + startBtn.Height / 2);
                Check("开始下载与动作按钮中心线一致", centers.Distinct().Count() == 1, string.Join(",", centers));

                // 最小窗口宽度下七个按钮不能挤到「开始下载」身上
                flow!.PerformLayout();
                // 用实测宽度求和，不用 PreferredSize：后者带 75px 下限，会把「粘贴」算成 75 宽
                var need = flow.Controls.Cast<Control>().Sum(c => c.Width + c.Margin.Horizontal)
                           + (startHost?.Width ?? 0);
                // runner 的虚拟屏幕可能小于设计宽度（GitHub 托管机为 1024×768），主窗口会被系统
                // 压窄，此时逐像素比较没有意义。先按「实际宽度 + 与最小宽度的差量」还原设计可宽，
                // 守住设计约束；再在实际够宽时校验真实布局。最小窗口这轮从 1120 提到 1200。
                var designBar = bar.Width + Math.Max(0, 1200 - f.ClientSize.Width);
                Check("工具栏在 1200 最小宽度下容得下全部按钮",
                      need <= designBar, $"need={need} 设计可宽={designBar}");
                if (bar.Width >= need)
                    Check("按钮流未侵入主按钮区域",
                          flow.Right <= (startHost?.Left ?? 0),
                          $"flowRight={flow.Right} startLeft={startHost?.Left} toolBar={bar.Width}");
                else
                    Console.WriteLine($"  ⏭ 跳过「按钮流未侵入主按钮区域」：工具栏 {bar.Width}px < 所需 {need}px" +
                                      $"（屏幕 {Screen.PrimaryScreen!.Bounds.Width}px，窗口压不到 1200）");

                var host = startHost!;
                Check("开始下载贴在宿主面板右侧且不越界",
                      startBtn.Right <= host.ClientSize.Width && host.Right == bar.ClientSize.Width,
                      $"btn={startBtn.Bounds} host={host.Bounds} hostClient={host.ClientSize} bar={bar.ClientSize}");
                Check("开始下载不再位于左栏",
                      startBtn.RectangleToScreen(startBtn.Bounds).Left > f.ClientSize.Width / 2,
                      startBtn.RectangleToScreen(startBtn.Bounds).Left.ToString());
                Check("开始下载保留主色实心样式",
                      startBtn.BackColor == Theme.Accent && startBtn.ForeColor == Color.White,
                      $"{startBtn.BackColor}/{startBtn.ForeColor}");
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("APPDATA", oldAppData);
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    // ============================================================
    // 3.1b) 内置浏览器页的分栏比例（默认 / 全屏 / 缩回）
    // ============================================================

    /// <summary>
    /// 「网页 / 结果表」分栏在三态下必须是同一比例：刚打开、全屏、全屏缩回。
    /// 回归：ApplySplitter 曾拿 width/3 当左右最小宽 —— 1280 宽时下限 426/380 把目标
    /// 0.758×1280=970 压成 895（69.9%），1920 宽时才真按 75.8% 摆，缩回又变回 69.9%。
    /// </summary>
    static void BrowserSplitTests()
    {
        var appdata = Path.Combine(Path.GetTempPath(), "m3u8dl-split-" + Guid.NewGuid().ToString("N")[..8]);
        var old = Environment.GetEnvironmentVariable("APPDATA");
        Directory.CreateDirectory(appdata);
        Environment.SetEnvironmentVariable("APPDATA", appdata);
        try
        {
            using var f = new MainForm();
            f.Show();
            Application.DoEvents();
            // 首帧场景：窗口以「上次关窗的尺寸」启动（1200 是允许的最小客户区），
            // 切到浏览器页后不做任何缩放，直接读比例。
            // 回归：ApplySplitter 原先只在页面 OnSizeChanged 里跑，页面首次布局时宽度还是
            // 占位值，分隔条会停在 1/3（结果表反而更宽），要等用户拉一下窗口才纠正 ——
            // 就是「刚打开是反的，全屏一下才对」。
            f.ClientSize = new Size(1200, 720);
            Application.DoEvents();
            f.SelectPage(0);          // 懒创建浏览器页；测试里 AutoInitDefault=false，不会拉起 WebView2
            Application.DoEvents();

            var page = GetField(f, "browserPage");
            var split = GetField(page, "_split") as SplitContainer;
            Check("浏览器分栏：控件存在", split is not null);
            if (split is null) return;

            // 首帧就该是 76/24，不该等用户拉一下窗口才对
            var firstRatio = split.Width <= 0 ? 0 : (double)split.SplitterDistance / split.Width;
            Check("首帧：网页区就按 76% 摆（不用先拉窗口）",
                  Math.Abs(firstRatio - 0.758) < 0.02,
                  $"{split.SplitterDistance}/{split.Width} = {firstRatio:0.000}");

            // 记录一次比例 + 结果表实际宽度；ClientSize 会被 MinimumSize(1200) 兜住，读返回值为准
            (double ratio, int gridWidth) Measure(int w, int h)
            {
                f.ClientSize = new Size(w, h);
                Application.DoEvents();
                var width = split.Width;
                if (width <= 0) return (0, 0);
                return ((double)split.SplitterDistance / width, width - split.SplitterDistance - split.SplitterWidth);
            }

            var d = Measure(1280, 800);
            var wide = Measure(1400, 1050);
            var full = Measure(1920, 1040);
            var back = Measure(1280, 800);

            Check("默认窗口：网页区占 75.8%", Math.Abs(d.ratio - 0.758) < 0.02, $"{d.ratio:0.000}");

            // 1400×1050 是默认窗口：宽度多出来的 120px 只给左栏 20%（24px），
            // 其余 96px 全归结果表 —— 需求原话「宽度变化主要分给右边分栏」。
            var leftDelta = wide.ratio * (1280 + 120) - d.ratio * 1280;
            Check("1400：宽度增量主要给右侧结果表（左栏增量 ≤ 30%）",
                  leftDelta <= 120 * 0.30, $"左栏 +{leftDelta:0}px / 共 +120px");
            Check("1400：结果表 ≥ 390px（旧等比只有 339px）", wide.gridWidth >= 390, $"{wide.gridWidth}px");

            // 需求变更（最大化布局）：超过默认窗口后结果表宽度锁死，增量 100% 给网页 ——
            // 1920 时结果表应与 1400 时一样宽（±6px），网页区吃掉全部增量。
            Check("1920 全屏：结果表宽度保持默认窗口的值（不再变宽）",
                  Math.Abs(full.gridWidth - wide.gridWidth) <= 6,
                  $"1920 时 {full.gridWidth}px vs 1400 时 {wide.gridWidth}px");
            Check("1920 全屏：横向增量全部给网页区（左栏 ≥ 1500px）",
                  full.ratio * 1920 >= 1500, $"左栏 {full.ratio * 1920:0}px");
            Check("全屏缩回后比例复原（差 < 1%）",
                  Math.Abs(back.ratio - d.ratio) < 0.01, $"{d.ratio:0.000} vs {back.ratio:0.000}");
            Check("默认窗口：结果表不被挤没（≥240px）", d.gridWidth >= 240, $"{d.gridWidth}px");

            // 高度：基准尺寸下 日志 = 1/3；更高的窗口不再给日志加高度（需求：日志区保持原高度）
            Measure(1400, 1050);
            var pageCtl = page as Control;
            var barCtl = GetField(page, "_bar") as Control;
            var statusCtl = GetField(page, "_status") as Control;
            var logCtl = GetField(page, "_logPanel") as Control;
            if (pageCtl is null || barCtl is null || statusCtl is null || logCtl is null)
            {
                Check("日志条高度：控件就绪", false);
            }
            else
            {
                // 状态文字现在挂在日志条标题栏里（不再独占 26px 白条），
                // 可用高度 = 客户区 - 顶部工具条，日志条占 1/3。
                var avail = pageCtl.ClientSize.Height - barCtl.Height;
                var expect = (int)Math.Round(avail / 3.0);
                Check($"1400×1050：日志条占 1/3 高（≈{expect}px）",
                      Math.Abs(logCtl.Height - expect) <= 8, $"{logCtl.Height}px");

                // 需求 2026-12-13：结果列表底栏紧贴日志条 —— 中间不能再夹一条状态白带。
                // 判据：底栏下边缘 = 日志条上边缘（同一屏坐标），缝隙 ≤ 2px。
                var barPanel = GetField(page, "_barPanel") as Control;
                if (barPanel is not null)
                {
                    var barBottom = barPanel.PointToScreen(Point.Empty).Y + barPanel.Height;
                    var logTop = logCtl.PointToScreen(Point.Empty).Y;
                    Check("结果列表底栏紧贴日志条（缝隙 0~2px）", barBottom - logTop is >= -1 and <= 2,
                          $"{barBottom} → {logTop}");
                }
                else Check("结果列表底栏紧贴日志条（缝隙 0~2px）", false, "底栏控件缺失");

                var baseLogH = logCtl.Height;
                Measure(1400, 1400);   // 更高的窗口 = 最大化后的高度
                Check("更高的窗口：日志条高度不变（纵向增量给网页）",
                      Math.Abs(logCtl.Height - baseLogH) <= 4,
                      $"{logCtl.Height}px vs 基准 {baseLogH}px");
                Measure(1400, 1050);
            }

            // 底栏：全选 / 全不选 已按需求移到结果表右键菜单，底栏只剩「清空结果 + 提交下载」。
            // 这就必须保证：① 两个按钮都完整可见（不被裁）；② 顺序是清空在提交之前；
            // ③ 全选 / 全不选 在右键菜单里仍然能点到。
            var bar = GetField(page, "_barPanel") as Panel;
            var submit = GetField(page, "_submit") as Button;
            var clear = GetField(page, "_btnClear") as Button;
            if (bar is null || submit is null || clear is null)
            {
                Check("结果表底栏：控件就绪", false);
            }
            else
            {
                var flow = bar.Controls.OfType<FlowLayoutPanel>().FirstOrDefault(f => f.Dock == DockStyle.Right);
                int VisibleWidth() => flow is null ? 0
                    : flow.Controls.Cast<Control>().Where(c => c.Visible).Sum(c => c.Width);

                foreach (var (w, h) in new[] { (1280, 800), (1920, 1040), (1200, 720) })
                {
                    Measure(w, h);
                    Check($"{w}px：底栏按钮不被裁",
                          VisibleWidth() <= bar.Width, $"{VisibleWidth()} vs {bar.Width}");
                }

                Measure(1280, 800);
                Check("底栏只剩「清空结果 + 提交下载」", flow is { Controls.Count: 2 },
                      flow?.Controls.Count.ToString() ?? "null");
                Check("「清空结果」排在「提交下载」之前",
                      clear.Left < submit.Left, $"{clear.Left} vs {submit.Left}");

                var gridMenu = (GetField(page, "_grid") as DataGridView)?.ContextMenuStrip;
                var texts = gridMenu is null ? [] : gridMenu.Items.Cast<ToolStripItem>().Select(i => i.Text).ToList();
                Check("右键菜单里有全选 / 全不选",
                      texts.Contains("全选") && texts.Contains("全不选"), string.Join("|", texts));
                Check("右键菜单里有清空结果", texts.Contains("清空结果"), string.Join("|", texts));
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("APPDATA", old);
            try { Directory.Delete(appdata, true); } catch { }
        }
    }

    // ============================================================
    // 3.2) 队列鼠标操作 / 增删改 / 托盘（新需求回归）
    // ============================================================
    static void QueueOpsTests()
    {
        var dir = Path.Combine(Path.GetTempPath(), "m3u8dl_qops_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var appdata = Path.Combine(dir, "appdata");
        Directory.CreateDirectory(Path.Combine(appdata, "NM3U8DL_GUI"));
        var oldAppData = Environment.GetEnvironmentVariable("APPDATA");
        Environment.SetEnvironmentVariable("APPDATA", appdata);
        try
        {
            using var f = new MainForm();
            f.Show();
            Application.DoEvents();
            var grid = (DataGridView)GetField(f, "grid");
            for (var i = 1; i <= 3; i++)
                Call(f, "AddTask", $"任务{i}", $"http://x/{i}.m3u8", "待下载", null, false);
            Application.DoEvents();

            // ---- 右键：先选中光标所在行，再弹菜单（否则菜单动作会落到上一次选中的行）----
            grid.ClearSelection();
            grid.Rows[0].Selected = true;
            Application.DoEvents();
            // 必须按参数类型取重载：DataGridView 有两个 OnCellMouseDown，只按名字取会 AmbiguousMatch
            var onCellMouseDown = typeof(DataGridView).GetMethod(
                "OnCellMouseDown", BindingFlags.Instance | BindingFlags.NonPublic,
                null, [typeof(DataGridViewCellMouseEventArgs)], null)!;
            onCellMouseDown.Invoke(grid, [new DataGridViewCellMouseEventArgs(
                0, 2, 10, 10, new MouseEventArgs(MouseButtons.Right, 1, 0, 0, 0))]);
            Application.DoEvents();
            Check("右键点第 3 行 → 该行被选中", grid.Rows[2].Selected, string.Join(",", grid.SelectedRows.Cast<DataGridViewRow>().Select(r => r.Index)));
            Check("右键点未选中行 → 只保留一行选中", grid.SelectedRows.Count == 1, grid.SelectedRows.Count.ToString());

            // ---- 右键菜单包含下载软件该有的动作 ----
            var menu = grid.ContextMenuStrip;
            var items = menu is null ? [] : menu.Items.Cast<ToolStripItem>().Select(i => i.Text).ToList();
            foreach (var want in new[] { "打开文件", "打开所在文件夹", "复制链接", "重命名…", "粘贴任务",
                                         "导入任务文件…", "手动输入任务…", "上移", "下移", "删除选中任务", "清空全部任务" })
                Check($"右键菜单含「{want}」", items.Contains(want), string.Join("|", items));

            // ---- 上移 / 下移：模型与表格必须同步 ----
            Call(f, "MoveSelected", -1);
            Application.DoEvents();
            Check("上移后模型顺序正确",
                  string.Join(",", Queue(f).Select(t => t.Name)) == "任务1,任务3,任务2",
                  string.Join(",", Queue(f).Select(t => t.Name)));
            Check("上移后表格名称同步",
                  Convert.ToString(grid.Rows[1].Cells[0].Value) == "任务3",
                  Convert.ToString(grid.Rows[1].Cells[0].Value));
            Check("上移后选中行跟随任务",
                  grid.SelectedRows.Count == 1 && grid.SelectedRows[0].Index == 1,
                  string.Join(",", grid.SelectedRows.Cast<DataGridViewRow>().Select(r => r.Index)));

            // ---- 删除中间一条：剩下两条的名称/行号不能错位 ----
            grid.ClearSelection();
            grid.Rows[1].Selected = true;
            Call(f, "DeleteSelected");
            Application.DoEvents();
            Check("删除后模型只剩 2 条", Queue(f).Count == 2, Queue(f).Count.ToString());
            Check("删除后名称按顺序前进",
                  string.Join(",", Queue(f).Select(t => t.Name)) == "任务1,任务2",
                  string.Join(",", Queue(f).Select(t => t.Name)));
            Check("删除后表格行数与模型一致", grid.Rows.Count == Queue(f).Count,
                  $"{grid.Rows.Count}/{Queue(f).Count}");
            Check("删除后第 2 行仍是任务2",
                  Convert.ToString(grid.Rows[1].Cells[0].Value) == "任务2",
                  Convert.ToString(grid.Rows[1].Cells[0].Value));

            // ---- 任务 id 稳定：删除不影响其它任务的状态回写 ----
            var idOfTask2 = Queue(f)[1].Id;
            var task2 = Queue(f)[1];
            Call(f, "SetStatus", idOfTask2, "完成");
            Application.DoEvents();
            Check("按 id 回写状态落到正确的行",
                  Convert.ToString(grid.Rows[1].Cells[1].Value) == "完成",
                  Convert.ToString(grid.Rows[1].Cells[1].Value));
            Call(f, "SetStatus", 99999, "完成");
            Application.DoEvents();
            Check("已删除任务的 id 回写被安全丢弃",
                  Convert.ToString(grid.Rows[0].Cells[1].Value) == "待下载",
                  Convert.ToString(grid.Rows[0].Cells[1].Value));
            _ = task2;

            // ---- 托盘：默认开启「最小化到托盘」，最小化后窗口隐藏、托盘图标可见，能恢复 ----
            Check("默认为最小化到托盘",
                  ((Dictionary<string, CheckBox>)GetField(f, "chk"))["minimizeToTray"].Checked);
            f.WindowState = FormWindowState.Minimized;
            Application.DoEvents();
            Application.DoEvents();
            Check("最小化后窗口隐藏", !f.Visible, f.Visible.ToString());
            var tray = typeof(MainForm).GetField("tray", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(f);
            Check("最小化后已创建托盘图标", tray is NotifyIcon, tray?.GetType().Name ?? "(null)");
            Check("托盘图标可见", tray is NotifyIcon ni && ni.Visible);
            Call(f, "RestoreFromTray");
            Application.DoEvents();
            Check("从托盘恢复后窗口可见", f.Visible, f.Visible.ToString());
            Check("从托盘恢复后回到普通状态", f.WindowState == FormWindowState.Normal, f.WindowState.ToString());
        }
        finally
        {
            Environment.SetEnvironmentVariable("APPDATA", oldAppData);
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    // ============================================================
    // 3.5) 可执行文件探测（RE / FFmpeg）
    // ============================================================
    static void PathDetectTests()
    {
        var dir = Path.Combine(Path.GetTempPath(), "m3u8dl_probe_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var oldPath = Environment.GetEnvironmentVariable("PATH");
        try
        {
            File.WriteAllBytes(Path.Combine(dir, "ffmpeg.exe"), []);
            File.WriteAllBytes(Path.Combine(dir, "N_m3u8DL-RE.exe"), []);
            Environment.SetEnvironmentVariable("PATH", dir + ";" + oldPath);

            var t = typeof(MainForm);
            var onPath = t.GetMethod("OnPath", BindingFlags.Static | BindingFlags.NonPublic)!;
            Check("OnPath 能命中带扩展名的名字", (bool)onPath.Invoke(null, ["ffmpeg.exe"])!);
            // 回归：Windows 的 File.Exists 不做 PATHEXT 解析，传 "ffmpeg" 时必须自己补 .exe，
            // 否则 PATH 里明明有 ffmpeg.exe，开始下载时也会误报"未在系统 PATH 中找到 FFmpeg"
            Check("OnPath 对无扩展名的名字也能命中（ffmpeg 不再误报）",
                  (bool)onPath.Invoke(null, ["ffmpeg"])!);
            Check("PATH 里不存在的名字仍返回 false",
                  !(bool)onPath.Invoke(null, ["definitely-not-on-path-xyz"])!);

            var detect = t.GetMethod("DetectReExecutable", BindingFlags.Static | BindingFlags.NonPublic)!;
            var found = (string)detect.Invoke(null, null)!;
            Check("DetectReExecutable 能从 PATH 找到 RE",
                  found.Equals(Path.Combine(dir, "N_m3u8DL-RE.exe"), StringComparison.OrdinalIgnoreCase), found);

            // 注册表兜底：执行过程不能抛（只读真实注册表，命中与否都算通过）
            var inReg = t.GetMethod("FindInRegistryPath", BindingFlags.Static | BindingFlags.NonPublic)!;
            var regHit = inReg.Invoke(null, ["N_m3u8DL-RE.exe"]) as string;
            Check("注册表 PATH 探测可正常执行（不抛异常）",
                  regHit is null || File.Exists(regHit), regHit ?? "(未命中)");
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", oldPath);
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    // ============================================================
    // 4) 端到端
    // ============================================================
    static void E2ETests()
    {
        var work = Path.Combine(Path.GetTempPath(), "m3u8dl_e2e_" + Guid.NewGuid().ToString("N")[..8]);
        var bin = Path.Combine(work, "bin");
        Directory.CreateDirectory(bin);
        Directory.CreateDirectory(Path.Combine(work, "dl"));
        var fakeSrc = FindFakeExe();
        if (string.IsNullOrEmpty(fakeSrc) || !File.Exists(fakeSrc))
        {
            Check("找到假下载器", false, "未设置 FAKE_EXE，且仓库里没有已编译的 FakeDownloader.exe");
            return;
        }
        var ytExe = Path.Combine(bin, "yt-dlp.exe");
        var reExe = Path.Combine(bin, "N_m3u8DL-RE.exe");
        CopyFakeExe(fakeSrc, ytExe);
        CopyFakeExe(fakeSrc, reExe);

        Environment.SetEnvironmentVariable("PATH", bin + ";" + Environment.GetEnvironmentVariable("PATH"));
        Environment.SetEnvironmentVariable("APPDATA", Path.Combine(work, "appdata"));
        // 隔离目录必须先建好，否则 SaveTasks 写 tasks.json 时父目录不存在会失败，
        // 导致"已写入 tasks.json"断言与"重启恢复任务"场景连锁出错。
        Directory.CreateDirectory(Path.Combine(work, "appdata", "NM3U8DL_GUI"));

        try
        {
            // --- 场景 1：yt-dlp 正常下载 ---
            Environment.SetEnvironmentVariable("FAKE_MODE", "normal");
            using (var f = NewForm(Path.Combine(work, "dl")))
            {
                AddTask(f, "任务A", "http://x/a.m3u8");
                AddTask(f, "任务B", "http://x/b.m3u8");
                Start(f);
                WaitDone(f, 2);
                var st = Statuses(f);
                Check("yt-dlp 两个任务都完成", st.Count == 2 && st.All(s => s == "完成"), string.Join(",", st));
                Check("成品文件已生成",
                      File.Exists(Path.Combine(work, "dl", "任务A.mp4")) &&
                      File.Exists(Path.Combine(work, "dl", "任务B.mp4")));
                Check("日志含下载完成", Log(f).Contains("✅ 完成"), Tail(Log(f)));
                Check("进度到 100", Progress(f).All(p => p == 100), string.Join(",", Progress(f)));
            }

            // --- 场景 1.5：并发 3 + 5 个任务 → 每个任务只启动一次 ---
            // 旧调度在初始 pending 里只把「已出队」的任务标记为 submitted，紧接着的自动拾取把
            // 还堵在队列里的任务 4/5 又入队一次，日志出现两条相同命令，同一成品被两个进程同时写。
            Environment.SetEnvironmentVariable("FAKE_MODE", "normal");
            using (var f = NewForm(Path.Combine(work, "dl")))
            {
                SetNud(f, "nudConc", 3);
                var names = new[] { "并发A", "并发B", "并发C", "并发D", "并发E" };
                foreach (var n in names)
                    AddTask(f, n, $"http://x/{n}.m3u8");
                Start(f);
                WaitBatchFinished(f);
                var log = Log(f);
                for (var i = 0; i < names.Length; i++)
                    Check($"并发 3：任务 {i + 1} 只启动一次",
                          CountOf(log, $"▶ {names[i]}") == 1,
                          CountOf(log, $"▶ {names[i]}").ToString());
                Check("并发 3：初始 pending 不会被误判为新任务",
                      !log.Contains("➕ 新加入"), Tail(log));
                Check("并发 3：5 个任务全部完成",
                      Statuses(f).Count == 5 && Statuses(f).All(s => s == "完成"),
                      string.Join(",", Statuses(f)));
            }

            // --- 场景 1.6：跨域 Origin 在真实引擎命令里被移除 ---
            // 旧日志 5 个任务全部 KEY/首分片 403，复测同一 KEY：带 cloudfront Origin 403，去掉 200。
            Environment.SetEnvironmentVariable("FAKE_MODE", "normal");
            using (var f = NewForm(Path.Combine(work, "dl")))
            {
                var headers = new List<string>
                {
                    "Referer: https://page.example/watch/1",
                    "Origin: https://page.example",
                    "x-cdn-auth: abc",
                };
                Call(f, "AddTask", "跨域Origin", "http://media.example/a.m3u8", "待下载", headers, false);
                Start(f);
                WaitBatchFinished(f);
                var log = Log(f);
                Check("跨域 Origin：任务正常完成", Statuses(f).Single() == "完成",
                      string.Join(",", Statuses(f)));
                Check("跨域 Origin：日志写明移除原因",
                      log.Contains("Origin 属于播放页域名") && log.Contains("已移除该头"), Tail(log));
                Check("跨域 Origin：实际命令不再携带 Origin",
                      !log.Contains("-H \"Origin:", StringComparison.Ordinal) &&
                      CountOf(log, "▶ 跨域Origin") == 1,
                      Tail(log));
            }

            // --- 场景 2：成品已存在 → 跳过 ---
            Environment.SetEnvironmentVariable("FAKE_MODE", "normal");
            using (var f = NewForm(Path.Combine(work, "dl")))
            {
                File.WriteAllBytes(Path.Combine(work, "dl", "任务C.mp4"), new byte[2048]);
                var before = File.GetLastWriteTimeUtc(Path.Combine(work, "dl", "任务C.mp4"));
                AddTask(f, "任务C", "http://x/c.m3u8");
                Start(f);
                WaitDone(f, 1);
                Check("成品已存在被跳过", Statuses(f).Single() == "完成", string.Join(",", Statuses(f)));
                Check("日志说明跳过", Log(f).Contains("⏭ 跳过"), Tail(Log(f)));
                Check("成品文件未被重写",
                      File.GetLastWriteTimeUtc(Path.Combine(work, "dl", "任务C.mp4")) == before);
                // "成品已存在跳过" 不是失败，绝不能因此降级到 RE
                Check("跳过成品不触发降级", !Log(f).Contains("自动改用 N_m3u8DL-RE"), Tail(Log(f)));
            }

            // --- 场景 3：yt-dlp 合流失败（只留分离流） ---
            Environment.SetEnvironmentVariable("FAKE_MODE", "partial");
            using (var f = NewForm(Path.Combine(work, "dl")))
            {
                AddTask(f, "任务D", "http://x/d.m3u8");
                Start(f);
                WaitDone(f, 1);
                Check("合流失败判为失败", Statuses(f).Single() == "失败", string.Join(",", Statuses(f)));
                Check("提示 FFmpeg 缺失", Log(f).Contains("FFmpeg"), Tail(Log(f)));
                Check("分离流不算成品", !File.Exists(Path.Combine(work, "dl", "任务D.mp4")));
            }

            // --- 场景 4：impersonate 不支持 → 自动降级重试 ---
            Environment.SetEnvironmentVariable("FAKE_MODE", "imp");
            using (var f = NewForm(Path.Combine(work, "dl")))
            {
                AddTask(f, "任务E", "http://x/e.m3u8");
                Start(f);
                WaitDone(f, 1);
                Check("降级重试后成功", Statuses(f).Single() == "完成", string.Join(",", Statuses(f)));
                Check("日志说明降级", Log(f).Contains("不支持指纹"), Tail(Log(f)));
            }

            // --- 场景 4.5：下载成功但留下 .part → 完成后清理 ---
            Environment.SetEnvironmentVariable("FAKE_MODE", "normal");
            Environment.SetEnvironmentVariable("FAKE_LEAVE_PART", "1");
            using (var f = NewForm(Path.Combine(work, "dl")))
            {
                AddTask(f, "任务H", "http://x/h.m3u8");
                Start(f);
                WaitDone(f, 1);
                Check("成功任务判完成", Statuses(f).Single() == "完成", string.Join(",", Statuses(f)));
                Check("完成后清理自己的 .part",
                      !File.Exists(Path.Combine(work, "dl", "任务H.mp4.part")));
                Check("日志说明完成后清理", Log(f).Contains("已清理"), Tail(Log(f)));
            }
            Environment.SetEnvironmentVariable("FAKE_LEAVE_PART", null);

            // --- 场景 5：RE 引擎 ---
            Environment.SetEnvironmentVariable("FAKE_MODE", "normal");
            using (var f = NewForm(Path.Combine(work, "dl")))
            {
                SetChk(f, "useYtDlp", false);
                SetText(f, "txtExe", reExe);
                AddTask(f, "任务F", "http://x/f.m3u8");
                Start(f);
                WaitDone(f, 1);
                Check("RE 模式完成", Statuses(f).Single() == "完成", string.Join(",", Statuses(f)));
                Check("RE 成品已生成", File.Exists(Path.Combine(work, "dl", "任务F.mp4")));
                // 参数探测属于排查信息：只写详细日志，不进界面
                Check("RE 参数探测结果只写详细日志",
                      !Log(f).Contains("RE 参数表") && DetailLog(f).Contains("RE 参数表"),
                      Tail(Log(f)));
            }

            // --- 场景 6：RE 没有产出文件 → 失败 ---
            Environment.SetEnvironmentVariable("FAKE_MODE", "nofile");
            using (var f = NewForm(Path.Combine(work, "dl")))
            {
                SetChk(f, "useYtDlp", false);
                SetText(f, "txtExe", reExe);
                AddTask(f, "任务G", "http://x/g.m3u8");
                Start(f);
                WaitDone(f, 1);
                Check("无输出判为失败", Statuses(f).Single() == "失败", string.Join(",", Statuses(f)));
                Check("提示未检测到输出文件", Log(f).Contains("未检测到输出文件"), Tail(Log(f)));
            }

            // --- 场景 6.5：RE 被 CDN 按指纹拒绝（KEY/分片 403）→ 自动改用 yt-dlp 成功 ---
            // 2026-12-03 真实日志：同一 URL、同一组请求头，RE 全片 403，yt-dlp 带 impersonate 一次过。
            Environment.SetEnvironmentVariable("FAKE_MODE", "re403");
            using (var f = NewForm(Path.Combine(work, "dl")))
            {
                SetChk(f, "useYtDlp", false);
                SetText(f, "txtExe", reExe);
                AddTask(f, "任务G2", "http://x/g2.m3u8");
                Start(f);
                WaitDone(f, 1);
                Check("RE 403 → 自动切 yt-dlp 后完成",
                      Statuses(f).Single() == "完成", string.Join(",", Statuses(f)));
                Check("切换原因写进日志",
                      Log(f).Contains("自动改用 yt-dlp"), Tail(Log(f)));
                Check("yt-dlp 兜底的成品已生成",
                      File.Exists(Path.Combine(work, "dl", "任务G2.mp4")));
            }

            // --- 场景 6.6：清单签名被 --append-url-params 贴错 → 先自己改参数重试，再谈切引擎 ---
            // 2026-12-03 22:34 现场：清单 URL 带 auth_key，分片是裸相对路径 seg000.ts。
            // 追加清单参数后，按路径逐条签名的 CDN 只认「这条路径」的签名 → KEY 与分片全 403；
            // 去掉这个参数，同一批分片就是 200。引擎必须先把这一步走通，不能一上来就切 yt-dlp。
            // 这条链路依赖清单预检（生产里恒为开），所以这里临时打开并提供一个真的清单服务。
            Environment.SetEnvironmentVariable("FAKE_MODE", "re403append");
            var prevPreflight = Engine.ManifestPreflight;
            Engine.ManifestPreflight = true;   // 引擎在窗体构造时读取，必须先于 NewForm
            try
            {
                using var srv = MiniHlsServer.Start("""
                    #EXTM3U
                    #EXT-X-VERSION:3
                    #EXT-X-TARGETDURATION:4
                    #EXTINF:4.000000,
                    seg000.ts
                    #EXT-X-ENDLIST
                    """);
                using var f = NewForm(Path.Combine(work, "dl"));
                SetChk(f, "useYtDlp", false);
                // 这个开关默认关（大多数站不需要），本场景要复刻的是「用户勾了它」的现场
                SetChk(f, "appendUrlParams", true);
                SetText(f, "txtExe", reExe);
                AddTask(f, "任务G3", srv.Url);
                Start(f);
                WaitDone(f, 1);
                var logG3 = Log(f);
                Check("参数贴错 403 → 去掉 --append-url-params 重试后完成",
                      Statuses(f).Single() == "完成", string.Join(",", Statuses(f)));
                Check("日志说清了是「去掉参数后重试」而不是切引擎",
                      logG3.Contains("去掉 --append-url-params 后 RE 正常下载"), Tail(logG3));
                Check("预检结论落进日志（分片是裸相对路径）",
                      logG3.Contains("分片是裸相对路径"), Tail(logG3));
                Check("没有白切到 yt-dlp", !logG3.Contains("自动改用 yt-dlp"), Tail(logG3));
                Check("重试后的成品已生成",
                      File.Exists(Path.Combine(work, "dl", "任务G3.mp4")));
                // 用户报障时只会导出详细日志：预检结论与参数取舍必须能在里面看到，
                // 否则又回到「只有一句 RE 403、没有任何决策依据」的局面
                var detailG3 = DetailLog(f);
                Check("决策过程写进了详细日志",
                      detailG3.Contains("[决策]") && detailG3.Contains("清单预检"),
                      Tail(detailG3));
            }
            finally
            {
                Engine.ManifestPreflight = prevPreflight;
            }

            // --- 场景 7：粘贴 / 去重 / 复制格式 ---
            using (var f = NewForm(Path.Combine(work, "dl")))
            {
                // 剪贴板可能被其他程序独占（元气壁纸小组件、百度输入法等）。
                // PasteTasks 在读不到剪贴板时会弹模态对话框 —— 没人点确定就会挂死，
                // 所以先把剪贴板"写 + 读"都验证一遍，不可用就整个场景跳过。
                var pasteText = "剧集X|http://x/x.m3u8|REF|UA|CK|OR|CD\n# 注释行\n坏行没有竖线";
                if (!TryClipboardSet(pasteText) || !TryClipboardGet(out _))
                {
                    Console.WriteLine("  ⚠ 剪贴板被其他程序长期占用，跳过粘贴/复制场景");
                }
                else
                {
                    Paste(f);
                    var pasted = Queue(f).Count;
                    if (pasted == 0)
                    {
                        // 粘贴的瞬间剪贴板被别的程序抢走：MainForm 弹窗后直接返回，什么都没粘上。
                        // 这是环境噪声而不是程序缺陷，整轮跳过，不计失败。
                        Console.WriteLine("  ⚠ 粘贴时剪贴板被占用，本轮跳过粘贴/复制断言");
                    }
                    else
                    {
                        Check("粘贴 1 条任务", pasted == 1, pasted.ToString());
                        // 任务行格式已改为三段式 name#url#完整请求，拒绝提示也随之变成
                        // 「缺少分隔符（应为 name#url#完整请求）」
                        Check("跳过注释与坏行", Log(f).Contains("缺少分隔符"), Tail(Log(f)));
                        var h = Queue(f)[0].Headers;
                        Check("请求头映射正确",
                              h.Contains("Referer: REF") && h.Contains("User-Agent: UA") &&
                              h.Contains("Cookie: CK") && h.Contains("Origin: OR") && h.Contains("x-cdn-auth: CD"),
                              string.Join(" / ", h));

                        Paste(f);
                        Check("重复粘贴被去重", Queue(f).Count == 1, Queue(f).Count.ToString());

                        Copy(f);
                        if (TryClipboardGet(out var text))
                            // 复制输出的是三段式任务行（与插件推送同一套格式）：名字#地址#完整请求，
                            // 请求头之间用字面量 \n 连接。七段竖线是旧格式，读回来已经自动归一了。
                            Check("复制回三段式任务行",
                                  text.Trim() ==
                                  @"剧集X#http://x/x.m3u8#Referer: REF\nUser-Agent: UA\nCookie: CK\nOrigin: OR\nx-cdn-auth: CD",
                                  text);
                        else
                            Console.WriteLine("  ⚠ 复制后读不回剪贴板，本轮跳过复制格式断言");
                    }
                }
            }

            // --- 场景 8：任务持久化与恢复 ---
            using (var f = NewForm(Path.Combine(work, "dl")))
            {
                AddTask(f, "任务H", "http://x/h.m3u8");
                AddTask(f, "任务I", "http://x/i.m3u8");
                var file = TasksFilePath;
                Check("已写入 tasks.json", File.Exists(file), file);
                var json = File.ReadAllText(file);
                Check("任务已落盘", json.Contains("任务H") && json.Contains("http://x/i.m3u8"));
            }
            using (var f = NewForm(Path.Combine(work, "dl"), keepTasks: true))
            {
                Check("重启后恢复任务", Queue(f).Count >= 2, Queue(f).Count.ToString());
                Check("恢复日志", Log(f).Contains("已恢复"), Tail(Log(f)));
            }

            // --- 场景 9：终态（完成/失败/已取消）必须原样保留，不能被改写成"完成" ---
            {
                var dir = Path.GetDirectoryName(TasksFilePath)!;
                Directory.CreateDirectory(dir);
                File.WriteAllText(TasksFilePath, """
                [
                  { "name": "态A", "url": "http://x/a.m3u8", "status": "完成", "headers": [] },
                  { "name": "态B", "url": "http://x/b.m3u8", "status": "失败", "headers": [] },
                  { "name": "态C", "url": "http://x/c.m3u8", "status": "已取消", "headers": [] },
                  { "name": "态D", "url": "http://x/d.m3u8", "status": "待下载", "headers": [] }
                ]
                """, new UTF8Encoding(false));

                using (var f = NewForm(Path.Combine(work, "dl"), keepTasks: true))
                {
                    var st = Statuses(f);
                    Check("完成状态保留", st.Contains("完成"), string.Join(",", st));
                    Check("失败状态保留", st.Contains("失败"), string.Join(",", st));
                    Check("已取消状态保留", st.Contains("已取消"), string.Join(",", st));
                    Check("待下载状态保留", st.Contains("待下载"), string.Join(",", st));

                    // 回写文件后状态也不能变
                    Call(f, "SaveTasks");
                    var after = File.ReadAllText(TasksFilePath);
                    Check("回写后已取消仍在", after.Contains("\"已取消\""), after);
                    Check("回写后失败仍在", after.Contains("\"失败\""), after);
                }
            }
            // --- 场景 10：yt-dlp 报 CBC 解密错误 → 中文诊断 + 自动降级 RE 成功 ---
            Environment.SetEnvironmentVariable("FAKE_MODE", "cbc");
            using (var f = NewForm(Path.Combine(work, "dl")))
            {
                SetText(f, "txtExe", reExe);
                AddTask(f, "任务J", "http://x/j.m3u8");
                Start(f);
                WaitDone(f, 1);
                var log = Log(f);
                Check("CBC 错误后自动降级 RE 成功", Statuses(f).Single() == "完成", string.Join(",", Statuses(f)));
                Check("降级后成品文件存在", File.Exists(Path.Combine(work, "dl", "任务J.mp4")));
                Check("日志写明降级到 RE", log.Contains("自动改用 N_m3u8DL-RE"), Tail(log));
                Check("日志含中文诊断建议", log.Contains("🔍 诊断：") && log.Contains("任务行"), Tail(log));
                // 归因正确：指向「播放地址的时效签名过期」，而不是 Cookie 作用域
                var diag = Diagnoses(log);
                Check("诊断指出签名过期", diag.Any(d => d.Contains("签名过期")), Tail(log));
                Check("诊断给出重新获取播放地址的建议", diag.Any(d => d.Contains("重新获取播放地址")), Tail(log));
                Check("诊断不含 Cookie 域名作用域的错误归因",
                      !diag.Any(d => d.Contains("限定在") || d.Contains("CDN 侧拿不到")), Tail(log));
                Check("保留了原失败结论行", log.Contains("未检测到输出文件"), Tail(log));
            }

            // --- 场景 11：没有 RE 可执行文件时不做降级，但仍有中文诊断 ---
            Environment.SetEnvironmentVariable("FAKE_MODE", "cbc");
            using (var f = NewForm(Path.Combine(work, "dl")))
            {
                SetText(f, "txtExe", Path.Combine(work, "没有这个RE.exe"));
                AddTask(f, "任务K", "http://x/k.m3u8");
                Start(f);
                WaitDone(f, 1);
                var log = Log(f);
                Check("无 RE 时任务判为失败", Statuses(f).Single() == "失败", string.Join(",", Statuses(f)));
                Check("无 RE 时不写降级日志", !log.Contains("自动改用 N_m3u8DL-RE"), Tail(log));
                Check("无 RE 时仍有中文诊断建议", log.Contains("🔍 诊断："), Tail(log));
            }

            // --- 场景 11b：与 Cookie/403 无关的失败 → 不降级 ---
            Environment.SetEnvironmentVariable("FAKE_MODE", "notfound");
            using (var f = NewForm(Path.Combine(work, "dl")))
            {
                SetText(f, "txtExe", reExe);
                AddTask(f, "任务K2", "http://x/k2.m3u8");
                Start(f);
                WaitDone(f, 1);
                var log = Log(f);
                Check("无关失败判为失败", Statuses(f).Single() == "失败", string.Join(",", Statuses(f)));
                Check("无关失败不降级到 RE", !log.Contains("自动改用 N_m3u8DL-RE"), Tail(log));
                // 无关失败不该浪费一次"重新拉播放列表"的重试
                Check("无关失败不触发重新获取播放列表", !log.Contains("重新获取播放列表"), Tail(log));
                Check("无关失败也有通用诊断建议", log.Contains("🔍 诊断："), Tail(log));
            }

            // --- 场景 12：Cookie 只来自任务行 → 转成 cookiejar 交给 yt-dlp ---
            Environment.SetEnvironmentVariable("FAKE_MODE", "normal");
            using (var f = NewForm(Path.Combine(work, "dl")))
            {
                Call(f, "AddTask", "任务L", "https://vip.example.com/l.m3u8", "待下载",
                     new List<string> { "Cookie: sid=abc; token=xyz", "Referer: https://page.example/" }, false);
                Start(f);
                WaitDone(f, 1);
                var log = Log(f);
                var detail = DetailLog(f);
                Check("任务行带 Cookie 的任务能完成", Statuses(f).Single() == "完成", string.Join(",", Statuses(f)));
                Check("命令用 --cookies 交 cookiejar", detail.Contains("--cookies"), Tail(detail));
                Check("界面日志说明 Cookie 来自任务行", log.Contains("已从任务行读取 Cookie"), Tail(log));
            }

            // --- 场景 13：任务行 Cookie 解析不出键值对 → 退回请求头，不能因此失败 ---
            Environment.SetEnvironmentVariable("FAKE_MODE", "normal");
            using (var f = NewForm(Path.Combine(work, "dl")))
            {
                Call(f, "AddTask", "任务M", "http://x/m.m3u8", "待下载",
                     new List<string> { "Cookie: garbage" }, false);
                Start(f);
                WaitDone(f, 1);
                var detail = DetailLog(f);
                Check("Cookie 无法解析时任务照常完成", Statuses(f).Single() == "完成",
                      string.Join(",", Statuses(f)));
                // 详细日志里的 Cookie 值会被打码成 ***，能出现这条 --add-header 就说明走了请求头路径
                Check("无效 Cookie 退回请求头", detail.Contains("--add-header \"Cookie: ***\""), Tail(detail));
            }

            // --- 场景 14：任务行没有 Cookie → 既不传 --cookies 也不读浏览器 ---
            Environment.SetEnvironmentVariable("FAKE_MODE", "normal");
            using (var f = NewForm(Path.Combine(work, "dl")))
            {
                AddTask(f, "任务N", "http://x/n.m3u8");
                Start(f);
                WaitDone(f, 1);
                var detail = DetailLog(f);
                Check("无 Cookie 任务仍能完成", Statuses(f).Single() == "完成", string.Join(",", Statuses(f)));
                Check("命令里没有 --cookies", !detail.Contains("--cookies"), Tail(detail));
                Check("命令里不读浏览器 Cookie", !detail.Contains("--cookies-from-browser"), Tail(detail));
            }

            // --- 场景 15：播放地址签名过期 → 重新获取播放列表重试后成功（不降级 RE）---
            // 真实故障：分片地址里的 auth_key 时效签名过期 → 分片返回 403 纯文本错误页
            // （22 字节，不是 16 的倍数）→ yt-dlp 做 AES-128-CBC 解密时报
            // "Data must be padded to 16 byte boundary in CBC mode"，且不会重试该分片。
            // 假下载器第 1 轮报这个错，第 2 轮（重新拉播放列表 → 新签名）成功。
            Environment.SetEnvironmentVariable("FAKE_MODE", "expired");
            var expiredState = Path.Combine(work, "expired.state");
            Environment.SetEnvironmentVariable("FAKE_STATE", expiredState);
            try { if (File.Exists(expiredState)) File.Delete(expiredState); } catch { }
            using (var f = NewForm(Path.Combine(work, "dl")))
            {
                SetText(f, "txtExe", reExe);
                AddTask(f, "任务O", "http://x/o.m3u8");
                Start(f);
                WaitDone(f, 1);
                var log = Log(f);
                Check("签名过期重试后任务完成", Statuses(f).Single() == "完成", string.Join(",", Statuses(f)));
                Check("签名过期重试后成品存在", File.Exists(Path.Combine(work, "dl", "任务O.mp4")));
                Check("日志提示重新获取播放列表", log.Contains("重新获取播放列表"), Tail(log));
                Check("诊断指出签名过期", Diagnoses(log).Any(d => d.Contains("签名过期")), Tail(log));
                Check("诊断给出重新获取播放地址的建议",
                      Diagnoses(log).Any(d => d.Contains("重新获取播放地址")), Tail(log));
                Check("诊断不含 Cookie 域名作用域的错误归因",
                      !Diagnoses(log).Any(d => d.Contains("限定在") || d.Contains("CDN 侧拿不到")), Tail(log));
                Check("重试成功后不降级 RE", !log.Contains("自动改用 N_m3u8DL-RE"), Tail(log));
            }
            // --- 场景 16：失败自动重试（开关开启 + 轮数 1）→ 失败任务被自动重跑并成功 ---
            // 假下载器 flaky 模式：第 1 次调用报 404（既不触发 RE 降级，也不触发引擎内的
            // 「重新取播放列表」），第 2 次成功 —— 只有批次层真的重跑了任务才可能变成「完成」。
            Environment.SetEnvironmentVariable("FAKE_MODE", "flaky");
            var flakyState = Path.Combine(work, "flaky.state");
            Environment.SetEnvironmentVariable("FAKE_STATE", flakyState);
            try { if (File.Exists(flakyState + ".flaky")) File.Delete(flakyState + ".flaky"); } catch { }
            using (var f = NewForm(Path.Combine(work, "dl")))
            {
                SetChk(f, "autoRetryFailed", true);
                SetNud(f, "nudAutoRetry", 1);
                AddTask(f, "任务P", "http://x/p.m3u8");
                Start(f);
                WaitBatchFinished(f);
                var log = Log(f);
                Check("失败自动重试后任务完成", Statuses(f).Single() == "完成", string.Join(",", Statuses(f)));
                Check("日志说明第 1/1 轮自动重试", log.Contains("第 1/1 轮自动重试"), Tail(log));
                Check("失败任务确实被重跑了一次", CountOf(log, "▶ 任务P") == 2,
                      CountOf(log, "▶ 任务P").ToString());
                Check("重试成功后成品已落盘", File.Exists(Path.Combine(work, "dl", "任务P.mp4")));
                Check("重试后进度归零再回到 100", Progress(f).Single() == 100, string.Join(",", Progress(f)));
            }

            // --- 场景 17：开关关闭 → 即使轮数很大也不重跑 ---
            Environment.SetEnvironmentVariable("FAKE_MODE", "flaky");
            try { if (File.Exists(flakyState + ".flaky")) File.Delete(flakyState + ".flaky"); } catch { }
            using (var f = NewForm(Path.Combine(work, "dl")))
            {
                SetChk(f, "autoRetryFailed", false);
                SetNud(f, "nudAutoRetry", 3);
                AddTask(f, "任务Q", "http://x/q.m3u8");
                Start(f);
                WaitBatchFinished(f);
                var log = Log(f);
                Check("开关关闭时失败任务保持失败", Statuses(f).Single() == "失败", string.Join(",", Statuses(f)));
                Check("开关关闭时不出现自动重试日志", !log.Contains("轮自动重试"), Tail(log));
                Check("开关关闭时任务只跑了一次", CountOf(log, "▶ 任务Q") == 1,
                      CountOf(log, "▶ 任务Q").ToString());
            }

            // --- 场景 18：轮数 = 0 → 开关开着也不重跑（轮数是第二道闸）---
            Environment.SetEnvironmentVariable("FAKE_MODE", "flaky");
            try { if (File.Exists(flakyState + ".flaky")) File.Delete(flakyState + ".flaky"); } catch { }
            using (var f = NewForm(Path.Combine(work, "dl")))
            {
                SetChk(f, "autoRetryFailed", true);
                SetNud(f, "nudAutoRetry", 0);
                AddTask(f, "任务R", "http://x/r.m3u8");
                Start(f);
                WaitBatchFinished(f);
                Check("轮数为 0 时失败任务不重跑", Statuses(f).Single() == "失败", string.Join(",", Statuses(f)));
                Check("轮数为 0 时无自动重试日志", !Log(f).Contains("轮自动重试"), Tail(Log(f)));
            }

            // --- 场景 19：轮数 2 且连续失败 2 次 → 第 2 轮才成功（验证轮次推进与文案不串轮）---
            Environment.SetEnvironmentVariable("FAKE_MODE", "flaky");
            Environment.SetEnvironmentVariable("FAKE_FAIL_TIMES", "2");
            try { if (File.Exists(flakyState + ".flaky")) File.Delete(flakyState + ".flaky"); } catch { }
            using (var f = NewForm(Path.Combine(work, "dl")))
            {
                SetChk(f, "autoRetryFailed", true);
                SetNud(f, "nudAutoRetry", 2);
                AddTask(f, "任务S", "http://x/s.m3u8");
                Start(f);
                WaitBatchFinished(f);
                var log = Log(f);
                Check("第 2 轮重试后任务完成", Statuses(f).Single() == "完成", string.Join(",", Statuses(f)));
                Check("日志出现第 1/2 轮", log.Contains("第 1/2 轮自动重试"), Tail(log));
                Check("日志出现第 2/2 轮", log.Contains("第 2/2 轮自动重试"), Tail(log));
                Check("共跑了 3 次（首发 + 2 轮重试）", CountOf(log, "▶ 任务S") == 3,
                      CountOf(log, "▶ 任务S").ToString());
            }
            Environment.SetEnvironmentVariable("FAKE_FAIL_TIMES", "");

            // --- 场景 20：RE 模式 + 「RE 可执行」为空 → 自动识别，不再报「RE执行程序不存在」---
            // 真实故障：进程 PATH 是登录时的快照，用户新装的 RE 加进 PATH 后，
            // 已开着的 Explorer 仍是旧环境 → 启动时不报错、探测为空 → 点开始只弹一句
            // 「RE执行程序不存在！」加空路径，日志里一个字都没有。
            Environment.SetEnvironmentVariable("FAKE_MODE", "normal");
            using (var f = NewForm(Path.Combine(work, "dl")))
            {
                SetChk(f, "useYtDlp", false);
                SetText(f, "txtExe", "");
                AddTask(f, "任务T", "http://x/t.m3u8");
                Start(f);
                WaitDone(f, 1);
                var log = Log(f);
                var exeNow = ((TextBox)GetField(f, "txtExe")).Text;
                Check("RE 路径为空时自动识别", log.Contains("已自动识别 RE 引擎"), Tail(log));
                Check("自动识别后不再报「RE执行程序不存在」", !log.Contains("RE执行程序不存在"), Tail(log));
                Check("自动识别后 RE 任务完成", Statuses(f).Single() == "完成", string.Join(",", Statuses(f)));
                Check("RE 可执行已回填 PATH 上的 RE",
                      exeNow.EndsWith("N_m3u8DL-RE.exe", StringComparison.OrdinalIgnoreCase), exeNow);
                Check("日志写明本批使用的引擎", log.Contains("开始下载") && log.Contains("N_m3u8DL-RE"), Tail(log));
                // 界面只在「自动识别」时提一次路径；本批使用的引擎路径记在详细日志里
                Check("本批引擎路径记录在详细日志", DetailLog(f).Contains("N_m3u8DL-RE.exe"),
                      Tail(DetailLog(f)));
            }

            // --- 场景 21：下载中删除任务（队列可随意增删，进程要被真杀掉） ---
            Environment.SetEnvironmentVariable("FAKE_MODE", "slow");
            using (var f = NewForm(Path.Combine(work, "dl")))
            {
                SetNud(f, "nudConc", 1);
                AddTask(f, "删A", "http://x/del_a.m3u8");
                AddTask(f, "删B", "http://x/del_b.m3u8");
                AddTask(f, "删C", "http://x/del_c.m3u8");
                Start(f);

                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 20000 && !Statuses(f).Contains("下载中"))
                {
                    Application.DoEvents();
                    Thread.Sleep(20);
                }
                Check("删除前确实有任务在下载中", Statuses(f).Contains("下载中"), string.Join(",", Statuses(f)));

                var g = (DataGridView)GetField(f, "grid");
                g.ClearSelection();
                g.Rows[0].Selected = true;
                Call(f, "DeleteSelected");
                Application.DoEvents();
                Check("下载中删除：模型立即少一条", Queue(f).Count == 2, Queue(f).Count.ToString());
                Check("下载中删除：表格立即少一行", g.Rows.Count == 2, g.Rows.Count.ToString());
                Check("下载中删除：剩下任务名称未错位",
                      string.Join(",", Queue(f).Select(t => t.Name)) == "删B,删C",
                      string.Join(",", Queue(f).Select(t => t.Name)));
                Check("下载中删除：日志注明已中止", Log(f).Contains("已中止"), Tail(Log(f)));

                WaitBatchFinished(f, 60000);
                var st = Statuses(f);
                Check("删除后剩余任务全部完成", st.Count == 2 && st.All(s => s == "完成"), string.Join(",", st));
                Check("被删除的任务没有复活", Queue(f).All(t => t.Name != "删A"),
                      string.Join(",", Queue(f).Select(t => t.Name)));
                Check("删除后表格仍与模型一一对应", g.Rows.Count == Queue(f).Count,
                      $"{g.Rows.Count}/{Queue(f).Count}");
            }
            Environment.SetEnvironmentVariable("FAKE_MODE", "normal");

            Environment.SetEnvironmentVariable("FAKE_STATE", "");
        }
        finally
        {
            Environment.SetEnvironmentVariable("FAKE_MODE", "normal");
            Environment.SetEnvironmentVariable("FAKE_FAIL_TIMES", "");
            Environment.SetEnvironmentVariable("FAKE_STATE", "");
            try { Directory.Delete(work, true); } catch { }
        }
    }

    // ---------------- 反射辅助 ----------------
    static object GetField(object o, string name) =>
        o.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(o)!;

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    /// <summary>
    /// 给控件发一次<b>真实</b>鼠标按下 / 抬起。必须走 WndProc：WinForms 的 Click 是在
    /// <c>Control.WmMouseUp</c> 里对任何键都会发的，直接在测试里调 <c>OnMouseUp</c> 复现不出来
    /// ——「右键把收藏打开了」正是这么来的。
    /// </summary>
    static void ClickControl(Control c, bool right, int x = 4, int y = 4)
    {
        var lp = (IntPtr)((y << 16) | (x & 0xFFFF));
        if (right)
        {
            SendMessage(c.Handle, 0x0204, (IntPtr)2, lp);   // WM_RBUTTONDOWN（MK_RBUTTON）
            SendMessage(c.Handle, 0x0205, IntPtr.Zero, lp); // WM_RBUTTONUP
        }
        else
        {
            SendMessage(c.Handle, 0x0201, (IntPtr)1, lp);   // WM_LBUTTONDOWN（MK_LBUTTON）
            SendMessage(c.Handle, 0x0202, IntPtr.Zero, lp); // WM_LBUTTONUP
        }
    }

    /// <summary>读一个属性（含 internal 的测试用只读属性，如 QueueStatusForTest）。</summary>
    static object? GetProp(object o, string name) =>
        o.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!
         .GetValue(o);

    static object? Call(object o, string name, params object?[] args)
    {
        var m = o.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;
        return m.Invoke(o, args);
    }

    /// <summary>递归枚举整棵控件树（自顶向下，不含 root 自身）。</summary>
    static IEnumerable<Control> AllControls(Control root)
    {
        foreach (Control c in root.Controls)
        {
            yield return c;
            foreach (var g in AllControls(c)) yield return g;
        }
    }

    // 每个场景默认清空隔离 APPDATA 下的 tasks.json，避免上一场景的历史任务被恢复进来互相干扰。
    // 仅"任务持久化与恢复"场景通过 keepTasks=true 保留文件。
    static MainForm NewForm(string workDir, bool keepTasks = false)
    {
        if (!keepTasks) ClearTasksFile();
        var f = new MainForm();
        f.Show();
        Application.DoEvents();
        SetText(f, "txtWorkDir", workDir);
        return f;
    }

    static string TasksFilePath =>
        Path.Combine(Environment.GetEnvironmentVariable("APPDATA")!, "NM3U8DL_GUI", "tasks.json");

    static void ClearTasksFile()
    {
        // .bak 也要删：LoadTasks 现在会在主文件缺失时回退 .bak（P2-2），
        // 只删主文件会让上一场景的任务「复活」到本场景，断言凭空多出几条记录。
        try { if (File.Exists(TasksFilePath)) File.Delete(TasksFilePath); } catch { }
        try { if (File.Exists(TasksFilePath + ".bak")) File.Delete(TasksFilePath + ".bak"); } catch { }
    }

    static void SetText(MainForm f, string field, string value) =>
        ((TextBox)GetField(f, field)).Text = value;

    /// <summary>读取正被别的句柄写入的文件（File.ReadAllText 会报占用）。</summary>
    static string ReadShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
                                      FileShare.ReadWrite | FileShare.Delete);
        using var sr = new StreamReader(fs);
        return sr.ReadToEnd();
    }

    /// <summary>本次运行写入的「详细日志」内容（命令行、引擎原始输出等排查信息）。</summary>
    static string DetailLog(MainForm f)
    {
        var obj = GetField(f, "runLog");
        var path = obj?.GetType().GetProperty("FilePath")?.GetValue(obj) as string;
        return !string.IsNullOrEmpty(path) && File.Exists(path) ? ReadShared(path) : "";
    }

    // 剪贴板可能被其他进程独占（0x800401D0 = CLIPBRD_E_CANT_OPEN）。
    // 本机的元气壁纸小组件、百度输入法等会长时间持有剪贴板，因此重试窗口放宽到 5 秒；
    // 仍失败则跳过该场景，而不是让整个测试进程崩溃。
    static bool TryClipboardSet(string text)
    {
        for (int i = 0; i < 50; i++)
        {
            try { Clipboard.SetText(text); return true; }
            catch { Thread.Sleep(100); }
        }
        return false;
    }

    static bool TryClipboardGet(out string text)
    {
        for (int i = 0; i < 50; i++)
        {
            try { text = Clipboard.GetText(); return true; }
            catch { Thread.Sleep(100); }
        }
        text = "";
        return false;
    }

    static void SetChk(MainForm f, string key, bool value) =>
        ((Dictionary<string, CheckBox>)GetField(f, "chk"))[key].Checked = value;

    static void SetNud(MainForm f, string field, decimal value) =>
        ((NumericUpDown)GetField(f, field)).Value = value;

    static int CountOf(string s, string needle)
    {
        var n = 0;
        for (var i = s.IndexOf(needle, StringComparison.Ordinal);
             i >= 0;
             i = s.IndexOf(needle, i + needle.Length, StringComparison.Ordinal)) n++;
        return n;
    }

    /// <summary>
    /// 等整批真正收尾（batchRunning 由 true 变 false）。
    /// WaitDone 只看行状态，遇到「失败 → 自动重试」会在第一轮的「失败」上提前返回，
    /// 无法反映重试是否已经跑完，所以验证自动重试必须用这个。
    /// </summary>
    static void WaitBatchFinished(MainForm f, int timeoutMs = 90000)
    {
        var sw = Stopwatch.StartNew();
        // StartBatch 是 async void：它要先 await yt-dlp 探测，batchRunning 才会置 true。
        // 旧写法在 await 期间立刻读到 false，就把「还没起来」当成「已经跑完」，
        // 测试直接落到断言上，而批次其实刚起步 —— 紧接着窗体 Dispose，后台线程仍在写控件，
        // 直接以 InvalidOperationException（句柄已销毁）崩掉整个测试进程。
        // 先给一小段窗口让批次真正起来（或确认压根没起来，例如弹了错误框），再等它结束。
        while (sw.ElapsedMilliseconds < 5000)
        {
            Application.DoEvents();
            if ((bool)GetField(f, "batchRunning")) break;
            Thread.Sleep(20);
        }
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            Application.DoEvents();
            if (!(bool)GetField(f, "batchRunning")) return;
            Thread.Sleep(20);
        }
    }

    static void AddTask(MainForm f, string name, string url) =>
        Call(f, "AddTask", name, url, "待下载", new List<string>(), false);

    static void Start(MainForm f) => Call(f, "StartBatch");

    static void Paste(MainForm f) => Call(f, "PasteTasks");

    static void Copy(MainForm f)
    {
        var grid = (DataGridView)GetField(f, "grid");
        grid.SelectAll();
        grid.CurrentCell = grid.Rows[0].Cells[0];
        Application.DoEvents();
        Call(f, "CopySelection");
    }

    // ============================================================
    // 窗口尺寸
    // ============================================================
    [DllImport("user32.dll", SetLastError = true)]
    static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
                                    int X, int Y, int cx, int cy, uint uFlags);

    const uint SWP_NOZORDER = 0x0004;
    const uint SWP_NOACTIVATE = 0x0010;

    /// <summary>
    /// 把窗口拉到设计尺寸。
    /// Form.Size 最终走 SetBoundsCore，会被 SystemInformation.MaxWindowTrackSize（≈ 屏幕
    /// 工作区）夹住；GitHub runner 的虚拟屏幕只有 1024×768，1280 宽的主窗口会被压到 1028，
    /// 「工具栏按钮流不越界」这类按设计宽度写的断言就永远测不到真实宽度。
    /// 直接调 Win32 SetWindowPos，跳过 WinForms 那层夹取。
    /// </summary>
    static void ForceDesignSize(Form f, int width = 1280, int height = 800)
    {
        if (f.ClientSize.Width >= width) return;
        var frameW = f.Width - f.ClientSize.Width;
        var frameH = f.Height - f.ClientSize.Height;
        SetWindowPos(f.Handle, IntPtr.Zero, 0, 0, width + frameW, height + frameH,
                     SWP_NOZORDER | SWP_NOACTIVATE);
        Application.DoEvents();
        var scr = Screen.PrimaryScreen!.Bounds;
        Console.WriteLine($"[环境] 屏幕 {scr.Width}×{scr.Height}，窗口拉到 client={f.ClientSize}");
    }

    static List<DownloadTask> Queue(MainForm f) =>
        (List<DownloadTask>)GetField(f, "queue");
    static List<string> Statuses(MainForm f) => Queue(f).Select(t => t.Status).ToList();
    static List<double> Progress(MainForm f)
    {
        var grid = (DataGridView)GetField(f, "grid");
        var list = new List<double>();
        foreach (DataGridViewRow r in grid.Rows)
        {
            var t = Convert.ToString(r.Cells[2].Value) ?? "";
            list.Add(t.EndsWith('%') && double.TryParse(t.TrimEnd('%'), out var d) ? d : 0);
        }
        return list;
    }

    static string Log(MainForm f) => ((RichTextBox)GetField(f, "txtLog")).Text;

    static string Tail(string s) => s.Length > 400 ? s[^400..] : s;

    /// <summary>
    /// 只回一份 m3u8 的极简 HTTP 服务，专供「清单预检」这类必须真走一次 HTTP 的用例。
    /// </summary>
    /// <remarks>
    /// 用 <see cref="System.Net.Sockets.TcpListener"/> 而不是 HttpListener：后者在非管理员账户下
    /// 需要事先注册 URL ACL（netsh http add urlacl），测试机上不一定有，会变成环境性失败。
    /// 每次只处理一个连接：预检一次请求就够，多余的花活只会让测试更难懂。
    /// </remarks>
    sealed class MiniHlsServer : IDisposable
    {
        readonly System.Net.Sockets.TcpListener _listener;
        readonly Thread _thread;
        readonly string _body;
        volatile bool _stop;

        MiniHlsServer(string body)
        {
            _body = body;
            _listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            _listener.Start();
            var port = ((System.Net.IPEndPoint)_listener.LocalEndpoint).Port;
            // 带上 query：预检要按「清单 URL 有签名」这类真实形态跑
            Url = $"http://127.0.0.1:{port}/video.m3u8?auth_key=1-2-3";
            _thread = new Thread(Loop) { IsBackground = true };
            _thread.Start();
        }

        public static MiniHlsServer Start(string body) => new(body);

        /// <summary>清单地址（带 query 的 m3u8，预检才会认）。</summary>
        public string Url { get; }

        void Loop()
        {
            while (!_stop)
            {
                try
                {
                    using var client = _listener.AcceptTcpClient();
                    using var stream = client.GetStream();
                    // 只需要「客户端已把请求写出来」，不解析内容。
                    // 不能用单次 Read（可能只读到半个包头就算数，CA2022），
                    // 也不能循环读到 \r\n\r\n —— 客户端正等响应，会死锁。
                    var buf = new byte[2048];
                    _ = stream.ReadAtLeast(buf, 1, throwOnEndOfStream: false);
                    var payload = Encoding.UTF8.GetBytes(_body);
                    var head = Encoding.ASCII.GetBytes(
                        "HTTP/1.1 200 OK\r\n" +
                        "Content-Type: application/vnd.apple.mpegurl\r\n" +
                        $"Content-Length: {payload.Length}\r\n" +
                        "Connection: close\r\n\r\n");
                    stream.Write(head);
                    stream.Write(payload);
                    stream.Flush();
                }
                catch
                {
                    if (_stop) return;
                }
            }
        }

        public void Dispose()
        {
            _stop = true;
            try { _listener.Stop(); } catch { }
            try { _thread.Join(500); } catch { }
        }
    }

    /// <summary>取出日志里的「🔍 诊断：」行（只诊断文案，不含其它日志）。</summary>
    static List<string> Diagnoses(string log) =>
        log.Split('\n').Where(l => l.Contains("🔍 诊断：")).ToList();

    static void WaitDone(MainForm f, int count)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 30000)
        {
            Application.DoEvents();
            var st = Statuses(f);
            if (st.Count >= count && st.All(s => s is "完成" or "失败" or "已取消")) return;
            Thread.Sleep(20);
        }
    }
}
