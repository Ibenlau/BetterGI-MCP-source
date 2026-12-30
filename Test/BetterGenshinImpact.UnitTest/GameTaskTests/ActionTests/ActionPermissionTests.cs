using System.Collections.Concurrent;
using BetterGenshinImpact.GameTask.Actions;
using Microsoft.Extensions.Logging;
using static BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests.ActionTestHelper;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests;

/// <summary>操控开关和急停键：停下后不空转，重新打开马上又有效；中途出什么错，急停键都不能失灵</summary>
public sealed class ActionPermissionTests : IDisposable
{
    private readonly ActionPermission _permission;
    private readonly ListLogger _logger = new();
    private volatile Func<bool> _isKeyDown = () => false;
    private volatile bool _canLog = true;
    private volatile int _reads;

    public ActionPermissionTests()
    {
        _permission = new ActionPermission(() =>
        {
            _reads++;
            return _isKeyDown();
        }, () => _canLog ? _logger : throw new InvalidOperationException("取不到日志"));
    }

    /// <summary>看急停键的线程不会结束，关掉开关让它停着</summary>
    public void Dispose() => _permission.IsAllowed = false;

    [Fact]
    public async Task StopKey_ShouldSleepWhileForbidden_AndWorkAgainOnceAllowed()
    {
        _permission.MarkUsed();
        await PressStopKey();

        var reads = _reads;
        await Task.Delay(200);
        Assert.Equal(reads, _reads);

        _permission.IsAllowed = true;
        await PressStopKey();
    }

    /// <summary>AI 还没操控过，用户先关了开关又打开：首页已经有这个开关了，急停键也要跟着有效</summary>
    [Fact]
    public async Task StopKey_ShouldWorkOnceSwitchIsShown()
    {
        _permission.IsAllowed = false;
        _permission.IsAllowed = true;

        Assert.True(_permission.IsUsed);
        await PressStopKey();
    }

    /// <summary>AI 在桌面分身里时，用户在主桌面别的程序里按 F12，不能悄悄关掉这边的开关：分身里的并没有停</summary>
    [Fact]
    public async Task StopKey_ShouldBeIgnored_WhileAiIsInChildDesktop()
    {
        var reads = 0;
        var permission = new ActionPermission(() => ++reads > 0, isAiElsewhere: () => true) { IsAllowed = false };
        permission.IsAllowed = true;

        await Task.Delay(200);

        Assert.Equal(0, reads);
        Assert.True(permission is { IsAllowed: true, IsUsed: true, IsStopKeyActive: false });
    }

    /// <summary>异常漏出看急停键的线程，整个 BetterGI 会退出</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StopKey_ShouldKeepWorking_AfterReadingFails(bool canLog)
    {
        _canLog = canLog;
        _isKeyDown = () => throw new InvalidOperationException("读不到按键");
        _permission.MarkUsed();
        await WaitUntil(() => _reads > 3);

        await PressStopKey();
        // 连着出错只记第一次
        Assert.Equal(canLog ? 1 : 0, _logger.Count);
    }

    [Fact]
    public async Task StopKey_ShouldStop_EvenIfSubscriberFails()
    {
        _permission.PropertyChanged += (_, _) =>
        {
            if (Thread.CurrentThread.Name == "McpStopKey")
            {
                throw new InvalidOperationException("界面出错");
            }
        };
        _permission.MarkUsed();
        await PressStopKey();

        _permission.IsAllowed = true;
        await PressStopKey();
    }

    /// <summary>急停键、热键和界面可能同时来，只有一处算是它停下的</summary>
    [Fact]
    public void StopByUser_ShouldTakeEffectOnce_WhenCalledTogether()
    {
        _permission.IsUsed = true;
        for (var round = 0; round < 200; round++)
        {
            _permission.IsAllowed = true;
            var stopped = 0;
            Parallel.For(0, 8, _ => Interlocked.Add(ref stopped, _permission.StopByUser() ? 1 : 0));
            Assert.Equal(1, stopped);
        }
    }

    [Fact]
    public void Forbid_ShouldNotifyOnce_AndShowTheSwitch()
    {
        List<string?> changes = [];
        _permission.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        // MCP 没有操控过时，急停不做任何事
        Assert.False(_permission.StopByUser());
        Assert.True(_permission.IsAllowed);

        _permission.IsAllowed = false;
        _permission.IsAllowed = false;
        Assert.True(_permission.IsUsed);
        Assert.Equal([nameof(ActionPermission.IsUsed), nameof(ActionPermission.IsAllowed)], changes);
    }

    /// <summary>按住急停键直到停下，再松开</summary>
    private async Task PressStopKey()
    {
        _isKeyDown = () => true;
        await WaitUntil(() => !_permission.IsAllowed);
        _isKeyDown = () => false;
    }

    private sealed class ListLogger : ILogger
    {
        private readonly ConcurrentQueue<string> _messages = new();

        internal int Count => _messages.Count;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            _messages.Enqueue(formatter(state, exception));
    }
}
