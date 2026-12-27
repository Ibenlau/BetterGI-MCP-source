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

    /// <summary>左右各放宽 x、上下各放宽 y，不超出画面</summary>
    internal FrameArea Expand(int x, int y) =>
        new(Math.Max(0, Left - x), Math.Max(0, Top - y), Math.Min(Max, Right + x), Math.Min(Max, Bottom + y));

    /// <summary>边界是否有效</summary>
    internal bool IsValid => Left >= 0 && Top >= 0 && Right <= Max && Bottom <= Max
                             && SpanX >= MinSpan && SpanY >= MinSpan;

    /// <summary>换算成图像上的像素矩形，边长至少 1，不超出图像</summary>
    internal Rect ToPixels(int width, int height)
    {
        var x = Math.Clamp((int)Math.Round(Left * width / (double)Max), 0, width - 1);
        var y = Math.Clamp((int)Math.Round(Top * height / (double)Max), 0, height - 1);
        var right = Math.Clamp((int)Math.Round(Right * width / (double)Max), x + 1, width);
        var bottom = Math.Clamp((int)Math.Round(Bottom * height / (double)Max), y + 1, height);
        return new Rect(x, y, right - x, bottom - y);
    }
}
