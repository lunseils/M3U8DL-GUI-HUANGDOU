using System.Diagnostics;

namespace M3U8DL;

/// <summary>
/// MainForm 的「下载完成后自动关机」部分。
/// <para>
/// 触发点只有一个：批次自然跑完（<see cref="OnBatchFinished"/>）且设置里勾了「下载完成后自动关机」。
/// 用户按「停止下载」不算完成 —— 那是主动放弃，绝不能把机器关掉，所以 StopBatch 会先立
/// <see cref="batchStoppedByUser"/> 这个标记。批次收尾还要确认队列里所有任务都已终态：
/// 「失败自动重试」的轮次和轮询都跑完之前不关机。
/// </para>
/// <para>
/// 关机不是直接 shutdown /s /t 0，而是先让 Windows 排一个 N 秒倒计时（shutdown /s /t N），
/// 再弹一个置顶倒计时窗口。这样即使用户把本程序关掉、或弹窗被别的窗口盖住，
/// 系统层面仍然留着一份可被「shutdown /a」撤销的倒计时，不会出现"点错就得重启机器"。
/// </para>
/// </summary>
internal sealed partial class MainForm : Form
{
    /// <summary>关机倒计时秒数：30 秒足够用户看到询问并点「不关机」，又不至于干等。</summary>
    const int AutoShutdownDelaySeconds = 30;

    /// <summary>本批次是用户手动停止的。批次结束后据此拒绝自动关机。</summary>
    bool batchStoppedByUser;

    /// <summary>系统里已经排了一个关机倒计时（用于避免重复排、以及决定要不要撤销）。</summary>
    bool shutdownArmed;

    /// <summary>倒计时窗口正开着：两个入口（托盘 / 界面）同时收尾时挡重复弹窗。</summary>
    bool shutdownCountdownOpen;

    /// <summary>
    /// 是否进入自动关机流程。抽成纯函数是为了可测：真实触发会关掉整台机器，
    /// 用反射跑一遍 <see cref="MaybeAutoShutdown"/> 根本不现实，条件判断必须能单独验证。
    /// </summary>
    /// <param name="allTasksFinished">队列里所有任务都已终态（完成 / 失败 / 已取消）。
    /// 失败任务的自动重试轮次、新任务轮询都算在内；只要还有一个「待下载 / 排队中 / 下载中」就不关。</param>
    internal static bool ShouldAutoShutdown(bool enabled, bool hadJobs, bool stoppedByUser, bool exiting,
                                            bool allTasksFinished = true)
        => enabled && hadJobs && !stoppedByUser && !exiting && allTasksFinished;

    /// <summary>队列是否已无在跑或待跑的任务；「失败」是终态，但重试轮次结束后才算完。</summary>
    internal static bool AllTasksSettled(IEnumerable<DownloadTask> tasks)
    {
        foreach (var t in tasks)
            if (t.Status is not ("完成" or "失败" or "已取消")) return false;
        return true;
    }

    /// <summary>
    /// 批次收尾的最后一步：满足条件才进入关机流程。
    /// </summary>
    /// <param name="hadJobs">本批次真的跑过任务。空队列点「开始下载」不该关机。</param>
    /// <param name="allTasksFinished">所有任务已终态，含自动重试点过的失败任务。</param>
    void MaybeAutoShutdown(bool hadJobs, int done, int failed, bool allTasksFinished)
    {
        var enabled = C("autoShutdown");
        // 勾了却没关机时必须说清原因，否则用户会反复点「开始下载」等它关
        if (enabled && batchStoppedByUser)
            AppendLog("ℹ 本批次是手动停止的，不执行自动关机");
        if (enabled && !allTasksFinished)
            AppendLog("ℹ 仍有任务未完成（含失败重试 / 轮询），暂不执行自动关机");
        if (!ShouldAutoShutdown(enabled, hadJobs, batchStoppedByUser, exiting, allTasksFinished)) return;
        if (shutdownArmed || shutdownCountdownOpen) return;

        // 窗口可能缩在托盘里：关机提示必须让人看见，否则等于没有取消机会
        if (!Visible || WindowState == FormWindowState.Minimized) RestoreFromTray();
        BeginShutdownCountdown(done, failed);
    }

    void BeginShutdownCountdown(int done, int failed)
    {
        var reason = $"M3U8 批量下载器：队列已结束（成功 {done}，失败 {failed}），" +
                     $"{AutoShutdownDelaySeconds} 秒后自动关机。要取消请运行 shutdown /a。";
        if (!RunShutdownCommand($"/s /t {AutoShutdownDelaySeconds} /c \"{reason}\"", out var err))
        {
            AppendLog($"⚠ 自动关机未能发起：{err}");
            return;
        }

        shutdownArmed = true;
        shutdownCountdownOpen = true;
        AppendLog($"⏻ 队列已结束，{AutoShutdownDelaySeconds} 秒后自动关机（弹窗里可点「不关机」）");
        AppendDetail($"自动关机：shutdown.exe /s /t {AutoShutdownDelaySeconds}");

        try
        {
            using var dlg = new ShutdownCountdownDialog(AutoShutdownDelaySeconds, done, failed);
            var result = dlg.ShowDialog(this);
            if (result == DialogResult.OK)
            {
                // 计时到点：系统自己的倒计时已经到时间，不需要再补一条命令
                if (!dlg.Immediate)
                {
                    shutdownArmed = false;
                    return;
                }
                if (RunShutdownCommand("/s /t 0", out var e2))
                {
                    shutdownArmed = false;
                    AppendLog("⏻ 已立即关机");
                    return;
                }
                AppendLog($"⚠ 立即关机失败：{e2}");
            }
            AbortShutdown();
        }
        catch (Exception e)
        {
            // 弹窗没能起来也必须撤销系统倒计时：否则用户看不到任何提示，机器到点就关了
            AppendLog($"⚠ 关机倒计时窗口异常：{e.Message}，已取消自动关机");
            AbortShutdown();
        }
        finally { shutdownCountdownOpen = false; }
    }

    /// <summary>撤销已经排好的关机倒计时。以 shutdownArmed 为准，没排过就不执行。</summary>
    void AbortShutdown()
    {
        if (!shutdownArmed) return;
        shutdownArmed = false;
        // 系统自己正在关机（用户关机 / 注销 / 更新重启）时不要去撤销：那不是我们排的那一条
        if (Environment.HasShutdownStarted) return;
        if (RunShutdownCommand("/a", out var err)) AppendLog("ℹ 已取消自动关机，电脑将保持开机");
        else AppendLog($"⚠ 取消自动关机失败：{err}（若系统已开始关机，请在命令行执行 shutdown /a）");
    }

    /// <summary>
    /// 调用系统 shutdown.exe。用 SystemDirectory 拼绝对路径而不是裸 "shutdown.exe"，
    /// 避免 PATH 被改动时跑到同名的别的程序上。
    /// </summary>
    static bool RunShutdownCommand(string args, out string error)
    {
        error = "";
        try
        {
            var exe = Path.Combine(Environment.SystemDirectory, "shutdown.exe");
            using var p = Process.Start(new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            });
            if (p is null) { error = "无法启动 shutdown.exe"; return false; }
            // 这几条命令都是立刻返回的；5 秒只是兜底，避免策略拦截时把 UI 线程按死
            if (!p.WaitForExit(5000)) { error = "shutdown.exe 未在 5 秒内返回"; return false; }
            if (p.ExitCode != 0)
            {
                error = $"shutdown.exe 退出码 {p.ExitCode}（可能没有关机权限，或被组策略禁止）";
                return false;
            }
            return true;
        }
        catch (Exception e)
        {
            error = e.Message;
            return false;
        }
    }

    /// <summary>
    /// 关机倒计时弹窗。明确问「是否关机」，并给出「不关机 / 立即关机」两个选择。
    /// 关窗（X / Esc / 不关机）一律按「取消关机」处理 —— 这是唯一安全的方向。
    /// </summary>
    sealed class ShutdownCountdownDialog : Form
    {
        readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
        readonly Label lblSeconds = new()
        {
            AutoSize = true, Location = new Point(18, 52),
            Font = new Font("Microsoft YaHei UI", 20F, FontStyle.Bold), ForeColor = Theme.Accent,
        };
        int remain;

        /// <summary>true = 用户点了「立即关机」（而不是倒计时走完）。</summary>
        public bool Immediate { get; private set; }

        public ShutdownCountdownDialog(int seconds, int done, int failed)
        {
            remain = Math.Max(1, seconds);
            Text = "下载完成 · 是否关机？";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;
            TopMost = true;                 // 用户此时多半在别的窗口里，弹窗必须压在最上层
            ClientSize = new Size(400, 188);
            BackColor = Theme.Surface;
            Font = new Font("Microsoft YaHei UI", 9F);

            Controls.Add(new Label
            {
                Text = "下载队列已全部结束，是否关机？", AutoSize = true, Location = new Point(18, 18),
                Font = Theme.Fonts.Subtitle, ForeColor = Theme.TextPrimary,
            });
            Controls.Add(lblSeconds);
            var info = $"成功 {done}" + (failed > 0 ? $" · 失败 {failed}" : "");
            Controls.Add(new Label
            {
                Text = info + "　（如仍需使用电脑，请点「不关机」）", AutoSize = true,
                Location = new Point(18, 104), Font = Theme.Fonts.Caption, ForeColor = Theme.TextMuted,
            });

            var cancel = Theme.Button("不关机", autoSize: false);
            cancel.Size = new Size(96, 32);
            cancel.Location = new Point(ClientSize.Width - 18 - 96 - 8 - 96, 140);
            cancel.DialogResult = DialogResult.Cancel;
            var now = Theme.Button("立即关机", Theme.Danger, Color.White, autoSize: false);
            now.Size = new Size(96, 32);
            now.Location = new Point(ClientSize.Width - 18 - 96, 140);
            // 立即关机和上面的「取消」同为显式动作：把 Immediate 标好再关窗，
            // 调用方据此决定是补一条 /s /t 0 还是什么都不做（倒计时到点路径）。
            now.Click += (_, _) => { Immediate = true; DialogResult = DialogResult.OK; };
            Controls.Add(cancel);
            Controls.Add(now);

            CancelButton = cancel;
            UpdateSeconds();
            timer.Tick += (_, _) =>
            {
                remain--;
                if (remain <= 0)
                {
                    timer.Stop();
                    DialogResult = DialogResult.OK;   // 与系统倒计时到点对齐，不再补命令
                    Close();
                    return;
                }
                UpdateSeconds();
            };
            // 计时器在窗体关闭后必须停掉释放：它持有窗体引用，留着会让弹窗无法回收
            FormClosed += (_, _) => { timer.Stop(); timer.Dispose(); };
            Shown += (_, _) => timer.Start();
        }

        void UpdateSeconds() => lblSeconds.Text = $"{remain} 秒后自动关机";
    }
}
