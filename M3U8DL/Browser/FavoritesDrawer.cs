using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace M3U8DL.Browser;

/// <summary>
/// 浏览器页的收藏夹抽屉。单一文件夹（<see cref="Favorites.Folder"/> = 「AI短剧」）：
/// 头部只显示文件夹名与条数，没有「导入 Edge」——那套入口已按需求取消；
/// 搜索框也已按需求取消（条目不多，直接滚）。
/// <para>
/// 外观：毛玻璃（mica/frosted）——打开的一瞬间把抽屉背后的画面抓一张、重度模糊，
/// 再罩一层半透明白，于是能看出「后面有内容」但读不清，和 Edge 的侧栏一致。
/// 抽屉底边一直延伸到分析日志条上方，右侧整条都归它。
/// </para>
/// <para>
/// 性能：上一版每次打开都把整棵列表 <c>Dispose</c> 重建成新控件，每条还各自
/// <c>new ToolTip()</c>（每个都是独立原生窗口），两百条就要建两百个窗口 → 打开明显卡顿。
/// 现在行控件池化复用、整表共用一个 ToolTip。
/// </para>
/// </summary>
internal sealed class FavoritesDrawer : Panel
{
    public const int DefaultWidth = 384;
    const int HeaderHeight = 42;
    /// <summary>行高：只显示标题后 40 就够（原来 46 是给「标题 + 域名」两行留的）。</summary>
    const int RowHeight = 40;
    const int RowGap = 2;
    /// <summary>圆角半径（抽屉四角用窗口 Region 真裁掉，否则毛玻璃会在角上露出方块）。</summary>
    const int CornerRadius = 12;
    /// <summary>一次最多渲染的行数（控件数直接决定打开耗时）。</summary>
    const int MaxRows = 300;

    // ---- 深色毛玻璃配色（需求指定底色 #3F3C35）----
    /// <summary>毛玻璃底色：暖深灰。模糊快照罩上这一层，就是「深色磨砂玻璃」。</summary>
    static readonly Color GlassTint = Color.FromArgb(0x3F, 0x3C, 0x35);
    /// <summary>玻璃上的主文字（标题、条目名）。</summary>
    static readonly Color TextOnGlass = Color.FromArgb(0xF2, 0xF0, 0xEA);
    /// <summary>玻璃上的次要文字（条数、空态提示）。</summary>
    static readonly Color MutedOnGlass = Color.FromArgb(0xA8, 0xA3, 0x97);
    /// <summary>玻璃上的图标（编辑 / 删除 / 关闭）。</summary>
    static readonly Color GlyphOnGlass = Color.FromArgb(0xC9, 0xC5, 0xBC);
    /// <summary>悬停行底色：比玻璃底色亮一档（深底上不能再铺浅紫，会像贴了张纸）。</summary>
    static readonly Color HoverOnGlass = Color.FromArgb(0x4E, 0x4A, 0x42);
    /// <summary>玻璃上的强调色 / 危险色。</summary>
    static readonly Color AccentOnGlass = Color.FromArgb(0x8A, 0xB4, 0xF8);
    static readonly Color DangerOnGlass = Color.FromArgb(0xF2, 0x8B, 0x82);

    /// <summary>抽屉背后画面的模糊快照；null = 没抓到（截图/远程会话里会这样），退回纯色底。</summary>
    Bitmap? _frost;

    readonly Label _title = new()
    {
        Text = Favorites.Folder, AutoSize = true, Font = new Font("Microsoft YaHei UI", 10.5F, FontStyle.Bold),
        ForeColor = TextOnGlass, Margin = Padding.Empty, BackColor = Color.Transparent,
    };
    readonly Label _count = new()
    {
        Text = "", AutoSize = true, Font = new Font("Microsoft YaHei UI", 8.5F),
        ForeColor = MutedOnGlass, Margin = new Padding(8, 4, 0, 0), BackColor = Color.Transparent,
    };
    readonly FlowLayoutPanel _list = new BufferedFlow
    {
        Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false,
        AutoScroll = true, BackColor = Color.Transparent, Padding = new Padding(6, 6, 6, 8),
    };
    readonly Label _empty = new()
    {
        Dock = DockStyle.Fill, BackColor = Color.Transparent, Visible = false,
        TextAlign = ContentAlignment.MiddleCenter, Font = new Font("Microsoft YaHei UI", 9F),
        ForeColor = MutedOnGlass,
    };

    // ---- 脚本网站（抽屉顶部固定一块）----
    /// <summary>
    /// 站点格：「脚本能跑的站」直接摆出来，一格一个，带各自图标。点一下落到该站当前域名。
    /// <para>
    /// 为什么放在收藏上面而不是让用户自己 ★：这台机器支持哪些站是**由脚本库和站点档案决定**的，
    /// 用户不该靠猜。收藏夹原来空的时候只有一句「点 ★ 收藏当前页」，
    /// 换域名以后旧收藏点开还是广告落地页 —— 这一块永远跟着档案里的最新域名走。
    /// </para>
    /// </summary>
    readonly Panel _sitesPanel = new() { Dock = DockStyle.Top, BackColor = Color.Transparent, Height = 0 };
    readonly Label _sitesTitle = new()
    {
        Dock = DockStyle.Top, Height = 22, TextAlign = ContentAlignment.MiddleLeft,
        Font = new Font("Microsoft YaHei UI", 8.5F), ForeColor = MutedOnGlass,
        BackColor = Color.Transparent, Padding = new Padding(14, 0, 0, 0),
    };
    readonly FlowLayoutPanel _sites = new BufferedFlow
    {
        Dock = DockStyle.Fill, WrapContents = true, AutoScroll = true,
        BackColor = Color.Transparent, Padding = new Padding(8, 0, 8, 4),
    };
    /// <summary>站点格池（数量＝脚本网站数，最多几十个，不必复用得太讲究）。</summary>
    readonly List<SiteTileView> _sitePool = [];
    /// <summary>最近一次读到的站点清单。抽屉尺寸变化（拖分栏 / 缩放窗口）要重排格子，
    /// 那时不该再去读一遍配置文件，重排只用这份快照。</summary>
    List<SiteTile> _siteData = [];
    /// <summary>「我的收藏」小标题：和上面的脚本网站分区，免得两段列表连成一片看不出来。</summary>
    readonly Label _mineTitle = new()
    {
        Dock = DockStyle.Top, Height = 22, Text = "我的收藏", TextAlign = ContentAlignment.MiddleLeft,
        Font = new Font("Microsoft YaHei UI", 8.5F), ForeColor = MutedOnGlass,
        BackColor = Color.Transparent, Padding = new Padding(14, 0, 0, 0),
    };
    readonly ToolTip _tips = new() { InitialDelay = 400, ReshowDelay = 100 };
    /// <summary>
    /// 行右键菜单：<b>整个抽屉共用一个</b>。
    /// <para>
    /// 上一版每行 <c>new ContextMenuStrip()</c>——每个都是独立的原生窗口 + 一份字体，
    /// 池化到 300 行就是 300 个常驻菜单窗口，GDI/User 句柄白占一大截。
    /// 菜单项动作改为读 <see cref="_menuItem"/>，右键时由行把当前数据塞进来。
    /// </para>
    /// </summary>
    readonly ContextMenuStrip _rowMenu = new() { Font = new Font("Microsoft YaHei UI", 9F) };
    Favorite? _menuItem;

    /// <summary>
    /// 空白处右键菜单：列表空白、站点区空白、抽屉底色。只放「添加」——它不作用于任何一条，
    /// 而「修改 / 删除」必须挂在具体条目上（那是 <see cref="_rowMenu"/>）。
    /// </summary>
    readonly ContextMenuStrip _blankMenu = new() { Font = new Font("Microsoft YaHei UI", 9F) };

    /// <summary>行控件池：下标 i 对应第 i 条结果，多出的隐藏复用。</summary>
    readonly List<RowView> _pool = [];
    /// <summary>已绑定到池行的收藏与「是否被点/删除」无关，只用于回写文本。</summary>
    List<Favorite> _items = [];
    bool _shownDirty = true;   // 数据变了，需要重算

    public event Action<Favorite>? OpenRequested;
    public event Action<Favorite>? DeleteRequested;
    /// <summary>用户要求修改一条收藏（名称 / 网址）。宿主弹框，改完再回调 <see cref="ReloadList"/>。</summary>
    public event Action<Favorite>? EditRequested;
    /// <summary>
    /// 用户要求「添加当前页」：宿主取此刻地址与标题走收藏流程（与地址栏 ★ 同一条路）。
    /// </summary>
    public event Action? AddCurrentRequested;
    /// <summary>
    /// 用户要求「添加…」（手填）：宿主弹「名称 + 网址」框，允许存一个当前没打开的地址 ——
    /// 站点换域名、旧收藏失效时，用户常常要手工补一条。
    /// </summary>
    public event Action? AddManualRequested;
    /// <summary>用户点了「脚本网站」里的一站（参数是入口 URL），由宿主负责导航。</summary>
    public event Action<string>? SiteRequested;

    public FavoritesDrawer()
    {
        DoubleBuffered = true;
        // 背景交给 OnPaintBackground 画毛玻璃（透明色 = 不参与默认填充）
        SetStyle(ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        Size = new Size(DefaultWidth, 440);
        Visible = false;
        Padding = new Padding(0);

        // ---- 头部：文件夹名 + 计数 + 关闭 ----
        var head = new Panel
        {
            Dock = DockStyle.Top, Height = HeaderHeight, BackColor = Color.Transparent,
            Padding = new Padding(14, 0, 8, 0),
        };
        var titleFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Left, AutoSize = true, WrapContents = false,
            BackColor = Color.Transparent, Padding = new Padding(0, 11, 0, 0),
        };
        titleFlow.Controls.Add(_title);
        titleFlow.Controls.Add(_count);
        head.Controls.Add(titleFlow);

        var close = new Button
        {
            Text = "\uE711", Size = new Size(30, 30), FlatStyle = FlatStyle.Flat, BackColor = Color.Transparent,
            ForeColor = GlyphOnGlass, Font = new Font("Segoe MDL2 Assets", 9F), Cursor = Cursors.Hand,
            Dock = DockStyle.Right, Margin = Padding.Empty,
        };
        close.FlatAppearance.BorderSize = 0;
        // 深色玻璃上悬停不能再刷浅灰（会出现一块死白的方块），用低透明度的高光
        close.FlatAppearance.MouseOverBackColor = HoverOnGlass;
        close.Click += (_, _) => Hide_();
        _tips.SetToolTip(close, "收起收藏夹（Esc）");
        head.Controls.Add(close);

        // 缩到 12 条以内就直接看全，不需要搜索框（需求：取消收藏夹里的搜索框及其实用逻辑）
        _sitesPanel.Controls.Add(_sites);
        _sitesPanel.Controls.Add(_sitesTitle);

        // Dock 叠加顺序：Fill 的先加，Top 的按「后加的贴顶」加 —— 得到
        // head / 脚本网站 / 我的收藏 / 列表，从上到下。
        Controls.Add(_list);
        Controls.Add(_empty);
        Controls.Add(_mineTitle);
        Controls.Add(_sitesPanel);
        Controls.Add(head);
        // WinForms 的竖向滚动条是浅色系统样式，铺在深色玻璃上就是一道白杠。
        // 内容一旦超出高度它就会出现，每次布局后都重新藏起来（滚轮照常能滚）。
        _list.Layout += (_, _) => HideListScrollBar();
        _sites.Layout += (_, _) => HideScrollBar(_sites);

        // 共享右键菜单的项：动作都作用在「当前右键的那一条」上（见 ShowRowMenu）
        _rowMenu.Items.Add("打开", null, (_, _) => { if (_menuItem is not null) OpenRequested?.Invoke(_menuItem); });
        _rowMenu.Items.Add("修改…", null, (_, _) => { if (_menuItem is not null) EditRequested?.Invoke(_menuItem); });
        _rowMenu.Items.Add("复制网址", null, (_, _) =>
        {
            if (_menuItem is null) return;
            try { Clipboard.SetText(_menuItem.Url); } catch { }
        });
        // 行右键也放「添加…」：标准收藏夹（Edge/Chrome 的收藏夹管理页）右键就有「添加新书签」，
        // 在条目上右键时想顺手再加一条是很常见的动作，不必先挪到空白处。
        _rowMenu.Items.Add("添加…", null, (_, _) => AddManualRequested?.Invoke());
        _rowMenu.Items.Add(new ToolStripSeparator());
        _rowMenu.Items.Add("删除", null, (_, _) => { if (_menuItem is not null) DeleteRequested?.Invoke(_menuItem); });

        // 空白处右键：标准收藏夹的「添加」。行右键里有修改/删除，右到空白处也只该能「加」，
        // 免得「删除」在没有目标时出现在菜单里（WinForms 的 MouseUp 不从子控件冒泡，
        // 所以列表 / 站点区 / 抽屉底色要各挂一份；行与站点格自己处理右键，不会被这里抢走）。
        _blankMenu.Items.Add("添加当前页…", null, (_, _) => AddCurrentRequested?.Invoke());
        _blankMenu.Items.Add("添加…", null, (_, _) => AddManualRequested?.Invoke());
        foreach (var c in new Control[] { this, _list, _sitesPanel, _sites })
            c.MouseUp += (_, e) =>
            {
                if (e.Button != MouseButtons.Right) return;
                _blankMenu.Show(c, e.Location);
            };

        Paint += (_, e) => PaintFrame(e.Graphics);
    }

    /// <summary>在某条收藏上弹出共享右键菜单（坐标用屏幕坐标）。</summary>
    void ShowRowMenu(Favorite item, Point screen)
    {
        _menuItem = item;
        _rowMenu.Show(screen);
    }

    /// <summary>弹出空白右键菜单（列表 / 站点区空白，以及站点格子右键）。</summary>
    internal void ShowBlankMenu(Control source, Point clientPt) => _blankMenu.Show(source, clientPt);

    /// <summary>
    /// 毛玻璃底：先铺模糊快照（抓不到就铺一层底色），快照里已经拌好了 #3F3C35 的薄纱。
    /// 子控件全部透明（<c>Color.Transparent</c>），WinForms 会来这里取背景，
    /// 于是列表行、标题、图标都自然「浮」在毛玻璃上。
    /// </summary>
    protected override void OnPaintBackground(PaintEventArgs e)
    {
        var g = e.Graphics;
        if (_frost is not null && !_frost.Size.IsEmpty)
        {
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(_frost, new Rectangle(0, 0, Width, Height));
        }
        else
        {
            using var b = new SolidBrush(GlassTint);
            g.FillRectangle(b, ClientRectangle);
        }
    }

    /// <summary>
    /// 抓一张抽屉背后画面的模糊快照。<b>必须在 Visible=true 之前调用</b>——
    /// 抽屉已经显示出来的话，拍到的就是它自己（一张纯白板）。
    /// </summary>
    public void FreezeBackdrop()
    {
        var shot = Frost.Capture(this);
        var old = _frost;
        _frost = shot;
        old?.Dispose();
        Invalidate();
    }

    /// <summary>把窗口裁成圆角。毛玻璃是「一块玻璃」，方角会立刻露馅。</summary>
    void ApplyRoundRegion()    {
        if (Width <= 0 || Height <= 0) return;
        using var path = Round(new Rectangle(0, 0, Width, Height), CornerRadius);
        var old = Region;
        try { Region = new Region(path); } catch { }
        old?.Dispose();
    }

    protected override void OnResize(EventArgs eventargs)
    {
        base.OnResize(eventargs);
        ApplyRoundRegion();
        // 抽屉宽度变了 → 站点区列数/行数跟着变，高度上限也跟着变。只在已经显示、
        // 且拿到过清单时重排；构造期那一串 Size 赋值不该去读配置。
        if (Visible && _siteData.Count > 0)
            LayoutSites(Math.Max(200, (ClientSize.Width > 0 ? ClientSize.Width : Width) - 26));
    }

    const int SB_VERT = 1;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool ShowScrollBar(IntPtr hWnd, int wBar, bool bShow);

    /// <summary>
    /// 藏掉列表的竖向滚动条：系统滚动条是浅色的，铺在深色玻璃上就是一道白杠，
    /// 而这里每行都是固定高度、条目也不多，滚轮足够用。AutoScroll 仍然开着，
    /// 所以滚轮/键盘翻页都正常，只是不再画那根白条。
    /// </summary>
    void HideListScrollBar() => HideScrollBar(_list);

    /// <summary>同上，给脚本网站那一块复用（站多了要能滚，但不能出现白条）。</summary>
    static void HideScrollBar(Control c)
    {
        if (!c.IsHandleCreated) return;
        try { ShowScrollBar(c.Handle, SB_VERT, false); } catch { }
    }

    void PaintFrame(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new Rectangle(0, 0, Math.Max(1, Width - 1), Math.Max(1, Height - 1));
        using var path = Round(r, CornerRadius);
        // 深色玻璃的边：一圈极淡的高光，比灰线更像「玻璃的厚度」
        using var pen = new Pen(Color.FromArgb(46, 255, 255, 255), 1);
        g.DrawPath(pen, path);
        // 头部下面一条极淡的分隔线：玻璃上不好用色块分区，一条线最轻
        using var line = new Pen(Color.FromArgb(26, 255, 255, 255), 1);
        g.DrawLine(line, 10, HeaderHeight - 1, Width - 10, HeaderHeight - 1);
    }

    static GraphicsPath Round(Rectangle r, int radius)
    {
        var p = new GraphicsPath();
        var d = radius * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    /// <summary>显示并绑定数据（每次打开都重新绑定，收藏可能在别处被改过）。</summary>
    public void OpenWith(List<Favorite> items)
    {
        _items = items;
        _shownDirty = true;
        // 顺序很关键：先抓背景（此时抽屉还是隐藏的，抓到的是「背后的画面」），再显示
        FreezeBackdrop();
        Visible = true;
        ApplyRoundRegion();
        // 抽屉是后挂的覆盖层：WinForms 里「最后 Controls.Add 的控件 z-order 最低」，
        // 不 BringToFront 就会被 SplitContainer 盖住（宿主已经加过一次，这里再保一次底）。
        BringToFront();
        Rebuild();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _frost?.Dispose(); _frost = null; _tips.Dispose(); _rowMenu.Dispose(); }
        base.Dispose(disposing);
    }

    void Hide_()
    {
        Visible = false;
        HideRequested?.Invoke();
    }

    /// <summary>由宿主在「点网页 / 切页 / 导航」时调用。</summary>
    public void Close()
    {
        if (!Visible) return;
        Visible = false;
    }

    public bool IsOpen => Visible;

    public event Action? HideRequested;

    // ---- 自动化验证用 ----
    internal int RowCountForTest => _pool.Count(r => r.Root.Visible);
    /// <summary>自动化验证用：脚本网站区实际显示了几格。</summary>
    internal int SiteTileCountForTest => _sitePool.Count(v => v.Visible);
    /// <summary>自动化验证用：条目右键菜单的项（顺序即显示顺序）。</summary>
    internal string[] RowMenuItemsForTest =>
        _rowMenu.Items.OfType<ToolStripMenuItem>().Select(i => i.Text ?? string.Empty).ToArray();
    /// <summary>自动化验证用：空白右键菜单的项。</summary>
    internal string[] BlankMenuItemsForTest =>
        _blankMenu.Items.OfType<ToolStripMenuItem>().Select(i => i.Text ?? string.Empty).ToArray();
    /// <summary>自动化验证用：其中真正带上站点图标的格数（＝字母块数应为 0）。</summary>
    internal int SiteIconCountForTest => _sitePool.Count(v => v.Visible && v.HasIconForTest);
    /// <summary>自动化验证用：第 i 行收藏的根控件 —— 测试要给它发真实鼠标消息。</summary>
    internal Control? RowRootForTest(int i) => i >= 0 && i < _pool.Count ? _pool[i].Root : null;
    /// <summary>自动化验证用：第 i 个站点格的控件。</summary>
    internal Control? SiteTileForTest(int i) => i >= 0 && i < _sitePool.Count ? _sitePool[i] : null;
    /// <summary>自动化验证用：测试里弹出的右键菜单要能关掉，否则会一直挂在桌面上。</summary>
    internal void CloseMenusForTest()
    {
        _rowMenu.Close();
        _blankMenu.Close();
    }
    /// <summary>自动化验证用：现在有没有菜单开着。</summary>
    internal bool MenuOpenForTest => _rowMenu.Visible || _blankMenu.Visible;

    /// <summary>抽屉里按 Esc 收起。搜索框取消后没有输入控件了，快捷键得自己接。</summary>
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (Visible && keyData == Keys.Escape) { Hide_(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    /// <summary>
    /// 重建列表。只做「把结果刷到复用的行控件上」，不 Dispose、不新建控件（除首次需要补池），
    /// 因此可以每次打开都调。
    /// </summary>
    public void Rebuild()
    {
        if (IsDisposed) return;
        EnsureShown();
        var width = Math.Max(200, (ClientSize.Width > 0 ? ClientSize.Width : Width) - 26);
        // 站点清单（配置 + 脚本库）只在真正重建时读一次；下面 LayoutSites 用这份快照
        _siteData = SiteCatalog.All.ToList();

        _list.SuspendLayout();
        try
        {
            var shown = Math.Min(_items.Count, MaxRows);
            for (var i = 0; i < shown; i++)
            {
                var row = RowAt(i);
                row.Bind(_items[i], width);
                if (!row.Root.Visible) row.Root.Visible = true;
            }
            for (var i = shown; i < _pool.Count; i++)
            {
                var row = _pool[i];
                if (row.Root.Visible) row.Root.Visible = false;
            }
            _empty.Visible = shown == 0;
            _list.Visible = shown > 0;
            _mineTitle.Text = shown > 0 ? $"我的收藏 · {_items.Count} 条" : "我的收藏 · 空";
            if (_empty.Visible)
                _empty.Text = $"「{Favorites.Folder}」还没有收藏\n点地址栏右侧 ★ 收藏当前页，或点上面任意一站直接打开";
        }
        finally { _list.ResumeLayout(); }

        LayoutSites(width);
    }

    /// <summary>
    /// 摆「脚本网站」这一块。格子按抽屉宽度均分（至少 3 列），高度按行数取，
    /// 但上限是「抽屉高度 - 头 - 我的收藏小标题 - 至少 120px 给收藏列表」——
    /// 再高就把收藏压没了；超出的站由格子区内部滚轮滚动（滚动条已隐藏）。
    /// </summary>
    void LayoutSites(int width)
    {
        var sites = _siteData;
        _sitesTitle.Text = sites.Count > 0
            ? $"脚本网站 · {sites.Count} 站 · 点一格直接打开"
            : "脚本网站 · 没找到站点档案（config/site-profiles.json）";
        _sitesPanel.Visible = sites.Count > 0;
        if (sites.Count == 0) { _sitesPanel.Height = 0; return; }

        const int tileW = 66, tileH = 56, gap = 2;
        var avail = Math.Max(120, width - 16);
        var cols = Math.Max(3, avail / (tileW + gap));
        var rows = (sites.Count + cols - 1) / cols;
        var needH = rows * (tileH + gap);
        var capH = Height - HeaderHeight - _mineTitle.Height - 120;
        var gridH = Math.Min(needH, Math.Max(tileH, capH));
        _sitesPanel.Height = _sitesTitle.Height + gridH;

        _sites.SuspendLayout();
        try
        {
            for (var i = 0; i < sites.Count; i++)
            {
                var view = SiteAt(i);
                view.Bind(sites[i], tileW, tileH);
                view.Margin = new Padding(0, 0, gap, gap);
                if (!view.Visible) view.Visible = true;
            }
            for (var i = sites.Count; i < _sitePool.Count; i++) _sitePool[i].Visible = false;
        }
        finally { _sites.ResumeLayout(); }
    }

    /// <summary>取第 i 个站点格：池里有就复用（站点清单很短，池子很快就稳定）。</summary>
    SiteTileView SiteAt(int i)
    {
        while (_sitePool.Count <= i)
        {
            var view = new SiteTileView(this);
            _sitePool.Add(view);
            _sites.Controls.Add(view);
        }
        return _sitePool[i];
    }

    /// <summary>刷新头部条数（数据变了才需要调）。</summary>
    void EnsureShown()
    {
        if (!_shownDirty) return;
        _count.Text = $"{_items.Count} 条";
        _shownDirty = false;
    }

    /// <summary>取第 i 行：池里有就复用，没有才新建一个。</summary>
    RowView RowAt(int i)
    {
        while (_pool.Count <= i)
        {
            var view = new RowView(this, _tips);
            _pool.Add(view);
            _list.Controls.Add(view.Root);
        }
        return _pool[i];
    }

    /// <summary>
    /// 数据源被外部改过（收藏 / 删除）时调用。
    /// 不能叫 Invalidate —— 那会隐藏 <see cref="Control.Invalidate()"/>：
    /// 外部只要持有 Control 引用，调到的就是「标记重绘」，列表永远不重建且不报错。
    /// </summary>
    public void ReloadList()
    {
        _shownDirty = true;
        if (Visible) Rebuild();
    }

    /// <summary>一行收藏的控件视图：站点图标 + 标题 + 悬停显示的编辑/删除按钮。
    /// 网址按需求不再显示（列表里只认标题），要网址请用右键「复制网址」或「修改…」。</summary>
    sealed class RowView
    {
        public Panel Root { get; }
        readonly IconBox _icon;
        readonly Label _name;
        readonly Label _edit;
        readonly Label _del;
        Favorite? _item;
        string _iconHost = "";

        public RowView(FavoritesDrawer owner, ToolTip tips)
        {
            Root = new Panel
            {
                Height = RowHeight, BackColor = Color.Transparent,
                Cursor = Cursors.Hand, Margin = new Padding(0, 0, 0, RowGap),
            };
            // 站点图标：18×18。主机名不变就不重抓（池化行会被反复 Bind）
            _icon = new IconBox { Left = 10, Top = 12, Size = new Size(18, 18) };
            // 绝对定位而不是 Dock：行高只有 40，Dock 的 Fill/Bottom 组合在 DPI 放大后
            // 会把文字压偏（实测 125% 时贴边）。
            _name = new Label
            {
                Text = "", AutoSize = false, AutoEllipsis = true, Height = 24, Top = 8, Left = 36,
                Font = new Font("Microsoft YaHei UI", 9.5F), ForeColor = TextOnGlass,
                TextAlign = ContentAlignment.MiddleLeft, BackColor = Color.Transparent,
            };
            _edit = Glyph("\uE70F");
            _del = Glyph("\uE711");
            tips.SetToolTip(_edit, "修改这条收藏的名称 / 网址（也可以右键）");
            tips.SetToolTip(_del, "从收藏夹删除");
            _icon.Cursor = Cursors.Hand;

            Root.Controls.Add(_icon);
            Root.Controls.Add(_name);
            Root.Controls.Add(_edit);
            Root.Controls.Add(_del);

            // 行内任何一处松手都走同一个判定（见 OnRowMouseUp）：右键弹菜单，左键才算点。
            // 必须挂在 MouseUp 上而不是 Click —— 「点一条收藏就打开网址」原本用的是 Click，
            // 而 Control 的 Click 对右键也会触发（只有 ButtonBase 那类才按左右键分流），
            // 于是右键一松手：菜单刚弹出，页面已经跳走、抽屉被导航收起，菜单还悬在半空。
            foreach (var c in new Control[] { Root, _icon, _name, _edit, _del })
                c.MouseUp += (_, e) => OnRowMouseUp(owner, c, e);

            Label Glyph(string text)
            {
                var l = new Label
                {
                    Text = text, AutoSize = false, Size = new Size(24, 24), Cursor = Cursors.Hand,
                    Font = new Font("Segoe MDL2 Assets", 8F), ForeColor = GlyphOnGlass,
                    TextAlign = ContentAlignment.MiddleCenter, Visible = false, BackColor = Color.Transparent,
                    Top = 8,
                };
                return l;
            }

            void Hover(bool on)
            {
                // 悬停才上「亮一档的玻璃色」（不透明）；平时透明，让毛玻璃透上来
                Root.BackColor = on ? HoverOnGlass : Color.Transparent;
                _name.BackColor = Root.BackColor;
                _icon.BackColor = Root.BackColor;
                _edit.BackColor = Root.BackColor;
                _del.BackColor = Root.BackColor;
                if (on) { _edit.Visible = true; _del.Visible = true; }
                else if (!Root.ClientRectangle.Contains(Root.PointToClient(Cursor.Position)))
                {
                    _edit.Visible = false;
                    _del.Visible = false;
                }
            }
            foreach (var c in new Control[] { Root, _icon, _name })
            {
                c.MouseEnter += (_, _) => Hover(true);
                c.MouseLeave += (_, _) => Hover(false);
            }
            _edit.MouseEnter += (_, _) => { _edit.ForeColor = AccentOnGlass; Hover(true); };
            _edit.MouseLeave += (_, _) => { _edit.ForeColor = GlyphOnGlass; Hover(false); };
            _del.MouseEnter += (_, _) => { _del.ForeColor = DangerOnGlass; Hover(true); };
            _del.MouseLeave += (_, _) => { _del.ForeColor = GlyphOnGlass; Hover(false); };
        }

        /// <summary>
        /// 这一行上的松手：右键 → 共享右键菜单；左键 → 打开 / 修改 / 删除。
        /// <para>
        /// 两个细节：
        /// ① 只认 <see cref="MouseButtons.Left"/> —— 右键是「要菜单」，绝不能顺手打开网址；
        /// ② 松手点必须还在按下时那个控件里（行内按下、拖出去松手不算点击，和 Click 的判定一致）。
        /// </para>
        /// </summary>
        void OnRowMouseUp(FavoritesDrawer owner, Control source, MouseEventArgs e)
        {
            if (_item is null) return;
            if (e.Button == MouseButtons.Right)
            {
                owner.ShowRowMenu(_item, source.PointToScreen(e.Location));
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            if (!source.ClientRectangle.Contains(e.Location)) return;
            if (source == _edit) owner.EditRequested?.Invoke(_item);
            else if (source == _del) owner.DeleteRequested?.Invoke(_item);
            else owner.OpenRequested?.Invoke(_item);
        }

        /// <summary>把一条收藏刷到这一行（不新建任何控件）。</summary>
        public void Bind(Favorite f, int width)
        {
            _item = f;
            if (_name.Text != f.Title) _name.Text = f.Title;
            var host = HostOf(f.Url);
            // 36 = 图标宽度 + 间距；62 = 行尾两个 24px 按钮 + 间隙
            var textW = Math.Max(40, width - 36 - 62);
            if (Root.Width != width) Root.Width = width;
            if (_name.Width != textW) _name.Width = textW;
            if (_del.Left != width - 30) _del.Left = width - 30;
            if (_edit.Left != width - 58) _edit.Left = width - 58;
            if (_iconHost != host)
            {
                _iconHost = host;
                // 收藏的通常是剧集页：图标直接取「这个站自己的图标」（随包落地的 PNG）。
                // 现场抓 favicon 只在认不出是哪个站时才做 —— 短剧站换域名后 /favicon.ico
                // 多半 404，而同一部剧的收藏不该因为域名变了就变回灰字母块。
                var site = SiteCatalog.ForHost(host);
                _icon.Show(host, (site is not null ? SiteCatalog.Icon(site.Id) : null) ?? Favicons.Find(host));
                if (site is null) _ = LoadIconAsync(host);
            }
        }

        /// <summary>抓 favicon。行是池化复用的 —— 图片回来时这一行可能已经绑到别的收藏上了。</summary>
        async Task LoadIconAsync(string host)
        {
            var img = await Favicons.LoadAsync(host);
            if (img is null || Root.IsDisposed || _iconHost != host) return;
            try
            {
                if (Root.IsHandleCreated) Root.BeginInvoke(new Action(() => { if (_iconHost == host) _icon.Show(host, img); }));
                else _icon.Show(host, img);
            }
            catch { }
        }

        static string HostOf(string url)
        {
            try { return new Uri(url).Host; } catch { return url; }
        }
    }

    /// <summary>
    /// 脚本网站的一格：站点图标 + 站名，悬停亮一档，点一下打开该站的<b>当前域名</b>。
    /// <para>
    /// 图标用随包落地的 PNG（<c>config/site-icons/{id}.png</c>），不联网抓：
    /// 短剧站换域名频繁、不少站 <c>/favicon.ico</c> 直接 404，运行时去抓只会得到一排字母块，
    /// 而且要等几百毫秒才刷新出来 —— 抽屉一打开就该是齐的。
    /// </para>
    /// </summary>
    sealed class SiteTileView : Control
    {
        readonly FavoritesDrawer _owner;
        SiteTile? _tile;
        Image? _icon;
        bool _hover;
        static readonly Font NameFont = new("Microsoft YaHei UI", 8F);

        public SiteTileView(FavoritesDrawer owner)
        {
            _owner = owner;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
            // 站点格子上右键也给「添加」：MouseUp 不从子控件冒泡，而这一格是自绘单控件，
            // 挂在这里就等于覆盖整块站点区，用户不用刻意去找空白处。
            MouseUp += (_, e) =>
            {
                if (e.Button != MouseButtons.Right) return;
                _owner.ShowBlankMenu(this, e.Location);
            };
        }

        /// <summary>把一站点刷到这一格。<paramref name="w"/>/<paramref name="h"/> 由抽屉按列宽算出。</summary>
        public void Bind(SiteTile tile, int w, int h)
        {
            _tile = tile;
            if (Size.Width != w || Size.Height != h) Size = new Size(w, h);
            _icon = SiteCatalog.Icon(tile.Id);
            _owner._tips.SetToolTip(this, tile.HasScript
                ? $"{tile.Name}\n{tile.Url}\n脚本：{tile.Script}"
                : $"{tile.Name}\n{tile.Url}\n没有逐站脚本，走站点适配器 / 通用 DOM 通路");
            Invalidate();
        }

        /// <summary>自动化验证用：这一格是不是真的画着站点图标（false = 退化成字母块）。</summary>
        internal bool HasIconForTest => _icon is not null;

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var box = new Rectangle(0, 0, Math.Max(1, Width - 1), Math.Max(1, Height - 1));
            if (_hover)
                using (var path = Round(box, 8))
                using (var brush = new SolidBrush(HoverOnGlass))
                    g.FillPath(brush, path);

            const int side = 26, top = 7;
            var iconRect = new Rectangle((Width - side) / 2, top, side, side);
            if (_icon is not null)
            {
                var old = g.Clip;
                try
                {
                    using (var clip = Round(iconRect, 6)) g.SetClip(clip, CombineMode.Intersect);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(_icon, iconRect);
                }
                catch { /* 坏 PNG 只该让这一格退回字母块，不能抛到 UI 线程 */ }
                finally { g.Clip = old; }
            }
            else
            {
                using var path = Round(iconRect, 6);
                using var brush = new SolidBrush(Color.FromArgb(120, 126, 136));
                g.FillPath(brush, path);
                var letter = ShortName(_tile?.Name ?? "");
                if (letter.Length > 0)
                    TextRenderer.DrawText(g, letter[..1], NameFont, iconRect, Color.White,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }

            TextRenderer.DrawText(g, ShortName(_tile?.Name ?? ""), NameFont,
                new Rectangle(1, Height - 18, Math.Max(1, Width - 2), 16), TextOnGlass,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }

        /// <summary>
        /// 格子里放不下「黄豆魔改短剧」这种全名：去掉「短剧 / 魔改 / 成人」这类后缀，
        /// 剩下「黄豆 / 57 / 91 / 黄桃」—— 一眼能对上，全名在悬停提示里。
        /// </summary>
        static string ShortName(string name)
        {
            var s = name.Replace("短剧", "").Replace("魔改", "").Replace("成人", "").Replace("原创", "").Trim();
            return s.Length == 0 ? name : s;
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            _hover = true;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hover = false;
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            // 只认左键：Control 的 Click 对右键也会触发，用它做「点一格进站」会变成
            // 右键一出菜单就把该站打开（抽屉也跟着被导航收起）。
            if (e.Button != MouseButtons.Left) return;
            if (!ClientRectangle.Contains(e.Location)) return;
            if (_tile is { Url.Length: > 0 }) _owner.SiteRequested?.Invoke(_tile.Url);
        }
    }

    /// <summary>
    /// 18×18 站点图标：有 favicon 就画图（圆角裁切、等比铺满），
    /// 没有就画一块按主机名定色的方块 + 首字母。
    /// 后者是必需的降级——不少短剧站根本没有 /favicon.ico，不留降级就是一排灰洞。
    /// </summary>
    sealed class IconBox : Control
    {
        Image? _image;
        string _host = "";

        public IconBox()
        {
            Font = new Font("Microsoft YaHei UI", 8F, FontStyle.Bold);
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            // 圆角外的四个小角留给父控件（毛玻璃），否则会是一圈灰底
            BackColor = Color.Transparent;
        }

        public void Show(string host, Image? image)
        {
            _host = host;
            _image = image;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new Rectangle(0, 0, Math.Max(1, Width - 1), Math.Max(1, Height - 1));
            using var path = Round(r, 4);
            if (_image is not null)
            {
                var old = g.Clip;
                try
                {
                    g.SetClip(path, CombineMode.Intersect);
                    // favicon 多为 16/32 方图：等比放大铺满再居中裁切，不要拉扁
                    var scale = Math.Max((float)Width / _image.Width, (float)Height / _image.Height);
                    var w = Math.Max(1, (int)Math.Ceiling(_image.Width * scale));
                    var h = Math.Max(1, (int)Math.Ceiling(_image.Height * scale));
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(_image, (Width - w) / 2, (Height - h) / 2, w, h);
                    return;
                }
                catch
                {
                    // GDI+ 偶发「generic error」：坏图标只该让这一格退回字母块，
                    // 绝不能把未处理异常抛到 UI 线程（那就是用户看到的崩溃对话框）。
                    _image = null;
                }
                finally { g.Clip = old; }
            }
            using var brush = new SolidBrush(TintOf(_host));
            g.FillPath(brush, path);
            var letter = LetterOf(_host);
            if (letter.Length == 0) return;
            TextRenderer.DrawText(g, letter, Font, r, Color.White,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }

        static readonly Color[] Tints =
        [
            Color.FromArgb(79, 112, 196), Color.FromArgb(94, 152, 106), Color.FromArgb(178, 122, 74),
            Color.FromArgb(148, 96, 160), Color.FromArgb(74, 142, 160), Color.FromArgb(170, 96, 106),
        ];

        static Color TintOf(string host)
        {
            if (host.Length == 0) return Color.FromArgb(160, 166, 176);
            // 用 FNV-1a 而不是 string.GetHashCode：后者在 .NET Core 每次进程启动都会加盐，
            // 同一个站点每次开程序都会换个颜色。
            uint h = 2166136261;
            foreach (var c in host) { h ^= c; h *= 16777619; }
            return Tints[(int)(h % (uint)Tints.Length)];
        }

        static string LetterOf(string host)
        {
            var s = host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host[4..] : host;
            return s.Length == 0 ? "" : char.ToUpperInvariant(s[0]).ToString();
        }
    }

    /// <summary>
    /// 站点图标缓存：按主机名取站点自己的图标。候选顺序
    /// ① <c>/favicon.ico</c> ② <c>/apple-touch-icon.png</c>（通常是高清 logo）
    /// ③ 首页 <c>&lt;link rel="icon"&gt;</c> 声明的地址（不少站把图标放在 /static/ 下）。
    /// 失败也记成 null，免得每次打开抽屉都去敲一遍根本不存在的图标
    /// （每条 4 秒超时，几十条就能拖死打开速度）。
    /// </summary>
    static class Favicons
    {
        static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Image?> Cache =
            new(StringComparer.OrdinalIgnoreCase);
        static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> Busy =
            new(StringComparer.OrdinalIgnoreCase);
        /// <summary>
        /// 缓存上限。每张图标是一份 GDI+ Bitmap（最大 512KB），收藏夹换过很多站之后
        /// 会一直攒着 —— 到上限就整表清一次，代价只是下次重抓几个图标。
        /// </summary>
        const int MaxCachedHosts = 256;

        static readonly HttpClient Http = CreateClient();

        static HttpClient CreateClient()
        {
            var c = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
            try
            {
                // 默认 UA 会被部分站点直接 403；报个常见浏览器 UA 就能正常拿到小图标
                c.DefaultRequestHeaders.UserAgent.ParseAdd(
                    "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 " +
                    "(KHTML, like Gecko) Chrome/122.0.0.0 Safari/537.36");
            }
            catch { }
            return c;
        }

        /// <summary>同步取已缓存的结果（没抓过 / 抓失败都返回 null）。</summary>
        public static Image? Find(string host)
            => host.Length > 0 && Cache.TryGetValue(host, out var v) ? v : null;

        /// <summary>后台抓取；同一个主机名并发调用只会真跑一次。</summary>
        public static async Task<Image?> LoadAsync(string host)
        {
            if (host.Length == 0) return null;
            if (Cache.TryGetValue(host, out var cached)) return cached;
            if (!Busy.TryAdd(host, 0)) return null;
            try
            {
                var bytes = await FetchIconBytesAsync(host).ConfigureAwait(false);
                if (bytes is not null)
                {
                    var img = Decode(bytes);
                    if (Cache.Count >= MaxCachedHosts) Cache.Clear();
                    Cache[host] = img;
                    return img;
                }
                if (Cache.Count >= MaxCachedHosts) Cache.Clear();
                Cache[host] = null;
                return null;
            }
            finally { Busy.TryRemove(host, out _); }
        }

        /// <summary>
        /// 解码成「不依赖流」的独立位图。new Bitmap(stream) 会把流留在 GDI+ 手里做惰性解码，
        /// 流一关后续 DrawImage 就抛 generic error —— 必须再复制一份。
        /// </summary>
        static Image? Decode(byte[] bytes)
        {
            try
            {
                using var ms = new MemoryStream(bytes);
                using var decoded = new Bitmap(ms);
                return new Bitmap(decoded);
            }
            catch { return null; }
        }

        static async Task<byte[]?> FetchIconBytesAsync(string host)
        {
            foreach (var path in new[] { "/favicon.ico", "/apple-touch-icon.png" })
            {
                var bytes = await TryBytesAsync($"https://{host}{path}").ConfigureAwait(false)
                         ?? await TryBytesAsync($"http://{host}{path}").ConfigureAwait(false);
                if (bytes is not null) return bytes;
            }
            // 上面两处都没有：读首页，按 <link rel="icon"> 声明的地址再试
            var html = await TryTextAsync($"https://{host}/").ConfigureAwait(false)
                    ?? await TryTextAsync($"http://{host}/").ConfigureAwait(false);
            if (html is null) return null;
            foreach (var href in IconHrefs(html, host))
            {
                var bytes = await TryBytesAsync(href).ConfigureAwait(false);
                if (bytes is not null) return bytes;
            }
            return null;
        }

        /// <summary>从首页 HTML 里抠出 &lt;link rel="...icon..."&gt; 的地址（最多 3 个，按声明顺序）。</summary>
        static IEnumerable<string> IconHrefs(string html, string host)
        {
            var found = 0;
            var baseUri = new Uri($"https://{host}/");
            foreach (System.Text.RegularExpressions.Match link in
                     System.Text.RegularExpressions.Regex.Matches(html, @"<link\b[^>]*>",
                         System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            {
                var tag = link.Value;
                if (tag.IndexOf("icon", StringComparison.OrdinalIgnoreCase) < 0) continue;
                var m = System.Text.RegularExpressions.Regex.Match(tag,
                    @"href\s*=\s*[""']([^""']+)[""']",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (!m.Success) continue;
                var href = m.Groups[1].Value.Trim();
                if (href.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) continue;
                string url;
                try { url = new Uri(baseUri, href).ToString(); } catch { continue; }
                if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    yield return url;
                    if (++found >= 3) yield break;
                }
            }
        }

        static async Task<byte[]?> TryBytesAsync(string url)
        {
            try
            {
                var bytes = await Http.GetByteArrayAsync(url).ConfigureAwait(false);
                return bytes.Length is > 64 and < 512 * 1024 ? bytes : null;
            }
            catch { return null; }
        }

        static async Task<string?> TryTextAsync(string url)
        {
            try
            {
                using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return null;
                var text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                // 首页可能很大：只在头 256KB 里找 <link>，避免拿整站 HTML
                return text.Length > 262_144 ? text[..262_144] : text;
            }
            catch { return null; }
        }
    }

    /// <summary>
    /// 毛玻璃素材的生成：抓一块屏幕像素 → 缩小再放大（廉价的高速模糊）→ 罩一层半透明白。
    /// <para>
    /// 为什么用屏幕像素而不是 <c>WebView2.CapturePreviewAsync</c>：抽屉右边还压着结果表，
    /// 那部分不是网页，网页截图拼不出完整背景。抓屏一次几十毫秒、只做一次，
    /// 换来的是「背后是什么就糊什么」的真实玻璃感。
    /// </para>
    /// </summary>
    static class Frost
    {
        /// <summary>先缩到 1/12 再放大回来：比逐像素高斯快两个数量级，糊得也足够。</summary>
        const int Downscale = 12;

        public static Bitmap? Capture(Control c)
        {
            try
            {
                if (c.Width <= 0 || c.Height <= 0) return null;
                // 控件马上要显示，句柄一定会有：先建出来才拿得到屏幕坐标
                if (!c.IsHandleCreated) _ = c.Handle;
                var rect = c.RectangleToScreen(c.ClientRectangle);
                if (rect.Width <= 0 || rect.Height <= 0) return null;
                // 窗口被别的窗口完全盖住 / 最小化时抓到的会是别人的画面：宁可不糊
                if (!Screen.FromControl(c).Bounds.IntersectsWith(rect)) return null;
                // 程序不在前台时抓屏会拍到别的程序（看着像「抽屉背景是别人的界面」），
                // 这种情况直接退回纯色玻璃底，比糊一张错误画面好。
                var form = c.FindForm();
                if (form is not null && Form.ActiveForm != form) return null;
                using var shot = new Bitmap(rect.Width, rect.Height);
                using (var g = Graphics.FromImage(shot))
                    g.CopyFromScreen(rect.Location, Point.Empty, rect.Size);
                return Blur(shot);
            }
            catch { return null; }
        }

        static Bitmap Blur(Bitmap src)
        {
            var w = Math.Max(1, src.Width / Downscale);
            var h = Math.Max(1, src.Height / Downscale);
            using var small = new Bitmap(w, h);
            using (var g = Graphics.FromImage(small))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(src, new Rectangle(0, 0, w, h));
            }
            var big = new Bitmap(src.Width, src.Height);
            using (var g = Graphics.FromImage(big))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(small, new Rectangle(0, 0, src.Width, src.Height));
                // 底色薄纱（#3F3C35）：透出后面的明暗结构，但读不清内容 —— 磨砂感就在这一层。
                // 不透明度 0.84 是折中：再低会看见网页文字重影，再高就变成一块死色。
                using var veil = new SolidBrush(Color.FromArgb(214, GlassTint));
                g.FillRectangle(veil, 0, 0, big.Width, big.Height);
            }
            return big;
        }
    }

    /// <summary>双缓冲的 FlowLayoutPanel：滚动 / 重建时不闪白。</summary>
    sealed class BufferedFlow : FlowLayoutPanel
    {
        public BufferedFlow() { DoubleBuffered = true; }
    }
}
