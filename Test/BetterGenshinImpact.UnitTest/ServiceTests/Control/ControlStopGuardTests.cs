using System.Collections.Concurrent;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.Service.Control;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Control;

/// <summary>急停要真的停下控制口启动的任务，停下之后才能说停下了</summary>
public sealed class ControlStopGuardTests
{
    private const string Name = "配置组“每日”";

    private readonly ActionPermission _permission = new();
    private readonly TaskCompletionSource _work = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ListLogger _logger = new();
    private int _cancelled;

    private Task Watch(Action? cancel = null) => new ControlStopGuard(_permission, () =>
    {
        Interlocked.Increment(ref _cancelled);
        cancel?.Invoke();
    }, _logger).WatchAsync(Name, _work.Task);

    [Fact]
    public async Task Stop_ShouldWorkWhenOnlyGroupWasStarted()
    {
        // AI 没做过别的动作，急停以前不起作用
        Assert.False(_permission.StopByUser());

        var watching = Watch(() => _work.TrySetResult());
        Assert.True(_permission.StopByUser());

        await watching.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(_cancelled > 0);
        Assert.False(_permission.IsAllowed);
    }

    [Fact]
    public async Task Stop_ShouldRepeatUntilWorkEnds()
    {
        // 启动途中换了新的取消令牌，前两次取消都落空
        var watching = Watch(() =>
        {
            if (Volatile.Read(ref _cancelled) == 3)
            {
                _work.SetResult();
            }
        });
        _permission.IsAllowed = false;

        await watching.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(3, _cancelled);
    }

    [Fact]
    public async Task Stop_ShouldFinishEvenIfAllowedAgain()
    {
        var watching = Watch(() =>
        {
            _permission.IsAllowed = true;
            if (Volatile.Read(ref _cancelled) == 2)
            {
                _work.SetResult();
            }
        });
        _permission.IsAllowed = false;

        await watching.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(2, _cancelled);
    }

    [Fact]
    public async Task Stop_ShouldOnlySayStoppedAfterWorkEnds()
    {
        var watching = Watch();
        _permission.IsAllowed = false;
        await Task.Run(() => SpinWait.SpinUntil(() => Volatile.Read(ref _cancelled) >= 2, TimeSpan.FromSeconds(10)));

        Assert.Equal([$"正在停止 MCP 启动的{Name}"], _logger.Messages);
        Assert.False(watching.IsCompleted);

        _work.SetResult();
        await watching.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal([$"正在停止 MCP 启动的{Name}", $"MCP 启动的{Name}已经停下"], _logger.Messages);
    }

    [Fact]
    public async Task Watch_ShouldLeaveWorkAloneWhenAllowed()
    {
        var watching = Watch();
        _work.SetException(new InvalidOperationException("失败"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => watching.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(0, _cancelled);
        Assert.Empty(_logger.Messages);
    }

    private sealed class ListLogger : ILogger
    {
        private readonly ConcurrentQueue<string> _messages = new();

        internal IReadOnlyList<string> Messages => _messages.ToArray();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            _messages.Enqueue(formatter(state, exception));
    }
}
