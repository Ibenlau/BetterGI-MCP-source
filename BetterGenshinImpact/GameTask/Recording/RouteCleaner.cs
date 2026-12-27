using System;
using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.GameTask.Actions;

namespace BetterGenshinImpact.GameTask.Recording;

/// <summary>
/// 走过的一点
/// </summary>
/// <param name="X">游戏坐标</param>
/// <param name="Y">游戏坐标</param>
/// <param name="Motion">怎么走到这里的：滑翔，平常走路为 null。攀爬单独成一步，不在路线里</param>
/// <param name="Map">在哪张地图上</param>
internal readonly record struct TrackPoint(double X, double Y, string? Motion, string? Map = null)
{
    /// <summary>不在同一张地图上时，坐标没法比，算作无限远</summary>
    internal double DistanceTo(TrackPoint other) =>
        Map == other.Map ? Math.Sqrt((X - other.X) * (X - other.X) + (Y - other.Y) * (Y - other.Y)) : double.PositiveInfinity;
}

/// <summary>
/// 清理走过的轨迹：剪掉弯路，减少点数。坐标没有高度，所以宁可多走几步，也不剪可能在上下楼的地方
/// </summary>
internal static class RouteCleaner
{
    /// <summary>平时比它近的位移当作定位抖动</summary>
    private const double MinStep = 1;

    /// <summary>去程和回程相距多近才算原路返回。折返楼梯的两段一般隔得比它远</summary>
    private const double RetraceTolerance = 1.2;

    /// <summary>至少往回走了这么远才剪</summary>
    private const int MinRetrace = 5;

    /// <summary>平时简化到什么程度，见 <see cref="Clean"/></summary>
    private const double SimplifyTolerance = 1.2;

    /// <summary>相邻两点最多隔这么远，太远时小偏差会越走越大</summary>
    private const double MaxSpacing = 50;

    /// <param name="track">走过的轨迹</param>
    /// <param name="tolerance">简化后，原来的点离路线最多这么远</param>
    /// <param name="minStep">比它近的位移当作定位抖动</param>
    internal static List<TrackPoint> Clean(IReadOnlyList<TrackPoint> track, double tolerance = SimplifyTolerance, double minStep = MinStep)
    {
        return Simplify(RemoveRetraces(Resample(SmoothMotion(track), minStep)), tolerance);
    }

    /// <summary>
    /// 爬墙前后那两段最多收 <see cref="MapPoint.MaxCount"/> 个点，在墙边转悠久了会超过。
    /// 每次去掉离前后两点连线最近的那个，形状变得最少；首尾都留着
    /// </summary>
    internal static List<MapPoint> Thin(List<MapPoint> points)
    {
        while (points.Count > MapPoint.MaxCount)
        {
            points.RemoveAt(Enumerable.Range(1, points.Count - 2).MinBy(x => OffsetFrom(ToTrack(points[x]), ToTrack(points[x - 1]), ToTrack(points[x + 1]))));
        }

        return points;

        static TrackPoint ToTrack(MapPoint point) => new(point.X, point.Y, null, point.Map);
    }

    /// <summary>只出现一次的滑翔多半是认错，改成和前后一样</summary>
    private static List<TrackPoint> SmoothMotion(IReadOnlyList<TrackPoint> track)
    {
        var result = track.ToList();
        for (var i = 1; i < result.Count - 1; i++)
        {
            if (result[i].Motion != result[i - 1].Motion && result[i - 1].Motion == result[i + 1].Motion)
            {
                result[i] = result[i] with { Motion = result[i - 1].Motion };
            }
        }

        return result;
    }

    /// <summary>按走过的长度重新取点，每一格一个，去掉站着不动时的抖动。首尾和移动方式变化处保留</summary>
    private static List<TrackPoint> Resample(IReadOnlyList<TrackPoint> track, double minStep)
    {
        var result = new List<TrackPoint>();
        for (var i = 0; i < track.Count; i++)
        {
            var point = track[i];
            if (result.Count == 0)
            {
                result.Add(point);
                continue;
            }

            var last = result[^1];
            var distance = last.DistanceTo(point);
            if (distance < minStep && point.Motion == last.Motion && i < track.Count - 1)
            {
                continue;
            }

            // 不在同一张地图上的两点之间没有路，不补点
            for (var step = 1; double.IsFinite(distance) && step < distance; step++)
            {
                var ratio = step / distance;
                result.Add(point with { X = last.X + (point.X - last.X) * ratio, Y = last.Y + (point.Y - last.Y) * ratio });
            }

            // 没有水平位移的，靠移动方式变化留住
            if (distance > 0.01 || point.Motion != last.Motion)
            {
                result.Add(point);
            }
        }

        return result;
    }

    /// <summary>剪掉走出去又沿原路走回来的部分。绕圈不剪：可能是旋转楼梯</summary>
    private static List<TrackPoint> RemoveRetraces(List<TrackPoint> points)
    {
        var isChanged = true;
        while (isChanged)
        {
            isChanged = false;
            var (best, bestAt) = (0, 0);
            for (var i = MinRetrace; i < points.Count - MinRetrace; i++)
            {
                var length = 0;
                while (i - length - 1 >= 0 && i + length + 1 < points.Count
                       && points[i - length - 1].Motion is null && points[i + length + 1].Motion is null && points[i].Motion is null
                       && points[i - length - 1].DistanceTo(points[i + length + 1]) < RetraceTolerance)
                {
                    length++;
                }

                // 在很小的地方转悠时也会前后重合，所以看实际走出去多远
                if (length > best && points[i].DistanceTo(points[i - length]) >= MinRetrace)
                {
                    (best, bestAt) = (length, i);
                }
            }

            if (best > 0)
            {
                points.RemoveRange(bestAt - best + 1, best * 2);
                isChanged = true;
            }
        }

        return points;
    }

    /// <summary>移动方式相同的一段一段简化，变化处的点都留着</summary>
    private static List<TrackPoint> Simplify(List<TrackPoint> points, double tolerance)
    {
        if (points.Count <= 2)
        {
            return points;
        }

        var keep = new SortedSet<int> { 0, points.Count - 1 };
        var start = 0;
        for (var i = 1; i < points.Count; i++)
        {
            if (i == points.Count - 1 || points[i + 1].Motion != points[i].Motion)
            {
                keep.Add(i);
                Reduce(start, i);
                start = i;
            }
        }

        return keep.Select(x => points[x]).ToList();

        void Reduce(int from, int to)
        {
            if (to - from < 2)
            {
                return;
            }

            var (farthest, at) = (0.0, 0);
            for (var i = from + 1; i < to; i++)
            {
                var offset = OffsetFrom(points[i], points[from], points[to]);
                if (offset > farthest)
                {
                    (farthest, at) = (offset, i);
                }
            }

            if (farthest <= tolerance)
            {
                if (points[from].DistanceTo(points[to]) <= MaxSpacing)
                {
                    return;
                }

                at = (from + to) / 2;
            }

            keep.Add(at);
            Reduce(from, at);
            Reduce(at, to);
        }
    }

    /// <summary>一点到线段的距离</summary>
    private static double OffsetFrom(TrackPoint point, TrackPoint from, TrackPoint to)
    {
        var (dx, dy) = (to.X - from.X, to.Y - from.Y);
        var length = dx * dx + dy * dy;
        var ratio = length == 0 ? 0 : Math.Clamp(((point.X - from.X) * dx + (point.Y - from.Y) * dy) / length, 0, 1);
        return point.DistanceTo(point with { X = from.X + dx * ratio, Y = from.Y + dy * ratio });
    }
}
