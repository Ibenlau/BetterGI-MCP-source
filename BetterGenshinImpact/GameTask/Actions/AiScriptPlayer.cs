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
/// 这里只多出后台按住、按时刻开始、等画面、重复、截图，以及脚本包的识别图、自定义指令和交接。
/// 全程共用一个看护：急停、失焦、取消、超时都会停下整个脚本并抬起所有键
/// </summary>
internal sealed class AiScriptPlayer
{
    /// <summary>一个脚本最长运行多久</summary>
    internal static readonly TimeSpan MaxDuration = TimeSpan.FromMinutes(10);

    /// <summary>带路线的脚本最长运行多久</summary>
    internal static readonly TimeSpan MaxPathDuration = TimeSpan.FromMinutes(60);

    /// <summary>点识别图之前，最多等它出现多久</summary>
    private static readonly TimeSpan ImageWait = TimeSpan.FromSeconds(3);

    /// <summary>没有指定时，识别图要多像才算找到。与 BetterGI 自己的识别相同</summary>
    private const double DefaultThreshold = 0.8;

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
    private readonly AiScriptAssets _assets;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly HashSet<User32.VK> _background = [];

    /// <summary>从中间开始时，跳过的步骤在计划里占多少时间</summary>
    private TimeSpan _skipped;

    /// <param name="game">游戏输入和画面</param>
    /// <param name="guard">整个脚本共用的看护</param>
    /// <param name="perform">执行一个普通动作，与直接调用动作时相同</param>
    /// <param name="progress">进度和结果</param>
    /// <param name="assets">脚本包附带的内容</param>
    internal AiScriptPlayer(IActionGame game, ActionGuard guard, Func<GameAction, FrameState, ActionGuard, GameActionOutcome, Task> perform,
        AiScriptProgress progress, AiScriptAssets assets)
    {
        _game = game;
        _guard = guard;
        _perform = perform;
        _progress = progress;
        _assets = assets;
    }

    /// <summary>这些步骤最长可以运行多久。跑路线比单纯的动作久得多</summary>
    internal static TimeSpan GetMaxDuration(IReadOnlyList<GameAction> steps)
    {
        return HasPath(steps) ? MaxPathDuration : MaxDuration;

        static bool HasPath(IEnumerable<GameAction> steps) =>
            steps.Any(x => x.Kind == GameActionKinds.Path || HasPath(x.Steps ?? []) || HasPath(x.Expanded ?? []));
    }

    /// <summary>从某一步做到最后，或中途停下。看护停下时抛出 <see cref="OperationCanceledException"/></summary>
    internal async Task RunAsync(IReadOnlyList<GameAction> steps, int fromStep)
    {
        try
        {
            // 从中间接着跑时，后面的时刻以第一个写了 at 的步骤为准，不再等前面的时间
            _skipped = TimeSpan.FromSeconds(fromStep > 1 ? steps.Skip(fromStep - 1).FirstOrDefault(x => x.At is not null)?.At ?? 0 : 0);
            for (var i = fromStep - 1; i < steps.Count; i++)
            {
                _progress.ResumeFrom = i + 1;
                if (await RunStepAsync(steps[i], $"{i + 1}").ConfigureAwait(false))
                {
                    continue;
                }

                if (_progress.StopReason == ActionStopReasons.Handoff)
                {
                    _progress.ResumeFrom = i + 1 < steps.Count ? i + 2 : null;
                }

                return;
            }

            _progress.ResumeFrom = null;
            _progress.Completed = true;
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
            var wait = TimeSpan.FromSeconds(at) - _skipped - _clock.Elapsed;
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

            if (step.Kind == GameActionKinds.Call)
            {
                result["command"] = step.Command;
                var isDone = await RunStepsAsync(step.Expanded!, $"{id}.").ConfigureAwait(false);
                outcome.StopReason = isDone ? null : _progress.StopReason;
                Record(outcome);
                return isDone;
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
                if (step.Key is { } name)
                {
                    var key = _game.RequireKey(HoldKeys[name]);
                    _guard.Release(key);
                    _background.Remove(key);
                }
                else
                {
                    ReleaseBackground();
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

            case GameActionKinds.Handoff:
                outcome.Details["message"] = step.Message;
                outcome.StopReason = ActionStopReasons.Handoff;
                break;

            case GameActionKinds.ClickUi when step.Image is not null:
                await ClickImageAsync(step, outcome).ConfigureAwait(false);
                break;

            case GameActionKinds.Path or GameActionKinds.Teleport or GameActionKinds.Fight:
                // BetterGI 自己的流程要从没有按键的状态开始
                ReleaseBackground();
                if (step.File is { } file)
                {
                    outcome.Details["file"] = file;
                    step = step with { File = _assets.Paths[file] };
                }

                await _perform(step, _game.ReadState(), _guard, outcome).ConfigureAwait(false);
                break;

            default:
                await _perform(step, _game.ReadState(), _guard, outcome).ConfigureAwait(false);
                // 普通动作附带的图不留，要看画面用 snap
                outcome.Images.Clear();
                break;
        }
    }

    /// <summary>找到识别图再点它的正中。点击本身和给坐标时完全一样，照样检查</summary>
    private async Task ClickImageAsync(GameAction step, GameActionOutcome outcome)
    {
        var match = default(ImageMatch);
        var isFound = await _game.WaitUntilAsync(() => IsShown(step.Image!, step.Region, step.Threshold, out match), ImageWait, _guard).ConfigureAwait(false);
        outcome.Details["score"] = match.Score;
        if (!isFound)
        {
            outcome.Fail($"画面上没有找到识别图“{step.Image}”，最像的一处是 {match.Score}，要求 {step.Threshold ?? DefaultThreshold}，没有点击。");
            return;
        }

        var (x, y) = ((int)Math.Round(match.X), (int)Math.Round(match.Y));
        outcome.Details["x"] = x;
        outcome.Details["y"] = y;
        await _perform(step with { X = x, Y = y }, _game.ReadState(), _guard, outcome).ConfigureAwait(false);
    }

    private void ReleaseBackground()
    {
        foreach (var key in _background)
        {
            _guard.Release(key);
        }

        _background.Clear();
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

        if (condition.Image is { } image && !IsShown(image, condition.Region, condition.Threshold, out _))
        {
            return false;
        }

        if (condition.Text is not { } text)
        {
            return true;
        }

        var area = ToArea(condition.Region);
        return _game.ReadTexts().Any(x => x.Text.Contains(text, StringComparison.OrdinalIgnoreCase)
                                          && (x.Left + x.Right) / 2 is var cx && cx >= area.Left && cx <= area.Right
                                          && (x.Top + x.Bottom) / 2 is var cy && cy >= area.Top && cy <= area.Bottom);
    }

    private bool IsShown(string image, int[]? region, double? threshold, out ImageMatch match)
    {
        match = _game.FindImage(_assets.Images[image], ToArea(region));
        return match.Score >= (threshold ?? DefaultThreshold);
    }

    private static FrameArea ToArea(int[]? region) => region is { } r ? new FrameArea(r[0], r[1], r[2], r[3]) : FrameArea.Full;

    private void Record(GameActionOutcome outcome)
    {
        outcome.ShowWarnings();
        outcome.Details["completed"] = outcome.StopReason is null or ActionStopReasons.Handoff;
        if (outcome.StopReason is { } reason)
        {
            outcome.Details["stopReason"] = reason;
        }

        _progress.AddStep(outcome.Details);
    }
}
