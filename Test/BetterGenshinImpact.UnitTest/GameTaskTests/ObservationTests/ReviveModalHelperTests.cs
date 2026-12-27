using BetterGenshinImpact.GameTask.Observation;
using OpenCvSharp;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.ObservationTests;

/// <summary>死亡界面靠底部的“复苏”按钮认，说明文字里也有“复苏”，不能当成按钮</summary>
public class ReviveModalHelperTests
{
    [Theory]
    [InlineData("复苏", true)]
    [InlineData("复 苏", true)]
    [InlineData("Ⓐ复苏", true)]
    [InlineData("复苏完成", false)]
    [InlineData("将在最近拜访过的传送锚点或神像处复苏", false)]
    [InlineData("", false)]
    public void IsReviveButtonText_ShouldOnlyAcceptButtonItself(string text, bool expected)
    {
        Assert.Equal(expected, ReviveModalHelper.IsReviveButtonText(text, "复苏"));
    }

    /// <summary>血条里还有血就不用识字。看不准时一律照旧识字，不能漏认死亡界面</summary>
    [Theory]
    [InlineData(150, 215, 33, 300, 9, 1, true)] // 满血
    [InlineData(255, 90, 90, 40, 9, 1, true)] // 快没血时变红
    [InlineData(150, 215, 33, 300, 9, 2 / 3d, true)] // 1280×720
    [InlineData(150, 215, 33, 0, 9, 1, false)] // 全队倒下，血条是空的
    [InlineData(255, 90, 90, 10, 9, 1, false)] // 只剩一丝血
    [InlineData(150, 215, 33, 300, 60, 1, false)] // 一大片绿，不是血条
    [InlineData(236, 229, 216, 300, 9, 1, false)] // 按钮的颜色
    public void HasHealth_ShouldOnlyTrustHealthBar(int red, int green, int blue, int width, int height, double scale, bool expected)
    {
        using var frame = new Mat((int)(1080 * scale), (int)(1920 * scale), MatType.CV_8UC3, new Scalar(40, 42, 45));
        if (width > 0)
        {
            var bar = new Rect((int)(806 * scale), (int)((1010 - height / 2) * scale), (int)(width * scale), (int)(height * scale));
            Cv2.Rectangle(frame, bar, new Scalar(blue, green, red), -1);
        }

        Assert.Equal(expected, ReviveModalHelper.HasHealth(frame));
        Assert.Equal(expected && red == 255, ReviveModalHelper.IsLowHealth(frame)); // 只有变红的才算快没血
    }

    /// <summary>文本表里没有这个词时，不能什么都算</summary>
    [Fact]
    public void IsReviveButtonText_ShouldRejectWhenLabelIsMissing()
    {
        Assert.False(ReviveModalHelper.IsReviveButtonText("复苏", ""));
    }
}
