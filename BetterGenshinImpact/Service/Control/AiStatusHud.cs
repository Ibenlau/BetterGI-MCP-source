using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using BetterGenshinImpact.Core.Mask;
using BetterGenshinImpact.Core.Simulator;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.Observation;
using BetterGenshinImpact.GameTask.Runtime;
using Microsoft.Extensions.Logging;
using Vanara.PInvoke;

namespace BetterGenshinImpact.Service.Control;

/// <summary>能画的地方</summary>
/// <param name="Board">官方遮罩的画板</param>
/// <param name="Width">游戏画面的宽，像素</param>
/// <param name="Height">游戏画面的高，像素</param>
internal sealed record AiHudSurface(IMaskWindowDrawingBoard Board, int Width, int Height);

/// <summary>
/// 把 <see cref="AiStatus"/> 画在游戏画面上，按 N 隐藏或展开。
/// 画在官方的遮罩里：点击穿透、不抢焦点、游戏不在前台就不显示，也不会进给 AI 的截图。
/// 全在自己的线程上做，出错就不显示，不影响别的
/// </summary>
/// <param name="read">现在要显示的内容，没有时为 null</param>
/// <param name="findSurface">画在哪，现在不能画时为 null</param>
/// <param name="isToggleDown">N 键现在有没有按下</param>
/// <param name="canToggle">按 N 算不算数：游戏在前台，而且不是在打字</param>
/// <param name="logger">日志</param>
internal sealed class AiStatusHud(Func<AiStatusView?> read, Func<AiHudSurface?> findSurface, Func<bool> isToggleDown, Func<bool> canToggle, ILogger logger)
{
    private static readonly TimeSpan KeyInterval = TimeSpan.FromMilliseconds(30);

    /// <summary>隔这么久重画一次。许多任务结束时会清空整个遮罩，要补上；内容没变时画板不会重绘</summary>
    private static readonly TimeSpan DrawInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>不受“在遮罩上显示识别结果”开关影响</summary>
    internal static readonly MaskWindowDrawingGroup Group = new("McpAiStatus", MaskWindowDrawingKind.Feature);

    // 1080P 下的位置。左边这一块在大世界、对话、大地图里都是空的，正好在官方指标栏上面
    private const double Left = 24;
    private const double Top = 692;
    private const double FontSize = 17;

    private static readonly Color TextColor = Color.FromRgb(240, 240, 240);
    private static readonly Color BackColor = Color.FromArgb(150, 16, 20, 28);

    private IMaskWindowDrawingBoard? _board;
    private bool _isHidden;

    /// <summary>现在是该显示的时段，被 N 隐藏了也算</summary>
    private bool _isDue;

    /// <summary>不认 N 的时候一律当作按着，这样按着 N 切回游戏不会算一次</summary>
    private bool _wasDown = true;

    internal static AiStatusHud Create(bool isRoot, ILogger logger) => new(
        () => AiStatus.Instance.Read(
            new AiScriptState(ControlScriptRunner.Instance.Current, RunnerContext.Instance.CurrentScriptProject?.Name, TaskHandoff.Instance.IsActive),
            GetStopKey(isRoot, ActionPermission.Instance), !ActionPermission.Instance.IsAllowed),
        () => FindSurface(AiStatusSettings.Instance),
        () => Simulation.IsKeyDown(User32.VK.VK_N),
        () => BgiHost.Runtime?.Window.IsForeground == true && !ChatUiHotkeyGuard.ShouldBlockHotkey(null),
        logger);

    /// <summary>
    /// 现在按哪个键能停下 AI，没有时为 null。
    /// 分身里的游戏多半不在用户面前，要在主桌面按组合键，随时有效，见 <see cref="ChildStopKey"/>。
    /// F12 不是一直有效，只看过画面时按了没用，见 <see cref="ActionPermission.IsStopKeyActive"/>
    /// </summary>
    internal static string? GetStopKey(bool isRoot, ActionPermission permission) =>
        !isRoot ? "Ctrl+Alt+F12" : permission.IsStopKeyActive ? "F12" : null;

    internal void Start(CancellationToken cancellationToken)
    {
        new Thread(() => Watch(cancellationToken)) { IsBackground = true, Name = "McpAiStatusHud" }.Start();
    }

    private void Watch(CancellationToken cancellationToken)
    {
        var hasFailed = false;
        var sinceDraw = DrawInterval;
        while (!cancellationToken.IsCancellationRequested)
        {
            var wait = DrawInterval;
            try
            {
                if (sinceDraw >= DrawInterval)
                {
                    sinceDraw = TimeSpan.Zero;
                    Draw();
                }

                if (_isDue)
                {
                    wait = KeyInterval;
                    CheckKey();
                }

                hasFailed = false;
            }
            catch (Exception exception)
            {
                // 漏出这个线程，整个 BetterGI 会退出。接着试，连着出错只记第一次
                if (!hasFailed)
                {
                    hasFailed = true;
                    logger.LogWarning(exception, "没能在游戏画面上显示 AI 状态，不影响别的功能");
                }
            }

            Thread.Sleep(wait);
            sinceDraw += wait;
        }

        try
        {
            _board?.Clear(Group);
        }
        catch (Exception exception)
        {
            logger.LogDebug(exception, "退出时没能清掉画面上的 AI 状态");
        }
    }

    /// <summary>按现在的状态画一次，该收起时清掉</summary>
    internal void Draw()
    {
        var surface = findSurface();
        var view = surface is null ? null : read();
        _isDue = view is not null;
        if (surface is null || view is null || _isHidden)
        {
            _wasDown |= !_isDue;
            _board?.Clear(Group);
            return;
        }

        _board = surface.Board;
        _board.Set(Group, Render(view, surface.Width, surface.Height));
    }

    /// <summary>看一次 N 键。一直按着只算一次</summary>
    internal void CheckKey()
    {
        if (!_isDue || !canToggle())
        {
            _wasDown = true;
            return;
        }

        var isDown = isToggleDown();
        var isPressed = isDown && !_wasDown;
        _wasDown = isDown;
        if (isPressed)
        {
            _isHidden = !_isHidden;
            Draw();
        }
    }

    private static AiHudSurface? FindSurface(AiStatusSettings settings)
    {
        if (!settings.IsShown || BgiHost.Runtime is not { Kind: GameRuntimeKind.Win32Window } runtime)
        {
            return null;
        }

        // 关掉“启用遮罩窗口”时，官方的遮罩其实还在，要自己看。
        // 编辑遮罩布局、开着地图遮罩看大地图时，遮罩不穿透鼠标，画了字的地方会挡住点击，见 MaskWindowViewModel.IsClickThrough
        var mask = BgiHost.Config.MaskWindowConfig;
        if (!mask.MaskEnabled || mask.OverlayLayoutEditEnabled
            || runtime.MaskWindowMapState is IMaskWindowSnapshotSource<MaskWindowMapSnapshot> { Current.IsInBigMap: true })
        {
            return null;
        }

        var viewport = runtime.Window.Viewport;
        return viewport.Width > 0 && viewport.Height > 0 ? new AiHudSurface(runtime.MaskWindowDrawingBoard, viewport.Width, viewport.Height) : null;
    }

    /// <summary>换算成画板上的图形，坐标是游戏画面的像素</summary>
    internal static IReadOnlyList<MaskWindowDrawingShape> Render(AiStatusView view, int width, int height)
    {
        var scale = Math.Min(width / 1920d, height / 1080d);
        var text = new MaskWindowDrawingText($"{view.Doing}\n{view.Summary}", new Point(Left * scale, Top * scale),
            new MaskWindowDrawingTextStyle(TextColor, FontSize * scale, BackColor));
        return [.. view.Marks.SelectMany(RenderMark), text];

        IEnumerable<MaskWindowDrawingShape> RenderMark(AiMark mark) => mark.Target switch
        {
            AiTarget.Click => mark.Points.Select(x => Around(x, 20, Colors.Red)),
            // 只知道在哪一行。左右盖住大世界的提示和对话的选项
            AiTarget.Prompt => mark.Points.Select(x => Box(1090 * scale, x.Y * height / FrameArea.Max - 8 * scale, 740 * scale, 48 * scale, Colors.Cyan)),
            _ => mark.Points.Select((x, i) => Around(x, i == mark.Points.Count - 1 ? 24 : 7, Colors.Lime))
        };

        MaskWindowDrawingShape Around((double X, double Y) center, double radius, Color color) =>
            Box(center.X * width / FrameArea.Max - radius * scale, center.Y * height / FrameArea.Max - radius * scale, radius * 2 * scale, radius * 2 * scale, color);

        static MaskWindowDrawingShape Box(double x, double y, double boxWidth, double boxHeight, Color color) =>
            new MaskWindowDrawingRect(new Rect(x, y, boxWidth, boxHeight), new MaskWindowDrawingStroke(color));
    }
}
