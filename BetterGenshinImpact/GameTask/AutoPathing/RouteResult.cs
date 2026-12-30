using System;
using BetterGenshinImpact.GameTask.AutoGeniusInvokation.Exception;

namespace BetterGenshinImpact.GameTask.AutoPathing;

/// <summary>
/// 认不出角色在哪、或离路线太远，放弃了正在走的这一段。
/// 仍是 <see cref="HandledException"/>，原来接它的地方照旧
/// </summary>
internal sealed class RouteGivenUpException(string message) : HandledException(message);

/// <summary>
/// 路线放弃了，没有走完。消息写给 AI，说明停在哪、接着怎么做
/// </summary>
internal sealed class RouteLostException(string message) : InvalidOperationException(message);

/// <summary>
/// 开不了大地图，路线没有走完。消息写给 AI
/// </summary>
internal sealed class MapClosedException(string message) : InvalidOperationException(message);

/// <summary>
/// 一条路线到底走完没有。官方的 <see cref="PathExecutor.SuccessEnd"/> 只看最后一段：放弃了也算走完，
/// 前面的段重试几次没走完、后面从传送点接着走到终点的，也算走完。
/// 用户自己跑时照旧按它算；AI 启动的要看这里，免得在错的地方接着做，或把没采的点记成采过
/// </summary>
internal sealed class RouteResult
{
    /// <summary>正在走的这一段（两个传送点之间）有没有走完</summary>
    private bool _isPartWalked;

    /// <summary>有没有哪一段是认不出位置或离得太远而放弃的</summary>
    internal bool IsLost { get; private set; }

    /// <summary>试过打开大地图，没打开，见 <see cref="MapGate"/>。之后放行了、又走完了一段的不算</summary>
    internal bool IsMapClosed { get; private set; }

    /// <summary>有没有哪一段没走完</summary>
    internal bool HasUnfinishedPart { get; private set; }

    /// <summary>开始走一段</summary>
    internal void StartPart() => _isPartWalked = false;

    /// <summary>这一段走完了，或者达成了结束条件</summary>
    internal void FinishPart() => (_isPartWalked, IsMapClosed) = (true, false);

    /// <summary>这里打不开大地图</summary>
    internal void MarkMapClosed() => IsMapClosed = true;

    /// <summary>重来时不用再管大地图开不开得了，之前打不开的不算了</summary>
    internal void MarkMapOpen() => IsMapClosed = false;

    /// <summary>这一段被提前结束，由 <see cref="HandledException"/> 说明是放弃了，还是达成了结束条件</summary>
    internal void EndEarly(HandledException reason)
    {
        if (reason is RouteGivenUpException)
        {
            (IsLost, IsMapClosed) = (true, false);
        }
        else
        {
            FinishPart();
        }
    }

    /// <summary>离开这一段，不管走没走完</summary>
    /// <param name="fileName">路线的文件名。给了就把没走完的记进 <see cref="RouteGiveUps"/></param>
    internal void LeavePart(string? fileName = null)
    {
        if (_isPartWalked)
        {
            return;
        }

        HasUnfinishedPart = true;
        if (!string.IsNullOrEmpty(fileName))
        {
            RouteGiveUps.Instance.Add(fileName, IsMapClosed);
        }
    }

    /// <summary>没有真正走完时抛出异常，写明停在哪</summary>
    /// <param name="isSuccessEnd">官方的结果，见 <see cref="PathExecutor.SuccessEnd"/></param>
    internal void EnsureFinished(bool isSuccessEnd)
    {
        if (isSuccessEnd && !HasUnfinishedPart)
        {
            return;
        }

        if (_isPartWalked && HasUnfinishedPart)
        {
            const string rest = "后面从传送点接着走到了终点。看看漏掉的要不要补，再从下一步接着跑。";
            throw IsLost
                ? new RouteLostException($"中间有一段认不出角色在哪，或者离路线太远，放弃了没有走，{rest}")
                : new InvalidOperationException($"中间有一段重试几次都没走完，{rest}");
        }

        throw IsMapClosed ? new MapClosedException(MapGate.Advice)
            : IsLost ? new RouteLostException("认不出角色在哪，或者离路线太远，放弃了这条路线，没有走到终点。看画面走到这条路线的终点，再从下一步接着跑。")
            : new InvalidOperationException("路线没有走完，原因见 BetterGI 日志。");
    }
}
