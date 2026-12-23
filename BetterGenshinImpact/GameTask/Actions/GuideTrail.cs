using System;
using System.Collections.Generic;
using System.Linq;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>
/// 按 V 之后地上那串金色星光（任务导航）。游戏按按下那一刻的位置规划，所以只在停着时看才准。
/// 只看颜色会混进金色装饰、花和图标，所以只认从脚下连成一串的
/// </summary>
/// <param name="Count">连成一串的星光有几颗</param>
/// <param name="Aim">朝哪一点走，0–1000。看不到时为 null</param>
/// <param name="Reach">这串星光离脚下最远有多远，单位是 1080p 画面的像素。越短说明目标越近或前面要拐弯</param>
internal readonly record struct GuideTrail(int Count, (int X, int Y)? Aim, int Reach)
{
    /// <summary>缩到这么大再找，够看清星光，也快</summary>
    private const int Width = 960;

    private const int Height = 540;

    /// <summary>角色脚下大致的位置（960×540 下）。镜头在角色背后，角色站在画面正中偏下</summary>
    private static readonly Point2d Feet = new(480, 380);

    /// <summary>离脚下这么近的星光才算这串的开头</summary>
    private const double StartRadius = 150;

    /// <summary>相邻两颗星光不会隔得比这更远</summary>
    private const double LinkDistance = 55;

    /// <summary>取这个距离范围里的星光定方向：太近会被角色挡住、方向不稳，太远可能已经拐弯</summary>
    private const double AimNear = 100;

    private const double AimFar = 250;

    /// <summary>少于这么多颗不算看到了</summary>
    internal const int MinCount = 5;

    /// <summary>星光是偏亮的金黄色。比任务图标、界面文字的颜色淡（饱和度低），比白雪和灯光的颜色浓</summary>
    private static readonly Scalar Low = new(20, 70, 200);

    private static readonly Scalar High = new(36, 235, 255);

    /// <summary>界面所在的地方（960×540 下）：左上小地图和任务、右边队伍、底部血条和技能、右上图标</summary>
    private static readonly Rect[] Hud =
    [
        new(0, 0, 165, 180),
        new(780, 0, 180, 540),
        new(0, 495, 960, 45),
        new(650, 0, 310, 75)
    ];

    internal bool IsFound => Aim is not null;

    /// <summary>在一帧彩色画面（BGR，任意大小，16:9）里找星光</summary>
    internal static GuideTrail Find(Mat frame)
    {
        using var small = new Mat();
        Cv2.Resize(frame, small, new Size(Width, Height), 0, 0, InterpolationFlags.Area);
        using var hsv = new Mat();
        Cv2.CvtColor(small, hsv, ColorConversionCodes.BGR2HSV);
        using var mask = new Mat();
        Cv2.InRange(hsv, Low, High, mask);
        foreach (var rect in Hud)
        {
            mask[rect].SetTo(Scalar.Black);
        }

        return FromPoints(FindSparks(mask));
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

    /// <summary>从脚下附近的星光出发，把挨着的连起来，取最长的一串</summary>
    internal static GuideTrail FromPoints(IReadOnlyList<Point2d> sparks)
    {
        var used = new bool[sparks.Count];
        List<int> best = [];
        for (var start = 0; start < sparks.Count; start++)
        {
            if (used[start] || sparks[start].DistanceTo(Feet) > StartRadius)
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

        if (best.Count < MinCount)
        {
            return new GuideTrail(best.Count, null, 0);
        }

        var points = best.Select(i => sparks[i]).ToList();
        var farthest = points.MaxBy(x => x.DistanceTo(Feet));
        var ring = points.Where(x => x.DistanceTo(Feet) is >= AimNear and <= AimFar).ToList();
        var aim = ring.Count == 0 ? farthest : MedianDirection(ring);
        return new GuideTrail(points.Count, (ToScale(aim.X, Width), ToScale(aim.Y, Height)), (int)Math.Round(farthest.DistanceTo(Feet) * 1080 / Height));
    }

    /// <summary>取方向居中的那颗，几颗飘散的星光不会把方向带偏</summary>
    private static Point2d MedianDirection(List<Point2d> ring)
    {
        var sorted = ring.OrderBy(x => Math.Atan2(x.X - Feet.X, Feet.Y - x.Y)).ToList();
        return sorted[sorted.Count / 2];
    }

    private static int ToScale(double value, int size) => (int)Math.Round(Math.Clamp(value / size, 0, 1) * 1000);
}
