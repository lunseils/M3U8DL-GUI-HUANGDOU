using System.ComponentModel;
using System.Reflection;
using System.Windows.Forms;
using M3U8DL.Browser;

namespace M3U8DL;

/// <summary>
/// 给 DataGridView 装一层「不弹窗」的兜底。
/// <para>
/// WinForms 的默认行为：单元格格式化/类型转换失败时会弹出一个模态框
/// “The following exception occurred in the DataGridView ... To replace this default dialog
/// please handle the DataError event.”，把整个界面卡住，而且异常只在那一个框里，
/// 日志里一个字都没有 —— 用户报障时只能发截图。
/// </para>
/// <para>
/// 这里统一接管：标记为已处理（网格继续可用，其余单元格照常显示），
/// 只把「同一原因的第一条」写进界面日志，并给出可操作的提示。
/// </para>
/// </summary>
internal static class GridSafety
{
    const int MaxReported = 20;
    static readonly HashSet<string> Reported = new(StringComparer.Ordinal);
    static readonly object Gate = new();

    /// <param name="grid">要托管的表格。</param>
    /// <param name="report">日志出口（界面日志 / 分析日志）。</param>
    /// <param name="tag">出现在提示里的表格名，便于定位是哪张表。</param>
    public static void Attach(DataGridView grid, Action<string>? report, string tag)
    {
        grid.DataError += (_, e) =>
        {
            // 关键：必须吞掉，否则 WinForms 继续弹默认对话框
            e.ThrowException = false;
            var ex = e.Exception;
            if (ex is null) return;

            var key = ex.GetType().Name + "|" + ex.Message;
            lock (Gate)
            {
                if (Reported.Count >= MaxReported || !Reported.Add(key)) return;
            }

            var where = $"第 {e.RowIndex + 1} 行 / 第 {e.ColumnIndex + 1} 列";
            var hint = "";
            if (ex is FileNotFoundException fnf && !string.IsNullOrEmpty(fnf.FileName))
            {
                // 最典型的场景：程序在运行期间被新的 exe 覆盖，内存映射里的包体读不到了
                hint = $" · 缺程序集 {fnf.FileName.Split(',')[0]}，"
                     + "多半是程序运行期间被覆盖（更新过 exe）。请完全退出本程序后重新启动。";
            }
            try
            {
                report?.Invoke($"⚠ {tag}表格渲染出错（{where}）：{ex.GetType().Name}: "
                             + AnalysisLog.OneLine(ex.Message, 200) + hint);
            }
            catch { /* 记日志本身出错不能再抛，否则就是无限递归的弹窗 */ }
        };
    }
}
