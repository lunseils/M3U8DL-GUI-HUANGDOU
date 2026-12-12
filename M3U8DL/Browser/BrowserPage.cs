using System.Diagnostics;
using System.Drawing;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace M3U8DL.Browser;

/// <summary>提交下载的结果，交给主窗体切页并写日志。</summary>
internal sealed record BrowserSubmit(int Added, int Skipped, int NoCookie, int Total);

/// <summary>
/// 内置浏览器页（首页）：左边浏览网页，右边列出 CDP 抓到的真实流，
/// 勾选后「提交下载」交给主程序队列；底部是分析日志。
/// <para>
/// 与旧版 <c>BrowserForm</c> 的区别：这里是一个可嵌入主窗体的 Panel，不再单开窗口，
/// 因此能和「下载队列」页自由切换 —— 用户在一个程序里完成「找资源 → 提交 → 看下载」。
/// </para>
/// <para>
/// 初始化（WebView2 环境 + CDP 订阅）是懒的：第一次真正显示时才做。
/// 测试与截图工具会把 <see cref="AutoInit"/> 关掉，避免在没有浏览器进程的环境里弹窗。
/// </para>
/// </summary>
internal sealed class BrowserPage : Panel
{
    readonly BrowserSession _session = new();
    readonly DataGridView _grid = new()
    {
        Dock = DockStyle.Fill,
        AllowUserToAddRows = false,
        AllowUserToDeleteRows = false,
        RowHeadersVisible = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        BackgroundColor = Color.White,
        BorderStyle = BorderStyle.None,
        EditMode = DataGridViewEditMode.EditProgrammatically,
    };
    /// <summary>
    /// 地址栏输入框。必须是多行：单行 TextBox 的高度由字体算死（约 23px），
    /// 放进 34px 的胶囊只能贴在上沿，文字偏高、胶囊下半截点不进去、行高一紧还会裁掉字脚。
    /// 多行 + <see cref="TextBoxLayout.CenterVertically"/> 才能填满胶囊并把文字摆到正中；
    /// 占位提示由 <see cref="PlaceholderBox"/> 自己画在同一帧、同一排版矩形上，
    /// 不会出现「提示居中、输入后文字偏上」的跳变。
    /// </summary>
    readonly PlaceholderBox _address = new()
    {
        Dock = DockStyle.Fill, BorderStyle = BorderStyle.None,
        Multiline = true, WordWrap = false, ScrollBars = ScrollBars.None, AcceptsReturn = false,
        Font = new Font("Microsoft YaHei UI", 10F), BackColor = Color.White,
        ForeColor = Color.FromArgb(32, 33, 36), Margin = Padding.Empty,
        Placeholder = "输入网址，回车打开",
    };
    /// <summary>
    /// 日志条标题栏右端的状态位。
    /// <para>
    /// 需求（2026-12-13）：结果列表底栏要<b>紧贴</b>分析日志条。原先它独占一条 26px 的白带，
    /// 正好夹在两者之间，把底栏顶离日志 26px。现在挂进日志条那行深色标题栏的右端 ——
    /// 位置上仍是「全页最底一条」，但不再占一行高度，底栏因此直接坐在日志条上。
    /// </para>
    /// <para>
    /// 需求（2026-12-13 第二轮）：这一格改显示<b>下载队列状态</b>（「就绪 · 共 N 个任务」/
    /// 「运行中 · 正在下载 2/5」）。它就在「提交下载」按钮正下方，看到提交完的队列数最自然；
    /// 浏览器自己的状态（「内置浏览器就绪 · 已打开主页 …」）则交给主窗体底部状态栏
    /// —— 那里有整窗宽度，网址不会被截成省略号。文字由 <see cref="SetQueueStatus"/> 写入。
    /// </para>
    /// </summary>
    readonly Label _status = new()
    {
        Dock = DockStyle.Right, Width = 460, AutoSize = false, AutoEllipsis = true,
        TextAlign = ContentAlignment.MiddleRight, Padding = new Padding(12, 0, 6, 0),
        ForeColor = Color.FromArgb(150, 163, 184), BackColor = Color.FromArgb(32, 38, 48),
        Font = new Font("Microsoft YaHei UI", 8.5F),
    };

    /// <summary>浏览器自己的状态文字（上一次 <see cref="OnStatus"/> 写了什么），转给主窗体底栏显示。</summary>
    string _statusText = "";

    /// <summary>
    /// 浏览器状态的下游：主窗体把它写进底部状态栏。为 null 时（单元测试直接 new BrowserPage）
    /// 就只记录在 <see cref="_statusText"/> 里，不碰任何主窗体控件。
    /// </summary>
    internal Action<string>? StatusSink;
    readonly Label _count = new()
    {
        Text = "已抓 0 条 · 已选 0 条", AutoSize = true,
        ForeColor = Color.FromArgb(95, 99, 104), Font = new Font("Microsoft YaHei UI", 9F),
        // 上边距由 CenterCountLabel() 按底栏高度算，这里只是初值
        Margin = new Padding(10, 14, 0, 0),
    };
    readonly SplitContainer _split = new() { Dock = DockStyle.Fill, BackColor = Color.FromArgb(232, 234, 237) };

    // ---- Edge 风格工具条 ----
    readonly Panel _bar = new() { Dock = DockStyle.Top, Height = 58, BackColor = Color.White };
    /// <summary>地址栏胶囊的水平内缩：让圆角两端不被里面的控件（锁图标 / ★ / 输入框）盖掉。</summary>
    const int OmniPadX = 12;
    /// <summary>
    /// 胶囊的上下内缩。2px 是「聚焦态 2px 蓝框」的最小值：内缩 1px 时蓝框外圈会被
    /// 停靠的输入框整块盖掉，上下只剩 1px、左右仍是 2px，看起来就像边框被裁了一半。
    /// </summary>
    const int OmniPadY = 2;
    /// <summary>锁图标宽度（胶囊左端到文字之间的那段）。</summary>
    const int LockWidth = 22;
    readonly RoundPanel _omni = new()
    {
        Dock = DockStyle.Fill, Radius = 12, Surface = Color.White,
        Padding = new Padding(OmniPadX, OmniPadY, OmniPadX, OmniPadY),
    };
    Button _back = null!;
    Button _forward = null!;
    Button _reload = null!;
    Button _home = null!;
    /// <summary>
    /// 主页地址的来源（设置里的输入框）。做成委托而不是拷贝一份字符串：
    /// 用户改完设置立刻生效，不必等浏览器页重建或程序重启。
    /// </summary>
    // 委托没法进设计器序列化，显式关掉（否则 WinForms 分析器报 WFO1000）
    [System.ComponentModel.Browsable(false)]
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Func<string>? HomeUrlProvider { get; set; }
    Button _star = null!;
    /// <summary>
    /// 收藏夹按钮。和「一键分析」同一套胶囊外观（需求 2026-12-13），右端只画一个 ▾ 提示、
    /// 不分段 —— 整块点下去就是开/收抽屉，不需要第二个动作。
    /// </summary>
    PillButton _favToggle = null!;
    readonly FavoritesDrawer _drawer = new();    readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    /// <summary>「来源」列的最小宽度（内容只有「网络请求 / 站点脚本 / 站点适配器」时够用）。</summary>
    const int SourceColumnMin = 92;
    /// <summary>「来源」列最多占结果表宽度的比例：再宽名称列就只剩一个省略号了。</summary>
    const double SourceColumnMaxShare = 0.46;
    /// <summary>名称列至少保留的宽度（「AI成人短剧 第07集」这类名字要能认出是第几集）。</summary>
    const int NameColumnReserve = 118;
    /// <summary>结果表的「来源」列；宽度按内容自适应（见 <see cref="FitSourceColumn"/>）。</summary>
    DataGridViewTextBoxColumn? _sourceCol;
    /// <summary>来源列量出来的最大内容宽。只增不减 —— 收窄会让列表在「长串 / 短串」间来回抖。</summary>
    int _sourceNeed;
    /// <summary>
    /// 流 → 结果行 的索引。<see cref="OnMediaUpdated"/> 以前靠 <c>foreach (DataGridViewRow)</c>
    /// 全表找 <c>Tag</c>：整部剧 600 行时，每来一次 Cookie / 名字回填就扫 600 行，累计 O(n²)。
    /// 现在 O(1) 直达。清空结果 / 重新分析时必须同步 <c>Clear()</c>（旧行对象已失效）。
    /// </summary>
    readonly Dictionary<SniffedMedia, DataGridViewRow> _rowOf = new();
    readonly AnalysisLogPanel _logPanel;
    readonly Func<BridgePush, (int Added, List<string> Skipped)> _ingest;
    readonly Action<BrowserSubmit>? _onSubmitted;
    /// <summary>
    /// 这条地址是不是已经在下载队列里。由主窗体提供（队列归它管），浏览器页不直接持有队列。
    /// <para>
    /// 用途只有一个：提交前先把「已经提交过」的挑出来。队列侧的判重是按流指纹的，
    /// 光靠它挡，用户再点一次提交会得到「跳过 N 条」却照样被切到下载页 —— 像是失败了。
    /// </para>
    /// </summary>
    readonly Func<string, bool>? _inQueue;
    readonly List<Favorite> _favorites;

    AnalyzeSplitButton _analyze = null!;
    /// <summary>「一键分析 ▾」的动作抽屉：脚本爬取 / 补漏收在这里（见 <see cref="AnalyzeDrawer"/>）。</summary>
    readonly AnalyzeDrawer _analyzeMenu = new();
    /// <summary>补漏正在跑：抽屉里那一项要变灰，但它没有独立按钮可禁用。</summary>
    bool _topupBusy;
    Button _submit = null!;
    // 「清空结果」留在底栏（提交下载之前）；全选 / 全不选 已移到结果表右键菜单。
    Button _btnClear = null!;
    Panel _barPanel = null!;
    bool _barCompact;
    bool _analyzing;
    bool _initStarted;
    bool _splitterDone;
    /// <summary>「已选 N 条」的合并刷新是否已排队（见 UpdateCountDeferred）。</summary>
    bool _countPending;
    /// <summary>
    /// 正在批量加行（整部剧一次收几百条）。
    /// <para>
    /// <c>Rows.Add(...)</c> 会逐格触发 <c>CellValueChanged</c>，而那个处理器里是
    /// <c>UpdateCount()</c> —— 一次 <c>O(行数)</c> 的全表统计。600 行就是 600 × 600 次单元格读取，
    /// 界面在「一键分析」收尾时会明显卡住。批量期间只登记一次延迟刷新即可。
    /// </para>
    /// </summary>
    bool _addingRows;
    /// <summary>待加入结果表的候选（攒批用，见 <see cref="OnMediaFound"/>）。</summary>
    readonly List<SniffedMedia> _pendingRows = [];
    /// <summary>是否已经为攒批排了一次消息循环回调（避免每条都排）。</summary>
    bool _rowFlushQueued;

    // ---- 固定比例（基准 = 用户提交的截图 1080×793）----
    /// <summary>
    /// 浏览区 : 结果表宽度比。截图里左侧网页到 x≈815、右栏起点 x≈820、右边界 1072，
    /// 换算是 807 : 252 ≈ 3.13 : 1 —— 上一版用的是 0.6，结果表被挤到只有一条缝。
    /// 拖动分隔条会把这个比例改写掉（之后窗口缩放仍按新比例等比放大）。
    /// </summary>
    float _browserRatio = 0.758f;
    /// <summary>程序正在设分栏距离时为 true，用来把「用户拖动」和「自动摆位」区分开。</summary>
    bool _applyingSplitter;
    /// <summary>
    /// 比例基准宽度：<see cref="_browserRatio"/> 是「1280 宽时」的比例（970 : 305 ≈ 3.13 : 1）。
    /// 1280 ~ <see cref="BaseClientWidth"/> 之间按「增量主要给右侧」分配（见 <see cref="LeftGrowthShare"/>）。
    /// </summary>
    const int DesignWidth = 1280;
    /// <summary>超过 <see cref="DesignWidth"/> 后左栏分得的增量份额（其余归右侧结果表）。</summary>
    const float LeftGrowthShare = 0.20f;
    /// <summary>
    /// 窗口正常尺寸（主窗体默认客户区 1400×1050）。<b>超过它（最大化 / 手动拉大）之后：</b>
    /// <list type="bullet">
    /// <item>结果表宽度锁在基准宽度下的值，横向增量<b>全部给网页</b>；</item>
    /// <item>日志条高度锁在基准高度下的值，纵向增量也<b>全部给网页</b>。</item>
    /// </list>
    /// 需求原话：「最大化时应保持结果列表区的宽度和原状态一样、高度跟随变化；
    /// 日志区高度和原状态一样、宽度跟随变化，为了最大化时网页尽可能多地显示」。
    /// </summary>
    const int BaseClientWidth = 1400;
    const int BaseClientHeight = 1050;
    /// <summary>
    /// 基准窗口下本页能拿到的客户区高度 = 主窗体客户区 − 顶栏 56 − 状态栏 36。
    /// 本页的 <c>ClientSize.Height</c> 就是这个值，日志条高度以它为基准算，窗口再高也不增长。
    /// </summary>
    const int BasePageHeight = BaseClientHeight - 56 - 36;
    /// <summary>分析日志条占可用高度的比例（基准尺寸下的 1/3，放大后不再增长）。</summary>
    const float LogRatio = 1f / 3f;

    /// <summary>
    /// 全局默认：自动化测试 / 截图工具在入口处置 false —— 那些环境里起不了浏览器子进程，
    /// 弹窗会把无人值守的测试卡住。真实运行保持 true。
    /// </summary>
    internal static bool AutoInitDefault = true;

    bool _autoInit = AutoInitDefault;

    public BrowserSession Session => _session;

    /// <summary>
    /// 程序打开时自动打开的网站（需求：打开程序就落到默认站点，而不是一块空白页）。
    /// 由宿主在创建后填成设置里的「主页」；留空则回落到 <see cref="HomeUrlProvider"/>，
    /// 两者都没有就保持空白页（测试 / 无配置环境的既有行为）。
    /// </summary>
    // 运行期注入的配置，不进 Designer 序列化（否则 WFO1000：字符串属性没配序列化）。
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string StartupUrl { get; set; } = "";

    /// <summary>
    /// 设置里改「日志栏默认收起」后立即套到当前面板（不必重启程序）。
    /// 只影响日志条高度；用户手动点「收起 / 展开」仍然随时可用。
    /// </summary>
    public void SetLogCollapsed(bool collapsed) => _logPanel.SetCollapsed(collapsed);

    // ---- 自动化验证用（不参与界面逻辑）----
    internal FavoritesDrawer Drawer => _drawer;

    public BrowserPage(Func<BridgePush, (int Added, List<string> Skipped)> ingest,
                       Action<BrowserSubmit>? onSubmitted = null,
                       Func<string, bool>? inQueue = null,
                       bool logCollapsed = false)
    {
        _ingest = ingest;
        _onSubmitted = onSubmitted;
        _inQueue = inQueue;
        _favorites = Favorites.Load();
        _logPanel = new AnalysisLogPanel(_session.Log);
        // 设置 → 内置浏览器 → 「日志栏默认收起」：初态就按设置定，省得每次启动手动点。
        // 放在挂 Requested 之前：此刻还没有宿主布局可重算，只改自身高度。
        if (logCollapsed) _logPanel.SetCollapsed(true);
        // 日志条展开 / 收起后按比例重算一次（展开高度由比例决定，不再固定 220）
        _logPanel.Requested += ApplyLayout;
        // 状态文字挂在日志条标题栏右端：底栏（清空结果 / 提交下载）与日志条之间不再夹一条白带。
        _logPanel.AttachHeaderControl(_status);
        BackColor = Color.FromArgb(247, 249, 252);
        BuildUi();

        _session.MediaFound += OnMediaFound;
        _session.MediaUpdated += OnMediaUpdated;
        _session.MediaCleared += OnMediaCleared;
        _session.Status += OnStatus;
        _session.NavStateChanged += SyncNavState;
        _session.Log.EntryAdded += OnLogEntry;
        _session.Crashed += OnBrowserCrashed;
        _session.ViewReplaced += OnViewReplaced;
        _session.SiteScriptChanged += SyncScriptChip;
        // 点网页就把抽屉收起（WebView2 是独立子窗口，收不到控件级的鼠标事件，靠焦点转移判断）
        _session.View.GotFocus += (_, _) => { CloseFavorites(); _analyzeMenu.Close(); };
        // 切到别的页时把动作抽屉收掉：ToolStripDropDown 是独立的顶层窗口，不会跟着面板隐藏。
        VisibleChanged += (_, _) => { if (!Visible) _analyzeMenu.Close(); };
        Disposed += (_, _) =>
        {
            _session.Log.EntryAdded -= OnLogEntry;
            _session.MediaCleared -= OnMediaCleared;
            _session.NavStateChanged -= SyncNavState;
            _session.Crashed -= OnBrowserCrashed;
            _session.ViewReplaced -= OnViewReplaced;
            _session.SiteScriptChanged -= SyncScriptChip;
            _analyzeMenu.Dispose();
            _session.Dispose();
        };
    }

    // ============================================================
    // 浏览器进程自愈
    // ============================================================
    /// <summary>
    /// 浏览器进程出问题时自动恢复：渲染进程崩了由会话内部重载；
    /// 主进程退出则换一个新控件重建（不重建就只能让用户重启整个程序）。
    /// </summary>
    void OnBrowserCrashed(bool needRebuild, string detail)
    {
        if (!needRebuild || IsDisposed || !IsHandleCreated) return;
        BeginInvoke(new Action(async () =>
        {
            try
            {
                var ok = await _session.RebuildAsync();
                if (!ok)
                {
                    _session.Log.Error("浏览器", "自动重建失败，请重启程序内的「浏览器」页或整个程序");
                }
            }
            catch (Exception ex)
            {
                _session.Log.Error("浏览器", "自动重建异常：" + ex.Message);
            }
        }));
    }

    /// <summary>新控件替换后重新挂回左侧面板，并保留「点网页收抽屉」的手感。</summary>
    void OnViewReplaced(Control view)
    {
        if (IsDisposed) return;
        try
        {
            view.Dock = DockStyle.Fill;
            _split.Panel1.Controls.Clear();
            _split.Panel1.Controls.Add(view);
            view.GotFocus += (_, _) => CloseFavorites();
            ApplySplitter();
        }
        catch (Exception ex)
        {
            _session.Log.Error("浏览器", "挂载重建后的控件失败：" + ex.Message);
        }
    }

    // ============================================================
    // 界面
    // ============================================================
    void BuildUi()
    {
        BackColor = Color.White;
        _split.Panel1.Controls.Add(_session.View);
        _session.View.Dock = DockStyle.Fill;
        _split.Panel1.BackColor = Color.White;
        _split.Panel2.BackColor = Color.White;
        _split.SplitterWidth = 5;
        // 结果列尺寸一变（拖分隔条 / 窗口缩放 / 比例重排）抽屉要重新盖满它 ——
        // 抽屉的尺寸就是照 Panel2 的矩形算的，漏这一次重算就会错位。
        // 挂 Layout 而不是 Panel2.SizeChanged：分隔条是 SplitContainer 自己摆的，
        // 只有 OnLayout 跑完时 Panel2 的 Left/Width 才是新值。
        _split.Layout += (_, _) => { if (_drawer.IsOpen) LayoutDrawer(); };
        // 宽度一变就按比例重摆一次。必须挂 SizeChanged：窗口刚打开时页面先以「构造期宽度」
        // 走一遍布局，等到真正拿到最终宽度时，SplitContainer 会按旧比例把分隔条停在一个
        // 中间值上（表现就是「刚打开时网页区和结果表是反的，全屏一下才对」）。
        _split.SizeChanged += (_, _) => ApplySplitter();
        // 用户拖动分隔条 = 改「新比例」：后续窗口缩放仍按这个比例等比分配，
        // 而不是把增量全给某一侧（上一版拖一下就永久定死像素值）。
        // 判定「真拖动」只认 SplitterMoving：那个事件只有鼠标按住分隔条时才发。
        // 之前用 `Control.MouseButtons != None` 判定，结果程序自己摆位时（初始化 / 最大化）
        // 也会被当成用户操作收下，比例被下限夹成 0.35 —— 表现就是「刚打开时网页区很窄、
        // 结果表反而很宽」（0.35 : 0.65），而且之后一直反着，只有拖一下才恢复。
        var userDragging = false;
        _split.SplitterMoving += (_, _) => { if (!_applyingSplitter) userDragging = true; };
        _split.SplitterMoved += (_, _) =>
        {
            if (_applyingSplitter || !userDragging) return;
            userDragging = false;
            if (_split.Width < 400 || _split.SplitterDistance < 120) return;
            // 存的是「基准宽度下的比例」，而不是当前 left/width —— 大窗口下后者会把
            // 「增量只给 20%」这条规则一起算进去，缩回小窗口时比例就跟着漂。
            _browserRatio = RatioFromDistance(_split.SplitterDistance, _split.Width);
        };

        SetupGrid();

        // ---- 右侧结果区底部操作条 ----
        var actions = new Panel { Dock = DockStyle.Bottom, Height = 48, BackColor = Color.White };
        _barPanel = actions;
        var actionFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Right, AutoSize = true, WrapContents = false,
            FlowDirection = FlowDirection.LeftToRight, Padding = new Padding(4, 9, 10, 0), BackColor = Color.White,
        };
        _submit = Solid("提交下载 (0)", 132, 32, Submit);
        // 需求：全选 / 全不选 从底栏撤掉，改到结果表右键菜单。底栏只留「清空结果 + 提交下载」，
        // 顺序也是清空在提交之前 —— 结果表 24% 宽时排不下四个按钮，撤掉两个正好。
        _btnClear = Ghost("清空结果", 88, 32, ClearResults);
        actionFlow.Controls.Add(_btnClear);
        actionFlow.Controls.Add(_submit);
        var countHost = new FlowLayoutPanel
        {
            Dock = DockStyle.Left, AutoSize = true, WrapContents = false, BackColor = Color.White,
            Padding = new Padding(6, 0, 0, 0),
        };
        countHost.Controls.Add(_count);
        actions.Controls.Add(actionFlow);   // 先加 → 后停靠，Right 区落在最右
        actions.Controls.Add(countHost);
        actions.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 1, BackColor = Color.FromArgb(232, 234, 237) });
        _split.Panel2.Controls.Add(_grid);
        _split.Panel2.Controls.Add(actions);

        // ---- 顶部工具条（Edge 布局：← → ↻ ｜ 胶囊地址栏 ｜ 收藏夹 + 一键分析）----
        var nav = new FlowLayoutPanel
        {
            Dock = DockStyle.Left, AutoSize = true, WrapContents = false,
            FlowDirection = FlowDirection.LeftToRight, Padding = new Padding(10, 11, 2, 0), BackColor = Color.White,
        };
        _back = NavButton("\uE72B", "后退", NavBack);
        _forward = NavButton("\uE72A", "前进", NavForward);
        _reload = NavButton("\uE72C", "刷新当前页", NavReload);
        // 主页：设置里填的地址（设置 → 内置浏览器 → 主页）。开着剧集站翻了几层想回到起点时，
        // 点一下就回去，不用重新粘一遍网址。
        _home = NavButton("\uE80F", "回到主页（在设置里可改）", GoHome, 11F);
        nav.Controls.Add(_back);
        nav.Controls.Add(_forward);
        nav.Controls.Add(_reload);
        nav.Controls.Add(_home);

        var right = new FlowLayoutPanel
        {
            Dock = DockStyle.Right, AutoSize = true, WrapContents = false,
            FlowDirection = FlowDirection.LeftToRight, Padding = new Padding(0, 11, 12, 0), BackColor = Color.White,
        };
        // 收藏夹紧贴地址框（需求 2026-12-12）：脚本爬取胶囊从工具条上撤掉后，
        // 这里只剩「收藏夹 + 一键分析」两个控件，左内边距收到 0，与地址胶囊之间只剩 4px。
        // 2026-12-13：两个按钮统一成同一套几何（高 34 / 圆角 8 / 字号 9.5F）；
        // 收藏夹改白底 + 描边 + 文件夹图标（需求：底色白色、文字前加文件夹小图标），
        // 只有「一键分析」是主色实心 —— 一主一次，才分得清哪个是当前页的主动作。
        _favToggle = new PillButton
        {
            Text = "收藏夹", Size = new Size(112, 34), Caret = true,
            Light = true, FolderIcon = true,
            Margin = new Padding(0, 0, 8, 0),
        };
        _favToggle.Clicked += ToggleFavorites;
        ButtonTips.SetToolTip(_favToggle, "收藏夹：已收藏的剧集与常用站点（点一下展开 / 收起）");
        // 脚本爬取 / 补漏收进 ▾ 抽屉：主区点了照旧直接分析（最高频动作不该多一次点击），
        // ▾ 才展开选择。原来两个 Ghost 按钮（脚本 140px + 补漏 72px）占了 212px，
        // 把收藏夹顶到离地址框一百多像素外。
        _analyze = new AnalyzeSplitButton { Margin = new Padding(0, 0, 0, 0) };
        _analyze.Text = "一键分析";
        _analyze.Clicked += OnAnalyzeClick;
        _analyze.MenuClicked += ShowAnalyzeMenu;
        ButtonTips.SetToolTip(_analyze, "一键分析当前剧集（右侧 ▾ 可选：脚本爬取 / 补漏）");
        right.Controls.Add(_favToggle);
        right.Controls.Add(_analyze);

        var omniHost = new Panel { Dock = DockStyle.Fill, Padding = new Padding(2, 11, 4, 13), BackColor = Color.White };
        _address.BackColor = Color.White;
        _address.ForeColor = Color.FromArgb(32, 33, 36);
        _address.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.Handled = true;
            e.SuppressKeyPress = true;
            NavigateTo(_address.Text);
        };
        // 多行输入框会把粘贴进来的换行当字面量：地址里出现换行会让 Navigate 直接抛异常
        _address.TextChanged += (_, _) =>
        {
            if (_address.Text.IndexOfAny(['\r', '\n']) >= 0)
            {
                var caret = _address.SelectionStart;
                _address.Text = _address.Text.Replace("\r", "").Replace("\n", "");
                _address.SelectionStart = Math.Min(caret, _address.Text.Length);
            }
            SyncAddressHint();
        };        // 聚焦时描边变蓝，和 Edge 的地址栏一致（用 Enter/Leave 而不是测量焦点链）
        _address.Enter += (_, _) => { _omni.Highlight = true; _omni.Invalidate(); };
        _address.Leave += (_, _) => { _omni.Highlight = false; _omni.Invalidate(); };
        TextBoxLayout.CenterVertically(_address, _address.SidePad);

        var lockGlyph = new Label
        {
            Text = "\uE72E", Dock = DockStyle.Left, Width = LockWidth, TextAlign = ContentAlignment.MiddleCenter,
            Font = new Font("Segoe MDL2 Assets", 9F), ForeColor = Color.FromArgb(95, 99, 104),
            BackColor = Color.White,
        };
        _star = new Button
        {
            Text = "\uE734", Dock = DockStyle.Right, Width = 32, FlatStyle = FlatStyle.Flat,
            BackColor = Color.White, ForeColor = Color.FromArgb(95, 99, 104),
            Font = new Font("Segoe MDL2 Assets", 11F), Cursor = Cursors.Hand, Margin = Padding.Empty,
        };
        _star.FlatAppearance.BorderSize = 0;
        _star.FlatAppearance.MouseOverBackColor = Color.FromArgb(232, 236, 242);
        _star.Click += (_, _) => BookmarkCurrent();
        ButtonTips.SetToolTip(_star, "收藏当前页（★）");
        _omni.Controls.Add(_address);   // Fill 先挂
        _omni.Controls.Add(_star);      // 之后 Right 停靠
        _omni.Controls.Add(lockGlyph);  // 最后 Left 停靠
        omniHost.Controls.Add(_omni);

        _bar.Controls.Add(omniHost);    // Fill 最先挂，随后 Left / Right 依次占位
        _bar.Controls.Add(nav);
        _bar.Controls.Add(right);
        _bar.Controls.Add(new Panel { Dock = DockStyle.Bottom, Height = 1, BackColor = Color.FromArgb(232, 234, 237) });

        // 抽屉：绝对定位覆盖在浏览区上方（Dock=None，不参与停靠计算）
        _drawer.HideRequested += SyncFavButton;
        _drawer.OpenRequested += f => { NavigateTo(f.Url); };
        _drawer.DeleteRequested += DeleteFavorite;
        _drawer.EditRequested += EditFavorite;
        // 右键「添加」：当前页走 ★ 同一条路，手填那张允许存别处抄来的地址
        _drawer.AddCurrentRequested += BookmarkCurrent;
        _drawer.AddManualRequested += AddFavoriteManual;
        // 点「脚本网站」里的一格：先收起抽屉再导航，否则抽屉会盖住刚打开的页面
        _drawer.SiteRequested += url =>
        {
            CloseFavorites();
            NavigateTo(url);
        };

        Controls.Add(_split);     // Fill 先加
        Controls.Add(_bar);       // Top 次之
        Controls.Add(_logPanel);  // 最后加 → 停在最底部（日志条；状态文字在它的标题栏里）
        Controls.Add(_drawer);    // 覆盖层最后加，永远在最上
        _drawer.BringToFront();
    }

    /// <summary>
    /// 占位提示现在由 <see cref="PlaceholderBox"/> 在输入框自己的 WM_PAINT 里画，
    /// 位置跟着排版矩形走，不再需要外部摆位；这里只负责让它在「有字/失焦」切换时重画一次。
    /// </summary>
    void SyncAddressHint() => _address.Invalidate();

    /// <summary>结果表：去掉粗边框与竖线，表头浅灰、行高 34，对齐 Edge 的「下载」侧栏。</summary>
    void SetupGrid()
    {
        _grid.Columns.Add(new DataGridViewCheckBoxColumn
        {
            HeaderText = "", Width = 30, TrueValue = true, FalseValue = false,
        });
        // 列：勾选 / 名称 / 来源。
        // 需求变更（本轮）：去掉「真实地址」列 —— 那一列永远是长长一串 CDN 地址，
        // 既看不完也认不出，把名称挤得只剩半个剧名；地址改成双击任意行复制。
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "名称", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, FillWeight = 100, ReadOnly = true,
        });
        // 来源列：内容实际是「站点适配器 · 主清单 · 含Cookie」这类复合串，
        // 原来钉死 92px 会被裁成「站点适配器 · 主…」。现在宽度按内容自适应（见 FitSourceColumn），
        // 只增不减并留一个上限，避免每来一条更长的就抖一次、也避免把名称列挤没。
        _sourceCol = new DataGridViewTextBoxColumn
        {
            HeaderText = "来源", Width = SourceColumnMin, MinimumWidth = SourceColumnMin, ReadOnly = true,
        };
        _grid.Columns.Add(_sourceCol);
        // 悬停看全文：来源列有上限、名称列在窄栏里也会被截断，
        // 没有提示就只能右键复制或横向拖列 —— 这里让鼠标停住就能读完。
        _grid.ShowCellToolTips = true;

        _grid.EnableHeadersVisualStyles = false;
        _grid.ColumnHeadersHeight = 34;
        _grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        _grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Color.FromArgb(248, 249, 250),
            ForeColor = Color.FromArgb(95, 99, 104),
            SelectionBackColor = Color.FromArgb(248, 249, 250),
            SelectionForeColor = Color.FromArgb(95, 99, 104),
            Font = new Font("Microsoft YaHei UI", 9F),
            Alignment = DataGridViewContentAlignment.MiddleLeft,
            Padding = new Padding(6, 0, 0, 0),
        };
        _grid.RowTemplate.Height = 34;
        _grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        _grid.GridColor = Color.FromArgb(240, 242, 245);
        _grid.DefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Color.White,
            ForeColor = Color.FromArgb(60, 64, 67),
            SelectionBackColor = Color.FromArgb(232, 240, 254),
            SelectionForeColor = Color.FromArgb(32, 33, 36),
            Font = new Font("Microsoft YaHei UI", 9F),
            Padding = new Padding(6, 0, 0, 0),
        };
        _grid.AlternatingRowsDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Color.White,
            SelectionBackColor = Color.FromArgb(232, 240, 254),
            SelectionForeColor = Color.FromArgb(32, 33, 36),
            Font = new Font("Microsoft YaHei UI", 9F),
            Padding = new Padding(6, 0, 0, 0),
        };

        // 侧栏变宽 / 变窄（拖分栏、缩放窗口）后按新宽度重新分配来源列：
        // 表格宽 46% 的上限是相对值，不跟着重算的话缩窗后来源列会占掉整个表宽。
        _grid.SizeChanged += (_, _) => ApplySourceWidth();

        _grid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            // 勾选框立即提交值，否则要等焦点离开才触发 CellValueChanged，「提交下载 (N)」不会跟着变
            if (_grid.IsCurrentCellDirty) _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        _grid.CellValueChanged += (_, e) =>
        {
            if (e.ColumnIndex != 0) return;
            // 批量加行期间不逐行统计（见 _addingRows）：`Rows.Add` 的初值也会走到这里，
            // 600 行会触发 600 次全表 O(n) 统计。收尾统一刷一次。
            if (_addingRows) { UpdateCountDeferred(); return; }
            UpdateCount();
        };

        // 全选 / 全不选 从底栏撤下来放这里（需求：底栏按钮太多，窄栏时会被裁掉）。
        // 右键菜单不受宽度限制，顺手把「清空结果 / 复制地址」也放一份。
        var gridMenu = new ContextMenuStrip { Font = new Font("Microsoft YaHei UI", 9F) };
        gridMenu.Items.Add("全选", null, (_, _) => CheckAll(true));
        gridMenu.Items.Add("全不选", null, (_, _) => CheckAll(false));
        gridMenu.Items.Add(new ToolStripSeparator());
        gridMenu.Items.Add("清空结果", null, (_, _) => ClearResults());
        gridMenu.Items.Add("复制这条地址", null, (_, _) => CopyCurrentUrl());
        _grid.ContextMenuStrip = gridMenu;
        _grid.CellDoubleClick += (_, e) =>
        {
            // 「真实地址」列取消后，双击任意非勾选列 = 复制这条的真实地址
            //（原来只认地址列，现在地址不显示了，手势还得留着，否则地址就彻底取不出来）
            if (e.RowIndex < 0 || e.ColumnIndex == 0) return;
            if (_grid.Rows[e.RowIndex].Tag is SniffedMedia m)
            {
                CopyToClipboard(m.Url);
                OnStatus("已复制这条流的真实地址");
            }
        };
        // 点结果表 = 离开收藏夹抽屉（与点网页区域同效）
        _grid.MouseDown += (_, _) => CloseFavorites();
        // 格式化失败不再弹 WinForms 默认对话框，只写进分析日志（用户能直接看到原因）
        GridSafety.Attach(_grid, msg => _session.Log.Warn("界面", msg), "结果");

        // 手工构造的表格不接受设计器样式，这里显式补上（BrowserForm 的旧表也照此处理过）
        _grid.AllowUserToAddRows = false;
        _grid.AllowUserToDeleteRows = false;
        _grid.AllowUserToResizeRows = false;
        _grid.RowHeadersVisible = false;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.EditMode = DataGridViewEditMode.EditProgrammatically;
        _grid.BackgroundColor = Color.White;
        _grid.BorderStyle = BorderStyle.None;
        _grid.Dock = DockStyle.Fill;
    }

    // ============================================================
    // 工具条按钮
    // ============================================================
    /// <summary>
    /// 工具条按钮共用的提示气泡。<c>ToolTip</c> 每个实例都是一个原生窗口，
    /// 原来每个按钮各 <c>new</c> 一个（导航 4 个 + 右侧 3 个），纯属白占句柄。
    /// </summary>
    static readonly ToolTip ButtonTips = new();

    /// <summary>Edge 式图标按钮（Segoe MDL2 字形），禁用时自动变浅。</summary>
    /// <param name="fontSize">
    /// 字形字号。E80F（房子）在 MDL2 里本身画得比 E72B/E72A/E72C 小一圈，同样 10F 时
    /// 视觉上明显偏小，所以主页按钮单独放大到 12.5F 才能和前进后退看起来一样大。
    /// </param>
    static Button NavButton(string glyph, string tip, Action onClick, float fontSize = 10F)
    {
        var b = new Button
        {
            Text = glyph, Size = new Size(36, 34), FlatStyle = FlatStyle.Flat,
            BackColor = Color.White, ForeColor = Color.FromArgb(60, 64, 67),
            Font = new Font("Segoe MDL2 Assets", fontSize), Cursor = Cursors.Hand,
            Margin = new Padding(0, 0, 2, 0), TabStop = false,
        };
        b.FlatAppearance.BorderSize = 0;
        b.FlatAppearance.MouseOverBackColor = Color.FromArgb(241, 243, 244);
        b.FlatAppearance.MouseDownBackColor = Color.FromArgb(232, 234, 237);
        b.Click += (_, _) => { if (b.Enabled) onClick(); };
        ButtonTips.SetToolTip(b, tip);
        return b;
    }

    static Button Ghost(string text, int width, int height, Action onClick)
    {
        var b = new Button
        {
            Text = text, Size = new Size(width, height), FlatStyle = FlatStyle.Flat,
            BackColor = Color.White, ForeColor = Color.FromArgb(60, 64, 67),
            Font = new Font("Microsoft YaHei UI", 9F), Cursor = Cursors.Hand,
            Margin = new Padding(4, 0, 2, 0),
        };
        b.FlatAppearance.BorderColor = Color.FromArgb(212, 216, 222);
        b.FlatAppearance.MouseOverBackColor = Color.FromArgb(241, 243, 244);
        b.Click += (_, _) => onClick();
        return b;
    }

    static Button Solid(string text, int width, int height, Action onClick)
    {
        var b = new Button
        {
            Text = text, Size = new Size(width, height), FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(26, 115, 232), ForeColor = Color.White,
            Font = new Font("Microsoft YaHei UI", 9.5F), Cursor = Cursors.Hand,
            Margin = new Padding(6, 0, 0, 0),
        };
        b.FlatAppearance.BorderSize = 0;
        b.FlatAppearance.MouseOverBackColor = Color.FromArgb(21, 101, 205);
        b.FlatAppearance.MouseDownBackColor = Color.FromArgb(17, 88, 180);
        b.Click += (_, _) => onClick();
        return b;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyLayout();
        SyncNavState();
        TryAutoInit();
        // 句柄刚建好时宽度往往还是占位值（父容器还没做完这一轮布局）。
        // 等本帧消息跑完再摆一次，保证「刚打开」这一帧就是 24% / 76%（而不是先反着再跳正）。
        try { BeginInvoke(new Action(() => { if (!IsDisposed) ApplyLayout(); })); } catch { }
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        ApplyLayout();
        LayoutDrawer();
    }

    /// <summary>
    /// 按固定比例摆各模块。基准窗口（<see cref="BaseClientWidth"/>×<see cref="BaseClientHeight"/>）
    /// 以内等比缩放；超出基准（最大化 / 手动拉大）后**日志条高度停在基准值**，
    /// 多出来的纵向空间全部给网页与结果表 —— 需求：最大化时网页尽可能多地显示。
    /// </summary>
    void ApplyLayout()
    {
        ApplySplitter();
        if (IsDisposed || _logPanel.IsDisposed) return;
        FitActionBar();
        var h = ClientSize.Height;
        if (h <= 0) return;
        var bar = _bar.Height;
        var avail = Math.Max(120, h - bar);                 // 浏览+结果+日志 的可用高度
        // 基准高度下的可用高度：窗口再高也不给日志条加高度（高度锁在「原状态」）。
        // BasePageHeight 要扣掉主窗体顶栏（56）与状态栏（36）—— 本页拿到的是扣完之后的客户区。
        var baseAvail = Math.Min(avail, Math.Max(120, BasePageHeight - bar));
        var logH = (int)Math.Round(baseAvail * LogRatio);
        logH = Math.Clamp(logH, 96, Math.Max(140, (int)(avail * 0.46)));
        _logPanel.FitHeight(logH);
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (!Visible) CloseFavorites();   // 切到下载页时抽屉不能留在别的页上
        if (Visible)
        {
            // 首帧补一次布局：切页那一刻控件刚变可见，宽度可能还没最终定下来
            ApplyLayout();
            TryAutoInit();
        }
    }

    /// <summary>宿主窗体显示后由外部叫一次，确保懒初始化一定被触发（父容器可见性变化不一定派发 OnVisibleChanged）。</summary>
    internal void EnsureInitialized() => TryAutoInit();

    /// <summary>
    /// 懒初始化闸门：必须「已创建句柄 + 真正可见」才启动 WebView2。
    /// 构造期或宿主窗体还没显示时就调 EnsureCoreWebView2Async，会因为没有窗口句柄而失败。
    /// </summary>
    void TryAutoInit()
    {
        if (!_autoInit || _initStarted || !IsHandleCreated || !Visible) return;
        _initStarted = true;
        _ = InitAsync();
    }

    /// <summary>按实际宽度安全设定左右比例；宽度还没布局时不动（旧版在构造期设值直接崩过）。</summary>
    void ApplySplitter()
    {
        if (IsDisposed || !_split.IsHandleCreated) return;
        var width = _split.Width;
        if (width <= 0) return;
        try
        {
            // 最小宽必须「小到不干预比例」，否则会在小窗口上把分栏顶成固定像素：
            // 1200 宽时 min(460, 1200/3)=400 成了下限，目标 0.758×1200=910 被压到 815（68%），
            // 1920 宽时才真按 75.8% 摆 —— 于是「刚打开 / 全屏 / 全屏再缩回」三种状态各是一个比例。
            // 现在改成两个不随宽度暴涨的常量下限：
            //   左 320px 够放前进后退 + 一截地址栏；右 240px 够放「勾选 + 名称 + 来源 92」。
            var minLeft = Math.Max(320, (int)Math.Round(width * 0.22));
            var minRight = Math.Max(240, (int)Math.Round(width * 0.12));
            var budget = width - _split.SplitterWidth;
            if (minLeft + minRight > budget)
            {
                // 窗口窄到两个下限打架：均分，宁可比例偏一点也别让 Clamp 抛异常
                minLeft = Math.Max(160, budget / 2);
                minRight = Math.Max(160, budget / 2);
            }
            _split.Panel1MinSize = minLeft;
            _split.Panel2MinSize = minRight;
            var max = width - minRight - _split.SplitterWidth;
            if (max < minLeft) max = minLeft;
            var target = Math.Clamp((int)Math.Round(LeftWidthFor(width)), minLeft, max);
            if (!_splitterDone || Math.Abs(_split.SplitterDistance - target) > 2)
            {
                _applyingSplitter = true;
                try { _split.SplitterDistance = target; }
                finally { _applyingSplitter = false; }
                _splitterDone = true;
                // 分栏变了 → 结果表宽度也变了，底栏要在「四个按钮」和「⋯ 菜单」之间重新选一次
                FitActionBar();
                // 只在真正改了位置时记一条，拖动缩窗不会刷屏
                _session.Log.Debug("布局", $"分栏 width={width} ratio={_browserRatio:F3} -> {_split.SplitterDistance}");
            }
        }
        catch { /* 布局竞态时保持当前比例，不影响使用 */ }
    }

    /// <summary>
    /// 给定分栏总宽，算出左（网页）栏该有多宽。
    /// <para>
    /// ≤ <see cref="DesignWidth"/>：纯等比。<br/>
    /// DesignWidth~<see cref="BaseClientWidth"/>：增量主要给右侧结果表（左栏只吃 20%）。<br/>
    /// &gt; <see cref="BaseClientWidth"/>（最大化 / 手动拉大）：<b>结果表宽度锁死</b>，
    /// 横向增量 100% 给网页 —— 需求：最大化时网页尽可能多地显示，结果列表不再变宽。
    /// </para>
    /// 例：1280 → 970（75.8%）；1400 → 994（右栏 406）；1920 → 1514（右栏仍是 406）。
    /// </summary>
    static double LeftWidthFor(int width, float ratio)
    {
        if (width <= BaseClientWidth)
            return width <= DesignWidth
                ? width * ratio
                : DesignWidth * ratio + (width - DesignWidth) * LeftGrowthShare;
        // 基准尺寸下的结果表宽度：超过基准后这一侧宽度不再变化
        var keepRight = BaseClientWidth - LeftWidthForBase(ratio);
        return width - keepRight;
    }

    /// <summary>基准窗口（<see cref="BaseClientWidth"/>）时的左栏宽度。</summary>
    static double LeftWidthForBase(float ratio)
        => DesignWidth * ratio + (BaseClientWidth - DesignWidth) * LeftGrowthShare;

    double LeftWidthFor(int width) => LeftWidthFor(width, _browserRatio);

    /// <summary>
    /// 把「当前分隔条位置」换算回基准宽度下的比例，供后续缩放沿用。
    /// 用户拖动时窗口可能已经比基准宽很多，直接拿 left/width 存会把增量份额也算进比例里，
    /// 缩回小窗口就会明显跑偏。三个区段各有一套反算，见 <see cref="LeftWidthFor(int, float)"/>。
    /// </summary>
    float RatioFromDistance(int left, int width)
    {
        if (width <= 0) return _browserRatio;
        if (width <= DesignWidth) return Math.Clamp((float)(left / (double)width), 0.35f, 0.92f);
        // 超过基准宽的部分已经整段给了左栏，先减掉才是「基准宽度下的左栏位置」
        var baseLeft = width <= BaseClientWidth ? left : left - (width - BaseClientWidth);
        var ratio = (baseLeft - (BaseClientWidth - DesignWidth) * LeftGrowthShare) / DesignWidth;
        return Math.Clamp((float)ratio, 0.35f, 0.92f);
    }

    /// <summary>
    /// 结果表底栏自适应：完整计数「已抓 N 条 · 已选 M 条」要 134px，结果表只有 250–305px 时
    /// 会把「提交下载」挤出可视区，所以窄栏换成「N 条」（已选数在提交按钮上本来就写着）。
    /// </summary>
    void FitActionBar()
    {
        if (IsDisposed || _barPanel is null || _btnClear is null) return;
        var w = _barPanel.Width;
        if (w <= 0) return;
        _barCompact = w < 380;
        UpdateCount();
    }

    // ============================================================
    // 导航（地址栏 / 前进后退）
    // ============================================================
    void NavigateTo(string url)
    {
        CloseFavorites();
        _session.Go(url);
    }

    void NavBack()
    {
        CloseFavorites();
        _session.Back();
    }

    void NavForward()
    {
        CloseFavorites();
        _session.Forward();
    }

    void NavReload()
    {
        CloseFavorites();
        _session.Reload();
    }

    /// <summary>回到设置里填的主页。没填就在状态行提示去哪填，不弹窗。</summary>
    void GoHome()
    {
        CloseFavorites();
        var home = (HomeUrlProvider?.Invoke() ?? "").Trim();
        if (home.Length == 0)
        {
            OnStatus("还没设置主页：打开右上角齿轮 → 内置浏览器 → 主页");
            return;
        }
        NavigateTo(WithScheme(home));
    }

    /// <summary>
    /// 启动时打开默认网站。已经落在某个页面上（重开窗口、外部导航）就不动，
    /// 免得把用户正在看的页顶掉。返回真正打开的地址；没打开返回 null。
    /// </summary>
    string? OpenStartupPage()
    {
        if (IsDisposed) return null;
        var cur = (_session.CurrentUrl ?? "").Trim();
        if (cur.Length > 0 && !string.Equals(cur, "about:blank", StringComparison.OrdinalIgnoreCase)) return null;
        var url = (StartupUrl ?? "").Trim();
        if (url.Length == 0) url = (HomeUrlProvider?.Invoke() ?? "").Trim();
        if (url.Length == 0) return null;
        url = WithScheme(url);
        NavigateTo(url);
        return url;
    }

    /// <summary>手输「aihuangdou.com」这种没写协议头的也能用，否则 Navigate 会当相对路径处理。</summary>
    static string WithScheme(string url) =>
        url.Contains("://", StringComparison.Ordinal) ? url : "https://" + url;

    /// <summary>同步地址栏文本与前进/后退箭头的可用态（未初始化时两个箭头都是灰的）。</summary>
    void SyncNavState()
    {
        if (IsDisposed || !IsHandleCreated) return;
        if (InvokeRequired) { try { BeginInvoke(new Action(SyncNavState)); } catch { } return; }
        try
        {
            var url = _session.CurrentUrl;
            if (url.Length > 0 && !_address.Focused) _address.Text = url;
            if (_back is not null && _forward is not null)
            {
                _back.Enabled = _session.CanGoBack;
                _forward.Enabled = _session.CanGoForward;
                _back.ForeColor = _back.Enabled ? Color.FromArgb(60, 64, 67) : Color.FromArgb(190, 196, 204);
                _forward.ForeColor = _forward.Enabled ? Color.FromArgb(60, 64, 67) : Color.FromArgb(190, 196, 204);
            }
        }
        catch { }
    }

    // ============================================================
    // 初始化 / 分析
    // ============================================================
    async Task InitAsync()
    {
        try
        {
            await _session.InitAsync();
            if (_address.Text.Trim().Length == 0) _address.Text = _session.CurrentUrl;
            SyncNavState();
            // 打开程序就落到默认网站（设置 → 内置浏览器 → 主页）。以前这里停在 about:blank，
            // 用户得自己点房子按钮或粘地址，看起来像「浏览器没起作用」。
            var startup = OpenStartupPage();
            OnStatus(string.IsNullOrEmpty(startup)
                ? "内置浏览器就绪 · 粘贴网址后点「一键分析」"
                : "内置浏览器就绪 · 已打开主页 " + startup);
        }
        catch (Exception ex)
        {
            var missing = ex.Message.Contains("0x8007139F", StringComparison.OrdinalIgnoreCase) ||
                          ex.Message.Contains("not installed", StringComparison.OrdinalIgnoreCase);
            _session.Log.Error("初始化", ex.Message);
            OnStatus("初始化失败：" + ex.Message);
            var body = missing
                ? "未检测到 Microsoft Edge WebView2 Runtime（多数 Win10/11 已自带）。\n请安装 Evergreen Runtime 后重试。"
                : "浏览器进程启动失败（常见代码 0x80080005）。多数情况不是没装 Runtime，而是：\n"
                  + "· 已经有一个 M3U8DL 窗口开着，占用了浏览器数据目录 —— 请先关掉其它窗口\n"
                  + "· 安全软件（360 / 火绒等）拦截了 msedgewebview2.exe —— 请放行\n"
                  + "· 程序以管理员身份运行时偶发 —— 可用普通权限启动再试\n"
                  + "程序已自动尝试备选数据目录，仍失败才会弹这里。\n\n"
                  + "若提示「渲染进程无法运行（退出码 0x5）」，说明当前运行环境的权限不允许\n"
                  + "Chromium 启动沙箱（受限账户 / 虚拟机 / 远程会话常见）。程序已尝试关闭沙箱，\n"
                  + "仍失败时可改用普通桌面会话运行，或把该提示完整反馈给开发者。";
            MessageBox.Show(this, body + "\n\n详细信息：" + ex.Message,
                "内置浏览器", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    // ============================================================
    // 「一键分析 ▾」抽屉：脚本爬取 / 补漏（原来两个独立按钮）
    // ============================================================
    /// <summary>展开动作抽屉。每次展开都重建条目 —— 脚本名、抓取状态、分析状态都会变。</summary>
    void ShowAnalyzeMenu()
    {
        CloseFavorites();
        _analyzeMenu.ShowItems(_analyze, BuildAnalyzeItems());
    }

    /// <summary>抽屉条目。抽出来是为了能在不开真实窗口的情况下断言状态（分析中补漏必须变灰）。</summary>
    internal List<AnalyzeDrawerItem> BuildAnalyzeItems() =>
    [
        new("\uE768", _analyzing ? "停止分析" : "一键分析",
            _analyzing ? "正在抓取中 · 点击立即停止" : "分析当前剧集 · 逐集取播放地址",
            true, OnAnalyzeClick),
        new("\uE943", _session.SiteScriptRunning ? "停止脚本爬取" : "脚本爬取",
            ScriptHint(), !_topupBusy, OnScriptChipClick),
        // 补漏是显式动作：一键分析 / 站点脚本都不再自动补抓，避免接口型站点白等超时。
        new("\uE896", "补漏", TopUpHint(), !_topupBusy && !_analyzing, OnTopUpClick),
    ];

    /// <summary>抽屉里「脚本爬取」的副标题：站点脚本名 + 当前状态。</summary>
    string ScriptHint()
    {
        var site = _session.CurrentSiteScript?.Site ?? "";
        if (_session.SiteScriptRunning)
            return site.Length > 0 ? $"{site} · 正在抓取，点击停止" : "正在抓取，点击停止";
        if (_topupBusy) return "补漏进行中，稍后再试";
        return site.Length > 0 ? $"{site} · 按域名匹配到脚本" : "本站没有匹配的爬取脚本";
    }

    /// <summary>抽屉里「补漏」的副标题：为什么不能点，比灰着不给理由好。</summary>
    string TopUpHint()
    {
        if (_analyzing) return "分析进行中，结束后再补漏";
        if (_topupBusy) return "正在嗅探当前页…";
        return "先打开缺的那一集，再点这里";
    }

    /// <summary>胶囊按钮（现已收进抽屉）：没在跑就运行，正在跑就停。</summary>
    void OnScriptChipClick()
    {
        CloseFavorites();
        if (_session.SiteScriptRunning) { _session.StopSiteScript(); return; }
        _ = RunScriptAsync();
    }

    async Task RunScriptAsync()
    {
        OnStatus("正在按域名匹配站点脚本…");
        var ok = await _session.RunSiteScriptAsync(start: true);
        OnStatus(_session.SiteScriptStatus);
        if (ok)
        {
            var site = _session.CurrentSiteScript?.Site ?? "站点脚本";
            _session.Log.Info("脚本", $"{site}：已注入并开始抓取，结果显示在右侧列表");
        }
    }

    /// <summary>
    /// 补漏：用户打开「缺的那一集」的播放页后点这个按钮，就地取址。
    /// <para>
    /// 需求（2026-12-11）：CDP 嗅探固定给补漏按钮用，流程就是「点开缺失集数的播放页 → 点补漏 → 嗅探」。
    /// 实现见 <see cref="BrowserSession.HarvestCurrentPageAsync"/>：先用站点播放接口（成功率最高），
    /// 没有再点一次播放让播放器发流，最后按「剧名 · 第N集 · 地址+请求头」入库。
    /// </para>
    /// </summary>
    async void OnTopUpClick()
    {
        CloseFavorites();
        if (_topupBusy) return;
        if (_session.IsAnalyzing) { OnStatus("分析中不能补漏，请等分析结束"); return; }
        _topupBusy = true;
        _analyzeMenu.Close();   // 抽屉里那一项已变灰，开着也没意义
        OnStatus("正在嗅探当前页…");
        try
        {
            var (added, ep, _) = await _session.HarvestCurrentPageAsync();
            var msg = added > 0
                ? $"补漏完成 · {(ep > 0 ? $"第 {ep} 集" : "本页")}新增 {added} 条"
                : "补漏完成 · 本页没有新地址（可先手动点一次播放再点补漏）";
            OnStatus(msg);
        }
        catch (Exception ex)
        {
            OnStatus("补漏失败：" + ex.Message);
            _session.Log.Error("补漏", ex.Message);
        }
        finally { _topupBusy = false; }
    }

    /// <summary>
    /// 脚本状态 → 按钮上的小黄点。原来这些状态是写在独立胶囊按钮文字里的
    /// （「抓取中 · 柚子短剧」/「无站点脚本」），胶囊收进抽屉后，工具条上只留一颗点表示在跑；
    /// 具体站点名去抽屉里看。在 UI 线程外触发，需转回来。
    /// </summary>
    void SyncScriptChip()
    {
        if (IsDisposed || !IsHandleCreated) return;
        if (InvokeRequired) { try { BeginInvoke(new Action(SyncScriptChip)); } catch { } return; }
        try { _analyze.SetBusy(_session.SiteScriptRunning); }
        catch { }
    }

    void OnAnalyzeClick()
    {
        CloseFavorites();
        _session.Log.Key("界面", _analyzing ? "用户点击「停止分析」" : "用户点击「一键分析」");
        if (_analyzing)
        {
            KillOrchestrator();   // 走编排器通路时先把子进程收掉，再发停止指令
            _session.Cancel();
            return;
        }
        // P1：settings.json 的 analysisOrchestrator 非空时改走 Python 编排器，
        // 为空（默认）时行为与旧版完全一致 —— 内置 C# 逐集分析原样保留。
        var orchestrator = ReadOrchestratorSetting();
        if (orchestrator.Length > 0) { _ = RunOrchestratorAsync(orchestrator); return; }
        _ = AnalyzeAsync();
    }

    async Task AnalyzeAsync()
    {
        _analyzing = true;
        _analyze.Text = "停止分析";
        // 这里**不清空结果表**。清空只有一个合法时机：会话识别出「换了一部剧」（ApplyScope →
        // 嗅探器 Cleared 事件 → OnMediaCleared）。同剧重跑、分析中途翻页都必须保留已有结果，
        // 否则「未爬完完整集数前不得清空结果页」这条需求就是空话。
        try { await _session.AnalyzeAsync(); }
        catch (Exception ex) { _session.Log.Error("异常", ex.Message); OnStatus("分析失败：" + ex.Message); }
        finally
        {
            _analyzing = false;
            _analyze.Text = "一键分析";
            if (_address.Text.Trim().Length == 0 && _session.CurrentUrl.Length > 0)
                _address.Text = _session.CurrentUrl;
            // 收尾结论（「12/12 集 · 无缺失」）由会话给出，界面直接照抄
            if (_session.LastAnalysisSummary.Length > 0) OnStatus(_session.LastAnalysisSummary);
        }
    }

    // ================= 编排器通路（P1，可选） =================

    /// <summary>正在跑的编排器子进程；null 表示本次分析走的是内置 C# 逻辑。</summary>
    Process? _orchestrator;

    /// <summary>
    /// 读 settings.json 的 analysisOrchestrator（默认空串）。空串 = 不启用，旧行为不变。
    /// 直接读文件而不是把字段串进 MainForm：这条可选通路对既有设置/回归测试零影响，
    /// 删掉配置文件也只是回到内置分析。
    /// </summary>
    static string ReadOrchestratorSetting()
    {
        try
        {
            var file = Path.Combine(AppPaths.ConfigDir, "settings.json");
            if (!File.Exists(file)) return "";
            using var doc = JsonDocument.Parse(File.ReadAllText(file, Encoding.UTF8));
            foreach (var name in new[] { "analysisOrchestrator", "AnalysisOrchestrator" })
            {
                if (!doc.RootElement.TryGetProperty(name, out var v)) continue;
                if (v.ValueKind == JsonValueKind.String) return (v.GetString() ?? "").Trim();
            }
        }
        catch { }
        return "";
    }

    /// <summary>按 exe 目录逐层向上找 tools/analyze_orchestrator.py（源码树与发布目录都能找到）。</summary>
    static string FindOrchestratorScript()
    {
        try
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            for (var i = 0; i < 6 && dir is not null; i++, dir = dir.Parent)
            {
                var hit = Path.Combine(dir.FullName, "tools", "analyze_orchestrator.py");
                if (File.Exists(hit)) return hit;
            }
        }
        catch { }
        return "";
    }

    /// <summary>
    /// 启动编排器：把当前页 URL 与报告路径传进去，stdout/stderr 逐行以 Info 级写进分析日志。
    /// 启动失败不静默 —— 写清原因并**回退**到内置 C# 分析，保证按钮永远不会「点了没反应」。
    /// </summary>
    async Task RunOrchestratorAsync(string setting)
    {
        var url = _session.CurrentUrl;
        if (url.Length == 0)
        {
            _session.Log.Info("编排器", "当前没有已打开的页面，回退到内置分析");
            _ = AnalyzeAsync();
            return;
        }

        string exe;
        string prefix;
        if (setting.EndsWith(".py", StringComparison.OrdinalIgnoreCase))
        {
            exe = "python";                                   // 配置的是脚本路径：用 PATH 里的 python
            prefix = Quote(setting);
        }
        else
        {
            exe = setting;                                    // 配置的是解释器/可执行文件
            var script = FindOrchestratorScript();
            if (script.Length == 0)
            {
                _session.Log.Error("编排器", "找不到 tools/analyze_orchestrator.py；请在 settings.json 里把 "
                    + "analysisOrchestrator 直接写成脚本路径，或留空用内置分析");
                _ = AnalyzeAsync();
                return;
            }
            prefix = Quote(script);
        }

        var report = Path.Combine(AppPaths.ConfigDir, "analysis_report.txt");
        var args = $"{prefix} --url {Quote(url)} --out {Quote(report)}";
        var psi = new ProcessStartInfo(exe, args)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Path.GetDirectoryName(prefix.Trim('"')) ?? AppContext.BaseDirectory,
        };
        // 让子进程说 UTF-8 且不缓冲：否则中文日志会在管道里按 cp936 乱码
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        psi.Environment["PYTHONUNBUFFERED"] = "1";

        _analyzing = true;
        _analyze.Text = "停止分析";
        try
        {
            var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            proc.OutputDataReceived += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data)) _session.Log.Info("编排器", e.Data);
            };
            proc.ErrorDataReceived += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data)) _session.Log.Info("编排器错误", e.Data);
            };
            _orchestrator = proc;
            proc.Start();
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            _session.Log.Info("编排器", $"已启动：{exe} {args}");
            OnStatus("编排器运行中…");
            await proc.WaitForExitAsync();
            var code = proc.ExitCode;
            _session.Log.Info("编排器", code == 0
                ? $"编排器完成，报告：{report}"
                : $"编排器退出码 {code}（未全站通过，缺口见报告：{report}）");
            OnStatus(code == 0 ? "编排器完成" : "编排器有站点未达标，请看日志与报告");
        }
        catch (Exception ex)
        {
            _session.Log.Error("编排器", $"启动失败：{ex.Message}（请检查 analysisOrchestrator 是否是可执行的 "
                + $"python 或脚本路径）；已回退到内置分析");
            _orchestrator = null;
            _analyzing = false;
            _analyze.Text = "一键分析";
            _ = AnalyzeAsync();
            return;
        }
        finally
        {
            if (_orchestrator is not null)
            {
                try { _orchestrator.Dispose(); } catch { }
                _orchestrator = null;
            }
            _analyzing = false;
            _analyze.Text = "一键分析";
        }
    }

    /// <summary>终止编排器子进程（连同它拉起的 chrome/子进程）。</summary>
    void KillOrchestrator()
    {
        var proc = _orchestrator;
        if (proc is null) return;
        try
        {
            if (!proc.HasExited) proc.Kill(entireProcessTree: true);
            _session.Log.Info("编排器", "已终止编排器子进程");
        }
        catch (Exception ex)
        {
            _session.Log.Error("编排器", "终止失败：" + ex.Message);
        }
    }

    static string Quote(string s) => "\"" + s.Replace("\"", "\\\"") + "\"";

    /// <summary>
    /// 浏览器侧的一次性提示（初始化完成、提交结果、脚本匹配中…）。
    /// 需求（2026-12-13 第二轮）：这类文字不再挤在日志条右端那一格里，改由主窗体的底部
    /// 状态栏显示（整窗宽度，网址不会被截断）。这里只记录 + 转发。
    /// </summary>
    void OnStatus(string text)
    {
        if (IsDisposed) return;
        _statusText = text ?? "";
        if (!IsHandleCreated) return;
        if (InvokeRequired) { try { BeginInvoke(new Action(() => PushStatus())); } catch { } return; }
        PushStatus();
    }

    void PushStatus()
    {
        if (StatusSink is null) return;
        try { StatusSink(_statusText); } catch { /* 主窗体正在关闭时忽略 */ }
    }

    /// <summary>下载队列状态写进日志条右端（由主窗体在队列变化时调用）。</summary>
    internal void SetQueueStatus(string text)
    {
        if (IsDisposed || _status.IsDisposed) return;
        try
        {
            if (InvokeRequired) { BeginInvoke(new Action(() => _status.Text = text)); return; }
            _status.Text = text;
        }
        catch { /* 关闭中 */ }
    }

    void OnLogEntry(AnalysisLogEntry entry)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try
        {
            if (InvokeRequired) { BeginInvoke(new Action(() => _logPanel.Append(entry))); return; }
            _logPanel.Append(entry);
        }
        catch { /* 关闭中丢最后几条日志，不影响分析 */ }
    }

    /// <summary>
    /// 嗅探器被清空（只发生在「换了一部剧」时，见 BrowserSession.ApplyScope）。
    /// 界面必须同步清，否则会重复显示。
    /// <para>
    /// 这是实测过的真 bug：分析开始时页面已经在预取整季，界面先加了 6 行「video 第01集」；
    /// 随后 <c>AnalyzeAsync</c> 内部清空字典（界面没被告知），逐集分析重新抓到的 6 条又加一遍，
    /// 用户看到的就是 12 行、前 6 行集名全错。字典是 6 条、界面 12 行，两边就此错位。
    /// </para>
    /// </summary>
    void OnMediaCleared()
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(new Action(ClearMediaRows)); } catch { }
    }

    /// <summary>清空结果表以及所有与之配套的映射（必须在 UI 线程调用）。</summary>
    void ClearMediaRows()
    {
        if (IsDisposed) return;
        _seen.Clear();      // 不清会导致重新抓到的同一条被当成重复挡掉
        _rowOf.Clear();
        lock (_pendingRows) _pendingRows.Clear();   // 否则下一次 FlushRows 把上一轮的残留加回来
        _grid.Rows.Clear();
        UpdateCount();
    }

    void OnMediaFound(SniffedMedia m)
    {
        if (IsDisposed || !IsHandleCreated) return;
        // 作用域兜底：结果表只显示「当前正在爬的这部剧」。写入端（嗅探器）已经拦过一次，
        // 这里再拦一次是为了「分析中途切了作用域」这种极端时序不把别的剧的行加进来。
        if (!_session.Sniffer.IsInScope(m)) return;
        // 不直接 AddRow：站点脚本/整剧分析常在一瞬间推几十上百条，每条都 BeginInvoke 一个
        // lambda 会把消息队列灌满（这期间界面既不重绘也不响应点击）。攒到一次消息里批量加。
        lock (_pendingRows) _pendingRows.Add(m);
        if (_rowFlushQueued) return;
        _rowFlushQueued = true;
        try { BeginInvoke(new Action(FlushRows)); }
        catch { _rowFlushQueued = false; }
    }

    /// <summary>把攒下的候选一次性加到结果表（UI 线程，一次布局、一次计数）。</summary>
    void FlushRows()
    {
        _rowFlushQueued = false;
        SniffedMedia[] batch;
        lock (_pendingRows)
        {
            if (_pendingRows.Count == 0) return;
            batch = [.. _pendingRows];
            _pendingRows.Clear();
        }
        if (IsDisposed) return;
        _grid.SuspendLayout();
        _addingRows = true;
        try
        {
            foreach (var m in batch) AddRow(m);
        }
        finally
        {
            _addingRows = false;
            _grid.ResumeLayout();
        }
        UpdateCount();
    }

    /// <summary>请求头补全（Cookie 到了 / extraInfo 到了）时刷新来源列。</summary>
    void OnMediaUpdated(SniffedMedia m)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try
        {
            if (InvokeRequired) { BeginInvoke(new Action(() => OnMediaUpdated(m))); return; }
            // 名字也可能被脚本回填（抓包先到是 hash 名）：名称变了就要重新定位，
            // 否则结果表不再按名称升序。走 _rowOf 直达，不扫 Tag。
            if (!_rowOf.TryGetValue(m, out var row) || row.DataGridView != _grid) return;
            var oldName = row.Cells[1].Value as string ?? "";
            row.Cells[1].Value = m.Name;
            var source = SourceText(m);
            row.Cells[2].Value = source;
            AttachCellTips(row, m);   // Cookie/主清单后缀会变，提示也得跟着变
            FitSourceColumn(source);
            if (!string.Equals(oldName, m.Name ?? "", StringComparison.Ordinal)) RepositionRow(m, row);
        }
        catch { }
    }

    void AddRow(SniffedMedia m)
    {
        var line = m.TaskLine();
        if (!_seen.Add(line)) return;
        // 结果表按名称升序：新行插到第一个「比它大」的行前面，而不是追加到末尾。
        var target = InsertIndexFor(m.Name);
        // 批量加行：一次新增里所有 CellValueChanged 都只登记一次延迟统计（见 _addingRows）
        _addingRows = true;
        int i = target;
        var source = SourceText(m);
        try { _grid.Rows.Insert(target, true, m.Name, source); }
        finally { _addingRows = false; }
        var row = _grid.Rows[i];
        row.Tag = m;
        AttachCellTips(row, m);
        FitSourceColumn(source);
        _rowOf[m] = row;
        // 整部剧一次收 600 行时，每行都全表统计一次「已选几条」是 O(n²)。
        // 合并到本轮消息循环末尾算一次就够 —— 用户看到的最多晚一帧。
        UpdateCountDeferred();
    }

    /// <summary>按名称升序返回插入位置；同名保持先来后到。</summary>
    int InsertIndexFor(string? name)
    {
        var key = name ?? "";
        for (var i = 0; i < _grid.Rows.Count; i++)
        {
            var other = _grid.Rows[i].Cells[1].Value as string ?? "";
            if (string.Compare(other, key, StringComparison.CurrentCultureIgnoreCase) > 0) return i;
        }
        return _grid.Rows.Count;
    }

    /// <summary>名称回填后把行移到正确位置，保留勾选状态与流对象映射。</summary>
    void RepositionRow(SniffedMedia m, DataGridViewRow row)
    {
        var cur = row.Index;
        if (cur < 0) return;
        var name = m.Name ?? "";
        var target = 0;
        for (var i = 0; i < _grid.Rows.Count; i++)
        {
            if (i == cur) continue;
            var other = _grid.Rows[i].Cells[1].Value as string ?? "";
            if (string.Compare(other, name, StringComparison.CurrentCultureIgnoreCase) > 0) { target = i; break; }
            target = i + 1;
        }
        if (target > cur) target--;   // 行被移除后，前面的索引整体左移一位
        if (target == cur) return;
        var on = row.Cells[0].Value is bool b && b;
        _addingRows = true;
        try
        {
            _grid.Rows.RemoveAt(cur);
            _grid.Rows.Insert(target, on, m.Name ?? "", SourceText(m));
            var inserted = _grid.Rows[target];
            inserted.Tag = m;
            AttachCellTips(inserted, m);
            FitSourceColumn(SourceText(m));
            _rowOf[m] = inserted;
        }
        finally { _addingRows = false; }
    }

    /// <summary>合并同一轮消息循环里的多次计数刷新（批量加行时用）。</summary>
    void UpdateCountDeferred()
    {
        if (_countPending) return;
        _countPending = true;
        if (IsDisposed || !IsHandleCreated) { _countPending = false; return; }
        try { BeginInvoke(new Action(() => { _countPending = false; UpdateCount(); })); }
        catch { _countPending = false; }
    }

    static string SourceText(SniffedMedia m)
    {
        var s = m.Source + (m.IsMaster ? " · 主清单" : "");
        // 缺 Cookie 的站点必然 403，直接在行里标出来，用户不必等下载失败才知道
        return s + (m.HasCookie ? " · 含Cookie" : "");
    }

    /// <summary>
    /// 用这一条来源文字把「来源」列量宽。只记「见过的最宽」，再由
    /// <see cref="ApplySourceWidth"/> 夹到上限里 —— 同一次抓取里
    /// 「网络请求」和「站点适配器 · 主清单 · 含Cookie」会交替出现，逐条重设会让列宽来回抖。
    /// </summary>
    void FitSourceColumn(string? source)
    {
        if (_sourceCol is null || string.IsNullOrEmpty(source)) return;
        var font = _grid.DefaultCellStyle.Font ?? Font;
        // +16 = 单元格左 padding 6 + 余量：不留这点，最后一个字会刚好贴边被省略号吃掉
        var need = TextRenderer.MeasureText(source, font).Width + 16;
        if (need <= _sourceNeed) return;
        _sourceNeed = need;
        ApplySourceWidth();
    }

    /// <summary>
    /// 把「来源」列设成 <c>min(需要宽度, 表格 46%, 表格宽 - 勾选列 - 名称列保留宽)</c>。
    /// 上限是必需的：来源串最长能到「站点适配器 · 主清单 · 含Cookie」，
    /// 全给它的话在 300px 的侧栏里名称列就空了。
    /// </summary>
    void ApplySourceWidth()
    {
        if (_sourceCol is null || _sourceNeed <= 0) return;
        var width = SourceColumnWidth(_grid.ClientSize.Width, _sourceNeed);
        if (_sourceCol.Width != width) _sourceCol.Width = width;
    }

    /// <summary>
    /// 来源列的宽度决策（纯函数，便于回归）：表格窄时保名称列，宽时按内容给足；
    /// 任何情况下都不小于 <see cref="SourceColumnMin"/>。
    /// </summary>
    internal static int SourceColumnWidth(int tableWidth, int needWidth)
    {
        if (tableWidth <= 0) return SourceColumnMin;
        var cap = Math.Min((int)(tableWidth * SourceColumnMaxShare), tableWidth - 30 - NameColumnReserve);
        return Math.Max(SourceColumnMin, Math.Min(needWidth, Math.Max(SourceColumnMin, cap)));
    }

    /// <summary>
    /// 一行的悬停提示：名称给全文（窄栏里常被裁成「…第0…」），来源给「完整来源 + 真实地址」。
    /// 鼠标停住就能确认是哪一条流，不必先双击复制再粘出来看。
    /// </summary>
    static void AttachCellTips(DataGridViewRow row, SniffedMedia m)
    {
        try
        {
            row.Cells[1].ToolTipText = m.Name ?? "";
            row.Cells[2].ToolTipText = $"{SourceText(m)}\n{m.Url}";
        }
        catch { /* 行已被移除（批量清空/重排）时忽略 */ }
    }

    void CheckAll(bool on)
    {
        // 逐行赋值同样会逐格触发 CellValueChanged：600 行 × 全表统计 = O(n²)。
        // 与批量加行共用同一个门闩，最后统一刷一次。
        _addingRows = true;
        try { foreach (DataGridViewRow row in _grid.Rows) row.Cells[0].Value = on; }
        finally { _addingRows = false; }
        UpdateCount();
    }

    /// <summary>
    /// 切回本页时把焦点交还网页（已初始化）或地址栏。
    /// <para>
    /// 不做这一步，从下载页切回来键盘输入毫无反应 —— WebView2 是独立子窗口，
    /// 纯 Panel 的焦点不会自动传给它的 HWND，用户得先点一下网页才能打字，
    /// 表现为「切回来以后地址栏/网页都不响应键盘」。
    /// </para>
    /// </summary>
    internal void FocusContent()
    {
        if (IsDisposed || !IsHandleCreated) return;
        try
        {
            var view = _session.View;
            if (view is { IsHandleCreated: true, Visible: true }) { view.Focus(); return; }
        }
        catch { }
        try { _address.Focus(); } catch { }
    }

    // ---- 自动化验证用（不参与界面逻辑）----
    /// <summary>浏览器侧状态文案（验证提交结果的说法）。它现在显示在主窗体底栏，见 <see cref="StatusSink"/>。</summary>
    internal string StatusForTest => _statusText;
    /// <summary>日志条右端那一格（下载队列状态）的当前文案。</summary>
    internal string QueueStatusForTest => _status.Text;
    /// <summary>结果表行数（提交闭环验证用）。</summary>
    internal int RowCountForTest => _grid.Rows.Count;
    /// <summary>勾选行数。</summary>
    internal int CheckedCountForTest => _grid.Rows.Cast<DataGridViewRow>().Count(r => r.Cells[0].Value is bool b && b);
    /// <summary>全选 / 全不选（右键菜单同一入口）。</summary>
    internal void CheckAllForTest(bool on) => CheckAll(on);

    /// <summary>右键菜单用：复制当前行的真实地址（列表里已经不显示地址列了）。</summary>
    void CopyCurrentUrl()
    {
        if (_grid.CurrentRow?.Tag is not SniffedMedia m) return;
        CopyToClipboard(m.Url);
        OnStatus("已复制这条流的真实地址");
    }

    void ClearResults()
    {
        _session.Log.Key("界面", $"清空嗅探结果：移除 {_grid.Rows.Count} 行");
        _session.Sniffer.Clear();
        _seen.Clear();
        _rowOf.Clear();
        // 待入表的攒批也要清：否则清空后下一次 FlushRows 会把上一轮的残留加回来
        lock (_pendingRows) _pendingRows.Clear();
        _grid.Rows.Clear();
        UpdateCount();
    }

    void UpdateCount()
    {
        var sel = _grid.Rows.Cast<DataGridViewRow>().Count(r => r.Cells[0].Value is bool b && b);
        _submit.Text = $"提交下载 ({sel})";
        // 窄栏用紧凑文案：完整那句要 134px，会跟「清空结果 / 提交下载」抢位置
        _count.Text = _barCompact
            ? $"{_grid.Rows.Count} 条"
            : $"已抓 {_grid.Rows.Count} 条 · 已选 {sel} 条";
        CenterCountLabel();
    }

    /// <summary>
    /// 「已抓 N 条 · 已选 M 条」在底栏里垂直居中。
    /// <para>
    /// AutoSize 的 Label 在 FlowLayoutPanel 里只能靠上边距摆位，原来写死 <c>Margin.Top = 9</c>：
    /// 48px 高的底栏里文字重心偏上 5~6px，紧挨着下面的深色日志条时尤其明显（需求截图）。
    /// 改成按底栏实际高度算 —— 底栏高度将来变了也不会再飘。
    /// </para>
    /// </summary>
    void CenterCountLabel()
    {
        if (_count.IsDisposed) return;
        // 量底栏本身（48px）而不是 FlowLayoutPanel：AutoSize 的面板高度不保证等于宿主高度
        var hostH = _barPanel?.Height ?? _count.Parent?.Height ?? 0;
        if (hostH <= 0) return;
        // 1px 是底栏顶部那条分隔线，文字要排在它下面
        var top = Math.Max(0, (hostH - 1 - _count.PreferredHeight) / 2);
        if (_count.Margin.Top == top) return;
        _count.Margin = new Padding(10, top, 0, 0);
    }

    // ============================================================
    // 提交下载
    // ============================================================
    async void Submit()
    {
        // 按钮事件是 async void：异常没有上层可以接，会直接变成 WinForms 未处理异常（进程退出）。
        // SubmitPickedAsync 自己兜了入队段，但 TaskLine / 补 Cookie / 勾选遍历仍在外面。
        try
        {
            var picked = PickedMedia();
            if (picked.Count == 0)
            {
                MessageBox.Show(this, "请先勾选要提交的流。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            await SubmitPickedAsync(picked);
        }
        catch (Exception ex)
        {
            _session.Log.Error("提交", "提交异常：" + ex.Message);
            OnStatus("提交失败：" + ex.Message);
        }
    }

    /// <summary>当前勾选中的流（按结果表顺序）。</summary>
    internal List<SniffedMedia> PickedMedia()
    {
        var picked = new List<SniffedMedia>();
        foreach (DataGridViewRow row in _grid.Rows)
        {
            if (row.Cells[0].Value is not bool on || !on || row.Tag is not SniffedMedia m) continue;
            picked.Add(m);
        }
        return picked;
    }

    /// <summary>
    /// 提交这批流：先剔掉「已经在下载队列里」的，剩下的补 Cookie 后入队，最后收尾界面。
    /// <para>
    /// 为什么要先剔：队列按「流指纹」判重（同一集换个 token 也算同一条），而浏览器页这边
    /// 只有地址。以前一律交给队列去挡 —— 于是「再点一次提交」会静默跳过每一条、仍然切到下载页，
    /// 用户看到的是一排「跳过 N 条」，以为提交失败。现在：
    /// </para>
    /// <list type="bullet">
    /// <item>全都在队列里 → <b>不切页</b>，状态栏直说「这些已经在下载队列里」；</item>
    /// <item>一部分在 → 只提交新的，状态栏分开报「已提交 X · 已在队列 Y」；</item>
    /// <item>真正入队的行<b>取消勾选</b>（它们已经在队列里，再留着勾选只会让人重复点）。</item>
    /// </list>
    /// 与按钮共用同一条路径，测试直接调这个方法即可（不会弹窗）。
    /// </summary>
    internal async Task<BrowserSubmit> SubmitPickedAsync(IReadOnlyList<SniffedMedia> picked)
    {
        if (picked.Count == 0) return new BrowserSubmit(0, 0, 0, 0);

        // 已在队列里的先挑出来。用委托而不是让浏览器页自己查队列：队列归主窗体，页面不该持有它。
        var already = _inQueue is null
            ? new List<SniffedMedia>()
            : picked.Where(m => _inQueue(m.Url)).ToList();
        var fresh = already.Count == 0 ? [.. picked] : picked.Where(m => !already.Contains(m)).ToList();

        if (fresh.Count == 0)
        {
            var msg = already.Count == 1
                ? "这条流已经在下载队列里（切到「下载队列」可看进度）"
                : $"这 {already.Count} 条流都已经在下载队列里（切到「下载队列」可看进度）";
            _session.Log.Key("提交", $"重复提交被拦下：{already.Count} 条都已在队列中，未重复入队");
            OnStatus(msg);
            return new BrowserSubmit(0, 0, 0, picked.Count);
        }

        // 入队前最后补一次 Cookie：抓包时 CDP 可能没带（或带的是几分钟前的旧值），
        // 而缺少播放凭证 Cookie 正是「每一集都 403」的直接原因。
        _submit.Enabled = false;
        try { await _session.AttachCookiesAsync(fresh); }
        catch (Exception ex) { _session.Log.Warn("Cookie", "补 Cookie 失败（不影响提交）：" + ex.Message); }
        finally { _submit.Enabled = true; }

        var lines = new List<string>();
        var title = "";
        foreach (var m in fresh)
        {
            lines.Add(m.TaskLine());
            if (title.Length == 0)
                title = Regex.Replace(m.Name, @"\s*第\s*\d+\s*集.*$", "").Trim();
        }

        // 这里是 async void（按钮事件）调下来的，异常没有上层可以接 —— 队列解析 / 落盘失败若逃出去，
        // 会直接变成 WinForms 未处理异常（进程退出）。入队这段必须自己兜住。
        try
        {
            // noCookie 按「实际提交的那批」算：原来统计的是 picked，把已存在队列里的也算进
            // 「缺 Cookie」里，状态栏/日志的数字与实际请求不符。
            var noCookie = fresh.Count(m => !m.HasCookie);
            var result = _ingest(new BridgePush(string.Join("\n", lines), title, lines.Count));
            _session.Log.Key("提交", $"勾选 {picked.Count} 条（其中已在队列 {already.Count} 条）· 提交 {fresh.Count} 条"
                                    + $"（含 Cookie {fresh.Count(m => m.HasCookie)} 条）"
                                    + $" → 入队 {result.Added} 条 · 跳过 {result.Skipped.Count} 条");

            // 提交成功后把这一批的勾选全部清掉（入队的 + 本来就在队列里的都算「已处理」）：
            // 勾选的含义是「待提交」，提交过还留着勾选，下次一点又是同一批。
            // 队列没接住的（重复/无效）行也一起清，跳过条数已在状态栏写明。
            if (result.Added > 0) Uncheck(picked);

            var text = $"已提交 {result.Added} 条";
            if (already.Count > 0) text += $"，{already.Count} 条已在队列";
            if (result.Skipped.Count > 0) text += $"，跳过 {result.Skipped.Count} 条";
            // 只写「结果」，不写「正在切到下载队列…」—— 切页后这句话会一直挂在状态栏上，
            // 用户切回来看到的还是它，既过期又看不懂。
            OnStatus(result.Added > 0
                ? text + " · 结果仍在，可继续抓下一部"
                : text + "（没有新任务入队，留在本页）");
            if (result.Added > 0) _onSubmitted?.Invoke(new BrowserSubmit(result.Added, result.Skipped.Count, noCookie, lines.Count));
            return new BrowserSubmit(result.Added, result.Skipped.Count, noCookie, lines.Count);
        }
        catch (Exception ex)
        {
            _session.Log.Error("提交", "入队失败：" + ex.Message);
            OnStatus("提交失败：" + ex.Message);
            return new BrowserSubmit(0, 0, 0, lines.Count);
        }
    }

    /// <summary>把这些流的行取消勾选（入队成功后调用）。批量改值只刷一次计数。</summary>
    void Uncheck(IEnumerable<SniffedMedia> items)
    {
        var touched = false;
        _addingRows = true;
        try
        {
            foreach (var m in items)
            {
                if (!_rowOf.TryGetValue(m, out var row) || row.DataGridView != _grid) continue;
                if (row.Cells[0].Value is bool b && b) { row.Cells[0].Value = false; touched = true; }
            }
        }
        finally { _addingRows = false; }
        if (touched) UpdateCount();
    }


    // ============================================================
    // 收藏夹（抽屉式，替代原来的右键菜单）
    // ============================================================
    void ToggleFavorites()
    {
        if (_drawer.IsOpen) { CloseFavorites(); return; }
        LayoutDrawer();
        _drawer.OpenWith(_favorites);
        _drawer.BringToFront();
        SyncFavButton();
        OnStatus(_favorites.Count == 0
            ? $"「{Favorites.Folder}」是空的 · 点地址栏右侧 ★ 收藏当前页"
            : $"{Favorites.Folder}：{_favorites.Count} 条 · 点一条即可打开，行尾 × 删除");
    }

    void CloseFavorites()
    {
        if (!_drawer.IsOpen) return;
        _drawer.Close();
        SyncFavButton();
    }

    void SyncFavButton()
    {
        if (_favToggle is null) return;
        // 文字固定，只翻 ▾ 的朝向：胶囊宽度不变，抽屉一开一收时按钮不会左右跳。
        _favToggle.CaretUp = _drawer.IsOpen;
        _favToggle.Invalidate();
    }

    /// <summary>
    /// 摆抽屉：<b>整块盖住右侧「结果列表栏」（<see cref="_split"/>.Panel2）</b>。
    /// <para>
    /// 需求（2026-12-13 补充）：抽屉打开时结果列表要一点都看不见。原来抽屉是固定 384px 贴在
    /// 页面右边缘 —— 结果列比它宽时左边会漏出「名称 / 来源」两列，像没盖严；结果列被拖窄时
    /// 又会反过来压到网页上。现在直接取 Panel2 的实际矩形（换算到本页客户坐标），
    /// 网页区 / 结果列的比例本来就是用户可拖的，宽窄都跟着结果列走。
    /// </para>
    /// <para>
    /// 结果列窄于 320px 时不再继续收窄（行内标题 + 行尾两个按钮需要这点位置），
    /// 多出来的宽度往左压到网页区上 —— 抽屉是覆盖层，压住一点网页不影响「结果列全被盖住」。
    /// 底边仍停在分析日志条上方：抓流进度和报错必须始终可见。
    /// </para>
    /// </summary>
    void LayoutDrawer()
    {
        if (IsDisposed || _bar is null || !_split.IsHandleCreated) return;
        const int minWidth = 320;
        // 结果列在本页里的矩形：直接累加偏移，不走屏幕坐标 —— 拖分隔条时 SplitterDistance
        // 是同步更新的，而 Panel2 的原生窗口要到下一次 WM_SIZE 才挪，用 RectangleToScreen
        // 会在拖动那一帧算到旧位置（抽屉原地不动，结果列已经跑左边去了）。
        var column = _split.Panel2;
        var r = new Rectangle(_split.Left + column.Left, _split.Top + column.Top,
                              Math.Max(0, column.Width), Math.Max(0, column.Height));
        var w = Math.Max(minWidth, r.Width);
        var top = Math.Max(0, r.Top);
        // 底边与结果列底边齐平（结果列下面就是日志条），但绝不吃进日志条：
        // 日志条还没完成布局（首次打开 / 极端尺寸）时退回「日志条收起高度」的估算。
        var logTop = _logPanel.Height > 0
            ? _logPanel.Top
            : ClientSize.Height - AnalysisLogPanel.HeaderBarHeight;
        // 上限（而非下限）是日志条上沿：宁可在极端矮窗口里收窄抽屉，也不许盖住日志条。
        var avail = Math.Min(logTop, r.Bottom) - top;
        var h = Math.Max(160, avail);
        _drawer.Size = new Size(w, h);
        // 右边缘与结果列的右边缘对齐：多出来的宽度（minWidth 兜底）全往左伸
        _drawer.Location = new Point(Math.Max(0, r.Right - w), top);
    }

    void BookmarkCurrent()
    {
        // ① 取「此刻」的地址，而不是上一次全页导航的地址：短剧站几乎都是单页应用，
        //    站内点进剧集走 history.pushState，不触发 NavigationCompleted ——
        //    用 CurrentUrl 会导致「在剧集页点收藏，收进去的是首页」。
        var url = _session.LiveUrl;
        if (url.Length == 0) url = _address.Text.Trim();
        if (url.Length == 0) { OnStatus("还没有打开任何页面"); return; }
        if (Favorites.Contains(_favorites, url))
        {
            OnStatus("这一页已经在收藏夹里了");
            return;
        }
        // ② 默认名用页面 <title>（短剧站上通常就是剧名），取不到才退回「域名 + 路径」。
        //    以前一律用域名+路径，收藏夹里一排全是「aihuangdou.com/video/38244/」，认不出是哪部剧。
        var initial = _session.LiveTitle.Trim();
        if (initial.Length == 0) initial = TitleOf(url);
        var input = PromptBookmark(initial, url, "收藏当前页面");
        // ③ 取消就是取消。以前 Prompt 在取消时返回默认值，用户按「取消」照样被收藏一页。
        if (input is null) { OnStatus("已取消收藏"); return; }
        var (name, finalUrl) = input.Value;
        if (Favorites.Contains(_favorites, finalUrl)) { OnStatus("这一页已经在收藏夹里了"); return; }
        // 收藏夹只有一个文件夹：新收藏一律进「AI短剧」
        _favorites.Add(new Favorite { Title = name, Url = finalUrl, Group = Favorites.Folder });
        Favorites.Save(_favorites);
        _session.Log.Info("收藏", $"已收藏「{name}」→ {Favorites.Folder}");
        OnStatus($"已收藏到「{Favorites.Folder}」：{name}");
        if (_drawer.IsOpen) { _drawer.ReloadList(); LayoutDrawer(); }
    }

    /// <summary>
    /// 右键「添加…」：手填名称 + 网址。与 ★ 的区别是允许存一个<b>当前没打开</b>的地址 ——
    /// 站点换域名、旧收藏失效时，用户常常要把别处抄来的地址手工补一条。
    /// </summary>
    void AddFavoriteManual()
    {
        var pageUrl = _session.LiveUrl;
        if (pageUrl.Length == 0) pageUrl = _address.Text.Trim();
        var input = PromptBookmark("", pageUrl, "添加收藏");
        if (input is null) { OnStatus("已取消添加"); return; }
        var (name, url) = input.Value;
        url = url.Trim();
        if (url.Length == 0) { OnStatus("网址不能为空"); return; }
        if (Favorites.Contains(_favorites, url)) { OnStatus("这个网址已经在收藏夹里了"); return; }
        var title = name.Trim().Length > 0 ? name.Trim() : TitleOf(url);
        _favorites.Add(new Favorite { Title = title, Url = url, Group = Favorites.Folder });
        Favorites.Save(_favorites);
        _session.Log.Info("收藏", $"已添加收藏「{title}」→ {url}");
        OnStatus($"已添加到「{Favorites.Folder}」：{title}");
        if (_drawer.IsOpen) { _drawer.ReloadList(); LayoutDrawer(); }
    }

    void DeleteFavorite(Favorite f)
    {
        if (!_favorites.Remove(f)) return;
        Favorites.Save(_favorites);
        _drawer.ReloadList();
        _session.Log.Info("收藏", $"已删除收藏「{f.Title}」");
        OnStatus($"已从收藏夹删除：{f.Title}");
    }

    /// <summary>
    /// 修改一条收藏：名称与网址都能改（站点搬域名、收藏时粘错地址都靠它，
    /// 以前只能删了重收藏，还得重新进一次页面）。
    /// </summary>
    void EditFavorite(Favorite f)
    {
        var input = PromptBookmark(f.Title, f.Url, "修改收藏");
        if (input is null) return;
        var (title, url) = input.Value;
        // 网址只改大小写/末尾斜杠不算改，其余若撞上已有条目就挡住——
        // 抽屉里出现两条一模一样的收藏，除了误删没有别的意义
        var changed = !string.Equals(Favorites.Normalize(url), Favorites.Normalize(f.Url),
                                     StringComparison.OrdinalIgnoreCase);
        if (changed && Favorites.Contains(_favorites, url))
        {
            OnStatus("这个网址已经在收藏夹里了");
            return;
        }
        f.Title = title;
        f.Url = url;
        Favorites.Save(_favorites);
        _drawer.ReloadList();
        LayoutDrawer();
        _session.Log.Info("收藏", $"已修改收藏「{title}」→ {url}");
        OnStatus($"已保存收藏：{title}");
    }

    static string TitleOf(string url)
    {
        try
        {
            var u = new Uri(url);
            return u.Host + u.AbsolutePath;
        }
        catch { return url; }
    }

    /// <summary>
    /// 收藏项编辑框：名称与网址都能改。收藏新页、修改已有收藏共用同一个框。
    /// <para>
    /// 返回 <c>null</c> = 用户取消。调用方必须区分「取消」与「用默认值」——
    /// 旧版 Prompt 在取消时返回默认名，导致用户按「取消」也被收藏了一页（本轮修掉）。
    /// </para>
    /// </summary>
    (string Title, string Url)? PromptBookmark(string title, string url, string caption)
    {
        using var dlg = new Form
        {
            Text = caption, StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            ClientSize = new Size(480, 202), ShowInTaskbar = false,
            Font = new Font("Microsoft YaHei UI", 9F),
        };

        dlg.Controls.Add(new Label
        {
            Text = "名称", AutoSize = true, ForeColor = Theme.TextMuted, Location = new Point(16, 16),
        });
        var nameBox = new TextBox
        {
            Text = title, Font = new Font("Microsoft YaHei UI", 10F),
            Location = new Point(16, 38), Width = 448,
        };
        dlg.Controls.Add(nameBox);

        dlg.Controls.Add(new Label
        {
            Text = "网址", AutoSize = true, ForeColor = Theme.TextMuted, Location = new Point(16, 76),
        });
        var urlBox = new TextBox
        {
            Text = url, Font = new Font("Microsoft YaHei UI", 9F),
            Location = new Point(16, 98), Width = 448,
        };
        dlg.Controls.Add(urlBox);

        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom, Height = 46, FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(0, 8, 12, 8),
        };
        var ok = new Button
        {
            Text = "确定", Size = new Size(80, 28), FlatStyle = FlatStyle.Flat,
            BackColor = Theme.Accent, ForeColor = Color.White,
        };
        ok.FlatAppearance.BorderSize = 0;
        var cancel = new Button
        {
            Text = "取消", Size = new Size(80, 28), FlatStyle = FlatStyle.Flat, DialogResult = DialogResult.Cancel,
        };
        ok.Click += (_, _) =>
        {
            // 名称不允许空：空名字在抽屉里就是一行点不动的空白
            if (nameBox.Text.Trim().Length == 0) { nameBox.Focus(); return; }
            dlg.DialogResult = DialogResult.OK;
        };
        bar.Controls.Add(ok);
        bar.Controls.Add(cancel);
        dlg.Controls.Add(bar);
        dlg.AcceptButton = ok;
        dlg.CancelButton = cancel;

        if (dlg.ShowDialog(this) != DialogResult.OK) return null;
        var t = nameBox.Text.Trim();
        var u = urlBox.Text.Trim();
        return (t.Length > 0 ? t : title, u.Length > 0 ? u : url);
    }

    static void CopyToClipboard(string text)
    {
        try { Clipboard.SetText(text); } catch { }
    }
}
