using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Observation;
using Vanara.PInvoke;
using static BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests.ActionTestHelper;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests;

/// <summary>对话里按文字选选项：对不上、分不清时停下，不再默认点最后一项</summary>
public class TalkActionsTests
{
    /// <summary>右侧一列选项，从上往下排</summary>
    private static ScreenText[] Options(params string[] texts) =>
        texts.Select((text, i) => new ScreenText(text, 700, 400 + i * 69, 940, 440 + i * 69)).ToArray();

    private static FakeActionGame Talking(params string[] options)
    {
        var game = new FakeActionGame { State = () => new FrameState { Scene = FrameScenes.Dialog, InteractPrompt = "选项" } };
        game.Texts.AddRange(Options(options));
        return game;
    }

    private static GameAction Talk(params string[] choices) =>
        new() { Kind = GameActionKinds.Talk, Choices = choices.Length > 0 ? choices : null, Seconds = 5 };

    [Theory]
    [InlineData("我想打听消息", "我想打听消息。")] // 标点不同
    [InlineData("我来帮忙吧", "我来帮忙")] // 识字少认一个字
    [InlineData("我来帮忙吧", "我來帮忙吧")] // 认错一个字
    [InlineData("Sure, I'll help you.", "Sure, I'll help")]
    public void FindChoice_ShouldMatchCloseText(string wanted, string shown)
    {
        var (index, option) = TalkActions.FindChoice([wanted], Options("再见。", shown));

        Assert.Equal(0, index);
        Assert.Equal(shown, option?.Text);
    }

    [Theory]
    [InlineData("好的", "好的，我知道了")] // 只是开头一样的另一项
    [InlineData("好的，走吧", "好")] // 只认出一个字
    [InlineData("嗯", "嗯……让我想想")]
    [InlineData("Sure", "Sure, I'll help you")]
    public void FindChoice_ShouldNotMatchOnAFewCharacters(string wanted, string shown)
    {
        var (index, option) = TalkActions.FindChoice([wanted], Options(shown, "再见。"));

        Assert.Equal(-1, index);
        Assert.Null(option);
    }

    [Fact]
    public void FindChoice_ShouldReportTwoEqualOptionsAsAmbiguous()
    {
        var (index, option) = TalkActions.FindChoice(["……"], Options("……", "……", "再见。"));

        Assert.Equal(0, index);
        Assert.Null(option);
    }

    [Fact]
    public void FindChoice_ShouldMatchPunctuationOnlyOption_EvenWhenDotsAreReadDifferently()
    {
        var (index, option) = TalkActions.FindChoice(["……"], Options("我想四处看看", "...", "再见。"));

        Assert.Equal(0, index);
        Assert.Equal("...", option?.Text);
    }

    [Fact]
    public void FindChoice_ShouldSkipChoicesThatDidNotAppear()
    {
        var (index, option) = TalkActions.FindChoice(["没出现的那句", "再见。"], Options("打听消息", "再见"));

        Assert.Equal(1, index);
        Assert.Equal("再见", option?.Text);
    }

    [Fact]
    public async Task Talk_ShouldStopWithoutClicking_WhenChoiceIsMissing()
    {
        var game = Talking("我想四处看看", "再见。");

        var outcome = await Run(game, Talk("我想打听消息"));

        Assert.Equal(ActionStopReasons.Failed, outcome.StopReason);
        Assert.DoesNotContain(User32.VK.VK_LBUTTON, game.Pressed);
        Assert.Equal(["我想四处看看", "再见。"], (List<string>)outcome.Details["options"]!);
        Assert.Contains("我想打听消息", (string)outcome.Details["problem"]!);
    }

    [Fact]
    public async Task Talk_ShouldStop_WhenUnplannedBranchAppears()
    {
        var game = Talking("我想四处看看", "再见。");

        var outcome = await Run(game, Talk());

        Assert.Equal(ActionStopReasons.Failed, outcome.StopReason);
        Assert.DoesNotContain(User32.VK.VK_LBUTTON, game.Pressed);
    }

    [Fact]
    public async Task Talk_ShouldStop_WhenTwoOptionsLookTheSame()
    {
        var game = Talking("……", "……");

        var outcome = await Run(game, Talk("……"));

        Assert.Equal(ActionStopReasons.Failed, outcome.StopReason);
        Assert.DoesNotContain(User32.VK.VK_LBUTTON, game.Pressed);
    }

    [Fact]
    public async Task Talk_ShouldPickTheOnlyOption_WhenNothingIsPlanned()
    {
        var game = Talking("……");
        var isTalking = true;
        game.State = () => isTalking ? new FrameState { Scene = FrameScenes.Dialog, InteractPrompt = "选项" } : FakeActionGame.World();
        game.KeyPressed = key => isTalking &= key != User32.VK.VK_LBUTTON;

        var outcome = await Run(game, Talk());

        Assert.True(outcome.Completed, outcome.Details.GetValueOrDefault("problem") as string);
        Assert.Equal(["……"], (List<string>)outcome.Details["picked"]!);
    }

    [Fact]
    public async Task Talk_ShouldPickTheMatchingOption()
    {
        var game = Talking("我想四处看看", "我想打听消息。", "再见。");
        var isTalking = true;
        game.State = () => isTalking ? new FrameState { Scene = FrameScenes.Dialog, InteractPrompt = "选项" } : FakeActionGame.World();
        game.KeyPressed = key => isTalking &= key != User32.VK.VK_LBUTTON;

        var outcome = await Run(game, Talk("我想打听消息"));

        Assert.True(outcome.Completed, outcome.Details.GetValueOrDefault("problem") as string);
        Assert.Equal(["我想打听消息。"], (List<string>)outcome.Details["picked"]!);
        // 点的是第二项的中间
        Assert.Equal((820, 489), game.Cursor!.Value);
    }

    /// <summary>第一下没点上、选项还在时，再点同一项；不能当成选过了，去点别的或停下</summary>
    [Fact]
    public async Task Talk_ShouldClickTheSameOptionAgain_WhenFirstClickDoesNothing()
    {
        var game = Talking("我想四处看看", "我想打听消息。", "再见。");
        List<(int X, int Y)> clicks = [];
        game.State = () => clicks.Count < 2 ? new FrameState { Scene = FrameScenes.Dialog, InteractPrompt = "选项" } : FakeActionGame.World();
        game.KeyPressed = key =>
        {
            if (key == User32.VK.VK_LBUTTON)
            {
                clicks.Add(game.Cursor!.Value);
            }
        };

        var outcome = await Run(game, Talk("我想打听消息") with { Seconds = 15 });

        Assert.True(outcome.Completed, outcome.Details.GetValueOrDefault("problem") as string);
        Assert.Equal([(820, 489), (820, 489)], clicks);
        Assert.Equal(["我想打听消息。"], (List<string>)outcome.Details["picked"]!);
    }

    /// <summary>只有一项时，其实点上了、画面看着却没变：下一句换成别的也接着选，不能拿上一句的文字去找</summary>
    [Fact]
    public async Task Talk_ShouldGoOn_WhenTheOnlyOptionChangesAfterClick()
    {
        var game = Talking("你是谁？");
        var clicks = 0;
        game.State = () => clicks < 2 ? new FrameState { Scene = FrameScenes.Dialog, InteractPrompt = "选项" } : FakeActionGame.World();
        game.KeyPressed = key =>
        {
            if (key == User32.VK.VK_LBUTTON && ++clicks == 1)
            {
                game.Texts.RemoveAt(game.Texts.Count - 1);
                game.Texts.AddRange(Options("原来如此。"));
            }
        };

        var outcome = await Run(game, Talk() with { Seconds = 15 });

        Assert.True(outcome.Completed, outcome.Details.GetValueOrDefault("problem") as string);
        Assert.Equal(["你是谁？", "原来如此。"], (List<string>)outcome.Details["picked"]!);
    }

    /// <summary>有选项却一直认不出来时，早点停下交给 AI，不能一遍遍认整张画面直到时间用完</summary>
    [Fact]
    public async Task Talk_ShouldStopWithoutClicking_WhenOptionsStayUnreadable()
    {
        var game = Talking();

        var outcome = await Run(game, Talk() with { Seconds = 15 });

        Assert.Equal(ActionStopReasons.Failed, outcome.StopReason);
        Assert.Contains("认不出", (string)outcome.Details["problem"]!);
        Assert.Equal(TalkActions.MaxBlankReads, game.TextAreas.Count);
        Assert.DoesNotContain(User32.VK.VK_LBUTTON, game.Pressed);
        Assert.Equal(TalkActions.GetAdvice(false), outcome.Details["advice"]);
    }

    [Fact]
    public async Task Talk_ShouldPick_WhenOptionsBecomeReadableLater()
    {
        var game = Talking();
        var isTalking = true;
        game.State = () => isTalking ? new FrameState { Scene = FrameScenes.Dialog, InteractPrompt = "选项" } : FakeActionGame.World();
        game.KeyPressed = key => isTalking &= key != User32.VK.VK_LBUTTON;
        game.TextsRead = () =>
        {
            if (game.TextAreas.Count == 3)
            {
                game.Texts.AddRange(Options("好的。"));
            }
        };

        var outcome = await Run(game, Talk());

        Assert.True(outcome.Completed, outcome.Details.GetValueOrDefault("problem") as string);
        Assert.Equal(["好的。"], (List<string>)outcome.Details["picked"]!);
    }
}
