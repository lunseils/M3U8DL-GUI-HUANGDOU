using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace M3U8DL.Browser;

/// <summary>
/// 圆角容器（地址栏胶囊、抽屉底板）。
/// <para>
/// WinForms 的 Panel 只能画直角矩形；想做出 Edge 那种胶囊地址栏，
/// 必须自己接管背景绘制：<c>OnPaintBackground</c> 留空后只填圆角路径，
/// 四个角留下父容器的底色，看起来就是真正的圆角。
/// </para>
/// <para>
/// 画法上有两条必须遵守的细节，否则圆角一定「脏」：
/// 1. 每帧先用父底色铺满<b>整个</b>控件矩形（含 Padding 带）。圆角路径以外没人画，
///    不清这一层就会留下上一帧/上一个尺寸的残留像素；
/// 2. 描边必须落在像素中心（路径向里缩 0.5px）。落在整数坐标上时线条跨在控件边界上，
///    外侧那一半被裁掉 —— 直线段发虚、弧线在切点处断开，四角出现「直角 + 弧线」的重影。
/// </para>
/// </summary>
internal sealed class RoundPanel : Panel
{
    public RoundPanel()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    /// <summary>圆角半径；地址栏传高度的一半即为胶囊。</summary>
    internal int Radius = 16;
    internal Color Surface = Color.White;
    /// <summary>描边色。默认比「浅灰」再深一点：纯白底 + 极浅描边在 96DPI 下几乎看不见，
    /// 地址栏会变成一片白，用户根本认不出那是一条输入框。</summary>
    internal Color BorderColor = Color.FromArgb(206, 211, 219);
    /// <summary>聚焦态：描边变蓝并加粗 1px（不加粗会看不出变化）。</summary>
    internal bool Highlight;

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        // 故意不调 base：底色由 OnPaint 的圆角路径负责，否则四个角会先被刷成方块白
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.Half;

        // 1) 整块清底。用 Width/Height 而不是 ClientRectangle —— 后者在带 Padding 的
        //    容器上是内缩的，圆角与边框都在这条内缩带里，不擦就留残影。
        using (var back = new SolidBrush(Parent?.BackColor ?? Color.White))
            g.FillRectangle(back, 0, 0, Width, Height);

        if (Width <= 2 || Height <= 2) return;

        // 2) 轮廓固定缩进 0.5px：抗锯齿填充的边界正好压在像素中心，四角过渡干净；
        //    描边也画在这条路径上，既不压到控件外面，也不会被裁掉一半。
        var outline = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
        var radius = Math.Max(0f, Math.Min(Radius, Math.Min(outline.Width, outline.Height) / 2f));
        using var shape = Rounded(outline, radius);

        if (Surface.A > 0)
        {
            using var brush = new SolidBrush(Surface);
            g.FillPath(brush, shape);
        }

        // 3) 描边：普通 1px；聚焦 2px。2px 时把路径再往里收 0.5px，
        //    否则外侧半个像素同样会被控件边界裁掉（表现为上边框比下边框细）。
        if (Highlight)
        {
            var inner = RectangleF.Inflate(outline, -0.5f, -0.5f);
            using var focusPath = Rounded(inner, Math.Max(0f, radius - 0.5f));
            using var pen = new Pen(Color.FromArgb(26, 115, 232), 2f);
            g.DrawPath(pen, focusPath);
        }
        else
        {
            using var pen = new Pen(BorderColor, 1f);
            g.DrawPath(pen, shape);
        }
    }

    static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        if (radius <= 0.1f)
        {
            p.AddRectangle(r);
            return p;
        }
        var d = radius * 2f;
        // AddArc 会自动从当前点连一条直线到弧的起点，四段弧 + 四条直边就闭合了整个轮廓
        p.AddArc(r.X, r.Y, d, d, 180f, 90f);
        p.AddArc(r.Right - d, r.Y, d, d, 270f, 90f);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0f, 90f);
        p.AddArc(r.X, r.Bottom - d, d, d, 90f, 90f);
        p.CloseFigure();
        return p;
    }
}
