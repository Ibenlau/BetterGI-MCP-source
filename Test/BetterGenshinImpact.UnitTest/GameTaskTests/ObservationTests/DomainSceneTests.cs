using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.Common.BgiVision;
using BetterGenshinImpact.GameTask.Model.Area;
using BetterGenshinImpact.GameTask.Observation;
using OpenCvSharp;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.ObservationTests;

/// <summary>
/// 认秘境靠左上角的退出图标。画面是合成的：真实截图里图标左上角在 (29,17)，圆形底是四成不透明的深色。
/// 底部画上血条，就不用识字，也就不碰主程序
/// </summary>
public class DomainSceneTests
{
    /// <summary>背景亮的秘境官方认不出，状态变成 unknown 后朝向、提示、出战角色都不读，传送也会走错路</summary>
    [Theory]
    [InlineData(70, 1, true)] // 暗的官方认得出，照旧
    [InlineData(195, 1, false)]
    [InlineData(235, 1, false)]
    [InlineData(235, 2 / 3d, false)] // 1280×720
    public void ReadScene_ShouldTellDomainOnAnyBackground(int brightness, double scale, bool isSeenByOfficial)
    {
        using var region = CreateRegion(brightness, scale, true);

        Assert.Equal(isSeenByOfficial, Bv.IsInDomain(region));
        Assert.Equal(FrameScenes.Domain, FrameStateReader.ReadScene(region, out _));
    }

    /// <summary>没有图标的画面，和图标那里是一片纯白的，都不能算秘境</summary>
    [Theory]
    [InlineData(70)]
    [InlineData(235)]
    [InlineData(255)]
    public void ReadScene_ShouldNotTakeOtherPicturesForDomain(int brightness)
    {
        using var region = CreateRegion(brightness, 1, false);

        Assert.Equal(FrameScenes.Unknown, FrameStateReader.ReadScene(region, out _));
    }

    private static ImageRegion CreateRegion(int brightness, double scale, bool hasIcon)
    {
        var frame = new Mat(1080, 1920, MatType.CV_8UC3);
        // 一格一格明暗不同的背景，免得被当成加载时的纯色画面
        using (var noise = new Mat(27, 48, MatType.CV_8UC3))
        {
            var random = new Random(1);
            for (var i = 0; i < 27 * 48; i++)
            {
                byte Next() => (byte)Math.Clamp(brightness + random.Next(-25, 26), 0, 255);
                noise.Set(i / 48, i % 48, new Vec3b(Next(), Next(), Next()));
            }

            Cv2.Resize(noise, frame, frame.Size(), 0, 0, InterpolationFlags.Cubic);
        }

        if (hasIcon)
        {
            using var icon = Cv2.ImRead(Global.Absolute(@"GameTask\Common\Element\Assets\1920x1080\in_domain.png"));
            using var target = new Mat(frame, new Rect(29, 17, icon.Width, icon.Height));
            for (var y = 0; y < icon.Height; y++)
            {
                for (var x = 0; x < icon.Width; x++)
                {
                    var ink = icon.At<Vec3b>(y, x);
                    var back = target.At<Vec3b>(y, x);
                    var isInCircle = Math.Sqrt((x - 27) * (x - 27) + (y - 27) * (y - 27)) < 26;
                    // 模板里图标以外的地方是抠图用的纯绿
                    target.Set(y, x, ink != new Vec3b(0, 255, 0) ? ink : isInCircle ? new Vec3b(Darken(back.Item0), Darken(back.Item1), Darken(back.Item2)) : back);
                }
            }
        }

        Cv2.Rectangle(frame, new Rect(806, 1006, 300, 9), new Scalar(33, 215, 150), -1);
        if (scale < 1)
        {
            var small = new Mat();
            Cv2.Resize(frame, small, default, scale, scale, InterpolationFlags.Area);
            frame.Dispose();
            frame = small;
        }

        return new ImageRegion(frame, 0, 0);

        static byte Darken(byte value) => (byte)(value * 0.6 + 25 * 0.4);
    }
}
