using System.Drawing;
using System.Windows.Forms;
using M3U8DL.Browser;

namespace M3U8DL;

/// <summary>
/// MainForm 的纯 UI 构建部分（PRD §2 控件树 + §3 视觉规格）。
/// 设置浮层按作用域分三组（通用 / RE / yt-dlp），组内布局由 BuildSettingsOverlay 显式给尺寸：
/// 隐藏容器里的 Dock 不会自动拉伸，GroupBox 必须自带 Size/Location。
/// 反射契约字段仍声明在主文件 MainForm.cs（partial 编译后同属一个类型）。
/// </summary>
internal sealed partial class MainForm : Form
{
    // ---- S4 新布局字段（跨方法访问）----
    // 遮罩层刻意用普通 Panel，不开双缓冲：它的底色是带 alpha 的深色（FillRectangle 时由 GDI+
    // 与下面的界面做混合，这就是"半透明遮罩"的效果）。改成双缓冲后，混合会发生在
    // BufferedGraphics 的内存位图上 —— 那张位图初始内容未定义，alpha 叠在它上面会发黑，
    // 视觉直接变样。掉帧的主因不在这里（见 CloseSettings / QueueMcpApply 的说明），不值得为它冒险。
    readonly Panel settingsOverlay = new()
    {
        Dock = DockStyle.Fill,
        Visible = false,
        BackColor = Color.FromArgb(140, 31, 41, 55),
    };
    readonly CardPanel settingsCard = new() { CornerRadius = 14 };
    // 曾用 Color.Transparent：它会让每个子控件重绘时都向上问一次父背景（透明链），
    // 卡片底色本来就是 Surface，改成实色后链路断掉，重绘成本直接降下来，视觉完全一致。
    readonly Panel compatHost = new() { BackColor = Theme.Surface };

    // 这两组现在都在设置浮层里，是 compatHost 的直接子控件（布局断言 C）。
    // CardGroupBox 继承 GroupBox：as GroupBox / OfType<GroupBox> / Text 断言全部成立，外观为现代圆角卡片。
    readonly CardGroupBox optGroup = new() { Text = "通用设置" };
    // 「下载选项」从主界面左栏整体搬进设置浮层（本轮需求），Text 与浮层里其余分组统一样式
    readonly CardGroupBox perfGroup = new() { Text = "性能设置" };

    readonly Label lblStatus = new()
    {
        Text = "就绪",
        AutoSize = true,
        ForeColor = Theme.TextSecondary,
        Font = Theme.Fonts.Caption,
    };
    readonly Label dotYtDlp = MakeDot();
    readonly Label dotRe = MakeDot();
    readonly Label dotFfmpeg = MakeDot();

    /// <summary>
    /// 「N_m3u8DL-RE 可用」圆点的防抖器。只有 UNC 路径（\\host\share）才用得上 ——
    /// 那种路径每敲一个字符 File.Exists 都要走一次网络往返，能把输入框卡住好几秒。
    /// 本地路径（含手输过程中的 D:\t、D:\to 这种半截路径）查盘是微秒级，同步查即可，
    /// 否则「点浏览选完文件」也要等 250ms 才变色，用户能感觉到迟滞。
    /// </summary>
    readonly System.Windows.Forms.Timer reDotDebounce = new() { Interval = 250 };

    readonly BadgeLabel badgeRight = new() { Pill = true, Diameter = 22 };
    readonly Panel emptyGridState = MakeEmptyState("还没有任务", "点工具栏「粘贴」，或把 .txt / .m3u8 拖进队列");

    // ============================================================
    // 固定比例布局（基准 = 用户提交的截图 1080×793）
    // ============================================================
    /// <summary>「剧集队列」列宽占窗口宽度的比例：截图左侧栏 300 / 1080 ≈ 0.278。</summary>
    const float LeftColRatio = 0.278f;
    /// <summary>下载页底部「运行日志」行高占内容区高度的比例：与浏览器页一致取 0.234。</summary>
    const float LogRowRatio = 0.234f;
    /// <summary>左栏与「运行日志」通栏的引用：窗口尺寸变化时按比例重算宽度 / 日志高度（局部变量拿不到）。</summary>
    Panel? leftColPanel;
    /// <summary>底部通栏日志条（Dock=Bottom）。高度由 <see cref="ApplyProportionalLayout"/> 按比例写。</summary>
    Panel? logHostPanel;
    // 「① 添加任务」卡片已整体取消（需求变更）：粘贴进右侧工具栏，选文件/手动输入进队列右键菜单。
    readonly CardGroupBox optsGroup = new() { Text = "下载选项" };

    // ============================================================
    // 界面搭建
    // ============================================================
    /// <summary>
    /// 顶栏 / 状态栏。做成字段是为了让 <see cref="ApplyProportionalLayout"/> 读它们的
    /// <b>实际高度</b>而不是常量：AutoScaleMode=Dpi 下这两个控件会被系统缩放放大
    /// （125% → 56 变 70），拿常量扣减会让内容区高度多算，日志区与队列区的比例
    /// 在不同 DPI 的屏幕上就不一致。
    /// </summary>
    Panel? topBar;
    Panel? statusBar;

    void BuildUi()
    {
        Text = "M3U8 批量下载器";
        BackColor = Theme.Canvas;

        // ---------- TopBar ----------
        // 左侧的大图标 + 产品名 + 副标题已整块取消（需求）：窗口标题栏本身已经写了程序名，
        // 再放一份 14pt 的标题既占掉顶栏最宝贵的横向空间，也让「浏览器 / 下载队列」页签
        // 被推到右边、和页面内容脱节。现在顶栏只留页签（居左）+ 右侧快捷键提示与齿轮。
        topBar = new Panel { Dock = DockStyle.Top, Height = 56, BackColor = Theme.Surface };
        var shortcut = new Label
        {
            Text = "Ctrl+V 粘贴 · Ctrl+Shift+C 复制", AutoSize = true,
            Font = Theme.Fonts.Caption, ForeColor = Theme.TextMuted, Margin = Padding.Empty,
        };
        // 右上角唯一的设置入口：齿轮图标。原来左栏卡片底部还有个「更多设置 ▸」链接，
        // 与这里重复且藏在滚动区域里不易发现，已移除。
        // 用 Segoe MDL2 Assets 的 U+E713（Settings）而非「⚙」：后者是 emoji 变体，
        // 实测渲染成细线小圈且偏上不居中。
        var btnSettings = new Button
        {
            Text = "\uE713", AutoSize = false, Size = new Size(36, 32), FlatStyle = FlatStyle.Flat,
            BackColor = Theme.Surface, ForeColor = Theme.TextSecondary,
            Font = new Font("Segoe MDL2 Assets", 15F), Cursor = Cursors.Hand,
        };
        btnSettings.FlatAppearance.BorderSize = 0;
        btnSettings.FlatAppearance.MouseOverBackColor = Theme.GhostHover;
        btnSettings.FlatAppearance.MouseDownBackColor = Theme.Ghost;
        btnSettings.Click += (_, _) => OpenSettings();
        var settingsTip = new ToolTip();
        settingsTip.SetToolTip(btnSettings, "设置：性能 / 合并 / 命名 / 网络");
        // 内置浏览器的入口已升级为页签（见 BuildPageTabs）：首页就是浏览器，
        // 「下载队列」是第二页，两页随时可切。这里不再放独立的「内置浏览器」按钮。
        // 右对齐的工具区（从右往左依次放置）
        var rightActions = new FlowLayoutPanel
        {
            Dock = DockStyle.Right, AutoSize = true, FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(8, 12, 14, 0), WrapContents = false,
        };
        // RightToLeft 流：先加的排最右，齿轮保持原有的最右位置
        rightActions.Controls.Add(btnSettings);
        // 快捷键提示：FlowLayoutPanel + AutoSize 才能让 Dock=Right 的宽度跟着文字走
        //（普通 Panel 的 AutoSize 在 Dock 模式下不会收缩宽度）
        var shortcutHost = new FlowLayoutPanel
        {
            Dock = DockStyle.Right, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.RightToLeft, WrapContents = false,
            Padding = new Padding(0, 20, 6, 0),
        };
        shortcut.Dock = DockStyle.Fill;
        shortcutHost.Controls.Add(shortcut);
        // 记下顶栏右侧工具区的左边界：页签要水平居中，居中区必须把这块扣掉（见 CenterPageTabs）
        topRightReserve = shortcutHost;
        topBar.Controls.Add(shortcutHost);
        topBar.Controls.Add(rightActions); // 后加 → 最先停靠 → 齿轮独占最右，快捷键提示落在它左边

        // ---------- Body ----------
        var bodyHost = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Canvas, Padding = new Padding(20, 16, 20, 12) };

        // ---- 左栏（固定 300）：只剩「剧集队列」一张卡片，吃满整列高度 ----
        // 需求变更（本轮）：
        //   · ① 下载选项（除 yt-dlp 引擎开关）整体移入右上角齿轮的设置浮层；
        //   · ② 性能设置同样移入设置浮层；
        //   · 「使用 yt-dlp 引擎」提到工具栏「开始下载」左侧并排 —— 切换引擎是「开跑前」的动作，
        //     贴着主按钮比埋在左栏更容易看见，也和「开始下载」形成一条因果链；
        //   · 空出来的整列高度全部给剧集队列：原来它在最小窗口下只剩表头 + 半行，
        //     现在一屏能看十几部剧，20~30 集的短剧想整部撤掉也不用滚。
        var leftCol = new Panel { Dock = DockStyle.Left, Width = 300, BackColor = Theme.Canvas, Padding = new Padding(0, 0, 8, 0) };
        leftColPanel = leftCol;
        var seriesCard = NewCard("剧集队列", 0, out var seriesBody, headerRight: seriesCount);
        seriesCard.Margin = new Padding(0);
        BuildSeriesPanel(seriesBody);
        leftCol.Controls.Add(seriesCard);

        // 主色双态按钮（开始 / 停止）—— 已移到「③ 下载队列」工具栏最右（见下方 toolBar）：
        // 主操作跟着它作用的对象（队列）走，不再孤立地压在左栏底部。这里只做外观初始化。
        btnStart.Dock = DockStyle.Fill;
        btnStart.Text = "开始下载";
        btnStart.BackColor = Theme.Accent;
        btnStart.FlatAppearance.BorderSize = 0;
        btnStart.FlatAppearance.MouseOverBackColor = Theme.AccentHover;
        btnStart.FlatAppearance.MouseDownBackColor = Theme.AccentPressed;
        btnStart.Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold);
        btnStart.Click += (_, _) => { if (batchRunning) StopBatch(); else StartBatch(); };

        // 注意：leftCol 现在挂进 colsHost，且必须放在 rightCol(Fill) 之后，见下方注释。

        // ---- 右栏：只剩「下载队列」一张卡片（标题 / 工具栏 / 表格全收进卡片）----
        // 需求 2026-12-13：下载队列的任务框要和左栏「剧集队列」等高、上下边界对齐。
        // 做法：① 两块卡片的标题都进卡片头（原来的「③」序号角标去掉 —— 两卡是并列的两块，
        //         不是第 3 步；而且 ①② 早就不存在了，留一个 ③ 只会让人去找前两步）；
        //       ② 运行日志改成两栏下方通栏 —— 左右两卡因此都吃到整列高度，天然等高。
        var rightCol = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Canvas };
        var toolBar = new Panel { Dock = DockStyle.Top, Height = 44, BackColor = Theme.Surface };
        var toolFlow = new FlowLayoutPanel { Dock = DockStyle.Left, AutoSize = true, FlowDirection = FlowDirection.LeftToRight, Padding = new Padding(0, 6, 0, 0), WrapContents = false, BackColor = Theme.Surface };
        // 粘贴排在第一位（需求：「粘贴」移到「复制选中」之前，原「① 添加任务」卡片取消后
        // 粘贴升格为工具栏最左的主入口）；后面依次是复制 / 重试 / 删除 / 定位 / 打开目录 / 清空。
        toolFlow.Controls.Add(MakeGhostButton("粘贴", () => PasteTasks()));
        toolFlow.Controls.Add(MakeGhostButton("复制选中", () => CopySelection()));
        toolFlow.Controls.Add(MakeGhostButton("重试失败", () => RetryFailed()));
        toolFlow.Controls.Add(MakeGhostButton("删除选中", () => DeleteSelected()));
        toolFlow.Controls.Add(MakeGhostButton("定位文件", () => LocateTaskFile()));
        // 「打开目录」紧跟在「定位文件」后面，且与前面四个同为 Ghost 样式：
        // 五个按钮用同一套 AutoSize 尺寸才整齐（原来是 96×32 的实心 Accent 孤块，比旁边大一截）。
        // 主色强调位让给右侧的「开始下载」——一个工具栏里只留一个主按钮。
        toolFlow.Controls.Add(MakeGhostButton("打开目录", () => OpenSaveDir()));
        // 「清空全部任务」并入同一行：原本是左栏底部一个红色文字链接，位置离队列很远、
        // 又是纯文字（不可点区域只有几个像素高），既难找也容易误触。
        // 现在做成与前五个同尺寸的描边按钮，靠 12px 的额外左间距与浏览类动作隔开，
        // 文字保持危险色，避免它在视觉上和「删除选中」混为一谈。
        var btnClearAll = MakeGhostButton("清空全部任务", () => ClearAll());
        btnClearAll.ForeColor = Theme.Danger;
        btnClearAll.Margin = new Padding(12, 0, 6, 0);
        btnClearAll.FlatAppearance.MouseOverBackColor = Theme.DangerSoft;
        var clearAllTip = new ToolTip();
        clearAllTip.SetToolTip(btnClearAll, "清空队列中的所有任务，并删除它们的临时文件 / 临时目录与 yt-dlp 缓存（下载进行中会先确认并中止）");
        toolFlow.Controls.Add(btnClearAll);
        // 「清除缓存」紧并排在「清空全部任务」后面（本轮需求变更：从左侧「设置区下方」搬过来）。
        // 两个都是清理动作，放一起才好对照 —— 左边那个连队列一起清、靠任务名找文件；
        // 这个只看现场、不看任务名，队列空着或任务早删了也能清残留。
        // 间距用 6 而不是 12：它们同属「危险清理」一组，12px 会把它推成孤立块。
        btnPurgeCache = MakeGhostButton("清除缓存", () => PurgeCache());
        btnPurgeCache.ForeColor = Theme.Danger;
        btnPurgeCache.FlatAppearance.MouseOverBackColor = Theme.DangerSoft;
        btnPurgeCache.Margin = new Padding(0, 0, 6, 0);
        tips.SetToolTip(btnPurgeCache,
            "删除保存目录里未完成的临时文件（.mp4.part、.mp4.part-Frag42.part、.mp4.ytdl 等）\n" +
            "以及 .nm3u8dl-tmp 临时目录和 yt-dlp 缓存；已下载完成的成品不会被删除。\n" +
            "与「清空全部任务」的区别：这个不看任务名，队列空着也能清。");
        toolFlow.Controls.Add(btnPurgeCache);
        // 高度统一、宽度按文字实测宽度走（8.5F）。
        // 不能用 b.PreferredSize.Width：Button 的 AutoSize 有 75px 下限（ButtonBase 的默认尺寸），
        // 「粘贴」两个字也占 75px，8 个按钮就把这一行吃满了 —— 本轮还要在右侧并排塞进
        // 「yt-dlp 引擎」开关，必须把这块压回来。改为量文字宽度 + 12px 内边距，
        // 1180 宽时 8 个按钮约 586px、与右侧 232px 的「引擎 + 开始」组合仍留 20px 余量。
        foreach (Button b in toolFlow.Controls) b.Font = new Font("Microsoft YaHei UI", 8.5F);
        var cellH = toolFlow.Controls.Cast<Button>().Max(b => b.PreferredSize.Height);
        var dpi = DeviceDpi / 96f;
        foreach (Button b in toolFlow.Controls)
        {
            // AutoSize=false 后 Height 会掉回 Button 默认的 23，必须显式补回，
            // 否则整行比「开始下载」矮一截、中心线也对不上。
            b.AutoSize = false;
            b.Width = Math.Max((int)Math.Round(40 * dpi),
                               TextRenderer.MeasureText(b.Text, b.Font).Width + (int)Math.Round(12 * dpi));
            b.Height = cellH;
            // 「清空全部任务」左侧留 8px，把浏览类动作与清理类动作隔开
            b.Margin = b == btnClearAll ? new Padding(8, 0, 4, 0) : new Padding(0, 0, 4, 0);
        }
        toolBar.Controls.Add(toolFlow);

        // 开始/停止：停在工具栏最右，主色实心，与队列区同屏。
        // 右侧固定区现在是「[ yt-dlp 引擎 开关 ] [ 开始下载 ]」并排（本轮需求）：
        // 切换引擎是「开跑前」的决策，贴着主按钮才看得见；左栏那 5 个开关已经全部进了设置浮层。
        // 宽度 232 = 6 左内边距 + 40 开关 + 82 文字 + 104 按钮。
        var startHost = new Panel
        {
            Dock = DockStyle.Right, Width = 232,
            Padding = new Padding(6, 4, 0, 8), BackColor = Color.Transparent,
        };
        var runRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1,
            Margin = Padding.Empty, Padding = Padding.Empty, BackColor = Color.Transparent,
        };
        runRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 40));
        runRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        runRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 104));
        // 必须显式给行高：RowCount=1 但没有 RowStyles 时，TLP 会退化成 100px 高的默认行，
        // 塞在 32px 的 startHost 里被裁掉 —— 表现就是「一个没有文字的蓝色方块」
        // （控件本身 100 高，文字垂直居中在 y=50，落在可视区之外）。
        runRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        // Anchor 只留 Left → TableLayoutPanel 垂直居中；与右侧文字基线对齐（同左栏旧开关的做法）
        var ytSwitch = new ToggleSwitch { Checked = true, Anchor = AnchorStyles.Left, Margin = Padding.Empty };
        // 仍以原 key 登记：C("useYtDlp")、settings.json 的 UseYtDlp / Toggles 双写恢复全部照旧
        chk["useYtDlp"] = ytSwitch;
        var ytText = new Label
        {
            Text = "yt-dlp 引擎", AutoSize = false, Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft, ForeColor = Theme.TextSecondary,
            Font = new Font("Microsoft YaHei UI", 8.5F), UseCompatibleTextRendering = true,
            Cursor = Cursors.Hand, BackColor = Color.Transparent, Margin = Padding.Empty,
        };
        ytText.Click += (_, _) => ytSwitch.Checked = !ytSwitch.Checked;
        const string ytTip = "开启：用 yt-dlp 下载（直链 / 需要 TLS 指纹的站点）\n关闭：用 N_m3u8DL-RE 下载";
        tips.SetToolTip(ytSwitch, ytTip);
        tips.SetToolTip(ytText, ytTip);
        btnStart.Margin = Padding.Empty;
        btnStart.Dock = DockStyle.Fill;
        runRow.Controls.Add(ytSwitch, 0, 0);
        runRow.Controls.Add(ytText, 1, 0);
        runRow.Controls.Add(btnStart, 2, 0);
        startHost.Controls.Add(runRow);
        toolBar.Controls.Add(startHost); // 后加 → 先停靠，独占最右

        // 队列卡片：标题「下载队列 + N 条」在卡片头，工具栏在标题下方，表格吃满剩余高度。
        var queueCard = NewCard("下载队列", 0, out var queueBody, headerRight: badgeRight);
        queueCard.Margin = Padding.Empty;   // 与左卡同为 Margin=0 —— 有上下外边距就会比左卡矮 8px
        SetupGrid();
        // 空态要盖住表格，但不能盖住工具栏：两者放进同一个 gridHost，空态只在表格这块里覆盖。
        var gridHost = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface };
        gridHost.Controls.Add(grid);
        gridHost.Controls.Add(emptyGridState);
        emptyGridState.BringToFront();
        queueBody.Controls.Add(gridHost);                                            // Fill 先加
        queueBody.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 1, BackColor = Theme.Divider });
        queueBody.Controls.Add(toolBar);                                             // Top 后加 → 排最上
        rightCol.Controls.Add(queueCard);

        // 日志卡片：**两栏下方通栏**（需求 2026-12-13）。
        // 以前它只挂在右栏底下，于是右侧「下载队列」卡被它压掉一整块高度、
        // 左边「剧集队列」却是一列到底 —— 两块卡片一高一矮，看着就不整齐。
        // 通栏之后两栏同高，日志还多了一倍的横向宽度（长地址不用再左右拖）。
        var logHost = new Panel
        {
            Dock = DockStyle.Bottom, Height = 176, BackColor = Theme.Canvas,
            Padding = new Padding(0, 8, 0, 0),   // 与上方两卡留 8px 呼吸
        };
        logHostPanel = logHost;
        // 日志卡只显示「人话」；命令行与引擎原始输出在详细日志里，点右上角链接直接打开。
        var btnDetail = new LinkLabel
        {
            Text = "详细日志", AutoSize = true, Font = Theme.Fonts.Caption,
            LinkColor = Theme.TextMuted, ActiveLinkColor = Theme.Primary,
            VisitedLinkColor = Theme.TextMuted, LinkBehavior = LinkBehavior.HoverUnderline,
            Margin = new Padding(0, 4, 2, 0), Cursor = Cursors.Hand,
        };
        btnDetail.LinkClicked += (_, _) => OpenDetailLog();
        var detailTip = new ToolTip();
        detailTip.SetToolTip(btnDetail, "打开本次运行的详细日志（命令行、引擎原始输出），路径：" + RunLog.Dir);
        var logCard = NewCard("运行日志", 0, out var logBody, headerRight: btnDetail);
        logCard.Dock = DockStyle.Fill;
        logCard.Margin = new Padding(0);
        txtLog.BorderStyle = BorderStyle.None;
        txtLog.BackColor = Theme.Surface;
        logBody.Controls.Add(txtLog);
        logHost.Controls.Add(logCard);

        // 两栏容器：左右各一张等高卡片（左边剧集队列，右边下载队列）
        var colsHost = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Canvas };
        colsHost.Controls.Add(rightCol);   // 先加：Fill 停靠时占据左栏之外的全部宽度
        colsHost.Controls.Add(leftCol);    // 后加：Left 停靠先定位，宽度 280
        // WinForms 按「后添加先停靠」的顺序处理 Dock：Fill 面板必须最先加入，
        // 否则它会独占整个客户区，紧随其后的 Dock=Left 左栏将叠在它上面，
        // 把右侧表格左侧约 280px（任务名称列与列头）整块盖住。
        bodyHost.Controls.Add(colsHost);   // 先加：Fill
        bodyHost.Controls.Add(logHost);    // 后加：Bottom 先占位，剩余高度归两栏
        // 双页容器：下载页（原来的 bodyHost）与浏览器页都挂在 pageHost 里，
        // 切换只切 Visible —— 不 reparent，因此下载中切到浏览器页也不会丢状态。
        downloadPage = bodyHost;
        pageHost.Controls.Add(downloadPage);
        Controls.Add(pageHost);
        // 顶栏必须挂在 bodyHost(Fill) 之后、statusBar 之前：
        // 后添加的先停靠，这样 Top/Bottom 先各占一条，Fill 只吃中间剩余区域。
        // （此前 topBar 构造完却从未 Controls.Add，导致标题区、快捷键提示与右上角设置按钮全都不显示，
        // 用户只能看到左栏那个「更多设置 ▸」链接。）
        // 顶栏页签：浏览器（首页）/ 下载队列
        BuildPageTabs(topBar);
        Controls.Add(topBar);

        // ---------- StatusBar ----------
        statusBar = new Panel { Dock = DockStyle.Bottom, Height = 36, BackColor = Theme.Chrome };
        statusBar.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 1, BackColor = Theme.Divider });
        // 左侧：状态文字 + 并发数。并发放在这里是为了「下载中随时可调」——
        // 藏进设置浮层里要三步才能改，而这是最常临时调整的参数。
        var statusLeft = new FlowLayoutPanel
        {
            Dock = DockStyle.Left, AutoSize = true, FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false, Padding = new Padding(20, 10, 0, 0), BackColor = Theme.Chrome,
        };
        lblStatus.Margin = new Padding(0, 2, 0, 0);
        statusLeft.Controls.Add(lblStatus);
        var concLabel = new Label
        {
            Text = "并发", AutoSize = true, Font = Theme.Fonts.Caption,
            ForeColor = Theme.TextMuted, Margin = new Padding(16, 3, 4, 0),
            Cursor = Cursors.Hand,
        };
        // 点标签即可聚焦输入框，鼠标不用瞄准那个 26px 宽的小方块
        concLabel.Click += (_, _) => nudConcInline.Focus();
        statusLeft.Controls.Add(concLabel);
        // 状态栏里只留数字：把 NumericUpDown 套进 28px 宽的灰色小胶囊，宽度设 44 让
        // 内部编辑框占满 28（44-16=28），右侧的上下微调按钮正好落在胶囊外面被裁掉。
        // 不能直接 Controls[0].Visible=false —— 隐藏后那块 16px 区域没人重绘，
        // 会残留窗口初始化时的蓝色按钮像素，状态栏上就是一个突兀的蓝方块。
        var concBox = new Panel
        {
            Size = new Size(28, nudConcInline.Height), BackColor = Theme.Ghost,
            Margin = new Padding(0, 1, 0, 0),
        };
        foreach (Control c in nudConcInline.Controls)
            if (c is TextBox tb)
            {
                tb.BackColor = Theme.Ghost;
                tb.ForeColor = Theme.TextPrimary;
                tb.BorderStyle = BorderStyle.None;
                tb.TextAlign = HorizontalAlignment.Center;
            }
        nudConcInline.Width = 44;
        nudConcInline.Location = Point.Empty;
        concBox.Controls.Add(nudConcInline);
        statusLeft.Controls.Add(concBox);
        var concTip = new ToolTip();
        concTip.SetToolTip(concBox, "同时下载的任务数（1–20），点数字可输入，下载中修改立即生效");
        statusBar.Controls.Add(statusLeft);
        var depFlow = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 10, 20, 0), WrapContents = false };
        // FlowDirection.RightToLeft 下「先添加的排在最右」，所以这里必须倒序添加，
        // 否则视觉顺序会变成 yt-dlp → RE → FFmpeg，与声明顺序相反。
        depFlow.Controls.Add(DependencyChip("yt-dlp", dotYtDlp));
        // RE 的版本页链接就挂在底边这个标签上：日志区下方原来那个同名 LinkLabel 已删除，
        // 状态栏本来就是「依赖是否就绪」的信息位，点名字看发布页比再单开一行更自然。
        depFlow.Controls.Add(DependencyChip("N_m3u8DL-RE", dotRe,
            () => OpenUrl("https://github.com/nilaoda/N_m3u8DL-RE/releases")));
        depFlow.Controls.Add(DependencyChip("FFmpeg", dotFfmpeg));
        statusBar.Controls.Add(depFlow);

        Controls.Add(statusBar);

        // ---------- SettingsOverlay（覆盖式浮层）----------
        BuildSettingsOverlay();
        Controls.Add(settingsOverlay);

        // ---------- 事件接线 ----------
        // 并发两处入口双向同步：同步过程中不再互相触发，避免来回弹跳。
        void SyncConc(decimal v)
        {
            if (syncingConc) return;
            syncingConc = true;
            try
            {
                if (nudConcInline.Value != v) nudConcInline.Value = v;
                if (nudConc.Value != v) nudConc.Value = v;
                concurrentLimit = Math.Max(1, (int)v);
            }
            finally { syncingConc = false; }
        }
        nudConc.ValueChanged += (_, _) => SyncConc(nudConc.Value);
        nudConcInline.ValueChanged += (_, _) => SyncConc(nudConcInline.Value);
        grid.RowsAdded += (_, _) => RefreshEmptyState();
        grid.RowsRemoved += (_, _) => RefreshEmptyState();
        txtLog.ContextMenuStrip = TextMenu(txtLog, canClear: true);
        txtExe.ContextMenuStrip = TextMenu(txtExe);
        // 状态点跟着「RE 可执行」文本框走：构造期这里是空的，LoadSettings 才会填上探测结果，
        // 若不重新刷新，右下角会一直停在灰色「不可用」（明明已经探测到了）。
        // 本地路径同步刷新（立即变色）；UNC 路径走防抖，见 reDotDebounce 注释。
        reDotDebounce.Tick += (_, _) => { reDotDebounce.Stop(); UpdateReDot(); };
        txtExe.TextChanged += (_, _) =>
        {
            reDotDebounce.Stop();
            if (txtExe.Text.TrimStart().StartsWith(@"\\", StringComparison.Ordinal)) reDotDebounce.Start();
            else UpdateReDot();
        };
        txtWorkDir.ContextMenuStrip = TextMenu(txtWorkDir);
        txtMux.ContextMenuStrip = TextMenu(txtMux);
        grid.ContextMenuStrip = GridMenu();
        KeyPreview = true;
        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape && settingsOverlay.Visible) { CloseSettings(); return; }
            if (!e.Control) return;
            if (e.KeyCode == Keys.V) { e.Handled = true; e.SuppressKeyPress = true; PasteTasks(); }
            else if (e.KeyCode == Keys.C && e.Shift) { e.Handled = true; e.SuppressKeyPress = true; CopySelection(); }
        };
        FormClosing += (_, e) =>
        {
            // 落一条再判断是否取消：连「关闭到托盘」这种被取消的关闭也要能看见，
            // 否则时间线上会出现「有 FormClosing 但程序还在跑」的错觉。
            RunTrace.Mark($"[FormClosing] 原因 {e.CloseReason}");
            // 「关闭时最小化到托盘」：默认关闭，勾选后点 X 不退出，只收到托盘（下载继续跑）。
            if (!exiting && C("closeToTray") && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                HideToTray();
                return;
            }
            exiting = true;
            // 退出原因必须留痕：UserClosing（点 X）/ TaskManagerClosing（任务管理器结束）/
            // WindowsShutDown / ApplicationExitCall 各有各的含义。用户报「窗口自己没了」时，
            // 这一行就能区分「他点的」还是「系统/别的程序结束的」，不用再靠猜。
            runLog.Write($"[运行] 开始退出 · 原因 {e.CloseReason}");
            batchRunning = false;
            engine.TerminateAll();
            // MCP 监听跟着程序一起退：否则端口被占，下次启动改端口会失败
            McpDebugServer.Stop();
            // 退出时还没到点的关机倒计时必须撤销：否则用户关了程序，机器仍会在他离开后关机
            AbortShutdown();
            FlushPendingSave(); // BUG-8：关闭前强制落盘，避免未提交的状态丢失
            SaveSettings();     // S6：退出时持久化选项
            DisposeTray();
        };
        // 整窗都是拖放入口（卡片取消后仍然能「拖文件进窗口」导入任务）
        EnableTaskDrop(this);

        // 构造期强制完成 compatHost 布局，保证布局断言读到的 Bounds 正确
        compatHost.CreateControl();
        compatHost.PerformLayout();
        RefreshEmptyState();
        RefreshDependencyDots();

        // 固定比例：窗口一变大变小，左栏与日志行按截图比例同步缩放（不是某一栏吃掉全部增量）
        Resize += (_, _) => ApplyProportionalLayout();
        ApplyProportionalLayout();
    }

    /// <summary>
    /// 按截图比例摆下载页的三块：左栏宽度、队列高度（弹性）、日志行高度。
    /// 窗口缩放只改这三个比例值，控件里的字号 / 行高保持原尺寸 —— 等比缩放的是「模块」，
    /// 不是文字，否则小窗口下按钮会糊成一团。
    /// </summary>
    void ApplyProportionalLayout()
    {
        if (IsDisposed) return;
        var w = ClientSize.Width;
        var h = ClientSize.Height;
        if (w <= 0 || h <= 0) return;

        if (leftColPanel is not null)
        {
            // 上限 700 而不是 460：460 在 1920 宽的全屏下只占 24%，而默认 1280 窗口是 27.8%
            // —— 全屏后左栏明显比默认窗口"瘦"，右边内容区突然多出一大截，这就是
            // 「默认布局与全屏布局不一致」的观感来源。700 让 27.8% 的比例一直保持到 2560 宽，
            // 再宽的屏才封顶。
            var lw = Math.Clamp((int)Math.Round(w * LeftColRatio), 236, 700);
            if (leftColPanel.Width != lw) leftColPanel.Width = lw;
        }
        if (logHostPanel is not null)
        {
            // 内容区高度 = 窗体高度 - 顶栏 - 状态栏。读控件实际高度而不是常量：
            // 两个 Dock 面板将来若改了高度（或系统按 DPI 缩放），常量扣减会让比例整体偏掉。
            var chrome = (topBar?.Height ?? topBarHeight) + (statusBar?.Height ?? statusBarHeight);
            var bodyH = Math.Max(240, h - chrome);
            // 窗口大于默认尺寸（最大化 / 手动拉大）时，日志条高度锁在基准值上：
            // 多出来的高度给队列区，避免「最大化之后日志吃掉半屏」。
            var baseBody = Math.Min(bodyH, Math.Max(240, BaseClientHeight - chrome));
            var logH = Math.Clamp((int)Math.Round(baseBody * LogRowRatio), 120, 340);
            if (Math.Abs(logHostPanel.Height - logH) > 1) logHostPanel.Height = logH;
        }
    }

    /// <summary>顶栏 / 状态栏高度（固定像素，不参与等比缩放）。</summary>
    const int topBarHeight = 56;
    const int statusBarHeight = 36;

    /// <summary>
    /// 主窗体默认客户区高度（<see cref="MainForm.ClientSize"/> = 1400×1050，见 MainForm.cs）。
    /// 窗口比它更高时，底部日志行不再跟着变高（需求：最大化后日志区保持原高度）。
    /// </summary>
    const int BaseClientHeight = 1050;

    /// <summary>
    /// Step 卡片：投影宿主 + 白色圆角 CardPanel + 标题 + 内容容器。
    /// height&gt;0 → Dock=Top 固定高度；height<=0 → Dock=Fill（队列区）。
    /// 注意：card 内先加 body(Fill) 再加 title(Top)，后加的 Dock=Top 才排在最上方。
    /// </summary>
    ShadowHost NewCard(string title, int height, out Panel body, bool showHeader = true,
                       Control? headerRight = null)
    {
        var host = new ShadowHost { CornerRadius = 14 };
        if (height > 0) { host.Dock = DockStyle.Top; host.Height = height; }
        else host.Dock = DockStyle.Fill;

        var card = new CardPanel { CornerRadius = 14, Dock = DockStyle.Fill, Padding = new Padding(14, 10, 14, 10) };
        body = new Panel { Dock = DockStyle.Fill };
        card.Controls.Add(body);
        if (showHeader)
        {
            // 标题行用一个 Panel 承载：左边标题、右边可选操作（日志卡的「详细日志」链接）。
            // 仍然先挂 body(Fill) 再挂标题(Top)，否则标题会被 Fill 盖住。
            var head = new Panel { Dock = DockStyle.Top, Height = 24, Margin = Padding.Empty };
            head.Controls.Add(new Label
            {
                Text = title, AutoSize = true, Dock = DockStyle.Left,
                Font = Theme.Fonts.Subtitle, ForeColor = Theme.TextPrimary,
                Margin = new Padding(0, 0, 0, 6),
            });
            if (headerRight is not null)
            {
                headerRight.Dock = DockStyle.Right;
                head.Controls.Add(headerRight);
            }
            card.Controls.Add(head);
        }
        host.Controls.Add(card);
        return host;
    }

    /// <summary>
    /// 让控件接受 .txt / .m3u8 文件拖放。原「① 添加任务」卡片（含虚线拖放区）已取消，
    /// 拖放入口迁移到队列表格与窗体本身 —— 拖到窗口任何位置都能导入。
    /// </summary>
    void EnableTaskDrop(Control target)
    {
        target.AllowDrop = true;
        target.DragEnter += (_, e) =>
        {
            if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true) e.Effect = DragDropEffects.Copy;
        };
        target.DragDrop += (_, e) =>
        {
            if (e.Data?.GetData(DataFormats.FileDrop) is not string[] files) return;
            ImportFiles(files);
        };
    }

    /// <summary>导入任务文件：.txt 逐行解析，.m3u8 直接作为一条任务。返回新增条数。</summary>
    int ImportFiles(IEnumerable<string> files)
    {
        var added = 0;
        foreach (var f in files)
        {
            var ext = Path.GetExtension(f).ToLowerInvariant();
            try
            {
                if (ext == ".txt")
                {
                    var (n, _) = AddTaskLines(File.ReadAllText(f));
                    added += n;
                }
                else if (ext == ".m3u8")
                {
                    // new Uri(本地路径).AbsoluteUri 得到的是 file:///...，下载引擎只接受
                    // http/https 播放地址，原来这条路径导入的任务必然下载失败。
                    // 改为读取清单里的第一条有效 http(s) 地址复用统一解析器。
                    var text = File.ReadAllText(f);
                    var urlLine = text.Replace("\r\n", "\n").Split('\n')
                                      .Select(x => x.Trim())
                                      .FirstOrDefault(x => !x.StartsWith('#') &&
                                          (x.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                                           x.StartsWith("https://", StringComparison.OrdinalIgnoreCase)));
                    if (urlLine is null)
                        AppendLog($"⚠ 导入 {Path.GetFileName(f)} 失败：文件内没有 http/https 播放地址");
                    else if (AddTask(Path.GetFileNameWithoutExtension(f), urlLine, "待下载", [])) added++;
                }
            }
            catch (Exception e) { AppendLog($"⚠ 导入 {Path.GetFileName(f)} 失败：{e.Message}"); }
        }
        if (added > 0) AppendLog($"📥 已从文件导入 {added} 条任务");
        return added;
    }

    /// <summary>手动输入任务：原左栏「手动输入」按钮取消后改由队列右键菜单打开（多行输入框）。</summary>
    void ShowManualInput()
    {
        using var dlg = new Form
        {
            Text = "手动输入任务", StartPosition = FormStartPosition.CenterParent,
            MinimizeBox = false, ShowInTaskbar = false,
            ClientSize = new Size(640, 400), Font = new Font("Microsoft YaHei UI", 9F),
            BackColor = Theme.Surface,
            FormBorderStyle = FormBorderStyle.Sizable,
        };
        var hint = new Label
        {
            Dock = DockStyle.Top, Height = 46, Padding = new Padding(14, 10, 14, 0),
            ForeColor = Theme.TextSecondary, Font = Theme.Fonts.Body,
            Text = "每行一条：name#url#完整请求（第三段可贴请求头块 / Copy as cURL / JSON，也可留空）\n" +
                   "Cookie 只从这里提供 —— 程序不读取浏览器、也不需要 cookies.txt。",
        };
        var box = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Vertical,
            BorderStyle = BorderStyle.FixedSingle, Font = Theme.Fonts.Mono,
            BackColor = Theme.FieldBgNew, AcceptsReturn = true,
        };
        var boxHost = new Panel { Dock = DockStyle.Fill, Padding = new Padding(14, 4, 14, 4) };
        boxHost.Controls.Add(box);
        var buttonBar = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom, Height = 54, FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(0, 12, 14, 10), WrapContents = false,
        };
        var ok = Theme.Button("添加任务", Theme.Accent, Color.White, autoSize: false);
        ok.Size = new Size(96, 30);
        var cancel = Theme.Button("取消", autoSize: false);
        cancel.Size = new Size(76, 30);
        cancel.Margin = new Padding(8, 0, 0, 0);
        cancel.DialogResult = DialogResult.Cancel;
        ok.Click += (_, _) => { dlg.DialogResult = DialogResult.OK; };
        buttonBar.Controls.Add(ok);
        buttonBar.Controls.Add(cancel);
        dlg.Controls.Add(boxHost);
        dlg.Controls.Add(buttonBar);
        dlg.Controls.Add(hint);
        dlg.CancelButton = cancel;   // 不设 AcceptButton：多行输入里 Enter 必须换行
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        AddTasksFromText(box.Text);
    }

    /// <summary>
    /// 把多行任务文本加入队列（手动输入 / 拖放 .txt 共用）。
    /// 解析规则与粘贴完全一致（<see cref="AddTaskLines"/>），这里只补一条汇总日志。
    /// </summary>
    void AddTasksFromText(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        var (added, skipped) = AddTaskLines(text);
        if (added == 0) return;
        AppendLog($"✅ 已添加 {added} 条任务" + (skipped.Count > 0 ? $"（跳过 {skipped.Count} 行无效数据）" : ""));
    }

    void BrowseTaskFile()
    {
        using var dlg = new OpenFileDialog { Title = "选择任务清单", Filter = "文本文件 (*.txt;*.m3u8)|*.txt;*.m3u8|所有文件 (*.*)|*.*" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try { ImportFiles([dlg.FileName]); }
        catch (Exception e) { MessageBox.Show(this, $"读取文件失败：{e.Message}", "错误"); }
    }

    /// <summary>
    /// 覆盖式设置浮层：遮罩 + 居中圆角面板；compatHost 从构造起永久是浮层的子控件，
    /// 打开/关闭只切 SettingsOverlay.Visible，绝不 reparent（Controls.Add/Remove、Parent= 均不在开关路径）。
    /// <para>
    /// 分组按「作用域」划分，不再把引擎专用项混进通用项：
    ///   1 通用设置（路径 + 全局行为） / 2 下载选项 / 3 性能设置 / 4 RE 引擎设置 / 5 yt-dlp 引擎设置。
    /// 五组绝对定位、统一宽 700：第 2、3 组并排（各 340 宽）省下一屏高度，
    /// 默认 800 高窗口不用滚动就能看全；拉到最小 720 时卡片自动缩高，剩下的交给滚动条。
    /// Cookie 不再有全局配置：唯一来源是任务行，程序自动转成带域名作用域的 cookiejar。
    /// 「使用 yt-dlp 引擎」不在浮层里 —— 它是开跑前的引擎选择，并排放在工具栏「开始下载」左侧。
    /// </para>
    /// </summary>
    void BuildSettingsOverlay()
    {
        // AutoScroll 只要差 1px 就会弹出竖向滚动条，滚动条会挤掉 17px 宽度把第三列文字顶出边框。
        // 宽度固定 760（内容 700 足够），高度跟着遮罩走：默认 800 高的窗口 → 676，
        // 最小 720 高的窗口 → 596；低于内容高度时 scroll 出滚动条，卡片本身不越界。
        settingsCard.Size = new Size(760, 660);
        settingsOverlay.Resize += (_, _) =>
        {
            var h = Math.Min(680, Math.Max(420, settingsOverlay.Height - 24));
            var loc = new Point(
                Math.Max(0, (settingsOverlay.Width - settingsCard.Width) / 2),
                Math.Max(0, (settingsOverlay.Height - h) / 2));
            // 只在真的变了才赋值：改 Height/Location 会触发卡片 Resize →
            // 内部 AutoScroll 面板重算滚动范围 → 整棵子树重排。窗口每动 1px 都走一遍，
            // 拖动时就是持续掉帧。值没变直接跳过（最大化/还原/切页时尤其常见）。
            if (settingsCard.Height == h && settingsCard.Location == loc) return;
            settingsCard.SuspendLayout();
            try
            {
                settingsCard.Height = h;
                settingsCard.Location = loc;
            }
            finally { settingsCard.ResumeLayout(false); }
        };
        settingsOverlay.Controls.Add(settingsCard);

        var header = new Panel { Dock = DockStyle.Top, Height = 48 };
        header.Controls.Add(new Label
        {
            Text = "设置", AutoSize = true, Location = new Point(20, 12),
            Font = Theme.Fonts.Title, ForeColor = Theme.TextPrimary,
        });
        // 关闭：红色高亮（需求 2026-12-13）。原来是和背景同色的浅灰 Ghost，缩在右上角
        // 几乎看不见 —— 设置浮层里最需要一眼找到的就是「怎么退出去」。
        var btnClose = new Button
        {
            Text = "关闭", AutoSize = false, Size = new Size(72, 30),
            FlatStyle = FlatStyle.Flat, BackColor = Theme.Danger, ForeColor = Color.White,
            Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold),
            Location = new Point(760 - 92, 9), Cursor = Cursors.Hand,
        };
        btnClose.FlatAppearance.BorderSize = 0;
        btnClose.FlatAppearance.MouseOverBackColor = ControlPaint.Light(Theme.Danger, 0.12f);
        btnClose.FlatAppearance.MouseDownBackColor = ControlPaint.Dark(Theme.Danger, 0.10f);
        btnClose.Click += (_, _) => CloseSettings();
        header.Controls.Add(btnClose);

        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Surface };
        // 与 bodyHost 同样的 Dock 顺序约束：Fill 面板必须最先挂载，否则它会独占卡片整个客户区，
        // 随后挂载的 Dock=Top 页头只能叠在它上面 —— 结果是 compatHost 的内容整体上移 48px。
        settingsCard.Controls.Add(scroll);
        settingsCard.Controls.Add(header);

        // compatHost 绝对定位其内 GroupBox，保证层级与相对位置稳定；显式尺寸避免隐藏态 Dock 停在 200。
        // 866 = 通用 160 +（下载选项 196 ‖ 性能设置 196）+ RE 116 + yt-dlp 112
        //       + 浏览器 150 + MCP 104 + 5×4 间距 + 尾部 8
        // 组与组统一 4px 间距——以前浏览器组被排到 710，凭空多出一条 114px 白带。
        const int ContentTotal = 866;
        compatHost.Size = new Size(700, ContentTotal);
        compatHost.Location = new Point(10, 8);
        // 再套一层定宽容器：AutoScroll 直接挂 compatHost 时，竖向滚动条一出现客户区就被吃掉 17px，
        // WinForms 会顺带弹出一条横向滚动条（内容其实并不宽）。外层固定 710 宽后，
        // 竖条出现时 710 ≤ 736-17，横条不再误报。
        var contentHost = new Panel
        {
            Location = new Point(0, 0),
            Size = new Size(710, ContentTotal + 8),
            BackColor = Theme.Surface,
        };
        contentHost.Controls.Add(compatHost);
        scroll.Controls.Add(contentHost);

        // ---- 1) 通用设置 Height=160：保存目录 / RE 可执行 + 6 个全局行为开关 ----
        optGroup.Text = "通用设置";
        optGroup.Dock = DockStyle.None;   // 之前是左栏 TLP 里的 Dock=Fill，现在改为绝对定位
        optGroup.Location = new Point(0, 0);
        optGroup.Size = new Size(700, 160);
        optGroup.Padding = new Padding(12, 6, 12, 6); // GroupBox 的 DisplayRectangle 已扣除标题高度
        var generalLayout = Table(3, 3, 34);
        Cols(generalLayout, (SizeType.Absolute, 110), (SizeType.Percent, 100), (SizeType.Absolute, 84));
        AddPathRow(generalLayout, 0, "保存目录：", txtWorkDir, BrowseDir);
        AddPathRow(generalLayout, 1, "RE 可执行：", txtExe, BrowseExe);
        // 6 个开关在 700 宽里要折成两行，行高留 60 才不会被分组底边裁掉
        generalLayout.RowStyles[2] = new RowStyle(SizeType.Absolute, 60);
        var generalFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = true,
            Margin = Padding.Empty,
        };
        AddChk(generalFlow, "cleanStaleParts", "完成后/跳过时清理 .part", true);
        AddChk(generalFlow, "noMerge", "下载后不合并", false);
        AddChk(generalFlow, "alwaysOnTop", "置顶本窗口", false);
        // 托盘行为（默认只在最小化时收进托盘，关闭仍是退出，避免"点 X 程序还在跑"的意外）
        AddChk(generalFlow, "minimizeToTray", "最小化到托盘", true);
        AddChk(generalFlow, "closeToTray", "关闭时最小化到托盘", false);
        AddChk(generalFlow, "browserBridge", "接收浏览器插件推送", true);
        // 自动关机排在最后：它是「一次下载的终点」，和前面几条"下载过程中怎么处理"的开关不同类。
        // 默认关闭 —— 这是会直接关掉用户机器的动作，必须由用户显式勾选。
        AddChk(generalFlow, "autoShutdown", "下载完成后自动关机", false);
        tips.SetToolTip(chk["autoShutdown"],
            "所有任务（含失败自动重试的轮次）结束后，弹窗询问是否关机，30 秒倒计时。\n" +
            "手动点「停止下载」不会触发；失败任务不影响触发（弹窗里会显示失败数）。");
        generalLayout.Controls.Add(generalFlow, 0, 2);
        generalLayout.SetColumnSpan(generalFlow, 3);
        optGroup.Controls.Add(generalLayout);
        compatHost.Controls.Add(optGroup);
        // 勾选变化立即生效：用户勾上就希望插件马上能连，不必重启程序
        // （加载设置期间不算"用户勾选"，构造函数末尾的 SyncBridge 会统一套一次）
        chk["browserBridge"].CheckedChanged += (_, _) => { if (!loading) SyncBridge(); };

        // ---- 2) 下载选项（340×196，与性能设置并排）：原左栏 5 个开关去掉 yt-dlp 引擎后的 4 个 ----
        // 用普通 CheckBox 而不是左栏那种 ToggleSwitch 列表：设置浮层里其余四组都是 CheckBox，
        // 混用两种开关样式反而显得没整理过。key 不变，settings.json 的 Toggles 存档完全兼容。
        optsGroup.Text = "下载选项";
        optsGroup.Dock = DockStyle.None;
        optsGroup.Location = new Point(0, 164);
        optsGroup.Size = new Size(340, 196);
        optsGroup.Padding = new Padding(12, 6, 12, 6);
        var optLayout = new TableLayoutPanel
        {
            ColumnCount = 1, RowCount = 2, Dock = DockStyle.Fill,
            Margin = Padding.Empty, Padding = Padding.Empty,
        };
        optLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 132));
        optLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var optFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, Margin = Padding.Empty,
        };
        AddChk(optFlow, "skipExisting", "跳过已下载成品", true);
        AddChk(optFlow, "concurrentDownload", "并发下载音视频", true);
        AddChk(optFlow, "onlyParseM3u8", "仅解析不下载", false);
        // 批次结束后自动把「失败」任务重置并按轮数重跑；轮数在右侧「性能设置」最后一格（0 = 关闭）
        AddChk(optFlow, "autoRetryFailed", "失败自动重试", true);
        tips.SetToolTip(chk["autoRetryFailed"],
            "整批任务跑完后，失败的任务会自动重跑。\n轮数在右侧「性能设置 → 自动重试轮数」调整（0 = 关闭）。");
        optLayout.Controls.Add(optFlow, 0, 0);
        optLayout.Controls.Add(new Label
        {
            Text = "「仅解析不下载」只探测地址，不写文件；\n「失败自动重试」的轮数见右侧最后一格。",
            Dock = DockStyle.Fill, Font = Theme.Fonts.Caption,
            ForeColor = Theme.TextMuted, Margin = Padding.Empty,
        }, 0, 1);
        optsGroup.Controls.Add(optLayout);
        compatHost.Controls.Add(optsGroup);

        // ---- 3) 性能设置（340×196）：单列 6 行（标签 + 数字框）----
        // 标签列定宽 + AutoSize=false：原来标签是 AutoSize，最后一格「自动重试轮数：」比列宽大出几像素，
        // 表格为了容纳它把这一行整体往下挤，结果 6 个输入框有一段错位、标签跑到输入框下方。
        perfGroup.Text = "性能设置";
        perfGroup.Dock = DockStyle.None;
        perfGroup.Location = new Point(352, 164);
        perfGroup.Size = new Size(348, 196);
        perfGroup.Padding = new Padding(12, 6, 12, 6);
        const int perfRowH = 27;
        var perfLayout = new TableLayoutPanel
        {
            ColumnCount = 2, RowCount = 6, Dock = DockStyle.Fill,
            Margin = Padding.Empty, Padding = Padding.Empty,
        };
        perfLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 88));
        perfLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        for (var i = 0; i < 6; i++) perfLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, perfRowH));
        void AddPerfRow(int row, string label, NumericUpDown nud)
        {
            var lbl = MakeLabel(label);
            // 标签撑满自己的单元格并左对齐：文字宽度不再影响列宽，6 行的输入框左边缘严格成一条竖线
            lbl.AutoSize = false;
            lbl.Dock = DockStyle.Fill;
            lbl.TextAlign = ContentAlignment.MiddleLeft;
            lbl.Margin = new Padding(2, 0, 6, 0);
            perfLayout.Controls.Add(lbl, 0, row);
            // Anchor 只留 Left|Right：宽度跟随单元格，垂直方向由 TLP 居中。
            // 用 Dock=Fill 不行 —— UpDownBase 会把自己的高度强行改回 PreferredHeight(22)，
            // 高度一变它就贴到行顶部，与居中后的标签差 4px（截图上看着就是"标签偏上、框偏下"）。
            nud.Dock = DockStyle.None;
            nud.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            nud.Margin = new Padding(0);
            perfLayout.Controls.Add(nud, 1, row);
        }
        AddPerfRow(0, "同时下载数：", nudConc);
        AddPerfRow(1, "下载线程数：", nudThreads);
        AddPerfRow(2, "重试次数：", nudRetry);
        AddPerfRow(3, "HTTP超时(s)：", nudTimeout);
        AddPerfRow(4, "限速(kb/s)：", nudSpeed);
        AddPerfRow(5, "自动重试轮数：", nudAutoRetry);
        perfGroup.Controls.Add(perfLayout);
        compatHost.Controls.Add(perfGroup);

        // ---- 4) RE 引擎设置 Height=120：混流文件 + 7 个只在 RE 路径生效的开关 ----
        var reGroup = new GroupBox
        {
            Text = "RE 引擎设置（关闭 yt-dlp 引擎时生效）",
            Location = new Point(0, 364), Size = new Size(700, 116),
            Padding = new Padding(12, 6, 12, 6), Font = Theme.Fonts.Body,
        };
        var reLayout = Table(3, 2, 34);
        Cols(reLayout, (SizeType.Absolute, 110), (SizeType.Percent, 100), (SizeType.Absolute, 84));
        AddPathRow(reLayout, 0, "混流文件：", txtMux, BrowseMux);
        // 组高收到 116（标题 19 + 内边距 12 + 34 + 50），第二行放 50 才不被底边裁掉
        reLayout.RowStyles[1] = new RowStyle(SizeType.Absolute, 50);
        var reFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = true,
            Margin = Padding.Empty,
        };
        AddChk(reFlow, "delAfterMerge", "合并后删除分片", true);
        AddChk(reFlow, "noDateInName", "合并时不写入日期", true);
        AddChk(reFlow, "muxWhileDownload", "边下边看", false);
        AddChk(reFlow, "binaryMerge", "二进制合并", false);
        AddChk(reFlow, "noLog", "关闭日志输出", false);
        AddChk(reFlow, "checkSegmentsCount", "检测分片数量", true);
        AddChk(reFlow, "appendUrlParams", "URL 参数附加到分片/KEY", false);
        reLayout.Controls.Add(reFlow, 0, 1);
        reLayout.SetColumnSpan(reFlow, 3);
        reGroup.Controls.Add(reLayout);
        compatHost.Controls.Add(reGroup);

        // ---- 5) yt-dlp 引擎设置 Height=116：指纹策略 + 3 个 yt-dlp 专属开关 ----
        var ytGroup = new GroupBox
        {
            Text = "yt-dlp 引擎设置",
            Location = new Point(0, 484), Size = new Size(700, 112),
            Padding = new Padding(12, 6, 12, 6), Font = Theme.Fonts.Body,
        };
        var ytLayout = Table(3, 2, 34);
        Cols(ytLayout, (SizeType.Absolute, 110), (SizeType.Percent, 100), (SizeType.Absolute, 84));
        ytLayout.Controls.Add(MakeLabel("指纹策略："), 0, 0);
        ytLayout.Controls.Add(cmbFingerprint, 1, 0);
        var fpTip = MakeLabel("伪装指纹");
        // 第三列只有 84px，「伪装 TLS 指纹」会被裁成「伪装 TLS 指」；缩成 4 个字，全称放 ToolTip
        tips.SetToolTip(fpTip, "固定 Chrome 的 TLS / HTTP2 指纹，绕过按指纹识别的风控");
        fpTip.ForeColor = Theme.TextMuted;
        ytLayout.Controls.Add(fpTip, 2, 0);
        ytLayout.RowStyles[1] = new RowStyle(SizeType.Absolute, 46);
        var ytFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = true,
            Margin = Padding.Empty,
        };
        // yt-dlp 缓存默认保留（改到程序私有目录）；只有勾选才每次运行前清空自己的缓存
        AddChk(ytFlow, "ytdlpClearCache", "每次清空 yt-dlp 缓存", false);
        AddChk(ytFlow, "ytdlpChunked", "直链分块下载（10M）", true);
        AddChk(ytFlow, "ytdlpConcurrentFragments", "分片并发（= 线程数）", true);
        ytLayout.Controls.Add(ytFlow, 0, 1);
        ytLayout.SetColumnSpan(ytFlow, 3);
        ytGroup.Controls.Add(ytLayout);
        compatHost.Controls.Add(ytGroup);

        // ---- 6) 内置浏览器：站点脚本 + 去广告 ----
        // 这两项都属于「浏览器页」的行为，跟 MCP 那种调试设施不同，所以单独一组。
        // 脚本库复用 browser-extension/config/*.js —— 与浏览器插件同一批文件，
        // 用户往那个目录丢一份新脚本（并在 index.json 登记），这里立刻就能用。
        var webGroup = new GroupBox
        {
            Text = "内置浏览器（站点爬取脚本 / 去广告）",
            // 600 = yt-dlp 组底部 596 + 4px 间距。这里原本写的是 710 —— 上一轮删掉中间那个组后
            // 没把坐标收回来，于是「内置浏览器」上面留了一条 114px 的白带，看着像整块内容丢了。
            Location = new Point(0, 600), Size = new Size(700, 150),
            Padding = new Padding(12, 6, 12, 6), Font = Theme.Fonts.Body,
        };
        var webLayout = new TableLayoutPanel
        {
            ColumnCount = 2, RowCount = 4, Dock = DockStyle.Fill,
            Margin = Padding.Empty, Padding = Padding.Empty,
        };
        webLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        webLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        webLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));   // 去广告开关
        webLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));   // 主页地址
        webLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));   // 脚本库路径
        webLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));   // 重扫按钮 + 提示

        // 需求变更（本轮）：取消「自动运行站点爬取脚本」。打开页面只做匹配（胶囊显示站名），
        // 真正开爬必须由用户点脚本胶囊或「一键分析」—— 以前一打开首页就在后台对整站跑
        // 并发抓取，用户并没要那些资源，站点还会当成异常流量。
        var adBlock = new CheckBox
        {
            // Name 是给外部调试入口（MCP set_adblock）用的：它要按名字找到这个开关，
            // 走一次真实勾选才能让退出时的 SaveSettings 落盘，否则只改了内存态。
            Name = "webAdBlock",
            Text = "网页去广告（脚本）", AutoSize = true, Checked = true,
            ForeColor = Theme.TextPrimary, Font = Theme.Fonts.Body,
            Anchor = AnchorStyles.Left, Margin = new Padding(4, 4, 0, 0),
        };
        chk["webAdBlock"] = adBlock;
        tips.SetToolTip(adBlock,
            "在 document-start 注入 userscripts/短剧站去广告.user.js：只隐藏广告位与下载诱导浮层，\n" +
            "不拦截网络请求、不删除播放器 / 选集节点，因此不会影响抓链。\n" +
            "关掉后新页面立即恢复原样（已注入的规则会一并撤销）。");
        webLayout.Controls.Add(adBlock, 0, 0);

        // 日志栏默认收起：只影响启动时的初态（以及改设置的那一刻），用户随时可点日志条
        // 右上角的「收起 / 展开」。放在去广告同一行的右半列 —— 不新增行，分组高度不变，
        // 也就不会把下面 7 个分组的坐标整体推下去（有一条回归测试专门盯着这组间距）。
        var logCollapse = new CheckBox
        {
            Text = "日志栏默认收起", AutoSize = true, Checked = false,
            ForeColor = Theme.TextPrimary, Font = Theme.Fonts.Body,
            Anchor = AnchorStyles.Left, Margin = new Padding(4, 4, 0, 0),
        };
        chk["webLogCollapsed"] = logCollapse;
        tips.SetToolTip(logCollapse,
            "勾选后：程序启动时内置浏览器底部的「分析日志」只有一行工具栏，\n" +
            "给网页区和结果列表让出高度。日志照常记录，点「展开」立刻能看到。");
        webLayout.Controls.Add(logCollapse, 1, 0);

        // 主页地址：程序打开时自动打开它，左上角房子按钮也跳这里。放在本组而不是「通用设置」——
        // 它只影响内置浏览器，跟下载行为无关。
        var homeRow = new Panel { Dock = DockStyle.Fill, Margin = new Padding(4, 4, 4, 0) };
        var homeLabel = new Label
        {
            Text = "主页：", Dock = DockStyle.Left, Width = 44, TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = Theme.TextMuted, Font = Theme.Fonts.Body,
        };
        txtHome.Dock = DockStyle.Fill;
        txtHome.Font = Theme.Fonts.Body;
        // 默认就是 Google（见 MainForm.DefaultHomeUrl）：留空 = 回落到默认值，
        // 不再是「留空则不启用」，所以提示语要跟着改，否则用户以为清空就能禁用。
        txtHome.PlaceholderText = "留空 = 默认 Google 主页（https://www.google.com.hk/）";
        txtHome.ContextMenuStrip = TextMenu(txtHome);
        homeRow.Controls.Add(txtHome);    // Fill 先挂
        homeRow.Controls.Add(homeLabel);  // Left 后挂 → 先占左侧，剩下的归输入框
        tips.SetToolTip(txtHome, "程序打开时自动打开这个网站；浏览器页左上角「主页」按钮也跳这里");
        webLayout.Controls.Add(homeRow, 0, 1);
        webLayout.SetColumnSpan(homeRow, 2);

        var scriptDir = new Label
        {
            Dock = DockStyle.Fill, AutoSize = false, AutoEllipsis = true,
            ForeColor = Theme.TextMuted, Font = Theme.Fonts.Caption,
            TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(6, 0, 0, 0),
            Cursor = Cursors.Hand,
        };
        void RefreshScriptDir()
        {
            var dir = SiteScriptLibrary.ScriptDir;
            var n = SiteScriptLibrary.All.Count;
            scriptDir.Text = dir.Length == 0
                ? "脚本库：未找到（把 browser-extension\\config 放到程序目录下即可）"
                : $"脚本库：{dir} · {n} 份";
            tips.SetToolTip(scriptDir, dir.Length == 0
                ? "查找顺序：环境变量 M3U8DL_SCRIPTS → 程序目录\\browser-extension\\config → 程序目录\\config"
                : "点一下打开这个目录");
        }
        RefreshScriptDir();
        scriptDir.Click += (_, _) =>
        {
            var dir = SiteScriptLibrary.ScriptDir;
            if (dir.Length == 0) { AppendLog("⚠ 没找到站点脚本目录：把 browser-extension\\config 放进程序目录"); return; }
            try { OpenUrl(dir); } catch (Exception ex) { AppendLog("打开目录失败：" + ex.Message); }
        };
        webLayout.Controls.Add(scriptDir, 0, 2);
        webLayout.SetColumnSpan(scriptDir, 2);

        var btnReload = Theme.Button("重新扫描脚本库", autoSize: false);
        btnReload.Size = new Size(128, 28);
        btnReload.Anchor = AnchorStyles.Left;
        btnReload.Margin = new Padding(6, 0, 0, 0);
        btnReload.Click += (_, _) =>
        {
            SiteScriptLibrary.Reload();
            RefreshScriptDir();
            var n = SiteScriptLibrary.All.Count;
            AppendLog(n > 0
                ? $"✅ 站点脚本库已重扫：{n} 份（目录 {SiteScriptLibrary.ScriptDir}）"
                : "⚠ 脚本库为空：确认 browser-extension\\config 下有 .js 且 index.json 里登记了文件名");
            if (browserPage is not null) browserPage.Session.TryRematchSiteScript();
        };
        webLayout.Controls.Add(btnReload, 0, 3);

        var scriptHint = new Label
        {
            Text = "脚本按域名自动匹配；调试可用 MCP 的 site_scripts / run_site_script",
            Dock = DockStyle.Fill, AutoSize = false, AutoEllipsis = true,
            ForeColor = Theme.TextMuted, Font = Theme.Fonts.Caption,
            TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(8, 0, 0, 0),
        };
        webLayout.Controls.Add(scriptHint, 1, 3);
        webGroup.Controls.Add(webLayout);
        compatHost.Controls.Add(webGroup);

        // ---- 7) MCP 调试服务 ----
        // 内置浏览器的分析状态 / 嗅探结果可以直接被本机 AI 工具读取，排查「抓不到流」时
        // 不用再导日志、截图来回传。只监听 127.0.0.1，端口与开关都落盘。
        var mcpGroup = new GroupBox
        {
            Text = "MCP 调试服务（仅本机 127.0.0.1，供 AI 工具直读分析状态）",
            Location = new Point(0, 754), Size = new Size(700, 104),
            Padding = new Padding(12, 6, 12, 6), Font = Theme.Fonts.Body,
        };
        var mcpLayout = new TableLayoutPanel
        {
            ColumnCount = 3, RowCount = 2, Dock = DockStyle.Fill,
            Margin = Padding.Empty, Padding = Padding.Empty,
        };
        Cols(mcpLayout, (SizeType.Absolute, 250), (SizeType.Absolute, 230), (SizeType.Percent, 100));
        mcpLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        mcpLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var mcpOn = new CheckBox
        {
            Text = "启用 MCP 调试服务", AutoSize = true, Checked = true,
            ForeColor = Theme.TextPrimary, Font = Theme.Fonts.Body,
            Anchor = AnchorStyles.Left, Margin = new Padding(4, 7, 0, 0),
        };
        chk["mcpEnabled"] = mcpOn;
        tips.SetToolTip(mcpOn,
            "开启后本机 AI 工具可连 http://127.0.0.1:端口/mcp，\n" +
            "读取当前分析进度、已抓到的流、分析日志、页面结构与请求足迹。\n" +
            "只监听本机回环地址，不对局域网开放。");
        mcpLayout.Controls.Add(mcpOn, 0, 0);

        var portFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty,
            FlowDirection = FlowDirection.LeftToRight,
        };
        var portLabel = new Label
        {
            Text = "端口", AutoSize = true, ForeColor = Theme.TextPrimary,
            Font = Theme.Fonts.Body, Margin = new Padding(0, 8, 6, 0),
        };
        nudMcpPort.Margin = new Padding(0, 1, 8, 0);
        portFlow.Controls.Add(portLabel);
        portFlow.Controls.Add(nudMcpPort);
        mcpLayout.Controls.Add(portFlow, 1, 0);

        btnMcpCopy.AutoSize = false;
        btnMcpCopy.Size = new Size(96, 28);
        btnMcpCopy.Anchor = AnchorStyles.Left;
        btnMcpCopy.Margin = new Padding(0, 2, 0, 0);
        mcpLayout.Controls.Add(btnMcpCopy, 2, 0);

        lblMcpState.Dock = DockStyle.Fill;
        lblMcpState.TextAlign = ContentAlignment.MiddleLeft;
        lblMcpState.Margin = new Padding(4, 0, 0, 0);
        mcpLayout.Controls.Add(lblMcpState, 0, 1);
        mcpLayout.SetColumnSpan(lblMcpState, 3);
        mcpGroup.Controls.Add(mcpLayout);
        compatHost.Controls.Add(mcpGroup);
        // 端口 / 开关改动走合并队列：起停 HttpListener 是几十毫秒的同步活，
        // 用户连点开关或长按端口箭头时不能每一下都跑一遍（见 QueueMcpApply 的说明）。
        chk["mcpEnabled"].CheckedChanged += (_, _) => QueueMcpApply();
        nudMcpPort.ValueChanged += (_, _) => QueueMcpApply();
        btnMcpCopy.Click += (_, _) => CopyMcpEndpoint();

        // 去广告：改完即时生效，但同样合并（注入 37KB 脚本 + Chromium 重排，连点会连发）
        chk["webAdBlock"].CheckedChanged += (_, _) => QueueAdBlockApply();

        // 日志栏默认收起：改完立刻套到当前面板（面板还没创建就等创建时按设置定初态）。
        // SetCollapsed 与当前状态相同时是空操作，不会把用户手动拉开的日志条又收回去。
        // 但"立刻套用"会让 WebView2 重新分配绘制表面 —— 而此刻它正被设置浮层整个盖住，
        // 用户根本看不到这次变化。所以拖动设置页期间只记状态，关闭浮层时统一套用一次
        // （见 CloseSettings），避免在遮罩后面白做一次几十毫秒的重排。
        chk["webLogCollapsed"].CheckedChanged += (_, _) =>
        {
            if (loading) return;
            if (!settingsOverlay.Visible) browserPage?.SetLogCollapsed(C("webLogCollapsed"));
        };

        InitSettingsApply();
    }

    void AddPathRow(TableLayoutPanel layout, int row, string label, TextBox box, Action browse)
    {
        layout.Controls.Add(MakeLabel(label), 0, row);
        layout.Controls.Add(box, 1, row);
        var btn = Theme.Button("浏览…", autoSize: false);
        btn.Dock = DockStyle.Fill;
        btn.Click += (_, _) => browse();
        layout.Controls.Add(btn, 2, row);
    }

    void OpenSettings()
    {
        // 先把浮层显示出来，再做别的：用户点「设置」到看见界面之间的等待要尽量短。
        settingsOverlay.Visible = true;
        settingsOverlay.BringToFront();

        // 重扫一次 PATH（用户很可能刚装好 yt-dlp / FFmpeg 就进来核对状态点）。
        // 这一步会读两级注册表 + 枚举 PATH 目录，冷启动时可达几十毫秒 —— 放到后台做，
        // 界面先显示，状态点等结果回来再变色（差几十毫秒用户察觉不到，但"点设置要等一下"很明显）。
        if (depsProbing) return;
        depsProbing = true;
        _ = Task.Run(() =>
        {
            bool yt = false, ff = false;
            try
            {
                yt = BundledTools.FindYtDlp() is not null;
                ff = BundledTools.FindFfmpeg() is not null;
            }
            catch { }
            Ui(() =>
            {
                depsProbing = false;
                // 期间用户可能又改过 RE 路径：这里只更新 PATH 级的两项，RE 点由 UpdateReDot 实时跟
                ytDlpOnPath = yt;
                ffmpegOnPath = ff;
                depsProbed = true;
                dotYtDlp.ForeColor = ytDlpOnPath ? Theme.DotOn : Theme.DotOff;
                dotFfmpeg.ForeColor = ffmpegOnPath ? Theme.DotOn : Theme.DotOff;
                UpdateReDot();
            });
        });
    }

    void CloseSettings()
    {
        settingsOverlay.Visible = false;
        // 关浮层时才把「日志栏默认收起」套到浏览器页：设置页盖着的时候做这件事，
        // 用户看不见结果却要付一次 WebView2 重分配绘制表面的代价（真机上是几十毫秒的一顿）。
        if (browserPage is not null) browserPage.SetLogCollapsed(C("webLogCollapsed"));
        // 立即落盘：用户关掉设置后很可能马上退出程序，不能等下次
        SaveSettings();
    }

    /// <summary>刷新表格空态与队列计数徽标。</summary>
    void RefreshEmptyState()
    {
        emptyGridState.Visible = grid.Rows.Count == 0;
        // 以表格行数为准：它就是队列的镜像，且只在 UI 线程读，不需要抢 queueLock
        badgeRight.Text = grid.Rows.Count + " 条";
    }

    /// <summary>
    /// 刷新底部依赖状态点。
    /// PATH 级探测（yt-dlp / ffmpeg）要读环境变量 + 两级注册表，只做一次并缓存，
    /// 否则 txtExe 每次按键都会连带重扫一遍；RE 路径只做 File.Exists，实时跟随输入。
    /// </summary>
    void RefreshDependencyDots()
    {
        if (!depsProbed)
        {
            // 走 BundledTools（PATH + 程序目录 + tools\）：发布包把引擎放在 tools\ 里，
            // 只用 OnPath 会让「随包工具」在状态栏上一直是灰点。
            ytDlpOnPath = BundledTools.FindYtDlp() is not null;
            ffmpegOnPath = BundledTools.FindFfmpeg() is not null;
            depsProbed = true;
        }
        dotYtDlp.ForeColor = ytDlpOnPath ? Theme.DotOn : Theme.DotOff;
        UpdateReDot();
        dotFfmpeg.ForeColor = ffmpegOnPath ? Theme.DotOn : Theme.DotOff;
    }

    /// <summary>
    /// 只刷「N_m3u8DL-RE」那一个圆点。从 RefreshDependencyDots 里拆出来，
    /// 是因为它要查盘、而另两个点有 depsProbed 缓存 —— 混在一起会让每次按键都重查。
    /// </summary>
    void UpdateReDot()
    {
        if (IsDisposed) return;
        dotRe.ForeColor = File.Exists(txtExe.Text.Trim()) ? Theme.DotOn : Theme.DotOff;
    }

    /// <summary>
    /// 状态栏依赖标签：色点 + 名称。<paramref name="onClick"/> 非空时名称变成文字链接
    /// （下划线 + 手形光标），用于「N_m3u8DL-RE → 发布页」这类外链。
    /// </summary>
    Control DependencyChip(string text, Label dot, Action? onClick = null)
    {
        var chip = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Padding = new Padding(0, 0, 12, 0) };
        dot.Text = "●";
        // 圆点字号必须跟旁边 8pt 的 Caption 文字接近：11pt 的「●」比文字高一截，
        // 视觉上像个突出的色块；Margin.Top=2 让两者中心线重合（实测 ΔcenterY=0）。
        dot.Font = new Font("Microsoft YaHei UI", 9F);
        dot.AutoSize = true;
        dot.Margin = new Padding(3, 2, 0, 0);
        chip.Controls.Add(dot);
        var lbl = new Label
        {
            Text = text, AutoSize = true,
            // 下划线字体只能新建实例（Theme.Fonts.Caption 是共享缓存，不能改它的样式）
            Font = onClick is null ? Theme.Fonts.Caption : new Font(Theme.Fonts.Caption, FontStyle.Underline),
            ForeColor = Theme.TextSecondary, Margin = new Padding(4, 2, 0, 0),
        };
        if (onClick is not null)
        {
            // 链接的点击热区要比 8pt 文字大一圈：圆点、标签、容器都挂同一个动作
            lbl.Cursor = Cursors.Hand;
            lbl.Click += (_, _) => onClick();
            dot.Cursor = Cursors.Hand;
            dot.Click += (_, _) => onClick();
            chip.Cursor = Cursors.Hand;
            // ToolTip 必须挂在长寿对象上：局部变量会被 GC 回收，提示随之中止显示
            tips.SetToolTip(lbl, $"打开 {text} 发布页（GitHub）");
        }
        chip.Controls.Add(lbl);
        return chip;
    }

    static Label MakeDot() => new() { Text = "●", AutoSize = true, ForeColor = Theme.DotOff };

    static Panel MakeEmptyState(string title, string subtitle)
    {
        var p = new RedrawPanel { Dock = DockStyle.Fill, BackColor = Theme.Surface, Visible = false };
        p.Paint += (_, e) => DrawDashedBorderStatic(e.Graphics!, p.ClientRectangle,
            ColorTranslator.FromHtml("#DCE2EF"), 1);
        var box = new Panel { Dock = DockStyle.Fill, Padding = new Padding(16) };
        var lbl = new Label
        {
            Text = title + "\n" + subtitle, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
            Font = Theme.Fonts.Body, ForeColor = Theme.TextMuted,
        };
        box.Controls.Add(lbl);
        p.Controls.Add(box);
        return p;
    }

    static void DrawDashedBorderStatic(Graphics g, Rectangle r, Color color, float width)
    {
        using var pen = new Pen(color, width) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash };
        g.DrawRectangle(pen, r.X + 2, r.Y + 2, r.Width - 4, r.Height - 4);
    }

    static Button MakeGhostButton(string text, Action onClick)
    {
        var b = new Button
        {
            Text = text, AutoSize = true, FlatStyle = FlatStyle.Flat,
            BackColor = Color.Transparent, ForeColor = Theme.TextSecondary,
            Font = Theme.Fonts.Body, Cursor = Cursors.Hand, Margin = new Padding(0, 0, 6, 0),
        };
        b.FlatAppearance.BorderSize = 1;
        b.FlatAppearance.BorderColor = Theme.Divider;
        b.FlatAppearance.MouseOverBackColor = Theme.AccentSoft;
        b.Click += (_, _) => onClick();
        return b;
    }

    /// <summary>固定行高、固定列宽的表格布局（保留供兼容）。</summary>
    static TableLayoutPanel Table(int cols, int rows, int rowHeight = 28)
    {
        var t = new TableLayoutPanel { ColumnCount = cols, RowCount = rows, Dock = DockStyle.Fill };
        for (var i = 0; i < rows; i++) t.RowStyles.Add(new RowStyle(SizeType.Absolute, rowHeight));
        return t;
    }

    static void Cols(TableLayoutPanel t, params (SizeType Type, float Value)[] specs)
    {
        foreach (var (type, value) in specs) t.ColumnStyles.Add(new ColumnStyle(type, value));
    }

    void SetupGrid()
    {
        grid.Dock = DockStyle.Fill;
        grid.AllowUserToAddRows = false;
        grid.AllowUserToDeleteRows = false;
        grid.AllowUserToResizeRows = false;
        grid.RowHeadersVisible = false;
        grid.MultiSelect = true;
        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        // 不要用 EditOnEnter：那样任何单元格一获得焦点就立刻进入编辑态，
        // 表格里会常驻一个带边框的输入框（截图里第一眼像渲染错位）。
        // EditOnKeystrokeOrF2 仍保留「双击改名 / 选中后直接打字改名 / F2 改名」三种入口。
        grid.EditMode = DataGridViewEditMode.EditOnKeystrokeOrF2;
        grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None;
        grid.RowTemplate.Height = 30;
        grid.BackgroundColor = Color.White;
        grid.BorderStyle = BorderStyle.None;
        grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        grid.GridColor = Theme.Divider;
        grid.EnableHeadersVisualStyles = false;
        grid.ColumnHeadersHeight = 30;
        grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Theme.Chrome,
            ForeColor = Theme.TextSecondary,
            Font = Theme.Fonts.Caption,
            SelectionBackColor = Theme.Chrome,
            SelectionForeColor = Theme.TextSecondary,
            Alignment = DataGridViewContentAlignment.MiddleLeft,
        };
        grid.DefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Color.White,
            ForeColor = Theme.TextPrimary,
            SelectionBackColor = Theme.AccentSoft,
            SelectionForeColor = Theme.TextPrimary,
            Font = Theme.Fonts.Body,
        };
        grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;
        grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "任务名称（可编辑）",
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
            FillWeight = 100,
            MinimumWidth = 220,
            SortMode = DataGridViewColumnSortMode.NotSortable,
        });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "状态", AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "进度", AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells, MinimumWidth = 64, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "速度", AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells, MinimumWidth = 76, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "文件大小", AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable });
        grid.CellValueChanged += OnCellValueChanged;
        // 双击：名称列进入改名，其它列定位文件（与下载软件一致）
        grid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex < 0) return;
            if (e.ColumnIndex == 0) { grid.CurrentCell = grid.Rows[e.RowIndex].Cells[0]; grid.BeginEdit(true); }
            else LocateTaskFile(e.RowIndex);
        };
        // 右键：先把光标所在行选中，再弹菜单 —— 否则菜单动作会落到上一次选中的别的行上
        // （WinForms 默认不因右键改变选区，这是「右键菜单删错任务」的根因）。
        grid.CellMouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Right || e.RowIndex < 0) return;
            var row = grid.Rows[e.RowIndex];
            if (!row.Selected)
            {
                grid.ClearSelection();
                row.Selected = true;
            }
            if (e.ColumnIndex >= 0) grid.CurrentCell = row.Cells[e.ColumnIndex];
        };
        grid.KeyDown += (_, e) =>
        {
            if (e.Control)
            {
                if (e.KeyCode == Keys.V) { e.Handled = true; e.SuppressKeyPress = true; PasteTasks(); }
                else if (e.KeyCode == Keys.C) { e.Handled = true; e.SuppressKeyPress = true; CopySelection(); }
                else if (e.KeyCode == Keys.A) { e.Handled = true; e.SuppressKeyPress = true; grid.SelectAll(); }
                return;
            }
            if (e.KeyCode == Keys.Delete) { e.Handled = true; e.SuppressKeyPress = true; DeleteSelected(); }
            else if (e.KeyCode == Keys.F2 && grid.CurrentRow is not null) { grid.BeginEdit(true); }
        };
        // 空态上点一下 = 粘贴（粘贴是最高频入口，取消「添加任务」卡片后要有顺手的位置）。
        // 用静默版：剪贴板里没有任务文本时什么都不做，避免手滑点一下就弹「剪贴板为空」。
        emptyGridState.Click += (_, _) => PasteFromEmptyState();
        foreach (Control c in emptyGridState.Controls) c.Click += (_, _) => PasteFromEmptyState();
        // 文件拖放：卡片取消后，直接拖到队列上导入
        EnableTaskDrop(grid);
    }

    /// <summary>低频开关用普通 CheckBox，仍以原 key 存入 chk。</summary>
    void AddChk(FlowLayoutPanel host, string key, string text, bool check = false)
    {
        var c = new CheckBox { Text = text, AutoSize = true, Margin = new Padding(4, 2, 12, 2), ForeColor = Theme.TextPrimary, Font = Theme.Fonts.Body };
        c.Checked = check;
        if (key == "alwaysOnTop") c.CheckedChanged += (_, _) => TopMost = c.Checked;
        chk[key] = c;
        host.Controls.Add(c);
    }

    // ============================================================
    // 右键菜单
    // ============================================================
    ContextMenuStrip TextMenu(TextBoxBase box, bool canClear = false)
    {
        var m = new ContextMenuStrip();
        m.Items.Add("撤销", null, (_, _) => box.Undo());
        m.Items.Add("重做", null, (_, _) => { if (box is RichTextBox rt) rt.Redo(); });
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("剪切", null, (_, _) => box.Cut());
        m.Items.Add("复制", null, (_, _) => box.Copy());
        m.Items.Add("粘贴", null, (_, _) => box.Paste());
        if (canClear) m.Items.Add("清空", null, (_, _) => box.Clear());
        m.Items.Add("删除", null, (_, _) => { if (box is TextBox tb) tb.Text = ""; });
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("全选", null, (_, _) => box.SelectAll());
        return m;
    }

    /// <summary>
    /// 队列右键菜单：对齐常见下载软件（IDM / 迅雷 / FDM）的鼠标操作习惯 ——
    /// 打开文件 / 打开所在文件夹 / 复制链接 / 重命名 / 重试 / 排序 / 删除 / 粘贴 / 导入 / 手动输入。
    /// 菜单在 Opening 时按当前选中状态与下载状态动态启用，避免点了没反应。
    /// </summary>
    ContextMenuStrip GridMenu()
    {
        var m = new ContextMenuStrip();
        var miOpen = m.Items.Add("打开文件", null, (_, _) => OpenTaskFile());
        var miFolder = m.Items.Add("打开所在文件夹", null, (_, _) => LocateTaskFile());
        m.Items.Add(new ToolStripSeparator());
        var miRename = m.Items.Add("重命名…", null, (_, _) => RenameSelected());
        var miCopyRow = m.Items.Add("复制任务（下载数据格式）", null, (_, _) => CopySelection());
        var miCopyUrl = m.Items.Add("复制链接", null, (_, _) => CopySelectedUrls());
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("粘贴任务", null, (_, _) => PasteTasks());
        m.Items.Add("导入任务文件…", null, (_, _) => BrowseTaskFile());
        m.Items.Add("手动输入任务…", null, (_, _) => ShowManualInput());
        m.Items.Add(new ToolStripSeparator());
        var miRetry = m.Items.Add("重试选中任务", null, (_, _) => RetrySelected());
        m.Items.Add("重试全部失败任务", null, (_, _) => RetryFailed());
        var miTop = m.Items.Add("移到队首", null, (_, _) => MoveSelected(int.MinValue));
        var miUp = m.Items.Add("上移", null, (_, _) => MoveSelected(-1));
        var miDown = m.Items.Add("下移", null, (_, _) => MoveSelected(+1));
        var miBottom = m.Items.Add("移到队尾", null, (_, _) => MoveSelected(int.MaxValue));
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("全选", null, (_, _) => grid.SelectAll());
        m.Items.Add("反选", null, (_, _) => InvertSelection());
        m.Items.Add(new ToolStripSeparator());
        var miDelete = m.Items.Add("删除选中任务", null, (_, _) => DeleteSelected());
        var miClear = m.Items.Add("清空全部任务", null, (_, _) => ClearAll());

        m.Opening += (_, _) =>
        {
            var rows = SelectedRows();
            var hasSel = rows.Count > 0;
            var single = rows.Count == 1;
            // 单选的「打开文件 / 重命名」只在一条任务上有意义；
            // 「打开所在文件夹」实际要定位成品文件，未完成的任务没有文件可定位，同样只在完成后启用。
            miOpen.Enabled = single && IsFinishedRow(rows[0]);
            miFolder.Enabled = single && IsFinishedRow(rows[0]);
            miRename.Enabled = single && !batchRunning;
            miCopyRow.Enabled = hasSel;
            miCopyUrl.Enabled = hasSel;
            miRetry.Enabled = hasSel && !batchRunning;
            miDelete.Enabled = hasSel;
            // 排序对多选也允许（按选中块整体移动），但下载中上移/下移只支持单选，避免顺序歧义
            var canMove = single && !batchRunning;
            miTop.Enabled = miUp.Enabled = miDown.Enabled = miBottom.Enabled = canMove;
            // 队列空也留着可用：清空同时负责清临时文件与缓存，没有任务时正是清理残留的时机
            miClear.Enabled = true;
        };
        return m;
    }

    static Label MakeLabel(string text) =>
        new() { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, ForeColor = Theme.TextPrimary, Font = Theme.Fonts.Body, Margin = new Padding(4, 7, 4, 0) };

    /// <summary>
    /// 双态按钮文案/配色的唯一来源（BUG-3）。StopBatch / OnBatchFinished / StartBatch
    /// 只调用 SetBatchButtons，不再各自改写 btnStart.Text，避免状态打架。
    /// </summary>
    void SyncRunButton(bool idle)
    {
        btnStart.Enabled = true;
        btnStart.Text = idle ? "开始下载" : "停止下载";
        btnStart.BackColor = idle ? Theme.Accent : Theme.Danger;
        btnStart.FlatAppearance.MouseOverBackColor = idle ? Theme.AccentHover : ColorTranslator.FromHtml("#DC2626");
        btnStart.FlatAppearance.MouseDownBackColor = idle ? Theme.AccentPressed : ColorTranslator.FromHtml("#B91C1C");
        btnStart.ForeColor = Color.White;
    }

    /// <summary>
    /// 批次开始/结束时只切「开始下载 / 停止下载」这一个主按钮。
    /// 删除、清空、粘贴在下载中一律可用（需求：下载中可随意增删任务），所以不再统一禁用。
    /// </summary>
    void SetBatchButtons(bool enabled) => SyncRunButton(enabled);
}
