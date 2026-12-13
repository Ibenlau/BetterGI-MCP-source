using BetterGenshinImpact.GameTask.Observation;
using OpenCvSharp;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.ObservationTests;

/// <summary>
/// 状态读取中不依赖主程序的部分。模板匹配和 OCR 会初始化主程序，只能实机验证
/// </summary>
public class FrameStateReaderTests
{
    [Theory]
    [InlineData(0, 90)] // 正东
    [InlineData(90, 180)] // 正南
    [InlineData(180, 270)] // 正西
    [InlineData(270, 0)] // 正北
    [InlineData(269.99, 0)] // 舍入后不能出现 360
    [InlineData(-45, 45)]
    public void ToCompass_ShouldUseNorthAsZeroClockwise(double angle, double expected)
    {
        Assert.Equal(expected, FrameStateReader.ToCompass(angle));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(60)]
    [InlineData(135)]
    [InlineData(250)]
    public void ReadYaw_ShouldFollowViewSectorOnMiniMap(int compass)
    {
        // 个别随机纹理会让算法误判，取多种纹理的中位数；这里要验证的是方向约定
        var reader = new FrameStateReader();
        var differences = new List<double>();
        for (var seed = 1; seed <= 9; seed++)
        {
            using var frame = CreateFrameWithMiniMap(compass, seed);
            var yaw = reader.ReadYaw(frame);
            Assert.NotNull(yaw);
            differences.Add((yaw.Value - compass + 540) % 360 - 180);
        }

        differences.Sort();
        Assert.InRange(differences[4], -3, 3);
    }

    [Theory]
    // 出战标识中心的 Y、找到的编号（第 n 号中心在 200 + 91 * (n - 1)）、期望结果
    [InlineData(291, new[] { 1, 3, 4 }, 2)]
    [InlineData(488, new[] { 1, 2, 3 }, 4)]
    [InlineData(200, new[] { 1, 2, 3, 4 }, 1)]
    [InlineData(291, new[] { 1 }, 2)] // 两人队
    [InlineData(300, new[] { 1, 3, 4 }, 2)] // 允许少量偏移
    [InlineData(248, new[] { 1, 3, 4 }, null)] // 落在两行中间
    [InlineData(104, new[] { 1, 3, 4 }, null)] // 在队伍之外
    [InlineData(291, new int[0], null)]
    public void FindActiveSlot_ShouldInferFromOtherSlots(int arrowCenter, int[] found, int? expected)
    {
        var slots = Enumerable.Range(1, 4)
            .Select(x => found.Contains(x) ? new Rect(1860, 200 + 91 * (x - 1) - 8, 16, 16) : default)
            .ToList();
        Assert.Equal(expected, FrameStateReader.FindActiveSlot(new Rect(1700, arrowCenter - 6, 12, 12), slots, 1));
    }

    [Fact]
    public void FindActiveSlot_ShouldRejectContradictingSlots()
    {
        List<Rect> slots = [new Rect(1860, 192, 16, 16), default, new Rect(1860, 192 + 91, 16, 16), default];
        Assert.Null(FrameStateReader.FindActiveSlot(new Rect(1700, 290, 12, 12), slots, 1));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(28)]
    [InlineData(255)] // 白天的加载画面是白底
    public void IsSolidBackground_ShouldTellLoadingFromTransition(int background)
    {
        using var frame = new Mat(1080, 1920, MatType.CV_8UC3, new Scalar(background, background, background));
        Assert.True(FrameStateReader.IsSolidBackground(frame, out var hasEmblem));
        Assert.False(hasEmblem);

        // 角落的 UID 不算内容
        var ink = new Scalar(140, 180, 200);
        Cv2.PutText(frame, "UID: 100000000", new Point(1680, 1070), HersheyFonts.HersheySimplex, 0.8, ink, 2);
        Assert.True(FrameStateReader.IsSolidBackground(frame, out hasEmblem));
        Assert.False(hasEmblem);

        // 正中的徽记和下方的提示文字
        Cv2.Circle(frame, new Point(960, 475), 70, ink, 24);
        Cv2.PutText(frame, "TIPS TIPS TIPS TIPS", new Point(700, 900), HersheyFonts.HersheySimplex, 1, ink, 2);
        Assert.True(FrameStateReader.IsSolidBackground(frame, out hasEmblem));
        Assert.True(hasEmblem);
    }

    [Fact]
    public void IsSolidBackground_ShouldRejectNormalPicture()
    {
        using var frame = new Mat(1080, 1920, MatType.CV_8UC3, Scalar.Black);
        Cv2.Rectangle(frame, new Rect(0, 700, 1920, 380), new Scalar(60, 60, 60), -1);
        Assert.False(FrameStateReader.IsSolidBackground(frame, out _));
    }

    [Theory]
    // 白色编号块、模板找到的编号、期望结果
    [InlineData(new[] { 1, 3, 4 }, new[] { 1, 3, 4 }, 2)]
    [InlineData(new[] { 1, 2, 3 }, new[] { 2, 3 }, 4)]
    [InlineData(new[] { 2, 3, 4 }, new[] { 2, 4 }, 1)]
    [InlineData(new[] { 1, 3 }, new[] { 1, 3 }, null)] // 三人队的空位
    [InlineData(new[] { 1, 2, 3, 4 }, new[] { 1, 2, 3, 4 }, null)] // 背景太白
    [InlineData(new int[0], new[] { 1, 2, 3 }, null)] // 界面正在淡入淡出
    [InlineData(new[] { 1, 3, 4 }, new[] { 3 }, null)] // 只找到一个，推算不出间距
    public void FindActiveSlotByColor_ShouldRequireExactlyOneNonWhiteSlot(int[] white, int[] found, int? expected)
    {
        using var gray = new Mat(1080, 1920, MatType.CV_8UC1, new Scalar(120));
        var rects = Enumerable.Range(0, 4).Select(x => new Rect(1860, 200 + 91 * x, 16, 17)).ToList();
        foreach (var number in white)
        {
            Cv2.Rectangle(gray, rects[number - 1], Scalar.White, -1);
        }

        var slots = rects.Select((x, i) => found.Contains(i + 1) ? x : default).ToList();
        Assert.Equal(expected, FrameStateReader.FindActiveSlotByColor(gray, slots, 1));
    }

    /// <summary>
    /// 合成小地图：随机纹理上叠一个 90 度的半透明视野扇形，正北朝上
    /// </summary>
    private static Mat CreateFrameWithMiniMap(int compass, int seed)
    {
        var random = new Random(seed);
        var frame = new Mat(1080, 1920, MatType.CV_8UC3, new Scalar(90, 120, 80));
        using var miniMap = new Mat(frame, new Rect(62, 19, 212, 212));
        using (var noise = new Mat(8, 8, MatType.CV_8UC3))
        {
            for (var i = 0; i < 64; i++)
            {
                noise.Set(i / 8, i % 8, new Vec3b((byte)random.Next(40, 150), (byte)random.Next(40, 150), (byte)random.Next(40, 150)));
            }

            Cv2.Resize(noise, miniMap, miniMap.Size(), 0, 0, InterpolationFlags.Cubic);
        }

        for (var y = 0; y < miniMap.Height; y++)
        {
            for (var x = 0; x < miniMap.Width; x++)
            {
                double dx = x - 106, dy = y - 106;
                var radius = Math.Sqrt(dx * dx + dy * dy);
                var bearing = Math.Atan2(dx, -dy) * 180 / Math.PI;
                var offset = Math.Abs((bearing - compass + 540) % 360 - 180);
                // 透明度取自 CameraOrientationCalculator：整张小地图略微压暗，视野扇形再叠一层白色，越靠外越淡
                var isInSector = offset <= 45 && radius <= 100;
                var opacity = isInSector ? Math.Min(1, (137 + 1.43 * radius) / 255) : 1;
                var color = miniMap.At<Vec3b>(y, x);
                miniMap.Set(y, x, new Vec3b(Blend(color.Item0), Blend(color.Item1), Blend(color.Item2)));

                byte Blend(byte value) => (byte)Math.Round(value * 0.92 * opacity + 255 * (1 - opacity));
            }
        }

        return frame;
    }
}
