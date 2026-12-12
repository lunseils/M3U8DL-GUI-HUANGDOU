using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace M3U8DL.Browser;

/// <summary>一条收藏（书签）。</summary>
internal sealed class Favorite
{
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
    /// <summary>
    /// 所在文件夹。现在只剩一个文件夹（<see cref="Favorites.Folder"/>）；
    /// 字段保留是为了兼容旧 favorites.json，加载时会被无条件归一。
    /// </summary>
    public string Group { get; set; } = "";
}

/// <summary>
/// 内置浏览器的收藏夹：单一文件夹「AI短剧」。
/// <para>
/// 需求变更（本轮）：取消「导入 Edge」——上一版把 Edge 的整棵书签树（软路由 / EMBY / VPN 机场…）
/// 全搬了进来，收藏夹抽屉里翻十屏都找不到剧站。现在只认一个文件夹：
/// 加载时把不属于「AI短剧」的条目丢掉并按需回写，新收藏一律进这个文件夹。
/// </para>
/// <para>
/// 存 <c>%APPDATA%\NM3U8DL_GUI\favorites.json</c>：与 settings.json / tasks.json 同目录，
/// 同一套 APPDATA 隔离规则，测试或多实例重定向 APPDATA 时互不干扰。
/// </para>
/// </summary>
internal static class Favorites
{
    /// <summary>唯一的文件夹名。收藏夹只显示、只保存这个文件夹里的条目。</summary>
    public const string Folder = "AI短剧";

    static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    static string FilePath => Path.Combine(AppPaths.ConfigDir, "favorites.json");

    /// <summary>
    /// 读收藏夹。只返回「AI短剧」文件夹的条目（分组归一为该名）。
    /// 发现文件里混着别的分组时，顺手回写一份干净的 —— 下次启动不必再过滤。
    /// </summary>
    public static List<Favorite> Load()
    {
        List<Favorite> all;
        try
        {
            if (!File.Exists(FilePath)) return [];
            all = JsonSerializer.Deserialize<List<Favorite>>(
                File.ReadAllText(FilePath, Encoding.UTF8), JsonOpts) ?? [];
        }
        catch { return []; }

        var kept = new List<Favorite>(all.Count);
        foreach (var f in all)
        {
            if (f is null || string.IsNullOrWhiteSpace(f.Url)) continue;
            if (!InFolder(f)) continue;
            f.Group = Folder;
            kept.Add(f);
        }
        // 有被裁掉的（旧版 Edge 导入的其它分组）就落盘一次，让文件和界面一致
        if (kept.Count != all.Count && all.Count > 0) Save(kept);
        return kept;
    }

    /// <summary>条目是否属于「AI短剧」文件夹：分组名包含该词即算（兼容「收藏夹栏/AI短剧」这类旧写法）。</summary>
    static bool InFolder(Favorite f)
        => !string.IsNullOrWhiteSpace(f.Group) &&
           f.Group.Contains(Folder, StringComparison.OrdinalIgnoreCase);

    public static void Save(IEnumerable<Favorite> items)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.ConfigDir);
            var list = items.ToList();
            foreach (var f in list) f.Group = Folder;
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(list, JsonOpts), new UTF8Encoding(false));
            File.Move(tmp, FilePath, true);
        }
        catch { /* 收藏夹写不进去不影响浏览与下载 */ }
    }

    /// <summary>URL 归一化：只用于判重（去掉结尾斜杠与 fragment）。</summary>
    public static string Normalize(string url)
    {
        var s = (url ?? "").Trim();
        var hash = s.IndexOf('#');
        if (hash > 0) s = s[..hash];
        return s.TrimEnd('/').ToLowerInvariant();
    }

    public static bool Contains(IEnumerable<Favorite> list, string url)
    {
        var key = Normalize(url);
        return list.Any(f => Normalize(f.Url) == key);
    }
}
