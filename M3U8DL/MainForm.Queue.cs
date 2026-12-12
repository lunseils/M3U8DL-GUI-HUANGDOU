using System.Diagnostics;

namespace M3U8DL;

/// <summary>
/// MainForm 的队列增删改查、剪贴板交互、文件定位、路径浏览部分。
/// AddTask / PasteTasks / CopySelection 等反射契约方法保留在 MainForm 类型本身。
/// </summary>
internal sealed partial class MainForm : Form
{
    // 「清空全部任务」正在后台删文件：清理 yt-dlp 缓存可能是几百 MB，
    // 放 UI 线程会把窗口卡住，所以丢给线程池；这个标记防连点两次并发删。
    bool clearing;

    // 「清除缓存」同上：扫与删都在后台，过程中禁用按钮防连点。
    bool purging;
    Button btnPurgeCache = null!;

    // ============================================================
    // 基础动作
    // ============================================================
    void BrowseExe()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "选择 N_m3u8DL-RE 可执行文件",
            Filter = "可执行文件 (*.exe)|*.exe|所有文件 (*.*)|*.*",
            InitialDirectory = SafeDir(txtExe.Text.Trim()),
        };
        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            txtExe.Text = Path.GetFullPath(dlg.FileName);
            AppendLog($"✅ 已选择执行程序：{dlg.FileName}");
        }
    }

    void BrowseDir()
    {
        using var dlg = new FolderBrowserDialog
        {
            Description = "选择保存目录",
            UseDescriptionForTitle = true,
            SelectedPath = SafeDir(txtWorkDir.Text.Trim()),
        };
        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            txtWorkDir.Text = Path.GetFullPath(dlg.SelectedPath);
            AppendLog($"✅ 已选择保存目录：{dlg.SelectedPath}");
        }
    }

    void BrowseMux()
    {
        using var dlg = new OpenFileDialog { Title = "选择混流文件", Filter = "所有文件 (*.*)|*.*" };
        if (dlg.ShowDialog(this) == DialogResult.OK) txtMux.Text = dlg.FileName;
    }

    static string SafeDir(string path)
    {
        try { var d = Path.GetDirectoryName(path); return !string.IsNullOrEmpty(d) && Directory.Exists(d) ? d : Environment.CurrentDirectory; }
        catch { return Environment.CurrentDirectory; }
    }

    static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    void OpenSaveDir()
    {
        var dir = txtWorkDir.Text.Trim();
        if (dir.Length == 0) { MessageBox.Show(this, "尚未设置保存目录", "提示"); return; }
        if (!Directory.Exists(dir))
        {
            if (MessageBox.Show(this, $"保存目录不存在：\n{dir}\n\n是否现在创建并打开？", "目录不存在",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            try { Directory.CreateDirectory(dir); }
            catch (Exception e) { MessageBox.Show(this, $"无法创建目录：\n{e.Message}", "错误"); return; }
        }
        try { Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true }); AppendLog($"📂 已打开保存目录：{dir}"); }
        catch (Exception e) { MessageBox.Show(this, $"无法打开目录：\n{e.Message}", "错误"); }
    }

    void RevealInExplorer(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = false });
            AppendLog($"📂 已定位文件：{path}");
        }
        catch (Exception e) { MessageBox.Show(this, $"无法打开文件位置：\n{e.Message}", "错误"); }
    }

    // ============================================================
    // 任务队列操作
    // ============================================================
    /// <summary>当前选中的行号（升序）。</summary>
    List<int> SelectedRows() =>
        grid.SelectedRows.Cast<DataGridViewRow>().Select(r => r.Index).OrderBy(i => i).ToList();

    int TaskIdAt(int row)
    {
        lock (queueLock) return row >= 0 && row < queue.Count ? queue[row].Id : -1;
    }

    string StatusAt(int row)
    {
        lock (queueLock) return row >= 0 && row < queue.Count ? queue[row].Status : "";
    }

    bool IsFinishedRow(int row) => StatusAt(row) is "完成" or "失败" or "已取消";

    bool AddTask(string name, string url, string status, List<string>? headers = null, bool dedupe = false)
    {
        headers ??= [];
        name = Naming.Sanitize(name, $"task_{grid.Rows.Count + 1}");
        if (dedupe && !loading && HasUrl(url)) return false;
        if (!loading && HasName(name))
            AppendLog($"⚠ 任务名重复：{name}（同名任务的文件大小统计会互相混淆）");

        // 先入模型（拿 id），再补视图：两者必须同步增长，行号才能直接对应 Queue 下标
        var task = new DownloadTask { Id = ++taskSeq, Name = name, Url = url, Status = status, Headers = headers };
        task.Fingerprint = TaskLines.UrlKey(url);
        lock (queueLock) queue.Add(task);

        RenderRow(grid.Rows.Add(), task);

        // BUG-8：批量粘贴时 bulkSave=true 抑制每条写盘，由 PasteTasks 结束统一 SaveTasks。
        // 单次添加仍立即落盘（保持既有行为与落盘断言）。
        if (!loading && !bulkSave) SaveTasks();
        // 空闲时也要刷新状态栏：否则粘贴完任务后左下角还停在「共 0 个任务」。
        // 批量入队时交给 AddTaskLines 收尾刷一次（逐条刷会把剧集列表重排 N 遍）。
        if (!bulkSave) UpdateQueueStatusLabel();
        if (batchRunning) BatchAdd(task.Id);
        return true;
    }

    /// <summary>
    /// 队列里是否已有这条流。
    /// <para>
    /// 比的是「流指纹」而不是地址原文：短剧站的地址每抓一次换一串 token / 签名，
    /// 同一个插件重跑一次脚本就能把 17 集再推进来一遍（队列里 31 条、每集两条同名项）。
    /// 原文相等仍走快路径，指纹判重只多认「同一路径 + 稳定参数相同」这一种情况。
    /// </para>
    /// </summary>
    bool HasUrl(string url)
    {
        var key = TaskLines.UrlKey(url);
        lock (queueLock)
            return queue.Any(t => t.Url == url
                                  || (t.Fingerprint.Length > 0
                                        ? t.Fingerprint == key
                                        : TaskLines.UrlKey(t.Url) == key));
    }

    bool HasName(string name)
    {
        lock (queueLock) return queue.Any(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>把模型写进一行表格（新增任务 / 排序搬行共用，避免两处分别维护单元格格式）。</summary>
    void RenderRow(int row, DownloadTask t)
    {
        if (row < 0 || row >= grid.Rows.Count) return;
        updating = true;
        try
        {
            var r = grid.Rows[row];
            r.Cells[ColName].Value = t.Name;
            r.Cells[ColName].ToolTipText = t.Url;
            r.Cells[ColStatus].Value = t.Status;
            r.Cells[ColStatus].Style.ForeColor = StatusColor(t.Status);
            r.Cells[ColProgress].Value = t.Status == "完成" ? "100%" : "—";
            r.Cells[ColProgress].Style.ForeColor = t.Status == "完成" ? Theme.Done : Theme.Muted;
            r.Cells[ColProgress].Style.Alignment = DataGridViewContentAlignment.MiddleCenter;
            r.Cells[ColSpeed].Value = "—";
            r.Cells[ColSpeed].Style.ForeColor = Theme.Muted;
            r.Cells[ColSpeed].Style.Alignment = DataGridViewContentAlignment.MiddleRight;
            r.Cells[ColSize].Value = "—";
            r.Cells[ColSize].Style.Alignment = DataGridViewContentAlignment.MiddleRight;
        }
        finally { updating = false; }
    }

    /// <summary>
    /// 删除选中任务。下载中也可以删（需求：下载中可随意删减队列）——
    /// 正在下载的那条会先中止进程，再按 id 清理批次登记，行号漂移不会影响其它任务的进度回写。
    /// </summary>
    void DeleteSelected()
    {
        var rows = SelectedRows();
        if (rows.Count == 0) { MessageBox.Show(this, "请先选中要删除的任务", "提示"); return; }
        RemoveRows(rows);
    }

    /// <param name="note">
    /// 本次删除的来源（如「剧集《某剧》」）。只用于日志措辞 —— 左栏剧集队列一次删一整组时，
    /// 光看「已删除 20 个任务」不知道删的是哪部剧。
    /// </param>
    void RemoveRows(List<int> rowsAsc, string? note = null)
    {
        var ids = new List<int>();
        var killed = 0;
        foreach (var r in rowsAsc)
        {
            var id = TaskIdAt(r);
            if (id < 0) continue;
            ids.Add(id);
            // 正在下载的任务先杀进程，否则它会继续占带宽、继续写文件
            if (StatusAt(r) is "下载中" or "排队中" && engine.TerminateTask(id)) killed++;
        }
        if (ids.Count == 0) return;

        updating = true;
        try
        {
            for (var i = rowsAsc.Count - 1; i >= 0; i--)
            {
                var r = rowsAsc[i];
                if (r < 0 || r >= grid.Rows.Count) continue;
                grid.Rows.RemoveAt(r);
                lock (queueLock) if (r < queue.Count) queue.RemoveAt(r);
            }
        }
        finally { updating = false; }

        foreach (var id in ids)
        {
            BatchRemove(id);
            // 令牌直接作废：在途的引擎回调经 OwnsRow 判空后会自行丢弃，不会写到别人的行上
            lock (rowLock) rowToken.Remove(id);
            lock (queueLock) speeds.Remove(id);   // 否则底部「总速度」会把已删任务的速率一直加着
        }
        SaveTasks();
        UpdateQueueStatusLabel();
        AppendLog($"🗑 已删除 {ids.Count} 个任务"
                  + (note is null ? "" : $"（{note}）")
                  + (killed > 0 ? $"（其中 {killed} 个正在下载，已中止）" : ""));
    }

    async void ClearAll()
    {
        if (clearing) return;
        var hadTasks = QueueCount > 0;
        // 队列空的时候也允许清：用户要的正是「把上次留下的半成品和缓存一起清掉」，
        // 这时候没有任务可列，但保存目录里的 .part 和 yt-dlp 缓存还占着地方。
        if (hadTasks && batchRunning &&
            MessageBox.Show(this, "队列正在下载。\n清空会中止所有正在下载的任务，并删除它们的临时文件与缓存，确定继续？",
                "清空全部任务", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            return;

        // 任务名要在清表之前记下来：清完再取就没有名字可以对照了
        var names = new List<string>();
        lock (queueLock)
            foreach (var t in queue)
                if (!string.IsNullOrEmpty(t.Name)) names.Add(t.Name);

        clearing = true;
        try
        {
            // 先杀进程再清表：避免清空后进程还在后台写文件
            if (hadTasks) engine.TerminateAll();
            updating = true;
            try
            {
                grid.Rows.Clear();
                lock (queueLock) { queue.Clear(); speeds.Clear(); }
                BatchClear();
                lock (rowLock) rowToken.Clear();
            }
            finally { updating = false; }
            if (hadTasks)
            {
                SaveTasks();
                UpdateQueueStatusLabel();
            }

            // 清空 = 连现场一起清。只清队列不动现场，下次跑同名任务会踩两个坑：
            // 引擎把上次的 .part / -FragN 半成品当「已有进度」复用（卡 0% 或拼出坏文件），
            // yt-dlp 缓存里过期的一次性地址被复用（直接 403）。
            // 删文件是 IO 密集、量又可能很大，丢线程池，别让窗口假死。
            var workDir = txtWorkDir.Text.Trim();
            var stats = await Task.Run(() => Outputs.PurgeAll(workDir, names));
            // await 期间用户可能已经关掉窗口：碰控件会抛 ObjectDisposedException
            if (IsDisposed || Disposing) return;
            if (!hadTasks && stats.Files == 0 && stats.Dirs == 0) return;   // 本来就干净：不打扰
            AppendLog((hadTasks ? "已清空任务队列" : "队列里没有任务") + DescribePurge(stats));
        }
        finally { clearing = false; }
    }

    /// <summary>
    /// 清除未完成的临时文件：<c>.mp4.part</c>、<c>.mp4.part-Frag42.part</c>、<c>.mp4.ytdl</c>、
    /// 引擎的 <c>.nm3u8dl-tmp</c> 目录与 yt-dlp 缓存。
    /// <para>
    /// 与「清空全部任务」的分工：那个按钮连队列一起清，只能按任务名找文件（任务删了名字就没了）；
    /// 这个只清现场、不看任务名，队列空着、任务早删了、上次崩溃留下的残留都能清掉。
    /// 也正因为不看名字，删之前必须先扫一遍把「要删什么、多大」摆给用户确认 ——
    /// 保存目录是用户自己的目录，一声不响删掉几十个文件不合适。
    /// </para>
    /// </summary>
    async void PurgeCache()
    {
        if (purging) return;

        // 下载中不清：临时文件正被引擎 Writing，删了轻则这一集重下，重则拼出坏成品。
        // 这里不做「帮你中途中止」——「清除缓存」是收拾残局的动作，不该顺手打断正常任务。
        if (batchRunning)
        {
            MessageBox.Show(this,
                "正在下载中，临时文件正被引擎写入。\n请先点「停止下载」，再清除缓存。",
                "清除缓存", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var workDir = txtWorkDir.Text.Trim();
        if (string.IsNullOrEmpty(workDir))
        {
            MessageBox.Show(this, "请先选择保存目录。", "清除缓存", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        purging = true;
        btnPurgeCache.Enabled = false;
        try
        {
            var scan = await Task.Run(() => Outputs.ScanOrphanTemps(workDir));
            // await 期间可能已经关窗：碰控件会抛 ObjectDisposedException
            if (IsDisposed || Disposing) return;

            if (scan.Files == 0 && scan.Dirs == 0)
            {
                AppendLog("清除缓存：保存目录里没有未完成的临时文件");
                return;
            }

            var what = new List<string>();
            if (scan.Files > 0) what.Add($"临时文件 {scan.Files} 个");
            if (scan.Dirs > 0) what.Add($"临时目录 {scan.Dirs} 个");
            if (MessageBox.Show(this,
                    $"将删除保存目录中的未完成残留：{string.Join("、", what)}，约 {Naming.FmtSize(scan.Bytes)}。\n\n" +
                    "包含 .mp4.part、.mp4.part-Frag42.part、.mp4.ytdl 以及 .nm3u8dl-tmp 目录；\n" +
                    "已下载完成的成品不会被删除。",
                    "清除缓存", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
                return;

            var stats = await Task.Run(() => Outputs.PurgeOrphanTemps(workDir));
            if (IsDisposed || Disposing) return;
            AppendLog("🧹 清除缓存" + DescribePurge(stats));
        }
        finally
        {
            purging = false;
            if (!IsDisposed && !Disposing) btnPurgeCache.Enabled = true;
        }
    }

    /// <summary>把清理结果写成一句人话；没删到东西就不啰嗦。</summary>
    static string DescribePurge(Outputs.PurgeStats s)
    {
        if (s.Files == 0 && s.Dirs == 0 && s.Failed == 0) return "（无临时文件需要清理）";
        var parts = new List<string>();
        if (s.Files > 0) parts.Add($"{s.Files} 个临时文件");
        if (s.Dirs > 0) parts.Add($"{s.Dirs} 个临时目录");
        var text = parts.Count > 0
            ? $"：清理了 {string.Join("、", parts)}，释放 {Naming.FmtSize(s.Bytes)}"
            : "";
        if (s.Failed > 0)
            text += $"（{s.Failed} 个文件被占用没删掉，关掉占用它的程序后再清一次）";
        return text;
    }

    /// <summary>移动到队首 / 上移 / 下移 / 队尾：只对单选生效，下载中也可用（身份是 id，不依赖行号）。</summary>
    void MoveSelected(int delta)
    {
        var rows = SelectedRows();
        if (rows.Count != 1) { MessageBox.Show(this, "请只选中一行再调整顺序", "提示"); return; }
        var row = rows[0];
        int target;
        lock (queueLock)
        {
            target = delta switch
            {
                int.MinValue => 0,
                int.MaxValue => queue.Count - 1,
                _ => row + delta,
            };
            target = Math.Clamp(target, 0, Math.Max(0, queue.Count - 1));
            if (target == row) return;
            var task = queue[row];
            queue.RemoveAt(row);
            queue.Insert(target, task);
        }

        // 视图：把整行各单元格的内容与配色搬到目标位置（不动模型，模型已移好）。
        // 列数用 grid.Columns.Count 而非常量，将来再加列不会漏搬一列。
        var cols = grid.Columns.Count;
        updating = true;
        try
        {
            var backup = new (object? Value, Color Fore, DataGridViewContentAlignment Align, string Tip)[cols];
            for (var c = 0; c < cols; c++)
            {
                var cell = grid.Rows[row].Cells[c];
                backup[c] = (cell.Value, cell.Style.ForeColor, cell.Style.Alignment, cell.ToolTipText);
            }
            grid.Rows.RemoveAt(row);
            grid.Rows.Insert(target, 1);
            for (var c = 0; c < cols; c++)
            {
                var cell = grid.Rows[target].Cells[c];
                cell.Value = backup[c].Value;
                cell.Style.ForeColor = backup[c].Fore;
                cell.Style.Alignment = backup[c].Align;
                cell.ToolTipText = backup[c].Tip;
            }
            grid.ClearSelection();
            grid.Rows[target].Selected = true;
            grid.CurrentCell = grid.Rows[target].Cells[ColName];
        }
        finally { updating = false; }
        AppendLog($"↕ 任务已移动到第 {target + 1} 位");
        SaveTasks();
        RefreshSeriesList();   // 顺序变了：剧集行按队列里首次出现的顺序排列，跟着动
    }

    void InvertSelection()
    {
        updating = true;
        try
        {
            foreach (DataGridViewRow r in grid.Rows) r.Selected = !r.Selected;
        }
        finally { updating = false; }
    }

    /// <summary>复制选中任务的 URL（右键菜单「复制链接」）。</summary>
    void CopySelectedUrls()
    {
        var rows = SelectedRows();
        if (rows.Count == 0) return;
        var urls = new List<string>();
        lock (queueLock)
            foreach (var r in rows)
                if (r >= 0 && r < queue.Count) urls.Add(queue[r].Url);
        if (urls.Count == 0) return;
        if (!TryClipboardSet(string.Join(Environment.NewLine, urls)))
        {
            MessageBox.Show(this, "剪贴板正被其他程序占用，复制失败，请稍后重试", "提示");
            return;
        }
        AppendLog($"🔗 已复制 {urls.Count} 条任务链接");
    }

    /// <summary>用系统默认播放器打开选中任务的成品文件。</summary>
    void OpenTaskFile()
    {
        var idx = SingleSelectedRow("请只选中一个任务");
        if (idx < 0) return;
        var task = TaskAt(idx);
        if (task is null) return;
        if (task.Value.Status != "完成")
        {
            MessageBox.Show(this, $"任务「{task.Value.Name}」尚未下载完成（当前状态：{task.Value.Status}）。", "提示");
            return;
        }
        var target = Outputs.FindTaskFile(txtWorkDir.Text.Trim(), task.Value.Name);
        if (target is null)
        {
            AppendLog($"⚠ 未在保存目录中找到与「{task.Value.Name}」匹配的文件");
            OpenSaveDir();
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            AppendLog($"▶ 已打开文件：{Path.GetFileName(target)}");
        }
        catch (Exception e) { MessageBox.Show(this, $"无法打开文件：\n{e.Message}", "错误"); }
    }

    /// <summary>只重试选中的任务（右键菜单），与「重试全部失败任务」区分。</summary>
    void RetrySelected()
    {
        if (batchRunning) { MessageBox.Show(this, "批量下载进行中，请先停止队列", "提示"); return; }
        var rows = SelectedRows();
        var ids = rows.Where(r => StatusAt(r) is "失败" or "已取消")
                      .Select(TaskIdAt).Where(id => id >= 0).ToList();
        if (ids.Count == 0) { MessageBox.Show(this, "选中的任务里没有失败/已取消的任务", "提示"); return; }
        ResetRowsForRetry(ids);
        AppendLog($"🔄 已将 {ids.Count} 个任务重置为「待下载」，开始重试");
        StartBatch();
    }

    void RetryFailed()
    {
        if (batchRunning) { MessageBox.Show(this, "批量下载进行中，请先停止队列", "提示"); return; }
        List<int> failed;
        lock (queueLock) failed = queue.Where(t => t.Status is "失败" or "已取消").Select(t => t.Id).ToList();
        if (failed.Count == 0) { MessageBox.Show(this, "当前没有失败的任务", "提示"); return; }
        ResetRowsForRetry(failed); // 与批次内「失败自动重试」共用同一套重置语义（含落盘、进度归零）
        AppendLog($"🔄 已将 {failed.Count} 个失败任务重置为「待下载」，开始重试");
        StartBatch();
    }

    void RenameSelected()
    {
        if (batchRunning) { MessageBox.Show(this, "批量下载进行中，请先停止队列再重命名", "提示"); return; }
        var idx = SingleSelectedRow("请先选中要重命名的任务（一次只能重命名一个）");
        if (idx < 0) return;
        var oldName = TaskAt(idx)?.Name ?? "";
        var asked = PromptDialog.Ask(this, $"任务 {idx + 1} 的新名称：", "重命名任务", oldName);
        if (asked is null) return;
        ApplyRename(idx, asked);
    }

    /// <summary>
    /// 应用重命名：① 先改模型 → ② 抑制事件回写 → ③ 显式落盘。
    /// BUG-1 根因：原来只 set cell.Value，同步触发 CellValueChanged 被 updating 吞掉，模型与落盘全跳过。
    /// 非模态，供右键菜单与反射测试直接调用（测试看门狗会关掉模态对话框，不能靠 RenameSelected 测）。
    /// </summary>
    void ApplyRename(int row, string newNameRaw)
    {
        if (batchRunning) return;
        var newName = Naming.Sanitize(newNameRaw, "");
        if (newName.Length == 0) return;
        string oldName;
        lock (queueLock)
        {
            if (row < 0 || row >= queue.Count) return;
            oldName = queue[row].Name;
            if (newName == oldName) return;
            queue[row].Name = newName;                  // ① 先改模型，不依赖事件
        }
        updating = true;                                // ② 只抑制事件回写
        try { if (row < grid.Rows.Count) grid.Rows[row].Cells[0].Value = newName; }
        finally { updating = false; }
        SaveTasks();                                    // ③ 显式落盘
        RefreshSeriesList();                            // 改名可能改变剧名（去掉集号后的部分）
        AppendLog($"✏ 任务 {row + 1} 重命名：{oldName} → {newName}");
    }

    void OnCellValueChanged(object? sender, DataGridViewCellEventArgs e)
    {
        if (updating || e.ColumnIndex != 0 || e.RowIndex < 0) return;
        var row = e.RowIndex;
        var raw = Convert.ToString(grid.Rows[row].Cells[0].Value) ?? "";
        var newName = Naming.Sanitize(raw, "");
        if (batchRunning)
        {
            RevertName(row);
            MessageBox.Show(this, "批量下载进行中，无法修改任务名", "提示");
            return;
        }
        if (raw.Trim().Length == 0 || newName.Length == 0) { RevertName(row); return; }
        if (newName != raw)
        {
            updating = true;
            try { grid.Rows[row].Cells[0].Value = newName; }
            finally { updating = false; }
        }
        string oldName;
        lock (queueLock)
        {
            if (row >= queue.Count) return;
            oldName = queue[row].Name;
            if (oldName == newName) return;
            queue[row].Name = newName;
        }
        SaveTasks();
        RefreshSeriesList();                            // 单元格直接改名同样要走分组刷新
        AppendLog($"✏ 任务 {row + 1} 重命名：{oldName} → {newName}");
    }

    void RevertName(int row)
    {
        updating = true;
        try
        {
            lock (queueLock)
                if (row < queue.Count) grid.Rows[row].Cells[0].Value = queue[row].Name;
        }
        finally { updating = false; }
    }

    void PasteTasks()
    {
        if (!TryClipboardGet(out var text))
        {
            MessageBox.Show(this, "剪贴板正被其他程序占用，请稍后重试", "提示");
            return;
        }
        if (string.IsNullOrWhiteSpace(text))
        {
            MessageBox.Show(this, "剪贴板为空，请先复制任务文本", "提示");
            return;
        }
        PasteText(text, "剪贴板");
    }

    /// <summary>
    /// 把一段任务文本加入队列并报告结果。<paramref name="source"/> 只用于日志措辞。
    /// 空态点击的静默粘贴直接复用这里，不再二次读剪贴板 —— 两次读取之间剪贴板可能已被
    /// 别的程序改掉，会出现"检查时有内容、真正粘贴时却是空"的错位。
    /// </summary>
    void PasteText(string text, string source)
    {
        var (added, skipped) = AddTaskLines(text);
        if (added == 0)
        {
            AppendLog($"⚠ {source}中没有符合 name#url#完整请求 格式的任务行（旧格式 name|url|… 仍可识别）");
            foreach (var s in skipped.Take(10)) AppendLog($"  ⚠ {s}");
            return;
        }
        var msg = source == "剪贴板" ? $"✅ 已从剪贴板粘贴 {added} 条任务" : $"✅ 已添加 {added} 条任务";
        if (skipped.Count > 0) msg += $"（跳过 {skipped.Count} 行无效数据）";
        if (batchRunning) msg += "，将自动加入当前批次执行";
        AppendLog(msg);
        foreach (var s in skipped.Take(10)) AppendLog($"  ⚠ {s}");
        if (skipped.Count > 10) AppendLog($"  … 还有 {skipped.Count - 10} 行无效数据被跳过");
    }

    /// <summary>
    /// 任务行文本 → 队列（粘贴 / 拖放 .txt / 手动输入共用）。
    /// 返回实际加入条数与逐行跳过原因；落盘在这里统一做一次（BUG-8：批量期间抑制逐条写盘）。
    /// </summary>
    /// <param name="skipSameName">
    /// 额外按「任务名」判重，用于插件推送：同一个面板里同一集可能出两条**不同的流**
    /// （主列表 + 另一个来源，路径不同、token 也不同，光按地址判重拦不住），
    /// 而它们会顶着同一个「剧名 第08集」进来，队列里就出现两条同名任务。
    /// 手动粘贴不加这一条：那是用户自己写的名字，他可能就是要两份（程序会自动加后缀）。
    /// </param>
    (int Added, List<string> Skipped) AddTaskLines(string text, bool skipSameName = false)
    {
        var added = 0;
        var skipped = new List<string>();
        // 粘贴整段原始请求时，裸请求头行要并回上一条任务（见 TaskLines.SplitTasks）
        var lines = TaskLines.SplitTasks(text);
        bulkSave = true;
        try
        {
            for (var i = 0; i < lines.Count; i++)
            {
                if (!TaskLines.TryParse(lines[i], i + 1, out var parsed, out var reason))
                {
                    if (reason.Length > 0) skipped.Add(reason);
                    continue;
                }
                if (skipSameName && HasName(Naming.Sanitize(parsed.Name, $"task_{i + 1}")))
                {
                    skipped.Add($"第{i + 1}行：同名任务已在队列中（同一集换了地址），已跳过");
                    continue;
                }
                if (AddTask(parsed.Name, parsed.Url, "待下载", parsed.Headers, dedupe: true)) added++;
                else skipped.Add($"第{i + 1}行：该流已在队列中（同一集换了签名参数也算同一条），已跳过");
            }
        }
        finally { bulkSave = false; }
        if (added > 0) SaveTasks();
        // 批量期间被抑制的剧集重建 / 状态栏计数，在这里一次性补上
        UpdateQueueStatusLabel();
        return (added, skipped);
    }

    /// <summary>空态点击触发的静默粘贴：剪贴板无任务文本时不弹任何提示。</summary>
    void PasteFromEmptyState()
    {
        if (!TryClipboardGet(out var text) || string.IsNullOrWhiteSpace(text)) return;
        PasteText(text, "剪贴板");
    }

    void CopySelection()
    {
        var rows = SelectedRows();
        if (rows.Count == 0) return;
        var lines = new List<string>();
        lock (queueLock)
            foreach (var r in rows)
                if (r >= 0 && r < queue.Count) lines.Add(TaskLines.ToLine(queue[r]));
        if (!TryClipboardSet(string.Join('\n', lines)))
        {
            MessageBox.Show(this, "剪贴板正被其他程序占用，复制失败，请稍后重试", "提示");
            return;
        }
        AppendLog($"📋 已复制 {lines.Count} 条任务（下载数据格式）");
    }

    /// <summary>
    /// 读取剪贴板文本。剪贴板可能被其他进程短暂独占（CLIPBRD_E_CANT_OPEN），
    /// 此时重试若干次；全部失败则返回 false，调用方应提示用户而不是当成"空剪贴板"。
    /// </summary>
    static bool TryClipboardGet(out string text)
    {
        for (int i = 0; ; i++)
        {
            try { text = Clipboard.GetText(); return true; }
            catch when (i < 8) { Thread.Sleep(50); }
            catch { text = ""; return false; }
        }
    }

    /// <summary>写入剪贴板文本，失败时重试；全部失败返回 false。</summary>
    static bool TryClipboardSet(string text)
    {
        for (int i = 0; ; i++)
        {
            try { Clipboard.SetText(text); return true; }
            catch when (i < 8) { Thread.Sleep(50); }
            catch { return false; }
        }
    }

    /// <summary>当前单选行；不是恰好一行时提示并返回 -1。</summary>
    int SingleSelectedRow(string prompt)
    {
        var rows = SelectedRows();
        if (rows.Count != 1) { MessageBox.Show(this, prompt, "提示"); return -1; }
        return rows[0];
    }

    /// <summary>某行的任务名与状态；行号越界（已被删）返回 null。</summary>
    (string Name, string Status)? TaskAt(int row)
    {
        lock (queueLock)
        {
            if (row < 0 || row >= queue.Count) return null;
            return (queue[row].Name, queue[row].Status);
        }
    }

    void LocateTaskFile(int? row = null)
    {
        var workDir = txtWorkDir.Text.Trim();
        if (workDir.Length == 0 || !Directory.Exists(workDir))
        {
            MessageBox.Show(this, $"保存目录不存在或未设置：\n{workDir}\n\n请先选择保存目录。", "提示");
            return;
        }
        // BUG-4：名为「定位文件」，未选中时必须明确提示，不再静默改开保存目录。
        // 「打开保存目录」由独立的「打开目录」按钮承担。
        var idx = row ?? SingleSelectedRow("请先选中要定位的任务");
        if (idx < 0) return;

        var task = TaskAt(idx);
        if (task is null) return;
        if (task.Value.Status is not ("完成" or "失败" or "已取消"))
        {
            MessageBox.Show(this, $"任务「{task.Value.Name}」尚未下载完成（当前状态：{task.Value.Status}）。", "提示");
            return;
        }
        var target = Outputs.FindTaskFile(workDir, task.Value.Name);
        if (target is not null) { RevealInExplorer(target); return; }
        AppendLog($"⚠ 未在保存目录中找到与「{task.Value.Name}」匹配的文件，已改为打开目录");
        OpenSaveDir();
    }
}
