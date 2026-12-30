using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.GameTask.Common.Map.Maps;
using BetterGenshinImpact.GameTask.AutoPathing;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Input;
using BetterGenshinImpact.Core.Simulator.Extensions;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.Model.Area;
using BetterGenshinImpact.GameTask.Observation;
using BetterGenshinImpact.GameTask.Recording;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.Service.Control;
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

    /// <summary>
    /// 环顾拼图里每一格的宽。六张 960 宽的单图拼成一张后，像素不到原来的一半。
    /// 用实机的两圈截图比过：640 宽时近处的字、远处的塔和火堆都还认得出，480 宽时远处的就糊了
    /// </summary>
    private const int AroundTileWidth = 640;

    /// <summary>全程序共用：换了动作、换了执行器，没抬起的键也要接着抬。通道可能切换，每次现取</summary>
    private static readonly KeyReleaser Keys = new(
        key => InputHub.Foreground.Keyboard.KeyDown(key),
        key => InputHub.Foreground.Keyboard.KeyUp(key),
        () => TaskControl.Logger);

    private readonly GameViewport _viewport = runtime.Window.Viewport;

    /// <summary>上次在哪张地图上认的位置，null 是连上游戏后还没认过</summary>
    private string? _positionMap;

    /// <summary>对应的运行环境</summary>
    internal GameRuntime Runtime => runtime;

    /// <summary>动作后附小图，见 <see cref="GameAction.SmallImage"/>。同一个对象会反复用，每次动作前都要设</summary>
    internal bool SmallImages { get; set; }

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
        if (!ReferenceEquals(BgiHost.Runtime, runtime) || !runtime.Window.IsAlive)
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

    public AiAccessLevel Access => AiAccess.Instance.Level;

    public User32.VK? GetKey(GIActions action)
    {
        var key = action.ToActionKey();
        return key is KeyId.None or KeyId.Unknown ? null : key.ToVK();
    }

    public void KeyDown(User32.VK key) => Keys.Press(key);

    public void KeyUp(User32.VK key) => Keys.Release(key);

    public void MoveCamera(int dx, int dy) => InputHub.Foreground.Mouse.MoveMouseBy(dx, dy);

    public bool MoveCursor(double x, double y)
    {
        // 窗口可能被拖动过，每次都取最新位置
        var rect = runtime.Window.Viewport.ScreenRect;
        var target = new POINT(rect.left + (int)(rect.Width * x / FrameArea.Max), rect.top + (int)(rect.Height * y / FrameArea.Max));
        DesktopRegion.DesktopRegionMove(target.X, target.Y);
        Thread.Sleep(20);

        // 点下去之前确认光标真的到了，并且下面就是游戏窗口
        var isThere = User32.GetCursorPos(out var actual)
                      && Math.Abs(actual.X - target.X) <= 3 && Math.Abs(actual.Y - target.Y) <= 3
                      && IsOnGame(runtime, actual);
        if (isThere)
        {
            AiStatus.Instance.NoteClick(x, y);
        }

        return isThere;
    }

    public (int X, int Y)? GetCursor() => GetCursor(runtime);

    internal static (int X, int Y)? GetCursor(GameRuntime runtime)
    {
        var rect = runtime.Window.Viewport.ScreenRect;
        return User32.GetCursorPos(out var point) && IsOnGame(runtime, point)
            ? ((point.X - rect.left) * FrameArea.Max / rect.Width, (point.Y - rect.top) * FrameArea.Max / rect.Height)
            : null;
    }

    public bool IsCursorVisible() => IsCursorShown();

    public bool IsAttended => AiAttendance.Instance.IsAttended;

    internal static bool IsCursorShown()
    {
        var info = new User32.CURSORINFO { cbSize = (uint)Marshal.SizeOf<User32.CURSORINFO>() };
        // 有的程序不改显示标志，而是把光标设成空的，所以两样都看
        return User32.GetCursorInfo(ref info) && info.flags.HasFlag(User32.CursorState.CURSOR_SHOWING) && !info.hCursor.IsNull;
    }

    private static bool IsOnGame(GameRuntime runtime, POINT point)
    {
        return (nint)User32.GetAncestor(User32.WindowFromPoint(point), User32.GetAncestorFlag.GA_ROOT) == runtime.Window.Handle;
    }

    public void Scroll(int clicks) => InputHub.Foreground.Mouse.VerticalScroll(clicks);

    public FrameState ReadState()
    {
        var state = observer.ReadState(runtime);
        AiStatus.Instance.NotePrompt(state);
        return state;
    }

    public double? ReadYaw() => observer.ReadYaw(runtime);

    public MapPoint? ReadPosition(string map)
    {
        if (map != _positionMap)
        {
            // 上次的位置全程序共用：换了地图、游戏重开过，都不能接着从旧位置附近认
            Navigation.Reset();
            _positionMap = map;
        }

        return observer.ReadRegion(runtime, region => ReadPosition(region, map));
    }

    private static MapPoint? ReadPosition(ImageRegion region, string map)
    {
        var method = BgiHost.Config.PathingConditionConfig.MapMatchingMethod;
        var at = Navigation.GetPositionStable(region, map, method);
        return at != default && MapManager.GetMap(map, method).ConvertImageCoordinatesToGenshinMapCoordinates(at) is { } point
            ? new MapPoint(map, point.X, point.Y)
            : null;
    }

    public IReadOnlyList<ScreenText> ReadTexts(FrameArea? area) => observer.ReadTexts(runtime, area ?? FrameArea.Full);

    public ImageMatch FindImage(Mat image, FrameArea area) => observer.FindImage(runtime, image, area);

    public bool HasCloseButton() => observer.HasCloseButton(runtime);

    public bool HasReturnButton() => observer.HasReturnButton(runtime);

    public bool HasExitDoor() => observer.HasExitDoor(runtime);

    public byte[] ReadThumbnail() => observer.ReadThumbnail(runtime);

    public byte[] ReadDetailThumbnail() => observer.ReadThumbnail(runtime, ActionTools.DetailWidth, ActionTools.DetailHeight);

    public Mat ReadGrayFrame() => observer.ReadGray(runtime, TargetTracker.FrameSize);

    public GuideTrail ReadGuideTrail(bool fromAbove)
    {
        var trail = observer.ReadFrame(runtime, frame => GuideTrail.Find(frame, fromAbove));
        AiStatus.Instance.NoteTrail(trail);
        return trail;
    }

    public Task<GameObservation> ObserveGuideAsync(GuideTrail trail, CancellationToken cancellationToken)
    {
        // 没走到时后面还要再附一张平视的，按两张分大小
        return observer.ObserveAsync(runtime, FrameArea.Full, false, SmallImages ? SmallImageWidth : ImageWidth, maxImageBytes / 2, 1, TimeSpan.Zero,
            cancellationToken, SmallImages, (frame, image) => GuideSight.Draw(frame, image, trail));
    }

    public IReadOnlyList<string> ReadQuestLines() => observer.ReadFrame(runtime, QuestText.Read);

    public Task<GameObservation> ObserveAsync(int imageCount, CancellationToken cancellationToken)
    {
        var width = SmallImages || imageCount > 2 ? SmallImageWidth : ImageWidth;
        return observer.ObserveAsync(runtime, FrameArea.Full, true, width, maxImageBytes / imageCount, 1, TimeSpan.Zero, cancellationToken, SmallImages);
    }

    public Mat ReadAroundTile() => observer.ReadFrame(runtime, frame => FrameRenderer.Render(frame, FrameArea.Full, AroundTileWidth, false));

    public async Task<GameObservation> ObserveAroundAsync(IReadOnlyList<Mat> tiles, IReadOnlyList<string> captions, CancellationToken cancellationToken)
    {
        var now = await ObserveAsync(1, cancellationToken).ConfigureAwait(false);
        using var sheet = FrameRenderer.RenderSheet(tiles, captions);
        return now with { Image = FrameRenderer.EncodeJpeg(sheet, maxImageBytes, out var size, SmallImages), ImageSize = size };
    }

    public Task FightAsync(TimeSpan duration, CancellationToken cancellationToken) => BuiltInTasks.FightAsync(duration, cancellationToken);

    public Task TeleportAsync(string to, Action<TeleportResult> chosen, CancellationToken cancellationToken) => BuiltInTasks.TeleportAsync(to, chosen, cancellationToken);

    public Task FollowPathAsync(string file, CancellationToken cancellationToken) => BuiltInTasks.FollowPathAsync(file, cancellationToken);

    public string? GetFrameScene(long frameId) => observer.GetFrameScene(frameId);
}
