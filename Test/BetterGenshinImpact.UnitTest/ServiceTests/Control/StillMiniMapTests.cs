using BetterGenshinImpact.GameTask.Recording;
using OpenCvSharp;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Control;

/// <summary>站着没动时小地图只留一张：看不准就当作动了，宁可多存</summary>
public sealed class StillMiniMapTests : IDisposable
{
    private const int Size = 212;

    private readonly StillMiniMap _still = new();

    public void Dispose() => _still.Dispose();

    /// <summary>一块地形</summary>
    /// <param name="contrast">明暗差多少，海面几乎没有</param>
    private static Mat DrawGround(double contrast)
    {
        using var noise = new Mat(300, 300, MatType.CV_8UC1);
        new RNG(1).Fill(noise, DistributionType.Uniform, 0, 256);
        using var smooth = new Mat();
        Cv2.GaussianBlur(noise, smooth, new Size(0, 0), 2);
        using var gray = new Mat();
        Cv2.Normalize(smooth, gray, 128 - contrast / 2, 128 + contrast / 2, NormTypes.MinMax);
        var ground = new Mat();
        Cv2.CvtColor(gray, ground, ColorConversionCodes.GRAY2BGR);
        return ground;
    }

    /// <summary>走到这里时的小地图，后面的草和水让每个像素都会差一点</summary>
    private static Mat Look(Mat ground, int at, int seed = 0, int size = Size)
    {
        using var part = new Mat(ground, new Rect(at, at, size, size));
        using var noise = new Mat(size, size, MatType.CV_8UC3);
        new RNG((ulong)seed + 1).Fill(noise, DistributionType.Uniform, 0, 4);
        var miniMap = new Mat();
        Cv2.Add(part, noise, miniMap);
        return miniMap;
    }

    [Fact]
    public void Standing_IsTheSameUntilMoved()
    {
        using var ground = DrawGround(200);
        for (var i = 0; i < 10; i++)
        {
            using var same = Look(ground, 10, i);
            Assert.Equal(i == 0 ? null : 0.0, _still.FindSame(i, same));
        }

        // 走一个像素就要另存，以后和新的比
        using var moved = Look(ground, 11);
        Assert.Null(_still.FindSame(10, moved));
        Assert.Equal(10, _still.FindSame(11, moved));
        using var back = Look(ground, 10);
        Assert.Null(_still.FindSame(12, back));
    }

    /// <summary>海面、纯色的地方看不出走没走，每一张都要存</summary>
    [Fact]
    public void PlaceWithoutTexture_IsNeverTheSame()
    {
        using var sea = DrawGround(6);
        for (var i = 0; i < 5; i++)
        {
            using var miniMap = Look(sea, 10);
            Assert.Null(_still.FindSame(i, miniMap));
        }
    }

    /// <summary>只有小地图圆圈外面变了不算动，圆圈里面露出一个图标就算变了</summary>
    [Fact]
    public void OnlyTheCircleCounts()
    {
        using var ground = DrawGround(200);
        using var first = Look(ground, 10);
        Assert.Null(_still.FindSame(0, first));
        using var outside = first.Clone();
        Cv2.Rectangle(outside, new Rect(0, 0, 20, 20), Scalar.Red, -1);
        Assert.Equal(0, _still.FindSame(1, outside));
        using var inside = first.Clone();
        Cv2.Circle(inside, new Point(Size / 2 + 40, Size / 2), 5, Scalar.White, -1);
        Assert.Null(_still.FindSame(2, inside));
    }

    /// <summary>窗口大小变了，不和以前的比</summary>
    [Fact]
    public void OtherSize_IsNotCompared()
    {
        using var ground = DrawGround(200);
        using var first = Look(ground, 10);
        using var smaller = Look(ground, 10, size: 141);
        Assert.Null(_still.FindSame(0, first));
        Assert.Null(_still.FindSame(1, smaller));
        Assert.Equal(1, _still.FindSame(2, smaller));
    }
}
