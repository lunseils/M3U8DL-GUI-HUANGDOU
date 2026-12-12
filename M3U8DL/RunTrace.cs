using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace M3U8DL;

/// <summary>
/// 运行痕迹：判断「上一次到底是不是正常退出的」。
/// <para>
/// 为什么非要有：程序「无声消失」时，三种死法留下的痕迹完全不同 ——
/// <list type="bullet">
///   <item>托管异常 → <see cref="CrashGuard"/> 写 <c>crash-*.log</c>；</item>
///   <item>原生崩溃 / 栈溢出 → Windows 写 Application Error 与 WER 报告；</item>
///   <item>被外部强杀（任务管理器结束进程、脚本 Stop-Process、注销/重启）→ <b>什么都不留</b>。</item>
/// </list>
/// 用户只能报「闪退」，而第三种恰恰最常见（自动化收尾脚本、安全软件、手动结束后台进程）。
/// 现在启动时留一份带 PID 与启动时间的痕迹，正常退出时删掉；下次启动发现残留、
/// 且那个 PID 已经不在，就能在日志里明确写「上次是被强行终止的，不是崩溃」。
/// </para>
/// </summary>
internal static class RunTrace
{
    sealed class State
    {
        public int Pid { get; set; }
        public string StartedAt { get; set; } = "";
        public string Version { get; set; } = "";
    }

    static readonly JsonSerializerOptions Opts = new() { WriteIndented = true };

    static string StatePath => Path.Combine(RunLog.Dir, "run-state.json");

    /// <summary>
    /// 开始本次运行并返回「上次未正常退出」的说明；上次是正常退出（或首次运行）时返回 null。
    /// 任何失败都静默 —— 诊断能力不能反过来影响启动。
    /// </summary>
    public static string? Begin()
    {
        string? stale = null;
        try
        {
            if (File.Exists(StatePath))
            {
                var old = JsonSerializer.Deserialize<State>(File.ReadAllText(StatePath));
                if (old is not null && old.Pid > 0 && !IsOurProcessAlive(old.Pid))
                {
                    var started = DateTime.TryParse(old.StartedAt, out var t) ? t : DateTime.MinValue;
                    var lived = started == DateTime.MinValue
                        ? "未知"
                        : $"{(DateTime.Now - started).TotalSeconds:F0} 秒";
                    stale = $"上次运行未正常结束：PID {old.Pid} 已被强制终止" +
                            $"（启动于 {old.StartedAt}，存活约 {lived}）。" +
                            "这不是程序崩溃 —— 崩溃会留下 crash-*.log 和 Windows 错误报告；" +
                            "被任务管理器结束、脚本 Stop-Process、系统注销/重启才会这样。";
                }
            }
        }
        catch { }

        try
        {
            Directory.CreateDirectory(RunLog.Dir);
            var me = new State
            {
                Pid = Environment.ProcessId,
                StartedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                Version = typeof(RunTrace).Assembly.GetName().Version?.ToString() ?? "?",
            };
            File.WriteAllText(StatePath, JsonSerializer.Serialize(me, Opts));
        }
        catch { }

        return stale;
    }

    /// <summary>正常退出时收尾：删掉痕迹，下次启动才不会误报「上次未正常结束」。</summary>
    public static void End()
    {
        try { if (File.Exists(StatePath)) File.Delete(StatePath); } catch { }
    }

    /// <summary>
    /// 追加一条「退出时间线」标记。**专为定位「进程无声消失」而设**。
    /// <para>
    /// 为什么用追加文件而不是日志：进程消失时可能连 <see cref="RunLog"/> 的 StreamWriter
    /// 都来不及 flush（被 TerminateProcess 时连 Dispose 都不执行）。这里每条都独立
    /// 打开-写入-关闭，写一条就落一条，代价是每次多一次系统调用，只在启动/退出这种
    /// 低频路径上调用，完全划算。
    /// </para>
    /// <para>
    /// 判读方法：退出后看 <c>exit-trace.log</c> 最后几条 ——
    /// 有「FormClosing」= 有人关窗；有「Dispose」= 正常销毁；
    /// 有「Application.Run 已返回」而前者缺失 = 消息循环被 WM_QUIT 提前打断（可在程序内修）；
    /// 一条都没有 = 进程被硬杀或原生崩溃（托管代码没机会执行）。
    /// </para>
    /// </summary>
    public static void Mark(string what)
    {
        try
        {
            Directory.CreateDirectory(RunLog.Dir);
            var path = Path.Combine(RunLog.Dir, "exit-trace.log");
            // 只留最近一段：这个文件是给「刚刚那次异常退出」看的，不需要历史考古。
            try
            {
                var fi = new FileInfo(path);
                if (fi.Exists && fi.Length > 256 * 1024) fi.Delete();
            }
            catch { }
            var line = $"[{DateTime.Now:HH:mm:ss.fff}] PID {Environment.ProcessId} · {what}{Environment.NewLine}";
            File.AppendAllText(path, line, new UTF8Encoding(false));
        }
        catch { }
    }

    /// <summary>
    /// 那个 PID 现在还是本程序吗。只判「进程存在」不够：PID 会被系统复用，
    /// 半小时后重启程序很可能拿到同一个号，那时旧痕迹明明该判失效却会被当成还活着。
    /// </summary>
    static bool IsOurProcessAlive(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited &&
                   p.ProcessName.Contains("M3U8DL", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }
}
