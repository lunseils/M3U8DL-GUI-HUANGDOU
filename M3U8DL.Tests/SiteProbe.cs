using System.Diagnostics;
using System.Text;
using System.Windows.Forms;
using M3U8DL.Browser;

namespace M3U8DL.Tests;

/// <summary>
/// 真站探针：给一个地址，按<b>生产同一条链路</b>跑一遍，并把每一步的原始结果打出来。
/// <para>
/// 为什么需要它：站点改版后「分析不出集数 / 抓不到流」有两类完全不同的原因 ——
/// 一类是详情识别（<see cref="SeriesDetailReader"/> 探针）读不到东西，
/// 一类是认出来了但地址没入库（作用域剔除 / 嗅探没等到 / 只在播放接口里）。
/// 只看界面那几行「0/1 集」分不清是哪一类，于是先加这条能把中间值全部摊开的通路。
/// </para>
/// <para>
/// 用法：<code>
///   M3U8DL.Tests.exe --probe=https://站点/详情页.html
///   M3U8DL.Tests.exe --probe=https://站点/播放页-1-1.html --harvest
///   M3U8DL.Tests.exe --probe=… --harvest --dump-log=60
/// </code>
/// 退出码：0 跑完（不代表抓到流，只代表没有异常）· 2 环境不可用（WebView2 起不来）。
/// </para>
/// </summary>
internal static class SiteProbe
{
    static string _url = "";
    static bool _harvest;
    static int _logLines = 40;

    public static int Run()
    {
        Console.OutputEncoding = Encoding.UTF8;
        var argv = Environment.GetCommandLineArgs();

        var u = argv.FirstOrDefault(a => a.StartsWith("--probe=", StringComparison.OrdinalIgnoreCase));
        if (u is null || u.Length <= "--probe=".Length)
        {
            Console.WriteLine("用法：--probe=<地址> [--harvest] [--dump-log=N]");
            return 2;
        }
        _url = u["--probe=".Length..].Trim('"', '\'');
        _harvest = argv.Contains("--harvest", StringComparer.OrdinalIgnoreCase);
        var dl = argv.FirstOrDefault(a => a.StartsWith("--dump-log=", StringComparison.OrdinalIgnoreCase));
        if (dl is not null && int.TryParse(dl["--dump-log=".Length..], out var n) && n > 0) _logLines = n;

        // 无人值守时 WebView2 子进程可能起不来：不自动初始化、失败不弹模态框
        BrowserPage.AutoInitDefault = false;

        Console.WriteLine("=== 真站探针 ===");
        Console.WriteLine($"  目标：{_url}");
        Console.WriteLine($"  模式：识别 + 一键分析{(_harvest ? " + 补漏" : "")}");

        var code = 2;
        using var host = new Form
        {
            Text = "m3u8dl-probe",
            StartPosition = FormStartPosition.Manual,
            Location = new Point(-6000, -6000),
            Size = new Size(1000, 700),
            ShowInTaskbar = false,
        };
        host.Shown += async (_, _) =>
        {
            try { code = await RunAsync(host); }
            catch (Exception ex)
            {
                Console.WriteLine("  ❌ 未捕获异常：" + ex);
                code = 2;
            }
            finally { try { host.Close(); } catch { } }
        };
        Application.Run(host);
        return code;
    }

    static async Task<int> RunAsync(Form host)
    {
        var session = new BrowserSession();
        session.Status += msg => Console.WriteLine($"    · {msg}");
        host.Controls.Add(session.View);

        var sw = Stopwatch.StartNew();
        try { await session.InitAsync(); }
        catch (Exception ex)
        {
            Console.WriteLine("  ⚠ WebView2 初始化失败：" + ex.Message);
            return 2;
        }
        Console.WriteLine($"\n[1] 浏览器就绪（{sw.ElapsedMilliseconds}ms）");

        session.Go(_url);
        // 等「文档就绪」而不是固定睡眠：站点侧慢时固定等待会把结论全推给「超时」。
        // 17rip 实测：同一地址时而 1.2 秒就绪、时而 30 秒一个字节都不来（站方/代理侧抖动），
        // 所以这里给三次重试 —— 拿一次「页面真的打开了」的样本，才谈得上判断解析逻辑。
        var ready = false;
        string state = "";
        for (var attempt = 1; attempt <= 3 && !ready; attempt++)
        {
            if (attempt > 1)
            {
                Console.WriteLine($"    ↻ 第 {attempt - 1} 次未就绪，重新导航一次");
                session.Go(_url);
            }
            ready = await WaitAsync(async () =>
            {
                var v = await TryEval(session, "String(document.readyState||'')");
                return v.Contains("complete") || v.Contains("interactive");
            }, attempt == 1 ? 20 : 15);
            state = await TryEval(session, "String(document.readyState||'')");
        }
        Console.WriteLine($"    地址：{session.CurrentUrl}");
        Console.WriteLine($"    标题：{await TryEval(session, "String(document.title||'')")}");
        Console.WriteLine($"    就绪：{state}（{sw.ElapsedMilliseconds}ms，等待{(ready ? "成功" : "超时")}）");

        // ---------- [2] 详情识别：生产探针 + 生产解析 ----------
        Console.WriteLine("\n[2] 详情识别（生产 ProbeJs + SeriesDetailReader.Parse）");
        var profile = SiteProfiles.For(_url);
        Console.WriteLine($"    站点档案：{(profile is null ? "未命中（走默认）" : profile.Label)}");
        var raw = await TryEval(session, SeriesDetailReader.ProbeJs(profile?.EpisodeSelector));
        var detail = SeriesDetailReader.Parse(raw, session.CurrentUrl);
        if (detail is null)
        {
            Console.WriteLine("    ❌ 探针解析失败（raw 前 200 字：" + Clip(raw, 200) + "）");
        }
        else
        {
            Console.WriteLine($"    剧名：{Clip(detail.Title, 60)}（{detail.TitleSource}）");
            Console.WriteLine($"    总集数：{detail.Total}（{detail.TotalSource}）"
                              + $" · 播放入口 {detail.Plays.Count} · 分集链接 {detail.Links.Count}"
                              + $" · 选择器命中 {detail.SelCount} · 有播放器 {(detail.PlayerHint ? "是" : "否")}");
            Console.WriteLine($"    剧键：{MediaSniffer.SeriesKeyOf(detail.Url)} · 剧 ID 令牌：{MediaSniffer.DramaToken(detail.Url)}");
            foreach (var l in detail.Links.Take(10))
                Console.WriteLine($"      第{l.Ep}集 → {Clip(l.Url, 90)}");
            if (detail.Links.Count > 10) Console.WriteLine($"      …共 {detail.Links.Count} 条");
            foreach (var p in detail.Plays.Take(5))
                Console.WriteLine($"      入口「{Clip(p.Title, 40)}」第{p.Start}-{p.End}集 → {Clip(string.Join(" | ", p.Sources), 90)}");
        }

        // ---------- [3] 页面里的接口线索：内联播放配置 / 页面源码里的 m3u8 ----------
        Console.WriteLine("\n[3] 页面线索（内联播放配置 / 源码 m3u8 / 播放器元素）");
        var inline = await TryEval(session, """
            (function(){
              var out={playerAaaa:0,paUrl:'',paFrom:'',m3u8:[],iframe:[],video:0,
                       ready:'',htmlLen:0,bodyKids:0,scripts:0,charset:'',nav:''};
              try{ if(typeof player_aaaa!=='undefined'&&player_aaaa){out.playerAaaa=1;
                    out.paUrl=String(player_aaaa.url||''); out.paFrom=String(player_aaaa.from||'');} }catch(e){}
              try{
                out.ready=String(document.readyState||'');
                var de=document.documentElement;
                out.htmlLen=de?String(de.outerHTML||'').length:0;
                out.bodyKids=document.body?document.body.children.length:0;
                out.scripts=document.scripts?document.scripts.length:0;
                out.charset=String(document.characterSet||'');
                var n=performance.getEntriesByType('navigation')[0];
                if(n)out.nav=JSON.stringify({t:n.type,rs:n.responseStart,dur:Math.round(n.duration),size:n.transferSize});
              }catch(e){}
              var h=document.documentElement?document.documentElement.innerHTML:'';
              var re=/https?:\/\/[^\s"'<>\\]+?\.m3u8[^\s"'<>\\]*/g, m, n2=0;
              while((m=re.exec(h))!==null&&n2<5){ out.m3u8.push(m[0]); n2++; }
              var ifs=document.querySelectorAll('iframe'); 
              for(var i=0;i<ifs.length&&i<5;i++) out.iframe.push(ifs[i].src||'');
              out.video=document.querySelectorAll('video').length;
              return JSON.stringify(out);
            })()
            """);
        DumpInline(inline);

        // ---------- [3b] 自定义求值（排障用：在页面上下文里直接问接口，带 Cookie 与同源头）----------
        var custom = Environment.GetCommandLineArgs()
            .FirstOrDefault(a => a.StartsWith("--eval=", StringComparison.OrdinalIgnoreCase));
        if (custom is { Length: > 7 })
        {
            Console.WriteLine("\n[3b] 自定义求值（--eval）");
            var expr = custom["--eval=".Length..].Trim('"');
            Console.WriteLine("    " + Clip(await TryEval(session, expr), 1200));
        }

        // ---------- [4] 一键分析：生产 AnalyzeAsync ----------
        Console.WriteLine("\n[4] 一键分析（生产 AnalyzeAsync）");
        sw.Restart();
        var crawl = session.AnalyzeAsync();
        if (await Task.WhenAny(crawl, Task.Delay(TimeSpan.FromSeconds(180))) != crawl)
        {
            session.Cancel();
            Console.WriteLine("    ❌ 分析 180 秒未结束，已发停止");
        }
        else await crawl;
        Console.WriteLine($"    耗时 {sw.ElapsedMilliseconds}ms");
        DumpMedia(session);

        // ---------- [5] 补漏：生产 HarvestCurrentPageAsync ----------
        if (_harvest)
        {
            Console.WriteLine("\n[5] 补漏（生产 HarvestCurrentPageAsync）");
            sw.Restart();
            var (added, ep, series) = await session.HarvestCurrentPageAsync();
            Console.WriteLine($"    结果：新增 {added} 条 · 集号 {ep} · 剧名「{Clip(series, 40)}」 · 耗时 {sw.ElapsedMilliseconds}ms");
            DumpMedia(session);
        }

        // ---------- [6] CDP 网络层：到底发了哪些 m3u8 / XHR ----------
        Console.WriteLine("\n[6] CDP 网络层（m3u8 与 XHR/文档请求）");
        var hits = session.NetLog.Query(400, ".m3u8", "", false, false);
        if (hits.Count == 0) Console.WriteLine("    （没有任何 .m3u8 请求）");
        foreach (var h in hits.Take(8))
            Console.WriteLine($"    [{h.Status}] {h.Type,-8} {Clip(h.Url, 110)}");
        var xhr = session.NetLog.Query(400, "", "", false, true);
        Console.WriteLine($"    XHR/Fetch 共 {xhr.Count} 条，前 8 条：");
        foreach (var h in xhr.Take(8))
            Console.WriteLine($"    [{h.Status}] {Clip(h.Url, 110)}");

        // 顶层文档请求本身：页面停滞（readyState 永远 loading、body 空）只有这里能看出是
        // 「请求没回来」「状态码不对」还是「回来了但没解析」
        var docs = session.NetLog.Query(60, "", "Document", false, false);
        Console.WriteLine($"    文档请求 {docs.Count} 条：");
        foreach (var h in docs.Take(6))
            Console.WriteLine($"    [{h.Status}{(h.Failed ? "/失败" : "")}] {h.Mime} {Clip(h.Url, 100)}"
                              + (h.ErrorText.Length > 0 ? " · " + Clip(h.ErrorText, 40) : ""));
        var bad = session.NetLog.Query(60, "", "", true, false);
        Console.WriteLine($"    失败/非 2xx 请求 {bad.Count} 条，前 6 条：");
        foreach (var h in bad.Take(6))
            Console.WriteLine($"    [{h.Status}] {h.Type,-8} {Clip(h.Url, 100)}" + (h.ErrorText.Length > 0 ? " · " + Clip(h.ErrorText, 40) : ""));

        // ---------- [7] 分析日志 ----------
        Console.WriteLine($"\n[7] 分析日志（最后 {_logLines} 行）");
        foreach (var line in session.Log.Snapshot().TakeLast(_logLines))
            Console.WriteLine("    " + line.Line);

        return 0;
    }

    static void DumpMedia(BrowserSession session)
    {
        var media = session.Sniffer.Snapshot();
        Console.WriteLine($"    嗅探入库 {media.Count} 条");
        foreach (var m in media.Take(12))
            Console.WriteLine($"      [第{(m.EpisodeNo > 0 ? m.EpisodeNo.ToString("00") : "--")}集] "
                              + $"{Clip(m.Name, 46)} · {m.Source} · {Clip(m.Url, 100)}");
        if (media.Count > 12) Console.WriteLine($"      …共 {media.Count} 条");
    }

    static void DumpInline(string json)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var r = doc.RootElement;
            Console.WriteLine($"    文档：ready={r.GetProperty("ready").GetString()}"
                          + $" · HTML {r.GetProperty("htmlLen").GetInt32()} 字符"
                          + $" · body 子节点 {r.GetProperty("bodyKids").GetInt32()}"
                          + $" · script {r.GetProperty("scripts").GetInt32()}"
                          + $" · {r.GetProperty("charset").GetString()}"
                          + (r.GetProperty("nav").GetString() is { Length: > 0 } nav ? " · nav=" + nav : ""));
            Console.WriteLine($"    player_aaaa：{(r.GetProperty("playerAaaa").GetInt32() == 1 ? "有" : "无")}"
                              + (r.GetProperty("playerAaaa").GetInt32() == 1
                                  ? $" · from={r.GetProperty("paFrom").GetString()} · url={Clip(r.GetProperty("paUrl").GetString() ?? "", 100)}"
                                  : ""));
            var arr = r.GetProperty("m3u8");
            Console.WriteLine($"    页面源码里的 m3u8：{arr.GetArrayLength()} 条");
            foreach (var e in arr.EnumerateArray())
                Console.WriteLine("      " + Clip(e.GetString() ?? "", 110));
            var ifr = r.GetProperty("iframe");
            Console.WriteLine($"    iframe：{ifr.GetArrayLength()} 个 · video：{r.GetProperty("video").GetInt32()} 个");
            foreach (var e in ifr.EnumerateArray())
                Console.WriteLine("      iframe src → " + Clip(e.GetString() ?? "", 110));
        }
        catch (Exception ex)
        {
            Console.WriteLine("    （内联线索解析失败：" + ex.Message + "）" + Clip(json, 200));
        }
    }

    static async Task<string> TryEval(BrowserSession session, string js)
    {
        try { return await session.McpEvalAsync(js); }
        catch (Exception ex) { return "<eval 失败：" + ex.Message + ">"; }
    }

    static async Task<bool> WaitAsync(Func<Task<bool>> cond, int seconds)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < until)
        {
            try { if (await cond()) return true; } catch { }
            await Task.Delay(250);
        }
        return false;
    }

    static string Clip(string? s, int max)
    {
        if (string.IsNullOrEmpty(s)) return "";
        s = s.Replace("\r", " ").Replace("\n", " ").Trim();
        return s.Length <= max ? s : s[..max] + "…";
    }
}
