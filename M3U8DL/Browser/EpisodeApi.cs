using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace M3U8DL.Browser;

/// <summary>
/// 一个「逐集取址」播放接口适配器（来自 <c>browser-extension/config/episode-apis.json</c>）。
/// </summary>
internal sealed class EpisodeApiAdapter
{
    public string Id { get; init; } = "";
    public string Site { get; init; } = "";
    public IReadOnlyList<string> Hosts { get; init; } = [];

    /// <summary>
    /// 取址形态：
    /// <list type="bullet">
    ///   <item><c>edge</c>：走站点的 <c>/api/edge/request</c> 信封（外层 POST 里带 method / path / body，body 是 base64）；</item>
    ///   <item><c>post</c>：直接 POST 目标路径，一集一问；</item>
    ///   <item><c>season</c>：<b>一次请求返回整季清单</b>（<c>episodes[].videoUrl</c>），不用逐集问。</item>
    /// </list>
    /// </summary>
    public string Kind { get; init; } = "";

    public string Path { get; init; } = "";
    public string Body { get; init; } = "";
    public string IdPattern { get; init; } = "";
    public string IdFallbackPattern { get; init; } = "";
    public IReadOnlyList<string> M3u8Paths { get; init; } = [];

    /// <summary>从页面 JSON 取每集分集 ID，格式 <c>元素ID|数组键|字段名</c>（如 <c>page-data|player_episodes|id</c>）。</summary>
    public string Chapters { get; init; } = "";

    /// <summary>
    /// 选集网格兜底：页内 JSON 没有分集表时，按选择器取每个元素上的分集 ID 属性。
    /// 香蕉的播放页就是这种情况 —— <c>#page-data</c> 只有一条「当前集」时靠 <c>[data-ep-list] li[data-chapter-id]</c>。
    /// </summary>
    public string ChaptersDom { get; init; } = "";
    public string ChaptersDomAttr { get; init; } = "";

    public IReadOnlyDictionary<string, string> Headers { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    public string TokenFrom { get; init; } = "";
    public string DeviceFrom { get; init; } = "";
    public bool YouthHeader { get; init; }
    public int MaxEps { get; init; } = 80;

    /// <summary>URL 里取不到剧 ID 时的兜底：页面元素属性（香蕉的 <c>&lt;video data-id&gt;</c>）。</summary>
    public string IdSelector { get; init; } = "";
    public string IdAttr { get; init; } = "";

    /// <summary>
    /// <b>从页面 JSON 取剧 ID</b>，格式 <c>元素ID|取值</c>。取值有两种：
    /// <list type="bullet">
    ///   <item>普通字段（支持点路径），如 <c>page-data|id</c> —— 香蕉详情页的 content_id 就在这里，页面上根本没有 <c>&lt;video&gt;</c>；</item>
    ///   <item><c>@nuxt:锚字段:取值字段</c>，如 <c>__NUXT_DATA__|@nuxt:episodes:id</c> —— Nuxt 的 payload 是
    ///         「扁平数组 + 下标引用」，得先找含锚字段的对象再解引用。妈妈的 <c>dramaId</c> 只在这里。</item>
    /// </list>
    /// </summary>
    public string IdJson { get; init; } = "";

    /// <summary>跨域接口的 origin（空 = 同源）。2048 的清单接口在另一个域上，但对方 <c>Access-Control-Allow-Origin</c> 放行站点域。</summary>
    public string ApiOrigin { get; init; } = "";

    /// <summary><c>season</c>：响应里分集数组的路径（如 <c>data.episodes</c>）。</summary>
    public string EpisodesPath { get; init; } = "";
    public string EpNoField { get; init; } = "";
    public string EpUrlField { get; init; } = "";

    /// <summary>
    /// <c>season</c> 的请求方式（<c>GET</c> / <c>POST</c>，默认 GET）。
    /// <para>野果的 <c>/api.php/api/playlet/play</c> 只收表单 POST，一次就回整季
    /// <c>data.episodeAll[].video_url</c>；GET 它只给 404 页。</para>
    /// </summary>
    public string SeasonMethod { get; init; } = "GET";

    /// <summary>
    /// <c>season</c> 走 POST 时的表单体模板（<c>&amp;</c> 分隔，支持 <c>{id}</c> <c>{ep}</c> <c>{host}</c>）。
    /// 野果要求带站点自己的 <c>bundleId</c> / <c>via</c> / <c>oauth_id</c> 等固定字段，
    /// 少了不报错但返回 <c>data</c> 为空 —— 所以整串由配置给，不在代码里拼。
    /// </summary>
    public string SeasonBody { get; init; } = "";

    /// <summary>
    /// 响应体加密：配置了就先解密再解析（野果的接口把整个 JSON 用 AES-CBC/Pkcs7 封在 <c>data</c> 里）。
    /// </summary>
    public ApiCrypto? Crypto { get; init; }

    /// <summary>
    /// <c>season</c>：响应里剧名的路径（如 <c>data.episodes.0.title</c>）。
    /// <para>
    /// 2048 的页面标题会在 SPA 路由切换时被站点改写成站名（实测同一部剧两次分析，
    /// 一次是「2048原创 -小姨和妈妈一起欺负我 第1集 - AI短剧」，一次只剩「2048 AI短剧」），
    /// 而 og:title 是站点 SEO 描述、页面里也没有 h1 —— 只有接口给的
    /// 「小姨和妈妈一起欺负我：第1集」是稳定的。剧名错会一路带进文件名与收藏夹。
    /// </para>
    /// </summary>
    public string TitlePath { get; init; } = "";

    /// <summary>
    /// <c>season</c>：裸 CDN 地址 → 解码代理的模板（<c>{path}</c> 为去掉前导斜杠的路径）。
    /// 2048 的 <c>jpd/jpe/jpf</c> 裸地址不带任何鉴权参数，直接请求必 403，
    /// 只能走站点的 <c>/api/resource-pool/m3u8/decode/by/path</c> 换一张分片带 auth_key 的清单。
    /// </summary>
    public string ProxyPath { get; init; } = "";
    /// <summary>哪些路径需要改写（正则，匹配去掉前导斜杠后的路径）。</summary>
    public string ProxyMatch { get; init; } = "";
    /// <summary>预览类路径（<c>short-drama-preview/…</c>）走另一个代理。</summary>
    public string PreviewProxyPath { get; init; } = "";
    public string PreviewMatch { get; init; } = "";

    public string EdgeEnvelope { get; init; } = "";

    /// <summary>
    /// 优先走 <b>HTTP 直取</b>（见 <see cref="EpisodeApiHttp"/>）而不是页内 fetch。
    /// 只在站点会主动卡死渲染进程主线程时才需要打开：香蕉 xjdj01 就是这样 —— 播放页加载几秒后
    /// <c>Runtime.evaluate</c> 与 <c>Network.getResponseBody</c> 一起超时，页内 fetch 完全没法用，
    /// 但它的播放接口本身不需要会话，裸 POST 就能拿到带签名的清单。
    /// </summary>
    public bool HttpMode { get; init; }

    /// <summary>主机名是否属于这个适配器（<c>bf4a33.mcdkghtu.cc</c> 命中 <c>mcdkghtu.cc</c>）。</summary>
    public bool Matches(string host)
    {
        if (host.Length == 0) return false;
        foreach (var h in Hosts)
        {
            if (h.Length == 0) continue;
            if (host.Equals(h, StringComparison.OrdinalIgnoreCase)) return true;
            if (host.EndsWith("." + h, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }
}

/// <summary>
/// 接口响应解密（AES-CBC + PKCS7）。
/// <para>
/// 野果的 <c>api.php</c> 系列接口把整份 JSON 加密后塞进 <c>data</c>（就是个 base64 串）。
/// 浏览器里由站点自己的 CryptoJS 解（<c>_nuxt/tcL0w_o_2.js</c> 与 <c>Be02jCBd.js</c> 那套），
/// 密钥硬编码在前端 chunk <c>_nuxt/BIgYouz_.js</c> 里。C# 侧自己解，
/// 就不用为了拿地址把整季塞进一次 CDP 求值（一次 43 集求值会撞 6 秒上限，柚子踩过）。
/// </para>
/// <para>
/// 不看 HTTPS 的加密强度：这把钥匙是公开在前端包里的，站点也知道它挡不住谁，
/// 只是让「直接 curl 接口」的人拿不到明文。
/// </para>
/// </summary>
internal sealed class ApiCrypto
{
    /// <summary>仅 CBC 有实现；写别的值直接判不加密，免得悄悄解出乱码。</summary>
    public string Mode { get; init; } = "CBC";
    public string Padding { get; init; } = "Pkcs7";

    public string Key { get; init; } = "";
    public string Iv { get; init; } = "";

    /// <summary>密文在响应 JSON 里的路径（野果是 <c>data</c>；空 = 整个响应体就是 base64）。</summary>
    public string DataPath { get; init; } = "data";

    public bool Active =>
        Key.Length > 0 && Iv.Length > 0 && Mode.Equals("CBC", StringComparison.OrdinalIgnoreCase);

    /// <summary>把响应原文解成明文 JSON。失败返回 false（调用方按「形状不对」处理，不猜）。</summary>
    public bool TryDecrypt(string response, out string plain)
    {
        plain = "";
        if (!Active || response.Length == 0) return false;

        var b64 = response;
        if (DataPath.Length > 0)
        {
            try
            {
                using var doc = JsonDocument.Parse(response);
                if (!doc.RootElement.TryGetProperty(DataPath, out var el) ||
                    el.ValueKind != JsonValueKind.String) return false;
                b64 = el.GetString() ?? "";
            }
            catch { return false; }
        }

        // 站点前端自己也会做这一步：JSON 里被转义的 base64 有时带空格，要还原成 '+'
        b64 = b64.Trim().Replace(' ', '+');
        if (b64.Length == 0) return false;

        byte[] cipher;
        try { cipher = Convert.FromBase64String(b64); }
        catch { return false; }
        if (cipher.Length == 0 || cipher.Length % 16 != 0) return false;

        var key = KeyBytes(Key);
        var iv = KeyBytes(Iv);
        if (key.Length is not (16 or 24 or 32) || iv.Length != 16) return false;

        try
        {
            using var aes = Aes.Create();
            aes.Key = key;
            aes.IV = iv;
            aes.Mode = CipherMode.CBC;
            aes.Padding = Padding.Equals("None", StringComparison.OrdinalIgnoreCase)
                ? System.Security.Cryptography.PaddingMode.None
                : System.Security.Cryptography.PaddingMode.PKCS7;
            using var dec = aes.CreateDecryptor();
            var raw = dec.TransformFinalBlock(cipher, 0, cipher.Length);
            plain = Encoding.UTF8.GetString(raw).Trim('\0', '\uFEFF', ' ', '\r', '\n');
            return plain.Length > 0;
        }
        catch { return false; }
    }

    /// <summary>
    /// 站点前端把密钥写成「下划线分隔的 charCode」（<c>107_101_121</c> = <c>key</c>，见 <c>BIgYouz_.js</c>），
    /// 配置里两种写法都收：纯数字串按 charCode 还原，其余按 UTF-8 原样。
    /// </summary>
    static byte[] KeyBytes(string s)
    {
        if (!s.Contains('_')) return Encoding.UTF8.GetBytes(s);
        var parts = s.Split('_', StringSplitOptions.RemoveEmptyEntries);
        var bytes = new byte[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], out var code) || code is < 0 or > 255) return [];
            bytes[i] = (byte)code;
        }
        return bytes;
    }
}

/// <summary>
/// 接口型站点的「逐集取址」引擎：把原项目油猴脚本里那段「播放接口直读」原样移植到内置浏览器。
/// <para>
/// 为什么必须这么做（第 1 集长期抓不到的根因）：黄桃 / 黄瓜 / 香蕉 / 妈妈这类站的页面里
/// <b>没有任何 m3u8</b> —— <c>&lt;video&gt;</c> 是 MSE 的 blob 地址，地址由播放器向播放接口
/// 换回来的，而且签名绑集号。原来的逐集流程是「打开分集页 → 点播放 → 等播放器自己发流 →
/// CDP 嗅探」，于是第 1 集最吃亏：
/// </para>
/// <list type="number">
///   <item>第 1 集页往往挂着整屏插播广告 / 「点击播放」遮罩，播放器压根不初始化，一条流都不发；</item>
///   <item>第 1 集的地址常常就是「基址」（<c>/video/{id}/</c>），和详情页、和 301 跳转页混在一起；</item>
///   <item>抢在播放器之前把清单预加载掉，嗅探器还可能把相邻集标错集号。</item>
/// </list>
/// <para>
/// 脚本的解法是<b>不碰播放器</b>：直接按站点自己的播放接口问「第 N 集给我哪个 m3u8」，
/// 拿到的就是带签名的真地址，第 1 集和第 20 集没有任何区别。这里照抄，并且仍然是
/// <b>在页面上下文里 fetch</b>（同源、自动带 Cookie、站点 edge runtime 会自己补设备头），
/// 而不是从 C# 发 HTTP —— 后者拿不到站点会话，签名也过不了。
/// </para>
/// <para>
/// 与站点脚本的关系：这条路是<b>原生实现</b>，不注入、不依赖 <c>config/*.js</c> 是否可用，
/// 满足「一键分析不运行油猴脚本」这条需求；脚本坏了也不影响它。
/// </para>
/// </summary>
internal static class EpisodeApis
{
    static readonly object Gate = new();
    static List<EpisodeApiAdapter> _all = [];
    static string _dir = "";
    static string _sig = "";
    static bool _loaded;

    /// <summary>每次求值最多问多少集：一次 20 集（并发 3，每集 0.2~0.5 秒）约 2~4 秒，
    /// 单次 CDP 求值不会被拖到超时；超过就分块，前一块的结果先入库。</summary>
    public const int ChunkSize = 20;

    /// <summary>并发数：站点接口能扛，但再高就开始 429 / 空响应（脚本里也是 3）。</summary>
    public const int Concurrency = 3;

    /// <summary>配置文件路径（不存在时为空串）。</summary>
    public static string ConfigPath
    {
        get
        {
            foreach (var dir in SiteScriptLibrary.CandidateDirs())
            {
                var p = System.IO.Path.Combine(dir, "episode-apis.json");
                if (File.Exists(p)) return p;
            }
            return "";
        }
    }

    public static IReadOnlyList<EpisodeApiAdapter> All
    {
        get { lock (Gate) { Load(); return _all; } }
    }

    public static void Reload()
    {
        lock (Gate) { _loaded = false; _sig = ""; Load(); }
    }

    public static EpisodeApiAdapter? For(string url)
    {
        var host = SiteScriptLibrary.HostOf(url);
        if (host.Length == 0) return null;
        foreach (var a in All)
            if (a.Matches(host)) return a;
        return null;
    }

    static void Load()
    {
        var path = ConfigPath;
        var sig = "";
        try { sig = path.Length > 0 ? path + ":" + new FileInfo(path).LastWriteTimeUtc.Ticks : ""; } catch { }
        if (_loaded && sig == _sig) return;
        _loaded = true;
        _sig = sig;
        _all = [];
        if (path.Length == 0) return;
        try
        {
            _dir = System.IO.Path.GetDirectoryName(path) ?? "";
            using var doc = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
            if (!doc.RootElement.TryGetProperty("apis", out var arr) || arr.ValueKind != JsonValueKind.Array) return;
            foreach (var e in arr.EnumerateArray())
            {
                var kind = Str(e, "kind").ToLowerInvariant();
                if (kind != "edge" && kind != "post" && kind != "season") continue;
                var p = Str(e, "path");
                if (p.Length == 0) continue;
                var hosts = StrList(e, "hosts");
                if (hosts.Count == 0) continue;
                _all.Add(new EpisodeApiAdapter
                {
                    Id = Str(e, "id"),
                    Site = Str(e, "site"),
                    Hosts = hosts,
                    Kind = kind,
                    Path = p,
                    Body = Str(e, "body"),
                    IdPattern = Str(e, "idPattern"),
                    IdFallbackPattern = Str(e, "idFallbackPattern"),
                    M3u8Paths = StrList(e, "m3u8Paths"),
                    Chapters = Str(e, "chapters"),
                    ChaptersDom = Str(e, "chaptersDom"),
                    ChaptersDomAttr = Str(e, "chaptersDomAttr"),
                    Headers = StrMap(e, "headers"),
                    TokenFrom = Str(e, "tokenFrom"),
                    DeviceFrom = Str(e, "deviceFrom"),
                    YouthHeader = Bool(e, "youthHeader"),
                    MaxEps = Int(e, "maxEps", 80),
                    IdSelector = Str(e, "idSelector"),
                    IdAttr = Str(e, "idAttr"),
                    IdJson = Str(e, "idJson"),
                    ApiOrigin = Str(e, "apiOrigin"),
                    EpisodesPath = Str(e, "episodesPath"),
                    EpNoField = Str(e, "epNoField"),
                    EpUrlField = Str(e, "epUrlField"),
                    SeasonMethod = Str(e, "seasonMethod").Length > 0 ? Str(e, "seasonMethod") : "GET",
                    SeasonBody = Str(e, "seasonBody"),
                    Crypto = ReadCrypto(e),
                    TitlePath = Str(e, "titlePath"),
                    ProxyPath = Str(e, "proxyPath"),
                    ProxyMatch = Str(e, "proxyMatch"),
                    PreviewProxyPath = Str(e, "previewProxyPath"),
                    PreviewMatch = Str(e, "previewMatch"),
                    EdgeEnvelope = Str(e, "edgeEnvelope"),
                    // 表单 POST 的 season（野果）页内脚本不实现：直接钉到 HTTP 通道，
                    // 免得漏写 httpMode 时退化成一次 GET → 404 → 静默 0 条。
                    HttpMode = Bool(e, "httpMode") ||
                               (kind == "season" &&
                                Str(e, "seasonMethod").Equals("POST", StringComparison.OrdinalIgnoreCase)),
                });
            }
        }
        catch { _all = []; }
    }

    /// <summary>配置目录（排障用）。</summary>
    public static string Dir => _dir;

    /// <summary>
    /// 生成「逐集问接口」的页内脚本。返回的 Promise 解析成
    /// <c>{ok:true,id,items:[{ep,url}|{ep,err}]}</c> 的 JSON 字符串。
    /// <para>
    /// 用 <c>new Function</c> 之外的手段都不行：这段必须跑在页面里（同源 + Cookie + 站点补头），
    /// 而 WebView2 的 <c>ExecuteScriptAsync</c> 不会等 Promise —— 所以走 CDP
    /// <c>Runtime.evaluate</c> 的 <c>awaitPromise</c>（见 <c>EvalFullAsync</c>）。
    /// </para>
    /// </summary>
    public static string BuildScript(EpisodeApiAdapter a, int fromEp, int toEp)
    {
        var cfg = JsonSerializer.Serialize(new
        {
            kind = a.Kind,
            path = a.Path,
            body = a.Body,
            idPattern = a.IdPattern,
            idFallback = a.IdFallbackPattern,
            paths = a.M3u8Paths,
            chapters = a.Chapters,
            chaptersDom = a.ChaptersDom,
            chaptersDomAttr = a.ChaptersDomAttr,
            headers = a.Headers,
            tokenFrom = a.TokenFrom,
            deviceFrom = a.DeviceFrom,
            youth = a.YouthHeader,
            idSel = a.IdSelector,
            idAttr = a.IdAttr,
            idJson = a.IdJson,
            origin = a.ApiOrigin,
            epsPath = a.EpisodesPath,
            epNo = a.EpNoField,
            epUrl = a.EpUrlField,
            titlePath = a.TitlePath,
            proxyPath = a.ProxyPath,
            proxyMatch = a.ProxyMatch,
            previewProxy = a.PreviewProxyPath,
            previewMatch = a.PreviewMatch,
            // edge 信封各站不一样：黄桃是 {method:POST, body:base64, content_type}，
            // 黄瓜是 {method:GET, body:'', content_type:'', channel_code:''} —— 写成模板由配置决定，
            // 不在代码里猜（猜错的表现是接口 200 但 data 为空，很难看出来）。
            edge = a.EdgeEnvelope,
            conc = Concurrency,
        });
        return Script.Replace("%CFG%", cfg)
                     .Replace("%FROM%", fromEp.ToString())
                     .Replace("%TO%", toEp.ToString());
    }

    const string Script = """
        (async function () {
          var C = %CFG%;
          var from = %FROM%, to = %TO%;
          function isM3u8(u) { return typeof u === 'string' && /\.m3u8(?:[?#]|$)/i.test(u); }
          function resolve(u) { try { return new URL(u, location.href).href; } catch (e) { return u; } }
          function re(p) { try { return p ? new RegExp(p) : null; } catch (e) { return null; } }

          // 路径取值：'*' 展开数组；节点本身是数组时自动对每个元素取同一字段。
          // 'data.sources.*.url' 与 'data.sources'（元素带 url）两种写法都能取到。
          function pick(node, path) {
            var cur = [node];
            path.split('.').forEach(function (seg) {
              var next = [];
              cur.forEach(function (c) {
                if (c == null) return;
                if (seg === '*') {
                  if (Array.isArray(c)) c.forEach(function (x) { next.push(x); });
                  else next.push(c);
                  return;
                }
                if (Array.isArray(c)) {
                  c.forEach(function (x) { if (x && typeof x === 'object' && x[seg] != null) next.push(x[seg]); });
                  return;
                }
                if (typeof c === 'object' && c[seg] != null) next.push(c[seg]);
              });
              cur = next;
            });
            var out = [];
            cur.forEach(function (v) {
              if (typeof v === 'string' && v) out.push(v);
              else if (v && typeof v === 'object' && typeof v.url === 'string') out.push(v.url);
            });
            return out;
          }

          // 原始取值（不转字符串）：season 要拿分集数组本身
          function dig(node, path) {
            var cur = node, segs = String(path || '').split('.');
            for (var i = 0; i < segs.length; i++) {
              if (cur == null) return null;
              // 数字段当下标用：data.episodes.0.title（数组里第一集的标题往往就是最干净的剧名）
              cur = (Array.isArray(cur) && /^\d+$/.test(segs[i])) ? cur[Number(segs[i])] : cur[segs[i]];
            }
            return cur;
          }

          function parseEl(id) {
            var el = id ? document.getElementById(id) : null;
            var raw = (el && el.textContent) || '';
            if (!raw) return null;
            try {
              var j = JSON.parse(raw);
              return Array.isArray(j) ? { flat: j } : j;
            } catch (e) { return null; }
          }

          // 「从页面 JSON 取 ID」：普通字段（支持点路径）或 Nuxt 扁平数组
          function idFromJson(spec) {
            var parts = String(spec).split('|');
            var j = parseEl(parts[0]);
            if (!j) return '';
            var how = parts[1] || '';
            if (how.indexOf('@nuxt:') === 0) {
              // Nuxt(devalue) payload 是「扁平数组 + 下标引用」：
              // [{...},"data",2,{...}] 这种，取值前必须先把下标解引用。
              var flat = j.flat;
              if (!flat) return '';
              var spec2 = how.slice(6).split(':');
              var anchor = spec2[0], field = spec2[1] || 'id';
              for (var i = 0; i < flat.length; i++) {
                var it = flat[i];
                if (!it || typeof it !== 'object' || Array.isArray(it)) continue;
                if (it[anchor] == null || it[field] == null) continue;
                var v = flat[it[field]];
                if (v != null && typeof v !== 'object' && String(v) !== '') return String(v);
              }
              return '';
            }
            var val = dig(j, how);
            if (val == null || typeof val === 'object') return '';
            // 19 位的 content_id（香蕉）在 JSON.parse 时就被 double 截断了：
            // "id":2131210023509565440 解析出来是 2131210023509565400（尾数已错），
            // 拿它去打接口只会得到「内容不存在」。所以超安全整数的数值改从原文按字段名抓字符串。
            if (typeof val === 'number' && Math.abs(val) >= 9007199254740992) {
              var key = how.split('.').pop();
              var mm = String(el.textContent).match(new RegExp('"' + key + '"\\s*:\\s*"?(\\d+)"?'));
              if (mm) return mm[1];
            }
            return String(val);
          }

          // 剧 ID 的取法按可靠性排：页面 JSON → URL 捕获 → 元素属性。
          // 页面 JSON 排第一是因为香蕉 / 妈妈 的 URL 上根本没有可用 ID：
          //   · 香蕉 /video/{slug} 的 slug 是字母串，content_id 只在 #page-data 的 id 上；
          //   · 妈妈 /drama/{slug} 更是纯 slug，数字 dramaId 只在 Nuxt payload 里。
          var id = '';
          if (C.idJson) { try { id = idFromJson(C.idJson); } catch (e) { } }
          if (!id && C.idPattern) {
            var m = null;
            try { m = location.pathname.match(new RegExp(C.idPattern)); } catch (e) { }
            if (!m && C.idFallback) { try { m = location.pathname.match(new RegExp(C.idFallback)); } catch (e) { } }
            if (m) id = m[1] || '';
          }
          if (!id && C.idSel) {
            try {
              var host = document.querySelector(C.idSel);
              var v0 = host ? (host.getAttribute(C.idAttr) || '') : '';
              if (v0) id = String(v0).trim();
            } catch (e) { }
          }
          if (!id) return JSON.stringify({ ok: false, reason: 'no-id', path: location.pathname, hasJson: !!C.idJson });

          // 分集 ID（香蕉的 chapter_id 这类）：先页内 JSON，再选集网格兜底
          var chapters = [];
          if (C.chapters) {
            try {
              var parts = String(C.chapters).split('|');
              var arr0 = dig(parseEl(parts[0]), parts[1]);
              if (Array.isArray(arr0)) arr0.forEach(function (x, i) {
                var v1 = dig(x, parts[2]);
                chapters[i] = (v1 == null) ? '' : String(v1);
              });
            } catch (e) { }
          }
          if (!chapters.length && C.chaptersDom) {
            try {
              var nodes = document.querySelectorAll(C.chaptersDom);
              for (var i = 0; i < nodes.length; i++) {
                chapters[i] = String(nodes[i].getAttribute(C.chaptersDomAttr || 'data-chapter-id') || '');
              }
            } catch (e) { }
          }
          // 模板里要 {chapterId} 却一个都没取到：别打一堆注定失败的请求，直接交回逐集导航
          if (/\{chapterId\}/.test(String(C.path) + String(C.body)) && !chapters.length) {
            return JSON.stringify({ ok: false, reason: 'no-chapters', path: location.pathname });
          }

          function headersFor() {
            var h = {};
            for (var k in (C.headers || {})) h[k] = C.headers[k];
            if (C.tokenFrom) {
              try { var t = localStorage.getItem(C.tokenFrom); if (t) h['Authorization'] = 'Bearer ' + t; } catch (e) { }
            }
            if (C.deviceFrom) {
              try { var d = localStorage.getItem(C.deviceFrom); if (d) h['X-Device-Id'] = String(d).slice(0, 64); } catch (e) { }
            }
            if (C.youth) {
              var y = '0';
              try {
                y = (localStorage.getItem('mama_teen') === '1' || /(?:^|;\s*)mama_teen=1(?:;|$)/.test(document.cookie || '')) ? '1' : '0';
              } catch (e) { }
              h['x-mama-youth'] = y;
            }
            return h;
          }

          function fill(tpl, ep) {
            return String(tpl)
              .replace(/\{id\}/g, id)
              .replace(/\{ep\}/g, String(ep))
              .replace(/\{chapterId\}/g, chapters[ep - 1] || '');
          }

          // ── season：一次请求给整季，裸 CDN 地址要改写成解码代理 ──
          // 2048 的 videoUrl 是 …/jpd|jpe|jpf/…m3u8，不带任何鉴权参数，直连必 403；
          // 站点播放器是把它拼成 /api/resource-pool/m3u8/decode/by/path?path=<去掉前导斜杠的路径>，
          // 代理回来的清单里分片自带 auth_key，才能真的下载下来。
          function proxyOf(tpl, path) { return String(tpl).replace(/\{path\}/g, encodeURIComponent(path)); }

          function toPlayable(raw, mediaBase) {
            var s = String(raw == null ? '' : raw);
            if (!s) return '';
            var pm = re(C.proxyMatch), vm = re(C.previewMatch);
            var bare = s.replace(/^\/+/, '');
            if (!/^https?:\/\//i.test(s)) {
              if (vm && vm.test(bare) && C.previewProxy) return proxyOf(C.previewProxy, bare);
              if (pm && pm.test(bare) && C.proxyPath) return proxyOf(C.proxyPath, bare);
              // 相对地址必须用「同剧任一绝对地址」推出的媒体域名来拼；按当前播放页拼会得到
              // /media/short-dramas/355/jpe/… 这种根本打不开的地址
              return mediaBase ? resolve(mediaBase + bare) : s;
            }
            var u;
            try { u = new URL(s); } catch (e) { return s; }
            var p = String(u.pathname || '').replace(/^\/+/, '');
            if (!/\.m3u8$/i.test(p)) return s;
            if (vm && vm.test(p) && C.previewProxy) return proxyOf(C.previewProxy, p);
            if (/m3u8\/decode\/by\/path$/i.test(p) || /m3u8\/proxy$/i.test(p)) return s;  // 已经是代理地址
            if (pm && pm.test(p) && C.proxyPath && !u.search) return proxyOf(C.proxyPath, p);
            return s;
          }

          async function seasonOnce() {
            var url = fill(C.path, from);
            if (C.origin) url = String(C.origin).replace(/\/+$/, '') + (url.charAt(0) === '/' ? '' : '/') + url;
            var ctl = new AbortController();
            var timer = setTimeout(function () { try { ctl.abort(); } catch (e) { } }, 15000);
            var text = '';
            try {
              var r = await fetch(url, { method: 'GET', credentials: 'include', headers: headersFor(), signal: ctl.signal });
              text = await r.text();
            } catch (e) {
              return { ok: false, id: id, reason: 'season-fetch', err: String((e && e.message) || e) };
            } finally { clearTimeout(timer); }

            var json = null;
            try { json = JSON.parse(text); } catch (e) { }
            var arr = json ? dig(json, C.epsPath) : null;
            if (!Array.isArray(arr)) return { ok: false, id: id, reason: 'season-shape', sample: String(text).slice(0, 160) };

            var mediaBase = '';
            arr.forEach(function (x) {
              var u0 = String((x && x[C.epUrl]) || '');
              if (/^https?:\/\//i.test(u0)) { try { mediaBase = new URL(u0).origin + '/'; } catch (e) { } }
            });

            var items = [], seen = {};
            arr.forEach(function (x) {
              var ep = Number(x && x[C.epNo]);
              if (!Number.isInteger(ep) || ep <= 0 || ep < from || ep > to || seen[ep]) return;
              var u1 = toPlayable(x && x[C.epUrl], mediaBase);
              if (!isM3u8(u1)) return;
              seen[ep] = 1;
              items.push({ ep: ep, url: resolve(u1) });
            });
            items.sort(function (a, b) { return a.ep - b.ep; });
            var title = '';
            try { title = String((C.titlePath && dig(json, C.titlePath)) || ''); } catch (e) { }
            return { ok: true, id: id, items: items, season: arr.length, base: mediaBase, title: title };
          }

          if (C.kind === 'season') {
            try { return JSON.stringify(await seasonOnce()); }
            catch (e) { return JSON.stringify({ ok: false, id: id, reason: 'season-error', err: String((e && e.message) || e) }); }
          }

          async function one(ep) {
            var p = fill(C.path, ep);
            var b = fill(C.body, ep);
            var url, opts;
            if (C.kind === 'edge') {
              url = '/api/edge/request';
              var env = { method: 'POST', path: p, body: btoa(b), content_type: 'application/json' };
              if (C.edge) {
                try {
                  var tpl = JSON.parse(C.edge);
                  for (var k in tpl) {
                    var v = tpl[k];
                    tpl[k] = (v === '%path%') ? p : (v === '%b64%') ? btoa(b) : (v === '%body%') ? b : v;
                  }
                  env = tpl;
                } catch (e) { }
              }
              opts = {
                method: 'POST', credentials: 'same-origin',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify(env)
              };
            } else {
              url = p;
              opts = { method: 'POST', credentials: 'include', headers: headersFor(), body: b };
            }
            var ctl = new AbortController();
            var timer = setTimeout(function () { try { ctl.abort(); } catch (e) { } }, 9000);
            opts.signal = ctl.signal;
            var text = '';
            try {
              var r = await fetch(url, opts);
              text = await r.text();
            } catch (e) {
              return { ep: ep, err: String((e && e.message) || e) };
            } finally { clearTimeout(timer); }

            var json = null;
            try { json = JSON.parse(text); } catch (e) { }
            var cands = [];
            if (json) (C.paths || []).forEach(function (pp) {
              pick(json, pp).forEach(function (u) { if (isM3u8(u)) cands.push(u); });
            });
            // 形状变了也别整集判死：响应原文里的 m3u8 一样能用（接口把地址藏在别的字段时兜住）
            if (!cands.length) {
              var mm = text.match(/https?:\/\/[^"'\s<>\\]+?\.m3u8[^"'\s<>\\]*/gi) || [];
              mm.forEach(function (u) { if (isM3u8(u)) cands.push(u); });
            }
            if (!cands.length) return { ep: ep, err: 'no-m3u8', sample: String(text).slice(0, 160) };
            return { ep: ep, url: resolve(cands[0]), count: cands.length };
          }

          var items = [], cursor = from;
          var workers = [];
          var n = Math.min(C.conc || 3, Math.max(1, to - from + 1));
          for (var w = 0; w < n; w++) {
            workers.push((async function () {
              while (true) {
                var ep = cursor++;
                if (ep > to) return;
                items.push(await one(ep));
              }
            })());
          }
          await Promise.all(workers);
          items.sort(function (a, b) { return a.ep - b.ep; });
          return JSON.stringify({ ok: true, id: id, items: items });
        })()
        """;

    /// <summary>解析脚本返回：<c>(ep, url)</c> 列表（只收成功的）。</summary>
    public static List<(int Ep, string Url)> ParseResult(string? json, out int failed, out string reason)
        => ParseResult(json, out failed, out reason, out _);

    /// <summary>同上，额外带回 <c>season</c> 脚本顺手取到的剧名（<see cref="EpisodeApiAdapter.TitlePath"/>）。</summary>
    public static List<(int Ep, string Url)> ParseResult(string? json, out int failed, out string reason, out string title)
    {
        var list = new List<(int, string)>();
        failed = 0;
        reason = "";
        title = "";
        if (string.IsNullOrWhiteSpace(json)) { reason = "脚本无返回"; return list; }
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) { reason = "返回值不是对象"; return list; }
            if (root.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.False)
            {
                reason = Str(root, "reason");
                return list;
            }
            title = Str(root, "title");
            if (!root.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
            {
                reason = "没有 items";
                return list;
            }
            foreach (var it in items.EnumerateArray())
            {
                var ep = it.TryGetProperty("ep", out var epEl) && epEl.ValueKind == JsonValueKind.Number
                    ? epEl.GetInt32() : 0;
                var url = Str(it, "url");
                if (ep > 0 && url.Length > 0) list.Add((ep, url));
                else failed++;
            }
        }
        catch (Exception ex) { reason = "解析失败：" + ex.Message; }
        return list;
    }

    static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    static List<string> StrList(JsonElement e, string name)
    {
        var list = new List<string>();
        if (!e.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.Array) return list;
        foreach (var it in v.EnumerateArray())
            if (it.ValueKind == JsonValueKind.String && (it.GetString() ?? "").Length > 0)
                list.Add(it.GetString()!);
        return list;
    }

    static Dictionary<string, string> StrMap(JsonElement e, string name)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!e.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.Object) return map;
        foreach (var p in v.EnumerateObject())
            if (p.Value.ValueKind == JsonValueKind.String)
                map[p.Name] = p.Value.GetString() ?? "";
        return map;
    }

    static bool Bool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    static int Int(JsonElement e, string name, int fallback) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) && n > 0
            ? n : fallback;

    /// <summary>读 <c>crypto</c> 节点（缺 key/iv 时返回 null，等价于不加密）。</summary>
    static ApiCrypto? ReadCrypto(JsonElement e)
    {
        if (!e.TryGetProperty("crypto", out var c) || c.ValueKind != JsonValueKind.Object) return null;
        var key = Str(c, "key");
        var iv = Str(c, "iv");
        if (key.Length == 0 || iv.Length == 0) return null;
        var mode = Str(c, "mode");
        var pad = Str(c, "padding");
        var dataPath = c.TryGetProperty("dataPath", out _) ? Str(c, "dataPath") : "data";
        return new ApiCrypto
        {
            Mode = mode.Length > 0 ? mode : "CBC",
            Padding = pad.Length > 0 ? pad : "Pkcs7",
            Key = key,
            Iv = iv,
            DataPath = dataPath,
        };
    }
}
