using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Simulator.Extensions;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using BetterGenshinImpact.GameTask.Observation;
using BetterGenshinImpact.GameTask.Recording;
using OpenCvSharp;
using Vanara.PInvoke;

namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>
/// 从头顶往下看一眼的结果
/// </summary>
/// <param name="Trail">路线，没看到时为默认值</param>
/// <param name="Turn">路线从镜头正前方的哪一边开始，向右为正。没看到时为 null</param>
/// <param name="Yaw">路线开始的方位，正北为 0。没看到路线或读不出朝向时为 null</param>
/// <param name="Image">圈出路线的图</param>
internal sealed record GuideGlance(GuideTrail Trail, double? Turn, double? Yaw, GameObservation Image);

/// <summary>
/// 看任务导航：按 V、认地上的星光，看不到时从头顶往下看一眼。
/// 往下看时脚边一整圈都在画面里，路线在身后也看得到，但只看得到几米远，所以走路仍用平视
/// </summary>
internal sealed class GuideSight(IActionGame game, CameraActions camera)
{
    /// <summary>往下看的图在结果里的名称</summary>
    internal const string Label = "guide";

    /// <summary>松开前进键后角色还会滑一下，停稳了再按 V</summary>
    private static readonly TimeSpan StopSettle = TimeSpan.FromMilliseconds(350);

    /// <summary>按下 V 后星光要一会儿才铺开</summary>
    private static readonly TimeSpan TrailAppear = TimeSpan.FromMilliseconds(800);

    /// <summary>每个方向最多看这么多帧。星光一闪一闪，只看一帧会漏，也分不清是星光还是花</summary>
    private const int TrailFrames = 4;

    /// <summary>两帧之间隔这么久，够星光闪一下</summary>
    private static readonly TimeSpan FrameGap = TimeSpan.FromMilliseconds(200);

    /// <summary>镜头压低、回正要这么久</summary>
    private static readonly TimeSpan CameraSettle = TimeSpan.FromMilliseconds(600);

    /// <summary>从抬得最高压到最低也够。游戏自己有下限，多给的没有作用</summary>
    private const double LowerDegrees = -180;

    /// <summary>没有绑定元素视野键、不能自动回正时，从最低处抬起这么多，大约是平视</summary>
    private const double RaiseDegrees = 60;

    /// <summary>滚轮往外滚这么多格，足够拉到最远</summary>
    private const int ZoomOutClicks = 15;

    /// <summary>画给模型看的颜色（洋红，BGR），和金色的星光、地面都分得开</summary>
    private static readonly Scalar MarkColor = new(255, 0, 255);

    /// <summary>
    /// 任务没在追踪时，第一次按 V 只是开始追踪，地上不会有星光（2026-12-27 实机截图：任务栏写着“[V]点击追踪”）。
    /// 追踪中的任务才有距离，所以没读到距离就先按一次
    /// </summary>
    /// <param name="navigate">任务导航键</param>
    /// <param name="lines">现在任务栏的文字</param>
    /// <param name="guard">看护</param>
    /// <returns>追踪之后任务栏的文字</returns>
    internal async Task<IReadOnlyList<string>> TrackAsync(User32.VK navigate, IReadOnlyList<string> lines, ActionGuard guard)
    {
        if (GuideActions.ReadDistance(lines) is not null)
        {
            return lines;
        }

        await guard.PressAsync(navigate, ActionTools.TapDuration).ConfigureAwait(false);
        await guard.DelayAsync(TrailAppear).ConfigureAwait(false);
        return game.ReadQuestLines();
    }

    /// <summary>停稳后按 V，和按之前的画面对着看，认准是星光才返回</summary>
    internal async Task<GuideTrail> PressAndReadAsync(User32.VK navigate, bool fromAbove, ActionGuard guard)
    {
        await guard.DelayAsync(StopSettle).ConfigureAwait(false);
        var before = game.ReadGuideTrail(fromAbove);
        await guard.PressAsync(navigate, ActionTools.TapDuration).ConfigureAwait(false);
        await guard.DelayAsync(TrailAppear).ConfigureAwait(false);
        return await ReadTrailAsync(before, fromAbove, guard).ConfigureAwait(false);
    }

    /// <summary>镜头不动时连看几帧，认准是星光就返回，拿不准时为默认值</summary>
    /// <param name="before">同一个镜头里按 V 之前的画面。镜头转过就不能给</param>
    /// <param name="fromAbove">镜头是不是压到底往下看的</param>
    /// <param name="guard">看护</param>
    internal async Task<GuideTrail> ReadTrailAsync(GuideTrail? before, bool fromAbove, ActionGuard guard)
    {
        var frames = new List<GuideTrail> { game.ReadGuideTrail(fromAbove) };
        while (frames.Count < TrailFrames)
        {
            await guard.DelayAsync(FrameGap).ConfigureAwait(false);
            frames.Add(game.ReadGuideTrail(fromAbove));
            if (GuideTrail.Confirm(frames, before) is { IsFound: true } trail)
            {
                return trail;
            }
        }

        return default;
    }

    /// <summary>
    /// 镜头压到底、拉到最远，按 V 看路线从脚下哪一边开始，留一张图，再把镜头抬回平视。
    /// 不抬回来的话，之后找人、看高处都被锁在脚下
    /// </summary>
    /// <param name="navigate">任务导航键</param>
    /// <param name="faceTrail">看到路线时，回正后朝向它；否则转回原来的方向，图的上方就是正前方</param>
    /// <param name="guard">看护</param>
    /// <param name="outcome">结果，只往里加警告</param>
    internal async Task<GuideGlance> LookDownAsync(User32.VK navigate, bool faceTrail, ActionGuard guard, GameActionOutcome outcome)
    {
        var yaw = await camera.ReadYawAsync(guard).ConfigureAwait(false);
        var level = game.ReadThumbnail();
        await camera.LookAsync(null, null, LowerDegrees, guard, new GameActionOutcome()).ConfigureAwait(false);
        for (var i = 0; i < ZoomOutClicks; i++)
        {
            guard.Send(() => game.Scroll(-1));
            await guard.DelayAsync(TimeSpan.FromMilliseconds(30)).ConfigureAwait(false);
        }

        await guard.DelayAsync(CameraSettle).ConfigureAwait(false);
        if (!ActionTools.IsViewChanged(level, game.ReadThumbnail()))
        {
            outcome.Warn("镜头像是没有压下去，附的图可能不是从头顶往下看的。");
        }

        var trail = await PressAndReadAsync(navigate, true, guard).ConfigureAwait(false);
        var image = await game.ObserveGuideAsync(trail, guard.Token).ConfigureAwait(false);
        double? turn = trail.IsFound ? trail.GetTurnFromAbove() : null;
        double? heading = turn is null || yaw is null ? null : ((yaw + turn) % 360 + 360) % 360;
        await RaiseAsync(guard).ConfigureAwait(false);
        var target = faceTrail ? heading ?? yaw : yaw;
        if (target is not null)
        {
            await camera.LookAsync(null, target, null, guard, new GameActionOutcome()).ConfigureAwait(false);
        }

        return new GuideGlance(trail, turn, heading, image);
    }

    /// <summary>点按元素视野会让镜头回到角色背后平视（实机试过从抬高的镜头回正）</summary>
    private async Task RaiseAsync(ActionGuard guard)
    {
        if (game.GetKey(GIActions.ElementalSight) is { } recenter)
        {
            await guard.PressAsync(recenter, ActionTools.TapDuration).ConfigureAwait(false);
        }
        else
        {
            await camera.LookAsync(null, null, RaiseDegrees, guard, new GameActionOutcome()).ConfigureAwait(false);
        }

        await guard.DelayAsync(CameraSettle).ConfigureAwait(false);
    }

    /// <summary>把看到的写进结果。读得出朝向时只给方位，图的上方对应哪个方位，图自己的状态里有</summary>
    internal static void Report(GuideGlance glance, Dictionary<string, object?> details)
    {
        details["guideVisible"] = glance.Trail.IsFound;
        if (glance.Yaw is { } yaw)
        {
            details["guideYawDeg"] = Math.Round(yaw);
        }
        else if (glance.Turn is { } turn)
        {
            details["guideTurnDeg"] = Math.Round(turn);
        }
    }

    /// <summary>在往下看的图上圈出星光、画箭头指出路线从哪边开始，左下角放大小地图</summary>
    /// <param name="frame">原画面</param>
    /// <param name="image">要给出去的图，直接画在上面</param>
    /// <param name="trail">认到的路线</param>
    internal static void Draw(Mat frame, Mat image, GuideTrail trail)
    {
        var scale = image.Width / (double)GuideTrail.CanvasSize.Width;
        if (trail.IsFound)
        {
            foreach (var spark in trail.Points)
            {
                Cv2.Circle(image, ToImage(spark), (int)Math.Round(9 * scale), MarkColor, 2, LineTypes.AntiAlias);
            }

            // 只画方向：从脚边画到星光那里，不画过去会让人以为整段都能走
            var aim = new Point2d(trail.Aim!.Value.X * GuideTrail.CanvasSize.Width / 1000.0, trail.Aim.Value.Y * GuideTrail.CanvasSize.Height / 1000.0);
            Cv2.ArrowedLine(image, ToImage(GuideTrail.FeetFromAbove), ToImage(aim), MarkColor, 3, LineTypes.AntiAlias);
        }

        var source = MapAssets.MimiMapRect1080P;
        var ratio = frame.Width / 1920.0;
        using var map = new Mat(frame, new Rect((int)(source.X * ratio), (int)(source.Y * ratio), (int)(source.Width * ratio), (int)(source.Height * ratio)));
        var side = (int)Math.Round(212 * scale);
        using var large = new Mat();
        Cv2.Resize(map, large, new Size(side, side), 0, 0, InterpolationFlags.Cubic);
        var place = new Rect(4, image.Height - side - 4, side, side);
        using (var target = new Mat(image, place))
        {
            large.CopyTo(target);
        }

        Cv2.Rectangle(image, place, Scalar.White, 2);

        Point ToImage(Point2d point) => new((int)Math.Round(point.X * scale), (int)Math.Round(point.Y * scale));
    }
}
