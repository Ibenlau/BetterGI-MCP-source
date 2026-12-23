using System;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.Recording;

/// <summary>
/// 录制专用的小地图定位，一张地图一个。只和地图追踪共用只读的地图图片，匹配状态各用各的：
/// 录制时可能同时在跑路线或显示地图遮罩，共用一份会互相干扰
/// </summary>
internal sealed class GameLocator
{
    /// <summary>位置一下变了这么多（地图图片上的像素），要用整张地图重新确认</summary>
    private const double MaxLocalMove = 150;

    /// <summary>整张地图匹配一次要两秒多，连着失败几次后隔这么多秒再试</summary>
    private const double GlobalInterval = 5;

    private const int QuickAttempts = 3;

    /// <summary>跟着走时匹配得差一点也算；确认整图匹配的结果时要用最严的一档</summary>
    private const int LooseRank = 2;

    private const int StrictRank = 0;

    private readonly ISceneMap _map;
    private readonly SceneBaseMapByTemplateMatch? _template;
    private readonly Func<double, double, bool> _isLanding;
    private bool _isJustLanded;
    private Point2f _previous;

    /// <summary>整张地图匹配出的位置。画面淡入时会认错，要下一帧也对得上才采用</summary>
    private Point2f _candidate;

    private double _lastGlobal;
    private int _attempts;

    /// <param name="name">地图名称，与路线里的 map_name 相同</param>
    /// <param name="map">地图，匹配方式取用户在地图追踪里的设置</param>
    /// <param name="isLanding">某个位置是不是在传送点附近</param>
    internal GameLocator(string name, ISceneMap map, Func<double, double, bool> isLanding)
    {
        Name = name;
        _isLanding = isLanding;
        _map = map;
        if (_map is SceneBaseMapByTemplateMatch shared)
        {
            var layers = shared.Layers;
            EnsureLoaded(name, layers.Count);
            var own = (SceneBaseMapByTemplateMatch)Activator.CreateInstance(shared.GetType())!;
            own.Layers = layers;
            _map = _template = own;
        }
        else
        {
            _map.WarmUp();
            if (_map is SceneBaseMap sift)
            {
                EnsureLoaded(name, sift.Layers.Count);
            }
        }
    }

    /// <summary>地图文件不在时，加载不报错，只是一层都没有</summary>
    private static void EnsureLoaded(string name, int layers)
    {
        if (layers == 0)
        {
            throw new InvalidOperationException($"地图 {name} 的文件不在。");
        }
    }

    /// <summary>地图名称</summary>
    internal string Name { get; }

    /// <summary>最近一次定位的可信度，0–1。匹配方式给不出时为 null</summary>
    internal double? Confidence => _template?.PrevSuccessResult.Confidence;

    /// <summary>离开了大世界，没确认的位置作废</summary>
    /// <param name="isMoved">出来后一定不在原处，例如传送</param>
    internal void Leave(bool isMoved)
    {
        _candidate = default;
        _attempts = 0;
        if (isMoved)
        {
            _previous = default;
            _isJustLanded = true;
        }
    }

    /// <summary>已经知道这一刻在哪，接着从这里跟</summary>
    internal void MoveTo(Point2f position)
    {
        _previous = _map.ConvertGenshinMapCoordinatesToImageCoordinates(position);
        _candidate = default;
        _attempts = 0;
        _isJustLanded = false;
    }

    /// <summary>在另一帧认出的位置附近认，不影响正在跟的位置。用来回头补前面没认出来的</summary>
    /// <param name="miniMap">小地图，彩色</param>
    /// <param name="near">挨着的一帧的游戏坐标</param>
    internal Point2f? LocateNear(Mat miniMap, Point2f near)
    {
        return _map.ConvertImageCoordinatesToGenshinMapCoordinates(LocateNear(miniMap, _map.ConvertGenshinMapCoordinatesToImageCoordinates(near), LooseRank));
    }

    /// <summary>用整张地图认，要后一帧也对得上才算，返回后一帧的游戏坐标。不影响正在跟的位置</summary>
    internal Point2f? LocateAnywhere(Mat miniMap, Mat next)
    {
        return _map.ConvertImageCoordinatesToGenshinMapCoordinates(LocateNear(next, _map.GetMiniMapPosition(miniMap), StrictRank));
    }

    /// <summary>当前的游戏坐标，定位不到时为 null</summary>
    /// <param name="miniMap">小地图，彩色</param>
    /// <param name="time">这一帧的时刻，秒</param>
    /// <param name="canSearch">跟不上时能不能拿整张地图找。画面没显示全时容易找错，不能</param>
    internal Point2f? Locate(Mat miniMap, double time, bool canSearch)
    {
        var position = LocateNear(miniMap, _previous, LooseRank);
        if (position == default)
        {
            position = LocateNear(miniMap, _candidate, StrictRank);
            _candidate = default;
            // 加载完多半是传送，落点离传送点不远；认到别处去的先不信，几次都这样才可能是剧情送过去的
            if (_isJustLanded && _attempts < QuickAttempts && position != default
                && _map.ConvertImageCoordinatesToGenshinMapCoordinates(position) is { } landing && !_isLanding(landing.X, landing.Y))
            {
                position = default;
            }
        }

        if (position != default)
        {
            _previous = position;
            _attempts = 0;
            _isJustLanded = false;
            return _map.ConvertImageCoordinatesToGenshinMapCoordinates(position);
        }

        if (canSearch && (_attempts < QuickAttempts || time - _lastGlobal >= GlobalInterval))
        {
            _attempts++;
            _lastGlobal = time;
            _candidate = _map.GetMiniMapPosition(miniMap);
        }

        return null;
    }

    private Point2f LocateNear(Mat miniMap, Point2f near, int rank)
    {
        if (near == default)
        {
            return default;
        }

        var position = _template?.GetMiniMapPosition(miniMap, near.X, near.Y, rank) ?? _map.GetMiniMapPosition(miniMap, near.X, near.Y);
        return position.DistanceTo(near) <= MaxLocalMove ? position : default;
    }
}
