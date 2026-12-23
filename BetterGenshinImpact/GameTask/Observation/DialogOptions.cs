using System;
using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.GameTask.Actions;

namespace BetterGenshinImpact.GameTask.Observation;

/// <summary>
/// 对话里的选项。它们在画面右侧排成一列，文字左对齐
/// </summary>
internal static class DialogOptions
{
    /// <summary>选项所在的区域，不含下方的字幕</summary>
    internal static FrameArea Area { get; } = new(660, 200, FrameArea.Max, 790);

    /// <summary>文字的左边界不会超过它，再往右的是画面里别的东西</summary>
    private const int MaxLeft = 730;

    /// <summary>每一项的底框右边界</summary>
    private const int MaxRight = 960;

    /// <summary>底框高度的一半。相邻两项隔 69 左右</summary>
    private const int HalfHeight = 30;

    /// <summary>从认出的文字里挑出选项，从上到下</summary>
    internal static IReadOnlyList<ScreenText> Find(IEnumerable<ScreenText> texts) =>
        texts.Where(x => x.Left >= Area.Left && x.Left <= MaxLeft && x.Top >= Area.Top && x.Bottom <= Area.Bottom).OrderBy(x => x.Top).ToList();

    /// <summary>某一点落在哪个选项上，都不在时为 null</summary>
    internal static ScreenText? FindAt(IReadOnlyList<ScreenText> options, int x, int y)
    {
        var found = options.Where(o => x >= Area.Left && x <= MaxRight && GetDistance(o) <= HalfHeight).OrderBy(GetDistance).ToList();
        return found.Count > 0 ? found[0] : null;

        int GetDistance(ScreenText option) => Math.Abs((option.Top + option.Bottom) / 2 - y);
    }
}
