using BetterGenshinImpact.Core.Recognition.OpenCv.FeatureMatch;
using BetterGenshinImpact.Core.Recognition.OpenCv.TemplateMatch;
using BetterGenshinImpact.GameTask.Common.Map.Maps;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using BetterGenshinImpact.GameTask.Recording;
using OpenCvSharp;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Control;

/// <summary>录制定位会和地图追踪、别的录制同时认位置：各认各的，互不影响</summary>
public sealed class GameLocatorTests : IDisposable
{
    private const int BlockWidth = 512;

    private const int Split = 4;

    private const int MiniMapSize = 200;

    private readonly Mat _image = Draw(BlockWidth * 2);
    private readonly SharedMap _shared;

    public GameLocatorTests()
    {
        _shared = new SharedMap(_image);
    }

    public void Dispose()
    {
        _image.Dispose();
    }

    /// <summary>随机的圆和方块，到处都有特征</summary>
    private static Mat Draw(int size)
    {
        var random = new Random(1);
        var image = new Mat(size, size, MatType.CV_8UC1, Scalar.All(127));
        for (var i = 0; i < size * size / 900; i++)
        {
            var (at, shade) = (new Point(random.Next(size), random.Next(size)), Scalar.All(random.Next(256)));
            if (random.Next(2) == 0)
            {
                Cv2.Circle(image, at, random.Next(2, 14), shade, -1);
            }
            else
            {
                Cv2.Rectangle(image, new Rect(at.X, at.Y, random.Next(3, 24), random.Next(3, 24)), shade, -1);
            }
        }

        return image;
    }

    private Mat Cut(Point2f center) => _image[new Rect((int)center.X - MiniMapSize / 2, (int)center.Y - MiniMapSize / 2, MiniMapSize, MiniMapSize)];

    [Fact]
    public void Sift_LocatesLikeTheSharedMap()
    {
        var center = new Point2f(300, 700);
        using var miniMap = Cut(center);
        using var locator = new GameLocator("Teyvat", _shared, (_, _) => true);

        Assert.Null(locator.Locate(miniMap, 0, 0, true));
        var found = Assert.NotNull(locator.Locate(miniMap, 1, 1, true));

        var expected = _shared.ConvertImageCoordinatesToGenshinMapCoordinates(center)!.Value;
        Assert.InRange(found.DistanceTo(expected), 0, 2);
        Assert.Equal(_shared.ConvertImageCoordinatesToGenshinMapCoordinates(_shared.GetMiniMapPosition(miniMap, center.X, center.Y)), found);
        Assert.Null(locator.Confidence);
    }

    /// <summary>地图追踪合并好的特征块不能换掉：正用着时被换掉，特征点和描述就对不上，会认错</summary>
    [Fact]
    public void Sift_KeepsBlocksOfTheSharedMap()
    {
        var (elsewhere, center) = (new Point2f(200, 200), new Point2f(800, 800));
        var inUse = _shared.Layers[0].ChooseBlocks(elsewhere.X, elsewhere.Y).Item2;
        using var miniMap = Cut(center);
        using var locator = new GameLocator("Teyvat", _shared, (_, _) => true);
        locator.MoveTo(_shared.ConvertImageCoordinatesToGenshinMapCoordinates(center)!.Value);

        Assert.NotNull(locator.Locate(miniMap, 0, 0, false));

        Assert.Same(inUse, _shared.Layers[0].ChooseBlocks(elsewhere.X, elsewhere.Y).Item2);
    }

    /// <summary>用完放掉自己新建的那一份预处理器，和地图追踪共用的图片不能动。上游给预处理器改了名，这里会先失败</summary>
    [Fact]
    public void Disposed_ReleasesOnlyItsOwn()
    {
        using var ground = new Mat();
        Cv2.CvtColor(_image, ground, ColorConversionCodes.GRAY2BGR);
        using var colors = new FastSqDiffMatcher(ground, new Size(52, 52));
        var layer = new BaseMapLayerByTemplateMatch { FineGrayMap = _image, CoarseColorMatcher = colors, Left = 5000, Top = 5000 };
        using var miniMap = ground[new Rect(100, 100, 212, 212)];
        var locator = new GameLocator("Teyvat", new TeyvatMapTest { Layers = [layer] }, (_, _) => true);
        locator.LocateNear(miniMap, new Point2f(4800, 4800));

        locator.Dispose();

        Assert.ThrowsAny<Exception>(() => locator.LocateNear(miniMap, new Point2f(4800, 4800)));
        Assert.False(_image.IsDisposed);
        Assert.All(colors.Source, x => Assert.False(x.IsDisposed));
    }

    /// <summary>拿整张地图认很费处理器，几次录制同时在整理时也一张一张来</summary>
    [Fact]
    public void WholeMap_IsSearchedOneAtATime()
    {
        var (running, most) = (0, 0);
        using var miniMap = FakeMap.Draw(1000, MiniMapView.Clear);

        Parallel.For(0, 4, _ =>
        {
            using var locator = new GameLocator("Teyvat", new FakeMap { OnGlobalMatch = Search }, (_, _) => true);
            for (var i = 0; i < 5; i++)
            {
                Assert.NotNull(locator.LocateAnywhere(miniMap, i, miniMap));
            }
        });

        Assert.Equal(1, most);

        void Search()
        {
            most = Math.Max(most, Interlocked.Increment(ref running));
            Thread.Sleep(5);
            Interlocked.Decrement(ref running);
        }
    }

    private sealed class SharedMap : SceneBaseMap
    {
        internal SharedMap(Mat image)
            : base(MapTypes.Teyvat, image.Size(), new Point2f(BlockWidth, BlockWidth), BlockWidth, Split, Split)
        {
            var descriptors = new Mat();
            SiftMatcher.DetectAndCompute(image, null!, out var keyPoints, descriptors);
            Layers =
            [
                new BaseMapLayer(this)
                {
                    TrainKeyPoints = keyPoints,
                    TrainDescriptors = descriptors,
                    SplitBlocks = KeyPointFeatureBlockHelper.SplitFeatures(MapSize, SplitRow, SplitCol, keyPoints, descriptors)
                }
            ];
        }
    }
}
