using System.Collections.Generic;

namespace BetterGenshinImpact.Helpers;

/// <summary>
/// 开发调试用的隔离模式，默认关闭。
/// 只有启动参数 --lab 能开启，让调试中的 BetterGI 不影响同一用户下正在使用的另一份。
/// 未开启时，所有行为必须与上游完全一致。
/// </summary>
internal static class LabMode
{
    /// <summary>
    /// 开启隔离模式的启动参数
    /// </summary>
    internal const string Argument = "--lab";

    /// <summary>
    /// 隔离模式下显示在窗口标题和托盘上的名称
    /// </summary>
    internal const string DisplayName = "BetterGI 开发隔离模式";

    /// <summary>
    /// 当前进程是否处于隔离模式，进程存活期间不变
    /// </summary>
    internal static bool IsEnabled => CommandLineOptions.Instance.IsLabMode;

    /// <summary>
    /// 命名管道、互斥体、凭据等系统级对象的名称前缀
    /// </summary>
    internal static string SystemNamePrefix(bool isLabMode)
    {
        return isLabMode ? "BetterGI.Lab" : "BetterGI";
    }

    /// <summary>
    /// 启动下一个 BetterGI 进程时传递隔离模式。
    /// 新进程不会自己沿用，要再带上启动参数
    /// </summary>
    internal static void AppendTo(ICollection<string> arguments, bool isLabMode)
    {
        if (isLabMode && !arguments.Contains(Argument))
        {
            arguments.Add(Argument);
        }
    }
}
