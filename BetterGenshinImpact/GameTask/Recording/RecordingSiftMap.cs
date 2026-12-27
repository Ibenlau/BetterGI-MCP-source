using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.Recording;

/// <summary>
/// 录制专用的一份 SIFT 地图。特征是只读的，可以和地图追踪共用，不占双份内存；上次合并好的特征块各留各的：
/// 共用时两边在不同的地方，会互相换掉，特征点和描述对不上就认错，还每次都要重新合并
/// </summary>
internal sealed class RecordingSiftMap : SceneBaseMap
{
    /// <summary>原神坐标里的一块地图有多宽</summary>
    private const int GameBlockWidth = 1024;

    /// <param name="map">地图追踪用的那份，只取大小和坐标</param>
    /// <param name="layers">特征</param>
    internal RecordingSiftMap(SceneBaseMap map, IEnumerable<BaseMapLayer> layers)
        : base(map.Type, map.MapSize, map.MapOriginInImageCoordinate, GetImageBlockWidth(map), map.SplitRow, map.SplitCol)
    {
        Layers = layers.Select(x => new BaseMapLayer(this)
        {
            Floor = x.Floor,
            TrainDescriptors = x.TrainDescriptors,
            TrainKeyPoints = x.TrainKeyPoints,
            SplitBlocks = x.SplitBlocks
        }).ToList();
    }

    /// <summary>原来的那份没有公开这个数，按它换算坐标的结果反推</summary>
    private static int GetImageBlockWidth(SceneBaseMap map) =>
        (int)(map.ConvertGenshinMapCoordinatesToImageCoordinates(new Point2f(-GameBlockWidth, 0)).X - map.MapOriginInImageCoordinate.X);
}
