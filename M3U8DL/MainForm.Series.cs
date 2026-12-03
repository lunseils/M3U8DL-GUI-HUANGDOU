using System.Drawing;
using System.Text;
using System.Text.RegularExpressions;

namespace M3U8DL;

/// <summary>
/// 左栏「剧集队列」模块：把右侧下载队列按<b>剧名</b>归组 —— 同一部剧的 20~30 集只占一行。
/// <para>
/// 为什么要它：短剧站一次推几十集，右侧表格被「剧名 第NN集」刷满，想「把这部剧整个撤掉」
/// 只能逐行框选，正在下载的那条还常常漏掉。这里按剧名收口：选中一行点删除，
/// 这部剧在队列里的<em>所有</em>任务（含下载中 / 排队中）一次性清掉。
/// </para>
/// <para>
/// 分组键不是「任务名完全相等」而是「去掉集号后的剧名」：队列本身不允许同名任务重复入队
/// （插件推送按名判重、地址指纹判重），完全同名的两行几乎不会出现；真正需要归组的是
/// 「剧名 第01集 … 剧名 第20集」这种一剧多集。认不出集号的名字（比如手动输入的
/// 「某某合集」）自成一组，仍然可以在这里整组删除，行为一致。
/// </para>
/// </summary>
internal sealed partial class MainForm : Form
{
    // ============================================================
    // 控件
    // ============================================================
    readonly DataGridView seriesGrid = new SeriesGrid();
    readonly Panel seriesEmpty = MakeEmptyState("暂无剧集", "队列里的任务会按剧名自动归组");
    /// <summary>卡片头右侧的「N 部」计数，与队列区的「N 条」呼应。</summary>
    readonly Label seriesCount = new()
    {
        Text = "0 部", AutoSize = false, Width = 48, Height = 20,
        TextAlign = ContentAlignment.MiddleRight, ForeColor = Theme.TextMuted,
        Font = Theme.Fonts.Caption, Margin = new Padding(0, 1, 2, 0),
    };
    Button btnSeriesDelete = null!;

    /// <summary>
    /// 上次渲染的分组指纹。速率回写每 200ms 都会走到刷新，指纹没变就别动表格 ——
    /// 重建 Rows 会让选区闪一下、滚动位置也回到顶部。
    /// </summary>
    string seriesSignature = "";

    /// <summary>任务名 → 剧名。同一部剧的几十集重复解析同一个正则，缓存住省事。</summary>
    readonly Dictionary<string, string> seriesTitleCache = new(StringComparer.Ordinal);

    /// <summary>
    /// 剧名 = 任务名去掉末尾的集号标记（第08集 / 第十集 / EP08 / S01E02 / E8）。
    /// 惰性匹配保证取到的是<b>第一个</b>集号之前的部分：「某剧 第08集 备用源」也归到「某剧」。
    /// 认不出来（「某某合集」「第01集」这种名字本身就是全集）就按原名自成一组。
    /// </summary>
    static readonly Regex SeriesTail = new(
        @"^(?<title>.+?)[\s\-_·.]*(?:第\s*(?:\d+(?:\.\d+)?|[零〇一二三四五六七八九十百千]+)\s*[集话期回]|(?:EP?|E)\s*\d{1,4}(?!\d)|S\d{1,2}\s*E\d{1,3}(?!\d))",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // ============================================================
    // 分组
    // ============================================================
    /// <summary>一部剧 = 一行：剧名 + 它在队列里的任务 id / 行号 + 状态计数。</summary>
    sealed class SeriesGroup(string title)
    {
        public string Title { get; } = title;
        public List<int> Ids { get; } = [];
        /// <summary>当前队列下标。只在一次快照内有效（删除任务后会漂移）。</summary>
        public List<int> Rows { get; } = [];
        public int Downloading, Queued, Waiting, Done, Failed, Canceled;
        public int Total => Ids.Count;

        /// <summary>行首配色与一句话状态：下载中 > 排队 > 失败 > 待下载 > 完成。</summary>
        public string Summary =>
            Downloading > 0 ? $"{Downloading} 集下载中"
            : Queued > 0 ? $"{Queued} 集排队中"
            : Failed > 0 ? $"{Failed} 集失败"
            : Waiting > 0 ? $"{Waiting} 集待下载"
            : Done > 0 ? "已完成"
            : "已取消";

        public Color SummaryColor =>
            Downloading > 0 ? Theme.Primary
            : Queued > 0 ? Theme.TextSecondary
            : Failed > 0 ? Theme.Danger
            : Waiting > 0 ? Theme.TextMuted
            : Theme.Done;

        /// <summary>ToolTip 里的明细：共 N 集，各状态各几集（0 的不写）。</summary>
        public string Detail()
        {
            var parts = new List<string> { $"共 {Total} 集" };
            void Add(int n, string label) { if (n > 0) parts.Add($"{label} {n}"); }
            Add(Downloading, "下载中");
            Add(Queued, "排队中");
            Add(Waiting, "待下载");
            Add(Done, "完成");
            Add(Failed, "失败");
            Add(Canceled, "已取消");
            return string.Join(" · ", parts);
        }
    }

    string SeriesTitleOf(string name)
    {
        if (seriesTitleCache.TryGetValue(name, out var cached)) return cached;

        var title = name;
        var m = SeriesTail.Match(name);
        if (m.Success)
        {
            // 集号前的分隔符（空格 / 连字符 / 点）一并剪掉，否则会显示成「某剧 」
            var head = m.Groups["title"].Value.Trim().TrimEnd('-', '_', '·', '.', ' ', '\u3000');
            if (head.Length > 0) title = head;
        }
        // 长跑时不无限长：清一次缓存，后面重新算（正则很便宜）
        if (seriesTitleCache.Count > 4096) seriesTitleCache.Clear();
        seriesTitleCache[name] = title;
        return title;
    }

    /// <summary>按当前队列顺序归组（第一部剧排最前，顺序稳定，不随状态跳动）。</summary>
    List<SeriesGroup> SnapshotSeries()
    {
        var map = new Dictionary<string, SeriesGroup>(StringComparer.OrdinalIgnoreCase);
        var list = new List<SeriesGroup>();
        lock (queueLock)
        {
            for (var i = 0; i < queue.Count; i++)
            {
                var t = queue[i];
                var title = SeriesTitleOf(t.Name);
                if (!map.TryGetValue(title, out var g))
                {
                    g = new SeriesGroup(title);
                    map[title] = g;
                    list.Add(g);
                }
                g.Ids.Add(t.Id);
                g.Rows.Add(i);
                switch (t.Status)
                {
                    case "下载中": g.Downloading++; break;
                    case "排队中": g.Queued++; break;
                    case "完成": g.Done++; break;
                    case "失败": g.Failed++; break;
                    case "已取消": g.Canceled++; break;
                    default: g.Waiting++; break;
                }
            }
        }
        return list;
    }

    // ============================================================
    // 界面
    // ============================================================
    /// <summary>在卡片 body 里搭：表格（Fill）+ 底部删除按钮（Bottom）+ 空态（覆盖层）。</summary>
    void BuildSeriesPanel(Panel body)
    {
        // 表头样式与右侧队列同源：一眼能看出这是同一份数据的另一种看法
        seriesGrid.Dock = DockStyle.Fill;
        seriesGrid.AllowUserToAddRows = false;
        seriesGrid.AllowUserToDeleteRows = false;
        seriesGrid.AllowUserToResizeRows = false;
        seriesGrid.RowHeadersVisible = false;
        seriesGrid.MultiSelect = true;
        seriesGrid.ReadOnly = true;
        seriesGrid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        seriesGrid.BackgroundColor = Color.White;
        seriesGrid.BorderStyle = BorderStyle.None;
        seriesGrid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        seriesGrid.GridColor = Theme.Divider;
        seriesGrid.EnableHeadersVisualStyles = false;
        seriesGrid.ColumnHeadersHeight = 26;
        seriesGrid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        seriesGrid.RowTemplate.Height = 28;
        seriesGrid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Theme.Chrome,
            ForeColor = Theme.TextSecondary,
            Font = Theme.Fonts.Caption,
            SelectionBackColor = Theme.Chrome,
            SelectionForeColor = Theme.TextSecondary,
            Alignment = DataGridViewContentAlignment.MiddleLeft,
            Padding = new Padding(4, 0, 0, 0),
        };
        seriesGrid.DefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Color.White,
            ForeColor = Theme.TextPrimary,
            SelectionBackColor = Theme.AccentSoft,
            SelectionForeColor = Theme.TextPrimary,
            Font = Theme.Fonts.Body,
            Padding = new Padding(4, 0, 4, 0),
        };
        seriesGrid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;
        seriesGrid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "剧集",
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
            FillWeight = 100,
            MinimumWidth = 110,
            SortMode = DataGridViewColumnSortMode.NotSortable,
        });
        seriesGrid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "集数",
            AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells,
            MinimumWidth = 48,
            SortMode = DataGridViewColumnSortMode.NotSortable,
            DefaultCellStyle = new DataGridViewCellStyle
            {
                Alignment = DataGridViewContentAlignment.MiddleRight,
                ForeColor = Theme.Size,
                Padding = new Padding(0, 0, 6, 0),
            },
        });

        // 双击 = 在右侧队列里把这部剧的每一集都选中（看完就知道要删的是哪些行）
        seriesGrid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0) LocateSeriesInQueue(Convert.ToString(seriesGrid.Rows[e.RowIndex].Tag));
        };
        seriesGrid.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Delete) return;
            e.Handled = true;
            e.SuppressKeyPress = true;
            DeleteSelectedSeries();
        };
        // 右键同样先选中光标所在行，否则菜单动作会落到上一次选中的别的剧集上
        seriesGrid.CellMouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Right || e.RowIndex < 0) return;
            var row = seriesGrid.Rows[e.RowIndex];
            if (!row.Selected)
            {
                seriesGrid.ClearSelection();
                row.Selected = true;
            }
        };
        seriesGrid.ContextMenuStrip = SeriesMenu();

        // 底部操作条 34px（表格能吃的高度本来就紧，最小窗口下每省 4px 都是半行）：
        // 卡片内边距 10 + 标题 24 + 操作条 34 + 表头 26 = 94，剩下的全给剧集行。
        var bar = new Panel { Dock = DockStyle.Bottom, Height = 34, BackColor = Theme.Surface, Padding = new Padding(0, 6, 0, 0) };
        btnSeriesDelete = MakeGhostButton("删除选中剧集", () => DeleteSelectedSeries());
        btnSeriesDelete.AutoSize = false;
        btnSeriesDelete.Dock = DockStyle.Fill;
        btnSeriesDelete.Margin = Padding.Empty;
        btnSeriesDelete.ForeColor = Theme.Danger;
        btnSeriesDelete.FlatAppearance.MouseOverBackColor = Theme.DangerSoft;
        tips.SetToolTip(btnSeriesDelete,
            "把选中的剧集从右侧下载队列里整组移除（该剧的每一集都删）。\n" +
            "下载中 / 排队中的任务会被立即中止；已下载完成的成品文件不会被删除。");
        bar.Controls.Add(btnSeriesDelete);

        body.Controls.Add(seriesEmpty);  // 与表格同为 Fill：先加在底层
        body.Controls.Add(seriesGrid);
        body.Controls.Add(bar);          // 后加 → Bottom 先停靠，表格吃剩余高度
        seriesEmpty.BringToFront();
    }

    ContextMenuStrip SeriesMenu()
    {
        var m = new ContextMenuStrip();
        var miLocate = m.Items.Add("在队列中定位", null, (_, _) =>
        {
            if (SelectedSeriesTitle() is { } title) LocateSeriesInQueue(title);
        });
        m.Items.Add(new ToolStripSeparator());
        var miDelete = m.Items.Add("删除该剧集（含正在下载）", null, (_, _) => DeleteSelectedSeries());
        m.Opening += (_, _) =>
        {
            var has = seriesGrid.SelectedRows.Count > 0;
            miLocate.Enabled = has;
            miDelete.Enabled = has;
        };
        return m;
    }

    // ============================================================
    // 刷新
    // ============================================================
    /// <summary>
    /// 重建剧集视图。调用点覆盖队列的所有变化：新增 / 删除 / 清空 / 改名 / 排序 / 状态回写 /
    /// 载入历史任务，因此挂在 <see cref="UpdateQueueStatusLabel"/> 与几处改名排序里就够。
    /// </summary>
    void RefreshSeriesList()
    {
        if (seriesGrid.IsDisposed || Disposing) return;
        // 载入历史任务时 AddTask 会逐条调进来（每条都要重排一次表格 → O(n²) 行插入，
        // 几百条历史任务能把启动拖慢到肉眼可见）。载入结束后构造函数会统一刷一次。
        if (loading) return;
        // 批量入队（粘贴 30 行 / 插件推 20 集）时每条都会走到这里：逐条重建表格既闪又慢，
        // 交给 AddTaskLines 收尾统一刷一次（那里 bulkSave 一清就调）。
        if (bulkSave) return;

        var groups = SnapshotSeries();
        seriesCount.Text = groups.Count == 0 ? "0 部" : $"{groups.Count} 部";
        seriesEmpty.Visible = groups.Count == 0;

        var sig = BuildSeriesSignature(groups);
        if (sig == seriesSignature) return;
        seriesSignature = sig;

        // 重建会清空选区：先把用户正看着的剧名记下来，建完原样选回去
        var keep = seriesGrid.SelectedRows.Cast<DataGridViewRow>()
            .Select(r => Convert.ToString(r.Tag) ?? "")
            .Where(s => s.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        seriesGrid.SuspendLayout();
        try
        {
            seriesGrid.Rows.Clear();
            foreach (var g in groups)
            {
                var idx = seriesGrid.Rows.Add(g.Title, $"{g.Total} 集");
                var row = seriesGrid.Rows[idx];
                row.Tag = g.Title;
                row.Cells[0].Style.ForeColor = g.SummaryColor;
                row.Cells[0].ToolTipText = g.Title + "\n" + g.Detail();
                row.Cells[1].ToolTipText = g.Detail();
            }
            // Rows.Add 会把第一行设成 CurrentCell 并选中它；先统一清掉，再按 keep 重放，
            // 否则用户没选任何一部剧时也会一直有一条高亮行
            seriesGrid.ClearSelection();
            if (keep.Count > 0)
                foreach (DataGridViewRow r in seriesGrid.Rows)
                    if (keep.Contains(Convert.ToString(r.Tag) ?? "")) r.Selected = true;
            seriesGrid.CurrentCell = null;
        }
        finally { seriesGrid.ResumeLayout(); }
    }

    static string BuildSeriesSignature(List<SeriesGroup> groups)
    {
        var sb = new StringBuilder();
        foreach (var g in groups)
            sb.Append(g.Title).Append('\u0001')
              .Append(g.Summary).Append('\u0001')
              .Append(string.Join(',', g.Ids)).Append('\u0002');
        return sb.ToString();
    }

    // ============================================================
    // 动作
    // ============================================================
    string? SelectedSeriesTitle() =>
        seriesGrid.SelectedRows.Count == 0
            ? null
            : Convert.ToString(seriesGrid.SelectedRows[0].Tag);

    /// <summary>在右侧队列里选中这部剧的所有行（不滚动到别处、不改变队列顺序）。</summary>
    void LocateSeriesInQueue(string? title)
    {
        if (string.IsNullOrEmpty(title)) return;
        var g = SnapshotSeries().FirstOrDefault(x => string.Equals(x.Title, title, StringComparison.OrdinalIgnoreCase));
        if (g is null || g.Rows.Count == 0) return;

        grid.ClearSelection();
        foreach (var r in g.Rows)
            if (r >= 0 && r < grid.Rows.Count) grid.Rows[r].Selected = true;
        var first = g.Rows[0];
        if (first >= 0 && first < grid.Rows.Count)
        {
            grid.CurrentCell = grid.Rows[first].Cells[ColName];
            grid.FirstDisplayedScrollingRowIndex = first;
        }
        grid.Focus();
        AppendLog($"🎯 已在队列中选中《{g.Title}》的 {g.Rows.Count} 个任务");
    }

    /// <summary>
    /// 删除选中剧集：把这部剧在队列里的<b>全部</b>任务一次清掉。
    /// 「正在执行」的也包括在内 —— 走 <see cref="RemoveRows"/>，它会对下载中 / 排队中的任务
    /// 先调 engine.TerminateTask 杀进程再移除，行号漂移按 id 处理。
    /// </summary>
    void DeleteSelectedSeries()
    {
        var titles = seriesGrid.SelectedRows.Cast<DataGridViewRow>()
            .Select(r => Convert.ToString(r.Tag) ?? "")
            .Where(s => s.Length > 0)
            .ToList();
        if (titles.Count == 0)
        {
            MessageBox.Show(this, "请先选中要删除的剧集", "提示");
            return;
        }

        var pick = new HashSet<string>(titles, StringComparer.OrdinalIgnoreCase);
        var groups = SnapshotSeries().Where(g => pick.Contains(g.Title)).ToList();
        if (groups.Count == 0) return;

        var total = groups.Sum(g => g.Total);
        var running = groups.Sum(g => g.Downloading + g.Queued);
        var what = groups.Count == 1
            ? $"《{groups[0].Title}》的全部任务（共 {total} 集）"
            : $"{groups.Count} 部剧集的全部任务（共 {total} 个）";
        var warn = running > 0
            ? $"\n\n其中 {running} 个正在下载 / 排队，删除会立即中止它们。"
            : "";

        if (MessageBox.Show(this,
                $"将从下载队列删除{what}。{warn}\n\n已下载完成的成品文件不会被删除。",
                "删除剧集", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            return;

        // 行号在逐行删除过程中会漂移：先把要删的行号一次性取全（与 RemoveRows 的逆序删除配合）
        var ids = groups.SelectMany(g => g.Ids).ToHashSet();
        var rows = new List<int>();
        lock (queueLock)
            for (var i = 0; i < queue.Count; i++)
                if (ids.Contains(queue[i].Id)) rows.Add(i);
        if (rows.Count == 0) return;

        RemoveRows(rows, groups.Count == 1 ? $"剧集《{groups[0].Title}》" : $"{groups.Count} 部剧集");
    }
}

/// <summary>
/// 剧集表格：只要双缓冲（滚动不闪）。不用 <see cref="BufferedGrid"/> —— 那个会在第 2 列
/// 自绘进度条，而这里只有两列，语义也不同。
/// </summary>
internal sealed class SeriesGrid : DataGridView
{
    public SeriesGrid()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
    }
}
