using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Simulator.Extensions;
using BetterGenshinImpact.GameTask.Observation;
using Vanara.PInvoke;

namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>
/// 执行 AI 脚本：模型看过画面后写下、经控制口检查过的一串动作。
/// 普通动作交给 <see cref="GameActionExecutor"/> 的同一套做法，红线和直接调用时一样；
/// 这里只多出后台按住、按时刻开始、等画面、重复和截图。
/// 全程共用一个看护：急停、失焦、取消、超时都会停下整个脚本并抬起所有键
/// </summary>
internal sealed class AiScriptPlayer
{
    /// <summary>一个脚本最长运行多久</summary>
    internal static readonly TimeSpan MaxDuration = TimeSpan.FromMinutes(10);

    /// <summary>按时刻开始的步骤，晚了多久才提醒</summary>
    private static readonly TimeSpan LateTolerance = TimeSpan.FromMilliseconds(200);

    /// <summary>等画面时的检查间隔</summary>
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    /// <summary>可以在后台按住的键。只有移动相关的，不能按住攻击、技能和交互</summary>
    internal static readonly IReadOnlyDictionary<string, GIActions> HoldKeys = new Dictionary<string, GIActions>
    {
        ["forward"] = GIActions.MoveForward,
        ["back"] = GIActions.MoveBackward,
        ["left"] = GIActions.MoveLeft,
        ["right"] = GIActions.MoveRight,
        ["sprint"] = GIActions.SprintMouse,
        ["jump"] = GIActions.Jump
    };

    private readonly IActionGame _game;
    private readonly ActionGuard _guard;
    private readonly Func<GameAction, FrameState, ActionGuard, GameActionOutcome, Task> _perform;
    private readonly AiScriptProgress _progress;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly HashSet<User32.VK> _background = [];

    /// <param name="game">游戏输入和画面</param>
    /// <param name="guard">整个脚本共用的看护</param>
    /// <param name="perform">执行一个普通动作，与直接调用动作时相同</param>
    /// <param name="progress">进度和结果</param>
    internal AiScriptPlayer(IActionGame game, ActionGuard guard, Func<GameAction, FrameState, ActionGuard, GameActionOutcome, Task> perform,
        AiScriptProgress progress)
    {
        _game = game;
        _guard = guard;
        _perform = perform;
        _progress = progress;
    }

    /// <summary>从头做到尾，或在某一步停下。看护停下时抛出 <see cref="OperationCanceledException"/></summary>
    internal async Task RunAsync(IReadOnlyList<GameAction> steps)
    {
        try
        {
            _progress.Completed = await RunStepsAsync(steps, string.Empty).ConfigureAwait(false);
        }
        finally
        {
            _progress.Seconds = AiScriptProgress.Round(_clock.Elapsed);
            _progress.Current = null;
        }
    }

    /// <returns>是否应当接着做后面的步骤</returns>
    private async Task<bool> RunStepsAsync(IReadOnlyList<GameAction> steps, string prefix)
    {
        for (var i = 0; i < steps.Count; i++)
        {
            if (!await RunStepAsync(steps[i], $"{prefix}{i + 1}").ConfigureAwait(false))
            {
                return false;
            }
        }

        return true;
    }

    private async Task<bool> RunStepAsync(GameAction step, string id)
    {
        var outcome = new GameActionOutcome();
        var result = outcome.Details;
        result["step"] = id;
        result["kind"] = step.Kind;
        if (step.At is { } at)
        {
            var wait = TimeSpan.FromSeconds(at) - _clock.Elapsed;
            if (wait > TimeSpan.Zero)
            {
                await _guard.DelayAsync(wait).ConfigureAwait(false);
            }
            else if (-wait > LateTolerance)
            {
                outcome.Warn($"计划第 {at} 秒开始，晚了 {-wait.TotalSeconds:0.00} 秒，前面的步骤太慢。");
            }
        }

        result["t"] = AiScriptProgress.Round(_clock.Elapsed);
        _progress.Current = id;
        try
        {
            if (step.Kind == GameActionKinds.Repeat)
            {
                return await RepeatAsync(step, id, outcome).ConfigureAwait(false);
            }

            await PerformAsync(step, id, outcome).ConfigureAwait(false);
        }
        catch (GameActionRejectedException exception)
        {
            result["code"] = exception.Code;
            result["problem"] = exception.Message;
            outcome.StopReason = ActionStopReasons.StepRejected;
        }
        catch (OperationCanceledException) when (_guard.StopReason is { } reason)
        {
            outcome.StopReason = reason;
            Record(outcome);
            throw;
        }

        Record(outcome);
        switch (outcome.StopReason)
        {
            case null:
            // 走到交互提示处停下，后面按时刻安排的步骤照常做
            case ActionStopReasons.InteractPrompt:
            case ActionStopReasons.WaitTimeout when step.OnTimeout == "continue":
                return true;
            default:
                _progress.StopReason = outcome.StopReason;
                return false;
        }
    }

    private async Task PerformAsync(GameAction step, string id, GameActionOutcome outcome)
    {
        switch (step.Kind)
        {
            case GameActionKinds.Hold:
                Hold(step);
                break;

            case GameActionKinds.Release:
                var keys = step.Key is { } name ? new List<User32.VK> { _game.RequireKey(HoldKeys[name]) } : _background.ToList();
                foreach (var key in keys)
                {
                    _guard.Release(key);
                    _background.Remove(key);
                }

                break;

            case GameActionKinds.WaitFor:
                var waited = Stopwatch.StartNew();
                var isMet = IsMet(step.Until!) || await _game.WaitUntilAsync(() => IsMet(step.Until!), step.SecondsOr(10), _guard).ConfigureAwait(false);
                outcome.Details["waited"] = AiScriptProgress.Round(waited.Elapsed);
                if (!isMet)
                {
                    outcome.StopReason = ActionStopReasons.WaitTimeout;
                }

                break;

            case GameActionKinds.Snap:
                if (_progress.IsSnapFull)
                {
                    outcome.Warn($"一次最多留 {AiScriptProgress.MaxSnaps} 张截图，这一张没有截。");
                    break;
                }

                var image = await _game.ObserveAsync(1, _guard.Token).ConfigureAwait(false);
                outcome.Details["snap"] = _progress.AddSnap(new GameActionImage(step.Label ?? $"第 {id} 步", image));
                break;

            default:
                await _perform(step, _game.ReadState(), _guard, outcome).ConfigureAwait(false);
                // 普通动作附带的图不留，要看画面用 snap
                outcome.Images.Clear();
                break;
        }
    }

    private void Hold(GameAction step)
    {
        var action = HoldKeys[step.Key!];
        var key = _game.RequireKey(action);
        // 空格在界面里可能确认按钮，与直接跳跃时一样检查
        if (action == GIActions.Jump && !_game.ReadState().Scene.IsPlaying())
        {
            ClickSafety.EnsureKeyAllowed(_game);
        }

        _guard.HoldFor(key, step.SecondsOr(1));
        _background.Add(key);
    }

    private async Task<bool> RepeatAsync(GameAction step, string id, GameActionOutcome outcome)
    {
        var rounds = 0;
        var untilMet = false;
        while (rounds < step.Times!.Value && !untilMet)
        {
            rounds++;
            if (!await RunStepsAsync(step.Steps!, $"{id}#{rounds}.").ConfigureAwait(false))
            {
                outcome.Details["rounds"] = rounds;
                outcome.StopReason = _progress.StopReason;
                Record(outcome);
                return false;
            }

            untilMet = step.Until is { } until && IsMet(until);
        }

        outcome.Details["rounds"] = rounds;
        if (step.Until is not null)
        {
            outcome.Details["untilMet"] = untilMet;
        }

        Record(outcome);
        return true;
    }

    private bool IsMet(AiScriptCondition condition)
    {
        if (condition.Scene is not null || condition.Prompt is not null)
        {
            var state = _game.ReadState();
            if ((condition.Scene is { } scene && state.Scene != scene)
                || (condition.Prompt is { } prompt && (state.InteractPrompt is not { } shown || !shown.Contains(prompt, StringComparison.OrdinalIgnoreCase))))
            {
                return false;
            }
        }

        if (condition.Text is not { } text)
        {
            return true;
        }

        var area = condition.Region is { } r ? new FrameArea(r[0], r[1], r[2], r[3]) : FrameArea.Full;
        return _game.ReadTexts().Any(x => x.Text.Contains(text, StringComparison.OrdinalIgnoreCase)
                                          && (x.Left + x.Right) / 2 is var cx && cx >= area.Left && cx <= area.Right
                                          && (x.Top + x.Bottom) / 2 is var cy && cy >= area.Top && cy <= area.Bottom);
    }

    private void Record(GameActionOutcome outcome)
    {
        outcome.ShowWarnings();
        outcome.Details["completed"] = outcome.StopReason is null;
        if (outcome.StopReason is { } reason)
        {
            outcome.Details["stopReason"] = reason;
        }

        _progress.AddStep(outcome.Details);
    }
}
