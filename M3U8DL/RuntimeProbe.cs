using System.ComponentModel;
using System.Reflection;

namespace M3U8DL;

/// <summary>
/// 启动时的运行时自检：把几个「平时不加载、只有碰到具体操作才按名字加载」的框架程序集
/// 提前点一遍。
/// <para>
/// 起因：有人在升级后立刻遇到
/// <c>System.IO.FileNotFoundException: System.ObjectModel</c>（DataGridView 格式化时由
/// TypeDescriptor 内部按名字加载）。单文件发布把程序集打包进 exe，正常情况下按名字也能取到；
/// 取不到几乎只有一种原因 —— <b>exe 在运行期间被覆盖</b>，内存映射的包体失效。
/// 那种情况下错误会在用户点开某个界面之后才突然冒出来，很难联想到「没重启」。
/// </para>
/// <para>
/// 提前探一遍，就能在启动时把话说明白：要么没问题（返回 null），要么给出一句可操作的提示。
/// </para>
/// </summary>
internal static class RuntimeProbe
{
    /// <summary>探测通过返回 null；有问题返回一句人话。</summary>
    public static string? Run()
    {
        var problems = new List<string>();

        // 1) 类型转换器：DataGridView 每次格式化单元格都要用，缺了会弹 DataError 对话框
        try { TypeDescriptor.GetConverter(typeof(bool)); }
        catch (Exception ex) { problems.Add("TypeConverter 不可用：" + FirstLine(ex)); }

        // 2) 这几个都是运行时按名字加载的（静态引用不到），打包后是否可解析只能实测
        foreach (var name in new[] { "System.ObjectModel", "System.ComponentModel.TypeConverter", "System.Text.Json" })
        {
            try { Assembly.Load(new AssemblyName(name)); }
            catch (Exception ex) { problems.Add($"{name} 加载失败：{FirstLine(ex)}"); }
        }

        return problems.Count == 0 ? null : string.Join("；", problems);
    }

    static string FirstLine(Exception ex) => ex.Message.Replace('\r', ' ').Replace('\n', ' ');
}
