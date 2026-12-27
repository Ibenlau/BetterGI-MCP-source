using System;
using System.Collections.Generic;
using System.Linq;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>
/// 按 V 之后地上那串金色星光（任务导航）。游戏按按下那一刻的位置规划，所以只在停着时看才准。
/// 只看颜色会混进金色装饰、花和图标，所以只认从脚下连成一串的，要往前走还得隔一会儿再看，
/// 见 <see cref="Confirm"/>
/// </summary>
/// <param name="Count">连成一串的星光有几颗</param>
/// <param name="Aim">朝哪一点走，0–1000。看不到时为 null</param>
/// <param name="Reach">从脚下朝 Aim 走，到拐弯或到头有多远，单位是 1080p 画面的像素</param>
internal readonly record struct GuideTrail(int Count, (int X, int Y)? Aim, int Reach)
{
    /// <summary>缩到这么大再找，够看清星光，也快</summary>
    private const int Width = 960;

    private const int Height = 540;

    /// <summary>角色脚下大致的位置（960×540 下）。镜头在角色背后，角色站在画面正中偏下</summary>
    private static readonly Point2d Feet = new(480, 380);

    /// <summary>镜头压到底、从头顶往下看时脚下的位置。按画面正中估计，还没有实机核对，所以周围留得很宽</summary>
    internal static readonly Point2d FeetFromAbove = new(480, 280);

    /// <summary>离脚下这么近的星光才算这串的开头</summary>
    private const double StartRadius = 150;

    /// <summary>相邻两颗星光不会隔得比这更远</summary>
    private const double LinkDistance = 55;

    /// <summary>取这个距离范围里最近的几颗定方向：太近会被角色挡住、方向不稳，太远可能已经拐弯</summary>
    private const double AimNear = 100;

    private const double AimFar = 250;

    /// <summary>星光偏离要走的方向超过这个角度，就是路在那里拐弯了</summary>
    private const double BendAngle = 30;

    /// <summary>少于这么多颗不算看到了</summary>
    internal const int MinCount = 5;

    /// <summary>一串星光总要铺开这么长，挤在一小块的是桌上的灯、衣服上的金饰</summary>
    private const double MinSpan = 45;

    /// <summary>星光是偏亮的金黄色，比任务图标、界面文字的颜色淡（饱和度低）。照在浅色地面上时很淡</summary>
    private static readonly Scalar Low = new(20, 45, 200);

    private static readonly Scalar High = new(36, 235, 255);

    /// <summary>星光自己会发光，要比周围黄这么多。草地上的花、远处的屋顶和地面没有这么突出</summary>
    private const double MinContrast = 40;

    /// <summary>角色右边体力条的橙黄色，比星光浓。它的描边和星光颜色一样，要一起去掉</summary>
    private static readonly Scalar StaminaLow = new(18, 236, 200);

    private static readonly Scalar StaminaHigh = new(30, 255, 255);

    /// <summary>隔一会儿再看，黄色深浅差这么多就算闪了</summary>
    private const int BlinkChange = 20;

    /// <summary>
    /// 一串里至少要有这么大比例在闪。实机隔 0.4–0.8 秒的画面里，星光有四分之一到大半在闪，
    /// 不动的装饰、窗户不到一成，风里的花隔 10 秒约两成
    /// </summary>
    private const double MinBlinkRatio = 0.25;

    /// <summary>按 V 之前同一个镜头里没有成串的，按完一串里至少要有这么大比例是新亮起来的。真的星光几乎全是新的</summary>
    private const double MinFreshRatio = 0.5;

    /// <summary>几帧之间隔这么近的算同一颗</summary>
    private const double SameSpark = 5;

    /// <summary>界面所在的地方（960×540 下）：左上小地图和任务、右边队伍、底部血条和技能、右上图标</summary>
    private static readonly Rect[] Hud =
    [
        new(0, 0, 165, 180),
        new(780, 0, 180, 540),
        new(0, 495, 960, 45),
        new(650, 0, 310, 75)
    ];

    internal bool IsFound => Aim is not null;

    /// <summary>这一串星光的位置（<see cref="CanvasSize"/> 下），画给模型看</summary>
    internal IReadOnlyList<Point2d> Points { get; private init; } = [];

    /// <summary>星光位置所在的画面大小</summary>
    internal static readonly Size CanvasSize = new(Width, Height);

    /// <summary>这一帧里的星光和每一处有多黄，留着和别的帧比</summary>
    private Snapshot? Source { get; init; }

    /// <summary>
    /// 在一帧彩色画面（BGR，任意大小，16:9）里找像星光的一串。单看一帧，花丛、挂旗也会像，
    /// 要不要跟着走看 <see cref="Confirm"/>
    /// </summary>
    /// <param name="frame">画面</param>
    /// <param name="fromAbove">镜头是不是压到底往下看的，脚下的位置不一样</param>
    internal static GuideTrail Find(Mat frame, bool fromAbove = false)
    {
        using var small = new Mat();
        Cv2.Resize(frame, small, new Size(Width, Height), 0, 0, InterpolationFlags.Area);
        using var hsv = new Mat();
        Cv2.CvtColor(small, hsv, ColorConversionCodes.BGR2HSV);
        using var mask = new Mat();
        Cv2.InRange(hsv, Low, High, mask);
        using var yellow = GetYellow(small);
        using var around = new Mat();
        Cv2.Blur(yellow, around, new Size(21, 21));
        using var contrast = new Mat();
        Cv2.Subtract(yellow, around, contrast);
        using var plain = new Mat();
        Cv2.InRange(contrast, Scalar.Black, new Scalar(MinContrast - 1), plain);
        mask.SetTo(Scalar.Black, plain);
        using var stamina = new Mat();
        Cv2.InRange(hsv, StaminaLow, StaminaHigh, stamina);
        using var edge = Mat.Ones(3, 3, MatType.CV_8UC1).ToMat();
        Cv2.Dilate(stamina, stamina, edge);
        mask.SetTo(Scalar.Black, stamina);
        foreach (var rect in Hud)
        {
            using var roi = new Mat(mask, rect);
            roi.SetTo(Scalar.Black);
        }

        // 角色呼吸时镜头会轻轻晃，取周围几个像素里最黄的，晃一两个像素不算变
        using var reach = Mat.Ones(7, 7, MatType.CV_8UC1).ToMat();
        Cv2.Dilate(yellow, yellow, reach);
        yellow.GetArray(out byte[] levels);
        var sparks = FindSparks(mask);
        var feet = fromAbove ? FeetFromAbove : Feet;
        return FromChain(GetChain(sparks, feet), feet) with { Source = new Snapshot(sparks, levels, feet) };
    }

    /// <summary>
    /// 镜头不动、隔一会儿看的几帧合起来看是不是真的星光。星光一闪一闪，花、窗户、木头不会；
    /// 认错了会带着角色走下高处（2026-12-23 实机从塔顶掉下去），所以拿不准就当没看到
    /// </summary>
    /// <param name="frames">按 V 之后看的几帧</param>
    /// <param name="before">镜头没动、按 V 之前的那一帧。有它就能排除本来就在的东西</param>
    internal static GuideTrail Confirm(IReadOnlyList<GuideTrail> frames, GuideTrail? before = null)
    {
        // 每一帧都不成串，合起来才成串的，多半是风吹草动时忽隐忽现的花
        if (!frames.Any(x => x.IsFound))
        {
            return default;
        }

        var snapshots = frames.Select(x => x.Source).OfType<Snapshot>().ToList();
        List<Point2d> sparks = [];
        foreach (var spark in snapshots.SelectMany(x => x.Sparks))
        {
            if (sparks.All(x => x.DistanceTo(spark) > SameSpark))
            {
                sparks.Add(spark);
            }
        }

        var feet = snapshots[0].Feet;
        var chain = GetChain(sparks, feet);
        // 按之前就有一串时，可能是上一次按 V 的还亮着，分不出新旧，只能看闪不闪
        var ratio = MinBlinkRatio;
        if (before is { IsFound: false, Source: { } earlier })
        {
            snapshots.Add(earlier);
            ratio = MinFreshRatio;
        }

        var changed = chain.Count(x => snapshots.Max(y => y.GetLevel(x)) - snapshots.Min(y => y.GetLevel(x)) >= BlinkChange);
        return changed >= Math.Max(2, chain.Count * ratio) ? FromChain(chain, feet) : default;
    }

    /// <summary>每个像素有多黄：红绿都比蓝亮多少</summary>
    private static Mat GetYellow(Mat frame)
    {
        var channels = Cv2.Split(frame);
        try
        {
            var yellow = new Mat();
            Cv2.Min(channels[1], channels[2], yellow);
            Cv2.Subtract(yellow, channels[0], yellow);
            return yellow;
        }
        finally
        {
            foreach (var channel in channels)
            {
                channel.Dispose();
            }
        }
    }

    /// <summary>每颗星光的中心。太大的是整块金色的东西，不是星光</summary>
    private static List<Point2d> FindSparks(Mat mask)
    {
        using var labels = new Mat();
        using var stats = new Mat();
        using var centroids = new Mat();
        var count = Cv2.ConnectedComponentsWithStats(mask, labels, stats, centroids, PixelConnectivity.Connectivity8, MatType.CV_32S);
        var sparks = new List<Point2d>();
        for (var i = 1; i < count; i++)
        {
            var area = stats.At<int>(i, (int)ConnectedComponentsTypes.Area);
            var width = stats.At<int>(i, (int)ConnectedComponentsTypes.Width);
            var height = stats.At<int>(i, (int)ConnectedComponentsTypes.Height);
            if (area <= 100 && width < 30 && height < 30)
            {
                sparks.Add(new Point2d(centroids.At<double>(i, 0), centroids.At<double>(i, 1)));
            }
        }

        return sparks;
    }

    internal static GuideTrail FromPoints(IReadOnlyList<Point2d> sparks) => FromChain(GetChain(sparks, Feet), Feet);

    /// <summary>从脚下附近的星光出发，把挨着的连起来，取最长的一串，由近到远</summary>
    private static List<Point2d> GetChain(IReadOnlyList<Point2d> sparks, Point2d feet)
    {
        var used = new bool[sparks.Count];
        List<int> best = [];
        for (var start = 0; start < sparks.Count; start++)
        {
            if (used[start] || sparks[start].DistanceTo(feet) > StartRadius)
            {
                continue;
            }

            var chain = new List<int> { start };
            used[start] = true;
            for (var next = 0; next < chain.Count; next++)
            {
                for (var j = 0; j < sparks.Count; j++)
                {
                    if (!used[j] && sparks[chain[next]].DistanceTo(sparks[j]) < LinkDistance)
                    {
                        used[j] = true;
                        chain.Add(j);
                    }
                }
            }

            if (chain.Count > best.Count)
            {
                best = chain;
            }
        }

        return best.Select(i => sparks[i]).OrderBy(x => x.DistanceTo(feet)).ToList();
    }

    /// <summary>由近到远的一串星光指向哪、直着的一段有多远</summary>
    private static GuideTrail FromChain(List<Point2d> points, Point2d feet)
    {
        if (points.Count < MinCount || points.Max(a => points.Max(b => a.DistanceTo(b))) < MinSpan)
        {
            return new GuideTrail(points.Count, null, 0);
        }

        var ring = points.Where(x => x.DistanceTo(feet) is >= AimNear and <= AimFar).Take(MinCount).ToList();
        var aim = ring.Count == 0 ? points[^1] : MedianDirection(ring, feet);
        return new GuideTrail(points.Count, (ToScale(aim.X, Width), ToScale(aim.Y, Height)), (int)Math.Round(GetStraight(points, aim, feet) * 1080 / Height)) { Points = points };
    }

    /// <summary>
    /// 朝要走的方向，到拐弯的地方有多远。急弯后面的星光往旁边铺得很长，按最远的一颗算就会走过头撞墙。
    /// 脚边的星光常在身体一侧，方向不准，不看
    /// </summary>
    /// <param name="points">连成一串的星光，由近到远</param>
    /// <param name="aim">要走的方向</param>
    /// <param name="feet">脚下的位置</param>
    private static double GetStraight(List<Point2d> points, Point2d aim, Point2d feet)
    {
        var direction = GetDirection(aim, feet);
        return points.Where(x => x.DistanceTo(feet) >= AimNear).SkipWhile(x => !IsAhead(x)).TakeWhile(IsAhead)
            .Select(x => x.DistanceTo(feet)).LastOrDefault();

        bool IsAhead(Point2d point) => Math.Abs(CameraActions.Normalize(GetDirection(point, feet) - direction)) <= BendAngle;
    }

    /// <summary>取方向居中的那颗，几颗飘散的星光不会把方向带偏</summary>
    private static Point2d MedianDirection(List<Point2d> ring, Point2d feet)
    {
        var sorted = ring.OrderBy(x => GetDirection(x, feet)).ToList();
        return sorted[sorted.Count / 2];
    }

    /// <summary>从脚下看过去的方向，画面正上方为 0 度，向右为正</summary>
    private static double GetDirection(Point2d point, Point2d feet) => Math.Atan2(point.X - feet.X, feet.Y - point.Y) * 180 / Math.PI;

    /// <summary>从头顶往下看时，路线在镜头正前方的哪一边：0 为正前方，向右为正，身后为 180</summary>
    internal double GetTurnFromAbove() => GetDirection(new Point2d(Aim!.Value.X * Width / 1000.0, Aim.Value.Y * Height / 1000.0), FeetFromAbove);

    private static int ToScale(double value, int size) => (int)Math.Round(Math.Clamp(value / size, 0, 1) * 1000);

    /// <param name="Sparks">这一帧里所有像星光的点</param>
    /// <param name="Levels">960×540 下每个像素附近有多黄</param>
    /// <param name="Feet">这一帧里脚下的位置</param>
    private sealed record Snapshot(IReadOnlyList<Point2d> Sparks, byte[] Levels, Point2d Feet)
    {
        internal int GetLevel(Point2d point) => Levels[(int)Math.Round(point.Y) * Width + (int)Math.Round(point.X)];
    }
}
