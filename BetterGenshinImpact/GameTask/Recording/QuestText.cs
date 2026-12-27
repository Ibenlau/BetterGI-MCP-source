using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Observation;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.Recording;

/// <summary>
/// 左上角的任务文字。它变了就当作任务到了下一阶段；识别会有几个字的出入，所以按相似程度比
/// </summary>
internal static partial class QuestText
{
    /// <summary>任务文字所在的区域，0–1000。在小地图下方</summary>
    internal static readonly int[] Region = [0, 170, 250, 350];

    private const double SameRatio = 0.7;

    /// <summary>
    /// 任务栏那一列文字的左边。任务名在 44 左右，连着图标认会到 21，“高处 30m”前面有箭头，在 55。
    /// 走近的人头顶的名牌也会落进这块区域，但左边对不上（2026-12-23 实机在 81–88）
    /// </summary>
    private const int MinLeft = 15;

    private const int MaxLeft = 65;

    /// <summary>认一帧画面上的任务文字，从上到下，含距离行</summary>
    internal static IReadOnlyList<string> Read(Mat frame) =>
        PickLines(GameFrameObserver.ReadTexts(frame, new FrameArea(Region[0], Region[1], Region[2], Region[3])));

    /// <summary>只留任务栏那一列的文字</summary>
    internal static IReadOnlyList<string> PickLines(IEnumerable<ScreenText> texts) =>
        texts.Where(x => x.Left is >= MinLeft and <= MaxLeft).OrderBy(x => x.Top).Select(x => x.Text).ToList();

    /// <summary>去掉距离和太短的碎片，没有可用的文字时为 null</summary>
    internal static string? Clean(IEnumerable<string> lines)
    {
        var kept = lines.Select(x => x.Trim()).Where(x => x.Length >= 3 && !Distance().IsMatch(x) && !EnemyLevel().IsMatch(x)).ToList();
        return kept.Count == 0 ? null : string.Join("\n", kept);
    }

    /// <summary>是不是同一个阶段</summary>
    internal static bool IsSame(string a, string b)
    {
        var longest = Math.Max(a.Length, b.Length);
        return longest == 0 || 1 - GetEditDistance(a, b) / (double)longest >= SameRatio;
    }

    /// <summary>给阶段起名：最后一句通常是现在要做的事</summary>
    internal static string GetTitle(string quest) => quest.Split('\n')[^1];

    /// <summary>回放时拿来核对的几个字。取短一点，免得一两个字认错就对不上</summary>
    internal static string GetKeyword(string quest) => GetTitle(quest) is { Length: > 8 } title ? title[..8].Trim() : GetTitle(quest);

    private static int GetEditDistance(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var diagonal = row[0];
            row[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var value = Math.Min(Math.Min(row[j], row[j - 1]) + 1, diagonal + (a[i - 1] == b[j - 1] ? 0 : 1));
                diagonal = row[j];
                row[j] = value;
            }
        }

        return row[b.Length];
    }

    [GeneratedRegex(@"^\D{0,3}[\d.,]+\s*(m|米|м)\W*$", RegexOptions.IgnoreCase)]
    private static partial Regex Distance();

    /// <summary>敌人头上的“Lv.88”，L 常认成 I 或 1</summary>
    [GeneratedRegex(@"^[LlI1]\s*v\W*\d+", RegexOptions.IgnoreCase)]
    private static partial Regex EnemyLevel();
}
