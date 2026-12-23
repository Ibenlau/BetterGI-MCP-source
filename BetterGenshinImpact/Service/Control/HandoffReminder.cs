using System;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.Control;

/// <summary>
/// AI 暂停脚本以后很久没有动静，多半是出错或断线了，提醒用户脚本还停着。只提醒，不替用户决定要不要继续
/// </summary>
/// <param name="isPaused">脚本是否还由 AI 停着</param>
/// <param name="getIdle">AI 多久没有动静了</param>
/// <param name="remind">提醒，参数是多久没有动静。不能抛异常</param>
/// <param name="firstAfter">没有动静多久后第一次提醒，之后每次等两倍的时间</param>
/// <param name="pollInterval">检查间隔</param>
internal sealed class HandoffReminder(
    Func<bool> isPaused,
    Func<TimeSpan> getIdle,
    Action<TimeSpan> remind,
    TimeSpan firstAfter,
    TimeSpan pollInterval)
{
    private int _isWatching;

    /// <summary>脚本停住后调用，到它继续或结束为止。已经在看着时不重复</summary>
    internal async Task WatchAsync()
    {
        if (Interlocked.Exchange(ref _isWatching, 1) != 0)
        {
            return;
        }

        try
        {
            var next = firstAfter;
            while (isPaused())
            {
                var idle = getIdle();
                if (idle < firstAfter)
                {
                    // 又有动静了，重新算
                    next = firstAfter;
                }
                else if (idle >= next)
                {
                    remind(idle);
                    next = idle * 2;
                }

                await Task.Delay(pollInterval).ConfigureAwait(false);
            }
        }
        finally
        {
            Volatile.Write(ref _isWatching, 0);
        }
    }
}
