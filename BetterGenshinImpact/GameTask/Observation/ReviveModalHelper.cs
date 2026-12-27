using System;
using System.Linq;
using BetterGenshinImpact.Core.Recognition;
using BetterGenshinImpact.GameTask.I18n;
using BetterGenshinImpact.GameTask.Model.Area;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.Observation;

/// <summary>
/// 认死亡界面（底部有“复苏”按钮）。取自上游 b6b8a6ebcf（#3960），上游 0.68.1 撤回了它，看画面仍然要用，所以自己留一份
/// </summary>
internal static class ReviveModalHelper
{
    /// <summary>血条左端的几个点（1920×1080 下的横坐标），从大约剩 6% 的血开始就都有颜色</summary>
    private static readonly int[] HealthColumns = [812, 816, 820, 824];

    /// <summary>血条的颜色，按蓝、绿、红排。平时是绿的，快没血时是红的，红的与官方 CurrentAvatarIsLowHp 看的一样</summary>
    private static readonly Vec3b LowHealthColor = new(90, 90, 255);

    private static readonly Vec3b[] HealthColors = [new(33, 215, 150), LowHealthColor];

    /// <summary>每个颜色通道允许差多少</summary>
    private const int HealthTolerance = 30;

    /// <summary>是否停在死亡界面。官方的 IsInRevivePrompt 只看上半屏，判不出这种界面</summary>
    internal static bool IsInReviveModal(ImageRegion region)
    {
        // 操控角色时每秒要判断好几次，识字一次几十毫秒；血条里还有血就不用识字了
        if (HasHealth(region.SrcMat))
        {
            return false;
        }

        var list = region.FindMulti(new RecognitionObject
        {
            RecognitionType = RecognitionTypes.Ocr,
            // PP-OCR 实测五种死亡界面：按钮 cy 0.911~0.944，标题 0.812、说明文字 0.848，下界取 0.88 即可排除干扰
            RegionOfInterest = new Rect((int)(region.Width * 0.25), (int)(region.Height * 0.88), (int)(region.Width * 0.50), (int)(region.Height * 0.10))
        });
        var revival = GameTextService.Instance.Get(GameTextKeys.Common.Revive);
        return list.Any(r => IsReviveButtonText(r.Text, revival));
    }

    /// <summary>
    /// 底部的血条里还有没有血。全队倒下时血条是空的，所以有血就一定不是死亡界面。
    /// 反过来不成立：打开界面、附身、上船时也看不到这条血条
    /// </summary>
    internal static bool HasHealth(Mat frame) => HealthColors.Any(color => HasHealthBar(frame, color));

    /// <summary>出战角色的血条是不是已经变红。看不到血条时为 false</summary>
    internal static bool IsLowHealth(Mat frame) => HasHealthBar(frame, LowHealthColor);

    private static bool HasHealthBar(Mat frame, Vec3b color)
    {
        var scale = frame.Width / 1920d;
        return HealthColumns.All(x => IsLike(x, 1010))
               // 血条只有十来个像素高，上下也是这个颜色的是别的东西
               && !IsLike(HealthColumns[0], 992) && !IsLike(HealthColumns[0], 1028);

        bool IsLike(int x, int y)
        {
            var pixel = frame.At<Vec3b>((int)(y * scale), (int)(x * scale));
            return Math.Abs(pixel.Item0 - color.Item0) <= HealthTolerance
                   && Math.Abs(pixel.Item1 - color.Item1) <= HealthTolerance
                   && Math.Abs(pixel.Item2 - color.Item2) <= HealthTolerance;
        }
    }

    /// <summary>这段文本是不是“复苏”按钮本身（允许带手柄图标等 1 个多余字符，用长度排除说明文字）</summary>
    internal static bool IsReviveButtonText(string text, string revival)
    {
        // 去掉空白再比较：按钮文案常被 OCR 切成“复 苏”
        static string Normalize(string s) => string.Concat(s.Where(c => !char.IsWhiteSpace(c)));

        var normalized = Normalize(text);
        var label = Normalize(revival);
        // 只放行 1 个多余字符：实测“复苏完成”（4 字）不该算按钮，而按钮带图标最多多 1 个
        return label.Length > 0
               && (normalized == label || (normalized.Contains(label) && normalized.Length <= label.Length + 1));
    }
}
