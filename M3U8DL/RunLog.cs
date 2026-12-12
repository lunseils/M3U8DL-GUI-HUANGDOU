using System.Text;

namespace M3U8DL;

/// <summary>
/// 详细运行日志：命令行、引擎原始输出、参数探测结果等「排查用」信息只写文件，不进界面。
/// <para>
/// 界面日志改成给人看的（开始 / 进度里程碑 / 完成 / 失败原因），详细输出留在这里。
/// 需要排查时点界面日志卡右上角的「详细日志」直接打开本文件。
/// </para>
/// 路径：%APPDATA%\NM3U8DL_GUI\Logs\yyyy-MM-dd_HH-mm-ss.log，保留最近 20 份。
/// </summary>
internal sealed class RunLog : IDisposable
{
    const int KeepFiles = 20;

    readonly object _lock = new();
    readonly string _stamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
    StreamWriter? _writer;
    bool _failed;
    bool _headerWritten;

    public static string Dir => Path.Combine(AppPaths.ConfigDir, "Logs");

    /// <summary>本次运行的日志文件路径；尚未写入任何内容时为 null。</summary>
    public string? FilePath { get; private set; }

    /// <summary>线程安全；任何失败都静默降级（写日志不能影响下载）。</summary>
    public void Write(string text)
    {
        lock (_lock)
        {
            if (_failed) return;
            try
            {
                if (_writer is null)
                {
                    Directory.CreateDirectory(Dir);
                    Rotate();
                    // 同一秒内起两个实例（或测试里连开多个窗体）不能互相截断：文件名加序号
                    var baseName = System.IO.Path.Combine(Dir, _stamp);
                    FilePath = baseName + ".log";
                    for (var i = 2; File.Exists(FilePath); i++) FilePath = $"{baseName}-{i}.log";
                    // 共享读写：下载还在跑的时候用户就能用「详细日志」打开它、编辑器 / tail 也能读，
                    // 否则不是独占就是被占用，排查时连文件都打不开。
                    var stream = new FileStream(FilePath, FileMode.Create, FileAccess.Write,
                                                FileShare.ReadWrite | FileShare.Delete);
                    // 必须 AutoFlush：日志文件要能被「边下边看」（用户点「详细日志」、tail 跟随），
                    // 攒批写会让这些场景读到空文件。代价可控 —— StreamWriter.AutoFlush 只是把
                    // 字符缓冲推进 FileStream 再 WriteFile 到系统缓存，不是 fsync。
                    _writer = new StreamWriter(stream, new UTF8Encoding(false))
                    {
                        AutoFlush = true,
                    };
                }
                if (!_headerWritten)
                {
                    _headerWritten = true;
                    _writer.WriteLine($"# M3U8DL 详细日志 · {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
                    _writer.WriteLine($"# 版本 {typeof(RunLog).Assembly.GetName().Version} · {Environment.OSVersion}");
                    _writer.WriteLine(new string('-', 72));
                }
                var stamp = $"[{DateTime.Now:HH:mm:ss.fff}] ";
                // 绝大多数调用是单行：省掉 Replace + Split 的两次分配（这是每行都会走的路径）
                if (text.IndexOf('\n') < 0) _writer.WriteLine(stamp + text);
                else
                    foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
                        _writer.WriteLine(stamp + line);
            }
            catch
            {
                // 磁盘满 / 目录被占：关掉文件日志，界面照常工作
                _failed = true;
                try { _writer?.Dispose(); } catch { }
                _writer = null;
            }
        }
    }

    public void Flush()
    {
        lock (_lock)
        {
            try { _writer?.Flush(); } catch { }
        }
    }

    /// <summary>只保留最近 <see cref="KeepFiles"/> 份日志，其余删除。</summary>
    static void Rotate()
    {
        try
        {
            var files = new DirectoryInfo(Dir).GetFiles("*.log")
                                               .OrderByDescending(f => f.LastWriteTimeUtc)
                                               .Skip(KeepFiles)
                                               .ToList();
            foreach (var f in files)
                try { f.Delete(); } catch { }
        }
        catch { }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            try { _writer?.Dispose(); } catch { }
            _writer = null;
        }
    }
}
