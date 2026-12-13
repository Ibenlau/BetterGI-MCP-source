using System;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.Observation;

/// <summary>
/// 画面上的一块区域。坐标以整张游戏画面为准归一化到 0–1000，左上角为原点
/// </summary>
/// <param name="Left">左边界</param>
/// <param name="Top">上边界</param>
/// <param name="Right">右边界</param>
/// <param name="Bottom">下边界</param>
internal readonly record struct FrameArea(int Left, int Top, int Right, int Bottom)
{
    /// <summary>归一化坐标的最大值</summary>
    internal const int Max = 1000;

    /// <summary>最小边长，再小就没有可看的内容了</summary>
    internal const int MinSpan = 20;

    /// <summary>整张画面</summary>
    internal static FrameArea Full { get; } = new(0, 0, Max, Max);

    /// <summary>区域宽度</summary>
    internal int SpanX => Right - Left;

    /// <summary>区域高度</summary>
    internal int SpanY => Bottom - Top;

    /// <summary>边界是否有效</summary>
    internal bool IsValid => Left >= 0 && Top >= 0 && Right <= Max && Bottom <= Max
                             && SpanX >= MinSpan && SpanY >= MinSpan;

    /// <summary>换算成图像上的像素矩形</summary>
    internal Rect ToPixels(int width, int height)
    {
        var x = (int)Math.Round(Left * width / (double)Max);
        var y = (int)Math.Round(Top * height / (double)Max);
        var right = (int)Math.Round(Right * width / (double)Max);
        var bottom = (int)Math.Round(Bottom * height / (double)Max);
        return new Rect(x, y, Math.Max(1, right - x), Math.Max(1, bottom - y));
    }
}
