using BetterGenshinImpact.GameTask.Observation;

namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>
/// 传送时看有没有落地。官方只认左上角的派蒙，落地就进了剧情或秘境的，会一直等到时限。
/// 先看到大地图，再看到加载或黑白屏，然后接连几次都是剧情或秘境，才算到了：地图还没关、动身之前就在放的剧情都不能当成到了
/// </summary>
/// <param name="start">动身前的界面</param>
internal sealed class LandingWatch(string start)
{
    private const int EnoughAfterLoading = 3;

    /// <summary>很短的加载会漏看，没看到加载时就要多看几次</summary>
    private const int EnoughWithoutLoading = 10;

    private bool _hasSeenMap;
    private bool _hasSeenLoading;
    private int _count;

    /// <summary>最后一次看到的是剧情还是秘境</summary>
    internal string? Scene { get; private set; }

    /// <summary>看一次画面</summary>
    /// <returns>是不是已经落地，进了剧情或秘境</returns>
    internal bool IsLanded(FrameState state)
    {
        if (state.Scene == FrameScenes.Map)
        {
            // 没传成时官方会重新打开地图，之前看到的都不算
            (_hasSeenMap, _hasSeenLoading, _count) = (true, false, 0);
            return false;
        }

        if (state.Blank || state.Scene == FrameScenes.Loading)
        {
            (_hasSeenLoading, _count) = (_hasSeenMap, 0);
            return false;
        }

        if (!_hasSeenMap || state.Scene is not (FrameScenes.Dialog or FrameScenes.Domain))
        {
            _count = 0;
            return false;
        }

        Scene = state.Scene;
        _count++;
        // 动身前就在剧情、秘境里的，地图一关看到的还是原来的画面，没看到加载就不算
        return _hasSeenLoading ? _count >= EnoughAfterLoading : start is not (FrameScenes.Dialog or FrameScenes.Domain) && _count >= EnoughWithoutLoading;
    }
}
