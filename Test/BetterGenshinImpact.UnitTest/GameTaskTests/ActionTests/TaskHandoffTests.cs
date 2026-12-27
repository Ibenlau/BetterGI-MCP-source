using System.Diagnostics;
using BetterGenshinImpact.GameTask.Common;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests;

/// <summary>
/// 脚本交接：同一时刻只有一方操控，停不住就恢复原样，任何方式恢复都会收尾
/// </summary>
public sealed class TaskHandoffTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private volatile bool _suspended;
    private volatile bool _cancelled;
    private int _triggerStops;

    private TaskHandoff Create() => new(() => _suspended, x => _suspended = x, () => _cancelled,
        () => Interlocked.Increment(ref _triggerStops), () => Interlocked.Decrement(ref _triggerStops));

    /// <summary>模拟走路线这类任务：反复检查暂停，与 TaskControl.TrySuspend 的用法一致</summary>
    private async Task RunTaskAsync(TaskHandoff handoff, Action onStep, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            IDisposable? parked = null;
            while (_suspended)
            {
                parked ??= handoff.Park();
                await Task.Delay(10, CancellationToken.None);
            }

            parked?.Dispose();
            onStep();
            await Task.Delay(10, CancellationToken.None);
        }
    }

    [Fact]
    public async Task Task_ShouldStayStillDuringHandoff_AndContinueAfterwards()
    {
        var handoff = Create();
        using var end = new CancellationTokenSource();
        var steps = 0;
        var task = RunTaskAsync(handoff, () => Interlocked.Increment(ref steps), end.Token);

        Assert.Null(handoff.TryBorrow());
        Assert.True(await handoff.BeginAsync(Timeout, default));
        Assert.True(handoff.IsActive);
        Assert.Equal(1, _triggerStops);

        var before = steps;
        using (var borrowed = handoff.TryBorrow())
        {
            Assert.NotNull(borrowed);
            Assert.Null(handoff.TryBorrow());
            await Task.Delay(200);
        }

        Assert.Equal(before, steps);
        await handoff.EndAsync();
        Assert.False(handoff.IsActive);
        Assert.Null(handoff.TryBorrow());
        Assert.Equal(0, _triggerStops);
        Assert.True(SpinWait.SpinUntil(() => steps > before, Timeout));
        await end.CancelAsync();
        await task;
    }

    [Fact]
    public async Task UserResume_ShouldStopActionBeforeTaskContinues()
    {
        var handoff = Create();
        using var end = new CancellationTokenSource();
        var acting = false;
        var conflict = false;
        var steps = 0;
        var task = RunTaskAsync(handoff, () => { conflict |= Volatile.Read(ref acting); Interlocked.Increment(ref steps); }, end.Token);
        await handoff.BeginAsync(Timeout, default);

        var borrowed = handoff.TryBorrow();
        Volatile.Write(ref acting, true);
        var before = steps;
        _suspended = false; // 用户按了暂停键
        Assert.True(handoff.IsTakenBack);
        // 自动战斗里有几秒内不能取消的等待，任务要一直等到它真的停下
        await Task.Delay(4000);
        Volatile.Write(ref acting, false);
        borrowed!.Dispose();

        Assert.True(SpinWait.SpinUntil(() => steps > before, Timeout));
        Assert.False(conflict);
        await end.CancelAsync();
        await task;
    }

    /// <summary>刚查过任务停着，用户就按了继续：任务已经接着跑，不能再把操控权借出去</summary>
    [Fact]
    public async Task TryBorrow_ShouldGiveUp_WhenTaskResumesAtThatMoment()
    {
        var resumeAfterCheckOn = 0;
        var handoff = new TaskHandoff(() =>
        {
            var isSuspended = _suspended;
            if (Environment.CurrentManagedThreadId == resumeAfterCheckOn)
            {
                _suspended = false;
            }

            return isSuspended;
        }, x => _suspended = x, () => false, () => { }, () => { });
        var parked = handoff.Park();
        Assert.True(await handoff.BeginAsync(Timeout, default));

        resumeAfterCheckOn = Environment.CurrentManagedThreadId;
        Assert.Null(handoff.TryBorrow());
        resumeAfterCheckOn = 0;
        Assert.False(handoff.IsTakenBack);

        // 没借成就不能让任务白等，之后也还能再接手
        await Task.Run(parked.Dispose).WaitAsync(TimeSpan.FromSeconds(2));
        await handoff.EndAsync();
        using (handoff.Park())
        {
            Assert.True(await handoff.BeginAsync(Timeout, default));
            using var borrowed = handoff.TryBorrow();
            Assert.NotNull(borrowed);
        }
    }

    [Fact]
    public async Task UserPause_ShouldSurviveHandoff()
    {
        var handoff = Create();
        _suspended = true;
        // 任务还没停住就放弃，不能把用户的暂停解除
        Assert.False(await handoff.BeginAsync(TimeSpan.FromMilliseconds(200), default));
        Assert.True(_suspended);

        using (handoff.Park())
        {
            Assert.True(await handoff.BeginAsync(Timeout, default));
            using (handoff.TryBorrow())
            {
                Assert.True(handoff.IsActive);
            }

            await handoff.EndAsync().WaitAsync(Timeout);
        }

        Assert.True(_suspended);
        Assert.False(handoff.IsActive);
        Assert.Equal(0, _triggerStops);
    }

    [Fact]
    public async Task Script_ShouldOnlyPauseWhenAsked()
    {
        var handoff = Create();
        _suspended = true; // 用户自己按的暂停，不影响 JS，与官方一致
        await handoff.SleepAsync(1, default).WaitAsync(Timeout);
        _suspended = false;

        // 脚本反复短暂休眠，等用户按键
        using var end = new CancellationTokenSource();
        var steps = 0;
        var script = Task.Run(async () =>
        {
            while (!end.IsCancellationRequested)
            {
                await handoff.SleepAsync(20, default);
                Interlocked.Increment(ref steps);
            }
        });
        Assert.True(await handoff.BeginAsync(Timeout, default));
        var before = steps;
        await Task.Delay(200);
        Assert.Equal(before, steps);

        await handoff.EndAsync();
        Assert.True(SpinWait.SpinUntil(() => steps > before, Timeout));
        await end.CancelAsync();
        await script;
    }

    /// <summary>MCP 借用自动战斗、传送时不受暂停约束，脚本自己的流程仍然受约束</summary>
    [Fact]
    public async Task Operator_ShouldCoverOnlyItsOwnFlow()
    {
        var handoff = Create();
        await OperateAsync();
        Assert.False(handoff.IsOperator);
        Assert.False(await Task.Run(() => handoff.IsOperator));

        async Task OperateAsync()
        {
            handoff.EnterOperator();
            await Task.Yield();
            Assert.True(await Task.Run(() => handoff.IsOperator));
        }
    }

    [Fact]
    public async Task Begin_ShouldRestore_WhenTaskCannotStop()
    {
        var handoff = Create();
        Assert.False(await handoff.BeginAsync(TimeSpan.FromMilliseconds(200), default));
        Assert.False(_suspended);
        Assert.False(handoff.IsActive);
        Assert.Equal(0, _triggerStops);
    }

    [Fact]
    public async Task Cancel_ShouldReleasePausedTask()
    {
        var handoff = Create();
        using (handoff.Park())
        {
            Assert.True(await handoff.BeginAsync(Timeout, default));
            _cancelled = true;
            Assert.True(SpinWait.SpinUntil(() => !_suspended, Timeout));
            Assert.False(handoff.IsActive);
        }

        // 之后用户自己暂停别的任务，不能当成还在交接
        _cancelled = false;
        Assert.True(SpinWait.SpinUntil(() => _triggerStops == 0, Timeout));
        _suspended = true;
        Assert.False(handoff.IsActive);
    }

    [Fact]
    public async Task Script_ShouldStopAtOnce_WhenCancelledDuringHandoff()
    {
        var handoff = Create();
        using var cancel = new CancellationTokenSource();
        var longSleep = handoff.SleepAsync(60_000, cancel.Token);
        Assert.True(await handoff.BeginAsync(Timeout, default));
        var stopwatch = Stopwatch.StartNew();
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => longSleep);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(2));
        await handoff.EndAsync();
    }
}
