using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Vanara.PInvoke;

namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>
/// 一次动作期间的按键看护。所有按键都经过这里，每个键都有截止时间；
/// 失焦、急停、断线、超时时由独立线程立即抬键，不依赖动作自己的代码，也不依赖客户端
/// </summary>
internal sealed class ActionGuard : IDisposable
{
    /// <summary>检查间隔</summary>
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(20);

    /// <summary>按键截止时间比计划时长多留的余量。正常情况由动作自己抬起，到了截止时间才由看护线程抬起</summary>
    private static readonly TimeSpan LeaseMargin = TimeSpan.FromMilliseconds(500);

    private readonly object _lock = new();
    private readonly IActionGame _game;
    private readonly Dictionary<User32.VK, TimeSpan> _held = [];
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly TimeSpan _timeout;
    private readonly CancellationTokenSource _stopped = new();
    private readonly CancellationTokenRegistration _disconnectRegistration;
    private bool _disposed;

    /// <param name="game">游戏输入</param>
    /// <param name="timeout">整个动作的最长时间</param>
    /// <param name="disconnected">客户端断开时触发</param>
    internal ActionGuard(IActionGame game, TimeSpan timeout, CancellationToken disconnected)
    {
        _game = game;
        _timeout = timeout;
        Token = _stopped.Token;
        _disconnectRegistration = disconnected.Register(() => Stop(ActionStopReasons.Disconnected));
        // 用专门的线程：线程池繁忙时也要能及时抬键
        new Thread(Watch) { IsBackground = true, Name = "McpActionGuard", Priority = ThreadPriority.AboveNormal }.Start();
    }

    /// <summary>动作被停止时触发</summary>
    internal CancellationToken Token { get; }

    /// <summary>停止原因，没有被停止时为 null</summary>
    internal string? StopReason { get; private set; }

    /// <summary>正按住的键</summary>
    internal IReadOnlyList<User32.VK> HeldKeys
    {
        get
        {
            lock (_lock)
            {
                return _held.Keys.ToList();
            }
        }
    }

    /// <summary>按下并保持，到期前由调用方 <see cref="Release"/></summary>
    internal void Hold(User32.VK key, TimeSpan duration)
    {
        lock (_lock)
        {
            ThrowIfStopped();
            // 先登记再按下：按下途中出错也会抬起
            _held[key] = _clock.Elapsed + duration + LeaseMargin;
            _game.KeyDown(key);
        }
    }

    /// <summary>
    /// 在后台按住，到时间由看护线程抬起，误差在一个检查间隔内。调用方不必等，也可以提前 <see cref="Release"/>。
    /// 同一个键再按一次会重新计时
    /// </summary>
    internal void HoldFor(User32.VK key, TimeSpan duration)
    {
        lock (_lock)
        {
            ThrowIfStopped();
            var isHeld = _held.ContainsKey(key);
            _held[key] = _clock.Elapsed + duration;
            if (!isHeld)
            {
                _game.KeyDown(key);
            }
        }
    }

    /// <summary>抬起。已经被抬起时不做任何事</summary>
    internal void Release(User32.VK key)
    {
        lock (_lock)
        {
            if (_held.Remove(key))
            {
                _game.KeyUp(key);
            }
        }
    }

    /// <summary>按住一段时间再抬起</summary>
    internal async Task PressAsync(User32.VK key, TimeSpan duration)
    {
        Hold(key, duration);
        try
        {
            await DelayAsync(duration).ConfigureAwait(false);
        }
        finally
        {
            Release(key);
        }
    }

    /// <summary>等待。动作被停止时抛出 <see cref="OperationCanceledException"/></summary>
    internal Task DelayAsync(TimeSpan duration) => Task.Delay(duration, Token);

    /// <summary>发送不需要抬起的输入。与停止互斥，停止之后不会再发出</summary>
    internal void Send(Action input)
    {
        lock (_lock)
        {
            ThrowIfStopped();
            input();
        }
    }

    /// <summary>停止动作并立即抬起所有按键</summary>
    internal void Stop(string reason)
    {
        lock (_lock)
        {
            if (_disposed || StopReason is not null)
            {
                return;
            }

            StopReason = reason;
            ReleaseHeldKeys();
        }

        // 不在本线程上执行动作的后续代码，看护线程才能继续工作
        _ = _stopped.CancelAsync();
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            ReleaseHeldKeys();
        }

        _disconnectRegistration.Dispose();
    }

    private void Watch()
    {
        while (true)
        {
            lock (_lock)
            {
                if (_disposed || StopReason is not null)
                {
                    return;
                }

                foreach (var key in _held.Where(x => x.Value < _clock.Elapsed).Select(x => x.Key).ToList())
                {
                    Release(key);
                }
            }

            string? reason;
            try
            {
                reason = _clock.Elapsed > _timeout ? ActionStopReasons.Timeout : _game.GetStopReason();
            }
            catch (Exception)
            {
                // 查不到状态就不能保证输入只发给游戏
                reason = ActionStopReasons.GameUnavailable;
            }

            if (reason is not null)
            {
                Stop(reason);
                return;
            }

            Thread.Sleep(PollInterval);
        }
    }

    private void ThrowIfStopped()
    {
        if (StopReason is not null || _disposed)
        {
            throw new OperationCanceledException(Token);
        }
    }

    private void ReleaseHeldKeys()
    {
        foreach (var key in _held.Keys.ToList())
        {
            _held.Remove(key);
            try
            {
                _game.KeyUp(key);
            }
            catch (Exception)
            {
                // 一个键抬起失败，不能影响其余的键
            }
        }
    }
}
