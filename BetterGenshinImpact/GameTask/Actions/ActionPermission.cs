using System;
using System.ComponentModel;
using System.Threading;
using System.Windows;
using BetterGenshinImpact.Core.Simulator;
using BetterGenshinImpact.GameTask.Common;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using Vanara.PInvoke;

namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>
/// 用户是否允许 MCP 操控角色。只有用户能在首页重新打开，客户端不能。
/// 只存在内存里：默认允许，重启后恢复默认。
/// 界面、热键、看急停键的线程和控制口会同时读写它
/// </summary>
public sealed class ActionPermission : ObservableObject
{
    /// <summary>急停键。只轮询，不注册全局热键，不影响别的程序使用它</summary>
    private const User32.VK StopKey = User32.VK.VK_F12;

    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(30);

    private readonly Func<bool> _isStopKeyDown;
    private readonly Func<ILogger> _getLogger;
    private readonly Func<bool> _isAiElsewhere;
    private readonly object _lock = new();

    /// <summary>
    /// 允许操控时放行，关掉时看急停键的线程停在它上面等，不空转。
    /// 开关的值就是它，不另存一份：两份对不上时，会变成允许操控、急停键却没人看
    /// </summary>
    private readonly ManualResetEventSlim _allowed = new(true);

    private bool _isUsed;
    private int _isWatching;

    public ActionPermission() : this(() => Simulation.IsKeyDown(StopKey),
        isAiElsewhere: () => AiDesktop.Instance.IsElsewhere)
    {
    }

    /// <param name="isStopKeyDown">急停键现在有没有按下</param>
    /// <param name="getLogger">取日志，看急停键出错时才用</param>
    /// <param name="isAiElsewhere">这一份在主桌面，AI 在桌面分身里操作</param>
    internal ActionPermission(Func<bool> isStopKeyDown, Func<ILogger>? getLogger = null, Func<bool>? isAiElsewhere = null)
    {
        _isStopKeyDown = isStopKeyDown;
        _getLogger = getLogger ?? (() => TaskControl.Logger);
        _isAiElsewhere = isAiElsewhere ?? (() => false);
    }

    /// <summary>全程序共用：热键、首页和控制口看到的是同一个开关</summary>
    public static ActionPermission Instance { get; } = new();

    /// <summary>是否允许操控</summary>
    public bool IsAllowed
    {
        get => _allowed.IsSet;
        set
        {
            if (!value)
            {
                StopRequested?.Invoke();
            }

            SetAllowed(value);
        }
    }

    /// <summary>
    /// 用户按了停止快捷键，或在界面上关了开关，不管这一份 BetterGI 有没有被操控过。用来把“停”传给桌面分身。
    /// F12 不算：用户在主桌面用别的程序时也会按它
    /// </summary>
    internal event Action? StopRequested;

    /// <summary>本次运行中 MCP 是否操控过，或用户关过开关。都没有时首页不显示这个开关</summary>
    public bool IsUsed
    {
        get => Volatile.Read(ref _isUsed);
        set
        {
            lock (_lock)
            {
                if (_isUsed == value)
                {
                    return;
                }

                Volatile.Write(ref _isUsed, value);
            }

            OnPropertyChanged();
        }
    }

    /// <summary>有没有在看急停键：没有时按 F12 停不下来</summary>
    internal bool IsStopKeyActive => Volatile.Read(ref _isWatching) == 1;

    /// <summary>
    /// 用户按了停止快捷键：立即停止动作，并且不再允许操控
    /// </summary>
    /// <returns>是否起了作用；MCP 没有操控过时不做任何事</returns>
    public bool StopByUser()
    {
        StopRequested?.Invoke();
        return StopIfUsed();
    }

    private bool StopIfUsed() => IsUsed && SetAllowed(false);

    /// <summary>
    /// 记录一次操控。从第一次起，急停键在这次运行里一直有效：模型想多久才做下一步说不准，不能设时限
    /// </summary>
    internal void MarkUsed()
    {
        IsUsed = true;
        if (Interlocked.Exchange(ref _isWatching, 1) == 0)
        {
            new Thread(WatchStopKey) { IsBackground = true, Name = "McpStopKey" }.Start();
        }
    }

    /// <summary>急停键和热键在别的线程上改开关，界面那边只能在界面线程上收通知。没有界面时（单元测试）直接通知</summary>
    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        if (Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            _ = dispatcher.BeginInvoke(() => base.OnPropertyChanged(e));
            return;
        }

        base.OnPropertyChanged(e);
    }

    /// <returns>是不是这一次改变的；本来就是这个值时为 false</returns>
    private bool SetAllowed(bool value)
    {
        lock (_lock)
        {
            if (_allowed.IsSet == value)
            {
                return false;
            }

            if (value)
            {
                _allowed.Set();
            }
            else
            {
                _allowed.Reset();
            }
        }

        if (!value)
        {
            // 在“MCP”页关掉后，首页也要显示这个开关：给 AI 的提示都是叫用户去首页打开
            IsUsed = true;
            if (!_isAiElsewhere())
            {
                // 急停键从这时起也有效，不等 AI 真的操控：再打开后，画面和页面上都写着按 F12 停下。
                // AI 在桌面分身里时不看：用户在主桌面别的程序里按 F12，会悄悄关掉这边的开关，分身里的却没停
                MarkUsed();
            }
        }

        OnPropertyChanged(nameof(IsAllowed));
        return true;
    }

    private void WatchStopKey()
    {
        var hasFailed = false;
        while (true)
        {
            try
            {
                _allowed.Wait();
                if (_isStopKeyDown())
                {
                    StopIfUsed();
                }

                hasFailed = false;
            }
            catch (Exception exception)
            {
                // 异常漏出这个线程，整个 BetterGI 会退出；线程停了，急停键就失效。所以接着看，连着出错只记第一次
                if (!hasFailed)
                {
                    hasFailed = true;
                    Report(exception);
                }
            }

            Thread.Sleep(PollInterval);
        }
    }

    private void Report(Exception exception)
    {
        try
        {
            _getLogger().LogError(exception, "看急停键 F12 时出错，会接着看");
        }
        catch (Exception)
        {
            // BetterGI 退出途中可能已经取不到日志，不能因为记不了日志就让线程停掉
        }
    }
}
