using System.Text;
using System.Windows.Forms;

namespace M3U8DL;

/// <summary>
/// 兜住所有没被接住的异常，并落到 <c>%APPDATA%\NM3U8DL_GUI\Logs\crash-*.log</c>。
/// <para>
/// 为什么非有不可：内置浏览器是独立的 Chromium 进程，它出问题（渲染进程崩溃、主进程退出、
/// 内存耗尽）时异常会飘到界面线程上，而 WinForms 默认既不打日志也不提示 —— 用户只看到
/// 「浏览器崩了，程序也没了」，事后完全无法定位。现在至少有三样东西：
/// 一份带版本号和调用栈的崩溃日志、一条明确的界面提示、以及「继续运行」的机会。
/// </para>
/// </summary>
internal static class CrashGuard
{
    static int _uiReported;

    public static void Install()
    {
        // 让界面线程的异常走 ThreadException，而不是直接把进程带走
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => OnUiException(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => OnFatal(e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Write("后台任务未观察异常", e.Exception);
            e.SetObserved();
        };
    }

    static void OnUiException(Exception? ex)
    {
        var path = Write("界面线程异常", ex);
        // 只提示一次：同一个故障反复弹窗比崩溃还烦
        if (Interlocked.Exchange(ref _uiReported, 1) != 0) return;
        try
        {
            MessageBox.Show(
                "程序遇到一个内部错误，已记录到日志：\n" + path +
                "\n\n若内置浏览器白屏或按钮无响应，切到「浏览器」页重新加载一次即可恢复。\n" +
                "问题反复出现时请把这个日志文件发给开发者。",
                "M3U8DL 内部错误", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch { /* 连弹窗都失败就算了，日志已经落盘 */ }
    }

    static void OnFatal(Exception? ex)
    {
        var path = Write("进程级未处理异常", ex);
        // 进程级异常无法拦下，但至少让文件写完再退出
        try { Console.Error.WriteLine("[M3U8DL] 致命错误，详见 " + path); } catch { }
    }

    /// <summary>写一份崩溃日志。任何失败都静默，绝不能让「记录崩溃」本身再崩一次。</summary>
    public static string Write(string title, Exception? ex)
    {
        // 同时记进退出时间线：崩溃后进程可能马上消失，只看 crash-*.log 分不清
        // 「是这次崩溃导致的退出」还是「崩溃后又被别的什么东西结束掉」。
        RunTrace.Mark($"[崩溃] {title}：{ex?.GetType().Name ?? "无异常对象"}");
        var dir = RunLog.Dir;
        var path = Path.Combine(dir, $"crash-{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.log");
        try
        {
            Directory.CreateDirectory(dir);
            for (var i = 2; File.Exists(path); i++)
                path = Path.Combine(dir, $"crash-{DateTime.Now:yyyy-MM-dd_HH-mm-ss}-{i}.log");

            var sb = new StringBuilder();
            sb.AppendLine($"# M3U8DL 崩溃日志 · {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine($"# 版本 {Application.ProductVersion} · {Environment.OSVersion} · .NET {Environment.Version}");
            sb.AppendLine("# " + title);
            sb.AppendLine(new string('-', 60));
            if (ex is null) sb.AppendLine("（没有附带异常对象）");
            else
            {
                for (var cur = ex; cur is not null; cur = cur.InnerException)
                {
                    sb.AppendLine($"{cur.GetType().FullName}: {cur.Message}");
                    sb.AppendLine(cur.StackTrace ?? "（无调用栈）");
                    if (cur.InnerException is not null) sb.AppendLine("--- 内部异常 ---");
                }
            }
            using var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite);
            using var sw = new StreamWriter(fs, Encoding.UTF8);
            sw.Write(sb.ToString());
        }
        catch { /* 落盘失败不影响主流程 */ }
        return path;
    }
}
