using System.Text.Json;

namespace M3U8DL.Browser;

/// <summary>
/// 从接口 / 内嵌 JSON 里解析「集号 → 播放地址」。
/// <para>
/// 为什么要单独一个解析器：很多站（2048 实测、香蕉 / aibyq 的 <c>.ep</c> 结构同类）在详情页
/// 一次性把<b>整季</b>地址返回给前端 ——
/// <c>GET /api/v1/short-dramas/176</c> 的 <c>data.episodes[]</c> 每项带 <c>episodeNo</c> 与 <c>videoUrl</c>。
/// 原来只把响应体当纯文本扫地址，七条流全部落在「当前页 = 第 1 集」上，
/// 结果就是「7 条流但覆盖 1 集」、完整性校验一直报缺 6 集。
/// </para>
/// <para>
/// 解析原则（宁可漏，不可错）：只在「同一个对象里既有地址字段又有集号字段」时采用；
/// 没有集号但父级键明显是分集数组（<c>episodes</c> / <c>episodeList</c>）时，按下标 +1 计。
/// </para>
/// </summary>
internal static class EpisodeJson
{
    static readonly string[] UrlKeys =
    [
        "videoUrl", "video_url", "m3u8Url", "m3u8_url", "m3u8", "hlsUrl", "hls_url", "hls",
        "playUrl", "play_url", "src", "file", "url", "video", "source"
    ];

    static readonly string[] EpKeys =
    [
        "episodeNo", "episode_no", "episodeNumber", "episode_number", "episodeNum", "episode_num",
        "ep", "episode", "number", "no", "index", "sort", "order"
    ];

    /// <summary>父级键明显是「分集数组」时才允许按下标计集号。</summary>
    static bool IsEpisodeArrayKey(string key)
        => key.Contains("episode", StringComparison.OrdinalIgnoreCase)
           || key.Contains("episodes", StringComparison.OrdinalIgnoreCase)
           || key.Equals("eps", StringComparison.OrdinalIgnoreCase)
           || key.Equals("videos", StringComparison.OrdinalIgnoreCase);

    public static List<(int Ep, string Url)> Parse(string? json)
    {
        var result = new List<(int, string)>();
        if (string.IsNullOrWhiteSpace(json) || json.Length < 2) return result;
        var text = json.Trim();
        if (text[0] != '{' && text[0] != '[') return result;
        try
        {
            using var doc = JsonDocument.Parse(text);
            Walk(doc.RootElement, "", 0, result);
        }
        catch { return result; }

        // 同一集多个地址（多线路）保留：完整性校验按集号算，去重按地址算
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return result
            .Where(x => x.Item1 > 0 && x.Item2.Length > 0)
            .Where(x => seen.Add(x.Item1 + "|" + x.Item2))
            .ToList();
    }

    static void Walk(JsonElement node, string key, int depth, List<(int, string)> sink)
    {
        if (depth > 6) return;
        switch (node.ValueKind)
        {
            case JsonValueKind.Object:
                {
                    var url = PickUrl(node);
                    var ep = PickEpisode(node);
                    if (url.Length > 0 && ep > 0) sink.Add((ep, url));
                    foreach (var p in node.EnumerateObject())
                        Walk(p.Value, p.Name, depth + 1, sink);
                    break;
                }
            case JsonValueKind.Array:
                {
                    var byIndex = IsEpisodeArrayKey(key);
                    var i = 0;
                    foreach (var item in node.EnumerateArray())
                    {
                        if (i > 500) break;
                        if (item.ValueKind == JsonValueKind.Object)
                        {
                            var url = PickUrl(item);
                            var ep = PickEpisode(item);
                            // 数组里没有集号字段：仅当父级键是 episodes 这类分集数组时按下标计
                            if (url.Length > 0 && ep <= 0 && byIndex) ep = i + 1;
                            if (url.Length > 0 && ep > 0) sink.Add((ep, url));
                            Walk(item, key, depth + 1, sink);
                        }
                        else if (item.ValueKind == JsonValueKind.Array || item.ValueKind == JsonValueKind.Object)
                        {
                            Walk(item, key, depth + 1, sink);
                        }
                        i++;
                    }
                    break;
                }
        }
    }

    static string PickUrl(JsonElement obj)
    {
        foreach (var k in UrlKeys)
        {
            if (!obj.TryGetProperty(k, out var v)) continue;
            if (v.ValueKind != JsonValueKind.String) continue;
            var s = (v.GetString() ?? "").Trim();
            if (s.Length == 0) continue;
            // 只认播放清单：接口 JSON 里的封面 / 分享页 / 跳转地址也带 url 字段，混进来就是错行
            if (s.Contains(".m3u8", StringComparison.OrdinalIgnoreCase) ||
                s.Contains(".mpd", StringComparison.OrdinalIgnoreCase)) return s;
        }
        return "";
    }

    static int PickEpisode(JsonElement obj)
    {
        foreach (var k in EpKeys)
        {
            if (!obj.TryGetProperty(k, out var v)) continue;
            switch (v.ValueKind)
            {
                case JsonValueKind.Number when v.TryGetInt32(out var n) && n > 0 && n < 3000:
                    return n;
                case JsonValueKind.String when int.TryParse(v.GetString(), out var sn) && sn > 0 && sn < 3000:
                    return sn;
            }
        }
        return 0;
    }
}
