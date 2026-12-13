using System;
using System.Collections.Generic;

namespace BetterGenshinImpact.Helpers;

/// <summary>
/// 开发调试用的隔离模式，默认关闭。
/// 通过启动参数 --lab 或环境变量 BGI_LAB_MODE=1 开启，让调试中的 BetterGI 不影响同一用户下正在使用的另一份。
/// 未开启时，所有行为必须与上游完全一致。
/// </summary>
internal static class LabMode
{
    /// <summary>
    /// 开启隔离模式的启动参数
    /// </summary>
    internal const string Argument = "--lab";

    /// <summary>
    /// 开启隔离模式的环境变量，值为 1 时生效
    /// </summary>
    internal const string EnvironmentVariable = "BGI_LAB_MODE";

    /// <summary>
    /// 隔离模式下显示在窗口标题和托盘上的名称
    /// </summary>
    internal const string DisplayName = "BetterGI 开发隔离模式";

    /// <summary>
    /// 当前进程是否处于隔离模式，进程存活期间不变
    /// </summary>
    internal static bool IsEnabled { get; } = Resolve(
        CommandLineOptions.Instance.IsLabMode,
        Environment.GetEnvironmentVariable(EnvironmentVariable));

    /// <summary>
    /// 根据启动参数和环境变量判断是否开启
    /// </summary>
    internal static bool Resolve(bool hasArgument, string? environmentValue)
    {
        return hasArgument || environmentValue?.Trim() == "1";
    }

    /// <summary>
    /// 命名管道、互斥体、凭据等系统级对象的名称前缀
    /// </summary>
    internal static string SystemNamePrefix(bool isLabMode)
    {
        return isLabMode ? "BetterGI.Lab" : "BetterGI";
    }

    /// <summary>
    /// 启动下一个 BetterGI 进程时传递隔离模式。
    /// 提权和计划任务启动的进程不会继承环境变量，所以统一用启动参数传递
    /// </summary>
    internal static void AppendTo(ICollection<string> arguments, bool isLabMode)
    {
        if (isLabMode && !arguments.Contains(Argument))
        {
            arguments.Add(Argument);
        }
    }
}
