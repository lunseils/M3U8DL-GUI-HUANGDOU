using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using M3U8DL.Browser;

namespace M3U8DL.Tests;

/// <summary>
/// 端到端全量测试（替代原「全量单元回归」作为验收主流程）。
///
/// 一条链路跑到底，中间不许有假动作：
/// <list type="number">
///   <item>起一个本地目标站（分集页 + 真 HLS 清单 + 真分片，走真 HTTP）；</item>
///   <item>用<b>真 WebView2</b> 打开目标站首页（第 1 集）；</item>
///   <item>先跑一次<b>生产同一条</b>一键分析 <see cref="BrowserSession.AnalyzeAsync"/> ——
///         按新契约它<b>不再</b>替用户逐集导航、也不再扫页面源码，所以本站第一遍必须是 0 条；</item>
///   <item>再走需求里的补漏流程：逐集打开该集播放页 → <see cref="BrowserSession.HarvestCurrentPageAsync"/>
///         （当前页点播放 → CDP 嗅探 → 认集号 → 三段式入表）；</item>
///   <item>把嗅探结果按生产格式（三段式任务行）推送进下载队列；</item>
///   <item>真跑队列，假下载器以 <c>FAKE_MODE=http</c> <b>真的</b>把清单与分片取回来拼成文件；</item>
///   <item>校验落盘文件的字节数与内容摘要，而不是只看「状态=完成」。</item>
/// </list>
///
/// 为什么不用真站做默认目标：真站会改版、会限流、会挂，失败原因与代码质量无关。
/// 需要验证真站时加 <c>--e2e-live=https://…</c>，链路完全一样。
///
/// 用法：
/// <code>
///   M3U8DL.Tests.exe --e2e                 # 本地站点，8 集
///   M3U8DL.Tests.exe --e2e-episodes=12
///   M3U8DL.Tests.exe --e2e-keep            # 保留临时目录便于排查
///   M3U8DL.Tests.exe --e2e-live=https://站点/第1集地址
/// </code>
/// 退出码：0 全通过 · 1 有断言失败 · 2 环境不可用（WebView2 起不来等）
/// </summary>
internal static class E2E
{
    static int _pass;
    static int _fail;
    static readonly List<string> Report = new();

    static void Check(string name, bool ok, string detail = "")
    {
        if (ok) { _pass++; Console.WriteLine($"  ✅ {name}"); }
        else { _fail++; Console.WriteLine($"  ❌ {name}  {detail}"); }
        Report.Add((ok ? "PASS" : "FAIL") + "\t" + name + (ok || detail.Length == 0 ? "" : "\t" + detail));
    }

    static void Stage(string title)
    {
        Console.WriteLine();
        Console.WriteLine($"── {title} " + new string('─', Math.Max(2, 58 - title.Length * 2)));
    }

    /// <summary>
    /// 解析页面求值的返回值。WebView2 的 ExecuteScriptAsync 有时直接给 JSON，
    /// 有时给「JSON 字符串的 JSON」（多一层引号）—— 两种都要能解。
    /// </summary>
    static System.Text.Json.Nodes.JsonNode? ParseEval(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        try
        {
            var node = System.Text.Json.Nodes.JsonNode.Parse(raw);
            if (node is System.Text.Json.Nodes.JsonValue v &&
                v.TryGetValue<string>(out var inner) && inner.Length > 0)
                node = System.Text.Json.Nodes.JsonNode.Parse(inner);
            return node;
        }
        catch { return null; }
    }

    static string JStr(System.Text.Json.Nodes.JsonNode? n, string key) =>
        n?[key] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    static int JInt(System.Text.Json.Nodes.JsonNode? n, string key) =>
        n?[key] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<int>(out var i) ? i : -1;

    /// <summary>测试自己的临时工作区（站点无关、跑完即删）。</summary>
    sealed class Workspace : IDisposable
    {
        public string Root { get; }
        public string AppData { get; }
        public string Download { get; }
        public string Bin { get; }
        readonly bool _keep;

        public Workspace(bool keep)
        {
            _keep = keep;
            Root = Path.Combine(Path.GetTempPath(), "m3u8dl-e2e-" + Guid.NewGuid().ToString("N")[..8]);
            AppData = Path.Combine(Root, "appdata");
            Download = Path.Combine(Root, "dl");
            Bin = Path.Combine(Root, "bin");
            Directory.CreateDirectory(AppData);
            Directory.CreateDirectory(Download);
            Directory.CreateDirectory(Bin);
            Directory.CreateDirectory(Path.Combine(AppData, "NM3U8DL_GUI"));
        }

        public void Dispose()
        {
            if (_keep)
            {
                Console.WriteLine($"  · 临时目录已保留：{Root}");
                return;
            }
            try { Directory.Delete(Root, true); } catch { }
        }
    }

    // ============================================================
    // 入口
    // ============================================================
    public static int Run()
    {
        Console.OutputEncoding = Encoding.UTF8;
        var argv = Environment.GetCommandLineArgs();

        var episodes = 8;
        var epArg = argv.FirstOrDefault(a => a.StartsWith("--e2e-episodes=", StringComparison.OrdinalIgnoreCase));
        if (epArg is not null && int.TryParse(epArg["--e2e-episodes=".Length..], out var n) && n is > 0 and <= 60)
            episodes = n;

        var keep = argv.Contains("--e2e-keep", StringComparer.OrdinalIgnoreCase);
        var liveArg = argv.FirstOrDefault(a => a.StartsWith("--e2e-live=", StringComparison.OrdinalIgnoreCase));
        var live = liveArg is null ? null : liveArg["--e2e-live=".Length..].Trim('"');

        Console.WriteLine("=== 端到端全量测试 ===");
        Console.WriteLine($"  集数：{episodes} · 目标：{(live is null ? "本地站点" : live)}");

        // WebView2 子进程在无人值守环境里起不来时不弹模态框，失败按返回值处理
        M3U8DL.Browser.BrowserPage.AutoInitDefault = false;

        using var ws = new Workspace(keep);
        Console.WriteLine($"  工作区：{ws.Root}");

        // 隔离 APPDATA：tasks.json / 详细日志 / WebView2 用户数据全部落在工作区，
        // 绝不碰用户真实队列，也不会因为上一轮残留的 tasks.json 让断言凭空多出几行。
        var oldAppData = Environment.GetEnvironmentVariable("APPDATA");
        var oldFakeMode = Environment.GetEnvironmentVariable("FAKE_MODE");
        Environment.SetEnvironmentVariable("APPDATA", ws.AppData);
        Environment.SetEnvironmentVariable("FAKE_MODE", "http");
        InheritCompatFlag(oldAppData, ws.AppData);

        var code = 2;
        try
        {
            // 必须有一个带消息泵的顶层窗口：WebView2 的初始化与所有 CDP 调用都要求 UI 线程。
            using var host = new Form
            {
                Text = "m3u8dl-e2e",
                StartPosition = FormStartPosition.Manual,
                Location = new Point(-6000, -6000),
                Size = new Size(900, 640),
                ShowInTaskbar = false,
            };
            host.Shown += async (_, _) =>
            {
                try { code = await RunAsync(host, ws, episodes, live); }
                catch (Exception ex)
                {
                    Console.WriteLine("  ❌ 未捕获异常：" + ex);
                    Check("端到端流程无未捕获异常", false, ex.GetType().Name + ": " + ex.Message);
                    code = 1;
                }
                finally { try { host.Close(); } catch { } }
            };
            Application.Run(host);
        }
        finally
        {
            Environment.SetEnvironmentVariable("APPDATA", oldAppData);
            Environment.SetEnvironmentVariable("FAKE_MODE", oldFakeMode);
        }

        Console.WriteLine();
        Console.WriteLine($"==== 通过 {_pass} / 失败 {_fail} ====");
        if (_fail > 0) DumpReport();
        return code == 0 && _fail > 0 ? 1 : code;
    }

    static void DumpReport()
    {
        Console.WriteLine();
        Console.WriteLine("---- 失败明细 ----");
        foreach (var line in Report.Where(x => x.StartsWith("FAIL", StringComparison.Ordinal)))
            Console.WriteLine("  " + line.Replace('\t', ' '));
    }

    /// <summary>
    /// 把真实 APPDATA 下「本机需要兼容模式」的判定带进工作区。
    /// 本机若确实需要 <c>--no-sandbox</c>，没有这个标记就要先白建一个注定失败的沙箱环境
    /// （实测多等 3 秒并留下一份几百 MB 的空目录）；有标记就直接走已验证的那套参数。
    /// </summary>
    static void InheritCompatFlag(string? realAppData, string tempAppData)
    {
        try
        {
            if (string.IsNullOrEmpty(realAppData)) return;
            var src = Path.Combine(realAppData, "NM3U8DL_GUI", "browser-compat.flag");
            if (!File.Exists(src)) return;
            File.Copy(src, Path.Combine(tempAppData, "NM3U8DL_GUI", "browser-compat.flag"), true);
        }
        catch { }
    }

    // ============================================================
    // 主流程
    // ============================================================
    static async Task<int> RunAsync(Form host, Workspace ws, int episodes, string? liveUrl)
    {
        TestSite? site = null;
        BrowserSession? session = null;
        try
        {
            // ---------------- 阶段 0：目标站 ----------------
            Stage("阶段 0/5 · 准备目标站点");
            if (liveUrl is null)
            {
                site = new TestSite(episodes, segments: 3, segBytes: 1024);
                Check($"本地目标站已就绪（{episodes} 集 × 3 分片 × 1KB）", site.Base.Length > 0, site.Base);
                Check("分集页可访问", site.SelfCheck(1), $"{site.Base}/ep/1");
            }
            var startUrl = liveUrl ?? site!.EpisodeUrl(1);

            // ---------------- 阶段 1：浏览器打开目标站 ----------------
            Stage("阶段 1/5 · 浏览器打开目标网站");
            session = new BrowserSession();
            session.Status += msg => Console.WriteLine($"    · {msg}");
            host.Controls.Add(session.View);
            var sw = Stopwatch.StartNew();
            var initOk = true;
            try { await session.InitAsync(); }
            catch (Exception ex)
            {
                initOk = false;
                Console.WriteLine("  ⚠ WebView2 初始化抛异常：" + ex.Message);
            }
            Check("WebView2 初始化成功", initOk && Wv(session)?.CoreWebView2 is not null,
                  $"耗时 {sw.ElapsedMilliseconds}ms");
            if (!initOk || Wv(session)?.CoreWebView2 is null)
            {
                Console.WriteLine("  ⚠ 本机 WebView2 不可用，端到端测试无法执行（环境问题，不是代码问题）");
                return 2;
            }
            Console.WriteLine($"    · 初始化耗时 {sw.ElapsedMilliseconds}ms");

            session.Go(startUrl);
            var opened = await WaitAsync(() => PageTitleContainsAsync(session, "第1集"), 25);
            Check("目标页已加载（标题含「第1集」）", opened, await SafeTitleAsync(session));

            // ---------------- 阶段 1（续）：去广告确实生效，且没伤到抓链 ----------------
            // 这组断言要和后面的「8/8 集全部抓到」一起看：去广告能做的前提就是它不碰播放器与选集。
            if (liveUrl is null)
            {
                var adRaw = await session.McpEvalAsync(
                    "JSON.stringify((function(){"
                    + "function st(s){var n=document.querySelector(s);if(!n)return 'missing';"
                    + "var c=getComputedStyle(n);"
                    + "return (c.display==='none'||c.visibility==='hidden')?'hidden':'shown';}"
                    + "var n=window.__noad||{};"
                    + "return {ssp:st('#ad-ssp-slot'),dl:st('#appDownloadFloat'),aria:st('#ad-aria'),"
                    + "gate:st('#ad-gate'),prot:st('#eps-protected'),eps:st('#eps'),"
                    + "hidden:n.hidden||0,ver:n.version||''};})())");
                var ad = ParseEval(adRaw);
                Check("去广告脚本已注入本页（__noad 可读）", ad is not null, adRaw.Length > 80 ? adRaw[..80] : adRaw);
                if (ad is not null)
                {
                    Check("SSP 广告槽已隐藏（通用规则命中 data-ssp-slot-key）", JStr(ad, "ssp") == "hidden", JStr(ad, "ssp"));
                    Check("APP 下载浮层已隐藏", JStr(ad, "dl") == "hidden", JStr(ad, "dl"));
                    Check("aria-label 标注的广告位已隐藏", JStr(ad, "aria") == "hidden", JStr(ad, "aria"));
                    Check("阻断型弹窗已被点掉", JStr(ad, "gate") is "missing" or "hidden", JStr(ad, "gate"));
                    Check("类名带 ad 的选集抽屉未被误伤", JStr(ad, "prot") == "shown", JStr(ad, "prot"));
                    Check("选集容器未被误伤", JStr(ad, "eps") == "shown", JStr(ad, "eps"));
                    Check("统计里记录了隐藏命中数（≥3）", JInt(ad, "hidden") >= 3, JInt(ad, "hidden").ToString());
                }
            }

            // ---------------- 阶段 2：爬取地址 ----------------
            Stage("阶段 2/5 · 爬取分集地址（真 CDP 嗅探）");
            sw.Restart();
            var crawl = session.AnalyzeAsync();
            var finished = await Task.WhenAny(crawl, Task.Delay(TimeSpan.FromSeconds(240)));
            if (finished != crawl)
            {
                session.Cancel();
                Check("一键分析在 240 秒内结束", false, "超时，已发停止指令");
                return 1;
            }
            await crawl;
            var firstPass = session.Sniffer.Count;
            Console.WriteLine($"    · 一键分析耗时 {sw.ElapsedMilliseconds}ms，嗅探到 {firstPass} 条");

            if (liveUrl is null)
            {
                // 本轮需求：一键分析**不再替代用户逐集导航**、也不再扫页面源码。
                // 本站的清单只在播放器 play() 时才发（和真实站点一致），
                // 所以第一遍就该是 0 条 —— 缺的集由用户打开那一集再点「补漏」。
                Check("一键分析不再逐集导航 / 不再扫源码（本站第一遍 0 条）", firstPass == 0,
                      firstPass.ToString());

                // 逐页补漏 = 需求里的那条流程：打开第 n 集 → 补漏 → 三段式入表。
                sw.Restart();
                for (var n = 1; n <= episodes; n++)
                {
                    session.Go(site!.EpisodeUrl(n));
                    var loaded = await WaitAsync(() => PageTitleContainsAsync(session, $"第{n}集"), 25);
                    if (!loaded)
                    {
                        Check($"补漏：第{n}集页面已加载", false, await SafeTitleAsync(session));
                        break;
                    }
                    var (added, ep, series) = await session.HarvestCurrentPageAsync();
                    Check($"补漏：第{n}集页面认出集号 {n} 并抓到 {added} 条",
                          added > 0 && ep == n, $"added={added}, ep={ep}, 剧名={series}");
                }
                Console.WriteLine($"    · 逐页补漏耗时 {sw.ElapsedMilliseconds}ms");
            }

            var media = session.Sniffer.Snapshot();
            Console.WriteLine($"    · 共 {media.Count} 条，耗时 {sw.ElapsedMilliseconds}ms");

            if (liveUrl is null)
            {
                var expect = episodes;
                Check($"抓到的流条数 = 集数（{media.Count}/{expect}）", media.Count == expect,
                      string.Join(" | ", media.Select(m => m.Name)));
                var names = media.Select(m => m.Name).ToList();
                Check("每条名字都带剧名「测试剧集」", names.All(x => x.Contains("测试剧集")),
                      string.Join(" | ", names));
                Check("集号 1..N 齐全且不重复",
                      names.Select(NameEpisode).Where(x => x > 0).Distinct().OrderBy(x => x)
                           .SequenceEqual(Enumerable.Range(1, expect)),
                      string.Join(",", names.Select(NameEpisode)));
                Check("所有地址都指向本站的 HLS 清单",
                      media.All(m => m.Url.Contains("/hls/ep", StringComparison.OrdinalIgnoreCase)),
                      string.Join(" | ", media.Take(3).Select(m => m.Url)));
                Check("嗅探结果里没有重复地址",
                      media.Select(m => m.Url).Distinct().Count() == media.Count);
                Check("至少抓到 1 条流", media.Count > 0);
            }

            // ---------------- 阶段 3：推送下载 ----------------
            Stage("阶段 3/5 · 推送进下载队列");
            using var form = new MainForm();
            form.Show();
            Application.DoEvents();
            SetText(form, "txtWorkDir", ws.Download);

            var fake = Tests.FindFakeExe();
            Check("找到假下载器", !string.IsNullOrEmpty(fake) && File.Exists(fake), fake ?? "(未找到)");
            if (string.IsNullOrEmpty(fake)) return 1;
            var reExe = Path.Combine(ws.Bin, "N_m3u8DL-RE.exe");
            Tests.CopyFakeExe(fake, reExe);
            SetText(form, "txtExe", reExe);
            // 固定用 RE 路由：yt-dlp 分支要探测 PATH 上的真实安装，结果依赖机器状态
            SetChk(form, "useYtDlp", false);

            var lines = string.Join("\n", media.Select(m => m.TaskLine()));
            var pushed = Ingest(form, new BridgePush(lines, "测试剧集", media.Count));
            Check($"全部推送成功（新增 {pushed.Added} / 跳过 {pushed.Skipped.Count}）",
                  pushed.Added == media.Count && pushed.Skipped.Count == 0,
                  string.Join(" | ", pushed.Skipped));
            var queue = QueueOf(form);
            Check($"队列条数 = {media.Count}", queue.Count == media.Count, queue.Count.ToString());
            Check("队列里没有同名任务（同一集只入队一次）",
                  queue.Select(t => t.Name).Distinct().Count() == queue.Count,
                  string.Join(" | ", queue.Select(t => t.Name)));

            // ---------------- 阶段 4：真下载 ----------------
            Stage("阶段 4/5 · 执行下载（假下载器真取数据）");
            sw.Restart();
            StartBatch(form);
            var done = WaitBatch(form, TimeSpan.FromSeconds(180));
            Check("批次在 180 秒内收尾", done, "超时");
            Console.WriteLine($"    · 下载耗时 {sw.ElapsedMilliseconds}ms");
            // 状态必须在批次结束后重新读一次：阶段 3 那份是开跑前的快照（全是「待下载」）
            queue = QueueOf(form);
            var statuses = queue.Select(t => t.Status).ToList();
            Check("所有任务状态为「完成」", statuses.All(s => s == "完成"),
                  string.Join(",", statuses));

            // ---------------- 阶段 5：下载结果检查 ----------------
            Stage("阶段 5/5 · 校验下载结果");
            var verified = 0;
            var mismatched = new List<string>();
            foreach (var t in queue)
            {
                var path = Outputs.FindFinished(ws.Download, t.Name, []);
                if (path is null) { mismatched.Add($"{t.Name}: 没有落盘文件"); continue; }
                var info = new FileInfo(path);
                var expectBytes = site is null ? -1 : TestSite.ExpectedBytes(segments: 3, segBytes: 1024);
                if (expectBytes > 0 && info.Length != expectBytes)
                {
                    mismatched.Add($"{t.Name}: 字节 {info.Length} ≠ {expectBytes}");
                    continue;
                }
                if (site is not null)
                {
                    var ep = NameEpisode(t.Name);
                    var expectHash = Convert.ToHexString(Sha256(TestSite.ExpectedContent(ep, 3, 1024)));
                    var actual = Convert.ToHexString(Sha256(File.ReadAllBytes(path)));
                    if (expectHash != actual) { mismatched.Add($"{t.Name}: 内容摘要不符"); continue; }
                }
                verified++;
            }
            Check($"下载结果全部正确（{verified}/{queue.Count}）", mismatched.Count == 0,
                  string.Join(" | ", mismatched.Take(5)));

            // 结果目录里不该留下 .part / 分片临时文件
            var leftovers = Directory.Exists(ws.Download)
                ? Directory.GetFiles(ws.Download, "*.part", SearchOption.AllDirectories).Length
                : 0;
            Check("成功后没有遗留 .part 临时文件", leftovers == 0, $"{leftovers} 个");

            if (site is not null)
            {
                var reqs = site.Requests;
                var manifests = reqs.Count(r => r.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase));
                var segs = reqs.Count(r => r.EndsWith(".ts", StringComparison.OrdinalIgnoreCase));
                Console.WriteLine($"    · 站点收到的请求：{reqs.Count} 条（清单 {manifests} · 分片 {segs}）");
                Check("每集只请求一次清单（无重复抓取）", manifests <= episodes * 2,
                      $"清单请求 {manifests} 次 / {episodes} 集（含分析期与下载期各一次）");
                Check("分片被真正下载", segs >= episodes * 3, $"分片请求 {segs} 次");
            }

            return _fail == 0 ? 0 : 1;
        }
        finally
        {
            try { session?.Dispose(); } catch { }
            site?.Dispose();
        }
    }

    // ============================================================
    // 小工具
    // ============================================================
    static int NameEpisode(string name)
    {
        var m = System.Text.RegularExpressions.Regex.Match(name, @"第\s*(\d{1,4})\s*集");
        return m.Success && int.TryParse(m.Groups[1].Value, out var n) ? n : 0;
    }

    static async Task<bool> PageTitleContainsAsync(BrowserSession s, string text)
    {
        try
        {
            var title = await s.McpEvalAsync("document.title");
            return title.Contains(text, StringComparison.Ordinal);
        }
        catch { return false; }
    }

    static async Task<string> SafeTitleAsync(BrowserSession s)
    {
        try { return await s.McpEvalAsync("document.title"); } catch (Exception e) { return "(" + e.Message + ")"; }
    }

    static async Task<bool> WaitAsync(Func<Task<bool>> probe, int seconds)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < seconds)
        {
            Application.DoEvents();
            try { if (await probe()) return true; } catch { }
            await Task.Delay(150);
        }
        return false;
    }

    static byte[] Sha256(byte[] data) => SHA256.HashData(data);

    /// <summary>会话暴露的 <see cref="BrowserSession.View"/> 声明成 Control，读 CoreWebView2 要还原成真实类型。</summary>
    static Microsoft.Web.WebView2.WinForms.WebView2? Wv(BrowserSession s) =>
        s.View as Microsoft.Web.WebView2.WinForms.WebView2;

    // ---- 通过反射碰 MainForm 的私有入口（与 QaRegression 同一套做法）----
    static void SetText(MainForm f, string field, string value) =>
        ((TextBox)GetField(f, field)!).Text = value;

    static void SetChk(MainForm f, string key, bool value) =>
        ((Dictionary<string, CheckBox>)GetField(f, "chk")!)[key].Checked = value;

    static object? GetField(object o, string name) =>
        o.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(o);

    static (int Added, List<string> Skipped) Ingest(MainForm f, BridgePush push)
    {
        var m = typeof(MainForm).GetMethod("IngestFromBrowser", BindingFlags.Instance | BindingFlags.NonPublic)!;
        return ((int, List<string>))m.Invoke(f, [push])!;
    }

    static void StartBatch(MainForm f) =>
        typeof(MainForm).GetMethod("StartBatch", BindingFlags.Instance | BindingFlags.NonPublic)!
                       .Invoke(f, null);

    sealed record TaskRow(string Name, string Status);

    static List<TaskRow> QueueOf(MainForm f)
    {
        var list = GetField(f, "queue");
        if (list is not System.Collections.IEnumerable it) return [];
        var rows = new List<TaskRow>();
        foreach (var t in it)
        {
            if (t is null) continue;
            var ty = t.GetType();
            rows.Add(new TaskRow(
                ty.GetProperty("Name")?.GetValue(t) as string ?? "",
                ty.GetProperty("Status")?.GetValue(t) as string ?? ""));
        }
        return rows;
    }

    /// <summary>等批次真正收尾（batchRunning 由 true 回到 false）。</summary>
    static bool WaitBatch(MainForm f, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        // StartBatch 是 async void，先 await 一次 yt-dlp 探测才会置 true
        while (sw.Elapsed < TimeSpan.FromSeconds(6))
        {
            Application.DoEvents();
            if (GetField(f, "batchRunning") is true) break;
            Thread.Sleep(20);
        }
        while (sw.Elapsed < timeout)
        {
            Application.DoEvents();
            if (GetField(f, "batchRunning") is not true) return true;
            Thread.Sleep(20);
        }
        return false;
    }

    // ============================================================
    // 本地目标站
    // ============================================================
    /// <summary>
    /// 极简 HTTP/1.1 目标站。用 TcpListener 而不是 HttpListener：
    /// 后者在非管理员账户下要预先注册 URL ACL，测试机上不一定有，会变成环境性失败。
    /// <para>
    /// 页面刻意按「真实短剧站」的形态做：分集页有播放器、有分集列表、有「下一集」链接，
    /// 播放地址由一个真实网络请求取回（不是写在 HTML 里的字符串）——
    /// 只有这样才能真的走一遍 CDP 嗅探，而不是让扫描器从 HTML 里捞到地址蒙混过关。
    /// </para>
    /// </summary>
    sealed class TestSite : IDisposable
    {
        readonly TcpListener _listener;
        readonly Thread _thread;
        readonly object _gate = new();
        readonly List<string> _requests = [];
        volatile bool _stop;

        public int Episodes { get; }
        public int Segments { get; }
        public int SegBytes { get; }
        public string Base { get; }

        public TestSite(int episodes, int segments, int segBytes)
        {
            Episodes = episodes;
            Segments = segments;
            SegBytes = segBytes;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            Base = $"http://127.0.0.1:{port}";
            _thread = new Thread(Loop) { IsBackground = true, Name = "e2e-site" };
            _thread.Start();
        }

        public string EpisodeUrl(int n) => $"{Base}/ep/{n}";

        public List<string> Requests { get { lock (_gate) return [.. _requests]; } }

        /// <summary>自检：站点自己先确认分集页能打开，避免把「站点没起来」误判成爬取失败。</summary>
        public bool SelfCheck(int ep)
        {
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
                var html = http.GetStringAsync(EpisodeUrl(ep)).GetAwaiter().GetResult();
                return html.Contains("第1集", StringComparison.Ordinal);
            }
            catch { return false; }
        }

        void Loop()
        {
            while (!_stop)
            {
                TcpClient client;
                try { client = _listener.AcceptTcpClient(); }
                catch { if (_stop) return; continue; }
                ThreadPool.QueueUserWorkItem(_ => Handle(client));
            }
        }

        void Handle(TcpClient client)
        {
            using (client)
            {
                try
                {
                    client.ReceiveTimeout = 5000;
                    using var stream = client.GetStream();
                    var buf = new byte[8192];
                    var n = stream.Read(buf, 0, buf.Length);
                    if (n <= 0) return;
                    var head = Encoding.ASCII.GetString(buf, 0, n);
                    var requestLine = head.Split('\n')[0].Trim();
                    var parts = requestLine.Split(' ');
                    if (parts.Length < 2) return;
                    var path = parts[1];
                    var q = path.IndexOf('?');
                    if (q >= 0) path = path[..q];

                    lock (_gate) _requests.Add(path);

                    var (status, type, body) = Route(path);
                    var headBytes = Encoding.ASCII.GetBytes(
                        $"HTTP/1.1 {status} {(status == 200 ? "OK" : "Not Found")}\r\n" +
                        $"Content-Type: {type}\r\n" +
                        $"Content-Length: {body.Length}\r\n" +
                        "Cache-Control: no-store\r\n" +
                        "Connection: close\r\n\r\n");
                    stream.Write(headBytes);
                    if (body.Length > 0) stream.Write(body);
                    stream.Flush();
                }
                catch { /* 客户端提前断开无所谓 */ }
            }
        }

        (int Status, string Type, byte[] Body) Route(string path)
        {
            // /ep/{n}
            if (path.StartsWith("/ep/", StringComparison.Ordinal) &&
                int.TryParse(path[4..], out var ep) && ep >= 1 && ep <= Episodes)
                return (200, "text/html; charset=utf-8", Utf8(EpisodePage(ep)));

            // /hls/ep{n}/index.m3u8
            if (path.StartsWith("/hls/ep", StringComparison.Ordinal) &&
                path.EndsWith("/index.m3u8", StringComparison.OrdinalIgnoreCase))
            {
                var mid = path["/hls/ep".Length..^"/index.m3u8".Length];
                if (int.TryParse(mid, out var e2) && e2 >= 1 && e2 <= Episodes)
                    return (200, "application/vnd.apple.mpegurl", Utf8(Manifest(e2)));
            }

            // /hls/ep{n}/seg{k}.ts
            if (path.StartsWith("/hls/ep", StringComparison.Ordinal) &&
                path.EndsWith(".ts", StringComparison.OrdinalIgnoreCase))
            {
                var name = Path.GetFileNameWithoutExtension(path);      // seg0
                var dir = path["/hls/ep".Length..].TrimStart('/').Split('/')[0];
                if (int.TryParse(dir, out var e3) && e3 >= 1 && e3 <= Episodes &&
                    name.StartsWith("seg", StringComparison.OrdinalIgnoreCase) &&
                    int.TryParse(name[3..], out var seg) && seg >= 0 && seg < Segments)
                    return (200, "video/mp2t", SegmentBytes(e3, seg, SegBytes));
            }

            return (404, "text/plain; charset=utf-8", Utf8("not found"));
        }

        static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s);

        string Manifest(int ep)
        {
            var sb = new StringBuilder();
            sb.Append("#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-TARGETDURATION:4\n#EXT-X-MEDIA-SEQUENCE:0\n");
            for (var i = 0; i < Segments; i++)
                sb.Append($"#EXTINF:4.0,\nseg{i}.ts\n");
            sb.Append("#EXT-X-ENDLIST\n");
            return sb.ToString();
        }

        /// <summary>
        /// 分片内容：按（集号, 分片号）生成可预测的字节。
        /// 端到端要断言「下下来的字节对不对」，内容必须能独立算出来 —— 全 0 或随机数都做不到这一点。
        /// </summary>
        public static byte[] SegmentBytes(int ep, int seg, int size)
        {
            var b = new byte[size];
            var seed = (byte)((ep * 31 + seg * 7) & 0xFF);
            for (var i = 0; i < size; i++) b[i] = (byte)((seed + i * 13) & 0xFF);
            return b;
        }

        /// <summary>整集应有的字节数（全部分片拼起来）。</summary>
        public static int ExpectedBytes(int segments, int segBytes) => segments * segBytes;

        /// <summary>整集应有的内容（全部分片按顺序拼接）。</summary>
        public static byte[] ExpectedContent(int ep, int segments, int segBytes)
        {
            var all = new byte[segments * segBytes];
            for (var s = 0; s < segments; s++)
                Buffer.BlockCopy(SegmentBytes(ep, s, segBytes), 0, all, s * segBytes, segBytes);
            return all;
        }

        string EpisodePage(int ep)
        {
            var sb = new StringBuilder();
            sb.Append("<!DOCTYPE html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\">");
            sb.Append($"<title>测试剧集 第{ep}集</title></head><body>");

            // ---------------- 广告节点（与真实站点同形态） ----------------
            // 三种都必须被去广告脚本处理掉，且不能连带干掉下方的播放器与选集：
            //   ① 通用规则：SSP 广告槽的数据属性（黄果 / 黄桃 / 橙果都是这套）
            //   ② 通用规则：APP 下载浮层（17RIP 的 #appDownloadFloat）
            //   ③ 语义规则：aria-label 明确写着广告
            sb.Append("<div id=\"ad-ssp-slot\" data-ssp-slot-key=\"feed_feed_inline_001\">AD</div>");
            sb.Append("<div id=\"appDownloadFloat\" class=\"appdl-float\"><button id=\"appDownloadDismiss\">x</button></div>");
            sb.Append("<div id=\"ad-aria\" aria-label=\"广告位\">AD</div>");
            // 阻断型遮罩：必须被「点击关闭」处理（不是隐藏 —— 真实站的年龄门隐藏后播放器不初始化）
            sb.Append("<div id=\"ad-gate\" role=\"dialog\" aria-label=\"APP 下载\">" +
                      "<button aria-label=\"关闭\" onclick=\"this.closest('[role=dialog]').remove()\">关</button></div>");
            // 干扰项：类名带 ad，但它是选集抽屉（荔枝 .ad-h5-recommend 的真实形态）。
            // 任何 [class*=ad] 式的通用规则都会把它干掉 —— 这条断言就是防这个回归的。
            sb.Append("<div id=\"eps-protected\" class=\"ad-h5-recommend\"><a href=\"/ep/1\">选集抽屉</a></div>");

            sb.Append($"<h1>测试剧集 第{ep}集</h1>");
            sb.Append("<div id=\"eps\">");
            for (var i = 1; i <= Episodes; i++)
                sb.Append($"<a href=\"/ep/{i}\">第{i}集</a>\n");
            sb.Append("</div>");
            sb.Append("<video id=\"v\" muted playsinline></video>");
            if (ep < Episodes) sb.Append($"<a id=\"next\" rel=\"next\" href=\"/ep/{ep + 1}\">下一集</a>");
            sb.Append("<script>\n");
            // 播放器只在「用户点播放」时才去取清单 —— 与真实站点一致。
            // 若在页面加载时就 fetch，分析期每条流都会落进「本页新增」的基线之前，
            // 逐集推进的停滞判定会误判成「这集没抓到」。
            sb.Append("(function(){\n");
            sb.Append($"  var u='/hls/ep{ep}/index.m3u8';\n");
            sb.Append("  var op=HTMLMediaElement.prototype.play;\n");
            sb.Append("  HTMLMediaElement.prototype.play=function(){\n");
            sb.Append("    if(!this.__m3u8dl){this.__m3u8dl=1;try{fetch(u);}catch(e){}}\n");
            sb.Append("    try{return op.apply(this,arguments);}catch(e){return Promise.reject(e);}\n");
            sb.Append("  };\n");
            sb.Append("})();\n");
            sb.Append("</script></body></html>");
            return sb.ToString();
        }

        public void Dispose()
        {
            _stop = true;
            try { _listener.Stop(); } catch { }
            try { _thread.Join(500); } catch { }
        }
    }
}
