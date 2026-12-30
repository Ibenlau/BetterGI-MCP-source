using System;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Input;
using BetterGenshinImpact.Core.Simulator.Extensions;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.AutoGeniusInvokation.Exception;
using BetterGenshinImpact.GameTask.AutoPathing.Model;
using BetterGenshinImpact.GameTask.AutoPathing.Model.Enum;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.Observation;
using BetterGenshinImpact.Service.Control;
using Microsoft.Extensions.Logging;
using Vanara.PInvoke;

namespace BetterGenshinImpact.GameTask.AutoPathing;

/// <summary>
/// AI 自己挑的路线，走之前和传送前先看这里开不开得了大地图。打不开时官方每一段要空等两分钟多，中间还会“返回主界面”，
/// 看到退出门就点，把人带出秘境。按了地图键没反应才算打不开；开着菜单时看不出人在哪，先按 Esc 关掉再看。
/// 用户自己跑的不管，一个键都不按；AI 启动的 JS 脚本、配置组也不管：它们是照官方的样子写的，前一步停在秘境里时，
/// 后面的正要靠官方这一步退出去
/// </summary>
/// <param name="isAiRun">是不是 AI 自己挑的</param>
/// <param name="read">看一次画面：界面，以及是不是纯色</param>
/// <param name="pressMap">按一次地图键</param>
/// <param name="pressEscape">按一次 Esc</param>
/// <param name="wait">等一会儿，任务暂停、取消时照常处理</param>
internal sealed class MapGate(
    Func<bool> isAiRun, Func<(string Scene, bool IsBlank)> read, Action pressMap, Action pressEscape, Func<TimeSpan, Task> wait)
{
    internal const string Problem = "这里开不了大地图，多半在秘境、剧情挑战或对话里，路线没有走完，也没有替你退出";

    /// <summary>写给 AI 的，带上接下来怎么办</summary>
    internal const string Advice = Problem + "。停在对话里的先把对话走完，残血先用食物；要离开就看画面自己退出，这次的进度会作废，再重新跑这条路线。";

    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(200);

    /// <summary>一直认不出界面时，看这么多次才去试，至少半分钟：过场动画里按键没有反应，要等它放完</summary>
    private const int EnoughUnknown = 150;

    /// <summary>这条路线试过打不开的，再认不出时只看这么多次，约两秒，不再每段等半分钟。路线开头、数背包前也一样</summary>
    private const int EnoughUnknownAgain = 10;

    /// <summary>按了地图键后看这么多次，至少五秒，和官方打开大地图时差不多</summary>
    private const int MapReads = 25;

    /// <summary>最多按这么多次 Esc。要是双数：大世界偶尔认不出来，按一次打开菜单、再按一次关掉，按完还是原样</summary>
    private const int MaxEscapes = 6;

    /// <summary>按了 Esc 后看这么多次，约一秒，等菜单收起来</summary>
    private const int EscapeReads = 6;

    /// <summary>加载、黑白屏最多看这么多次，至少半分钟。还不过去就交给官方按原来的办法处理</summary>
    private const int LoadingReads = 150;

    /// <summary>走一条路线之前调用</summary>
    /// <returns>能不能走。不能时原因已经写进日志和 <paramref name="route"/></returns>
    internal static async Task<bool> CanStartAsync(PathingTask task, RouteResult route, CancellationToken ct)
    {
        var isPartyKnown = PartyRecord.IsKnown(RunnerContext.Instance);
        if (!NeedsWayOut(task.Positions[0].Type, isPartyKnown) || await Create(ct).CanStartAsync(route, task.FileName, isPartyKnown))
        {
            return true;
        }

        TaskControl.Logger.LogWarning(Problem);
        return false;
    }

    /// <summary>
    /// 这条路线在秘境里是不是走不了：队伍还没认过时，官方要先“返回主界面”；第一步就要传送的，要开大地图。
    /// 两样都不是的，在秘境里也能照常走，不管它
    /// </summary>
    /// <param name="firstType">第一个点位的类型</param>
    /// <param name="isPartyKnown">队里有谁认过了没有</param>
    internal static bool NeedsWayOut(string firstType, bool isPartyKnown) => !isPartyKnown || firstType == WaypointType.Teleport.Code;

    /// <summary>
    /// 数背包之前调用，看是不是在秘境里。官方数之前、数完都要“返回主界面”，在秘境里会点退出门；
    /// 大地图开得了的也一样，所以不按地图键
    /// </summary>
    internal static Task<bool> IsInDomainAsync(CancellationToken ct) => Create(ct).IsInDomainAsync();

    /// <summary>等加载过去，关掉菜单再看。关完还认不出的不算，照旧交给官方</summary>
    internal async Task<bool> IsInDomainAsync() =>
        await CloseMenusAsync(await WaitForSceneAsync(EnoughUnknownAgain)) == FrameScenes.Domain;

    /// <summary>传送、去神像回血前调用，打不开时抛出 <see cref="RetryException"/></summary>
    /// <param name="route">正在走的路线，同一条路线只试一次</param>
    /// <param name="ct">取消令牌</param>
    internal static Task EnsureOpensAsync(RouteResult route, CancellationToken ct) => Create(ct).CheckAsync(route);

    private static MapGate Create(CancellationToken ct)
    {
        return new MapGate(
            () => TaskHandoff.Instance.IsOperator || ControlScriptRunner.Instance.IsRunningOwnRoutes,
            () =>
            {
                using var region = TaskControl.CaptureToRectArea();
                return ScreenTextOcr.Retry(() => (FrameStateReader.ReadScene(region, out var isBlank), isBlank));
            },
            () => InputHub.Foreground.SimulateAction(GIActions.OpenMap),
            () => InputHub.Foreground.Keyboard.KeyPress(User32.VK.VK_ESCAPE),
            time => TaskControl.Delay((int)time.TotalMilliseconds, ct));
    }

    /// <summary>路线开头：打不开大地图的不能走，记在 <paramref name="route"/> 里</summary>
    internal async Task<bool> CanStartAsync(RouteResult route, string? fileName = null, bool isPartyKnown = false)
    {
        if (!isAiRun())
        {
            return true;
        }

        var scene = await WaitForSceneAsync(EnoughUnknownAgain);
        // 连着跑几条时，上一条走完可能正好进了剧情。队伍认过的不用“返回主界面”，官方开头会把剧情点完，传送前还会再看一次
        if ((isPartyKnown && scene == FrameScenes.Dialog) || await OpensAsync(scene))
        {
            return true;
        }

        route.MarkMapClosed();
        route.LeavePart(fileName);
        return false;
    }

    internal async Task CheckAsync(RouteResult route)
    {
        if (!isAiRun())
        {
            return;
        }

        // 这条路线试过打不开的，只看是不是已经出来了，不再按键
        if (route.IsMapClosed ? IsPassable(await WaitForSceneAsync(EnoughUnknownAgain)) : await OpensAsync(await WaitForSceneAsync(EnoughUnknown)))
        {
            // 重来时已经不在打不开的地方了，后面再失败是别的原因
            route.MarkMapOpen();
            return;
        }

        route.MarkMapClosed();
        // 和官方打不开地图时抛的一样：地图追踪会写日志，再来一遍时马上又停在这里。
        // 不能用 RouteGivenUpException，官方会把那条路线记成跑成功了，以后按规则跳过它
        throw new RetryException(Problem);
    }

    /// <summary>看大地图开不开得了</summary>
    /// <param name="scene">现在停在哪个界面</param>
    private async Task<bool> OpensAsync(string scene)
    {
        if (scene == FrameScenes.Unknown)
        {
            // 大世界里也有认不出的时候，先按地图键试，别把菜单越按越乱
            scene = await PressMapAsync();
        }

        scene = await CloseMenusAsync(scene);
        return IsPassable(scene) || IsPassable(await PressMapAsync());
    }

    /// <summary>不用拦：看得出不在秘境里，或者在加载。全队倒下、按 Esc 也关不掉的也交给官方，它会点“复苏”</summary>
    private static bool IsPassable(string scene) =>
        scene is FrameScenes.World or FrameScenes.Map or FrameScenes.Loading or FrameScenes.Defeated;

    /// <summary>
    /// 开着菜单、复苏提示时看不出人在哪，按 Esc 一级一级退，直到看得出。不点任何按钮；
    /// 已经在大世界、秘境里时不能再按，会打开菜单或退出秘境的框
    /// </summary>
    private async Task<string> CloseMenusAsync(string scene)
    {
        for (var i = 0; i < MaxEscapes && IsCovered(scene); i++)
        {
            pressEscape();
            for (var j = 0; j < EscapeReads && IsCovered(scene); j++)
            {
                scene = await ReadNextAsync();
            }
        }

        return scene;

        static bool IsCovered(string scene) => scene is FrameScenes.Menu or FrameScenes.Defeated or FrameScenes.Dialog or FrameScenes.Unknown;
    }

    /// <summary>按一次地图键，看画面变成什么</summary>
    private async Task<string> PressMapAsync()
    {
        pressMap();
        var scene = FrameScenes.Unknown;
        for (var i = 0; i < MapReads && scene is not (FrameScenes.Map or FrameScenes.Loading); i++)
        {
            scene = await ReadNextAsync();
        }

        return scene;
    }

    /// <summary>
    /// 等一小会儿再看。进了加载、黑白屏的等它过去：这时按键没有用，也看不出会到哪里，
    /// 急着放行的话，官方会在加载时一直按 Esc，一进秘境就弹出退出框
    /// </summary>
    /// <returns>停在哪个界面。等了很久还在加载的才是加载</returns>
    private async Task<string> ReadNextAsync()
    {
        await wait(Interval);
        var (scene, isBlank) = read();
        return isBlank || scene == FrameScenes.Loading ? await WaitForSceneAsync(EnoughUnknownAgain) : scene;
    }

    /// <summary>等加载过去，看停在哪个界面</summary>
    /// <param name="enoughUnknown">连着多少次认不出，才算一直认不出</param>
    private async Task<string> WaitForSceneAsync(int enoughUnknown)
    {
        for (int unknown = 0, loading = 0; loading < LoadingReads;)
        {
            var (scene, isBlank) = read();
            if (isBlank || scene == FrameScenes.Loading)
            {
                (unknown, loading) = (0, loading + 1);
            }
            else if (scene != FrameScenes.Unknown || ++unknown >= enoughUnknown)
            {
                return scene;
            }

            await wait(Interval);
        }

        return FrameScenes.Loading;
    }
}
