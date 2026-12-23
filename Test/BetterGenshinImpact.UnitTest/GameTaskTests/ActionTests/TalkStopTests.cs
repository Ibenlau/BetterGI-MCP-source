using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Observation;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests;

/// <summary>回放停在对话选项上时，AI 拿到的结果要写全，也要知道能不能问用户</summary>
public class TalkStopTests
{
    private static FakeActionGame Talking(bool isAttended, params string[] options)
    {
        var game = new FakeActionGame
        {
            IsAttended = isAttended,
            State = () => new FrameState { Scene = FrameScenes.Dialog, InteractPrompt = "选项" }
        };
        game.Texts.AddRange(options.Select((text, i) => new ScreenText(text, 700, 400 + i * 69, 940, 440 + i * 69)));
        return game;
    }

    private static GameAction Talk(params string[] choices) =>
        new() { Kind = GameActionKinds.Talk, Choices = choices.Length > 0 ? choices : null, Seconds = 5 };

    private static async Task<AiScriptProgress> RunScript(FakeActionGame game, params GameAction[] steps)
    {
        var progress = new AiScriptProgress();
        await new GameActionExecutor(game).RunScriptAsync(steps, progress);
        return progress;
    }

    /// <summary>三种停法：没有要选的、两项分不清、没写要选什么。都要带上步骤、原因和屏幕上的选项</summary>
    [Theory]
    [InlineData("我想买点东西", "借用工作台", "再见")]
    [InlineData("……", "……", "……")]
    [InlineData(null, "借用工作台", "再见")]
    public async Task EveryChoiceStop_ShouldTellStepReasonAndOptions(string? choice, string first, string second)
    {
        string[] options = [first, second];
        var progress = await RunScript(Talking(false, options), new GameAction { Kind = "wait", Seconds = 0.05 }, choice is null ? Talk() : Talk(choice));

        Assert.Equal((false, ActionStopReasons.Failed, 2), (progress.Completed, progress.StopReason, progress.ResumeFrom));
        var result = progress.GetSteps().Steps[^1];
        Assert.Equal("2", result["step"]);
        Assert.Equal(options, (List<string>)result["options"]!);
        Assert.Equal(("2", GameActionKinds.Talk, (string)result["problem"]!), (progress.Stop!.Step, progress.Stop.Kind, progress.Stop.Problem));
        Assert.Equal(options, progress.Stop.Options);
        Assert.All(options, x => Assert.Contains(x, progress.Stop.Problem));
    }

    [Theory]
    [InlineData(false, "不要问用户")]
    [InlineData(true, "就问用户")]
    public async Task Advice_ShouldFollowAttendance(bool isAttended, string expected)
    {
        var progress = await RunScript(Talking(isAttended, "借用工作台", "再见"), Talk("我想买点东西"));

        var result = progress.GetSteps().Steps[0];
        Assert.Equal(isAttended, result["attended"]);
        Assert.Contains(expected, (string)result["advice"]!);
    }

    /// <summary>结果记满以后才停下的，停下的那一步也要留着</summary>
    [Fact]
    public void AddStep_ShouldKeepTheStop_WhenFull()
    {
        var progress = new AiScriptProgress();
        for (var i = 0; i <= AiScriptProgress.MaxRecordedSteps; i++)
        {
            progress.AddStep(new Dictionary<string, object?> { ["step"] = i });
        }

        progress.AddStep(new Dictionary<string, object?> { ["step"] = "停" }, true);

        var (steps, unrecorded) = progress.GetSteps();
        Assert.Equal("停", steps[^1]["step"]);
        Assert.Equal(1, unrecorded);
    }

    [Fact]
    public async Task OtherFailures_ShouldNotCountAsChoiceStop()
    {
        var game = new FakeActionGame { State = () => new FrameState { Scene = FrameScenes.Dialog, InteractPrompt = "选项" } };

        var progress = await RunScript(game, Talk("我想买点东西") with { Seconds = 1 });

        Assert.Equal(ActionStopReasons.Failed, progress.StopReason);
        Assert.Null(progress.Stop!.Options);
    }
}
