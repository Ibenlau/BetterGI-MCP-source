using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using BetterGenshinImpact.GameTask.Common.Map.MiniMap;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.Recording;

/// <summary>
/// 录制专用的小地图定位，一张地图一个。只和地图追踪共用只读的地图图片和特征，匹配状态各用各的：
/// 录制时可能同时在跑路线、显示地图遮罩或整理上一次录的，共用一份会互相干扰。用完要释放
/// </summary>
internal sealed class GameLocator : IDisposable
{
    /// <summary>位置一下变了这么多（地图图片上的像素），要用整张地图重新确认</summary>
    private const double MaxLocalMove = 150;

    /// <summary>整张地图匹配一次要两秒多，连着失败几次后隔这么多秒再试</summary>
    private const double GlobalInterval = 5;

    private const int QuickAttempts = 3;

    /// <summary>跟着走时匹配得差一点也算；确认整图匹配的结果时要用最严的一档</summary>
    private const int LooseRank = 2;

    private const int StrictRank = 0;

    private static readonly object GlobalLock = new();

    private readonly ISceneMap _map;
    private readonly SceneBaseMapByTemplateMatch? _template;
    private readonly Func<double, double, bool> _isLanding;

    /// <summary>自己新建、自己加载的，用完放掉。和地图追踪共用的不在里面</summary>
    private readonly List<IDisposable> _owned = [];

    /// <summary>拿整张地图找过的小地图和结果。站着不动时好多样本是同一张，不用再找</summary>
    private readonly Dictionary<double, Point2f> _searched = [];
    private bool _isJustLanded;
    private Point2f _previous;

    /// <summary>整张地图匹配出的位置。画面淡入时会认错，要下一帧也对得上才采用</summary>
    private Point2f _candidate;

    private double _lastGlobal;
    private int _attempts;

    /// <param name="name">地图名称，与路线里的 map_name 相同</param>
    /// <param name="map">地图，匹配方式取用户在地图追踪里的设置</param>
    /// <param name="isLanding">某个位置是不是在传送点附近</param>
    /// <param name="isShared">地图图片和特征是不是和地图追踪共用。不共用的自己加载一份，释放时放掉</param>
    internal GameLocator(string name, ISceneMap map, Func<double, double, bool> isLanding, bool isShared = true)
    {
        Name = name;
        _isLanding = isLanding;
        switch (map)
        {
            case SceneBaseMapByTemplateMatch template:
                _template = (SceneBaseMapByTemplateMatch)Activator.CreateInstance(template.GetType())!;
                _owned.Add(GetPreprocessor(_template));
                _template.Layers = isShared ? EnsureLoaded(template.Layers) : Own(BaseMapLayerByTemplateMatch.LoadLayers(template), x => [x.FineGrayMap, x.CoarseColorMatcher]);
                _map = _template;
                break;
            case SceneBaseMap sift:
                _map = new RecordingSiftMap(sift, isShared
                    ? EnsureLoaded(sift.Layers)
                    : Own(BaseMapLayer.LoadLayers(sift), x => [x.TrainDescriptors, .. x.SplitBlocks.SelectMany(row => row).Select(block => block?.Descriptor).OfType<Mat>()]));
                break;
            default:
                map.WarmUp();
                _map = map;
                break;
        }
    }

    /// <summary>自己加载的，记下来以后放掉</summary>
    private List<T> Own<T>(List<T> layers, Func<T, IDisposable[]> getParts)
    {
        _owned.AddRange(EnsureLoaded(layers).SelectMany(getParts));
        return layers;
    }

    /// <summary>里面有十几个 Mat。上游没有释放它，也没有公开，见 GameLocatorTests</summary>
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_miniMapPreprocessor")]
    private static extern ref MiniMapPreprocessor GetPreprocessor(SceneBaseMapByTemplateMatch map);

    /// <summary>地图文件不在时，加载不报错，只是一层都没有</summary>
    private List<T> EnsureLoaded<T>(List<T> layers) => layers.Count > 0 ? layers : throw new InvalidOperationException($"地图 {Name} 的文件不在。");

    public void Dispose()
    {
        _owned.ForEach(x => x.Dispose());
        _owned.Clear();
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
    /// <param name="miniMap">小地图，彩色</param>
    /// <param name="id">它的编号，同一张图的都一样</param>
    /// <param name="next">后一帧的小地图</param>
    internal Point2f? LocateAnywhere(Mat miniMap, double id, Mat next)
    {
        return _map.ConvertImageCoordinatesToGenshinMapCoordinates(LocateNear(next, Search(miniMap, id), StrictRank));
    }

    /// <summary>当前的游戏坐标，定位不到时为 null</summary>
    /// <param name="miniMap">小地图，彩色</param>
    /// <param name="id">它的编号，同一张图的都一样</param>
    /// <param name="time">这一帧的时刻，秒</param>
    /// <param name="canSearch">跟不上时能不能拿整张地图找。画面没显示全时容易找错，不能</param>
    internal Point2f? Locate(Mat miniMap, double id, double time, bool canSearch)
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
            _candidate = Search(miniMap, id);
        }

        return null;
    }

    /// <summary>拿整张地图找，很费处理器。几次录制同时在整理时也一张一张来，不拖慢游戏</summary>
    private Point2f Search(Mat miniMap, double id)
    {
        if (!_searched.TryGetValue(id, out var position))
        {
            lock (GlobalLock)
            {
                _searched[id] = position = _map.GetMiniMapPosition(miniMap);
            }
        }

        return position;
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
