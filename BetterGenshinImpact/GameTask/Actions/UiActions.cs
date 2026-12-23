using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Simulator.Extensions;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.GameTask.Observation;
using Vanara.PInvoke;

namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>
/// 交互，以及点击、滚动、打开和关闭界面
/// </summary>
internal sealed class UiActions(IActionGame game)
{
    /// <summary>允许打开的界面。不含祈愿、商城、纪行、多人游戏和聊天</summary>
    internal static readonly IReadOnlyDictionary<string, GIActions> Menus = new Dictionary<string, GIActions>
    {
        ["map"] = GIActions.OpenMap,
        ["paimon"] = GIActions.OpenPaimonMenu,
        ["inventory"] = GIActions.OpenInventory,
        ["character"] = GIActions.OpenCharacterScreen,
        ["quest"] = GIActions.OpenQuestMenu,
        ["handbook"] = GIActions.OpenAdventurerHandbook
    };

    /// <summary>没有指定时滚动的格数</summary>
    private const int DefaultScrollClicks = 5;

    /// <summary>相邻两格滚动的间隔，与自动秘境翻列表时相近</summary>
    private static readonly TimeSpan ScrollInterval = TimeSpan.FromMilliseconds(70);

    /// <summary>在大世界切换交互提示时，相邻两格的间隔。太快会漏掉，与 ChooseFOptionTask 一致</summary>
    private static readonly TimeSpan PromptScrollInterval = TimeSpan.FromMilliseconds(120);

    private static readonly TimeSpan SceneReadInterval = TimeSpan.FromMilliseconds(200);

    /// <summary>界面类别没变，或一直认不出时，至少看这么多次（约 2 秒）</summary>
    private const int MinSceneReads = 10;

    /// <summary>过渡画面最多看这么多次（约 4 秒）</summary>
    private const int MaxSceneReads = 20;

    internal async Task InteractAsync(FrameState before, ActionGuard guard, GameActionOutcome outcome)
    {
        outcome.Details["prompt"] = before.InteractPrompt;
        var beforeImage = game.ReadThumbnail();
        var isPlaying = before.Scene.IsPlaying();
        var isMoving = false;
        if (isPlaying)
        {
            // 先看画面自己会不会动，按完才分得清是不是交互引起的
            await guard.DelayAsync(TimeSpan.FromMilliseconds(150)).ConfigureAwait(false);
            var image = game.ReadThumbnail();
            isMoving = ActionTools.IsDifferent(beforeImage, image);
            beforeImage = image;
            // 看的这一会儿里可能弹出窗口
            if (!ClickSafety.IsPlaying(game, before))
            {
                await ClickSafety.EnsureKeyAllowedAsync(game, guard).ConfigureAwait(false);
            }
        }

        await guard.PressAsync(game.RequireKey(GIActions.PickUpOrInteract), ActionTools.TapDuration).ConfigureAwait(false);

        var after = before;
        var changed = false;
        var isImageChanged = false;
        for (var i = 0; i < 6 && !changed; i++)
        {
            await guard.DelayAsync(TimeSpan.FromMilliseconds(200)).ConfigureAwait(false);
            after = game.ReadState();
            changed = after.Scene != before.Scene || IsPromptChanged(before, after);
            // 拾取的动作和提示一闪而过，所以每次都看
            isImageChanged |= isPlaying && !changed && ActionTools.IsDifferent(beforeImage, game.ReadThumbnail());
        }

        outcome.Details["promptAfter"] = after.InteractPrompt;
        // 对话推进一句时，界面类别和提示都不变，只能比较画面
        isImageChanged |= before.Scene == FrameScenes.Dialog && ActionTools.IsDifferent(beforeImage, game.ReadThumbnail());
        // 画面本来就在动时，变化说明不了什么，如实说看不出
        outcome.Details["changed"] = !changed && isImageChanged && isMoving ? null : changed || isImageChanged;
    }

    internal async Task ClickUiAsync(int x, int y, ActionGuard guard, GameActionOutcome outcome)
    {
        await game.PointAtAsync(x, y, guard).ConfigureAwait(false);
        // 光标移上去按钮可能变亮，所以移好之后再取对比用的画面。隔半秒再取一张，
        // 两张合起来就是画面自己会变的范围：雾在飘、特效在闪、棋子在动都在里面。
        // 点完 0.5 秒和 1 秒各看一次，两次都在的才算：点击的波纹、一闪而过的烟雾不算
        var first = game.ReadDetailThumbnail();
        await guard.DelayAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false);
        // 到按下前才查文字，免得查完以后又弹出别的窗口。查的这一会儿里画面大变了，就再查一次
        await ClickSafety.EnsureAllowedAsync(game, x, y, guard).ConfigureAwait(false);
        var before = game.ReadDetailThumbnail();
        if (ActionTools.IsDifferent(first, before))
        {
            await ClickSafety.EnsureAllowedAsync(game, x, y, guard).ConfigureAwait(false);
        }

        await guard.PressAsync(User32.VK.VK_LBUTTON, ActionTools.TapDuration).ConfigureAwait(false);
        await guard.DelayAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false);
        var middle = game.ReadDetailThumbnail();
        await guard.DelayAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false);
        var after = game.ReadDetailThumbnail();
        outcome.Details["changed"] = ActionTools.HasNewChange(first, before, middle, after);
        if (LabMode.IsEnabled)
        {
            SaveForLab(x, y, first, before, middle, after);
        }
    }

    /// <summary>隔离模式下存下判定用的四张灰度图，拿实机画面调判定。存不了就算了，不影响点击</summary>
    private static void SaveForLab(int x, int y, params byte[][] images)
    {
        try
        {
            var folder = Global.Absolute(@"log\lab\click_ui");
            Directory.CreateDirectory(folder);
            var name = Path.Combine(folder, $"{DateTime.Now:yyyyMMdd_HHmmss_fff}_{x}_{y}");
            string[] parts = ["first", "before", "middle", "after"];
            for (var i = 0; i < images.Length; i++)
            {
                var header = Encoding.ASCII.GetBytes($"P5\n{ActionTools.DetailWidth} {images[i].Length / ActionTools.DetailWidth}\n255\n");
                File.WriteAllBytes($"{name}_{parts[i]}.pgm", [.. header, .. images[i]]);
            }
        }
        catch (Exception)
        {
        }
    }

    /// <summary>滚动只翻动列表或缩放地图，不会确认任何操作，所以不查敏感文字</summary>
    internal async Task ScrollAsync(GameAction action, FrameState state, ActionGuard guard, GameActionOutcome outcome)
    {
        if (state.Scene.IsPlaying())
        {
            await SwitchPromptAsync(action, state, guard, outcome).ConfigureAwait(false);
            return;
        }

        await game.PointAtAsync(action.X!.Value, action.Y!.Value, guard).ConfigureAwait(false);

        // 光标移上去可能让条目变亮，所以移好之后再取对比用的画面
        var before = game.ReadThumbnail();
        var step = action.Direction == "up" ? 1 : -1;
        for (var i = 0; i < (action.Clicks ?? DefaultScrollClicks); i++)
        {
            // 逐格发送，中途被停止时不会再滚
            guard.Send(() => game.Scroll(step));
            await guard.DelayAsync(ScrollInterval).ConfigureAwait(false);
        }

        await guard.DelayAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false);
        outcome.Details["changed"] = ActionTools.IsDifferent(before, game.ReadThumbnail());
    }

    /// <summary>
    /// 操控角色时，滚轮在并列的交互提示之间切换。这时鼠标被游戏锁住，移不动光标，也不需要移
    /// </summary>
    private async Task SwitchPromptAsync(GameAction action, FrameState before, ActionGuard guard, GameActionOutcome outcome)
    {
        var step = action.Direction == "up" ? 1 : -1;
        for (var i = 0; i < (action.Clicks ?? 1); i++)
        {
            guard.Send(() => game.Scroll(step));
            await guard.DelayAsync(PromptScrollInterval).ConfigureAwait(false);
        }

        await guard.DelayAsync(TimeSpan.FromMilliseconds(200)).ConfigureAwait(false);
        var after = game.ReadState();
        outcome.Details["prompt"] = before.InteractPrompt;
        outcome.Details["promptAfter"] = after.InteractPrompt;
        outcome.Details["changed"] = IsPromptChanged(before, after);
    }

    /// <summary>
    /// 选中的提示变了没有。两株相同的植物采走一株、在两条相同的提示之间切换时文字不变，但交互键会挪半行以上（约 35）
    /// </summary>
    private static bool IsPromptChanged(FrameState before, FrameState after) =>
        after.InteractPrompt != before.InteractPrompt || Math.Abs((after.InteractPromptY ?? 0) - (before.InteractPromptY ?? 0)) > 15;

    /// <summary>按一个会切换界面的键，等界面变化并稳定下来，免得截到过渡画面</summary>
    internal async Task ChangeSceneAsync(User32.VK key, FrameState before, ActionGuard guard, GameActionOutcome outcome)
    {
        var beforeImage = game.ReadThumbnail();
        await guard.PressAsync(key, ActionTools.TapDuration).ConfigureAwait(false);
        var scene = before.Scene;
        var image = beforeImage;
        for (var i = 1; i <= MaxSceneReads; i++)
        {
            await guard.DelayAsync(SceneReadInterval).ConfigureAwait(false);
            var (lastScene, lastImage) = (scene, image);
            scene = game.ReadState().Scene;
            image = game.ReadThumbnail();
            var isNewScene = scene != before.Scene && scene != FrameScenes.Unknown;
            // 有的界面一直认不出，从菜单返回上一级时类别也不变，这两种看画面停了没有
            if (isNewScene ? scene == lastScene : i >= MinSceneReads && !ActionTools.IsDifferent(lastImage, image))
            {
                break;
            }
        }

        outcome.Details["changed"] = scene != before.Scene || ActionTools.IsDifferent(beforeImage, image);
    }
}
