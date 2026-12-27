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
    private readonly Dictionary<User32.VK, KeyHold> _held = [];
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly TimeSpan _timeout;
    private readonly CancellationTokenSource _stopped = new();
    private readonly CancellationTokenRegistration _disconnectRegistration;
    private Task _cancelling = Task.CompletedTask;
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
            GetOrPress(key).ActionUntil = _clock.Elapsed + duration + LeaseMargin;
        }
    }

    /// <summary>
    /// 在后台按住，到时间由看护线程抬起，误差在一个检查间隔内。调用方不必等，也可以提前 <see cref="ReleaseBackground"/>。
    /// 同一个键再按一次会重新计时。和 <see cref="Hold"/> 各算各的：同一个键两边都按着时，都松开才真的抬起
    /// </summary>
    internal void HoldInBackground(User32.VK key, TimeSpan duration)
    {
        lock (_lock)
        {
            GetOrPress(key).BackgroundUntil = _clock.Elapsed + duration;
        }
    }

    /// <summary>松开 <see cref="Hold"/> 按住的键。没按着时不做任何事，也不影响在后台按住的</summary>
    internal void Release(User32.VK key)
    {
        lock (_lock)
        {
            if (_held.TryGetValue(key, out var hold))
            {
                hold.ActionUntil = null;
                ReleaseIfUnused(key, hold);
            }
        }
    }

    /// <summary>在后台按住的键里，最晚的还要多久才到时间。没有按着的为零</summary>
    internal TimeSpan BackgroundLeft
    {
        get
        {
            lock (_lock)
            {
                var until = _held.Values.Max(x => x.BackgroundUntil) ?? TimeSpan.Zero;
                return until > _clock.Elapsed ? until - _clock.Elapsed : TimeSpan.Zero;
            }
        }
    }

    /// <summary>松开在后台按住的键</summary>
    /// <param name="key">哪一个键，不给时全部松开</param>
    internal void ReleaseBackground(User32.VK? key = null)
    {
        lock (_lock)
        {
            foreach (var (held, hold) in _held.Where(x => key is null || x.Key == key).ToList())
            {
                hold.BackgroundUntil = null;
                ReleaseIfUnused(held, hold);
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
            // 不在本线程上执行动作的后续代码，看护线程才能继续工作
            _cancelling = _stopped.CancelAsync();
        }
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
        // 动作的后续代码可能还在别的线程上跑，跑完再释放。其中有出错的也要认领，不然会弹出“未处理的错误”
        _cancelling.ContinueWith(task =>
        {
            _ = task.Exception;
            _stopped.Dispose();
        }, TaskScheduler.Default);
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

                foreach (var (key, hold) in _held.ToList())
                {
                    hold.Expire(_clock.Elapsed);
                    ReleaseIfUnused(key, hold);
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

    private KeyHold GetOrPress(User32.VK key)
    {
        ThrowIfStopped();
        if (!_held.TryGetValue(key, out var hold))
        {
            // 先登记再按下：按下途中出错，看护线程下一轮就会抬起它
            _held[key] = hold = new KeyHold();
            _game.KeyDown(key);
        }

        return hold;
    }

    private void ReleaseIfUnused(User32.VK key, KeyHold hold)
    {
        if (hold is { ActionUntil: null, BackgroundUntil: null } && _held.Remove(key))
        {
            _game.KeyUp(key);
        }
    }

    private void ReleaseHeldKeys()
    {
        foreach (var key in _held.Keys.ToList())
        {
            _held.Remove(key);
            _game.KeyUp(key);
        }
    }

    /// <summary>一个按着的键：正在做的动作和后台各自要按到什么时候，没有按时为 null</summary>
    private sealed class KeyHold
    {
        internal TimeSpan? ActionUntil { get; set; }

        internal TimeSpan? BackgroundUntil { get; set; }

        internal void Expire(TimeSpan now)
        {
            ActionUntil = ActionUntil < now ? null : ActionUntil;
            BackgroundUntil = BackgroundUntil < now ? null : BackgroundUntil;
        }
    }
}
