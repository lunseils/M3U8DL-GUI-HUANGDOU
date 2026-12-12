using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace M3U8DL.Browser;

/// <summary>抽屉里的一条动作。</summary>
/// <param name="Glyph">Segoe MDL2 Assets 字形。</param>
/// <param name="Title">主标题（「一键分析」/「脚本爬取」/「补漏」）。</param>
/// <param name="Hint">副标题：一句说明，兼做状态（脚本名、分析中不可用等）。</param>
/// <param name="Enabled">灰掉但仍显示 —— 菜单项不能因为一时不可用就消失，用户会以为功能被删了。</param>
/// <param name="Run">点击后执行。</param>
internal sealed record AnalyzeDrawerItem(string Glyph, string Title, string Hint, bool Enabled, Action Run);

/// <summary>
/// 「一键分析」右侧 ▾ 展开的动作抽屉。
/// <para>
/// 为什么是抽屉而不是三个并排按钮：顶部工具条右侧的空间是固定的，脚本爬取（140px）+
/// 收藏夹（96）+ 补漏（72）+ 一键分析（108）排下来，收藏夹被顶到离地址框很远的地方，
/// 而这四个里真正每次都用的是「一键分析」。把低频的脚本 / 补漏收进抽屉，
/// 工具条只剩「收藏夹 + 一键分析」，收藏夹自然贴回地址框，也少了两个按钮的视觉噪音。
/// </para>
/// <para>
/// 用 <see cref="ToolStripDropDown"/> 托管自绘控件，而不是自己开一个无边框 Form：
/// 前者天然带「点外面关、Esc 关、失活关」这些行为，后者全要手写且容易抢焦点。
/// </para>
/// </summary>
internal sealed class AnalyzeDrawer : ToolStripDropDown
{
    /// <summary>抽屉宽度。三行字，260 够放下「脚本爬取」+ 一句「柚子短剧 · 正在抓取，点击停止」。</summary>
    internal const int DrawerWidth = 260;
    /// <summary>单行高度：标题 9.5pt + 副标题 8pt + 上下留白。</summary>
    internal const int RowHeight = 52;

    readonly DrawerList _list = new() { AutoSize = false };
    readonly ToolStripControlHost _host;
    IReadOnlyList<AnalyzeDrawerItem> _items = [];

    internal AnalyzeDrawer()
    {
        AutoSize = false;
        Padding = Padding.Empty;
        Margin = Padding.Empty;
        GripStyle = ToolStripGripStyle.Hidden;
        BackColor = Color.White;
        DropShadowEnabled = true;
        // 不用 ToolStrip 自己的渲染器：条目全由 DrawerList 自绘，原生项一条都没有。
        RenderMode = ToolStripRenderMode.System;

        _host = new ToolStripControlHost(_list)
        {
            AutoSize = false, Margin = Padding.Empty, Padding = Padding.Empty,
            Size = new Size(DrawerWidth, RowHeight * 3 + 12),
        };
        Items.Add(_host);

        _list.Activated += item =>
        {
            Close();
            try { item.Run(); } catch { }
        };
    }

    /// <summary>当前条目（测试用；也用来核对「分析中补漏变灰」这类状态）。</summary>
    internal IReadOnlyList<AnalyzeDrawerItem> ItemsForTest => _items;

    /// <summary>
    /// 在 <paramref name="anchor"/> 正下方展开，右边缘与按钮对齐（工具条最右侧的按钮，
    /// 左对齐会溢出窗口）。
    /// </summary>
    internal void ShowItems(Control anchor, IReadOnlyList<AnalyzeDrawerItem> items)
    {
        _items = items;
        var height = RowHeight * items.Count + 12;
        _list.SetItems(items);
        _list.Size = new Size(DrawerWidth, height);
        _host.Size = _list.Size;
        Size = _list.Size;

        // 右边缘与按钮对齐：抽屉比按钮宽一倍，若左对齐会伸出窗口右边（按钮本身就贴在最右）。
        // 负偏移是允许的 —— Show 传入的 Point 是相对控件客户区的偏移。
        Show(anchor, new Point(anchor.Width - DrawerWidth, anchor.Height + 6));
    }
}

/// <summary>抽屉的条目面板：圆角悬停块 + 字形 + 主/副两行字，全部自绘。</summary>
internal sealed class DrawerList : Control
{
    IReadOnlyList<AnalyzeDrawerItem> _items = [];
    int _hot = -1;

    internal DrawerList()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Color.White;
        Cursor = Cursors.Hand;
    }

    internal void SetItems(IReadOnlyList<AnalyzeDrawerItem> items)
    {
        _items = items;
        _hot = -1;
        Invalidate();
    }

    int IndexAt(Point p)
    {
        if (p.Y < 6) return -1;
        var i = (p.Y - 6) / AnalyzeDrawer.RowHeight;
        if (i < 0 || i >= _items.Count) return -1;
        // 行之间的 0 间距，但底部留白区不该算进最后一行
        return p.Y < 6 + (i + 1) * AnalyzeDrawer.RowHeight ? i : -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var i = IndexAt(e.Location);
        if (i == _hot) return;
        _hot = i;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hot < 0) return;
        _hot = -1;
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        var i = IndexAt(e.Location);
        if (i < 0 || i >= _items.Count) return;
        var item = _items[i];
        if (item.Enabled) Activated?.Invoke(item);
    }

    /// <summary>条目被点。宿主负责「先收抽屉再执行」——动作里可能弹模态框，抽屉压在上面会点不到。</summary>
    internal event Action<AnalyzeDrawerItem>? Activated;

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(BackColor);
        if (_items.Count == 0) return;

        using var border = new Pen(Color.FromArgb(218, 222, 228));
        g.DrawRectangle(border, 0, 0, Width - 1, Height - 1);

        using var titleFont = new Font("Microsoft YaHei UI", 9.5F);
        using var hintFont = new Font("Microsoft YaHei UI", 8F);
        using var iconFont = new Font("Segoe MDL2 Assets", 11F);

        for (var i = 0; i < _items.Count; i++)
        {
            var item = _items[i];
            var row = new Rectangle(6, 6 + i * AnalyzeDrawer.RowHeight, Width - 12, AnalyzeDrawer.RowHeight);

            if (i == _hot && item.Enabled)
            {
                using var path = Rounded(row, 6);
                using var fill = new SolidBrush(Color.FromArgb(241, 243, 244));
                g.FillPath(fill, path);
            }

            var iconColor = !item.Enabled ? Color.FromArgb(190, 194, 200)
                : i == _hot ? Color.FromArgb(26, 115, 232)
                : Color.FromArgb(95, 99, 104);
            using (var ib = new SolidBrush(iconColor))
                g.DrawString(item.Glyph, iconFont, ib, row.X + 12, row.Y + 15);

            var titleColor = item.Enabled ? Color.FromArgb(32, 33, 36) : Color.FromArgb(160, 164, 170);
            using (var tb = new SolidBrush(titleColor))
                g.DrawString(item.Title, titleFont, tb, row.X + 40, row.Y + 8);

            var hintColor = item.Enabled ? Color.FromArgb(95, 99, 104) : Color.FromArgb(186, 190, 196);
            using var hb = new SolidBrush(hintColor);
            // 副标题长了就截断：抽屉是固定宽度，溢出会盖到边框上
            var hint = item.Hint;
            var avail = row.Width - 46;
            if (TextRenderer.MeasureText(hint, hintFont).Width > avail && hint.Length > 6)
            {
                while (hint.Length > 4 && TextRenderer.MeasureText(hint + "…", hintFont).Width > avail)
                    hint = hint[..^1];
                hint += "…";
            }
            g.DrawString(hint, hintFont, hb, row.X + 40, row.Y + 27);
        }
    }

    static GraphicsPath Rounded(Rectangle r, float radius)
    {
        var p = new GraphicsPath();
        var d = radius * 2f;
        if (d <= 0.2f || r.Width <= 0 || r.Height <= 0) { p.AddRectangle(r); return p; }
        p.AddArc(r.X, r.Y, d, d, 180f, 90f);
        p.AddArc(r.Right - d, r.Y, d, d, 270f, 90f);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0f, 90f);
        p.AddArc(r.X, r.Bottom - d, d, d, 90f, 90f);
        p.CloseFigure();
        return p;
    }
}

/// <summary>
/// 工具条上的主色胶囊按钮（「一键分析」那一套外观：实心 #1A73E8 + 白字 + 8px 圆角 +
/// 悬停/按下三档底色）。<see cref="SplitWidth"/> &gt; 0 时右侧划出独立的 ▾ 区，
/// 点右区走 <see cref="MenuClicked"/>；= 0 时整块一个动作，只画一个 ▾ 作提示。
/// <para>
/// 抽成基类是因为需求（2026-12-13）：收藏夹按钮也要长成「一键分析」这一套。
/// 两个按钮同一套几何（高 34、圆角 8、字号 9.5F）+ 同一个 ▾ 位置，并排才像一组。
/// </para>
/// </summary>
internal class PillButton : Control
{
    /// <summary>▾ 区宽度：&gt;0 时分段（右区独立动作），=0 时不分段。</summary>
    internal int SplitWidth;

    /// <summary>右侧是否画 ▾ 提示（非分段按钮用它表示「点了会弹出东西」）。</summary>
    internal bool Caret;

    /// <summary>▾ 朝上：抽屉/弹层已经展开。</summary>
    internal bool CaretUp;

    /// <summary>
    /// 浅色样式：白底 + 1px 描边 + 深灰字（收藏夹用），与主色实心的「一键分析」并排时
    /// 一主一次 —— 两个都是实心蓝，会分不清哪个才是当前页的主动作。
    /// </summary>
    internal bool Light;

    /// <summary>
    /// 文字前画一个文件夹图标（矢量，不用字体字形）。
    /// <para>
    /// 本来想直接用 MDL2 的 E8B7，但本机 segmdl2.ttf 里那个码位是「折角页面」，
    /// 画出来是个方框 —— 需求要的是文件夹，所以直接描一个：上沿左侧折出标签片，
    /// 与工具条其余 MDL2 图标同粗细（1.4px）。
    /// </para>
    /// </summary>
    internal bool FolderIcon;

    /// <summary>图标与文字之间的间距。</summary>
    const int GlyphGap = 6;

    /// <summary>
    /// ▾ 用的字形字体。<b>静态共享</b>：按钮每次重绘都 new 一个 Font 会持续产生 GDI 对象，
    /// 悬停 / 焦点闪烁时一秒就是几十个；字体是不可变的，全进程一份足够。
    /// </summary>
    static readonly Font GlyphFont = new("Segoe MDL2 Assets", 9F);

    /// <summary>后台站点脚本是否在跑（▾ 右上角画状态点）。</summary>
    internal bool Busy;

    /// <summary>主区被点。</summary>
    internal event Action? Clicked;
    /// <summary>▾ 区被点（仅 <see cref="SplitWidth"/> &gt; 0 时可能触发）。</summary>
    internal event Action? MenuClicked;

    /// <summary>不分段时 ▾ 占的宽度（画在右端）。</summary>
    internal const int CaretWidth = 18;

    bool _hot, _down, _hotMenu;

    internal PillButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Font = new Font("Microsoft YaHei UI", 9.5F);
        ForeColor = Color.White;
        Cursor = Cursors.Hand;
        TabStop = false;
    }

    /// <summary>右端是否有 ▾（分段或提示）。</summary>
    protected bool HasCaretZone => SplitWidth > 0 || Caret;

    protected bool InMenuZone(Point p) => SplitWidth > 0 && p.X >= Width - SplitWidth;

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var menu = InMenuZone(e.Location);
        if (_hot && _hotMenu == menu) return;
        _hot = true;
        _hotMenu = menu;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (!_hot && !_down) return;
        _hot = _down = false;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        _down = true;
        _hotMenu = InMenuZone(e.Location);
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        var wasMenu = InMenuZone(e.Location);
        _down = false;
        Invalidate();
        if (wasMenu) MenuClicked?.Invoke();
        else Clicked?.Invoke();
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e.KeyCode is Keys.Space or Keys.Enter) Clicked?.Invoke();
        else if ((e.KeyCode is Keys.Down or Keys.Apps) && SplitWidth > 0) MenuClicked?.Invoke();
    }

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        // 底色：正常 / 悬停 / 按下 三档，和 Solid 按钮同一套色（视觉上仍是同一个「主按钮」）。
        // Light（收藏夹）走白底 + 描边一套：hover #F1F3F4 / down #E8EAED，与地址胶囊的浅灰一致。
        var back = Light
            ? _down ? Color.FromArgb(232, 234, 237)
              : _hot ? Color.FromArgb(241, 243, 244)
              : Color.White
            : _down ? Color.FromArgb(17, 88, 180)
              : _hot ? Color.FromArgb(21, 101, 205)
              : Color.FromArgb(26, 115, 232);
        var fore = Light ? Color.FromArgb(60, 64, 67) : Color.White;
        var border = Light
            ? _down ? Color.FromArgb(189, 193, 198) : Color.FromArgb(218, 220, 224)
            : Color.Empty;

        using var path = Rounded(new Rectangle(0, 0, Width, Height), 8);
        using (var b = new SolidBrush(back)) g.FillPath(b, path);
        // 描边画在内侧半像素上：圆角路径本身是外沿，直接 1px 描会把白底吃掉一圈
        if (border != Color.Empty)
        {
            using var inner = Rounded(new Rectangle(0, 0, Width - 1, Height - 1), 8);
            using var pen = new Pen(border);
            g.DrawPath(pen, inner);
        }

        var caretZone = 0;
        if (HasCaretZone) caretZone = SplitWidth > 0 ? SplitWidth : CaretWidth;
        var textRight = Width - caretZone;

        if (SplitWidth > 0)
        {
            // ▾ 区左边一条分隔线：不加就看不出这里可以分开点
            var splitX = Width - SplitWidth;
            using var sep = new Pen(Light ? Color.FromArgb(218, 220, 224) : Color.FromArgb(70, 255, 255, 255));
            g.DrawLine(sep, splitX, 7, splitX, Height - 8);
        }

        // 图标 + 文字作为一个整体水平居中：只居中文字的话，前面多一个图标就会整体偏右
        var textW = TextRenderer.MeasureText(g, Text, Font, new Size(1000, Height),
            TextFormatFlags.NoPadding).Width;
        var glyphW = FolderIcon ? 16 : 0;
        var gap = FolderIcon ? GlyphGap : 0;
        var contentW = glyphW + gap + textW;
        var x = Math.Max(4, (textRight - contentW) / 2);

        if (FolderIcon)
        {
            var box = new RectangleF(x, (Height - 12f) / 2f, glyphW - 2f, 12f);
            DrawFolder(g, box, fore);
            x += glyphW + gap;
        }

        TextRenderer.DrawText(g, Text, Font, new Rectangle(x, 0, textW + 4, Height), fore,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

        if (HasCaretZone)
        {
            TextRenderer.DrawText(g, CaretUp ? "\uE70E" : "\uE70D", GlyphFont,
                new Rectangle(textRight, 0, caretZone, Height),
                Light ? Color.FromArgb(95, 99, 104) : Color.White,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }

        if (Busy)
        {
            // 抓取中：▾ 右上角一颗黄点。抽屉里也有文字说明，这个点只负责「一眼能看出还在跑」。
            using var dot = new SolidBrush(Color.FromArgb(255, 202, 40));
            g.FillEllipse(dot, Width - 12, 5, 6, 6);
        }

        if (Focused)
        {
            var inner = new Rectangle(2, 2, Width - 5, Height - 5);
            using var fp = Rounded(inner, 6);
            using var pen = new Pen(Light ? Color.FromArgb(120, 26, 115, 232) : Color.FromArgb(140, 255, 255, 255), 1f)
                { DashStyle = DashStyle.Dot };
            g.DrawPath(pen, fp);
        }
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    /// <summary>矢量文件夹：上沿左侧折出一个标签片，其余是个圆角矩形轮廓。</summary>
    static void DrawFolder(Graphics g, RectangleF r, Color color)
    {
        using var pen = new Pen(color, 1.4f)
        {
            LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round,
        };
        var tabTop = r.Y + 0.8f;
        var shoulder = r.Y + 3.2f;
        using var path = new GraphicsPath();
        path.AddLines(
        [
            new PointF(r.X + 0.7f, r.Bottom - 0.8f),
            new PointF(r.X + 0.7f, shoulder),
            new PointF(r.X + 1.9f, tabTop),
            new PointF(r.X + 5.8f, tabTop),
            new PointF(r.X + 7.1f, shoulder),
            new PointF(r.Right - 0.7f, shoulder),
            new PointF(r.Right - 0.7f, r.Bottom - 0.8f),
        ]);
        path.CloseFigure();
        g.DrawPath(pen, path);
    }

    static GraphicsPath Rounded(Rectangle r, float radius)
    {
        var p = new GraphicsPath();
        var d = radius * 2f;
        if (d <= 0.2f) { p.AddRectangle(r); return p; }
        p.AddArc(r.X, r.Y, d, d, 180f, 90f);
        p.AddArc(r.Right - d, r.Y, d, d, 270f, 90f);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0f, 90f);
        p.AddArc(r.X, r.Bottom - d, d, d, 90f, 90f);
        p.CloseFigure();
        return p;
    }
}

/// <summary>
/// 「一键分析」复合按钮：左边主区点了直接分析（一次点击，不牺牲最高频动作），
/// 右边 ▾ 区点了展开动作抽屉。<see cref="PillButton.Busy"/> 时 ▾ 上点一颗黄点，
/// 表示后台站点脚本正在抓 —— 原来那份状态是写在被收掉的胶囊按钮上的。
/// </summary>
internal sealed class AnalyzeSplitButton : PillButton
{
    /// <summary>▾ 区宽度。</summary>
    internal const int MenuZoneWidth = 28;

    internal AnalyzeSplitButton()
    {
        Size = new Size(136, 34);
        SplitWidth = MenuZoneWidth;
    }

    internal void SetBusy(bool busy)
    {
        if (Busy == busy) return;
        Busy = busy;
        Invalidate();
    }
}
