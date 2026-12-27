using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Script;

namespace BetterGenshinImpact.GameTask.Common;

/// <summary>
/// 脚本交接：让正在运行的任务停在原地，由 MCP 操控一会儿，再让它继续。
/// 借用 BetterGI 现有的暂停，同一时刻只有一方在操控。MCP 没有要求交接时，不改变任何行为
/// </summary>
/// <param name="isSuspended">任务是否处于暂停</param>
/// <param name="setSuspended">设置暂停</param>
/// <param name="isCancelled">任务是否已被取消</param>
/// <param name="stopTriggers">停掉自动拾取、自动剧情等实时功能</param>
/// <param name="resumeTriggers">恢复实时功能</param>
internal sealed class TaskHandoff(
    Func<bool> isSuspended,
    Action<bool> setSuspended,
    Func<bool> isCancelled,
    Action stopTriggers,
    Action resumeTriggers)
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(50);

    /// <summary>停住后再等一下，让刚发出的按键做完</summary>
    private static readonly TimeSpan SettleTime = TimeSpan.FromMilliseconds(300);

    /// <summary>
    /// 只有 JS 在休眠时，再等这么久才算停住。脚本可能同时在走路线，路线每隔一小会儿就会检查一次暂停
    /// </summary>
    private static readonly TimeSpan ScriptOnlyTime = TimeSpan.FromSeconds(3);

    /// <summary>任务恢复时，最多等正在做的动作这么久。比动作的最长时间略长：自动战斗里有几秒内不能取消的等待，结束时还会抬起所有按键</summary>
    private static readonly TimeSpan ReturnTimeout = TimeSpan.FromSeconds(45);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly AsyncLocal<bool> _isOperator = new();
    private volatile bool _isRequested;
    private volatile bool _isParked;
    private volatile bool _isEnding;
    private bool _wasSuspended;
    private int _parkedTasks;
    private int _sleepingScripts;
    private int _borrowed;

    /// <summary>现在没有动作借着操控权。任务恢复时等它，不用反复去看</summary>
    private readonly ManualResetEventSlim _returned = new(true);

    private Task _watch = Task.CompletedTask;

    internal static TaskHandoff Instance { get; } = new(
        () => RunnerContext.Instance.IsSuspend,
        value => RunnerContext.Instance.IsSuspend = value,
        () => CancellationContext.Instance.IsCancellationRequested,
        () => RunnerContext.Instance.StopAutoPick(),
        () => RunnerContext.Instance.ResumeAutoPick());

    /// <summary>任务已经停住，现在由 MCP 操控。用户按暂停键恢复、取消任务，或任务结束后都会变回 false</summary>
    internal bool IsActive => _isRequested && _isParked && !_isEnding && isSuspended();

    /// <summary>动作还在做，任务却已经恢复，应当立即停下</summary>
    internal bool IsTakenBack => Volatile.Read(ref _borrowed) != 0 && !IsActive;

    /// <summary>
    /// 让任务停下。没能停住时恢复原样。用户已经按了暂停时，交回后仍保持暂停
    /// </summary>
    /// <returns>是否已经停住</returns>
    internal async Task<bool> BeginAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (IsActive)
            {
                return true;
            }

            await _watch.ConfigureAwait(false);
            _isParked = false;
            _isEnding = false;
            _wasSuspended = isSuspended();
            setSuspended(true);
            _isRequested = true;
            stopTriggers();
            _watch = Task.Run(WatchAsync, CancellationToken.None);
            try
            {
                if (await WaitParkedAsync(timeout, cancellationToken).ConfigureAwait(false))
                {
                    _isParked = true;
                    return IsActive;
                }
            }
            finally
            {
                if (!_isParked)
                {
                    await EndAsync().ConfigureAwait(false);
                }
            }

            return false;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>交回操控权，让任务继续。接手前用户就按了暂停的，由用户自己恢复</summary>
    internal Task EndAsync()
    {
        _isEnding = true;
        if (!_wasSuspended)
        {
            setSuspended(false);
        }

        return _watch;
    }

    /// <summary>
    /// 借用操控权做一个动作，做完要释放
    /// </summary>
    /// <returns>没有交接，或另一个动作还没做完时为 null</returns>
    internal IDisposable? TryBorrow()
    {
        if (!IsActive || Interlocked.CompareExchange(ref _borrowed, 1, 0) != 0)
        {
            return null;
        }

        _returned.Reset();
        var lease = new Lease(() =>
        {
            // 先通知再清标记：清掉之后马上就可能有人再借，那时不能再通知
            _returned.Set();
            Volatile.Write(ref _borrowed, 0);
        });
        if (IsActive)
        {
            return lease;
        }

        // 查完到借到之间，用户恢复了任务。任务那边看到没人借，已经接着跑了，这时动手就是两边一起操控
        lease.Dispose();
        return null;
    }

    /// <summary>
    /// 当前的异步流程及它启动的任务是 MCP 的动作，不受暂停约束。只在调用它的异步方法内有效
    /// </summary>
    internal void EnterOperator() => _isOperator.Value = true;

    /// <summary>现在运行的代码是不是 MCP 的动作。它会用到 BetterGI 现有的任务代码，暂停针对的是脚本，不是它</summary>
    internal bool IsOperator => _isOperator.Value;

    /// <summary>
    /// 任务因暂停而停住时调用。释放时如果 MCP 的动作还没停下，会等它抬起按键
    /// </summary>
    internal IDisposable Park()
    {
        Interlocked.Increment(ref _parkedTasks);
        return new Lease(() =>
        {
            _returned.Wait(ReturnTimeout);
            Interlocked.Decrement(ref _parkedTasks);
        });
    }

    /// <summary>
    /// JS 脚本的休眠。JS 不检查 BetterGI 的暂停，所以交接期间要在这里停住
    /// </summary>
    internal async Task SleepAsync(int millisecondsTimeout, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _sleepingScripts);
        try
        {
            await Task.Delay(millisecondsTimeout, cancellationToken);
            while ((_isRequested && isSuspended()) || Volatile.Read(ref _borrowed) != 0)
            {
                await Task.Delay(PollInterval, cancellationToken);
            }
        }
        finally
        {
            Interlocked.Decrement(ref _sleepingScripts);
        }
    }

    private async Task<bool> WaitParkedAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        var startedAt = Stopwatch.GetTimestamp();
        while (isSuspended() && Stopwatch.GetElapsedTime(startedAt) < timeout)
        {
            if (Volatile.Read(ref _parkedTasks) > 0
                || (Volatile.Read(ref _sleepingScripts) > 0 && Stopwatch.GetElapsedTime(startedAt) > ScriptOnlyTime))
            {
                await Task.Delay(SettleTime, cancellationToken).ConfigureAwait(false);
                return isSuspended();
            }

            await Task.Delay(PollInterval, cancellationToken).ConfigureAwait(false);
        }

        return false;
    }

    /// <summary>
    /// 不管是谁让任务继续的，都在这里收尾，所以恢复实时功能不会漏掉，也不会重复
    /// </summary>
    private async Task WatchAsync()
    {
        while (isSuspended() && !_isEnding)
        {
            if (isCancelled())
            {
                // 暂停中的任务不检查取消，放开后它才会结束
                setSuspended(false);
                break;
            }

            await Task.Delay(PollInterval).ConfigureAwait(false);
        }

        _isParked = false;
        _isRequested = false;
        resumeTriggers();
    }

    private sealed class Lease(Action release) : IDisposable
    {
        private Action? _release = release;

        public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
    }
}
