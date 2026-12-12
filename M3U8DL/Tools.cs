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
/// 第三方引擎定位：程序所在目录 → tools 子目录 → bin 子目录 → PATH。
/// <para>
/// 顺序很重要：以前先查 PATH，用户机器上留着一个旧的 <c>…\publish\tools\N_m3u8DL-RE.exe</c>
/// 就会被优先选中，出现「yt-dlp 用发布包里的、RE 用旧目录里的」这种混搭。
/// 随包工具与程序一起发布，就该优先于环境里残留的同名程序。
/// </para>
/// </summary>
internal static class BundledTools
{
    public static string? Find(string name)
    {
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
        return PathProbe.Find(name);
    }

    public static string? FindYtDlp() => Find("yt-dlp.exe");
    public static string? FindFfmpeg() => Find("ffmpeg.exe");
}
