using System;
using System.Collections.Generic;
using System.Linq;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>
/// 转动镜头后，在新画面里找出原来的目标落在哪，用来校正没转到位的部分。
/// 镜头绕着角色转，同样的转动，近处的东西在画面上移动得比远处少，所以只认目标本身，不看背景
/// </summary>
internal sealed class TargetTracker : IDisposable
{
    /// <summary>比较用的灰度画面大小</summary>
    internal static readonly Size FrameSize = new(960, 540);

    /// <summary>1080P 下镜头的焦距（像素），实测值，相当于纵向视野约 43 度</summary>
    internal const double FocalLength = 1370;

    private const double Focal = FocalLength / 2;
    private const int SearchX = 90;
    private const int SearchY = 110;

    /// <summary>同一个目标上的小块，位移应当一致，允许的差别</summary>
    private const double VoteRadius = 6;

    /// <summary>
    /// 平时以目标为中心取的小块。取得小而密：目标旁边有近处的窗台、栏杆时，大块会认成它们，
    /// 它们在画面上几乎不动，就会以为转少了而转过头（2026-12-23 实机遇到）
    /// </summary>
    private static readonly (int Size, int Offset)[] Patches = [(20, 5), (28, 7), (40, 9), (56, 11)];

    /// <summary>
    /// 瞄准时取的小块。准星和蓄力的光会挡住正中一点，要有大些的；目标紧挨着别的东西时，又只有小块认得准，所以合用
    /// </summary>
    private static readonly (int Size, int Offset)[] AimPatches = [.. Patches, (28, 9), (40, 12), (56, 16), (80, 20)];

    /// <summary>不随镜头移动的部分：界面和角色自己。左、上、右、下，占画面的比例</summary>
    private static readonly (double Left, double Top, double Right, double Bottom)[] FixedAreas =
    [
        (0, 0, 0.16, 0.24), (0.16, 0, 0.21, 0.09), (0.68, 0, 1, 0.11), (0.86, 0.2, 1, 0.58),
        (0.8, 0.72, 1, 1), (0, 0.9, 1, 1), (0.445, 0.36, 0.555, 1)
    ];

    private readonly Mat _before;
    private readonly Mat _mask;
    private readonly (double Turn, double Pitch) _target;
    private double _zoom = 1;
    private (int Size, int Offset)[] _patches = Patches;

    /// <summary>目标在画面上少动了多少，镜头就要多转多少。平时和瞄准时不同，进入瞄准后重新量</summary>
    internal (double X, double Y) Scale { get; set; } = (1, 1);

    /// <summary>
    /// 记住转动前的画面
    /// </summary>
    /// <param name="before">转动前的画面，大小为 <see cref="FrameSize"/> 的灰度图</param>
    /// <param name="turn">目标在正中右侧多少度</param>
    /// <param name="pitch">目标在正中上方多少度</param>
    internal TargetTracker(Mat before, double turn, double pitch)
    {
        _before = before.Clone();
        _target = (turn, pitch);
        _mask = new Mat(FrameSize, MatType.CV_8UC1, Scalar.White);
        foreach (var (left, top, right, bottom) in FixedAreas)
        {
            var topLeft = new Point(left * FrameSize.Width, top * FrameSize.Height);
            Cv2.Rectangle(_mask, topLeft, new Point(right * FrameSize.Width, bottom * FrameSize.Height), Scalar.Black, -1);
        }
    }

    /// <summary>
    /// 进入瞄准后镜头会往前移，目标变大。换几种大小各找一次，找到后一直按那个大小找
    /// </summary>
    /// <returns>目标相对画面正中的角度；找不到时为 null</returns>
    internal (double Turn, double Pitch)? LocateZoomed(Mat after)
    {
        (double Turn, double Pitch)? best = null;
        double bestWeight = 0, bestZoom = 1;
        _patches = AimPatches;
        foreach (var zoom in (double[])[1, 1.1, 1.2, 1.35, 1.5])
        {
            _zoom = zoom;
            var found = Locate(after, 0, 0, null, out var weight);
            if (found is not null && weight > bestWeight)
            {
                (best, bestWeight, bestZoom) = (found, weight, zoom);
            }
        }

        _zoom = bestZoom;
        return best;
    }

    /// <summary>
    /// 在新画面里找目标
    /// </summary>
    /// <param name="after">转动后的画面</param>
    /// <param name="turn">估计目标现在在正中右侧多少度</param>
    /// <param name="pitch">估计目标现在在正中上方多少度</param>
    /// <param name="isExpected">已经量出目标会动多少时，只认符合的位置。目标旁边远近不同的东西动得不一样多</param>
    /// <returns>目标相对画面正中的角度，向右、向上为正；找不到或被挡住时为 null</returns>
    internal (double Turn, double Pitch)? Locate(Mat after, double turn, double pitch, Func<(double Turn, double Pitch), bool>? isExpected = null)
    {
        return Locate(after, turn, pitch, isExpected, out _);
    }

    private (double Turn, double Pitch)? Locate(Mat after, double turn, double pitch, Func<(double Turn, double Pitch), bool>? isExpected, out double total)
    {
        // 先变换成预期的样子，近边缘处的拉伸才不会影响匹配
        var (centerX, centerY) = ToPoint(turn, pitch);
        using var rotation = GetRotation(_target, (turn, pitch));
        using var zoom = Mat.FromArray(new[,] { { _zoom, 0, centerX * (1 - _zoom) }, { 0, _zoom, centerY * (1 - _zoom) }, { 0, 0, 1 } });
        using Mat view = zoom * rotation;
        using var expected = new Mat();
        using var mask = new Mat();
        Cv2.WarpPerspective(_before, expected, view, FrameSize);
        Cv2.WarpPerspective(_mask, mask, view, FrameSize, InterpolationFlags.Nearest);

        var bounds = new Rect(new Point(0, 0), FrameSize);
        var votes = new List<(double X, double Y, double Weight)>();
        foreach (var (size, offset) in _patches)
        {
            for (var i = 0; i < 9; i++)
            {
                var patch = new Rect((int)(centerX - size / 2.0) + (i % 3 - 1) * offset, (int)(centerY - size / 2.0) + (i / 3 - 1) * offset, size, size);
                if (bounds.Intersect(patch) != patch)
                {
                    continue;
                }

                using var visible = new Mat(mask, patch);
                using var template = new Mat(expected, patch);
                Cv2.MeanStdDev(template, out _, out var deviation);
                // 天空、墙面之类没有纹理的地方匹配不准
                if (Cv2.CountNonZero(visible) < size * size * 0.8 || deviation.Val0 < 6)
                {
                    continue;
                }

                var area = bounds.Intersect(new Rect(patch.X - SearchX, patch.Y - SearchY, size + 2 * SearchX, size + 2 * SearchY));
                using var region = new Mat(after, area);
                using var result = new Mat();
                Cv2.MatchTemplate(region, template, result, TemplateMatchModes.CCoeffNormed);
                Cv2.MinMaxLoc(result, out _, out var score, out _, out var location);
                if (score > 0.6)
                {
                    votes.Add((area.X + location.X - patch.X, area.Y + location.Y - patch.Y, score));
                }
            }
        }

        // 认错的小块会散落各处，认对的会聚在一起
        var group = FindLargestGroup(votes);
        total = group.Sum(v => v.Weight);
        if (isExpected is null)
        {
            var isClear = group.Count >= _patches.Length * 2 && total >= 2 * FindLargestGroup(votes.Except(group).ToList()).Sum(v => v.Weight);
            return isClear ? GetPlace(group) : null;
        }

        for (; group.Count >= 6; group = FindLargestGroup(votes))
        {
            var place = GetPlace(group);
            if (isExpected(place))
            {
                return place;
            }

            votes = votes.Except(group).ToList();
        }

        return null;

        (double Turn, double Pitch) GetPlace(List<(double X, double Y, double Weight)> votesForPlace)
        {
            var weight = votesForPlace.Sum(v => v.Weight);
            var x = centerX + votesForPlace.Sum(v => v.X * v.Weight) / weight;
            var y = centerY + votesForPlace.Sum(v => v.Y * v.Weight) / weight;
            return ToAngles(x - FrameSize.Width / 2.0, FrameSize.Height / 2.0 - y, Focal);
        }
    }

    private static (double X, double Y) ToPoint(double turn, double pitch)
    {
        var (t, p) = (turn * Math.PI / 180, pitch * Math.PI / 180);
        return (FrameSize.Width / 2.0 + Focal * Math.Tan(t), FrameSize.Height / 2.0 - Focal * Math.Tan(p) / Math.Cos(t));
    }

    /// <summary>把原画面上位于 from 的点移到 to 的变换</summary>
    private static Mat GetRotation((double Turn, double Pitch) from, (double Turn, double Pitch) to)
    {
        using var first = Mat.FromArray(GetHomography(from.Turn * Math.PI / 180, from.Pitch * Math.PI / 180));
        using var second = Mat.FromArray(GetHomography(to.Turn * Math.PI / 180, to.Pitch * Math.PI / 180));
        using Mat inverse = second.Inv();
        return inverse * first;
    }

    private static List<(double X, double Y, double Weight)> FindLargestGroup(List<(double X, double Y, double Weight)> votes)
    {
        return votes.Select(v => votes.Where(o => Math.Abs(o.X - v.X) <= VoteRadius && Math.Abs(o.Y - v.Y) <= VoteRadius).ToList())
            .MaxBy(g => g.Sum(v => v.Weight)) ?? [];
    }

    /// <summary>画面上的一点（相对正中，向右、向上为正）对应的角度</summary>
    internal static (double Turn, double Pitch) ToAngles(double x, double y, double focal)
    {
        return (Math.Atan2(x, focal) * 180 / Math.PI, Math.Atan2(y, Math.Sqrt(focal * focal + x * x)) * 180 / Math.PI);
    }

    /// <summary>镜头向右转 turn、向上转 pitch（弧度）后，原画面上的点移到哪里</summary>
    internal static double[,] GetHomography(double turn, double pitch)
    {
        var (sinT, cosT) = Math.SinCos(turn);
        var (sinP, cosP) = Math.SinCos(pitch);
        double[,] r =
        {
            { cosT, 0, -sinT },
            { sinP * sinT, cosP, sinP * cosT },
            { cosP * sinT, -sinP, cosP * cosT }
        };

        const double cx = 480, cy = 270;
        var h = new double[3, 3];
        for (var c = 0; c < 3; c++)
        {
            // K·R
            double[] k = [Focal * r[0, c] + cx * r[2, c], Focal * r[1, c] + cy * r[2, c], r[2, c]];
            for (var row = 0; row < 3; row++)
            {
                h[row, c] = k[row];
            }
        }

        for (var row = 0; row < 3; row++)
        {
            // (K·R)·K⁻¹
            var (a, b, d) = (h[row, 0], h[row, 1], h[row, 2]);
            (h[row, 0], h[row, 1], h[row, 2]) = (a / Focal, b / Focal, d - a * cx / Focal - b * cy / Focal);
        }

        return h;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _before.Dispose();
        _mask.Dispose();
    }
}
