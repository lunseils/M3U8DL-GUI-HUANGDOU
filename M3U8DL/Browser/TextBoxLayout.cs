using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace M3U8DL.Browser;

/// <summary>
/// 地址栏输入框的文字垂直居中（<see cref="PlaceholderBox"/> + <c>EM_SETRECT</c>）。
/// <para>
/// 为什么不用单行 TextBox：单行框的高度由字体算死（Microsoft YaHei UI 10pt ≈ 23px），
/// 塞进 34px 的胶囊只能贴在上沿 —— 文字偏高、下半截点了不聚焦、行高一紧还会裁掉字脚。
/// 改成多行 TextBox 填满胶囊，再把「排版矩形」收缩到刚好一行并整体下移，
/// 就能做到整条胶囊都能点、文字视觉正中、光标高度正常。
/// </para>
/// <para>
/// <b>为什么不能简单写 <c>(高 - Font.Height) / 2</c></b>：那样居中的是「行盒」，
/// 行盒 = 上伸部 + 下伸部，YaHei 的下伸部里有一截是 CJK 用不到的空隙，
/// 于是行盒居中了、字却整体偏高（实测 4px）。这里改用 GDI 的 TEXTMETRIC 拿到
/// 行高与上伸部，直接<b>按基线定位</b>：把基线放在「中线 + 0.30em」处，
/// 中英文混排（含 g/y/p 这类下伸字母）的墨迹中心都落在控件中线上。
/// </para>
/// </summary>
internal static class TextBoxLayout
{
    const int EM_SETRECT = 0xB3;

    /// <summary>基线下移量（em 的倍数）。实测值：CJK 与拉丁字母混排时两者墨迹中心都落在中线。</summary>
    const float BaselineShift = 0.30f;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct TEXTMETRIC
    {
        public int tmHeight, tmAscent, tmDescent, tmInternalLeading, tmExternalLeading;
        public int tmAveCharWidth, tmMaxCharWidth, tmWeight, tmOverhang;
        public int tmDigitizedAspectX, tmDigitizedAspectY;
        public char tmFirstChar, tmLastChar, tmDefaultChar, tmBreakChar;
        public byte tmItalic, tmUnderlined, tmStruckOut, tmPitchAndFamily, tmCharSet;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, ref RECT lParam);

    [DllImport("gdi32.dll")]
    static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool DeleteObject(IntPtr obj);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetTextMetricsW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetTextMetrics(IntPtr hdc, out TEXTMETRIC tm);

    /// <summary>行高与上伸部（像素）。按字体缓存 —— 每次布局都建 HDC 太亏。</summary>
    static readonly Dictionary<(string, int), (int LineHeight, int Ascent)> MetricCache = [];

    /// <summary>
    /// 取 GDI 的 (行高, 上伸部)。EDIT 控件自己排版用的就是这套数据，
    /// 用它算出来的位置和控件内文字的实际基线在同一坐标系里。
    /// </summary>
    static (int LineHeight, int Ascent) Metrics(Font font)
    {
        var key = (font.FontFamily.Name + "/" + (int)font.Style, font.Height);
        lock (MetricCache)
        {
            if (MetricCache.TryGetValue(key, out var hit)) return hit;
        }
        // 兜底：拿不到度量时按 3/4 em 估上伸部，仍比原来准
        var result = (font.Height, font.Height * 3 / 4);
        try
        {
            using var g = Graphics.FromHwnd(IntPtr.Zero);
            var hdc = g.GetHdc();
            var hfont = font.ToHfont();
            try
            {
                var old = SelectObject(hdc, hfont);
                if (GetTextMetrics(hdc, out var tm) && tm.tmHeight > 0)
                    result = (tm.tmHeight, tm.tmAscent);
                SelectObject(hdc, old);
            }
            finally
            {
                DeleteObject(hfont);
                g.ReleaseHdc(hdc);
            }
        }
        catch { }
        lock (MetricCache) MetricCache[key] = result;
        return result;
    }

    /// <summary>
    /// 单行文字在控件里的排版上边（相对客户区）。控件高度一变就要重算；
    /// 返回值同时给占位提示用，保证「提示」与「已输入地址」共用同一条基线。
    /// </summary>
    internal static int TextTop(Font font, int clientHeight)
    {
        if (clientHeight <= 0) return 0;
        var (lineH, ascent) = Metrics(font);
        // em 用字号换算：YaHei 的 Font.Height 含内部行距，不等于 em
        var em = font.SizeInPoints * 96f / 72f;
        // 向下取整而不是四舍五入：控件高为奇数时在线位置落在 .5 上，Round 会进到下一像素，
        // 墨迹整体低 1px（真机高 29 时实测 +1）。floor 让奇数/偶数高度都居中。
        var top = (int)Math.Floor(clientHeight / 2f + BaselineShift * em - ascent);
        return Math.Clamp(top, 0, Math.Max(0, clientHeight - lineH));
    }

    /// <summary>让多行 TextBox 的文字在控件里垂直居中；尺寸、字体变化后自动重算。</summary>
    /// <param name="sidePad">左右各留多少像素，避免首字贴在边框上。</param>
    public static void CenterVertically(TextBox box, int sidePad = 4)
    {
        void Apply()
        {
            try
            {
                var w = box.ClientSize.Width;
                var h = box.ClientSize.Height;
                if (w <= 0 || h <= 0) return;
                var (lineH, _) = Metrics(box.Font);
                var top = TextTop(box.Font, h);
                var rc = new RECT
                {
                    Left = sidePad,
                    Top = top,
                    Right = Math.Max(sidePad + 2, w - sidePad),
                    // 比行高多留 2px：正好一行不会滚动，光标也不会顶出框外
                    Bottom = Math.Min(h, top + lineH + 2),
                };
                SendMessage(box.Handle, EM_SETRECT, IntPtr.Zero, ref rc);
                box.Invalidate();
            }
            catch { }
        }
        if (box.IsHandleCreated) Apply();
        else box.HandleCreated += (_, _) => Apply();
        box.SizeChanged += (_, _) => Apply();
        box.FontChanged += (_, _) => Apply();
    }
}

/// <summary>
/// 自带占位提示的多行 TextBox。
/// <para>
/// 为什么不用一个盖在上面的 Label：Label 和 EDIT 各自算一遍垂直位置，
/// 字体度量只要有一点不同，提示就比真文字高/低几个像素（实测 4px），
/// 用户看到的就是「点进去输入后字跳了一下、而且没居中」。这里在 EDIT 自己的 WM_PAINT 里、
/// 用同一个排版矩形把提示画上去，两条路径共用一条基线，不会错位。
/// </para>
/// <para>
/// 多行 EDIT 不认 <c>EM_SETCUEBANNER</c>（那条消息只对单行框有效），所以只能自绘。
/// </para>
/// </summary>
internal sealed class PlaceholderBox : TextBox
{
    const int WM_PAINT = 0x000F;

    /// <summary>空且未聚焦时显示的灰色引导文字。</summary>
    internal string Placeholder = "";
    internal Color PlaceholderColor = Color.FromArgb(128, 134, 139);
    /// <summary>左右内缩，必须和 <see cref="TextBoxLayout.CenterVertically"/> 的 sidePad 一致。</summary>
    internal int SidePad = 3;

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg != WM_PAINT) return;
        if (Placeholder.Length == 0 || TextLength > 0 || Focused || !IsHandleCreated) return;
        try
        {
            var top = TextBoxLayout.TextTop(Font, ClientSize.Height);
            using var g = Graphics.FromHwnd(Handle);
            TextRenderer.DrawText(g, Placeholder, Font, new Point(SidePad, top), PlaceholderColor,
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }
        catch { /* 画提示失败不影响输入 */ }
    }
}
