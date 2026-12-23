using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using OpenCvSharp;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Control;

/// <summary>假小地图看得有多清楚</summary>
internal enum MiniMapView : byte
{
    /// <summary>怎么都认不出</summary>
    Hidden,

    /// <summary>只有知道大概在哪才认得出</summary>
    Unclear,

    Clear
}

/// <summary>假地图：小地图的像素里直接写着在哪张地图、哪个位置。图片坐标和游戏坐标相同</summary>
/// <param name="id">第几张地图</param>
internal sealed class FakeMap(int id = 0) : ISceneMap
{
    private const double LocalRange = 100;

    internal int GlobalMatches { get; private set; }

    /// <summary>不管给什么图都认成这里，像真的会发生的那样</summary>
    internal Point2f? Misread { get; init; }

    internal static Mat Draw(double x, MiniMapView view, int map = 0)
    {
        var miniMap = new Mat(8, 8, MatType.CV_8UC3, Scalar.Black);
        miniMap.Set(0, 0, new Vec3b((byte)((int)x & 255), (byte)((int)x >> 8), (byte)((int)view | map << 4)));
        return miniMap;
    }

    private (Point2f Position, MiniMapView View) ReadPixels(Mat miniMap)
    {
        var pixel = miniMap.At<Vec3b>(0, 0);
        return Misread is { } wrong ? (wrong, MiniMapView.Clear)
            : pixel.Item2 >> 4 == id ? (new Point2f(pixel.Item0 | (pixel.Item1 << 8), 500), (MiniMapView)(pixel.Item2 & 15))
            : default;
    }

    public Point2f GetMiniMapPosition(Mat miniMap)
    {
        GlobalMatches++;
        return ReadPixels(miniMap) is (var position, MiniMapView.Clear) ? position : default;
    }

    public Point2f GetMiniMapPosition(Mat miniMap, float prevX, float prevY)
    {
        var (position, view) = ReadPixels(miniMap);
        return view != MiniMapView.Hidden && Math.Abs(position.X - prevX) <= LocalRange ? position : default;
    }

    public Point2f? ConvertImageCoordinatesToGenshinMapCoordinates(Point2f imageCoordinates) => imageCoordinates == default ? null : imageCoordinates;

    public Point2f ConvertGenshinMapCoordinatesToImageCoordinates(Point2f? genshinMapCoordinates) => genshinMapCoordinates ?? default;

    public void WarmUp()
    {
    }

    public Point2f GetBigMapPosition(Mat greyBigMapMat) => throw new NotSupportedException();

    public Point2f GetBigMapPosition(Mat greyBigMapMat, Point2f expectedCenter) => throw new NotSupportedException();

    public Rect GetBigMapRect(Mat greyBigMapMat) => throw new NotSupportedException();

    public Rect? ConvertImageCoordinatesToGenshinMapCoordinates(Rect rect) => throw new NotSupportedException();

    public Rect ConvertGenshinMapCoordinatesToImageCoordinates(Rect? rect) => throw new NotSupportedException();
}
