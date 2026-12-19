using System;
using System.Threading;
using BetterGenshinImpact.Core.Simulator;
using CommunityToolkit.Mvvm.ComponentModel;
using Vanara.PInvoke;

namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>
/// 用户是否允许 MCP 操控角色。只有用户能在首页重新打开，客户端不能。
/// 只存在内存里：默认允许，重启后恢复默认
/// </summary>
public sealed partial class ActionPermission : ObservableObject
{
    /// <summary>急停键。只在 MCP 操控期间轮询，不注册全局热键，不影响别的程序使用它</summary>
    private const User32.VK StopKey = User32.VK.VK_F12;

    /// <summary>最后一次动作之后，急停键继续有效的时间。模型常常要想很久才做下一步</summary>
    private static readonly TimeSpan WatchDuration = TimeSpan.FromMinutes(2);

    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(30);

    private readonly object _lock = new();
    private long _watchUntil;
    private bool _isWatching;

    /// <summary>全程序共用：热键、首页和控制口看到的是同一个开关</summary>
    public static ActionPermission Instance { get; } = new();

    /// <summary>是否允许操控</summary>
    [ObservableProperty]
    private bool _isAllowed = true;

    /// <summary>本次运行中 MCP 是否操控过，或用户关过开关。都没有时首页不显示这个开关</summary>
    [ObservableProperty]
    private bool _isUsed;

    /// <summary>在“MCP”页关掉后，首页也要显示这个开关：给 AI 的提示都是叫用户去首页打开</summary>
    partial void OnIsAllowedChanged(bool value)
    {
        if (!value)
        {
            IsUsed = true;
        }
    }

    /// <summary>
    /// 用户急停：立即停止动作，并且不再允许操控
    /// </summary>
    /// <returns>是否起了作用；MCP 没有操控过时不做任何事</returns>
    public bool StopByUser()
    {
        if (!IsUsed || !IsAllowed)
        {
            return false;
        }

        IsAllowed = false;
        return true;
    }

    /// <summary>
    /// 记录一次操控，并在接下来一段时间里留意急停键
    /// </summary>
    internal void MarkUsed()
    {
        IsUsed = true;
        lock (_lock)
        {
            _watchUntil = Environment.TickCount64 + (long)WatchDuration.TotalMilliseconds;
            if (_isWatching)
            {
                return;
            }

            _isWatching = true;
        }

        new Thread(WatchStopKey) { IsBackground = true, Name = "McpStopKey" }.Start();
    }

    private void WatchStopKey()
    {
        while (true)
        {
            lock (_lock)
            {
                if (Environment.TickCount64 > _watchUntil)
                {
                    _isWatching = false;
                    return;
                }
            }

            if (Simulation.IsKeyDown(StopKey))
            {
                StopByUser();
            }

            Thread.Sleep(PollInterval);
        }
    }
}
