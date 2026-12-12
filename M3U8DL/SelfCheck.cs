using System.ComponentModel;
using System.Text;

namespace M3U8DL;

/// <summary>
/// 隐藏自检：<c>M3U8DL.exe --selfcheck-grid:&lt;日志路径&gt;</c>
/// <para>
/// 存在的唯一理由是排查「单文件发布后 DataGridView 报 FileNotFoundException:
/// System.ObjectModel」这类只在打包产物里出现的故障 —— 源码态跑测试永远碰不到，
/// 必须让真实的单文件包自己复现一次。正常启动完全不受影响。
/// </para>
/// <para>
/// 自检做的事：按结果表的真实列型建一个 DataGridView，塞一行数据，
/// 然后逐格走一遍「取值 → 格式化」的路径（报错就出在这里），把每一步结果写进日志。
/// </para>
/// </summary>
internal static class SelfCheck
{
    const string Switch = "--selfcheck-grid:";

    /// <summary>命中自检开关就执行并返回 true，调用方据此退出。</summary>
    public static bool TryRun(string[] args)
    {
        var arg = args.FirstOrDefault(a =>
            a.StartsWith(Switch, StringComparison.OrdinalIgnoreCase));
        if (arg is null) return false;

        var path = arg[Switch.Length..].Trim().Trim('"');
        if (path.Length == 0) path = Path.Combine(Path.GetTempPath(), "m3u8dl_selfcheck.log");

        try { Run(path); }
        catch (Exception ex) { Append(path, "[致命] " + ex); }
        return true;
    }

    static void Append(string path, string line)
    {
        try { File.AppendAllText(path, line + Environment.NewLine, Encoding.UTF8); }
        catch { /* 自检写不了日志就算了，不能让诊断本身变成故障 */ }
    }

    static void Run(string path)
    {
        try { File.Delete(path); } catch { }
        Append(path, $"M3U8DL 自检 · {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        Append(path, $"运行目录 {AppContext.BaseDirectory}");
        Append(path, $"单文件模式 {(!string.IsNullOrEmpty(Environment.ProcessPath) ? "是" : "未知")}");

        // 1) 直接探 TypeDescriptor —— 崩溃栈里最先倒下的就是它
        try
        {
            var conv = TypeDescriptor.GetConverter(typeof(bool));
            Append(path, $"[OK] TypeDescriptor.GetConverter(bool) = {conv.GetType().Name}");
        }
        catch (Exception ex) { Append(path, "[失败] TypeDescriptor.GetConverter(bool)： " + ex); }

        // TypeDescriptor 内部是按「名字」加载的，与静态绑定不是同一条路，必须单独验
        try
        {
            var a = System.Reflection.Assembly.Load(new System.Reflection.AssemblyName("System.ObjectModel"));
            Append(path, $"[OK] Assembly.Load(\"System.ObjectModel\") = {a.GetName().Name} {a.GetName().Version}");
        }
        catch (Exception ex) { Append(path, "[失败] Assembly.Load(System.ObjectModel)： " + ex.GetType().Name + " " + ex.Message); }

        try
        {
            var tpa = (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string ?? "");
            var hits = tpa.Split(Path.PathSeparator)
                .Where(x => x.Contains("ObjectModel", StringComparison.OrdinalIgnoreCase)).ToList();
            Append(path, $"[信息] TPA 共 {tpa.Split(Path.PathSeparator).Length} 项 · 含 ObjectModel：{(hits.Count == 0 ? "无" : string.Join(" | ", hits))}");
        }
        catch (Exception ex) { Append(path, "[信息] 读 TPA 失败： " + ex.Message); }

        try
        {
            var ps = TypeDescriptor.GetProperties(typeof(Sample));
            Append(path, $"[OK] TypeDescriptor.GetProperties(Sample) = {ps.Count} 个属性");
        }
        catch (Exception ex) { Append(path, "[失败] TypeDescriptor.GetProperties： " + ex); }

        // 2) 真实网格：列型与 BrowserPage 的结果表一致
        using var f = new Form { Width = 1000, Height = 420, ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000) };
        var grid = new DataGridView
        {
            Dock = DockStyle.Fill,
            RowHeadersVisible = false,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
        };
        grid.Columns.Add(new DataGridViewCheckBoxColumn
        {
            HeaderText = "选", Width = 34, TrueValue = true, FalseValue = false,
        });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "名称", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, FillWeight = 100 });
        // 「真实地址」列已从结果表移除（地址改为双击复制），自检表也跟着列型走，
        // 否则这里的体检通过、真实界面却少一列，自检反而给出错误的安全感。
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "来源", Width = 92 });
        f.Controls.Add(grid);
        f.Show();
        Application.DoEvents();

        var row = grid.Rows[grid.Rows.Add(true, "我的美艳岳母 第01集", "网络 · 主清单")];
        row.Tag = new Sample();
        Application.DoEvents();
        Append(path, $"[OK] 结果表建行成功，共 {grid.Rows.Count} 行 / {grid.Columns.Count} 列");

        // 3) 逐格强制格式化：DataGridViewCell.get_ValueTypeConverter 就在这条路径上
        foreach (DataGridViewRow r in grid.Rows)
        {
            foreach (DataGridViewCell cell in r.Cells)
            {
                try
                {
                    // FormattedValue 内部走 Cell.GetFormattedValue + 类型转换器，与报错路径一致
                    var text = cell.FormattedValue;
                    Append(path, $"[OK] 第{r.Index}行 {grid.Columns[cell.ColumnIndex].HeaderText}：值 {cell.Value} → 「{text}」");
                }
                catch (Exception ex)
                {
                    Append(path, $"[失败] 第{r.Index}行 {grid.Columns[cell.ColumnIndex].HeaderText}： {ex.GetType().Name}: {ex.Message}");
                }
            }
        }

        // 4) 走一次真正的绘制（用户看到的对话框就来自绘制时的格式化失败）
        try
        {
            using var bmp = new Bitmap(Math.Max(1, grid.Width), Math.Max(1, grid.Height));
            grid.DrawToBitmap(bmp, new Rectangle(0, 0, grid.Width, grid.Height));
            Append(path, "[OK] 网格绘制完成（DrawToBitmap）");
        }
        catch (Exception ex) { Append(path, "[失败] 网格绘制： " + ex); }

        f.Close();
        Append(path, "自检结束");
    }

    sealed class Sample
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
    }
}
