using System.Diagnostics;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Observation;
using Vanara.PInvoke;
using static BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests.ActionTestHelper;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests;

/// <summary>AI 脚本：主路径和红线</summary>
public sealed class AiScriptTests
{
    private static async Task<AiScriptProgress> RunScript(FakeActionGame game, params GameAction[] steps)
    {
        var progress = new AiScriptProgress();
        await new GameActionExecutor(game).RunScriptAsync(steps, progress);
        return progress;
    }

    private static Dictionary<string, object?> Step(AiScriptProgress progress, int index) => progress.GetSteps().Steps[index];

    /// <summary>限时段要一边按住前进一边做别的：后台按住不挡后面的步骤，到时间自动抬起</summary>
    [Fact]
    public async Task Hold_ShouldKeepKeyDownWhileLaterStepsRun()
    {
        var game = new FakeActionGame();
        List<User32.VK>? heldAtSkill = null;
        game.KeyPressed = key =>
        {
            if (key == User32.VK.VK_E)
            {
                heldAtSkill = game.Held;
            }
        };
        var startedAt = Stopwatch.GetTimestamp();
        var progress = await RunScript(game,
            new GameAction { Kind = "hold", Key = "forward", Seconds = 0.4 },
            new GameAction { Kind = "cast", Skill = "skill" },
            new GameAction { Kind = "wait", Seconds = 0.6 });

        Assert.True(progress.Completed);
        Assert.Equal([User32.VK.VK_W, User32.VK.VK_E], game.Pressed);
        Assert.Contains(User32.VK.VK_W, heldAtSkill!);
        Assert.InRange(Stopwatch.GetElapsedTime(startedAt, game.ReleasedAt(User32.VK.VK_W)!.Value).TotalSeconds, 0.35, 0.6);
        Assert.Empty(game.Held);
    }

    /// <summary>移动只抬起自己按的键，后台按住的冲刺不受影响；release 不给键时全部抬起</summary>
    [Fact]
    public async Task MoveAndRelease_ShouldOnlyTouchTheirOwnKeys()
    {
        var game = new FakeActionGame();
        var progress = await RunScript(game,
            new GameAction { Kind = "hold", Key = "sprint", Seconds = 30 },
            new GameAction { Kind = "move", Direction = "left", Seconds = 0.2 },
            new GameAction { Kind = "release" });

        Assert.True(progress.Completed);
        Assert.True(game.ReleasedAt(User32.VK.VK_RBUTTON)!.Value >= game.ReleasedAt(User32.VK.VK_A)!.Value, "移动结束时把后台的冲刺也抬起了");
        Assert.Empty(game.Held);
    }

    [Fact]
    public async Task At_ShouldStartOnScheduleAndWarnWhenLate()
    {
        var game = new FakeActionGame();
        var progress = await RunScript(game,
            new GameAction { Kind = "cast", Skill = "skill", At = 0.3 },
            new GameAction { Kind = "wait", Seconds = 0.4 },
            new GameAction { Kind = "attack", At = 0.2 });

        Assert.InRange((double)Step(progress, 0)["t"]!, 0.28, 0.45);
        Assert.Contains("晚了", ((IReadOnlyList<string>)Step(progress, 2)["warnings"]!)[0]);
        Assert.True(progress.Completed);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("continue", true)]
    public async Task WaitFor_ShouldStopOrGoOnWhenTimedOut(string? onTimeout, bool goesOn)
    {
        var game = new FakeActionGame();
        var progress = await RunScript(game,
            new GameAction { Kind = "wait_for", Until = new AiScriptCondition { Prompt = "调查" }, Seconds = 0.3, OnTimeout = onTimeout },
            new GameAction { Kind = "attack" });

        Assert.Equal(ActionStopReasons.WaitTimeout, Step(progress, 0)["stopReason"]);
        Assert.Equal(goesOn, progress.Completed);
        Assert.Equal(goesOn, game.Pressed.Count == 1);
    }

    [Fact]
    public async Task WaitFor_ShouldGoOnOnceConditionIsMet()
    {
        var reads = 0;
        var game = new FakeActionGame { State = () => FakeActionGame.World(Interlocked.Increment(ref reads) > 3 ? "调查石碑" : null) };
        var progress = await RunScript(game,
            new GameAction { Kind = "wait_for", Until = new AiScriptCondition { Scene = FrameScenes.World, Prompt = "调查" }, Seconds = 5 },
            new GameAction { Kind = "interact" });

        Assert.True(progress.Completed);
        Assert.InRange((double)Step(progress, 0)["waited"]!, 0, 1);
    }

    /// <summary>重复到画面上出现指定文字就提前结束，只认区域里的</summary>
    [Fact]
    public async Task Repeat_ShouldEndEarlyWhenConditionIsMet()
    {
        var game = new FakeActionGame();
        game.Texts.Add(new ScreenText("挑战完成", 100, 100, 200, 120));
        var presses = 0;
        game.KeyPressed = _ =>
        {
            if (++presses == 3)
            {
                game.Texts.Add(new ScreenText("挑战完成", 450, 300, 550, 320));
            }
        };
        var progress = await RunScript(game, new GameAction
        {
            Kind = "repeat", Times = 10,
            Until = new AiScriptCondition { Text = "挑战完成", Region = [400, 250, 600, 350] },
            Steps = [new GameAction { Kind = "cast", Skill = "skill" }]
        });

        var steps = progress.GetSteps().Steps;
        Assert.True(progress.Completed);
        Assert.Equal(3, presses);
        Assert.Equal(["1#1.1", "1#2.1", "1#3.1", "1"], steps.Select(x => (string)x["step"]!));
        Assert.Equal(true, steps[^1]["untilMet"]);
    }

    [Fact]
    public async Task Snap_ShouldKeepImagesUpToLimit()
    {
        var game = new FakeActionGame();
        var steps = Enumerable.Range(0, AiScriptProgress.MaxSnaps + 1).Select(i => new GameAction { Kind = "snap", Label = $"图{i}" }).ToArray();
        var progress = await RunScript(game, steps);

        Assert.True(progress.Completed);
        Assert.Equal(AiScriptProgress.MaxSnaps, progress.GetSnapLabels().Count);
        Assert.Equal("图0", progress.GetSnap(0)!.Label);
        Assert.Null(progress.GetSnap(AiScriptProgress.MaxSnaps));
        Assert.Contains("最多", ((IReadOnlyList<string>)Step(progress, AiScriptProgress.MaxSnaps)["warnings"]!)[0]);
    }

    /// <summary>验收标准：急停、失焦后整串停下，后台按住的键在 500 毫秒内抬起</summary>
    [Theory]
    [InlineData("user_stop")]
    [InlineData("focus_lost")]
    public async Task StopCondition_ShouldEndScriptAndReleaseBackgroundKeys(string reason)
    {
        var game = new FakeActionGame();
        var running = RunScript(game,
            new GameAction { Kind = "hold", Key = "forward", Seconds = 30 },
            new GameAction { Kind = "wait", Seconds = 30 },
            new GameAction { Kind = "attack" });
        await WaitUntil(() => game.Held.Count > 0);

        var stoppedAt = Stopwatch.GetTimestamp();
        game.StopReason = reason;
        var progress = await running.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(reason, progress.StopReason);
        Assert.False(progress.Completed);
        Assert.Empty(game.Held);
        Assert.InRange(Stopwatch.GetElapsedTime(stoppedAt, game.ReleasedAt(User32.VK.VK_W)!.Value).TotalMilliseconds, 0, 500);
        Assert.DoesNotContain(User32.VK.VK_LBUTTON, game.Pressed);
    }

    /// <summary>跑满最长时间就整串停下并抬键，不会无限跑下去</summary>
    [Fact]
    public async Task Timeout_ShouldEndScriptAndReleaseKeys()
    {
        var game = new FakeActionGame();
        var progress = new AiScriptProgress();
        await new GameActionExecutor(game).RunScriptAsync([
            new GameAction { Kind = "hold", Key = "forward", Seconds = 30 },
            new GameAction { Kind = "repeat", Times = 100, Steps = [new GameAction { Kind = "wait", Seconds = 1 }] }
        ], progress, maxDuration: TimeSpan.FromMilliseconds(300)).WaitAsync(TimeSpan.FromSeconds(3));

        Assert.Equal(ActionStopReasons.Timeout, progress.StopReason);
        Assert.False(progress.Completed);
        Assert.Empty(game.Held);
    }

    [Fact]
    public async Task Release_ShouldStopRunningScript()
    {
        var game = new FakeActionGame();
        var executor = new GameActionExecutor(game);
        var progress = new AiScriptProgress();
        var running = executor.RunScriptAsync([new GameAction { Kind = "hold", Key = "forward", Seconds = 30 }, new GameAction { Kind = "wait", Seconds = 30 }], progress);
        await WaitUntil(() => game.Held.Count > 0);

        Assert.True(executor.Stop(ActionStopReasons.Released));
        await running.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(ActionStopReasons.Released, progress.StopReason);
        Assert.Empty(game.Held);
    }

    /// <summary>红线：脚本里的点击和按键照样过消耗资源的拦截，拦下后整个脚本停下</summary>
    [Theory]
    [InlineData("click_ui")]
    [InlineData("hold")]
    public async Task Spending_ShouldBeBlockedInsideScript(string kind)
    {
        var game = new FakeActionGame { State = () => FakeActionGame.Scene(FrameScenes.Menu) };
        game.Texts.Add(new ScreenText("祈愿", 480, 490, 520, 510));
        var progress = await RunScript(game,
            new GameAction { Kind = kind, X = 500, Y = 500, Key = "jump", Seconds = 1 },
            new GameAction { Kind = "attack" });

        Assert.Equal(ActionStopReasons.StepRejected, progress.StopReason);
        Assert.Equal("needs_user", Step(progress, 0)["code"]);
        Assert.Empty(game.Pressed);
        Assert.Single(progress.GetSteps().Steps);
    }
}
