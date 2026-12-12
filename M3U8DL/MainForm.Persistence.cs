using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace M3U8DL;

/// <summary>
/// MainForm 的任务持久化部分。SaveTasks 保留原名与同步行为（Tests.cs:600 直接反射调用）。
/// </summary>
internal sealed partial class MainForm : Form
{
    // BUG-8：批量抑制标志。
    // 单次 AddTask 立即落盘（Tests.cs:569 在两次 AddTask 后无消息泵地立即检查文件）；
    // 批量粘贴期间用 bulkSave 抑制每条写，结束统一落盘，实现 100 条 → 1 次写盘。
    bool bulkSave;
    /// <summary>
    /// 落盘串行化。SaveTasks 会写同一个临时文件名再 Move 覆盖，
    /// 一旦 UI 线程的终态回写与批量粘贴的收尾写盘撞上就会互相踩掉临时文件。
    /// </summary>
    readonly object saveLock = new();

    /// <summary>关闭前的强制落盘（FormClosing 调用）。</summary>
    void FlushPendingSave() => SaveTasks();

    // 与 settings.json 同一个配置目录（AppDir 见 MainForm.Settings.cs）
    static string TasksFile => Path.Combine(AppDir, "tasks.json");

    void SaveTasks()
    {
        try
        {
            lock (saveLock)
            {
                var dir = Path.GetDirectoryName(TasksFile)!;
                Directory.CreateDirectory(dir);
                // 配置目录只给当前用户：tasks.json 里有任务名、地址与（加密后的）凭据
                ConfigGuard.Harden(dir);
                List<DownloadTask> snapshot;
                // H4：Cookie / Authorization / x-cdn-auth 等敏感头落盘前先 DPAPI 加密。
                // 队列与引擎里仍是明文（下载行为不变），只是磁盘上不再有可直接复制的登录态。
                lock (queueLock) snapshot = queue.Select(t => new DownloadTask
                { Name = t.Name, Url = t.Url, Status = t.Status, Headers = SecretStore.ProtectAll(t.Headers) }).ToList();
                var tmp = TasksFile + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(snapshot, JsonOpts), new UTF8Encoding(false));
                // BUG-2：写盘前留一份可回滚副本；备份失败不能阻断主写盘流程。
                try { if (File.Exists(TasksFile)) File.Copy(TasksFile, TasksFile + ".bak", true); }
                catch { }
                File.Move(tmp, TasksFile, true);
            }
        }
        catch (Exception e)
        {
            // 原实现完全静默，用户在磁盘满/目录只读时会以为任务已保存，重启后才发现全丢。
            try { Ui(() => AppendLog($"⚠ 保存任务队列失败：{e.Message}")); } catch { }
        }
    }

    /// <summary>
    /// 读 tasks.json；主文件损坏（断电写到一半、手工编辑出错、磁盘坏块）时退回上次保存留下的 .bak。
    /// 原实现只在最外层 catch 里打一句日志，用户看到的是「历史任务全没了」——
    /// 而同一目录下明明躺着一份可用的 .bak。
    /// </summary>
    static List<DownloadTask>? ReadTasksFile(out bool fromBak)
    {
        fromBak = false;
        try
        {
            return JsonSerializer.Deserialize<List<DownloadTask>>(
                File.ReadAllText(TasksFile, Encoding.UTF8), JsonOpts);
        }
        catch (Exception e) when (e is JsonException or IOException or NotSupportedException or UnauthorizedAccessException)
        {
            var bak = TasksFile + ".bak";
            if (!File.Exists(bak)) throw;
            fromBak = true;
            return JsonSerializer.Deserialize<List<DownloadTask>>(
                File.ReadAllText(bak, Encoding.UTF8), JsonOpts);
        }
    }

    void LoadTasks()
    {
        try
        {
            // 主文件被误删 / 被杀软隔离 / 被同步工具短暂移走时，旁边往往还躺着一份完好的 .bak。
            // 旧实现在这里直接 return，把 ReadTasksFile 里已有的 .bak 回退逻辑堵死了。
            if (!File.Exists(TasksFile) && !File.Exists(TasksFile + ".bak")) return;
            // 必须与 SaveTasks 使用同一套 JsonOpts：camelCase 命名策略。
            // 否则默认大小写敏感匹配会把 camelCase 字段名绑不到 PascalCase 属性上，导致任务全部丢失。
            var data = ReadTasksFile(out var fromBak);
            var resumed = 0;
            var skipped = 0;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var added = 0;
            // BUG-2：只在加载过程发生"有损规范化"时才回写。原实现无条件 SaveTasks，
            // 会把空名/去重/状态改写/名称清洗的结果永久写回用户文件 —— 一次启动即不可逆丢数据。
            var dirty = false;
            if (fromBak)
            {
                // 从备份救回来的内容必须立刻写回主文件，否则下次启动又要再回退一遍
                dirty = true;
                AppendLog("⚠ tasks.json 无法解析，已从 .bak 备份恢复历史任务");
            }
            // H4：旧明文照常读入；密文解不开（换了 Windows 账号 / 从别的机器拷来）就丢弃并提示，
            // 绝不能把乱码当成 Cookie 发出去。
            if (data is null) return;
            var lostSecrets = 0;
            loading = true;
            try
            {
                foreach (var t in data)
                {
                    if (t is null) continue;
                    var name = (t.Name ?? "").Trim();
                    var url = (t.Url ?? "").Trim();
                    if (name.Length == 0 || url.Length == 0) { skipped++; dirty = true; continue; }
                    // BUG-13：去重键与 AddTask:513 的 Naming.Sanitize 保持一致，
                    // 否则 "A:B" 与 "A/B" 清洗后都变成 "A_B" 却不会被当成重复项拦下。
                    var key = Naming.Sanitize(name, "").ToLowerInvariant() + "|" + url;
                    if (!seen.Add(key)) { skipped++; dirty = true; continue; }
                    var status = string.IsNullOrEmpty(t.Status) ? "待下载" : t.Status;
                    if (status is "下载中" or "排队中") { status = "待下载"; resumed++; dirty = true; }
                    // AddTask 内部会做 Naming.Sanitize，若发生改名则标记 dirty
                    var sanitized = Naming.Sanitize(name, $"task_{grid.Rows.Count + 1}");
                    if (!string.Equals(sanitized, name, StringComparison.Ordinal)) dirty = true;
                    var headers = SecretStore.UnprotectAll(t.Headers ?? [], out var lost);
                    lostSecrets += lost;
                    AddTask(name, url, status, headers);
                    added++;
                }
            }
            finally { loading = false; }
            if (lostSecrets > 0)
                AppendLog($"⚠ {lostSecrets} 个加密请求头无法解密（tasks.json 可能来自其他 Windows 账号、复制自别的机器或已损坏），已忽略这些凭据，请重新填写 Cookie");
            if (dirty) SaveTasks();
            if (added > 0)
            {
                var msg = $"📂 已恢复 {added} 条历史任务";
                if (resumed > 0) msg += $"（{resumed} 条未完成任务，点击「开始队列下载」继续）";
                if (skipped > 0) msg += $"，已忽略 {skipped} 条重复记录";
                AppendLog(msg);
            }
        }
        catch (Exception e) { AppendLog($"⚠ 读取历史任务失败：{e.Message}"); }
    }
}
