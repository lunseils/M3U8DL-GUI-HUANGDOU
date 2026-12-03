using Microsoft.Win32;

namespace M3U8DL;

/// <summary>
/// 让浏览器插件能把本程序「自动唤醒」。
///
/// 扩展没有启动进程的能力（Chrome 的安全模型不允许，除非装 native messaging host），
/// 但它可以导航到一个外部协议 —— 系统会照注册表里的命令行把程序拉起来。所以这里做三件事：
/// <list type="number">
///   <item>注册 <c>m3u8dl://</c> 到 <c>HKCU\Software\Classes</c>（当前用户级，不需要管理员）；</item>
///   <item>单实例：插件连点两下、或用户已有窗口时又被唤起，不该开出第二份程序；</item>
///   <item>唤回：第二个实例把「显示窗口」事件置位后自己退出，第一个实例把窗口拉到前台。</item>
/// </list>
///
/// 注册是幂等的，而且只在真正跑起来时写一次（<see cref="RegisterProtocol"/>），
/// 便携版换目录后第一次启动就会把命令行指到新路径，不会留下失效的旧注册。
/// </summary>
internal static class Activation
{
    /// <summary>协议名。<c>m3u8dl://wake</c> 里的 <c>m3u8dl</c>。</summary>
    public const string Scheme = "m3u8dl";

    /// <summary>
    /// 内核对象（Mutex / EventWaitHandle）的命名空间。默认就是程序自己的名字。
    ///
    /// 抽出来只为一件事：单测要能换一份独一份的名字。这些对象是「Local\」作用域的，
    /// 只要用户正开着程序，测试再抢同一个 Mutex 就会拿到「第一个实例拿不到锁」、
    /// 唤回事件也会被真程序先接走 —— 看起来全是 bug，其实是环境。改个名字两边互不相干。
    /// </summary>
    internal static string InstanceScope { get; set; } = "M3U8DL";

    static string SingleMutexName => $@"Local\{InstanceScope}.SingleInstance";
    static string ShowEventName => $@"Local\{InstanceScope}.ShowWindow";

    static Mutex? instanceMutex;
    static EventWaitHandle? showEvent;
    static Task? listenTask;
    static Action? showHandler;

    /// <summary>
    /// 命令行里有没有「插件唤醒」的痕迹。
    ///
    /// 只有协议启动会带 <c>m3u8dl://…</c> 这种参数；用户双击快捷方式是空参数。
    /// 单独拿出来是为了能直接单测 —— 不碰注册表、不碰 Mutex。
    /// </summary>
    public static bool LooksLikeWake(string[]? args)
    {
        if (args is null) return false;
        foreach (var a in args)
        {
            if (string.IsNullOrWhiteSpace(a)) continue;
            var s = a.Trim();
            if (s.StartsWith(Scheme + ":", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>
    /// 抢占单实例。返回 true 表示「我是第一个，继续启动」；
    /// 返回 false 表示已经有实例在跑，调用方应该 <see cref="NotifyRunningInstance"/> 后直接退出。
    /// </summary>
    public static bool TryOwnInstance()
    {
        try
        {
            instanceMutex = new Mutex(initiallyOwned: true, SingleMutexName, out var created);
            return created;
        }
        catch
        {
            // 拿不到 Mutex（权限/命名冲突）时宁可多开一份，也不要让用户点了没反应。
            return true;
        }
    }

    /// <summary>让已在运行的实例把窗口显示出来。找不到实例就静默失败（返回 false）。</summary>
    public static bool NotifyRunningInstance()
    {
        try
        {
            if (!EventWaitHandle.TryOpenExisting(ShowEventName, out var h) || h is null) return false;
            using (h) return h.Set();
        }
        catch (Exception e)
        {
            LastError = e.Message;
            return false;
        }
    }

    /// <summary>监听是否挂上了（测试与诊断用）。</summary>
    public static bool Listening => listenTask is not null;

    /// <summary>
    /// 开始监听「有人想把窗口拉出来」。回调在工作线程上触发，调用方自己封送到 UI 线程。
    ///
    /// 用「后台线程 + WaitOne」而不是 ThreadPool.RegisterWaitForSingleObject：
    /// 后者在这里实测不回调（set=True、事件也能打开，回调就是不跑），
    /// 一个常驻等待线程的代价可以忽略，但「点了没反应」是不可接受的。
    /// </summary>
    public static void ListenShow(Action onShow)
    {
        // 后注册的替换先注册的：测试里 MainForm 已经挂过一次，再挂必须换成新回调，
        // 否则「事件送到了、回调是老的」—— 排查起来像幽灵。
        showHandler = onShow;
        if (listenTask is not null) return;
        try
        {
            showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
            var handle = showEvent;
            listenTask = Task.Run(() =>
            {
                while (true)
                {
                    try
                    {
                        if (!handle.WaitOne()) continue;
                    }
                    catch { return; }          // 句柄被释放（程序退出），收工
                    try { showHandler?.Invoke(); } catch { }
                }
            });
        }
        catch (Exception e)
        {
            LastError = e.Message;
        }
    }

    /// <summary>本进程内直接抖一下唤回（诊断用：区分「事件没送到」和「回调没跑」）。</summary>
    public static bool TriggerLocalForTest() => showEvent?.Set() ?? false;

    /// <summary>最近一次监听/注册失败的原因（空串 = 没出错）。</summary>
    public static string LastError { get; private set; } = "";

    /// <summary>
    /// 把 <c>m3u8dl://</c> 注册到当前用户（HKCU）。幂等，值没变就不写。
    ///
    /// 用 HKCU 而不是 HKLM：便携版没有安装程序，也不该为了这个弹 UAC。
    /// </summary>
    /// <summary>
    /// 写进注册表的那条命令行。抽出来是为了能单测：真去写注册表会把 m3u8dl://
    /// 指到测试进程的 exe 上，那才是真的污染。
    /// </summary>
    public static string CommandFor(string exe) => $"\"{exe}\" \"%1\"";

    public static void RegisterProtocol()
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) return;

        var command = CommandFor(exe);
        try
        {
            using var root = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{Scheme}", writable: true);
            if (root is null) return;
            if (root.GetValue(null) as string != "URL:M3U8DL 批量下载器")
                root.SetValue(null, "URL:M3U8DL 批量下载器");
            if (root.GetValue("URL Protocol") is null)
                root.SetValue("URL Protocol", "");

            using var cmd = root.CreateSubKey(@"shell\open\command", writable: true);
            if (cmd is null) return;
            if (cmd.GetValue(null) as string != command)
                cmd.SetValue(null, command);
        }
        catch
        {
            // 注册表被策略锁住时唤醒会退化成「手动启动」，不影响其余功能。
        }
    }

    /// <summary>测试/退出时释放句柄，避免单测里残留命名对象。</summary>
    public static void Release()
    {
        listenTask = null;
        showHandler = null;
        try { showEvent?.Dispose(); } catch { }
        showEvent = null;
        try { instanceMutex?.Dispose(); } catch { }
        instanceMutex = null;
    }
}
