using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Input;
using BetterGenshinImpact.Core.Simulator.Extensions;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.Model.Area;
using BetterGenshinImpact.GameTask.Observation;
using BetterGenshinImpact.GameTask.Runtime;
using OpenCvSharp;
using Vanara.PInvoke;

namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>
/// 用当前运行环境实现动作所需的输入和画面，按键走 BetterGI 现有的前台输入通道
/// </summary>
/// <param name="runtime">当前运行环境</param>
/// <param name="observer">截图和状态识别</param>
/// <param name="permission">用户是否允许操控</param>
/// <param name="maxImageBytes">一次答复里图像的总字节数上限</param>
internal sealed class RuntimeActionGame(
    GameRuntime runtime,
    GameFrameObserver observer,
    ActionPermission permission,
    int maxImageBytes) : IActionGame
{
    /// <summary>动作后附带的图像宽度，与 observe 的默认值一致</summary>
    private const int ImageWidth = 1536;

    /// <summary>一次附很多张图时的宽度，避免答复过大</summary>
    private const int SmallImageWidth = 960;

    private readonly GameViewport _viewport = runtime.Window.Viewport;

    /// <summary>对应的运行环境</summary>
    internal GameRuntime Runtime => runtime;

    /// <summary>窗口大小和缩放是否相同，不同就要重新学习镜头比例</summary>
    internal bool HasSameViewport(RuntimeActionGame other)
    {
        return _viewport.Width == other._viewport.Width && _viewport.Height == other._viewport.Height
               && _viewport.DpiScale.Equals(other._viewport.DpiScale);
    }

    // 与 CameraRotateTask 的经验值一致，首次转向后会按实际效果修正
    public double InitialCountsPerDegree => 4 * _viewport.DpiScale;

    public string? GetStopReason()
    {
        if (!ReferenceEquals(TaskContext.Instance().Runtime, runtime) || !runtime.Window.IsAlive)
        {
            return ActionStopReasons.GameUnavailable;
        }

        if (!permission.IsAllowed)
        {
            return ActionStopReasons.UserStop;
        }

        if (TaskHandoff.Instance.IsTakenBack)
        {
            return ActionStopReasons.TaskResumed;
        }

        if (!runtime.Window.IsForeground)
        {
            return ActionStopReasons.FocusLost;
        }

        var viewport = runtime.Window.Viewport;
        return viewport.Width != _viewport.Width || viewport.Height != _viewport.Height
            ? ActionStopReasons.GameUnavailable
            : null;
    }

    public bool IsFullAccess => FullAccess.Instance.Read();

    public User32.VK? GetKey(GIActions action)
    {
        var key = action.ToActionKey();
        return key is KeyId.None or KeyId.Unknown ? null : key.ToVK();
    }

    public void KeyDown(User32.VK key) => InputHub.Foreground.Keyboard.KeyDown(key);

    public void KeyUp(User32.VK key) => InputHub.Foreground.Keyboard.KeyUp(key);

    public void MoveCamera(int dx, int dy) => InputHub.Foreground.Mouse.MoveMouseBy(dx, dy);

    public bool MoveCursor(double x, double y)
    {
        // 窗口可能被拖动过，每次都取最新位置
        var rect = runtime.Window.Viewport.ScreenRect;
        var target = new POINT(rect.left + (int)(rect.Width * x / FrameArea.Max), rect.top + (int)(rect.Height * y / FrameArea.Max));
        DesktopRegion.DesktopRegionMove(target.X, target.Y);
        Thread.Sleep(20);

        // 点下去之前确认光标真的到了，并且下面就是游戏窗口
        return User32.GetCursorPos(out var actual)
               && Math.Abs(actual.X - target.X) <= 3 && Math.Abs(actual.Y - target.Y) <= 3
               && IsOnGame(actual);
    }

    public (int X, int Y)? GetCursor()
    {
        var rect = runtime.Window.Viewport.ScreenRect;
        return User32.GetCursorPos(out var point) && IsOnGame(point)
            ? ((point.X - rect.left) * FrameArea.Max / rect.Width, (point.Y - rect.top) * FrameArea.Max / rect.Height)
            : null;
    }

    public bool IsCursorVisible()
    {
        var info = new User32.CURSORINFO { cbSize = (uint)Marshal.SizeOf<User32.CURSORINFO>() };
        // 有的程序不改显示标志，而是把光标设成空的，所以两样都看
        return User32.GetCursorInfo(ref info) && info.flags.HasFlag(User32.CursorState.CURSOR_SHOWING) && !info.hCursor.IsNull;
    }

    private bool IsOnGame(POINT point)
    {
        return (nint)User32.GetAncestor(User32.WindowFromPoint(point), User32.GetAncestorFlag.GA_ROOT) == runtime.Window.Handle;
    }

    public void Scroll(int clicks) => InputHub.Foreground.Mouse.VerticalScroll(clicks);

    public FrameState ReadState() => observer.ReadState(runtime);

    public double? ReadYaw() => observer.ReadYaw(runtime);

    public IReadOnlyList<ScreenText> ReadTexts() => observer.ReadTexts(runtime);

    public ImageMatch FindImage(Mat image, FrameArea area) => observer.FindImage(runtime, image, area);

    public bool HasCloseButton() => observer.HasCloseButton(runtime);

    public byte[] ReadThumbnail() => observer.ReadThumbnail(runtime);

    public byte[] ReadDetailThumbnail() => observer.ReadThumbnail(runtime, ActionTools.DetailWidth, ActionTools.DetailHeight);

    public Mat ReadGrayFrame() => observer.ReadGray(runtime, TargetTracker.FrameSize);

    public Task<GameObservation> ObserveAsync(int imageCount, CancellationToken cancellationToken)
    {
        var width = imageCount > 2 ? SmallImageWidth : ImageWidth;
        return observer.ObserveAsync(runtime, FrameArea.Full, true, width, maxImageBytes / imageCount, 1, TimeSpan.Zero, cancellationToken);
    }

    public Task FightAsync(TimeSpan duration, CancellationToken cancellationToken) => BuiltInTasks.FightAsync(duration, cancellationToken);

    public Task<TeleportResult> TeleportAsync(string to, CancellationToken cancellationToken) => BuiltInTasks.TeleportAsync(to, cancellationToken);

    public Task FollowPathAsync(string file, CancellationToken cancellationToken) => BuiltInTasks.FollowPathAsync(file, cancellationToken);

    public string? GetFrameScene(long frameId) => observer.GetFrameScene(frameId);
}
