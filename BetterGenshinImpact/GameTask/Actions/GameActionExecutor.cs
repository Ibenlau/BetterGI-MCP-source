using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Simulator.Extensions;
using BetterGenshinImpact.GameTask.Observation;
using Vanara.PInvoke;

namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>
/// 执行动作：看护、分派和连续动作。各类动作的做法在各自的类里。一次只执行一个，互斥由调用方保证
/// </summary>
internal sealed class GameActionExecutor
{
    /// <summary>单次动作的最长时间，含读取画面</summary>
    private static readonly TimeSpan ActionTimeout = TimeSpan.FromSeconds(20);

    /// <summary>调时间、战斗、传送、瞄准射击和连着做几个动作的最长时间。要短于客户端等待答复的时间</summary>
    private static readonly TimeSpan LongActionTimeout = TimeSpan.FromSeconds(40);

    private readonly IActionGame _game;
    private readonly CameraActions _camera;
    private readonly MovementActions _movement;
    private readonly WalkActions _walk;
    private readonly CombatActions _combat;
    private readonly UiActions _ui;
    private readonly ClockActions _clock;
    private readonly TaskActions _tasks;
    private readonly TalkActions _talk;
    private readonly GuideActions _guide;
    private readonly PromptSearch _search;
    private ActionGuard? _guard;

    internal GameActionExecutor(IActionGame game)
    {
        _game = game;
        _camera = new CameraActions(game);
        _movement = new MovementActions(game);
        _walk = new WalkActions(game, _camera);
        _combat = new CombatActions(game, _camera);
        _ui = new UiActions(game);
        _clock = new ClockActions(game);
        _tasks = new TaskActions(game);
        _talk = new TalkActions(game, _ui);
        _search = new PromptSearch(game, _movement);
        _guide = new GuideActions(game, _camera, _movement, _search);
    }

    /// <summary>正按住的键</summary>
    internal IReadOnlyList<User32.VK> HeldKeys => Volatile.Read(ref _guard)?.HeldKeys ?? [];

    /// <summary>停止正在执行的动作并抬起它按住的键</summary>
    /// <returns>是否有动作在执行</returns>
    internal bool Stop(string reason)
    {
        var guard = Volatile.Read(ref _guard);
        guard?.Stop(reason);
        return guard is not null;
    }

    /// <summary>
    /// 执行一个动作，参数已在控制口校验过
    /// </summary>
    /// <param name="action">动作</param>
    /// <param name="disconnected">客户端断开时触发，按键会立即抬起</param>
    /// <exception cref="GameActionRejectedException">碰到安全红线，或客观上做不到</exception>
    /// <exception cref="OperationCanceledException">客户端已断开</exception>
    internal async Task<GameActionOutcome> RunAsync(GameAction action, CancellationToken disconnected)
    {
        var outcome = new GameActionOutcome();
        var timeout = action.Kind is GameActionKinds.SetTime or GameActionKinds.Fight or GameActionKinds.Teleport or GameActionKinds.Sequence
                or GameActionKinds.FollowGuide or GameActionKinds.AimShot
            ? LongActionTimeout
            : ActionTimeout;
        using (var guard = new ActionGuard(_game, timeout, disconnected))
        {
            // 识别画面之前就开始看护，这期间也要能停下
            Volatile.Write(ref _guard, guard);
            try
            {
                var before = _game.ReadState();
                guard.Token.ThrowIfCancellationRequested();
                if (action.FrameId is { } frameId && _game.GetFrameScene(frameId) is { } scene && scene != before.Scene)
                {
                    outcome.Warn($"决定这个动作时的界面是 {scene}，执行时像是 {before.Scene}，请核对结果。");
                }

                var view = ReadViewBeforeMove(action, before);
                await PerformAsync(action, before, guard, outcome).ConfigureAwait(false);
                outcome.Completed = outcome.StopReason is null;
                if (view is not null && outcome.Completed)
                {
                    // 和跟随导航判断走不动的标准一样。只是提示：远处一片空旷时走了也可能变化很小
                    outcome.Details["viewStill"] = !ActionTools.IsClimbing(view, _game.ReadThumbnail());
                }
            }
            catch (OperationCanceledException) when (guard.StopReason is not null)
            {
                outcome.StopReason = guard.StopReason;
            }
            finally
            {
                Volatile.Write(ref _guard, null);
            }
        }

        disconnected.ThrowIfCancellationRequested();
        // 时钟页、跟着导航没走到时往下看的图都是中途截的，还要再附一张做完之后的
        if (outcome.Images.All(x => x.Label == ClockActions.ClockLabel || (x.Label == GuideSight.Label && !action.LookOnly)))
        {
            await Task.Delay(ActionTools.SettleDuration, disconnected).ConfigureAwait(false);
            outcome.Images.Add(new GameActionImage("after", await _game.ObserveAsync(outcome.Images.Count + 1, disconnected).ConfigureAwait(false)));
        }

        ReportQuest(action, outcome);
        outcome.ShowWarnings();
        return outcome;
    }

    /// <summary>
    /// 换了位置或推进了任务之后，说清任务栏现在写的什么、还有多远，不用再截小图去认。
    /// 做完已经不在大世界，或没有在追踪的任务时不说。连着做的只在最后说一次，AI 脚本里的不看
    /// </summary>
    private void ReportQuest(GameAction action, GameActionOutcome outcome)
    {
        if (action.Kind is not (GameActionKinds.Move or GameActionKinds.Interact or GameActionKinds.Teleport or GameActionKinds.Fight or GameActionKinds.Sequence)
            || !outcome.Images[^1].Observation.State.Scene.IsPlaying())
        {
            return;
        }

        var lines = _game.ReadQuestLines();
        if (GuideActions.ReadDistance(lines) is not null)
        {
            GuideActions.ReportQuest(lines, null, outcome.Details);
        }
    }

    /// <summary>单独走一段时，先记下画面，走完好看有没有被挡住。连着做的、AI 脚本里的不看，免得耽误时间</summary>
    private byte[]? ReadViewBeforeMove(GameAction action, FrameState before)
    {
        return action is { Kind: GameActionKinds.Move } && action.SecondsOr(1) >= TimeSpan.FromSeconds(0.5) && before.Scene.IsPlaying()
            ? _game.ReadThumbnail()
            : null;
    }

    /// <summary>
    /// 执行一个 AI 脚本，步骤已在控制口检查过。结果写进 <paramref name="progress"/>，执行期间可以随时读取
    /// </summary>
    /// <param name="steps">步骤</param>
    /// <param name="progress">进度和结果</param>
    /// <param name="assets">脚本包附带的内容，单个脚本没有</param>
    /// <param name="fromStep">从第几步开始，1 为从头</param>
    /// <param name="maxDuration">最长运行时间，不给时见 <see cref="AiScriptPlayer.GetMaxDuration"/>。只有测试会给</param>
    internal async Task RunScriptAsync(IReadOnlyList<GameAction> steps, AiScriptProgress progress, AiScriptAssets? assets = null, int fromStep = 1,
        TimeSpan? maxDuration = null)
    {
        using var guard = new ActionGuard(_game, maxDuration ?? AiScriptPlayer.GetMaxDuration(steps), CancellationToken.None);
        Volatile.Write(ref _guard, guard);
        try
        {
            await new AiScriptPlayer(_game, guard, PerformAsync, progress, assets ?? new AiScriptAssets()).RunAsync(steps, fromStep).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (guard.StopReason is not null)
        {
            progress.StopReason = guard.StopReason;
        }
        finally
        {
            Volatile.Write(ref _guard, null);
        }
    }

    /// <summary>附上警告后执行。界面识别可能出错，所以除了消耗资源的点击，其余只提醒不阻拦</summary>
    private async Task PerformAsync(GameAction action, FrameState before, ActionGuard guard, GameActionOutcome outcome)
    {
        if (action is { Kind: GameActionKinds.Interact, Search: true } && before.Scene.IsPlaying() && before.InteractPrompt is null)
        {
            var search = await _search.FindAsync(PromptSearch.Longest, guard).ConfigureAwait(false);
            if (search.Found is not { } found)
            {
                outcome.Fail(PromptSearch.Explain(search.Stopped));
                return;
            }

            // 后面的提醒和检查都按找到时的画面算
            before = found;
        }

        foreach (var note in action.Notes.Concat(SceneAdvice.Get(action, before)))
        {
            outcome.Warn(note);
        }

        var isPlaying = ClickSafety.IsPlaying(_game, before);
        // 左键在界面里就是点击，同样要拦下消耗资源的操作。光标不在游戏上时，点下去会落到别的窗口
        if (!isPlaying && action.Kind is (GameActionKinds.Attack or GameActionKinds.AimShot))
        {
            var (x, y) = _game.GetCursor() ?? throw ClickSafety.Covered(_game);
            await ClickSafety.EnsureAllowedAsync(_game, x, y, guard).ConfigureAwait(false);
        }

        // 对话里的交互、跳跃只是往下说。press 按的可能是任何键，只有正好是交互键才算
        var isAdvancingDialog = before.Scene == FrameScenes.Dialog
                                && (action.Kind != GameActionKinds.Press || GetPressedKey(action) == _game.GetKey(GIActions.PickUpOrInteract));
        // 边走边跳按的也是空格
        if (!isPlaying && !isAdvancingDialog
            && (action is { Kind: GameActionKinds.Move, Jump: true }
                || action.Kind is GameActionKinds.Interact or GameActionKinds.Cast or GameActionKinds.UseSpecial or GameActionKinds.Jump
                    or GameActionKinds.Drop or GameActionKinds.AimShot or GameActionKinds.Press))
        {
            await ClickSafety.EnsureKeyAllowedAsync(_game, guard).ConfigureAwait(false);
        }

        await (action.Kind switch
        {
            GameActionKinds.Look => _camera.LookAsync(action.TurnDeg, action.YawDeg, action.PitchDeg, guard, outcome),
            GameActionKinds.LookAt => _camera.LookAtAsync(action.X!.Value, action.Y!.Value, guard, outcome),
            GameActionKinds.LookAround => _camera.LookAroundAsync(guard, outcome),
            GameActionKinds.Move => _movement.MoveAsync(action, before, guard, outcome),
            GameActionKinds.Climb => ClimbAsync(action, guard, outcome),
            GameActionKinds.Jump => _movement.JumpAsync(action.Glide, guard),
            GameActionKinds.Drop => guard.PressAsync(_game.RequireKey(GIActions.Drop), ActionTools.TapDuration),
            GameActionKinds.Interact => _ui.InteractAsync(before, guard, outcome),
            GameActionKinds.ElementalSight => _combat.ElementalSightAsync(action.SecondsOr(1.5), guard, outcome),
            GameActionKinds.SwitchCharacter => _combat.SwitchCharacterAsync(action.Slot!.Value, before, guard, outcome),
            GameActionKinds.Cast => guard.PressAsync(
                _game.RequireKey(action.Skill == "burst" ? GIActions.ElementalBurst : GIActions.ElementalSkill),
                action.Seconds is null ? ActionTools.TapDuration : action.SecondsOr(0)),
            GameActionKinds.Attack => guard.PressAsync(
                _game.RequireKey(GIActions.NormalAttack), action.Seconds is null ? ActionTools.TapDuration : action.SecondsOr(0)),
            GameActionKinds.UseSpecial => guard.PressAsync(
                _game.RequireKey(action.Target == "gadget" ? GIActions.QuickUseGadget : GIActions.InteractionInSomeMode),
                action.Seconds is null ? ActionTools.TapDuration : action.SecondsOr(0)),
            GameActionKinds.AimShot => _combat.AimShotAsync(action, guard, outcome),
            GameActionKinds.ClickUi => _ui.ClickUiAsync(action.X!.Value, action.Y!.Value, guard, outcome),
            GameActionKinds.Scroll => _ui.ScrollAsync(action, before, guard, outcome),
            GameActionKinds.Open => _ui.ChangeSceneAsync(_game.RequireKey(UiActions.Menus[action.Menu!]), before, guard, outcome),
            GameActionKinds.Back => _ui.ChangeSceneAsync(User32.VK.VK_ESCAPE, before, guard, outcome),
            GameActionKinds.SetTime => _clock.SetTimeAsync(action.Hour!.Value, action.Minute ?? 0, before, guard, outcome),
            GameActionKinds.Fight => _tasks.FightAsync(action, before, guard, outcome),
            GameActionKinds.Teleport => _tasks.TeleportAsync(action, before, guard, outcome),
            GameActionKinds.Path => _tasks.FollowPathAsync(action, guard, outcome),
            GameActionKinds.Talk => _talk.TalkAsync(action, guard, outcome),
            GameActionKinds.FollowGuide => _guide.RunAsync(action, guard, outcome),
            GameActionKinds.Press => guard.PressAsync(GetPressedKey(action), action.Seconds is null ? ActionTools.TapDuration : action.SecondsOr(0)),
            GameActionKinds.Sequence => RunStepsAsync(action.Steps!, before, guard, outcome),
            GameActionKinds.Wait => guard.DelayAsync(action.SecondsOr(1)),
            _ => throw new InvalidOperationException($"未处理的动作：{action.Kind}")
        }).ConfigureAwait(false);
    }

    /// <summary>press 按的键。字母和数字的键码就是大写字符本身</summary>
    private static User32.VK GetPressedKey(GameAction action) => (User32.VK)char.ToUpperInvariant(action.Key![0]);

    /// <summary>先走准到墙根，正对着墙再爬：斜着蹭会顶在突出来的梁下面</summary>
    private async Task ClimbAsync(GameAction action, ActionGuard guard, GameActionOutcome outcome)
    {
        if (action.Approach is { Count: > 0 } points)
        {
            await _walk.ApproachAsync(points, action.YawDeg!.Value, guard, outcome).ConfigureAwait(false);
        }

        await _camera.LookAsync(null, action.YawDeg, null, guard, outcome).ConfigureAwait(false);
        if (outcome.StopReason is null)
        {
            await _movement.ClimbAsync(action, guard, outcome).ConfigureAwait(false);
        }

        if (outcome.StopReason is null && action.Leave is { Count: > 0 } after && !await _walk.FollowAsync(after, false, guard).ConfigureAwait(false))
        {
            outcome.Fail("爬上去了，但上面的头几步没走到，可能掉下去了，或者被挡住了。看画面走到下一步开始的地方，再接着跑。");
        }
    }

    /// <summary>
    /// 连着做几个动作。有一步没做成就停下，后面的不再做。
    /// 全程共用一个看护，急停、失焦、断线会中止整串动作
    /// </summary>
    private async Task RunStepsAsync(IReadOnlyList<GameAction> steps, FrameState before, ActionGuard guard, GameActionOutcome outcome)
    {
        var results = new List<Dictionary<string, object?>>();
        outcome.Details["steps"] = results;
        outcome.Details["skipped"] = steps.Count;
        var state = before;
        for (var i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            var stepOutcome = new GameActionOutcome();
            var result = stepOutcome.Details;
            result["kind"] = step.Kind;
            result["completed"] = false;
            results.Add(result);
            outcome.Details["skipped"] = steps.Count - i - 1;
            try
            {
                if (i > 0)
                {
                    state = _game.ReadState();
                }

                await PerformAsync(step, state, guard, stepOutcome).ConfigureAwait(false);
            }
            catch (GameActionRejectedException exception) when (i > 0)
            {
                result["problem"] = exception.Message;
                stepOutcome.ShowWarnings();
                outcome.StopReason = ActionStopReasons.StepRejected;
                return;
            }

            stepOutcome.ShowWarnings();
            if (stepOutcome.StopReason is not { } reason)
            {
                result["completed"] = true;
                continue;
            }

            result["stopReason"] = reason;
            // 走到出现提示再交互，是有意安排的；其他情况下提前停下，后面的步骤就不再可靠
            if (reason != ActionStopReasons.InteractPrompt || i + 1 == steps.Count || steps[i + 1].Kind != GameActionKinds.Interact)
            {
                outcome.StopReason = reason;
                return;
            }
        }
    }
}
