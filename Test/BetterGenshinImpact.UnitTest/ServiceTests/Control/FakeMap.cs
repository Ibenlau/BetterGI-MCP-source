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

/// <summary>假地图：小地图上直接写着在哪张地图、哪个位置。图片坐标和游戏坐标相同</summary>
/// <param name="id">第几张地图</param>
internal sealed class FakeMap(int id = 0) : ISceneMap
{
    private const double LocalRange = 100;

    /// <summary>画成黑白方块，一个二进制位一块，存成 JPEG 也读得准</summary>
    private const int Block = 8;

    private const int Size = 8 * Block;

    internal int GlobalMatches { get; private set; }

    /// <summary>不管给什么图都认成这里，像真的会发生的那样</summary>
    internal Point2f? Misread { get; init; }

    /// <summary>拿整张地图认的时候要做的</summary>
    internal Action? OnGlobalMatch { get; init; }

    internal static Mat Draw(double x, MiniMapView view, int map = 0)
    {
        // 铺一层小格子当地形，走没走看得出来
        var miniMap = new Mat(Size, Size, MatType.CV_8UC3, Scalar.Black);
        const int tile = Block / 2;
        for (var i = 0; i < Size / tile * (Size / tile); i++)
        {
            var (row, column) = Math.DivRem(i, Size / tile);
            if ((row + column) % 2 == 0)
            {
                Cv2.Rectangle(miniMap, new Rect(column * tile, row * tile, tile, tile), Scalar.White, -1);
            }
        }

        for (var bit = 0; bit < 16; bit++)
        {
            Cv2.Rectangle(miniMap, GetPlace(bit), ((int)x >> bit & 1) == 1 ? Scalar.White : Scalar.Black, -1);
        }

        for (var bit = 0; bit < 8; bit++)
        {
            Cv2.Rectangle(miniMap, GetInfo(bit), (((int)view | map << 4) >> bit & 1) == 1 ? Scalar.White : Scalar.Black, -1);
        }

        return miniMap;
    }

    /// <summary>位置写在正中的 16 块</summary>
    private static Rect GetPlace(int bit) => new((2 + bit % 4) * Block, (2 + bit / 4) * Block, Block, Block);

    /// <summary>看得多清楚、在哪张地图，写在最上面一行</summary>
    private static Rect GetInfo(int bit) => new(bit * Block, 0, Block, Block);

    private (Point2f Position, MiniMapView View) ReadPixels(Mat miniMap)
    {
        var info = Enumerable.Range(0, 8).Sum(x => IsWhite(GetInfo(x)) << x);
        return Misread is { } wrong ? (wrong, MiniMapView.Clear)
            : info >> 4 == id ? (new Point2f(Enumerable.Range(0, 16).Sum(x => IsWhite(GetPlace(x)) << x), 500), (MiniMapView)(info & 15))
            : default;

        int IsWhite(Rect block) => miniMap.At<Vec3b>(block.Y + Block / 2, block.X + Block / 2).Item0 > 127 ? 1 : 0;
    }

    public Point2f GetMiniMapPosition(Mat miniMap)
    {
        GlobalMatches++;
        OnGlobalMatch?.Invoke();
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
