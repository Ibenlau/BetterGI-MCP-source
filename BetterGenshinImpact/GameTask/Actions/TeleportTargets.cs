using System;
using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.GameTask.AutoTrackPath.Model;

namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>
/// 按说法挑传送点。点位来自 BetterGI 自带的 tp.json，只含提瓦特大地图
/// </summary>
internal static class TeleportTargets
{
    /// <summary>最近的七天神像</summary>
    internal const string Statue = "statue";

    /// <summary>最近的锚点或七天神像</summary>
    internal const string Nearest = "nearest";

    private const string StatueType = "Goddess";
    private const string WaypointType = "TeleportWaypoint";

    /// <summary>做完任务就会消失，不能当作传送目标</summary>
    internal const string OneTimeDomainType = "OneTimeDomain";

    /// <summary>符合说法的全部传送点</summary>
    /// <param name="points">全部传送点</param>
    /// <param name="to"><see cref="Statue"/>、<see cref="Nearest"/>，或地名、秘境名。多个词用空格隔开，要同时符合</param>
    internal static List<GiTpPosition> Find(IEnumerable<GiTpPosition> points, string to)
    {
        var words = to.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return points.Where(to switch
        {
            Statue => x => x.Type == StatueType,
            Nearest => x => x.Type is StatueType or WaypointType,
            _ => x => x.Type != OneTimeDomainType && words.All(Describe(x).Contains)
        }).ToList();
    }

    /// <summary>离某个位置最近的一个</summary>
    internal static GiTpPosition GetNearest(IEnumerable<GiTpPosition> points, double x, double y)
    {
        return points.MinBy(p => (p.X - x) * (p.X - x) + (p.Y - y) * (p.Y - y))!;
    }

    /// <summary>除了选中的，其他也符合说法的，由近到远</summary>
    internal static List<string> DescribeOthers(IEnumerable<GiTpPosition> points, GiTpPosition target)
    {
        return points.Where(p => p != target)
            .OrderBy(p => (p.X - target.X) * (p.X - target.X) + (p.Y - target.Y) * (p.Y - target.Y))
            .Select(Describe).ToList();
    }

    /// <summary>例如“蒙德 / 龙脊雪山 / 雪葬之都·旧宫 - 传送锚点”</summary>
    internal static string Describe(GiTpPosition point)
    {
        return $"{string.Join(" / ", point.Areas.Prepend(point.Country).Where(x => !string.IsNullOrEmpty(x)).Distinct())} - {point.Name}";
    }
}
