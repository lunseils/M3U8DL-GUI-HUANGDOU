namespace M3U8DL;

/// <summary>程序自己的目录约定（配置目录 / 随包工具 / 缓存）。</summary>
internal static class AppPaths
{
    /// <summary>
    /// 配置目录：%APPDATA%\NM3U8DL_GUI。
    /// 优先读 APPDATA 环境变量，这样测试 / 多实例重定向 APPDATA 即可隔离，不会互相覆盖真实配置。
    /// </summary>
    public static string ConfigDir
    {
        get
        {
            var appdata = Environment.GetEnvironmentVariable("APPDATA");
            if (string.IsNullOrEmpty(appdata))
                appdata = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return Path.Combine(appdata, "NM3U8DL_GUI");
        }
    }

    /// <summary>
    /// yt-dlp 的私有缓存目录。默认缓存（%LOCALAPPDATA%\yt-dlp）是全局共享的，
    /// 放在程序目录下既不会污染别的工具，也让「清空缓存」只作用于本程序。
    /// </summary>
    public static string YtDlpCacheDir => Path.Combine(ConfigDir, "cache", "yt-dlp");
}

/// <summary>
/// 第三方引擎定位：PATH → 程序所在目录 → tools 子目录 → bin 子目录。
/// <para>
/// 发布包把 N_m3u8DL-RE.exe / yt-dlp.exe / ffmpeg.exe 放在 exe 同级的 tools\ 下，
/// 只查 PATH 会让「下载即可用」变成空话；源码运行时这些目录通常不存在，自然回落到 PATH。
/// </para>
/// </summary>
internal static class BundledTools
{
    public static string? Find(string name)
    {
        var onPath = PathProbe.Find(name);
        if (onPath is not null) return onPath;

        var names = new List<string> { name };
        if (!Path.HasExtension(name)) names.Add(name + ".exe");

        var baseDir = AppContext.BaseDirectory;
        foreach (var dir in new[] { baseDir, Path.Combine(baseDir, "tools"), Path.Combine(baseDir, "bin") })
        {
            foreach (var n in names)
            {
                try
                {
                    var p = Path.Combine(dir, n);
                    if (File.Exists(p)) return p;
                }
                catch { }
            }
        }
        return null;
    }

    public static string? FindRe() => Find("N_m3u8DL-RE.exe");
    public static string? FindYtDlp() => Find("yt-dlp.exe");
    public static string? FindFfmpeg() => Find("ffmpeg.exe");
}
