namespace M3U8DL;

/// <summary>
/// MainForm 的批次编排、引擎调用、并发与 token 部分。
/// Snapshot / StartBatch 等反射契约方法保留在 MainForm 类型本身。
/// </summary>
internal sealed partial class MainForm : Form
{
    // ============================================================
    // 队列执行
    // ============================================================
    Opt Snapshot() => new()
    {
        Executable = txtExe.Text.Trim(),
        WorkDir = txtWorkDir.Text.Trim(),
        MuxFile = txtMux.Text.Trim(),
        DelAfterMerge = C("delAfterMerge"),
        NoDateInName = C("noDateInName"),
        OnlyParseM3u8 = C("onlyParseM3u8"),
        MuxWhileDownload = C("muxWhileDownload"),
        NoMerge = C("noMerge"),
        BinaryMerge = C("binaryMerge"),
        NoLog = C("noLog"),
        CheckSegmentsCount = C("checkSegmentsCount"),
        ConcurrentDownload = C("concurrentDownload"),
        AppendUrlParams = C("appendUrlParams"),
        UseYtDlp = C("useYtDlp"),
        SkipExisting = C("skipExisting"),
        CleanStaleParts = C("cleanStaleParts"),
        MaxThreads = (int)nudThreads.Value,
        RetryCount = (int)nudRetry.Value,
        Timeout = (int)nudTimeout.Value,
        LimitSpeed = (int)nudSpeed.Value,
        YtDlpClearCache = C("ytdlpClearCache"),
        Impersonate = SelectedFingerprintMode(),
        YtDlpChunked = C("ytdlpChunked"),
        YtDlpConcurrentFragments = C("ytdlpConcurrentFragments"),
    };

    /// <summary>下拉框 → 指纹策略。Cookie 不在设置里：任务行是唯一来源。</summary>
    ImpersonateMode SelectedFingerprintMode() => cmbFingerprint.SelectedIndex switch
    {
        1 => ImpersonateMode.Chrome,
        2 => ImpersonateMode.Off,
        _ => ImpersonateMode.Auto,
    };

    async void StartBatch()
    {
        // batchStarting 防重入：下面 await 探测期间界面是活的，用户还能再点一次「开始下载」，
        // 只靠 batchRunning 挡不住（它要等探测结束才置 true）。
        if (batchRunning || batchStarting) return;
        batchStarting = true;
        try
        {
            // 依赖状态点在这里重扫一次：用户可能刚装好 yt-dlp / FFmpeg
            depsProbed = false;
            RefreshDependencyDots();
            if (BundledTools.FindFfmpeg() is null)
                AppendLog("⚠ 未找到 FFmpeg：合并 / 混流会失败（只下载不合并可以忽略）");

            // RE 模式：路径为空或已失效时先自动重探（构造窗体时的探测可能已过期），
            // 探不到再请用户当场选 —— 原来这里只弹一句「RE执行程序不存在！」加一个空路径，
            // 既不说去哪配，日志里也一个字都不留，属于死胡同提示。
            // Engine.RunAsync 的路由条件是 (UseYtDlp && !OnlyParseM3u8)；
            // 「仅解析不下载」即使勾了 yt-dlp 也会走 RE，这里必须同样校验 RE 路径，
            // 否则 o.Executable 为空，StartProc 起不来，任务必然失败却没有任何前置提示。
            if ((!C("useYtDlp") || C("onlyParseM3u8")) && !EnsureReExecutable()) return;

            var o = Snapshot();

            // yt-dlp 可用性检查必须是异步的：同步探测要让 UI 线程等完所有候选的 --version，
            // 网络盘 / 卡死的 python 环境能把窗口冻住十几秒。await 之后用户仍可正常操作/取消。
            var hasYtDlp = o.UseYtDlp && !o.OnlyParseM3u8 ? await engine.YtDlpAvailableAsync() : false;
            // await 期间窗口可能已被关掉（用户直接叉掉 / 程序退出）：此时 this 的句柄已销毁，
            // 后面任何 MessageBox.Show(this…) / AppendLog 都会在已释放的控件上操作。
            if (IsDisposed || Disposing) return;
            if (o.UseYtDlp && !o.OnlyParseM3u8 && !hasYtDlp)
            {
                MessageBox.Show(this,
                    "使用 yt-dlp 下载需要 yt-dlp 和 curl-cffi。\n\n" +
                    "请执行：pip install \"yt-dlp[curl-cffi]\"\n" +
                    "或把 yt-dlp.exe 放进程序目录 / tools / PATH。", "错误");
                return;
            }
            if (batchRunning) return;   // 探测期间用户已经点了停止或另开批次

            if (o.WorkDir.Length == 0) { MessageBox.Show(this, "请设置保存目录", "错误"); return; }

            try
            {
                if (!Directory.Exists(o.WorkDir)) Directory.CreateDirectory(o.WorkDir);
            }
            catch (Exception e) { MessageBox.Show(this, $"无法创建保存目录：{e.Message}", "错误"); return; }
            lock (queueLock)
                if (queue.Count == 0) { MessageBox.Show(this, "任务队列为空，请先粘贴任务", "提示"); return; }

            batchRunning = true;
            SetBatchButtons(false);
            StartBatchWorker(o);
        }
        catch (Exception e)
        {
            // async void 由按钮 Click 直接调用，异常一旦逃出方法就会回到 UI 同步上下文，
            // WinForms 的默认处理是直接终止进程 —— 用户在“点开始”这一步看到窗口凭空消失。
            try { AppendLog($"❌ 启动批次失败：{e.GetType().Name} {e.Message}"); } catch { }
            // 只在批次尚未真正开跑时恢复按钮；worker 已启动时由 OnBatchFinished 收尾
            if (!batchRunning)
            {
                try { if (!IsDisposed && !Disposing) SetBatchButtons(true); } catch { }
            }
        }
        finally { batchStarting = false; }
    }

    /// <summary>
    /// RE 模式开跑前自检：路径有效直接过；失效则再探测一次（窗体构造时的探测可能已过期）；
    /// 仍找不到就写日志 + 请用户当场选择，选好后写回「RE 可执行」。
    /// </summary>
    bool EnsureReExecutable()
    {
        var current = txtExe.Text.Trim();
        if (current.Length > 0 && File.Exists(current)) return true;

        var found = DetectReExecutable();
        if (found.Length > 0)
        {
            txtExe.Text = found;
            AppendLog($"✅ 已自动识别 RE 引擎：{found}");
            return true;
        }

        AppendLog("❌ 未找到 N_m3u8DL-RE.exe（RE 引擎）。已检查：进程 PATH、系统/用户 PATH（注册表）、" +
                  @"程序所在目录与其 tools/bin 子目录、Program Files\N_m3u8DL-RE、Program Files\Fluent-M3U8*\tools。");
        if (current.Length > 0)
            AppendLog($"   当前「RE 可执行」指向的文件不存在：{current}");

        var ask = MessageBox.Show(this,
            "未找到 N_m3u8DL-RE.exe（RE 引擎）。\n\n" +
            (current.Length > 0 ? $"当前路径不存在：\n{current}\n\n" : "") +
            "是否现在选择 N_m3u8DL-RE.exe？\n" +
            "选「否」也可以稍后在「设置 → 路径与依赖 → RE 可执行」里设置。",
            "提示", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
        if (ask != DialogResult.Yes) return false;

        using var dlg = new OpenFileDialog
        {
            Title = "选择 N_m3u8DL-RE.exe",
            Filter = "RE 引擎 (N_m3u8DL-RE.exe)|N_m3u8DL-RE.exe|可执行文件 (*.exe)|*.exe|所有文件 (*.*)|*.*",
            InitialDirectory = SafeDir(current),
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return false;
        txtExe.Text = Path.GetFullPath(dlg.FileName);
        AppendLog($"✅ 已选择 RE 引擎：{txtExe.Text}");
        return true;
    }

    void StartBatchWorker(Opt o)
    {
        // 新批次开始即视为「不是手动停止」：上一批的停止标记不能带到这一批的收尾判断里
        batchStoppedByUser = false;
        var epoch = ++batchEpoch;
        List<(int Id, DownloadTask Task)> jobs;
        lock (queueLock)
            jobs = queue.Where(t => t.Status is not ("完成" or "失败")).Select(t => (t.Id, t)).ToList();

        if (jobs.Count == 0)
        {
            batchRunning = false;
            AppendLog("ℹ 队列里没有需要下载的任务（可能都已完成）");
            OnBatchFinished(epoch);
            return;
        }
        BatchSet(jobs.Select(j => j.Id));
        UpdateQueueStatusLabel();
        // 「仅解析不下载」即使勾了 yt-dlp 也走 RE，标题里的引擎名必须与真实路由一致
        var engineName = o.UseYtDlp && !o.OnlyParseM3u8 ? "yt-dlp" : "N_m3u8DL-RE";
        AppendLog($"\n▶ 开始下载 · {jobs.Count} 个任务 · 并发 {(int)nudConc.Value} · {engineName}");
        // 引擎路径、线程数、加速参数这些只对排查有意义，放详细日志，界面只留结论
        AppendDetail($"引擎：{engineName}"
            + (engineName == "yt-dlp"
                ? $"（{BundledTools.FindYtDlp() ?? "PATH"}）"
                : $"（{o.Executable}）"));
        AppendDetail($"FFmpeg：{BundledTools.FindFfmpeg() ?? "未找到（只下载不合并可以忽略）"}");
        AppendDetail($"参数：线程 {o.MaxThreads} · 重试 {o.RetryCount} · 超时 {o.Timeout}s · " +
                     $"限速 {(o.LimitSpeed > 0 ? o.LimitSpeed + " KB/s" : "不限")} · 并发 {nudConc.Value}");
        AppendDetail(engineName == "yt-dlp"
            ? $"加速：分片并发 {(o.YtDlpConcurrentFragments ? Math.Max(1, o.MaxThreads) : 1)} 路 · " +
              $"直链分块 {(o.YtDlpChunked ? "10M" : "关闭")} · 指纹策略 {o.Impersonate}"
            : "加速：自动选最高码率 · 同盘临时目录 · concat 分离器合并 · 已关闭版本检查");
        // 「失败自动重试」轮数必须在 UI 线程读取：批次线程不能跨线程碰控件。
        // 0 = 关闭（开关未勾选时也不重试）。
        var retryRounds = C("autoRetryFailed") ? Math.Max(0, (int)nudAutoRetry.Value) : 0;
        if (retryRounds > 0)
            AppendLog($"ℹ 失败的任务会自动重跑，最多 {retryRounds} 轮");
        // 「某站已拒绝 RE」的记忆只在批次内有效：新批次重新给 RE 机会，
        // 否则一次临时 403 会让这部脚本之后一直走 yt-dlp，直到重启程序。
        engine.ResetEnginePreference();
        _ = Task.Run(() => BatchLoopAsync(jobs, o, epoch, retryRounds));
    }

    /// <summary>
    /// 批次主循环。<paramref name="autoRetryRounds"/> 是「整批跑完后对失败任务自动重跑的轮数」，
    /// 与 <see cref="Opt.RetryCount"/>（引擎内部单任务的分片重试次数）是两个不同的概念。
    /// </summary>
    async Task BatchLoopAsync(List<(int Id, DownloadTask Task)> jobs, Opt o, int epoch, int autoRetryRounds)
    {
        // 初始任务在入队时就全部标记为「已提交」。
        // 旧实现只把已经出队、真正开跑的任务加进 submitted，紧接着的「自动拾取」会把还堵在
        // pending 里的任务误判成新任务再入队一次 —— 并发 3 + 5 个任务时，任务 4/5 就会被
        // 启动两次（日志里出现两条相同的命令）。submitted 跨轮保留，重试轮仍由本批次独占。
        var submitted = new HashSet<int>(jobs.Select(j => j.Id));
        var running = new Dictionary<int, Task>();
        var pending = new Queue<(int Id, DownloadTask Task)>(jobs);

        // 跑完一轮待下载队列。返回 false = 用户已停止或批次已过期，调用方直接收尾，不再重试。
        async Task<bool> RunRoundAsync()
        {
            while (batchRunning && epoch == batchEpoch)
            {
                var conc = Math.Max(1, concurrentLimit);
                while (running.Count < conc && pending.Count > 0)
                {
                    var job = pending.Dequeue();
                    submitted.Add(job.Id);
                    // 排队期间被用户删掉的任务：直接跳过，绝不为了它去动表格
                    if (!TaskExists(job.Id)) continue;
                    Ui(() => SetStatus(job.Id, "排队中"));
                    running[job.Id] = Task.Run(() => RunOneTaskAsync(job.Id, job.Task, o, epoch));
                }

                // 下载中继续添加的任务会被自动拾取（身份是 id，删过的任务不会再被捞回来）
                List<(int Id, DownloadTask Task)> extra = [];
                lock (queueLock)
                    extra = queue.Where(t => !submitted.Contains(t.Id) && t.Status == "待下载")
                                 .Select(t => (t.Id, t)).ToList();
                foreach (var j in extra)
                {
                    submitted.Add(j.Id);
                    pending.Enqueue(j);
                }
                if (extra.Count > 0) Ui(() => AppendLog($"➕ 新加入 {extra.Count} 个任务，本批次继续执行"));

                var done = running.Where(kv => kv.Value.IsCompleted).Select(kv => kv.Key).ToList();
                foreach (var k in done)
                {
                    try { await running[k]; }
                    catch (Exception e) { Ui(() => AppendLog($"⚠ 任务线程异常：{e.Message}")); }
                    running.Remove(k);
                }

                if (running.Count == 0 && pending.Count == 0)
                {
                    bool still;
                    lock (queueLock)
                        still = queue.Any(t => !submitted.Contains(t.Id) && t.Status == "待下载");
                    if (!still) return true;
                }
                await Task.Delay(QueuePollMs);
            }
            return false;
        }

        try
        {
            for (var round = 0; ; round++)
            {
                if (!await RunRoundAsync()) break;
                if (round >= autoRetryRounds) break;

                // 只捞「失败」。用户按停止产生的是「已取消」，那是主动行为，不能被自动重跑。
                // 签名到期的任务保留重试机会：Engine 每次开跑都会换一个新的 _t 重新拉清单，
                // 上一轮可能只是碰上 CDN 回源失败，不能在第一轮就判死。
                List<int> failed;
                lock (queueLock)
                    failed = queue.Where(t => t.Status == "失败").Select(t => t.Id).ToList();
                if (failed.Count == 0) break;

                ResetRowsForRetry(failed);
                // 文案必须在投递前算好：Ui() 是 BeginInvoke，lambda 里的 round 会被
                // 循环末尾的 round++ 改掉，直接插值会打印成「第 2/1 轮」。
                var roundNo = round + 1;
                var msg = $"\n⟳ 第 {roundNo}/{autoRetryRounds} 轮自动重试 · 重新执行 {failed.Count} 个失败任务";
                Ui(() => AppendLog(msg));
                foreach (var id in failed)
                {
                    var t = TaskById(id);
                    if (t is not null) pending.Enqueue((id, t));
                }
            }
        }
        catch (Exception e) { Ui(() => AppendLog($"❌ 队列线程异常：{e.Message}")); }
        finally
        {
            var wasRunning = batchRunning && epoch == batchEpoch;
            if (epoch == batchEpoch) batchRunning = false;
            if (wasRunning) Ui(() => AppendLog(BatchSummary()));
            Ui(() => OnBatchFinished(epoch));
        }
    }

    /// <summary>把指定任务（按 id）重置为「待下载」并清进度：手动重试与自动重试共用同一套重置语义。</summary>
    void ResetRowsForRetry(List<int> ids)
    {
        if (ids.Count == 0) return;
        UiSync(() =>
        {
            updating = true;
            try
            {
                foreach (var id in ids)
                {
                    var row = RowOf(id);
                    if (row < 0) continue;                 // 已被删除
                    lock (queueLock) queue[row].Status = "待下载";
                    if (row < grid.Rows.Count)
                    {
                        var r = grid.Rows[row];
                        r.Cells[ColStatus].Value = "待下载";
                        r.Cells[ColStatus].Style.ForeColor = Theme.Muted;
                        r.Cells[ColProgress].Value = "—";
                        r.Cells[ColProgress].Style.ForeColor = Theme.Muted;
                        r.Cells[ColSpeed].Value = "—";   // 重试前先把上一轮的速率清掉
                        r.Cells[ColSpeed].Style.ForeColor = Theme.Muted;
                    }
                }
            }
            finally { updating = false; }
            SaveTasks();
            UpdateQueueStatusLabel();
        });
    }

    async Task RunOneTaskAsync(int id, DownloadTask task, Opt o, int epoch)
    {
        // 过期批次的残留线程：不写状态，也不碰别批次的任务
        if (epoch != batchEpoch) return;
        if (!TaskExists(id)) return;                  // 排队期间被用户删掉了
        if (!batchRunning) { Ui(() => SetStatus(id, "已取消")); return; }

        var workDir = o.WorkDir;
        var name = task.Name;
        int myToken;
        lock (rowLock) { rowToken[id] = rowToken.GetValueOrDefault(id) + 1; myToken = rowToken[id]; }

        // 开始前先看成品是否已经存在：否则"停止队列后重新开始"会从 0% 重下一遍
        if (o.SkipExisting)
        {
            var existing = Outputs.FindFinished(workDir, name, SiblingNames(id));
            if (existing is not null)
            {
                long size = 0;
                try { size = new FileInfo(existing).Length; } catch { }
                // BUG-7：跳过分支的 UI 更新加 token 守卫，避免终态竞态下覆盖新批次的任务。
                Ui(() => { if (OwnsRow(id, myToken)) { SetSize(id, size, 1); SetProgress(id, 100); SetStatus(id, "完成"); } });
                Ui(() => AppendLog($"⏭ 跳过 · {name}（已有成品 {Naming.FmtSize(size)}）"));
                if (o.CleanStaleParts)
                {
                    var clean = Outputs.CleanupStaleParts(workDir, name, SiblingNames(id));
                    if (clean.Removed > 0)
                        Ui(() => AppendLog($"   🧹 已清理 {clean.Removed} 个 .part/分片临时残留" +
                                          $"（释放 {Naming.FmtSize(clean.Bytes)}）"));
                }
                return;
            }
        }

        Ui(() => { if (OwnsRow(id, myToken)) SetStatus(id, "下载中"); });
        Ui(() => AppendLog($"\n▶ {name}"));
        // 详细日志落的是掩码后的地址：auth_key / token 这类签名在有效期内就是可用凭证，
        // 原样写进 %APPDATA% 的明文日志等于把它留在磁盘上（命令行本身不受影响）。
        AppendDetail($"===== 任务开始 #{RowOf(id) + 1} | {name} | {Engine.RedactUrl(task.Url)}");
        var ok = false;
        var startedAt = DateTime.Now;
        try
        {
            // 第 5 个参数是任务 id（引擎内部原样回传，不再当行号用），删任务后行号漂移也不会串行。
            try { ok = await engine.RunAsync(task.Url, name, o, task.Headers, id, startedAt); }
            catch (Exception e) { Ui(() => AppendLog($"❌ 任务 {RowOf(id) + 1} 异常：{e.Message}")); ok = false; }
            // 进程被停止/退出码异常，但成品其实已经落盘 → 按完成处理
            if (!ok && Outputs.Exists(workDir, name, startedAt))
            {
                ok = true;
                AppendDetail("进程退出码异常，但成品已落盘，按完成处理。");
            }
        }
        finally
        {
            // 成品大小要在后台线程算：OwnFilesSize 内部会轮询等文件句柄落定（最坏 5×200ms），
            // 放进 UiSync 里就是把 UI 线程按在那里等 1 秒，并发 20 时窗口直接假死。
            var (finalSize, finalCount) = ok ? Outputs.OwnFilesSize(workDir, name, SiblingNames(id)) : (0L, 0);
            // 成功时顺手清掉本任务自己的 .part / 分片残留：成品都已落盘，这些只会占空间。
            // 失败时保留，yt-dlp 下次还能接着断点续传。
            Outputs.CleanResult? clean = null;
            if (ok && o.CleanStaleParts)
                clean = Outputs.CleanupStaleParts(workDir, name, SiblingNames(id));
            // 顺手清掉本次留下的空临时目录（目录里还有别的任务在写时它自己会跳过）
            Outputs.CleanupTmpDir(workDir);
            // BUG-7：终态必须在同一 UI 帧内"设状态 + 落盘"，且用任务 id 定位（不再用行号）。
            if (OwnsRow(id, myToken))
            {
                var took = DateTime.Now - startedAt;
                var tookText = took.TotalMinutes >= 1
                    ? $"{(int)took.TotalMinutes} 分 {took.Seconds} 秒"
                    : $"{Math.Max(1, (int)took.TotalSeconds)} 秒";
                UiSync(() =>
                {
                    if (!OwnsRow(id, myToken)) return; // 双重检查：排队到 UI 线程期间任务可能已被删除
                    if (finalSize > 0) SetSize(id, finalSize, finalCount);
                    if (ok) SetStatus(id, "完成");
                    else if (!batchRunning) SetStatus(id, "已取消");
                    else SetStatus(id, "失败");
                    // 界面只给一句结论（大小 / 耗时），原始过程在详细日志里
                    if (ok)
                    {
                        var size = finalSize > 0
                            ? Naming.FmtSize(finalSize) + (finalCount > 1 ? $" · {finalCount} 项" : "")
                            : "";
                        AppendLog($"✅ 完成{(size.Length > 0 ? " · " + size : "")} · 用时 {tookText}");
                    }
                    else if (!batchRunning)
                    {
                        AppendLog($"⏹ 已停止 · 用时 {tookText}");
                    }
                    else
                    {
                        AppendLog($"❌ 失败 · 用时 {tookText}（点右上角「详细日志」查看原始输出）");
                    }
                    if (clean is { Removed: > 0 } c)
                        AppendLog($"   🧹 已清理 {c.Removed} 个临时残留（释放 {Naming.FmtSize(c.Bytes)}）");
                });
            }
        }
    }

    /// <summary>批次结束的一句话汇总（成功 / 失败 / 取消各多少），在 UI 线程调用。</summary>
    string BatchSummary()
    {
        int done = 0, failed = 0, canceled = 0;
        lock (queueLock)
            foreach (var t in queue)
            {
                if (!InBatch(t.Id)) continue;
                if (t.Status == "完成") done++;
                else if (t.Status == "失败") failed++;
                else if (t.Status == "已取消") canceled++;
            }
        var parts = new List<string> { $"成功 {done}" };
        if (failed > 0) parts.Add($"失败 {failed}");
        if (canceled > 0) parts.Add($"已取消 {canceled}");
        return $"\n{(failed > 0 ? "⚠" : "✔")} 队列结束 · {string.Join(" · ", parts)}";
    }

    /// <summary>任务仍在队列里、且令牌未被作废（删除/重排会让令牌失效），才允许写它的行。</summary>
    bool OwnsRow(int id, int token)
    {
        lock (rowLock) if (rowToken.GetValueOrDefault(id) != token) return false;
        return TaskExists(id);
    }

    string[] SiblingNames(int excludeId)
    {
        lock (queueLock)
            return queue.Where(t => t.Id != excludeId)
                        .Select(t => t.Name)
                        .Where(n => !string.IsNullOrEmpty(n)).ToArray();
    }

    void StopBatch()
    {
        if (!batchRunning) return;
        // 手动停止 ≠ 下载完成：先立标记，批次收尾时「自动关机」据此拒绝执行。
        batchStoppedByUser = true;
        batchRunning = false;
        engine.TerminateAll();
        // 停止后必须把「排队中 / 下载中」落成终态：RunOneTaskAsync 只处理已经跑起来的任务，
        // 还堵在 pending 队列里、或被并发上限压在后面的那些没有机会回到终态，
        // 会永远停在「排队中」——用户看到的就是"已经停了，可任务还在转"。
        CancelActiveTasks();
        // S4 双态按钮：统一走 SetBatchButtons，恢复「开始下载」主色态
        SetBatchButtons(true);
        UpdateQueueStatusLabel();
        AppendLog("⏹ 已停止");
    }

    /// <summary>把所有「下载中 / 排队中」的任务一次性置为「已取消」并落盘（只写一次盘）。</summary>
    void CancelActiveTasks()
    {
        List<int> ids;
        lock (queueLock)
            ids = queue.Where(t => t.Status is "排队中" or "下载中").Select(t => t.Id).ToList();
        if (ids.Count == 0) return;

        int changed = 0;
        updating = true;
        try
        {
            foreach (var id in ids)
            {
                var row = RowOf(id);
                if (row < 0) continue;
                lock (queueLock) { queue[row].Status = "已取消"; speeds.Remove(id); }
                if (row >= grid.Rows.Count) continue;
                var r = grid.Rows[row];
                r.Cells[ColStatus].Value = "已取消";
                r.Cells[ColStatus].Style.ForeColor = Theme.Cancel;
                var cur = Convert.ToString(r.Cells[ColProgress].Value) ?? "";
                if (!cur.EndsWith('%')) r.Cells[ColProgress].Value = "—";
                r.Cells[ColProgress].Style.ForeColor = Theme.Cancel;
                r.Cells[ColSpeed].Value = "—";
                r.Cells[ColSpeed].Style.ForeColor = Theme.Muted;
                changed++;
            }
        }
        finally { updating = false; }
        if (changed > 0) SaveTasks();
    }

    void OnBatchFinished(int epoch)
    {
        // 过期批次的收尾信号直接忽略：否则会把正在跑的新批次的按钮重新启用
        if (epoch != batchEpoch) return;
        // 统计必须在 batchRows.Clear() 之前做完：清空后就再也算不出这一批跑成了什么，
        // 自动关机的提示文案也只能退化成一句「已完成」。
        var hadJobs = BatchCount > 0;
        int done = 0, failed = 0;
        bool allTasksFinished;
        lock (queueLock)
        {
            foreach (var t in queue)
            {
                if (!InBatch(t.Id)) continue;
                if (t.Status == "完成") done++;
                else if (t.Status == "失败") failed++;
            }
            // 自动重试的轮次已经在 BatchLoopAsync 的 finally 之前跑完；这里再按队列终态兜一层，
            // 防止新任务轮询刚塞进来、或某条还停在「下载中/排队中」时就关机。
            allTasksFinished = AllTasksSettled(queue);
        }
        SetBatchButtons(true);
        BatchClear();   // 批次结束，登记表已无意义；留着只会在下次开跑前被误读
        SaveTasks();
        // 缩在托盘里跑完时给个气泡提示，否则用户不知道已经下完了
        if (tray is { Visible: true } && !Visible)
        {
            try
            {
                tray.ShowBalloonTip(1500, "下载完成", $"队列已执行完毕，共 {QueueCount} 个任务。", ToolTipIcon.Info);
            }
            catch { }
        }
        // 自动关机放在所有收尾动作之后：先落盘、先复位按钮，再谈关机
        MaybeAutoShutdown(hadJobs, done, failed, allTasksFinished);
    }
}
