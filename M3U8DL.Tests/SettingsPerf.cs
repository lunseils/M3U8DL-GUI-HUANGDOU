using System.Diagnostics;
using System.Reflection;
using System.Text;
using M3U8DL;

namespace M3U8DL.Tests;

/// <summary>
/// 设置页交互性能测量（--only=perf）。
/// <para>
/// 目的不是"跑通"，而是把「改一下设置就卡一下」从体感变成数字：每个开关翻转一次占住 UI 线程多少毫秒。
/// 60fps 的预算是 16.7ms/帧，任何单项超过它，用户就会看到一次掉帧；
/// 连续点 20 次的总时长超过 200ms，就是肉眼可见的一顿。
/// </para>
/// <para>
/// 全部在 STA 线程跑：<see cref="MainForm"/> 是 WinForms 控件，跨线程访问会抛 InvalidOperationException。
/// 自动化环境里 WebView2 不自动初始化（<see cref="M3U8DL.Browser.BrowserPage.AutoInitDefault"/> = false），
/// 所以这里量到的是「设置页自身的开销」，不含 Chromium 合成 —— 那部分只在真机上出现，
/// 因此结论必须偏保守：这里都超标的话，真机只会更糟。
/// </para>
/// </summary>
static class SettingsPerf
{
    static readonly Stopwatch Sw = new();

    static object? Get(object o, string name) =>
        o.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(o);

    static object? Call(object o, string name, params object?[] args) =>
        o.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!
         .Invoke(o, args.Length == 0 ? null : args);

    /// <summary>把"一轮操作"的耗时量出来：执行前 Application.DoEvents 清空待处理消息，只计同步耗时。</summary>
    static double Time(Action act, int repeat = 1)
    {
        Application.DoEvents();
        Sw.Restart();
        for (var i = 0; i < repeat; i++) act();
        Sw.Stop();
        return Sw.Elapsed.TotalMilliseconds / repeat;
    }

    public static int Run()
    {
        var appdata = Path.Combine(Path.GetTempPath(), "m3u8dl-perf-" + Guid.NewGuid().ToString("N"));
        var old = Environment.GetEnvironmentVariable("APPDATA");
        Directory.CreateDirectory(appdata);
        Environment.SetEnvironmentVariable("APPDATA", appdata);
        try
        {
            using var f = new MainForm();
            f.Show();
            Application.DoEvents();

            var chk = (Dictionary<string, CheckBox>)Get(f, "chk")!;
            var overlay = (Control)Get(f, "settingsOverlay")!;
            var txtLog = (RichTextBox)Get(f, "txtLog")!;
            var texts = (TableLayoutPanel)Get(f, "downloadRows")!;

            Console.WriteLine($"  设置开关 {chk.Count} 个；日志控件初始 {txtLog.Lines.Length} 行");

            // 打开设置浮层：第一次要建上百个 HWND（25 个开关 + 8 个分组 + 数字框…），
            // 之后只是可见性切换。分开量，才能分清"一次性成本"和"每次都付的钱"。
            var openFirst = Time(() => Call(f, "OpenSettings"));
            Application.DoEvents();
            var openAgain = Time(() =>
            {
                Call(f, "CloseSettings");
                Call(f, "OpenSettings");
            }, repeat: 3);
            Console.WriteLine($"  打开设置浮层：首次 {openFirst:0.0} ms · 之后 {openAgain:0.0} ms/次（含关闭）");
            Application.DoEvents();

            // OpenSettings 里强制 depsProbed=false 再 RefreshDependencyDots：每次打开都重扫 PATH+注册表。
            // 单拆出来测，看它是不是"点设置要等一下"的主因。
            var depMs = Time(() =>
            {
                f.GetType().GetField("depsProbed", BindingFlags.Instance | BindingFlags.NonPublic)!
                 .SetValue(f, false);
                Call(f, "RefreshDependencyDots");
            }, repeat: 3);
            Console.WriteLine($"  PATH 依赖重探：{depMs:0.0} ms/次");

            var saveMs = Time(() => Call(f, "SaveSettings"), repeat: 3);
            Console.WriteLine($"  SaveSettings 同步落盘：{saveMs:0.0} ms/次");

            // ---- 1) 逐个开关翻转一次，看谁是"重活" ----
            Console.WriteLine("  --- 单个开关翻转（越接近 0 越好，16.7ms 是 60fps 预算）---");
            var perKey = new List<(string Key, double Ms)>();
            foreach (var (key, c) in chk)
            {
                // browserBridge / mcpEnabled 会真的起监听；量完再翻回去，保证状态复原
                var ms = Time(() => c.Checked = !c.Checked);
                perKey.Add((key, ms));
                Time(() => c.Checked = !c.Checked);   // 复原（不计时）
                Application.DoEvents();
            }
            foreach (var (key, ms) in perKey.OrderByDescending(x => x.Ms))
                Console.WriteLine($"    {key,-22} {ms,7:0.00} ms");

            // ---- 2) 连续翻转 20 次：模拟用户快速点开关 ----
            // 这是"掉帧"最真实的形态：单次 8ms 看着还行，连点 20 次就是 160ms 的一顿。
            Console.WriteLine("  --- 连续翻转 20 次（模拟快速连点）---");
            var clicky = new[] { "webAdBlock", "webLogCollapsed", "browserBridge", "alwaysOnTop" };
            var burst = new List<(string Key, double Total)>();
            foreach (var key in clicky)
            {
                if (!chk.TryGetValue(key, out var c)) continue;
                var total = Time(() =>
                {
                    for (var i = 0; i < 20; i++) c.Checked = !c.Checked;
                });
                c.Checked = true;   // 归位：这些都是默认勾选（alwaysOnTop 除外，后面单独复位）
                if (key == "alwaysOnTop") c.Checked = false;
                burst.Add((key, total));
                Application.DoEvents();
            }
            foreach (var (key, total) in burst.OrderByDescending(x => x.Total))
                Console.WriteLine($"    {key,-22} {total,7:1} ms / 20 次 = {total / 20:0.00} ms/次");

            // ---- 3) 日志已经很多行时再追加：AppendLog 是 RichTextBox 全量重排 ----
            Console.WriteLine("  --- 日志量对 AppendLog 的影响 ---");
            var appendMs = new List<(int Lines, double Ms)>();
            foreach (var target in new[] { 200, 2000, 5000 })
            {
                while (txtLog.Lines.Length < target)
                    Call(f, "AppendLog", "填充行 " + Guid.NewGuid().ToString("N")[..8]);
                Application.DoEvents();
                var ms = Time(() => Call(f, "AppendLog", "测量行 · 去广告已开启"), repeat: 20);
                appendMs.Add((txtLog.Lines.Length, ms));
                Console.WriteLine($"    {txtLog.Lines.Length,5} 行时追加一行：{ms:0.00} ms");
            }

            // ---- 4) 浮层跟着窗口尺寸变化（拖动窗口 / 最大化）----
            Console.WriteLine("  --- 浮层重排（拆解）---");
            var card = (Control)Get(f, "settingsCard")!;
            var compat = (Control)Get(f, "compatHost")!;
            var propLayout = Time(() => Call(f, "ApplyProportionalLayout"), repeat: 20);
            Console.WriteLine($"    ApplyProportionalLayout ×20：{propLayout:0.00} ms/次");

            var cardH = Time(() =>
            {
                for (var i = 0; i < 20; i++) card.Height = 640 + (i % 2) * 40;
            }) / 20;   // 20 次循环的总时长 ÷ 20 = 单次
            Console.WriteLine($"    只改卡片高度：{cardH:0.00} ms/次");

            var compatLay = Time(() =>
            {
                for (var i = 0; i < 20; i++) compat.PerformLayout();
            });
            Console.WriteLine($"    compatHost.PerformLayout ×20：{compatLay:0.00} ms/次");

            var setVis = Time(() =>
            {
                for (var i = 0; i < 10; i++) { overlay.Visible = false; overlay.Visible = true; }
            }) / 10;   // 10 组"隐藏 + 显示"的总时长 ÷ 10
            Console.WriteLine($"    浮层隐藏/显示一组：{setVis:0.0} ms");

            // ---- 4.5) 完整重绘一帧的成本：这就是「掉帧」的直接度量 ----
            // DrawToBitmap 走 WM_PRINT，会把每个子控件的 OnPaint 真跑一遍（含圆角、半透明遮罩）。
            // 超过 16.7ms 就意味着滚动滚轮 / 拖动窗口时看不到 60fps。
            Console.WriteLine("  --- 完整重绘一帧（DrawToBitmap，≈ WM_PRINT）---");
            using (var bmp = new Bitmap(card.Width, card.Height))
            {
                var ms = Time(() => card.DrawToBitmap(bmp, new Rectangle(0, 0, card.Width, card.Height)), repeat: 10);
                Console.WriteLine($"    设置卡片 {card.Width}×{card.Height} 整块重绘：{ms:0.00} ms");
            }
            using (var bmp = new Bitmap(Math.Max(1, f.Width), Math.Max(1, f.Height)))
            {
                var ms = Time(() => overlay.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height)), repeat: 5);
                Console.WriteLine($"    浮层（含遮罩）整块重绘：{ms:0.00} ms");
            }

            var resizeMs = Time(() =>
            {
                for (var i = 0; i < 40; i++)
                {
                    f.ClientSize = new Size(1280 + (i % 2) * 120, 800 + (i % 2) * 60);
                    overlay.PerformLayout();
                }
            });
            Console.WriteLine($"    尺寸变化 + PerformLayout ×40：{resizeMs:0.0} ms（{resizeMs / 40:0.00} ms/次）");
            f.ClientSize = new Size(1280, 800);

            // ---- 5) 判定 ----
            var worstSingle = perKey.OrderByDescending(x => x.Ms).First();
            var worstBurst = burst.OrderByDescending(x => x.Total).First();
            var worstAppend = appendMs.OrderByDescending(x => x.Ms).First();
            var cardPaint = Time(() =>
            {
                using var bmp = new Bitmap(card.Width, card.Height);
                card.DrawToBitmap(bmp, new Rectangle(0, 0, card.Width, card.Height));
            }, repeat: 5);

            Report("单个开关翻转 ≤ 16.7ms（不掉帧）", worstSingle.Ms, 16.7, $"{worstSingle.Key} {worstSingle.Ms:0.0}ms");
            Report("连续 20 次翻转 ≤ 200ms（不卡顿）", worstBurst.Total, 200, $"{worstBurst.Key} {worstBurst.Total:0}ms");
            Report("5000 行日志追加一帧内完成", worstAppend.Ms, 16.7, $"{worstAppend.Lines}行 {worstAppend.Ms:0.0}ms");
            Report("设置卡片整块重绘 ≤ 16.7ms（滚动不丢帧）", cardPaint, 16.7, $"{cardPaint:0.00}ms");
            Report("浮层显示/隐藏 ≤ 30ms", setVis, 30, $"{setVis:0.0}ms");
            Report("卡片高度变化 ≤ 30ms（窗口缩放路径，raw 直改高度）", cardH, 30, $"{cardH:0.00}ms");
            // 窗口整体 resize 会连带 DataGridView / 双页布局，不属于设置页的开销，只记录不判定。
            Console.WriteLine($"  ℹ 整窗 resize 参考值：{resizeMs / 40:0.0} ms/次（含队列表格与双页布局，非设置页成本）");

            // ---- 6) 行为断言（不依赖毫秒，机器快慢都成立）----
            Console.WriteLine("  --- 行为：合并生效 / 改动即落盘 ---");
            var fails = 0;
            void Expect(string name, bool ok, string detail)
            {
                if (ok) Console.WriteLine($"  ✅ {name}");
                else { Console.WriteLine($"  ❌ {name}  {detail}"); fails++; }
            }

            // 6.1 连点 20 次不能逐次执行：真正的写入要等停手 160ms 后合并跑一次。
            // 判据用 PageScripts.AdBlockEnabled（browserPage 未创建时 ApplyAdBlock 写的就是它）：
            // 连点过程中它必须纹丝不动，泵完消息后才等于最终勾选态。
            var adBox = chk["webAdBlock"];
            adBox.Checked = true;
            M3U8DL.Browser.PageScripts.AdBlockEnabled = true;
            for (var i = 0; i < 20; i++) adBox.Checked = !adBox.Checked;   // 20 次 → 最终 false
            var during = M3U8DL.Browser.PageScripts.AdBlockEnabled;
            Expect("连点 20 次期间不逐次生效（合并排队）", during, $"连点中就被改成了 {during}");
            Pump(400);
            Expect("停手后合并生效，状态与勾选一致",
                   M3U8DL.Browser.PageScripts.AdBlockEnabled == adBox.Checked,
                   $"勾选={adBox.Checked} 实际={M3U8DL.Browser.PageScripts.AdBlockEnabled}");

            // 6.2 落盘时机保持"关浮层写一次"：故意不做自动保存 —— 那会把程序化改控件
            // 也当成用户操作，同一进程里连续建窗口时上一个场景的开关状态会带到下一个场景。
            var settingsFile = Path.Combine(appdata, "NM3U8DL_GUI", "settings.json");
            try { File.Delete(settingsFile); } catch { }
            chk["skipExisting"].Checked = !chk["skipExisting"].Checked;
            var want = chk["skipExisting"].Checked;
            Pump(300);
            Expect("改设置期间不写盘（保持原语义）", !File.Exists(settingsFile), "不该生成 settings.json");
            Call(f, "CloseSettings");
            Pump(100);
            var exists = File.Exists(settingsFile);
            var got = false;
            if (exists)
            {
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(settingsFile));
                got = doc.RootElement.GetProperty("toggles").TryGetProperty("skipExisting", out var v) && v.GetBoolean();
            }
            Expect("关闭浮层即落盘，且写入的是当前勾选态", exists && got == want,
                   exists ? $"文件里是 {got}，期望 {want}" : "settings.json 没生成");

            return fails;
        }
        finally
        {
            Environment.SetEnvironmentVariable("APPDATA", old);
            try { Directory.Delete(appdata, true); } catch { }
        }
    }

    /// <summary>泵一会儿消息：定时器（合并生效 160ms / 防抖落盘 600ms）只有在消息循环里才会跑。</summary>
    static void Pump(int ms)
    {
        for (var t = 0; t < ms; t += 15)
        {
            Application.DoEvents();
            Thread.Sleep(15);
        }
        Application.DoEvents();
    }

    static void Report(string name, double value, double budget, string detail)
    {
        if (value <= budget) Console.WriteLine($"  ✅ {name}  （{detail}）");
        else Console.WriteLine($"  ❌ {name}  （{detail}）");
    }
}
