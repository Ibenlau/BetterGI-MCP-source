using BetterGenshinImpact.GameTask.Observation;
using OpenCvSharp;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.ObservationTests;

/// <summary>
/// 给模型看的图：裁剪、网格坐标、拼图、压缩。只处理合成图像，不依赖主程序
/// </summary>
public class FrameRendererTests
{
    [Theory]
    [InlineData(1920, 1536, 1536, 864)]
    [InlineData(1920, 1920, 1920, 1080)]
    [InlineData(1280, 1920, 1280, 720)] // 整张画面不放大
    public void Render_FullFrame_ShouldKeepAspectRatio(int frameWidth, int maxWidth, int width, int height)
    {
        using var frame = new Mat(frameWidth * 9 / 16, frameWidth, MatType.CV_8UC3, Scalar.Gray);
        using var image = FrameRenderer.Render(frame, FrameArea.Full, maxWidth, grid: true);
        Assert.Equal(new Size(width, height), image.Size());
    }

    [Fact]
    public void Render_Region_ShouldShowThatPartEnlarged()
    {
        using var frame = new Mat(1080, 1920, MatType.CV_8UC3, Scalar.Black);
        // 归一化 [500,500,600,600] 对应像素 x 960–1152，y 540–648
        Cv2.Rectangle(frame, new Rect(960, 540, 192, 108), new Scalar(0, 0, 255), -1);
        using var image = FrameRenderer.Render(frame, new FrameArea(500, 500, 600, 600), 1536, grid: false);

        Assert.Equal(new Size(512, 288), image.Size());
        foreach (var (y, x) in new[] { (4, 4), (4, 507), (283, 4), (283, 507), (144, 256) })
        {
            Assert.Equal(new Vec3b(0, 0, 255), image.At<Vec3b>(y, x));
        }
    }

    /// <summary>放大只到够看清为止：普通的一块 2 倍，很小的一块放到 512 像素，最多 4 倍</summary>
    [Theory]
    [InlineData(400, 1536)]
    [InlineData(200, 768)]
    [InlineData(100, 512)]
    [InlineData(20, 152)]
    public void Render_Region_ShouldNotEnlargeTooMuch(int span, int width)
    {
        using var frame = new Mat(1080, 1920, MatType.CV_8UC3, Scalar.Gray);
        using var image = FrameRenderer.Render(frame, new FrameArea(0, 0, span, span), 1536, grid: true);
        Assert.InRange(image.Width, width - 4, width + 4);
    }

    [Fact]
    public void Render_TallRegion_ShouldLimitHeight()
    {
        using var frame = new Mat(1080, 1920, MatType.CV_8UC3, Scalar.Black);
        using var image = FrameRenderer.Render(frame, new FrameArea(0, 0, 100, 1000), 1536, grid: true);
        Assert.True(image.Height <= 864);
        Assert.True(image.Width <= 1536);
    }

    [Theory]
    // 区域、横向网格线对应的坐标
    [InlineData(0, 0, 1000, 1000, new[] { 100, 500, 900 })]
    [InlineData(250, 400, 650, 800, new[] { 300, 450, 600 })]
    [InlineData(730, 100, 800, 170, new[] { 740, 760, 780 })]
    public void Grid_LinesShouldMatchFullFrameCoordinates(int left, int top, int right, int bottom, int[] lines)
    {
        using var frame = new Mat(1080, 1920, MatType.CV_8UC3, Scalar.Gray);
        var area = new FrameArea(left, top, right, bottom);
        using var plain = FrameRenderer.Render(frame, area, 1536, grid: false);
        using var image = FrameRenderer.Render(frame, area, 1536, grid: true);

        // 取一行避开横线和数字的像素，比较竖线
        var row = image.Height * 47 / 100;
        while (IsHorizontalLine(image, plain, row))
        {
            row++;
        }

        foreach (var value in lines)
        {
            var x = (int)Math.Round((value - left) * image.Width / (double)(right - left));
            Assert.True(image.At<Vec3b>(row, x).Item0 > plain.At<Vec3b>(row, x).Item0, $"坐标 {value} 处没有网格线");
            Assert.Equal(plain.At<Vec3b>(row, x - 5), image.At<Vec3b>(row, x - 5));
        }
    }

    [Theory]
    [InlineData(1000, 1536, 864, 100)]
    [InlineData(1000, 1920, 1080, 100)]
    [InlineData(1000, 512, 288, 200)] // 拼图里的小图
    [InlineData(1000, 320, 180, 500)]
    [InlineData(400, 1536, 864, 50)]
    [InlineData(20, 154, 87, 20)]
    public void GetGridStep_ShouldDependOnPixelSpacing(int span, int width, int height, int step)
    {
        Assert.Equal(step, FrameRenderer.GetGridStep(new FrameArea(0, 0, span, span), new Size(width, height)));
    }

    [Fact]
    public void Grid_ShouldStayTranslucent()
    {
        using var frame = new Mat(1080, 1920, MatType.CV_8UC3, new Scalar(40, 40, 40));
        using var image = FrameRenderer.Render(frame, FrameArea.Full, 1920, grid: true);
        Assert.InRange(image.At<Vec3b>(500, 960).Item0, 41, 160);
    }

    [Fact]
    public void RenderSheet_ShouldPlaceTilesInReadingOrder()
    {
        var colors = new[] { 50, 100, 150, 200, 250 };
        var tiles = colors.Select(x => new Mat(90, 160, MatType.CV_8UC3, new Scalar(x, x, x))).ToList();
        using var sheet = FrameRenderer.RenderSheet(tiles, ["#1", "#2", "#3", "#4", "#5"]);

        Assert.Equal(new Size(480, 228), sheet.Size());
        for (var i = 0; i < colors.Length; i++)
        {
            Assert.Equal(colors[i], sheet.At<Vec3b>(i / 3 * 114 + 24 + 45, i % 3 * 160 + 80).Item0);
        }

        tiles.ForEach(x => x.Dispose());
    }

    [Fact]
    public void EncodeJpeg_ShouldRespectSizeLimit()
    {
        using var noise = new Mat(1080, 1920, MatType.CV_8UC3);
        Cv2.Randu(noise, Scalar.Black, Scalar.White);
        var bytes = FrameRenderer.EncodeJpeg(noise, 700_000, out var size);

        Assert.True(bytes.Length <= 700_000);
        using var decoded = Cv2.ImDecode(bytes, ImreadModes.Color);
        Assert.Equal(size, decoded.Size());
        Assert.Equal(new Size(1920, 1080), noise.Size());

        using var flat = new Mat(1080, 1920, MatType.CV_8UC3, Scalar.Gray);
        FrameRenderer.EncodeJpeg(flat, 700_000, out size);
        Assert.Equal(new Size(1920, 1080), size);

        // 小图只降质量，不改尺寸
        using var part = new Mat(noise, new Rect(0, 0, 640, 360));
        var small = FrameRenderer.EncodeJpeg(part, 700_000, out size, small: true);
        Assert.Equal(new Size(640, 360), size);
        Assert.True(small.Length < FrameRenderer.EncodeJpeg(part, 700_000, out _).Length);
    }

    /// <summary>画到一半出错时要照实抛出，传进来的图还能接着用</summary>
    [Fact]
    public void Failures_ShouldBeReported_AndLeaveInputsUsable()
    {
        using var noise = new Mat(256, 256, MatType.CV_8UC3);
        Cv2.Randu(noise, Scalar.Black, Scalar.White);
        Assert.Throws<InvalidDataException>(() => FrameRenderer.EncodeJpeg(noise, 100, out _));
        Assert.Equal(new Size(256, 256), noise.Size());

        // 第二张没有标题
        Assert.Throws<ArgumentOutOfRangeException>(() => FrameRenderer.RenderSheet([noise, noise], new List<string> { "#1" }));
        Assert.Equal(new Size(256, 256), noise.Size());

        // 不是图像的数据缩放不了
        using var numbers = new Mat(1080, 1920, MatType.CV_32SC1, Scalar.Black);
        Assert.ThrowsAny<Exception>(() => FrameRenderer.Render(numbers, FrameArea.Full, 1536, grid: false));
        Assert.Equal(new Size(1920, 1080), numbers.Size());
    }

    [Theory]
    [InlineData(0, 0, 1000, 1000, true)]
    [InlineData(0, 0, 20, 20, true)]
    [InlineData(0, 0, 19, 500, false)]
    [InlineData(500, 0, 400, 500, false)]
    [InlineData(-1, 0, 400, 500, false)]
    [InlineData(0, 0, 400, 1001, false)]
    public void FrameArea_ShouldValidateBounds(int left, int top, int right, int bottom, bool valid)
    {
        Assert.Equal(valid, new FrameArea(left, top, right, bottom).IsValid);
    }

    /// <summary>缩得很小的画面、贴着边的区域，也不能切到画面外面</summary>
    [Theory]
    [InlineData(1920, 1080)]
    [InlineData(33, 19)]
    [InlineData(1, 1)]
    public void FrameArea_ShouldStayInsideImage(int width, int height)
    {
        foreach (var area in new[] { FrameArea.Full, new FrameArea(980, 980, 1000, 1000), new FrameArea(0, 0, 20, 20), new FrameArea(1000, 1000, 1000, 1000), new FrameArea(-50, 990, 1200, 1300) })
        {
            var rect = area.ToPixels(width, height);
            Assert.Equal(rect, rect & new Rect(0, 0, width, height));
            Assert.True(rect is { Width: > 0, Height: > 0 });
        }
    }

    private static bool IsHorizontalLine(Mat image, Mat plain, int row)
    {
        var x = image.Width / 2 + 7;
        return image.At<Vec3b>(row, x) != plain.At<Vec3b>(row, x);
    }
}
