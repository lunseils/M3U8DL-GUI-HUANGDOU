using System.Diagnostics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using M3U8DL.Browser;

namespace M3U8DL;

/// <summary>
/// 主窗体。反射契约要求字段与关键方法定义在本类型本身 —— 采用 partial class 拆分到
/// MainForm.Layout.cs / .Queue.cs / .Download.cs / .Persistence.cs，编译后同属一个类型。
/// 本文件保留：字段声明、常量、构造、事件接线、UI 状态刷新、日志、工具方法。
/// </summary>
internal sealed partial class MainForm : Form
{
    // 硬编码路径常量已移除：默认值改由 PATH/常见目录探测 + UserProfile/Downloads，
    // 持久化在独立的 settings.json（见 MainForm.Settings.cs）。
    const int MaxLogLines = 5000;
    /// <summary>
    /// 超过这个行数才裁剪，一次裁回 <see cref="MaxLogLines"/>。
    /// 原来「超过上限就裁一行」等于稳态下每追加一行都重排整个 RichTextBox
    /// （定位行首 + 选中 + 删除都是 O(全文)），日志一长界面就越来越卡。
    /// 现在平均每 500 行才裁一次，单次成本被摊薄到可以忽略。
    /// </summary>
    const int MaxLogLinesSlack = MaxLogLines + MaxLogLines / 10;
    const int QueuePollMs = 200;

    static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    // ---------- 控件 ----------
    readonly TextBox txtExe = Theme.Field();
    readonly TextBox txtWorkDir = Theme.Field();
    readonly TextBox txtMux = Theme.Field();
    /// <summary>内置浏览器的主页地址（浏览器页左上角那个房子按钮跳这里）。</summary>
    readonly TextBox txtHome = Theme.Field();
    /// <summary>yt-dlp 指纹策略：自动匹配 UA / 固定 Chrome / 关闭。</summary>
    readonly ComboBox cmbFingerprint = Theme.Combo("自动匹配任务 UA", "固定 Chrome 指纹", "关闭指纹模拟");
    readonly DataGridView grid = new BufferedGrid();
    readonly NumericUpDown nudConc = new() { Minimum = 1, Maximum = 20, Value = 1, Width = 80 };
    /// <summary>
    /// 状态栏里的「并发」控件：与设置浮层里的 <see cref="nudConc"/> 是同一个值的两个入口，
    /// 双向同步。批次调度每轮都重读 concurrentLimit，所以下载中改动下一轮即生效。
    /// </summary>
    readonly NumericUpDown nudConcInline = new()
    {
        Minimum = 1, Maximum = 20, Value = 1, Width = 26,
        BorderStyle = BorderStyle.None, BackColor = Theme.Ghost, ForeColor = Theme.TextPrimary,
        Font = Theme.Fonts.Caption, TextAlign = HorizontalAlignment.Center,
        // 不参与 Tab 链：否则窗体启动时焦点会落进来，UpDownBase 自动全选 → 状态栏上
        // 出现一块难看的蓝色高亮。鼠标点击后仍可正常输入。
        TabStop = false,
    };
    bool syncingConc;
    readonly NumericUpDown nudThreads = new() { Minimum = 1, Maximum = 100, Value = 32, Width = 90 };
    readonly NumericUpDown nudRetry = new() { Minimum = 1, Maximum = 100, Value = 3, Width = 90 };
    readonly NumericUpDown nudTimeout = new() { Minimum = 1, Maximum = 300, Value = 100, Width = 90 };
    readonly NumericUpDown nudSpeed = new() { Minimum = 0, Maximum = 10000, Value = 0, Width = 100 };
    // 「失败自动重试」的轮数（0 = 关闭）。与 nudRetry（引擎内部单任务重试次数）是两个概念。
    readonly NumericUpDown nudAutoRetry = new() { Minimum = 0, Maximum = 5, Value = 1, Width = 90 };
    /// <summary>MCP 调试服务端口。改端口后点「应用」即时重启监听。</summary>
    readonly NumericUpDown nudMcpPort = new()
    {
        Minimum = 1024, Maximum = 65535, Value = McpDebugServer.DefaultPort, Width = 90,
    };
    /// <summary>MCP 服务状态（运行中 / 已停止 + 完整地址）。</summary>
    readonly Label lblMcpState = new()
    {
        Text = "", AutoSize = true, ForeColor = Theme.TextMuted, Font = Theme.Fonts.Caption,
        Margin = new Padding(8, 6, 6, 0),
    };
    /// <summary>「复制 MCP 地址」按钮：把 http://127.0.0.1:端口/mcp 复制到剪贴板，直接贴进 AI 工具。</summary>
    readonly Button btnMcpCopy = Theme.Button("复制地址", autoSize: false);
    readonly Button btnStart = Theme.Button("开始队列下载", Theme.Primary, Color.White);
    readonly RichTextBox txtLog = new()
    {
        ReadOnly = true,
        BorderStyle = BorderStyle.FixedSingle,
        BackColor = Theme.LogBg,
        ForeColor = Theme.Text,
        Font = new Font("Consolas", 10F),
        Dock = DockStyle.Fill,
    };
    readonly Dictionary<string, CheckBox> chk = [];
    /// <summary>控件提示气泡。必须作为字段持有，局部变量会被 GC 回收导致提示失效。</summary>
    readonly ToolTip tips = new();
    /// <summary>详细日志（命令行 / 引擎原始输出）。只写文件，界面上不显示。</summary>
    readonly RunLog runLog = new();

    // ---------- 状态 ----------
    readonly List<DownloadTask> queue = [];
    readonly object queueLock = new();
    readonly object rowLock = new();
    /// <summary>任务 id → 令牌。下载中删除/排序会让行号漂移，所以身份一律用任务 id。</summary>
    readonly Dictionary<int, int> rowToken = [];
    /// <summary>任务 id → 当前速率（字节/秒）。只存「测得出」的，收尾时剔除，用于底部状态栏汇总。</summary>
    readonly Dictionary<int, long> speeds = [];
    readonly Engine engine;
    volatile bool batchRunning;
    /// <summary>「开始下载」正在跑前置检查（含 await 的异步 yt-dlp 探测）：挡住探测期间的重入。</summary>
    volatile bool batchStarting;
    int batchEpoch;
    int concurrentLimit = 1;
    /// <summary>本批次参与调度的任务 id 集合（添加/删除任务时同步增删，不随行号漂移）。</summary>
    HashSet<int> batchRows = [];
    /// <summary>
    /// 保护 <see cref="batchRows"/>。<c>HashSet</c> 不是线程安全容器：UI 线程在「加载任务 / 删除 /
    /// 清空」里增删，而批次工作线程同时在 <c>Contains</c> 里读 —— 边写边读会读到撕裂的内部状态
    /// （表现为某个任务莫名不在批次里、汇总少算，极端情况下抛 InvalidOperationException）。
    /// </summary>
    readonly object batchGate = new();

    // ---- batchRows 的唯一出入口：所有调用点（含批次工作线程）都必须走这里 ----
    bool InBatch(int id) { lock (batchGate) return batchRows.Contains(id); }
    void BatchAdd(int id) { lock (batchGate) batchRows.Add(id); }
    void BatchRemove(int id) { lock (batchGate) batchRows.Remove(id); }
    void BatchClear() { lock (batchGate) batchRows.Clear(); }
    int BatchCount { get { lock (batchGate) return batchRows.Count; } }
    void BatchSet(IEnumerable<int> ids)
    {
        lock (batchGate)
        {
            batchRows.Clear();
            foreach (var id in ids) batchRows.Add(id);
        }
    }
    bool updating;
    bool loading;
    int logLines;
    /// <summary>任务 id 发号器。任务一旦入队 id 不再变化，删除也不会复用。</summary>
    int taskSeq;
    /// <summary>
    /// PATH 级依赖（yt-dlp / ffmpeg）的就绪状态缓存。
    /// 探测一次要走 PATH + 两级注册表，不能挂在 txtExe.TextChanged 上每次按键都跑一遍
    /// （用户敲 20 个字符就是 100 多次注册表读取，输入框会肉眼可见地卡）。
    /// RE 路径只做 File.Exists，随输入实时更新，无需缓存。
    /// </summary>
    bool ytDlpOnPath;
    bool ffmpegOnPath;
    bool depsProbed;
    /// <summary>后台正在重探 PATH 依赖（打开设置浮层时触发）：防重入，避免连点「设置」起一堆探测线程。</summary>
    bool depsProbing;
    /// <summary>托盘图标：首次最小化时才创建（测试/纯命令行场景不留托盘残影）。</summary>
    NotifyIcon? tray;
    /// <summary>浏览器插件接收端。null = 未开启（设置里关掉或启动失败）。</summary>
    BridgeServer? bridge;
    /// <summary>插件推送的聚合计时器：静默窗口到点后把这一批并成一条通知。</summary>
    readonly System.Windows.Forms.Timer pushAggTimer = new() { Interval = 300 };
    readonly PushDigest pushDigest = new();
    DateTime pushFirstAt;
    DateTime pushLastAt;
    /// <summary>最后一条推送后安静多久算这一批说完了。</summary>
    static readonly TimeSpan PushQuiet = TimeSpan.FromMilliseconds(1200);
    /// <summary>声明了集数但一直没收齐时的兜底上限（某几集抓失败时，通知不能永远不来）。</summary>
    static readonly TimeSpan PushMaxWait = TimeSpan.FromSeconds(8);
    /// <summary>真正退出中（区别于「收进托盘」）。</summary>
    bool exiting;
    /// <summary>
    /// 这次启动是被浏览器插件 <c>m3u8dl://</c> 拉起来的。
    /// 只影响「首次」启动接收端：用户手点快捷方式时该怎么算还怎么算。
    /// </summary>
    bool wokenByBrowser;

    public MainForm() : this(false) { }

    /// <param name="wokenByBrowser">
    /// true = 由浏览器插件唤醒启动。此时用户正等着任务进队列，接收端即使被设置关掉也要临时开一次，
    /// 否则「唤醒了却推不进来」比不唤醒更让人困惑。
    /// </param>
    public MainForm(bool wokenByBrowser)
    {
        this.wokenByBrowser = wokenByBrowser;

        // 运行痕迹要最先写：后面任何一步（建控件、读设置、起浏览器）都可能出事，
        // 痕迹一旦提前落盘，下次启动就能判断「上一次是崩了还是被别人杀了」。
        if (RunTrace.Begin() is { Length: > 0 } stale) runLog.Write("[运行] " + stale);
        runLog.Write($"[运行] 启动 · PID {Environment.ProcessId} · 命令行参数 {Environment.GetCommandLineArgs().Length - 1} 个");

        Font = new Font("Microsoft YaHei UI", 9F);
        StartPosition = FormStartPosition.CenterScreen;
        // ClientSize 1400×1050；最小 1200×720 —— 比上一版（1120）宽 80：
        // 工具栏右侧新增了「yt-dlp 引擎」开关，8 个文字按钮 + 引擎开关 + 开始下载
        // 在 1200 宽下仍有 40px 余量，1120 则会把「清除缓存」压到「开始下载」底下。
        // 1400×1050：加宽加高的增量按需求主要给右侧结果表与日志（见 BrowserPage 的分栏模型）。
        MinimumSize = new Size(1200, 720);
        ClientSize = new Size(1400, 1050);
        AutoScaleMode = AutoScaleMode.Dpi;

        engine = new Engine(
            msg => Ui(() => AppendLog(msg)),
            (row, st) => Ui(() => SetStatus(row, st)),
            (row, pct) => Ui(() => SetProgress(row, pct)),
            (row, bps) => Ui(() => SetSpeed(row, bps)),
            () => batchRunning,
            detail: AppendDetail);

        BuildUi();
        LoadSettings(); // S6：先套用独立 settings.json（含默认路径探测），再载入任务
        // 依赖预检：随包引擎缺失要在启动时说清楚（否则表现为「点开始就失败」）
        WarnMissingTools();
        // 首页 = 内置浏览器（真实运行）；自动化环境（AutoInitDefault=false）留在下载页，
        // 免得无人值守的测试去拉 WebView2 子进程。
        SelectPage(BrowserPage.AutoInitDefault ? PageBrowser : PageDownload);
        SyncMcp();      // MCP 端口/开关来自 settings.json，读进来之后再启停
        LoadTasks();
        // 载入完任务后必须刷新一次状态栏：否则启动时永远停在初始文案「就绪」，
        // 连「共 N 个任务」都不显示（AddTask 只在 batchRunning 时才刷新）。
        UpdateQueueStatusLabel();

        // 表格兜底：单元格格式化/类型转换失败时，WinForms 默认会弹一个模态框把界面卡住
        //（“To replace this default dialog please handle the DataError event.”），
        // 而且异常只在那一个框里、日志里什么都没有。这里改成吞掉 + 写界面日志。
        GridSafety.Attach(grid, AppendLog, "队列");
        GridSafety.Attach(seriesGrid, AppendLog, "剧集");

        // 打包产物自检：把几个「按名字加载」的框架程序集提前点一遍。
        // exe 在运行期间被覆盖（更新过程序却还开着旧实例）时它们会取不到，
        // 那种错误通常要等用户点开某个界面才爆发，很难联想到「没重启」。
        if (RuntimeProbe.Run() is { } probeProblem)
            AppendLog($"⚠ 运行时自检未通过：{probeProblem}。请完全退出本程序后重新启动；仍有问题请把这一行发给我。");

        // BUG-9：后台静默预热 yt-dlp 探测（PATH/Python 枚举 + 进程探测全部异步，不占用 UI 线程）。
        // 预热只填缓存；StartBatch 会 await 同一次探测（single-flight），不会重复起进程。
        _ = Task.Run(() =>
        {
            try { engine.PrewarmYtDlp(); } catch { }
        });

        // 插件接收端要在设置加载完之后起：勾选状态来自 settings.json
        pushAggTimer.Tick += (_, _) => FlushPushDigest();
        SyncBridge();

        // 被插件再次唤醒（或用户又点了一次快捷方式）时，把已在跑的窗口拉到前台。
        // 回调在工作线程上，必须回 UI 线程动窗体。
        Activation.ListenShow(() => Ui(() =>
        {
            if (WindowState == FormWindowState.Minimized) RestoreFromTray();
            else
            {
                ShowInTaskbar = true;
                Show();
                WindowState = FormWindowState.Normal;
                Activate();
                BringToFront();
            }
        }));

        if (wokenByBrowser)
        {
            AppendLog("🧩 已由浏览器插件唤醒");
            wokenByBrowser = false;   // 「临时强开接收端」只对启动那一次生效
        }
    }

    bool C(string key) => chk.TryGetValue(key, out var c) && c.Checked;
    // ============================================================
    // 状态刷新
    // ============================================================
    /// <summary>
    /// 表格列索引。原先各处直接写 0~3 裸数字，加一列就得靠记忆把所有位置找全，
    /// 漏一个就写到隔壁列上。顺序必须与 BuildUi 里 Columns.Add 的顺序一致。
    /// </summary>
    const int ColName = 0, ColStatus = 1, ColProgress = 2, ColSpeed = 3, ColSize = 4;

    static Color StatusColor(string status) => status switch
    {
        "完成" => Theme.Done,
        "失败" => Theme.Danger,
        "下载中" => Theme.Primary,
        "已取消" => Theme.Cancel,
        _ => Theme.Muted,
    };

    /// <summary>
    /// 任务 id → 当前行号；任务已被删除返回 -1。
    /// 下载中允许随时删除/排序任务，行号会变，所以所有异步回调（引擎状态、进度、大小）
    /// 都先按 id 反查行号，查不到就静默丢弃 —— 绝不把结果写到别人的行上。
    /// </summary>
    int RowOf(int id)
    {
        lock (queueLock)
        {
            for (var i = 0; i < queue.Count; i++)
                if (queue[i].Id == id) return i;
        }
        return -1;
    }

    bool TaskExists(int id) => RowOf(id) >= 0;

    /// <summary>队列长度快照（后台线程读 Count 也要走锁：List 扩容瞬间读 Count 并不保证看到一致值）。</summary>
    int QueueCount
    {
        get { lock (queueLock) return queue.Count; }
    }

    DownloadTask? TaskById(int id)
    {
        lock (queueLock)
            foreach (var t in queue)
                if (t.Id == id) return t;
        return null;
    }

    void SetStatus(int id, string text)
    {
        var row = RowOf(id);
        if (row < 0) return;   // 任务已被删掉：结果直接丢弃
        lock (queueLock) queue[row].Status = text;
        var terminal = text is "完成" or "失败" or "已取消";
        if (row < grid.Rows.Count)
        {
            updating = true;
            try
            {
                var r = grid.Rows[row];
                r.Cells[ColStatus].Value = text;
                r.Cells[ColStatus].Style.ForeColor = StatusColor(text);
                if (text == "完成")
                {
                    r.Cells[ColProgress].Value = "100%";
                    r.Cells[ColProgress].Style.ForeColor = Theme.Done;
                }
                else if (text is "失败" or "已取消")
                {
                    var cur = Convert.ToString(r.Cells[ColProgress].Value) ?? "";
                    if (!cur.EndsWith('%')) r.Cells[ColProgress].Value = "—";
                    r.Cells[ColProgress].Style.ForeColor = Theme.Cancel;
                }
                // 终态没有速率可言，留着最后那一帧数字会让人以为还在跑
                if (terminal) r.Cells[ColSpeed].Value = "—";
            }
            finally { updating = false; }
        }
        if (terminal)
        {
            lock (queueLock) speeds.Remove(id);   // 同时把这条从底部「总速度」里剔掉
            SaveTasks();
        }
        UpdateQueueStatusLabel();
    }

    void SetProgress(int id, double pct)
    {
        var row = RowOf(id);
        if (row >= 0 && row < grid.Rows.Count)
        {
            updating = true;
            try
            {
                var text = Math.Abs(pct - Math.Round(pct)) < 0.05
                    ? FormattableString.Invariant($"{Math.Round(pct):0}%")
                    : FormattableString.Invariant($"{pct:0.0}%");
                grid.Rows[row].Cells[ColProgress].Value = text;
                grid.Rows[row].Cells[ColProgress].Style.ForeColor = pct >= 100 ? Theme.Done : Theme.Primary;
            }
            finally { updating = false; }
        }
    }

    void SetSize(int id, long size, int count)
    {
        var row = RowOf(id);
        if (row < 0 || row >= grid.Rows.Count) return;
        updating = true;
        try
        {
            var text = Naming.FmtSize(size);
            if (count > 1) text += $" · {count} 项";
            grid.Rows[row].Cells[ColSize].Value = text;
            grid.Rows[row].Cells[ColSize].Style.ForeColor = Theme.Size;
        }
        finally { updating = false; }
    }

    /// <summary>
    /// 逐任务速率回写。bps &lt;= 0 表示「此刻测不出」（刚起步引擎给 NA/0，或已收尾），
    /// 显示占位符并把该任务从总速度里剔除 —— 不显示 0 B/s，那看起来像卡死。
    /// </summary>
    void SetSpeed(int id, long bps)
    {
        lock (queueLock)
        {
            if (bps > 0) speeds[id] = bps;
            else speeds.Remove(id);
        }
        var row = RowOf(id);
        if (row >= 0 && row < grid.Rows.Count)
        {
            updating = true;
            try
            {
                var cell = grid.Rows[row].Cells[ColSpeed];
                cell.Value = Naming.FmtSpeed(bps);
                cell.Style.ForeColor = bps > 0 ? Theme.Primary : Theme.Muted;
            }
            finally { updating = false; }
        }
        UpdateRunStatusText();
    }

    /// <summary>当前所有在跑任务的速率合计（字节/秒）。</summary>
    long TotalSpeed()
    {
        lock (queueLock)
        {
            long sum = 0;
            foreach (var v in speeds.Values) sum += v;
            return sum;
        }
    }

    /// <summary>
    /// 底部状态栏与浏览器页日志条右端的两路文案。
    /// <para>
    /// 需求（2026-12-13 第二轮）：把原来「图一 / 图二」的位置互换 ——
    /// 浏览器自己的状态（「内置浏览器就绪 · 已打开主页 …」）搬到窗口底部状态栏（整窗宽度，
    /// 网址不会被截成省略号）；「就绪 · 共 N 个任务」这类<b>队列</b>状态搬到浏览器页分析日志条的
    /// 右端（它就在「提交下载」按钮正下方）。「并发」小方块不动，仍在底栏。
    /// </para>
    /// </summary>
    string queueStatusText = "就绪";
    string browserStatusText = "";

    /// <summary>把两路文案各自送到位。切页、队列变化、浏览器状态变化都走这里。</summary>
    void ApplyStatusBar()
    {
        if (lblStatus is null) return;
        // 浏览器页才显示浏览器状态；下载页 / 还没有浏览器状态时老实显示队列状态
        lblStatus.Text = currentPage == PageBrowser && browserStatusText.Length > 0
            ? browserStatusText
            : queueStatusText;
        browserPage?.SetQueueStatus(queueStatusText);
    }

    /// <summary>浏览器页上报的状态（初始化完成、提交结果、脚本匹配中…）。</summary>
    void SetBrowserPageStatus(string text)
    {
        browserStatusText = text ?? "";
        ApplyStatusBar();
    }

    /// <summary>队列状态文案（不含「哪一页正在显示」这层）：测试用来核对计数。</summary>
    internal string QueueStatusForTest => queueStatusText;

    void UpdateQueueStatusLabel()
    {
        // 左栏「剧集队列」跟着队列走：新增 / 删除 / 清空 / 状态回写都会走到这里，
        // 所以挂在入口处统一刷新（内部有指纹比对，指纹没变就是空转）。
        // 注意：速率回写不走这里 —— 它只调 UpdateRunStatusText（见 SetSpeed）。
        RefreshSeriesList();
        UpdateRunStatusText();
    }

    /// <summary>
    /// 只重算底部状态栏的文字。速率回写每 200ms 一次，走到这里就够 ——
    /// 剧集分组的「3 集下载中」只看状态、不看速率，没必要跟着重建表格
    /// （重建会分配整份快照 + 拼指纹，多任务并发时白白占 UI 线程）。
    /// </summary>
    void UpdateRunStatusText()
    {
        // S4 双态按钮：btnStart 文案由 SetBatchButtons 统一维护（开始下载 / 停止下载），
        // 这里只更新底部状态栏文字与进度，不再改写按钮 Text。
        if (!batchRunning)
        {
            queueStatusText = $"就绪 · 共 {QueueCount} 个任务";
            ApplyStatusBar();
            return;
        }
        // 按「当前队列顺序」取本批次的任务：下载中删过任务、排过序也不会算错序号（内部用任务 id 匹配）
        List<(int Row, string Status)> items;
        int totalCount;
        lock (queueLock)
        {
            totalCount = queue.Count;
            items = queue.Select((t, i) => (t, i)).Where(x => InBatch(x.t.Id))
                         .Select(x => (x.i, x.t.Status)).OrderBy(x => x.i).ToList();
        }
        if (items.Count == 0)
        {
            queueStatusText = $"运行中 · 共 {totalCount} 个任务";
            ApplyStatusBar();
            return;
        }
        int? downloadingPos = null;
        var doneCount = 0;
        for (var pos = 1; pos <= items.Count; pos++)
        {
            var st = items[pos - 1].Status;
            if (st == "下载中" && downloadingPos is null) downloadingPos = pos;
            else if (st is "完成" or "失败" or "已取消") doneCount++;
        }
        var total = items.Count;
        queueStatusText = downloadingPos is not null
            ? $"运行中 · 正在下载 {downloadingPos}/{total}"
            : doneCount >= total
                ? $"完成 · {total}/{total}"
                : $"运行中 · {Math.Min(doneCount + 1, total)}/{total}";
        // 汇总速率：单任务看行内那一列，多任务并发时这里给出总吞吐
        var spd = TotalSpeed();
        if (spd > 0) queueStatusText += $" · ↓ {Naming.FmtSpeed(spd)}";
        ApplyStatusBar();
    }

    // ============================================================
    // 日志
    // ============================================================
    /// <summary>界面日志：只放人看的信息（开始 / 里程碑 / 完成 / 失败原因），不放引擎原始输出。</summary>
    void AppendLog(string text)
    {
        if (logLines > MaxLogLinesSlack) TrimLog();
        txtLog.AppendText(text + Environment.NewLine);
        // BUG-12：text 常含换行，按实际行数累加，TrimLog 才能按行正确裁剪
        logLines += text.Count(ch => ch == '\n') + 1;
        txtLog.SelectionStart = txtLog.TextLength;
        txtLog.ScrollToCaret();
    }

    /// <summary>详细日志：命令行、引擎每一行输出、参数探测结果。只写文件，界面保持清爽。</summary>
    void AppendDetail(string text) => runLog.Write(text);

    /// <summary>打开本次运行的详细日志文件（未产生日志时给出提示，而不是打开一个空文件）。</summary>
    void OpenDetailLog()
    {
        if (runLog.FilePath is null || !File.Exists(runLog.FilePath))
        {
            AppendLog("ℹ 本次还没有详细日志；开始一次下载后会生成，点这里即可打开。");
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(runLog.FilePath) { UseShellExecute = true });
        }
        catch (Exception e)
        {
            AppendLog($"⚠ 打开详细日志失败：{e.Message}（路径：{runLog.FilePath}）");
        }
    }

    // ============================================================
    // 浏览器插件接收端
    // ============================================================

    /// <summary>按设置启停接收端。勾选框状态变化与启动时各调一次。</summary>
    void SyncBridge()
    {
        // 被浏览器插件唤醒这一次，哪怕设置里关着也临时开：用户此刻的意图就是把任务推过来。
        // 只对启动那一次生效 —— 之后用户在设置里取消勾选，仍然照做（不能一直强开）。
        var forced = wokenByBrowser;
        var want = C("browserBridge") || forced;
        if (forced && !C("browserBridge"))
            AppendLog("🧩 由浏览器插件唤醒：本次临时开启接收端（设置里的「接收浏览器插件推送」仍是关闭状态）");

        if (want && bridge is null)
        {
            var server = new BridgeServer(IngestFromBrowser, AppendDetail);
            if (server.Start(BridgeServer.DefaultPort) > 0)
            {
                bridge = server;
                // 只在真正开启时打一行：这是用户需要知道的信息（插件该往哪推）
                AppendLog($"🧩 已开启浏览器插件接收端 · http://127.0.0.1:{server.Port}");
            }
            else
            {
                server.Dispose();
                AppendLog("⚠ 浏览器插件接收端启动失败：18923~18932 端口全被占用");
            }
        }
        else if (!want && bridge is not null)
        {
            bridge.Dispose();
            bridge = null;
            AppendLog("🧩 浏览器插件接收端已关闭");
        }
    }

    /// <summary>
    /// 插件推来的任务 → 入队。调用方是网络线程，而 AddTaskLines 要写 DataGridView，
    /// 必须同步封送到 UI 线程再把结果回给 HTTP 响应（不能 BeginInvoke，那样响应里没有 added 计数）。
    /// </summary>
    (int Added, List<string> Skipped) IngestFromBrowser(BridgePush push)
    {
        var empty = (0, new List<string>());
        if (IsDisposed || Disposing || !IsHandleCreated) return empty;
        try
        {
            if (InvokeRequired) return (ValueTuple<int, List<string>>)Invoke(new Func<(int, List<string>)>(() => ApplyBrowserTasks(push)))!;
            return ApplyBrowserTasks(push);
        }
        catch
        {
            return empty;
        }
    }

    /// <summary>
    /// 只管入队与累计，通知交给 <see cref="pushAggTimer"/> 结算。
    /// 一集一条地写日志/弹气泡会把日志刷满，用户也看不出「这次抓的是哪部剧、多少集」。
    /// </summary>
    (int Added, List<string> Skipped) ApplyBrowserTasks(BridgePush push)
    {
        // 插件推送额外按「任务名」判重：同一集在面板里可能出两条不同的流（路径与 token 都不同），
        // 光按地址判重拦不住，队列里就会冒出两条「剧名 第08集」。
        var result = AddTaskLines(push.Text, skipSameName: true);
        pushDigest.Add(push.Title, push.Total, result.Added, result.Skipped.Count);

        var now = DateTime.UtcNow;
        if (pushDigest.Got == result.Added + result.Skipped.Count) pushFirstAt = now;   // 这一批的第一条
        pushLastAt = now;
        pushAggTimer.Stop();
        pushAggTimer.Start();
        return result;
    }

    /// <summary>
    /// 结算这一批推送：一次日志 + 一个气泡。
    /// 收齐了立刻说；没抓齐（有几集失败）最多等 <see cref="PushMaxWait"/> 再说，免得通知永远不来。
    /// </summary>
    void FlushPushDigest()
    {
        pushAggTimer.Stop();
        var now = DateTime.UtcNow;
        // 还没到点就继续排队等：计时器是一次性的，这里不重启就再也不会结算了
        if (!pushDigest.ReadyToFlush(now - pushLastAt, now - pushFirstAt, PushQuiet, PushMaxWait))
        {
            pushAggTimer.Start();
            return;
        }

        var msg = pushDigest.Message();
        var added = pushDigest.Added;
        pushDigest.Reset();

        AppendLog(msg);
        // 窗口在托盘时用户看不到日志，给个气泡；窗口可见时日志已经够醒目
        if (added > 0 && tray is { Visible: true } && !Visible)
            tray.ShowBalloonTip(3000, "M3U8 批量下载器", msg.Replace("🧩 ", ""), ToolTipIcon.Info);
    }

    void TrimLog()
    {
        var excess = logLines - MaxLogLines;
        if (excess <= 0) return;
        try
        {
            var idx = txtLog.GetFirstCharIndexFromLine(excess);
            if (idx <= 0)
            {
                // 计数器与真实行数漂移（多行日志 / 撤销）：按真实行数校正一次，
                // 否则计数永远大于实际行数，每次追加都要白跑一趟裁剪
                var actual = txtLog.GetLineFromCharIndex(txtLog.TextLength) + 1;
                logLines = actual;
                excess = actual - MaxLogLines;
                if (excess <= 0) return;
                idx = txtLog.GetFirstCharIndexFromLine(excess);
                if (idx <= 0) return;
            }
            txtLog.Select(0, idx);
            txtLog.SelectedText = "";
            logLines -= excess;
        }
        catch { }
    }

    // ============================================================
    // 杂项
    // ============================================================
#if DEBUG
    /// <summary>调试用：导出控件树的几何信息（仅 DEBUG 构建；默认写入临时目录，不再硬编码 C:\tmp）。</summary>
    public void DumpLayout(string? path = null)
    {
        path ??= Path.Combine(Path.GetTempPath(), "m3u8dl-layout.txt");
        using var w = new StreamWriter(path);
        void Walk(Control c, int depth)
        {
            w.WriteLine($"{new string(' ', depth * 2)}{c.GetType().Name} [{(c as TextBox)?.Text}] bounds={c.Bounds} dock={c.Dock} auto={c.AutoSize} parent={(c.Parent?.GetType().Name ?? "-")}");
            foreach (Control ch in c.Controls) Walk(ch, depth + 1);
        }
        Walk(this, 0);
    }
#endif

    void Ui(Action a)
    {
        if (IsDisposed || Disposing) return;
        // 封送失败（句柄还没建 / 窗口正在销毁）与「动作本身抛异常」必须分开处理：
        // 原来一个 catch{} 把两者一起吞掉，UI 回调里的 NRE 会彻底消失 —— 界面少了一行状态、
        // 日志里什么都没有，排查时完全不知道发生过什么。
        if (InvokeRequired)
        {
            try { BeginInvoke(a); }
            // 句柄未建 / 窗口已销毁（ObjectDisposedException 是 InvalidOperationException 的子类，
            // 单独再写一个 catch 会被编译器判成不可达 CS0160）：都是正常现象，忽略封送失败。
            catch (InvalidOperationException) { }
            return;
        }
        try { a(); }
        catch (Exception e)
        {
            // 回到这里说明是 UI 线程上的同步执行；异常不能再抛（会变成未处理异常），
            // 但必须留下证据：详细日志 + 界面日志。两处各自兜住，避免「写日志本身又抛」。
            try { AppendDetail($"界面回调异常：{e}"); } catch { }
            try { AppendLog($"⚠ 界面回调异常：{e.GetType().Name} {e.Message}"); } catch { }
        }
    }

    /// <summary>
    /// BUG-7：同步版 UI 封送。用于必须在同一帧内完成"改终态 + 落盘"的关键路径，
    /// 避免 Ui()/BeginInvoke 的异步队列让 OnBatchFinished 抢先 SaveTasks 造成终态丢失竞态。
    /// Invoke 在句柄尚未创建/窗口销毁时会抛 InvalidOperationException，需吞掉。
    /// </summary>
    void UiSync(Action a)
    {
        if (IsDisposed || Disposing) return;
        try
        {
            if (InvokeRequired) Invoke(a);
            else a();
        }
        catch (InvalidOperationException) { }
    }

    // ============================================================
    // 系统托盘（「桌面状态栏」最小化）
    // ============================================================
    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        // 最小化 → 收进系统托盘并继续下载（可在「设置 → 通用 → 最小化到托盘」关掉）。
        if (WindowState == FormWindowState.Minimized && !exiting && !IsDisposed && C("minimizeToTray"))
            HideToTray();
    }

    /// <summary>
    /// 取程序图标：优先同目录 app.ico（便携版放了图标文件时），
    /// 否则从 exe 内嵌资源提取（csproj 的 ApplicationIcon 会嵌进去，单文件发布也能拿到）。
    /// 结果缓存：标题栏与托盘各要一份，重复 new Icon 会白占 GDI 句柄。
    /// </summary>
    internal static Icon? AppIcon()
    {
        if (appIconLoaded) return appIcon;
        appIconLoaded = true;
        try
        {
            var p = Path.Combine(AppContext.BaseDirectory, "app.ico");
            if (File.Exists(p)) return appIcon = new Icon(p);
        }
        catch { }
        try
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe) && File.Exists(exe))
                appIcon = Icon.ExtractAssociatedIcon(exe);
        }
        catch { }
        return appIcon;
    }

    static Icon? appIcon;
    static bool appIconLoaded;

    /// <summary>创建托盘图标（懒创建：没最小化过就不占系统托盘）。</summary>
    void EnsureTray()
    {
        if (tray is not null) return;
        var menu = new ContextMenuStrip();
        menu.Items.Add("显示主界面", null, (_, _) => RestoreFromTray());
        menu.Items.Add(new ToolStripSeparator());
        var miStart = menu.Items.Add("开始下载", null, (_, _) => { RestoreFromTray(); if (!batchRunning) StartBatch(); });
        var miStop = menu.Items.Add("停止下载", null, (_, _) => { if (batchRunning) StopBatch(); });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => ExitApp());
        menu.Opening += (_, _) =>
        {
            miStart.Enabled = !batchRunning;
            miStop.Enabled = batchRunning;
        };
        tray = new NotifyIcon
        {
            Icon = AppIcon() ?? SystemIcons.Application,
            Text = "M3U8 批量下载器",
            Visible = true,
            ContextMenuStrip = menu,
        };
        tray.DoubleClick += (_, _) => RestoreFromTray();
    }

    void HideToTray()
    {
        EnsureTray();
        ShowInTaskbar = false;
        Hide();
        try { tray?.ShowBalloonTip(1200, "已最小化到托盘", "下载仍在后台继续，双击托盘图标可恢复窗口。", ToolTipIcon.Info); }
        catch { }
    }

    void RestoreFromTray()
    {
        ShowInTaskbar = true;
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
        BringToFront();
    }

    void DisposeTray()
    {
        if (tray is null) return;
        try { tray.Visible = false; tray.Dispose(); } catch { }
        tray = null;
    }

    void ExitApp()
    {
        exiting = true;
        Close();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            RunTrace.Mark("[Dispose] 开始");
            bridge?.Dispose();   // 先停接收端：否则退出瞬间还可能有人往里推任务
            bridge = null;
            pushAggTimer.Stop();
            pushAggTimer.Dispose();
            reDotDebounce.Stop();
            reDotDebounce.Dispose();
            // 设置的合并生效定时器必须在窗口销毁前停掉并解除订阅：
            // 它是字段初始化器 new 出来的，不进 components 容器，Form 不会替我释放。
            // 留着它继续 Tick 就会在已释放的窗体上调 SyncMcp / ApplyAdBlock ——
            // 轻则抛 ObjectDisposedException 被吞，重则改到静态开关（PageScripts.AdBlockEnabled）
            // 污染下一个窗口实例。
            settingsApplyTimer.Stop();
            settingsApplyTimer.Dispose();
            DisposeTray();   // 托盘图标不释放会在任务栏留下"幽灵图标"
            // 先记账再收尾：RunTrace.End() 删掉痕迹文件后，下次启动就不会把这次当成「未正常退出」。
            // 顺序不能反 —— 万一 Dispose 后面那几步又出事，痕迹已经清了，下次就会误报。
            runLog.Write("[运行] 正常退出");
            RunTrace.End();
            runLog.Dispose();
            CookieJar.CleanAll();   // cookiejar 里是登录态，退出即清
        }
        base.Dispose(disposing);
    }

    /// <summary>
    /// PATH 里是否存在该可执行文件（进程 PATH + 注册表 PATH，自动补 .exe）。
    /// 注意扩展名：Windows 上 File.Exists("D:\...\ffmpeg") 恒为 false（File.Exists 不做 PATHEXT 解析），
    /// 所以 "ffmpeg" 这种没写扩展名的名字必须由 PathProbe 补 .exe —— 否则 PATH 里
    /// 明明有 ffmpeg.exe，也会在「开始下载」时误报"未在系统 PATH 中找到 FFmpeg"。
    /// 同时走注册表 PATH 兜底，避免进程 PATH 是登录快照导致的漏判。
    /// </summary>
    static bool OnPath(string name) => PathProbe.Exists(name);
}
