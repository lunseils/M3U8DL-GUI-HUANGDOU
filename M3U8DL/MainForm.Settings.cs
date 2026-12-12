using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using M3U8DL.Browser;

namespace M3U8DL;

/// <summary>
/// MainForm 的独立设置持久化部分（PRD 5.3，实施步骤 S6）。
/// 只写 %APPDATA%\NM3U8DL_GUI\settings.json；绝不触碰 tasks.json 结构/字段。
/// Cookie 不在设置里保存、也不提供全局来源：它只存在于任务行，随 tasks.json 一起加密落盘。
/// 任何失败都吞掉并降级为内存态，不阻断主流程。
/// </summary>
internal sealed partial class MainForm : Form
{
    static readonly JsonSerializerOptions SettingsJsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// 配置目录：%APPDATA%\NM3U8DL_GUI（实现见 <see cref="AppPaths.ConfigDir"/>）。
    /// 统一从 AppPaths 取：Engine 也要用它算 yt-dlp 的私有缓存目录，两处不能各写一份。
    /// </summary>
    static string AppDir => AppPaths.ConfigDir;

    /// <summary>settings.json 路径（与 tasks.json 同目录，同一套 APPDATA 隔离规则）。</summary>
    static string SettingsFile => Path.Combine(AppDir, "settings.json");

    /// <summary>
    /// 默认网站（程序打开即打开它，房子按钮也跳这里）。用 google.com.hk 而不是 google.com：
    /// 用户所在的网络环境下 .com 常被顶到别的区域站点，.com.hk 落地更快也更稳定。
    /// 不填 <c>edge://newtab</c>：WebView2 不带 Edge 新标签页那套资源，
    /// 实测会直接落到 ERR_INVALID_URL（页面显示「无法访问此页面」），填了等于没主页。
    /// </summary>
    const string DefaultHomeUrl = "https://www.google.com.hk/";

    /// <summary>可持久化的设置子集。字段集合受 PRD 5.3 硬边界约束，不得新增 Cookie 值字段。</summary>
    sealed class AppSettings
    {
        public bool UseYtDlp { get; set; } = true;
        public string WorkDir { get; set; } = "";
        public string Executable { get; set; } = "";
        public string MuxFile { get; set; } = "";
        /// <summary>内置浏览器主页（房子按钮跳这里）。空 = 未设置。</summary>
        public string HomeUrl { get; set; } = DefaultHomeUrl;
        public int Concurrent { get; set; } = 1;
        public int Threads { get; set; } = 32;
        public int Retry { get; set; } = 3;
        public int Timeout { get; set; } = 100;
        public int Speed { get; set; } = 0;
        /// <summary>批次结束后对失败任务自动重跑的轮数；0 = 关闭。与 Retry（引擎内单任务重试）无关。</summary>
        public int AutoRetryRounds { get; set; } = 1;
        /// <summary>yt-dlp 指纹策略：Auto / Chrome / Off。Cookie 不再有全局配置（只存在任务行里）。</summary>
        public string Fingerprint { get; set; } = nameof(ImpersonateMode.Auto);
        public Dictionary<string, bool> Toggles { get; set; } = [];
        /// <summary>MCP 调试服务端口（开关本身存在 Toggles["mcpEnabled"]）。</summary>
        public int McpPort { get; set; } = McpDebugServer.DefaultPort;
        /// <summary>
        /// 「一键分析」的可选编排器通路：python 解释器或 analyze_orchestrator.py 的路径。
        /// 默认空串 = 不启用，按钮依然走内置 C# 逐集分析（旧行为 100% 不变）。
        /// 这里只做「存得住」——真正读取与启动在 BrowserPage.ReadOrchestratorSetting 里，
        /// 因为那条通路对既有界面与回归测试必须零侵入。
        /// </summary>
        public string AnalysisOrchestrator { get; set; } = "";
        public int SplitterDistance { get; set; } = 280;
        public bool AdvancedExpanded { get; set; } = false;
    }

    /// <summary>settings.json 里的 analysisOrchestrator 原值（无界面控件，保存时原样写回）。</summary>
    string _orchestratorSetting = "";

    // ============================================================
    // 设置项的「合并生效」
    // ============================================================
    /// <summary>
    /// 设置项的即时生效在这里合并执行：控件事件只置脏位，停手 160ms 后才统一跑一次。
    /// <para>
    /// 为什么要合并：这些"立刻生效"每一项都是真活 —— MCP / 插件接收端要起停
    /// <see cref="System.Net.HttpListener"/>（几十到几百毫秒），去广告要往页面注入 37KB 脚本
    /// 并让 Chromium 重排，日志栏收起会改布局并让 WebView2 重分配绘制表面。
    /// 用户连点开关、或长按数字框箭头时 ValueChanged 会连发十几次，逐次执行就是肉眼可见的一顿；
    /// 合并后只跑最后一次，手感立刻顺滑，而"改完就生效"的语义没有变（只是最多晚 160ms）。
    /// </para>
    /// </summary>
    readonly System.Windows.Forms.Timer settingsApplyTimer = new() { Interval = 160 };
    bool _dirtyMcp, _dirtyAdBlock;
    /// <summary>上次真正套用到运行时的 MCP 配置；用它判断"这次改动到底需不需要重启监听"。</summary>
    (bool On, int Port) _mcpApplied;

    void InitSettingsApply()
    {
        settingsApplyTimer.Tick += (_, _) =>
        {
            settingsApplyTimer.Stop();
            if (_dirtyMcp) { _dirtyMcp = false; SyncMcp(); }
            if (_dirtyAdBlock) { _dirtyAdBlock = false; ApplyAdBlock(); }
        };
    }

    /// <summary>重置合并计时器：每来一次新改动就重新计时，停手 160ms 才执行。</summary>
    void RestartApplyTimer()
    {
        settingsApplyTimer.Stop();
        settingsApplyTimer.Start();
    }

    void QueueMcpApply() { if (loading) return; _dirtyMcp = true; RestartApplyTimer(); }
    void QueueAdBlockApply() { if (loading) return; _dirtyAdBlock = true; RestartApplyTimer(); }

    // 落盘时机保持原样：关闭设置浮层 / 退出程序时各写一次（见 CloseSettings）。
    // 曾经试过"改动 600ms 后自动落盘"，被撤掉：一是写盘本身只有 1~5ms，根本不是卡顿来源；
    // 二是它把"控件被程序改动"也当成用户操作 —— 测试里同一进程连续创建窗口时，
    // 上一个场景的开关状态会被带到下一个场景，属于拿真实的行为变更换一个并不存在的收益。

    /// <summary>
    /// 去广告开关生效。与旧的内联实现相比只多做了一件事：日志按「状态」去重 ——
    /// 连点 10 次不会刷 10 行，只在最终状态与上次不同时写一行。
    /// </summary>
    bool? _adBlockLogged;
    void ApplyAdBlock()
    {
        var on = C("webAdBlock");
        if (browserPage is not null) _ = browserPage.Session.SetAdBlockAsync(on);
        else PageScripts.AdBlockEnabled = on;
        if (_adBlockLogged == on) return;
        _adBlockLogged = on;
        AppendLog(on ? "✅ 网页去广告：已开启（新页面自动生效）" : "网页去广告：已关闭");
    }


    /// <summary>构造期加载设置并套用到控件；失败静默降级到默认值。</summary>
    void LoadSettings()
    {
        AppSettings? s = null;
        string? readError = null;
        try
        {
            if (File.Exists(SettingsFile))
                s = JsonSerializer.Deserialize<AppSettings>(
                    File.ReadAllText(SettingsFile, Encoding.UTF8), SettingsJsonOpts);
        }
        catch (Exception e) { readError = e.Message; }

        s ??= new AppSettings();
        // 解析失败不能静默：用户会觉得「我上次明明改过设置」。默认值照用，但要留一行证据。
        if (readError is not null)
            AppendLog($"⚠ 设置文件无法解析，已按默认值启动（原文件未被覆盖，修好或删掉后重启即可）：{readError}");
        _orchestratorSetting = s.AnalysisOrchestrator ?? "";

        // 整段恢复都关掉「即时生效」：控件赋值会触发 CheckedChanged / ValueChanged，
        // 那些处理函数会去起停监听、注入脚本、写日志 —— 启动时一次性跑十几遍纯属浪费，
        // 而且顺序还依赖控件创建次序。这里只负责把值填进控件，运行期副作用由构造函数
        // 末尾的 SyncMcp / SyncBridge 统一套一次。
        loading = true;
        try
        {
            // 引擎选择 / 路径：存档值优先，缺省走探测默认值。
            txtExe.Text = string.IsNullOrWhiteSpace(s.Executable) ? DetectReExecutable() : s.Executable;
            txtWorkDir.Text = string.IsNullOrWhiteSpace(s.WorkDir) ? DefaultWorkDir() : s.WorkDir;
            txtMux.Text = s.MuxFile ?? "";
            // 老存档里 homeUrl 可能是空串（那时还没默认主页），不能因此让首页按钮失效
            txtHome.Text = string.IsNullOrWhiteSpace(s.HomeUrl) ? DefaultHomeUrl : s.HomeUrl;

            // 指纹策略：存档值是枚举名；老配置没有这个字段 → Auto（默认）
            cmbFingerprint.SelectedIndex = (Enum.TryParse<ImpersonateMode>(s.Fingerprint, out var mode) ? mode : ImpersonateMode.Auto)
                switch
                {
                    ImpersonateMode.Chrome => 1,
                    ImpersonateMode.Off => 2,
                    _ => 0,
                };

            SetNud(nudConc, s.Concurrent, 1);
            SetNud(nudThreads, s.Threads, 32);
            SetNud(nudRetry, s.Retry, 3);
            SetNud(nudTimeout, s.Timeout, 100);
            SetNud(nudSpeed, s.Speed, 0);
            // 0 是有效值（= 关闭自动重试），不能用 SetNud（它把 ≤0 一律当缺省值），越界夹紧即可。
            nudAutoRetry.Value = Math.Clamp(s.AutoRetryRounds,
                (int)nudAutoRetry.Minimum, (int)nudAutoRetry.Maximum);
            concurrentLimit = Math.Max(1, (int)nudConc.Value);

            if (s.Toggles is not null)
                foreach (var kv in s.Toggles)
                    if (chk.TryGetValue(kv.Key, out var c)) c.Checked = kv.Value;
            // 顶层 UseYtDlp 与 Toggles["useYtDlp"] 双写：老版本/手工编辑的配置可能只有前者，
            // 只按 Toggles 恢复会让引擎选择与用户保存的值相反。
            if ((s.Toggles is null || !s.Toggles.ContainsKey("useYtDlp")) &&
                chk.TryGetValue("useYtDlp", out var engineToggle))
                engineToggle.Checked = s.UseYtDlp;

            nudMcpPort.Value = Math.Clamp(s.McpPort <= 0 ? McpDebugServer.DefaultPort : s.McpPort,
                (int)nudMcpPort.Minimum, (int)nudMcpPort.Maximum);
        }
        finally { loading = false; }

        // BuildUi 里的刷新发生在本次填充之前（那时 txtExe 还是空串），必须在这里补一次，
        // 否则右下角的 RE 状态点会一直显示灰色不可用。
        RefreshDependencyDots();
    }

    /// <summary>收集当前控件状态写入 settings.json；失败静默（PRD：不得阻断主流程）。</summary>
    void SaveSettings()
    {
        try
        {
            var s = new AppSettings
            {
                UseYtDlp = C("useYtDlp"),
                WorkDir = txtWorkDir.Text.Trim(),
                Executable = txtExe.Text.Trim(),
                MuxFile = txtMux.Text.Trim(),
                HomeUrl = txtHome.Text.Trim(),
                Concurrent = (int)nudConc.Value,
                Threads = (int)nudThreads.Value,
                Retry = (int)nudRetry.Value,
                Timeout = (int)nudTimeout.Value,
                Speed = (int)nudSpeed.Value,
                AutoRetryRounds = (int)nudAutoRetry.Value,
                Fingerprint = SelectedFingerprintMode().ToString(),
                McpPort = (int)nudMcpPort.Value,
                // 没有界面控件：原样带回去，否则每次「保存设置」都会把用户的编排器配置清空
                AnalysisOrchestrator = _orchestratorSetting,
                SplitterDistance = 280,
                AdvancedExpanded = false,
            };
            lock (chk)
                foreach (var kv in chk) s.Toggles[kv.Key] = kv.Value.Checked;

            var dir = Path.GetDirectoryName(SettingsFile)!;
            Directory.CreateDirectory(dir);
            ConfigGuard.Harden(dir);
            var tmp = SettingsFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(s, SettingsJsonOpts), new UTF8Encoding(false));
            File.Move(tmp, SettingsFile, true);
        }
        catch (Exception e)
        {
            // PRD 硬边界 5：持久化失败不得阻断主流程，退化为内存态即可；
            // 但必须给出可见提示，否则用户会误以为选项已经保存。
            try { Ui(() => AppendLog($"⚠ 保存设置失败：{e.Message}")); } catch { }
        }
    }

    /// <summary>
    /// 启动前置检查：随包引擎在不在。
    /// <para>
    /// 为什么要在启动时就查一次：这只在「点开始下载」时才被发现的缺失，用户看到的是
    /// 「窗口正常、按钮能点、下载立刻失败」，很像程序坏了。发布包（含 tools\ 目录）解压完整时
    /// 这三行不会出现；出现即说明只拿了 exe，或者杀软把 tools 里的 exe 删了。
    /// </para>
    /// <para>
    /// 只查「文件在不在」（RE / ffmpeg）。yt-dlp 可能是 <c>python -m yt_dlp</c>，纯文件检查会误报，
    /// 而且它本来就有异步探测 + 状态栏圆点，不在这里重复判定。
    /// </para>
    /// </summary>
    void WarnMissingTools()
    {
        var missing = new List<string>();
        var re = txtExe.Text.Trim();
        if (re.Length == 0 || !File.Exists(re)) missing.Add("N_m3u8DL-RE.exe（RE 引擎，默认下载引擎）");
        if (BundledTools.FindFfmpeg() is null) missing.Add("ffmpeg.exe（合并音视频必需）");
        if (missing.Count == 0) return;

        AppendLog("⚠ 缺少随包引擎：" + string.Join("、", missing));
        AppendLog($"   程序目录：{AppContext.BaseDirectory}");
        AppendLog("   发布包要整目录解压（M3U8DL.exe + tools\\ 一起）；若只拿了 exe，"
                  + "请重新解压完整包，或在「设置 → 路径与依赖」里指定引擎路径。");
        runLog.Write("[依赖] 启动检查缺少：" + string.Join("、", missing));
    }

    static void SetNud(NumericUpDown nud, int value, int fallback)    {
        var v = value <= 0 ? fallback : value;
        nud.Value = Math.Max(nud.Minimum, Math.Min(nud.Maximum, v));
    }

    /// <summary>默认保存目录：UserProfile/Downloads（硬编码路径清理后的约定）。</summary>
    static string DefaultWorkDir()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var downloads = Path.Combine(profile, "Downloads");
        return Directory.Exists(downloads) ? downloads : profile;
    }

    /// <summary>
    /// 默认 RE 路径。按「进程 PATH → 注册表 PATH → 程序自身目录 → 常见安装目录」四级探测，
    /// 找不到才返回空串（此时开跑 RE 模式会提示用户选择，见 EnsureReExecutable）。
    /// </summary>
    static string DetectReExecutable()
    {
        const string exe = "N_m3u8DL-RE.exe";

        // 1) 进程 PATH + 2) 注册表 PATH（见 FindOnPathAnywhere 的注释：进程 PATH 可能是登录时快照）
        var hit = FindOnPathAnywhere(exe);
        if (hit is not null) return hit;

        // 3) 程序自身目录 / 相邻的 tools、bin 子目录：把 RE 放在 GUI 旁边是最常见的便携用法
        var selfDir = AppContext.BaseDirectory;
        foreach (var d in new[] { selfDir, Path.Combine(selfDir, "tools"), Path.Combine(selfDir, "bin") })
        {
            try
            {
                var p = Path.Combine(d, exe);
                if (File.Exists(p)) return p;
            }
            catch { }
        }

        // 4) 常见安装位置。Fluent-M3U8 的解压目录带版本号（Fluent-M3U8-v0.11.0-Windows-x86_64），
        //    写死 "Fluent-M3U8" 必然漏掉，所以下面还要对目录名做一次通配匹配。
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var candidates = new List<string>
        {
            Path.Combine(pf, "N_m3u8DL-RE", exe),
            Path.Combine(pf, "N_m3u8DL-RE", "N_m3u8DL-RE", exe),
            Path.Combine(pf, "Fluent-M3U8", "tools", exe),
            Path.Combine(localApp, "Programs", exe),
            Path.Combine(localApp, "Programs", "N_m3u8DL-RE", exe),
            Path.Combine(localApp, "Fluent-M3U8", "tools", exe),
        };
        foreach (var c in candidates) if (File.Exists(c)) return c;

        foreach (var root in new[] { pf, pf86 })
        {
            if (string.IsNullOrEmpty(root)) continue;
            try
            {
                // OrderBy 只为结果稳定（文件系统枚举顺序不确定），与优先级无关
                foreach (var dir in Directory.EnumerateDirectories(root, "Fluent-M3U8*").OrderBy(x => x))
                {
                    var p = Path.Combine(dir, "tools", exe);
                    if (File.Exists(p)) return p;
                }
            }
            catch { }
        }
        return "";
    }

    /// <summary>PATH 里找可执行文件（进程 PATH 没命中时用注册表 PATH 兜底）。
    /// 实现见 <see cref="PathProbe"/>：Engine 探测 yt-dlp 走的是同一份逻辑，
    /// 否则会出现「状态点亮着却说找不到」的矛盾。
    /// </summary>
    static string? FindOnPathAnywhere(string name) => PathProbe.Find(name);

    /// <summary>从注册表的机器级 / 用户级 PATH 里找（绕开"进程 PATH 是登录快照"这个坑，测试用）。</summary>
    static string? FindInRegistryPath(string name) => PathProbe.FindInRegistryPath(name);

    /// <summary>
    /// 按设置里当前的「启用 / 端口」启停 MCP 调试服务，并刷新状态文案。
    /// 端口变了会先停旧监听再起新的（McpDebugServer.Start 内部处理），所以改完立刻生效。
    /// <para>
    /// 先比对"上次真正套用的配置"：开关和端口都没变就直接返回。
    /// 拖动数字框、或价格框失焦之类会重复触发 ValueChanged，每来一次都 Stop+Start 一遍
    /// <see cref="System.Net.HttpListener"/> 是没必要的抖动（起监听本身要几十毫秒，还会丢掉正在处理的请求）。
    /// </para>
    /// </summary>
    void SyncMcp()
    {
        var want = C("mcpEnabled");
        var port = (int)nudMcpPort.Value;
        if (_mcpApplied == (want, port) && McpDebugServer.IsRunning == want) { RefreshMcpState(); return; }
        _mcpApplied = (want, port);
        try
        {
            if (want) McpDebugServer.Start(port);
            else McpDebugServer.Stop();
        }
        catch (Exception e)
        {
            AppendLog("⚠ MCP 调试服务启动失败：" + e.Message);
        }
        RefreshMcpState();
    }

    /// <summary>设置浮层里的 MCP 状态行：运行中显示完整地址，未运行说明原因。</summary>
    void RefreshMcpState()
    {
        if (lblMcpState.IsDisposed) return;
        var running = McpDebugServer.IsRunning;
        lblMcpState.Text = running
            ? $"运行中 · {McpDebugServer.Endpoint}  ← 把这一条填进 AI 工具的 MCP 配置"
            : C("mcpEnabled")
                ? $"未启动：端口 {nudMcpPort.Value} 可能已被其它程序占用，换一个端口试试"
                : "已关闭（勾选上面的开关即启动，无需重装扩展）";
        lblMcpState.ForeColor = running ? Theme.Done : Theme.TextMuted;
        btnMcpCopy.Enabled = running;
    }

    /// <summary>复制 MCP 地址：用户要把它粘进 MCP 客户端配置里。</summary>
    void CopyMcpEndpoint()
    {
        var text = McpDebugServer.Endpoint;
        try
        {
            Clipboard.SetText(text);
            AppendLog($"📋 已复制 MCP 地址：{text}");
        }
        catch (Exception e)
        {
            MessageBox.Show(this, "剪贴板被占用，复制失败：" + e.Message, "MCP", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
