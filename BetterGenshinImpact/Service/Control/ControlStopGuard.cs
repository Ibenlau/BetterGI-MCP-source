using System;
using System.Threading.Tasks;
using BetterGenshinImpact.GameTask.Actions;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.Service.Control;

/// <summary>
/// 看着控制口启动的任务，直到它真正结束。期间急停键一直有效；用户急停或关掉总开关，就取消它
/// </summary>
/// <param name="permission">用户是否允许操控</param>
/// <param name="cancel">取消正在运行的任务，会重复调用</param>
/// <param name="logger">日志，用户在游戏遮罩上看得到</param>
internal sealed class ControlStopGuard(ActionPermission permission, Action cancel, ILogger logger)
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(200);

    /// <summary>
    /// 等任务结束。任务自己的异常照常抛出
    /// </summary>
    /// <param name="name">日志里怎么称呼它</param>
    /// <param name="work">已经启动的任务</param>
    internal async Task WatchAsync(string name, Task work)
    {
        var isStopping = false;
        while (!work.IsCompleted)
        {
            permission.MarkUsed();
            if (!isStopping && !permission.IsAllowed)
            {
                // 停下之前用户就重新打开了开关，也要停完这一次
                isStopping = true;
                logger.LogWarning("正在停止 MCP 启动的{Name}", name);
            }

            if (isStopping)
            {
                // 任务启动途中会换新的取消令牌，只取消一次可能落空
                cancel();
            }

            await Task.WhenAny(work, Task.Delay(PollInterval)).ConfigureAwait(false);
        }

        if (isStopping)
        {
            logger.LogWarning("MCP 启动的{Name}已经停下", name);
        }

        await work.ConfigureAwait(false);
    }
}
