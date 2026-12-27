using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Simulator.Extensions;
using BetterGenshinImpact.GameTask.Observation;

namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>
/// 推进一段对话直到回到大世界，出现选项时按给定的文字选。
/// 选项用点击，和直接点界面一样检查会不会消耗资源
/// </summary>
internal sealed class TalkActions(IActionGame game, UiActions ui)
{
    /// <summary>停在选项上时，结果里放屏幕上各个选项文字的那一项。只有这种停法才有</summary>
    internal const string OptionsKey = "options";

    /// <summary>没有给时长时，一段对话最多多久</summary>
    private const double DefaultSeconds = 300;

    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(400);

    /// <summary>每句多等一会儿，免得对话刚结束又和同一个人说话</summary>
    private static readonly TimeSpan LineInterval = TimeSpan.FromSeconds(1);

    /// <summary>对话中途打开的界面停留这么久，就不是一闪而过的</summary>
    private static readonly TimeSpan MenuPatience = TimeSpan.FromSeconds(5);

    /// <summary>认作要选的那一项最少要多像。短的要占长的七成，或十个字里最多认错三个</summary>
    internal const double MinSimilarity = 0.7;

    /// <summary>最像的和第二像的差不到这么多，就算分不清</summary>
    private const double AmbiguousGap = 0.05;

    /// <summary>点了没反应时，同一项最多再点几次</summary>
    private const int MaxRetries = 2;

    /// <summary>有选项却连着这么多次一项都没认出来就停下。每次都要认整张画面，画面不动时再认也一样</summary>
    internal const int MaxBlankReads = 10;

    internal async Task TalkAsync(GameAction action, ActionGuard guard, GameActionOutcome outcome)
    {
        var pending = (action.Choices ?? []).ToList();
        var picked = new List<string>();
        var retries = new StrongBox<int>();
        outcome.Details["picked"] = picked;
        var clock = Stopwatch.StartNew();
        TimeSpan? menuSince = null;
        int playing = 0, blanks = 0;
        while (clock.Elapsed < action.SecondsOr(DefaultSeconds))
        {
            var state = game.ReadState();
            playing = state.Scene.IsPlaying() ? playing + 1 : 0;
            // 认不出的多半是过场动画，接着等
            menuSince = playing > 0 || state.Scene is FrameScenes.Dialog or FrameScenes.Unknown or FrameScenes.Loading ? null : menuSince ?? clock.Elapsed;
            if (playing >= 2)
            {
                return;
            }

            if (clock.Elapsed - menuSince > MenuPatience)
            {
                outcome.Fail("对话中途打开了一个界面，可能要提交道具或做选择。处理好并关掉它，再从这一步接着跑。");
                return;
            }

            if (state.Scene != FrameScenes.Dialog)
            {
                blanks = 0;
                await guard.DelayAsync(PollInterval).ConfigureAwait(false);
            }
            else if (state.InteractPrompt is null)
            {
                blanks = 0;
                await guard.PressAsync(game.RequireKey(GIActions.PickUpOrInteract), ActionTools.TapDuration).ConfigureAwait(false);
                await guard.DelayAsync(LineInterval).ConfigureAwait(false);
            }
            else
            {
                // 选项是一条条滑进来的，等它们停稳
                await guard.DelayAsync(PollInterval).ConfigureAwait(false);
                var options = DialogOptions.Find(game.ReadTexts());
                blanks = options.Count == 0 ? blanks + 1 : 0;
                if (blanks >= MaxBlankReads)
                {
                    AddAdvice(outcome);
                    outcome.Fail("画面上有选项，但一直认不出上面的文字，已停下，一项都没有点。");
                    return;
                }

                if (options.Count > 0 && !await ChooseAsync(options, pending, picked, retries, guard, outcome).ConfigureAwait(false))
                {
                    return;
                }
            }
        }

        outcome.Fail("对话太久没有结束，已停下。");
    }

    /// <summary>选了一项为 true；选项里没有要选的、或分不清是哪一项时停下，返回 false</summary>
    private async Task<bool> ChooseAsync(IReadOnlyList<ScreenText> options, List<string> pending, List<string> picked, StrongBox<int> retries,
        ActionGuard guard, GameActionOutcome outcome)
    {
        var (index, found) = FindChoice(pending, options);
        ScreenText option;
        if (found is { } match)
        {
            // 前面没出现过的多半是对话变了，不再等它们
            option = match;
            pending.RemoveRange(0, index + 1);
        }
        else if (index < 0 && pending.Count == 0 && options.Count == 1)
        {
            // 只有一项，不是分支，选它不会走错
            option = options[0];
        }
        else
        {
            // 猜错了可能走进别的剧情分支，还会接着跑后面的步骤，所以停下交给 AI，由它看过画面再定
            var shown = string.Join("、", options.Select(x => $"“{x.Text}”"));
            outcome.Details[OptionsKey] = options.Select(x => x.Text).ToList();
            AddAdvice(outcome);
            outcome.Fail(index >= 0
                ? $"选项里有不止一项像要选的“{pending[index]}”（{shown}），分不清是哪一项，已停下，一项都没有点。"
                : pending.Count > 0
                    ? $"选项里没有要选的“{pending[0]}”，现在是 {shown}，已停下，一项都没有点，免得走错剧情。"
                    : $"出现了没安排的选项 {shown}，已停下，一项都没有点，免得走错剧情。");
            return false;
        }

        // 上一次点了没反应、这次再点同一项的，不重复记
        if (retries.Value == 0 || picked.LastOrDefault() != option.Text)
        {
            picked.Add(option.Text);
        }

        var click = new GameActionOutcome();
        await ui.ClickUiAsync((option.Left + option.Right) / 2, (option.Top + option.Bottom) / 2, guard, click).ConfigureAwait(false);
        // 点了画面没变，多半没点上，选项还在。下一轮再点同一项，不能当作已经选过
        if (click.Details.GetValueOrDefault("changed") is false && retries.Value < MaxRetries)
        {
            retries.Value++;
            // 只有一项、没安排要选的，不塞进去：这一下要是其实点上了，会以为下一句里找不到它而停下。选项还在时，下一轮照样会点
            if (found is not null)
            {
                pending.Insert(0, option.Text);
            }
        }
        else
        {
            retries.Value = 0;
        }

        return true;
    }

    private void AddAdvice(GameActionOutcome outcome)
    {
        outcome.Details["attended"] = game.IsAttended;
        outcome.Details["advice"] = GetAdvice(game.IsAttended);
    }

    /// <summary>停在选项上时告诉 AI 接着怎么做。能不能问用户由有人值守的开关决定</summary>
    internal static string GetAdvice(bool isAttended) =>
        (isAttended
            ? "现在是有人值守：先看画面，对照脚本里这一步和前后的步骤；还拿不准就问用户该选哪一项。"
            : "现在是无人值守：不要问用户，拿不准就自己查。看画面，对照脚本里这一步和前后的步骤，再查这个任务的剧情资料，弄清楚该选哪一项，不要乱猜。")
        + "定下来后用 click_ui 点那一项，再从 resumeFrom 那一步接着跑；对话已经结束也一样，这一步会直接通过。";

    /// <summary>
    /// 在选项里找要选的。按顺序看还没选的，第一个对得上的就是。
    /// 返回它在 <paramref name="pending"/> 里的位置和对上的选项；都对不上时位置为 -1；
    /// 有两项一样像、分不清时选项为 null
    /// </summary>
    internal static (int Index, ScreenText? Option) FindChoice(IReadOnlyList<string> pending, IReadOnlyList<ScreenText> options)
    {
        for (var i = 0; i < pending.Count; i++)
        {
            var wanted = Key(pending[i]);
            if (wanted.Length == 0)
            {
                continue;
            }

            var scored = options
                .Select(x => (Option: x, Score: Similarity(wanted, Key(x.Text))))
                .Where(x => x.Score >= MinSimilarity)
                .OrderByDescending(x => x.Score)
                .ToList();
            if (scored.Count == 0)
            {
                continue;
            }

            if (scored.Count > 1 && scored[0].Score - scored[1].Score < AmbiguousGap)
            {
                return (i, null);
            }

            return (i, scored[0].Option);
        }

        return (-1, null);
    }

    /// <summary>
    /// 两段文字有多像，0–1。一段包含另一段时看短的占长的多少，免得认出一两个字就对上；
    /// 否则看要改几个字（识字偶尔认错一个字）
    /// </summary>
    internal static double Similarity(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0)
        {
            return 0;
        }

        if (a == b)
        {
            return 1;
        }

        var (shorter, longer) = a.Length <= b.Length ? (a, b) : (b, a);
        var contained = longer.Contains(shorter) ? (double)shorter.Length / longer.Length : 0;
        return Math.Max(contained, 1 - (double)Distance(a, b) / longer.Length);
    }

    /// <summary>编辑距离：一个字一个字地增、删、改，最少几步</summary>
    private static int Distance(string a, string b)
    {
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++)
        {
            previous[j] = j;
        }

        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                current[j] = Math.Min(Math.Min(current[j - 1], previous[j]) + 1, previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            }

            (previous, current) = (current, previous);
        }

        return previous[b.Length];
    }

    /// <summary>
    /// 拿来比的文字。标点常认错，只比文字；只有标点的（例如“……”）识字时点数会变，统一当成同一个记号，
    /// 只和同样只有标点的选项对得上
    /// </summary>
    private static string Key(string text) => Simplify(text) is { Length: > 0 } simple ? simple : string.IsNullOrWhiteSpace(text) ? "" : PunctuationOnly;

    /// <summary>只有标点的选项。不是字母或数字，不会和真的文字撞上</summary>
    private const string PunctuationOnly = "…";

    /// <summary>标点常认错，只比文字</summary>
    private static string Simplify(string text) => string.Concat(text.Where(char.IsLetterOrDigit)).ToLowerInvariant();
}
