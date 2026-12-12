using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace M3U8DL.Tests;

/// <summary>
/// 地址栏胶囊的像素级探针：把 BrowserPage 里那一套「外框 + Padding + RoundPanel + 停靠子控件」
/// 原样搭一遍，真窗口截图，输出
///   1) 左上角字符画（查圆角重影：一条直角边 + 一条弧线叠在一起 = 脏）；
///   2) 空态（占位提示）与已输入态两段文字的墨迹范围，和胶囊中线对比（查垂直居中）。
/// <para>
/// 存在的理由：这两个问题都只能在像素上看出来，靠发布 47MB 主程序反复试太慢。
/// </para>
/// </summary>
internal static class RoundProbe
{
    public static void Run(string? outDir)
    {
        outDir ??= Path.Combine(Path.GetTempPath(), "roundprobe");
        Directory.CreateDirectory(outDir);

        var bar = new Panel { Size = new Size(640, 58), BackColor = Color.White };
        var host = new Panel
        {
            Dock = DockStyle.Fill, BackColor = Color.White,
            Padding = new Padding(2, 11, 6, 13),
        };
        var omni = new M3U8DL.Browser.RoundPanel
        {
            Dock = DockStyle.Fill, Radius = 12, Surface = Color.White,
            Padding = new Padding(12, 2, 12, 2),
        };
        var lockGlyph = new Label
        {
            Text = "锁", Dock = DockStyle.Left, Width = 22,
            TextAlign = ContentAlignment.MiddleCenter, BackColor = Color.White,
            Font = new Font("Microsoft YaHei UI", 9F), ForeColor = Color.FromArgb(95, 99, 104),
        };
        var box = new M3U8DL.Browser.PlaceholderBox
        {
            Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, Multiline = true,
            WordWrap = false, ScrollBars = ScrollBars.None,
            Font = new Font("Microsoft YaHei UI", 10F), BackColor = Color.White,
            ForeColor = Color.FromArgb(32, 33, 36),
            Placeholder = "输入网址，回车打开",
        };
        omni.Controls.Add(box);
        omni.Controls.Add(lockGlyph);
        host.Controls.Add(omni);
        bar.Controls.Add(host);
        // 窗体激活时 WinForms 会把焦点丢给第一个 TabStop 控件；输入框一拿到焦点
        // 占位提示就按设计隐藏，探针也就量不到它了 —— 这里关掉自动聚焦。
        box.TabStop = false;

        using var f = new Form
        {
            FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual,
            Location = new Point(80, 80), Size = new Size(640, 58), ShowInTaskbar = false,
        };
        f.Controls.Add(bar);
        f.Show();
        Application.DoEvents();
        Thread.Sleep(400);
        Application.DoEvents();

        M3U8DL.Browser.TextBoxLayout.CenterVertically(box, box.SidePad);

        using var empty = Capture(f);
        empty.Save(Path.Combine(outDir, "probe_empty.png"), ImageFormat.Png);
        Report("空态（占位提示）", empty, outDir);

        box.Text = "https://github.com/";
        M3U8DL.Browser.TextBoxLayout.CenterVertically(box, box.SidePad);
        Application.DoEvents();
        Thread.Sleep(300);
        Application.DoEvents();

        using var typed = Capture(f);
        typed.Save(Path.Combine(outDir, "probe_typed.png"), ImageFormat.Png);
        Report("已输入地址", typed, outDir);

        // 聚焦态：2px 蓝框必须完整落在控件内部（不能有一条边被控件边界裁掉半像素）
        omni.Highlight = true;
        omni.Invalidate();
        Application.DoEvents();
        Thread.Sleep(250);
        Application.DoEvents();
        using var focused = Capture(f);
        focused.Save(Path.Combine(outDir, "probe_focus.png"), ImageFormat.Png);
        Console.WriteLine("=== 聚焦态左边框（x=0..6，y=20..34）===");
        for (var y = 20; y <= 34; y++)
        {
            var line = new System.Text.StringBuilder(y.ToString().PadLeft(3)).Append(' ');
            for (var x = 0; x <= 6; x++)
            {
                var c = focused.GetPixel(x, y);
                line.Append(c.B > 180 && c.B - c.R > 60 ? 'B' : c.R switch
                {
                    > 250 when c.G > 250 => '.',
                    < 150 => '#',
                    < 215 => 'O',
                    < 240 => '+',
                    _ => '-',
                });
            }
            Console.WriteLine(line.ToString());
        }

        Console.WriteLine($"字号度量：Font.Height={box.Font.Height} " +
                          $"TextTop={M3U8DL.Browser.TextBoxLayout.TextTop(box.Font, box.ClientSize.Height)} " +
                          $"输入框高={box.ClientSize.Height}");
        f.Close();
    }

    static Bitmap Capture(Form f)
    {
        var bmp = new Bitmap(f.Width, f.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.CopyFromScreen(f.Location, Point.Empty, f.Size);
        return bmp;
    }

    static void Report(string label, Bitmap bmp, string outDir)
    {
        // 胶囊上下边框：沿 x=500 竖扫，灰线（非白）
        int top = -1, bottom = -1;
        for (var y = 0; y < bmp.Height; y++)
        {
            var c = bmp.GetPixel(500, y);
            if (c.R > 250 && c.G > 250 && c.B > 250) continue;
            if (top < 0) top = y;
            bottom = y;
        }
        // 墨迹：跳过锁图标（14..36），只统计文字区
        var ink = new List<int>();
        for (var y = top + 1; y < bottom; y++)
        {
            var hit = false;
            for (var x = 45; x < 420 && !hit; x++)
            {
                var c = bmp.GetPixel(x, y);
                if ((c.R + c.G + c.B) / 3 < 165) hit = true;
            }
            if (hit) ink.Add(y);
        }

        var capsuleMid = (top + bottom) / 2.0;
        var inkMid = ink.Count > 0 ? (ink[0] + ink[^1]) / 2.0 : double.NaN;
        Console.WriteLine($"[{label}] 胶囊 {top}..{bottom} 中线 {capsuleMid} · 墨迹 " +
                          $"{(ink.Count > 0 ? $"{ink[0]}..{ink[^1]}" : "无")} 中线 {inkMid} " +
                          $"· 偏差 {inkMid - capsuleMid:+0.0;-0.0}");

        Console.WriteLine("=== 左上角（. 白 / - + O 抗锯齿 / # 深色）===");
        var sb = new System.Text.StringBuilder();
        for (var y = 6; y < 40; y++)
        {
            sb.Clear();
            sb.Append(y.ToString().PadLeft(3)).Append(' ');
            for (var x = 0; x < 46; x++)
            {
                var c = bmp.GetPixel(x, y);
                sb.Append(c.R switch
                {
                    > 250 when c.G > 250 => '.',
                    < 150 => '#',
                    < 215 => 'O',
                    < 240 => '+',
                    _ => '-',
                });
            }
            Console.WriteLine(sb.ToString());
        }
    }
}
