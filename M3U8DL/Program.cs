using System.Windows.Forms;
using M3U8DL.Browser;

namespace M3U8DL;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // 浏览器插件用 m3u8dl://wake 把它拉起来时，命令行里会有这个参数。
        // 先认出来，后面才能决定「要不要临时开接收端」。
        var wokenByBrowser = Activation.LooksLikeWake(args);

        // 单实例：插件连点两下、或用户双击了快捷方式而窗口已在跑时，不该开出第二份程序
        // （两份抢 18923 端口，插件推给谁都不确定）。已经有实例就把那个窗口拉到前台，自己退出。
        if (!Activation.TryOwnInstance())
        {
            Activation.NotifyRunningInstance();
            return;
        }

        // 高 DPI 模式由 csproj 的 ApplicationHighDpiMode 经 Initialize 统一应用；
        // 此处再调 SetHighDpiMode 属于重复设置（且必须在 Initialize 之前生效）。
        // GBK 等传统代码页由 Engine 的静态构造注册 —— N_m3u8DL-RE 的中文日志必须按 GBK 解码，
        // 而 Engine 在 MainForm 构造时就会实例化，早于任何下载进程启动。
        ApplicationConfiguration.Initialize();
        // 先装崩溃兜底：内置浏览器是独立进程，它崩了会把异常抛到界面线程，
        // 没有兜底的话程序直接消失、且一条日志都不留（用户反馈「浏览器崩溃」就是这么来的）。
        CrashGuard.Install();
        // 打包产物专用的隐藏自检（--selfcheck-grid:日志路径）：复现/排除「单文件运行时缺程序集」
        // 这类只在 exe 里才出现的故障。正常双击启动不会命中，直接往下走。
        if (SelfCheck.TryRun(args)) return;
        // 真实运行才做 m3u8 清单预检（点播/直播判定、403 防盗链诊断）。
        // 测试/截图工具走自己的入口，不会打开它，避免对假 URL 白等 DNS。
        Engine.ManifestPreflight = true;
        // 上次运行留下的 cookiejar 里是登录态凭据，启动即清（正常退出时也会清）。
        CookieJar.CleanAll();
        // 注册 m3u8dl:// —— 插件「自动唤醒」全靠它。幂等，换目录后首次启动即指向新路径。
        Activation.RegisterProtocol();
        // 本机 MCP 调试服务的启停改由 MainForm 负责：端口与开关都能在「设置」里改，
        // 必须在 settings.json 读进来之后才能按用户的端口启动。这里只负责退出时收尾。
        // 退出时间线：本机的 WerSvc 是 Disabled，原生崩溃连 Windows 事件日志都不会有，
        // 只能自己在关键节点落盘。判读方法见 RunTrace.Mark。
        RunTrace.Mark("Main 开始");
        AppDomain.CurrentDomain.ProcessExit += (_, _) => RunTrace.Mark("ProcessExit 触发");
        try
        {
            Application.Run(new MainForm(wokenByBrowser));
            RunTrace.Mark("Application.Run 已返回（消息循环结束）");
        }
        catch (Exception ex)
        {
            RunTrace.Mark($"Application.Run 抛出 {ex.GetType().Name}：{ex.Message}");
            throw;
        }
        finally
        {
            RunTrace.Mark("finally · 收尾开始");
            McpDebugServer.Stop();
            Activation.Release();
            RunTrace.Mark("finally · 收尾完成");
        }
    }
}
