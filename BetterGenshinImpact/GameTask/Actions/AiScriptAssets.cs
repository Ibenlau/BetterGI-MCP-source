using System;
using System.Collections.Generic;
using BetterGenshinImpact.GameTask.Observation;
using Newtonsoft.Json.Linq;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>
/// 脚本包附带的内容：自定义指令、路线和识别图。名称不带扩展名，不分大小写
/// </summary>
internal sealed class AiScriptAssets : IDisposable
{
    /// <summary>自定义指令，在 AI 脚本里用 call 调用</summary>
    internal Dictionary<string, AiScriptCommand> Commands { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>路线文件的完整路径</summary>
    internal Dictionary<string, string> Paths { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>识别图，彩色，按 1920×1080 的画面截取</summary>
    internal Dictionary<string, Mat> Images { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>录制时打怪的角色，回放时只用他们打。不是录制的脚本为 null</summary>
    internal IReadOnlyList<string>? Fighters { get; set; }

    public void Dispose()
    {
        foreach (var image in Images.Values)
        {
            image.Dispose();
        }
    }
}

/// <summary>
/// 一条自定义指令：一串可以带参数的步骤。步骤里的 {参数名} 在调用时换成给的值
/// </summary>
internal sealed record AiScriptCommand
{
    /// <summary>做什么用</summary>
    public string? Description { get; init; }

    /// <summary>参数名，调用时都要给</summary>
    public string[]? Params { get; init; }

    /// <summary>步骤，换好参数后再检查</summary>
    public JArray? Steps { get; init; }
}

/// <summary>
/// 在画面上找识别图的结果
/// </summary>
/// <param name="X">最像的一处的中心，0–1000</param>
/// <param name="Y">最像的一处的中心，0–1000</param>
/// <param name="Score">有多像，1 为完全相同</param>
internal readonly record struct ImageMatch(double X, double Y, double Score)
{
    /// <summary>截取识别图时的画面宽度</summary>
    internal const int ReferenceWidth = 1920;

    /// <summary>在画面的一块区域里找最像的一处。区域比图还小时得分为 0</summary>
    /// <param name="frame">整张画面，彩色</param>
    /// <param name="image">识别图</param>
    /// <param name="area">在哪一块里找</param>
    internal static ImageMatch Find(Mat frame, Mat image, FrameArea area)
    {
        using var scaled = new Mat();
        var scale = frame.Width / (double)ReferenceWidth;
        if (Math.Abs(scale - 1) > 0.001)
        {
            Cv2.Resize(image, scaled, default, scale, scale, InterpolationFlags.Area);
            image = scaled;
        }

        var rect = area.ToPixels(frame.Width, frame.Height);
        if (image.Width > rect.Width || image.Height > rect.Height)
        {
            return default;
        }

        using var part = new Mat(frame, rect);
        using var scores = new Mat();
        Cv2.MatchTemplate(part, image, scores, TemplateMatchModes.CCoeffNormed);
        Cv2.MinMaxLoc(scores, out _, out double best, out _, out Point at);
        return new ImageMatch(
            (rect.X + at.X + image.Width / 2.0) * FrameArea.Max / frame.Width,
            (rect.Y + at.Y + image.Height / 2.0) * FrameArea.Max / frame.Height,
            Math.Round(best, 3));
    }
}
