using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace M3U8DL;

/// <summary>
/// tasks.json 里敏感请求头（Cookie / Authorization / x-cdn-auth …）的静态加密。
/// <para>
/// 任务队列里可能带登录态 Cookie 与签名头，明文写进 %APPDATA% 等于把凭据交给同机其他账号、
/// 备份与云同步。这里用 DPAPI（CurrentUser 作用域）加密后落盘：密文只能被同一 Windows 账号解开，
/// 进程内（队列、引擎命令行）拿到的仍然是明文，下载行为不变。
/// </para>
/// <para>
/// 兼容旧文件：没有 <see cref="Prefix"/> 的旧明文值原样返回；无法解密的密文（例如换了 Windows
/// 账号或从别的机器拷来的 tasks.json）会被丢弃并在加载处提示，而不是把乱码当成 Cookie 发出去。
/// </para>
/// </summary>
internal static class SecretStore
{
    /// <summary>密文标记。放在 header 值里而不是改 JSON 结构，旧版本读新文件也不会崩。</summary>
    public const string Prefix = "dpapi1:";

    /// <summary>绑定到本程序与文件用途的附加熵：别的程序拿到同一 DPAPI blob 也解不开。</summary>
    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("M3U8DL-GUI-HUANGDOU/tasks.json/v1");

    /// <summary>需要加密的请求头。与 Engine 的日志脱敏表保持一致（日志里同样不该出现明文）。</summary>
    static readonly HashSet<string> SensitiveHeaders = new(StringComparer.OrdinalIgnoreCase)
        { "cookie", "authorization", "x-cdn-auth", "x-auth-token", "proxy-authorization" };

    public static bool IsSensitive(string header)
    {
        var i = header.IndexOf(':');
        if (i <= 0) return false;
        return SensitiveHeaders.Contains(header[..i].Trim());
    }

    /// <summary>加密一条请求头的值；不敏感 / 空值 / 已加密 / 平台不支持时原样返回。</summary>
    public static string Protect(string header)
    {
        if (!IsSensitive(header)) return header;
        var i = header.IndexOf(':');
        var value = header[(i + 1)..].Trim();
        if (value.Length == 0 || value.StartsWith(Prefix, StringComparison.Ordinal)) return header;
        try
        {
            var cipher = ProtectedData.Protect(Encoding.UTF8.GetBytes(value), Entropy, DataProtectionScope.CurrentUser);
            return header[..(i + 1)] + " " + Prefix + Convert.ToBase64String(cipher);
        }
        catch
        {
            // 非 Windows / 受限环境：宁可退回明文，也不能把用户凭据弄丢
            return header;
        }
    }

    /// <summary>解密一条请求头。返回 Ok=false 表示密文解不开（应丢弃）。</summary>
    public static (string Header, bool Ok) Unprotect(string header)
    {
        if (!IsSensitive(header)) return (header, true);
        var i = header.IndexOf(':');
        var value = header[(i + 1)..].Trim();
        if (!value.StartsWith(Prefix, StringComparison.Ordinal)) return (header, true); // 旧明文
        try
        {
            var raw = ProtectedData.Unprotect(
                Convert.FromBase64String(value[Prefix.Length..]), Entropy, DataProtectionScope.CurrentUser);
            return (header[..(i + 1)] + " " + Encoding.UTF8.GetString(raw), true);
        }
        catch
        {
            return ("", false);
        }
    }

    public static List<string> ProtectAll(IEnumerable<string> headers)
        => [.. headers.Select(Protect)];

    public static List<string> UnprotectAll(IEnumerable<string> headers, out int failed)
    {
        failed = 0;
        var list = new List<string>();
        foreach (var h in headers)
        {
            var (value, ok) = Unprotect(h);
            if (!ok) { failed++; continue; }
            list.Add(value);
        }
        return list;
    }
}

/// <summary>
/// 配置目录的访问控制：断开继承，只给当前用户完全控制。
/// <para>
/// 加密已经保证换账号解不开，但 tasks.json / settings.json 的元信息（有多少任务、路径、浏览器名）
/// 还是会被同机其他账号看到。这里做一次尽力收紧：卷不支持 ACL、权限不足（网络盘、只读目录）时
/// 静默放弃，不能因为加固失败就阻断保存。
/// </para>
/// </summary>
internal static class ConfigGuard
{
    static readonly HashSet<string> Done = new(StringComparer.OrdinalIgnoreCase);

    public static void Harden(string dir)
    {
        if (string.IsNullOrEmpty(dir)) return;
        lock (Done)
        {
            // 只在「已经成功收紧过」时才登记。原来一进来就 Add：第一次调用如果目录还不存在
            // （ConfigDir 由 Write 里 CreateDirectory 才建出来）会抛异常被吞掉，之后进程内永远不再重试，
            // 等于这台机器上从头到尾都没收紧过。
            if (Done.Contains(dir)) return;
        }
        try
        {
            var info = new DirectoryInfo(dir);
            if (!info.Exists) return;                    // 目录还没建：下次调用再试
            var sec = info.GetAccessControl();
            sec.SetAccessRuleProtection(true, false);   // 不继承父目录（否则别人还能通过继承拿到权限）
            var user = WindowsIdentity.GetCurrent().User;
            if (user is null) return;
            sec.AddAccessRule(new FileSystemAccessRule(
                user, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow));
            info.SetAccessControl(sec);
            lock (Done) { Done.Add(dir); }
        }
        catch { }
    }
}
