using BetterGenshinImpact.Core.Recognition.OCR;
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
        using var reader = new FrameStateReader();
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

    /// <summary>小地图太小或不完整时读不出朝向，不能连带别的状态也读不出来</summary>
    [Theory]
    [InlineData(1280, 720)]
    [InlineData(1920, 100)]
    public void ReadYaw_ShouldGiveUpOnSmallFrame(int width, int height)
    {
        using var frame = new Mat(height, width, MatType.CV_8UC3, Scalar.Black);
        using var reader = new FrameStateReader();
        Assert.Null(reader.ReadYaw(frame));
    }

    /// <summary>控制口关掉后，还没收尾的请求可能再来读一次：当作看不清，不能去碰已经放掉的内存</summary>
    [Fact]
    public void ReadYaw_ShouldGiveUpAfterDispose()
    {
        using var frame = CreateFrameWithMiniMap(60, 1);
        var reader = new FrameStateReader();
        Assert.NotNull(reader.ReadYaw(frame));

        reader.Dispose();

        Assert.Null(reader.ReadYaw(frame));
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

    /// <summary>亮背景：编号块透出后面的画面。只有明确没有纯白的才算出战，介于两者之间的不猜</summary>
    [Theory]
    // 出战角色编号块的底色、其中纯白的行数（共 17 行）、画面比例、期望结果
    [InlineData(120, 0, 1, 2)]
    [InlineData(235, 0, 1, 2)] // 天空很亮，但不是纯白
    [InlineData(250, 0, 1, null)] // 整块透成纯白，和待命的分不清
    [InlineData(200, 2, 1, null)] // 透出一条云，约占一成
    [InlineData(235, 0, 2 / 3d, 2)] // 1280×720
    public void FindActiveSlotByColor_ShouldNotGuessOnBrightBackground(int active, int whiteRows, double scale, int? expected)
    {
        using var gray = new Mat((int)(1080 * scale), (int)(1920 * scale), MatType.CV_8UC1, new Scalar(230));
        var slots = Enumerable.Range(0, 4)
            .Select(x => new Rect((int)(1860 * scale), (int)((200 + 91 * x) * scale), (int)(16 * scale), (int)(17 * scale))).ToList();
        for (var i = 0; i < slots.Count; i++)
        {
            Cv2.Rectangle(gray, slots[i], i == 1 ? new Scalar(active) : Scalar.White, -1);
        }

        if (whiteRows > 0)
        {
            Cv2.Rectangle(gray, slots[1] with { Height = whiteRows }, Scalar.White, -1);
        }

        slots[1] = default;
        Assert.Equal(expected, FrameStateReader.FindActiveSlotByColor(gray, slots, scale));
    }

    [Theory]
    [InlineData(200, 70)] // 间距不对，认到的不是编号
    [InlineData(200, 110)]
    [InlineData(850, 91)] // 推算出来的位置超出画面
    public void FindActiveSlotByColor_ShouldRejectWrongLayout(int top, int distance)
    {
        using var gray = new Mat(1080, 1920, MatType.CV_8UC1, new Scalar(120));
        List<Rect> slots = [new Rect(1860, top, 16, 17), new Rect(1860, top + distance, 16, 17), default, default];
        Cv2.Rectangle(gray, slots[0], Scalar.White, -1);
        Assert.Null(FrameStateReader.FindActiveSlotByColor(gray, slots, 1));
    }

    /// <summary>窗口较小时，编号的间距按比例缩小</summary>
    [Theory]
    [InlineData(2 / 3d, 2)]
    [InlineData(1, null)]
    public void FindActiveSlot_ShouldFollowScale(double scale, int? expected)
    {
        var slots = new[] { 1, 0, 3, 4 }.Select(x => x == 0 ? default : new Rect(1240, 133 + 61 * (x - 1) - 5, 10, 10)).ToList();
        Assert.Equal(expected, FrameStateReader.FindActiveSlot(new Rect(1133, 133 + 61 - 4, 8, 8), slots, scale));
    }

    /// <summary>半透明的剧情后面透着画面，不能当成纯色的加载画面</summary>
    [Fact]
    public void IsSolidBackground_ShouldRejectTranslucentStory()
    {
        using var frame = new Mat(1080, 1920, MatType.CV_8UC3, new Scalar(30, 30, 30));
        // 压暗以后，背景里的明暗差别还在
        Cv2.Rectangle(frame, new Rect(0, 0, 1920, 400), new Scalar(55, 50, 45), -1);
        Cv2.PutText(frame, "STORY STORY STORY", new Point(700, 540), HersheyFonts.HersheySimplex, 1.2, Scalar.White, 2);
        Assert.False(FrameStateReader.IsSolidBackground(frame, out _));
    }

    /// <summary>提交道具的界面只有“取消”“交付”两个白色按钮，要并排才算</summary>
    [Theory]
    [InlineData(620, 760, 1010, 760, 1920, 1080, true)]
    [InlineData(620, 760, 1010, 768, 1920, 1080, true)] // 模板匹配差几像素
    [InlineData(413, 507, 673, 507, 1280, 720, true)]
    [InlineData(1010, 760, 1010, 760, 1920, 1080, false)] // 两个模板命中同一个按钮
    [InlineData(1010, 760, 620, 760, 1920, 1080, false)] // 左右反了
    [InlineData(620, 300, 1010, 760, 1920, 1080, false)] // 不在同一行
    public void IsButtonPair_ShouldRequireSideBySide(int cancelX, int cancelY, int confirmX, int confirmY, int width, int height, bool expected)
    {
        Rect cancel = new(cancelX, cancelY, 40, 40), confirm = new(confirmX, confirmY, 40, 40);
        Assert.Equal(expected, FrameStateReader.IsButtonPair(cancel, confirm, new Size(width, height)));
    }

    /// <summary>交互键在，官方却没认出字时，自己裁键右边同一块再认一次；官方认出来的照用，不多认</summary>
    [Theory]
    [InlineData("调查", 1920, "调查", 0)]
    [InlineData("", 1920, "启动", 1)]
    [InlineData(" ", 1280, "启动", 1)]
    public void ReadPromptText_ShouldReadAgainOnlyWhenEmpty(string official, int width, string expected, int reads)
    {
        var scale = width / 1920d;
        using var frame = new Mat(width * 9 / 16, width, MatType.CV_8UC3, Scalar.Black);
        var key = new Rect((int)(1100 * scale), (int)(540 * scale), (int)(33 * scale), (int)(32 * scale));
        // 键右边 115 起的那一块是白的，裁偏了就不会全白
        Cv2.Rectangle(frame, new Rect(key.X + (int)(115 * scale), key.Y, (int)(285 * scale), key.Height), Scalar.White, -1);
        var count = 0;

        var text = FrameStateReader.ReadPromptText(official, frame, key, part =>
        {
            count++;
            Assert.Equal(new Size((int)(285 * scale), key.Height), part.Size());
            Assert.Equal(255, Cv2.Mean(part).Val0);
            return new OcrResult([Word("动", 80), Word("启", 40)]);
        });

        Assert.Equal((expected, reads), (text, count));

        static OcrResultRegion Word(string text, int x) => new(new RotatedRect(new Point2f(x, 16), new Size2f(30, 20), 0), text, 0.9f);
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
