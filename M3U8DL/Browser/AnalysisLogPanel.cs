using System.Drawing;
using System.Windows.Forms;

namespace M3U8DL.Browser;

/// <summary>
/// 内置浏览器窗口底部的分析日志面板：按级别筛选、自动滚动、复制 / 导出 / 清空 / 收起。
/// 只负责展示，日志的写入与有界存储都在 AnalysisLog 里。
/// </summary>
internal sealed class AnalysisLogPanel : Panel
{
    const int ExpandedHeight = 220;
    const int CollapsedHeight = 34;
    /// <summary>
    /// 文本框里最多保留的行数。超过就从头裁掉一批。
    /// <para>
    /// 旧实现是「每写 200 条 <c>Reload()</c> 一次」—— 清空 + 把 2000 条全部重写一遍，
    /// 每条都是一次 <c>AppendText</c> + 两次设置颜色。整部剧分析下来要重建十几次、几万次追加，
    /// 日志面板正好在分析最忙的时候抢 UI 线程，表现为「抓完最后几集界面发顿」。
    /// 现在改成只裁头部（一次 EM_REPLACESEL），代价与总行数无关。
    /// </para>
    /// </summary>
    const int MaxLines = 1500;
    /// <summary>裁剪后保留的行数（留四分之一余量，避免刚裁完又马上裁）。</summary>
    const int KeepLines = MaxLines * 3 / 4;
    static readonly LogLevel[] Levels = [LogLevel.Debug, LogLevel.Info, LogLevel.Hit, LogLevel.Warn, LogLevel.Error];

    readonly AnalysisLog _log;
    readonly RichTextBox _box = new()
    {
        Dock = DockStyle.Fill,
        ReadOnly = true,
        Multiline = true,
        WordWrap = false,
        ScrollBars = RichTextBoxScrollBars.Both,
        BackColor = Color.FromArgb(18, 22, 28),
        ForeColor = Color.FromArgb(207, 216, 230),
        Font = new Font("Consolas", 9F),
        BorderStyle = BorderStyle.None,
    };
    /// <summary>
    /// 条数标签。<b>定宽、不 AutoSize</b>：它在 FlowLayoutPanel 里，AutoSize 的 Label 每次改文本
    /// 都要重新测量并让父容器重排一遍 —— 日志高频时（嗅探每条命中都会写一条）会一直抖。
    /// 定宽后改文本只重绘自己。
    /// </summary>
    readonly Label _count = new() { AutoSize = false, Width = 84, Height = 20,
                                    TextAlign = ContentAlignment.MiddleLeft,
                                    ForeColor = Color.FromArgb(150, 163, 184),
                                    Font = new Font("Microsoft YaHei UI", 9F) };
    readonly ComboBox _filter = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 104,
                                        Font = new Font("Microsoft YaHei UI", 9F) };
    readonly Button _toggle;
    /// <summary>深色标题栏容器：右侧留给宿主挂一小块状态文字（见 <see cref="AttachHeaderControl"/>）。</summary>
    Panel _head = null!;
    LogLevel _min = LogLevel.Debug;
    /// <summary>
    /// 只显示「关键信息」（<see cref="AnalysisLogEntry.UserVisible"/>）。
    /// <para>
    /// 需求：界面日志只显示关键信息，详细过程交给 MCP 的 <c>get_log</c>。
    /// 默认开启；下拉框选「全部」或具体级别时关闭，便于现场排障。
    /// </para>
    /// </summary>
    bool _keyOnly = true;
    /// <summary>文本框里当前的行数（用于判断什么时候裁头部；不依赖 Text.Lines，那个要拷整串）。</summary>
    int _lines;

    public AnalysisLogPanel(AnalysisLog log)
    {
        _log = log;
        Dock = DockStyle.Bottom;
        Height = ExpandedHeight;
        BackColor = Color.FromArgb(24, 28, 36);
        _toggle = Small("收起", 52, Toggle);
        BuildUi();
        Reload();
    }

    void BuildUi()
    {
        // Fill 先加、Top 后加：Top 先占位，Fill 只占剩余空间（与 BrowserForm 主布局一致）
        Controls.Add(_box);

        var head = new Panel
        {
            Dock = DockStyle.Top, Height = CollapsedHeight,
            BackColor = Color.FromArgb(32, 38, 48),
            Padding = new Padding(8, 5, 8, 5),
        };
        _head = head;
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, AutoSize = false };
        flow.Controls.Add(new Label { Text = "分析日志", AutoSize = true,
                                      ForeColor = Color.FromArgb(230, 236, 245),
                                      Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold),
                                      Padding = new Padding(0, 4, 8, 0) });
        flow.Controls.Add(_count);
        flow.Controls.Add(new Label { Text = "  筛选", AutoSize = true,
                                      ForeColor = Color.FromArgb(150, 163, 184),
                                      Font = new Font("Microsoft YaHei UI", 9F),
                                      Padding = new Padding(0, 4, 4, 0) });
        _filter.Items.AddRange(["关键信息", "全部日志", "信息以上", "命中以上", "警告以上", "仅错误"]);
        _filter.SelectedIndex = 0;
        _filter.SelectedIndexChanged += (_, _) =>
        {
            // 第 0 项是「关键信息」：不按级别筛，只看标记过的节点与警告/错误。
            _keyOnly = _filter.SelectedIndex <= 0;
            _min = _keyOnly ? LogLevel.Debug : Levels[Math.Clamp(_filter.SelectedIndex - 1, 0, Levels.Length - 1)];
            Reload();
        };
        flow.Controls.Add(_filter);
        flow.Controls.Add(Small("复制", 52, Copy));
        flow.Controls.Add(Small("导出", 52, Export));
        flow.Controls.Add(Small("清空", 52, Clear));
        flow.Controls.Add(_toggle);
        head.Controls.Add(flow);
        Controls.Add(head);
    }

    /// <summary>
    /// 往标题栏右端挂一个小控件（浏览器页用它显示状态文字）。
    /// <para>
    /// 先加的 <c>flow</c> 是 Dock=Fill、后加的这个才是 Dock=Right：WinForms 按「后加先停靠」
    /// 处理，所以右端控件先占位，左侧那排按钮只吃剩下的宽度，不会被盖住。
    /// </para>
    /// </summary>
    public void AttachHeaderControl(Control c)
    {
        c.Dock = DockStyle.Right;
        _head.Controls.Add(c);
    }

    static Button Small(string text, int width, Action onClick)
    {
        var b = new Button
        {
            Text = text, Size = new Size(width, 24), FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(48, 55, 68), ForeColor = Color.FromArgb(228, 235, 245),
            Font = new Font("Microsoft YaHei UI", 9F), Cursor = Cursors.Hand,
            Margin = new Padding(3, 0, 3, 0),
        };
        b.FlatAppearance.BorderColor = Color.FromArgb(75, 85, 101);
        b.Click += (_, _) => onClick();
        return b;
    }

    static Color ColorFor(LogLevel level) => level switch
    {
        LogLevel.Debug => Color.FromArgb(139, 150, 168),
        LogLevel.Hit => Color.FromArgb(110, 231, 168),
        LogLevel.Warn => Color.FromArgb(245, 196, 81),
        LogLevel.Error => Color.FromArgb(255, 123, 123),
        _ => Color.FromArgb(207, 216, 230),
    };

    /// <summary>UI 线程调用：追加一条。用户手动往上翻时不抢滚动条。</summary>
    public void Append(AnalysisLogEntry entry)
    {
        if (IsDisposed || !_box.IsHandleCreated) return;
        var atBottom = _box.SelectionStart >= _box.TextLength - 12;
        if (entry.Level >= _min && (!_keyOnly || entry.UserVisible))
        {
            Write(entry);
            if (atBottom) ScrollBottom();
            if (_lines > MaxLines) TrimHead();
        }
        _count.Text = $"{_log.Count} 条";
    }

    /// <summary>
    /// 从头部删掉多余的行，只留最近 <see cref="KeepLines"/> 行。
    /// 一次 <c>EM_REPLACESEL</c> 完成，开销与总行数无关；旧实现是「清空 + 全量重写」。
    /// </summary>
    void TrimHead()
    {
        var drop = _lines - KeepLines;
        if (drop <= 0) return;
        var cut = _box.GetFirstCharIndexFromLine(drop);
        if (cut <= 0) { _lines = CountLines(); return; }
        // ReadOnly 会拦住 EM_REPLACESEL，裁剪期间临时放开
        var ro = _box.ReadOnly;
        _box.ReadOnly = false;
        try
        {
            _box.Select(0, cut);
            _box.SelectedText = "";
        }
        finally { _box.ReadOnly = ro; }
        _lines -= drop;
    }

    int CountLines() => Math.Max(0, _box.Lines.Length - 1);

    public void Reload()
    {
        if (IsDisposed) return;
        var snapshot = _log.Snapshot(_min, _keyOnly);
        // 快照可能上千条：一次性拼成整串再赋值，比逐条 AppendText 快一个数量级。
        // 代价是颜色统一（重建只在切换筛选时发生，可接受）；实时追加仍然按级别上色。
        _box.Clear();
        var sb = new System.Text.StringBuilder(snapshot.Count * 80);
        foreach (var e in snapshot) sb.Append(e.Line).Append('\n');
        _box.SelectionColor = _box.ForeColor;
        _box.Text = sb.ToString();
        _lines = snapshot.Count;
        _count.Text = $"{_log.Count} 条";
        ScrollBottom();
    }

    void Write(AnalysisLogEntry e)
    {
        _box.SelectionStart = _box.TextLength;
        _box.SelectionColor = ColorFor(e.Level);
        _box.AppendText(e.Line + "\n");
        _box.SelectionColor = _box.ForeColor;
        _lines++;
    }

    void ScrollBottom()
    {
        _box.SelectionStart = _box.TextLength;
        _box.ScrollToCaret();
    }

    /// <summary>是否处于收起态（只剩工具栏一行）。宿主按比例算高度时要跳过收起态的日志条。</summary>
    public bool IsCollapsed => Height <= CollapsedHeight + 2;

    // ---- 自动化验证用 ----
    /// <summary>文本框里实际的行数（验证「有界裁剪」不会无限增长）。</summary>
    internal int LineCountForTest => _box.Lines.Length;
    /// <summary>当前行数上限（测试与宿主共用同一常量）。</summary>
    internal static int MaxLinesForTest => MaxLines;
    /// <summary>标题栏那一行的高度（收起态就是整个面板的高度）。宿主估算抽屉底边时用同一个值。</summary>
    internal static int HeaderBarHeight => CollapsedHeight;
    /// <summary>
    /// 测试用：切换筛选下拉框的选中项（0=关键信息 1=全部日志 …）。
    /// 等价于用户点下拉框，会走真实的 <c>SelectedIndexChanged</c> → <c>Reload()</c> 路径。
    /// （不用属性是因为 WinForms 分析器要求 Control 上的可写属性配置代码序列化。）
    /// </summary>
    internal void SetFilterForTest(int index)
    {
        if (index >= 0 && index < _filter.Items.Count) _filter.SelectedIndex = index;
    }

    /// <summary>
    /// 由宿主按窗口比例设置高度（本轮需求：各模块固定比例、随窗口等比缩放）。
    /// 收起状态下不接受，避免「用户刚收起又被拉伸回去」。
    /// </summary>
    public void FitHeight(int height)
    {
        if (IsDisposed || IsCollapsed) return;
        var h = Math.Max(CollapsedHeight, height);
        if (Height != h) Height = h;
    }

    void Toggle() => SetCollapsed(!IsCollapsed);

    /// <summary>
    /// 直接设定收起 / 展开。给「设置 → 内置浏览器 → 日志栏默认收起」用：
    /// 创建面板时按设置定初态，改设置时也能立刻套到当前面板，不必重启。
    /// <para>
    /// 与当前状态相同时什么都不做 —— 免得用户在设置里点一下就把手动拉开的日志条又收回去。
    /// </para>
    /// </summary>
    public void SetCollapsed(bool collapse)
    {
        if (IsDisposed || IsCollapsed == collapse) return;
        Height = collapse ? CollapsedHeight : ExpandedHeight;
        _toggle.Text = collapse ? "展开" : "收起";
        if (!collapse) ScrollBottom();
        // 展开 / 收起后让宿主重算一次比例（展开高度由宿主的比例决定，不再固定 220）
        Requested?.Invoke();
    }

    /// <summary>展开 / 收起后通知宿主重新按比例布局。</summary>
    public event Action? Requested;

    void Copy()
    {
        try { Clipboard.SetText(_box.Text); }
        catch (Exception ex) { MessageBox.Show(this, "复制失败：" + ex.Message, "分析日志", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    void Export()
    {
        using var dlg = new SaveFileDialog
        {
            Filter = "日志文件 (*.log)|*.log|文本文件 (*.txt)|*.txt",
            FileName = $"m3u8dl-分析日志-{DateTime.Now:yyyyMMdd-HHmmss}.log",
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try { _log.Export(dlg.FileName, _min, _keyOnly); }
        catch (Exception ex) { MessageBox.Show(this, "导出失败：" + ex.Message, "分析日志", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    void Clear()
    {
        _log.Clear();
        _box.Clear();
        _lines = 0;
        _count.Text = "0 条";
    }
}
