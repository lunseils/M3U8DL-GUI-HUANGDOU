using System.Drawing;
using System.Windows.Forms;
using M3U8DL.Browser;

namespace M3U8DL;

/// <summary>
/// 主窗体的「双页」部分：首页是内置浏览器，第二页是下载队列。
/// <para>
/// 需求来源：用户希望「打开就是浏览器」，抓完点提交即回到下载页看进度，
/// 同时两页能随时自由切换 —— 所以浏览器不再单开窗口，而是主窗体里的一个页面，
/// 顶栏是页签（浏览器 / 下载队列），提交后自动切到下载页并把窗口置顶。
/// </para>
/// </summary>
internal sealed partial class MainForm
{
    const int PageBrowser = 0, PageDownload = 1;

    /// <summary>页面容器：下载页与浏览器页都在里面，只切 Visible，不做 reparent。</summary>
    readonly Panel pageHost = new() { Dock = DockStyle.Fill };

    BrowserPage? browserPage;
    /// <summary>下载队列页（原 bodyHost）。由 BuildUi 赋值。</summary>
    Panel? downloadPage;
    Button? tabBrowser;
    Button? tabDownload;
    Panel? tabUnderline;
    /// <summary>页签容器（两个页签 + 下划线）。位置由 <see cref="CenterPageTabs"/> 按顶栏宽度居中。</summary>
    Panel? tabHost;
    /// <summary>顶栏最右侧那块工具区（快捷键提示 + 齿轮）的左边界，居中时用来避让。</summary>
    Control? topRightReserve;
    int currentPage = -1;

    /// <summary>创建（仅一次）浏览器页并挂进容器。</summary>
    BrowserPage EnsureBrowserPage()
    {
        if (browserPage is not null) return browserPage;
        // 第三个参数是「这条地址是否已在下载队列里」：提交前用它把重复的挑出来，
        // 避免用户再点一次提交时被队列静默跳过、却照样被切到下载页（看着像失败）。
        // 第四个是「日志栏默认收起」：设置里勾了就让日志条一启动就是收起态。
        browserPage = new BrowserPage(IngestFromBrowser, OnBrowserSubmitted, HasUrl, C("webLogCollapsed"))
        {
            Dock = DockStyle.Fill,
            // 常驻可见（只是被下载页盖住）：WebView2 一旦 Visible=false，Chromium 会把
            // 该页降频甚至暂停渲染，正在跑的一键分析会在切到下载页那一下卡住不动。
            // 切页改成调 Z 序（见 SelectPage），两个页面始终都在渲染。
            Visible = true,
        };
        pageHost.Controls.Add(browserPage);
        // 浏览器自己的状态文字改由底部状态栏显示（需求 2026-12-13 第二轮：与日志条右端的
        // 队列状态互换位置）。日志条右端那一格反过来由 ApplyStatusBar 写队列状态。
        browserPage.StatusSink = SetBrowserPageStatus;
        // 设置项（LoadSettings 已先跑）：网页去广告。
        // 站点脚本不再有「自动运行」开关 —— 打开页面只匹配，开爬必须用户点胶囊或「一键分析」。
        PageScripts.AdBlockEnabled = C("webAdBlock");
        // 主页给的是「取值委托」而不是拷贝：设置里改完，浏览器页那边下一次点房子按钮就生效
        browserPage.HomeUrlProvider = () => txtHome.Text.Trim();
        // 启动页取创建那一刻的值：程序打开就落到这个网站（之后改设置影响下一次启动与房子按钮）。
        browserPage.StartupUrl = txtHome.Text.Trim();
        if (!PageScripts.AdBlockEnabled) _ = browserPage.Session.SetAdBlockAsync(false);
        // 浏览器页可能晚于队列状态生成（首次切页才建）：建好先补一次当前队列文案
        browserPage.SetQueueStatus(queueStatusText);
        return browserPage;
    }

    /// <summary>在顶栏装页签：浏览器 / 下载队列。位置靠左（原来挤在 372px 处，左侧是一大块标题）。</summary>
    void BuildPageTabs(Panel topBar)
    {
        // 需求 2026-12-13 第四轮：两个页签在顶栏<b>水平居中</b>。
        // 原来固定 Location(16, 8) 贴左，和右侧「Ctrl+V 粘贴 · 齿轮」之间空出一大段，
        // 窗口一拉宽就更像"漏排"。改成每次顶栏尺寸变化都按 (可用宽度 - 页签宽) / 2 重算，
        // 右侧工具区占掉的那块要扣掉，否则窄窗口下会压到快捷键提示上。
        var host = new Panel
        {
            Location = new Point(16, 8), Size = new Size(TabWidth * 2 + 8, 44),
            BackColor = Theme.Surface,
        };
        tabHost = host;
        tabBrowser = PageTab("浏览器", PageBrowser);
        tabDownload = PageTab("下载队列", PageDownload);
        tabDownload.Left = tabBrowser.Right + 8;
        host.Controls.Add(tabBrowser);
        host.Controls.Add(tabDownload);
        // 活动页签的下划线：位置在 SelectPage 里跟随
        tabUnderline = new Panel { Height = 3, BackColor = Theme.Accent, Width = 40, Top = 40 };
        host.Controls.Add(tabUnderline);
        topBar.Controls.Add(host);
        // 顶栏宽度变化（窗口缩放 / DPI）就重新居中；首次由下面的 CenterPageTabs 补一次
        topBar.Resize += (_, _) => CenterPageTabs();
        CenterPageTabs();
    }

    /// <summary>
    /// 把页签容器摆在顶栏横向正中（按顶栏总宽算，视觉上才真的居中）。
    /// 右侧工具区（快捷键提示 + 齿轮）是 Dock=Right 的，只在<b>窄窗口</b>下才可能被压到 ——
    /// 那种情况下才把页签往左顶到工具区之前，窗口一放宽立刻回到正中。
    /// </summary>
    void CenterPageTabs()
    {
        if (tabHost is null || topBar is null || tabHost.Parent is null) return;
        var tabW = tabHost.Width;
        var topW = topBar.ClientSize.Width;
        if (topW <= 0) return;
        var left = (topW - tabW) / 2;
        var rightEdge = topRightReserve is not null && topRightReserve.Parent == topBar
            ? topRightReserve.Left - 8
            : topW;
        if (left + tabW > rightEdge) left = rightEdge - tabW;   // 窄窗口：给右侧工具区让位
        if (left < 16) left = 16;
        if (tabHost.Left != left) tabHost.Left = left;
    }

    /// <summary>页签定宽常量：字号加大后左右两侧的留白要一起放大，否则文字会贴边。</summary>
    const int TabWidth = 124;

    /// <summary>
    /// 页签的两种字体。必须是共享实例：<see cref="SelectPage"/> 每次切页都给活动 / 非活动页签
    /// 重新赋 Font，原来每次都 <c>new Font(...)</c> —— Font 持有 GDI 字体句柄，切几十次就是几十个
    /// 泄漏的句柄（.NET 只在下一次 GC 才回收，GDI 上限一到就是「界面文字变方块」）。
    /// </summary>
    static readonly Font TabFontIdle = new("Microsoft YaHei UI", 12F);
    static readonly Font TabFontActive = new("Microsoft YaHei UI", 12F, FontStyle.Bold);

    Button PageTab(string text, int page)
    {
        // 字号从 10 提到 12（需求：+2 号）。页签是两级导航里唯一常驻可见的那一级，
        // 12pt 才能和页面里 9pt 的正文拉开层级；同时把点击区域做到 34px 高，好按。
        var b = new Button
        {
            Text = text, AutoSize = false, Size = new Size(TabWidth, 34), Left = 0, Top = 0,
            FlatStyle = FlatStyle.Flat, BackColor = Theme.Surface, ForeColor = Theme.TextSecondary,
            Font = TabFontIdle, Cursor = Cursors.Hand,
            UseCompatibleTextRendering = true, TextAlign = ContentAlignment.MiddleCenter,
        };
        b.FlatAppearance.BorderSize = 0;
        b.FlatAppearance.MouseOverBackColor = Theme.AccentSoft;
        b.FlatAppearance.MouseDownBackColor = Theme.Ghost;
        // 页签必须真的能点：上一版只画了样子没接 Click，用户在浏览器页上点「下载队列」毫无反应。
        b.Click += (_, _) => SelectPage(page);
        return b;
    }

    /// <summary>
    /// 切页。两个页面始终存在且始终可见，只调 Z 序 —— <b>不能用 Visible 开关</b>：
    /// WebView2 被隐藏后 Chromium 会停止渲染该页，正在跑的翻页 / 嗅探会跟着停，
    /// 用户切到下载页看一眼进度再切回来，看到的就是「分析卡住不动了」。
    /// </summary>
    internal void SelectPage(int page)
    {
        if (page == PageBrowser) EnsureBrowserPage();
        currentPage = page;
        // 两个页面都保持可见，靠 BringToFront 决定谁在上层
        if (downloadPage is not null) downloadPage.Visible = true;
        if (browserPage is not null) browserPage.Visible = true;
        if (page == PageDownload) downloadPage?.BringToFront();
        else browserPage?.BringToFront();

        var active = page == PageBrowser ? tabBrowser : tabDownload;
        var idle = page == PageBrowser ? tabDownload : tabBrowser;
        if (active is not null)
        {
            active.ForeColor = Theme.Accent;
            active.Font = TabFontActive;
        }
        if (idle is not null)
        {
            idle.ForeColor = Theme.TextSecondary;
            idle.Font = TabFontIdle;
        }
        if (tabUnderline is not null && active is not null && tabUnderline.Parent is not null)
        {
            tabUnderline.Left = active.Left + 16;
            tabUnderline.Width = Math.Max(24, active.Width - 32);
            tabUnderline.Visible = true;
        }
        // 切到浏览器页时确保 WebView2 真的起来了（首次可能要等到窗体可见），
        // 并把键盘焦点交还网页 —— 否则从下载页切回来，地址栏和网页都不响应键盘，
        // 用户得先点一下才能打字（WebView2 是独立子窗口，焦点不会自己跟过来）。
        if (page == PageBrowser)
        {
            browserPage?.EnsureInitialized();
            browserPage?.FocusContent();
        }
        // 文案跟着当前页走：浏览器页显示浏览器状态，下载页显示队列状态（两路都在 ApplyStatusBar 里分发）
        ApplyStatusBar();
    }

    /// <summary>提交下载后：切到下载页并把窗口提到最前（最小化在托盘时先还原）。</summary>
    void OnBrowserSubmitted(BrowserSubmit result)
    {
        SelectPage(PageDownload);
        try
        {
            if (!Visible) ShowInTaskbar = true;
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Show();
            Activate();
            BringToFront();
        }
        catch { }

        var msg = $"⬇ 已从内置浏览器提交 {result.Added} 条任务";
        if (result.Skipped > 0) msg += $"，跳过 {result.Skipped} 条（重复或无效）";
        // 批次正在跑时新任务是被「自动拾取」进当前批次的（BatchLoopAsync 的 extra 通道），
        // 这里再说「点开始下载」就是错的 —— 用户会去点已经被换成「停止下载」的那个按钮。
        msg += batchRunning ? "；已并入当前批次，正在自动开跑" : "；点「开始下载」开跑";
        AppendLog(msg);
        if (result.Added > 0)
        {
            // 让用户一眼看到刚进来的任务：滚到表格最后一行
            try
            {
                if (grid.Rows.Count > 0) grid.FirstDisplayedScrollingRowIndex = grid.Rows.Count - 1;
            }
            catch { }
        }
        if (result.NoCookie > 0)
            AppendLog($"⚠ 其中 {result.NoCookie} 条没有抓到 Cookie：若下载 403，请到该集页面手动播放一次再「一键分析」。");
    }

    /// <summary>窗体首次显示后补一次初始化：首页是浏览器时，WebView2 要等窗口真正出现才能起。</summary>
    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (currentPage == PageBrowser) EnsureBrowserPage().EnsureInitialized();
    }

    /// <summary>兼容旧入口（原顶栏「内置浏览器」按钮）：现在等价于切到浏览器页。</summary>
    internal void OpenBrowser() => SelectPage(PageBrowser);
}
