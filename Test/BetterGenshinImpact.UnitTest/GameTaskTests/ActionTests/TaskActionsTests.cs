using System.Diagnostics;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.AutoTrackPath.Model;
using BetterGenshinImpact.GameTask.Observation;
using Vanara.PInvoke;
using static BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests.ActionTestHelper;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests;

/// <summary>自动战斗、传送、松手</summary>
public sealed class TaskActionsTests
{
    private static readonly GiTpPosition[] Points =
    [
        Point("1", "Goddess", "七天神像-风", "蒙德", ["龙脊雪山", "雪葬之都·旧宫"], 1177, -1025),
        Point("2", "TeleportWaypoint", "传送锚点", "蒙德", ["龙脊雪山", "雪葬之都·旧宫"], 1270, -844),
        Point("3", "TeleportWaypoint", "传送锚点", "蒙德", ["龙脊雪山", "雪葬之都·近郊"], 924, -705),
        Point("4", "BlessDomain", "芬德尼尔之顶", "蒙德", ["龙脊雪山"], 1039, -825),
        Point("5", "OneTimeDomain", "一次性的雪山秘境", "蒙德", ["龙脊雪山"], 1270, -845),
        Point("6", "Goddess", "七天神像-岩", "璃月", ["碧水原"], -100, 200)
    ];

    private static GiTpPosition Point(string id, string type, string name, string country, string[] areas, decimal y, decimal x) =>
        new() { Id = id, Type = type, Name = name, Country = country, Areas = areas, Position = [y, 0, x] };

    [Theory]
    [InlineData("statue", "1", 2)]
    [InlineData("nearest", "2", 4)]
    [InlineData("芬德尼尔", "4", 1)]
    [InlineData("雪山 近郊", "3", 1)]
    [InlineData("璃月 七天神像", "6", 1)]
    [InlineData("不存在的地方", null, 0)]
    public void Teleport_ShouldPickNearestMatch(string to, string? expected, int count)
    {
        var found = TeleportTargets.Find(Points, to);
        Assert.Equal(count, found.Count);
        if (expected is not null)
        {
            Assert.Equal(expected, TeleportTargets.GetNearest(found, -850, 1265).Id);
        }
    }

    /// <summary>同名的有好几个时，要说得出其他几个叫什么</summary>
    [Fact]
    public void Teleport_ShouldNameOtherMatchesFromNearest()
    {
        var found = TeleportTargets.Find(Points, "雪葬之都");
        Assert.Equal(["蒙德 / 龙脊雪山 / 雪葬之都·旧宫 - 七天神像-风", "蒙德 / 龙脊雪山 / 雪葬之都·近郊 - 传送锚点"],
            TeleportTargets.DescribeOthers(found, found.Single(x => x.Id == "2")));
    }

    [Fact]
    public async Task Teleport_ShouldReportWhereItWent()
    {
        var game = new FakeActionGame { Position = new MapPoint("Teyvat", -1019, 1177) };
        var outcome = await Run(game, new GameAction { Kind = "teleport", To = "雪山" });
        Assert.True(outcome.Completed);
        Assert.Equal("雪山旁边的锚点", outcome.Details["to"]);
        Assert.Equal(6, outcome.Details["otherMatches"]);
        Assert.Equal(["甲", "乙", "丙", "丁", "戊"], (List<string>)outcome.Details["others"]!);
        Assert.Empty(game.Pressed); // 只有去神像才走近
    }

    /// <summary>落在神像旁边的假游戏，按住前进就朝镜头方向走</summary>
    private static FakeActionGame LandAt(double x, double y, bool isBlocked = false)
    {
        var game = new FakeActionGame { Yaw = 200, Position = new MapPoint("Teyvat", x, y) };
        game.KeyReleased = (key, seconds) =>
        {
            if (key == User32.VK.VK_W && !isBlocked)
            {
                var (at, yaw) = (game.Position!, game.Yaw * Math.PI / 180);
                game.Position = at with { X = at.X - Math.Sin(yaw) * seconds * 4.9, Y = at.Y + Math.Cos(yaw) * seconds * 4.9 };
            }
        };
        return game;
    }

    private static async Task<(GameActionOutcome Outcome, string? StopReason)> TeleportToStatue(FakeActionGame game)
    {
        var outcome = new GameActionOutcome();
        using var guard = new ActionGuard(game, TimeSpan.FromSeconds(20), CancellationToken.None);
        try
        {
            await new TaskActions(game, Points) { HealTime = TimeSpan.Zero }.TeleportAsync(new GameAction { Kind = "teleport", To = "statue" }, guard, outcome);
        }
        catch (OperationCanceledException) when (guard.StopReason is not null)
        {
        }

        outcome.ShowWarnings();
        return (outcome, guard.StopReason ?? outcome.StopReason);
    }

    /// <summary>神像在 (-1025, 1177)。落地离它 6 时还没复活，要自己走近</summary>
    [Theory]
    [InlineData(-1019, 1177)]
    [InlineData(-1030, 1187)]
    public async Task TeleportToStatue_ShouldWalkUpToIt(double x, double y)
    {
        var game = LandAt(x, y);

        var (outcome, stopReason) = await TeleportToStatue(game);

        Assert.Null(stopReason);
        Assert.InRange((double)outcome.Details["statueDistance"]!, 1, 4);
        Assert.Empty(Warnings(outcome));
        Assert.Empty(game.Held);
    }

    /// <summary>落地就在跟前的不用走；位置认到远处去了、认不出的不能乱走；被挡住就停下。都算传送到了</summary>
    [Theory]
    [InlineData(-1022d, false, 0, 0)]
    [InlineData(-1500d, false, 0, 1)]
    [InlineData(null, false, 0, 1)]
    [InlineData(-1015d, true, 2, 1)]
    public async Task TeleportToStatue_ShouldNotWalkBlindly(double? x, bool isBlocked, int steps, int warnings)
    {
        var game = LandAt(x ?? 0, 1177, isBlocked);
        game.Position = x is null ? null : game.Position;

        var (outcome, stopReason) = await TeleportToStatue(game);

        Assert.Null(stopReason);
        Assert.Equal(steps, game.Pressed.Count);
        Assert.Equal(warnings, Warnings(outcome).Count);
    }

    /// <summary>走近途中急停、失焦：马上抬键，不当作走不过去</summary>
    [Theory]
    [InlineData(ActionStopReasons.UserStop)]
    [InlineData(ActionStopReasons.FocusLost)]
    public async Task TeleportToStatue_ShouldStopWhileWalking(string reason)
    {
        var game = LandAt(-1010, 1177);
        game.KeyPressed = _ => game.StopReason = reason;

        var (outcome, stopReason) = await TeleportToStatue(game);

        Assert.Equal(reason, stopReason);
        Assert.Single(game.Pressed);
        Assert.Empty(game.Held);
        Assert.Empty(Warnings(outcome));
    }

    [Fact]
    public async Task Path_ShouldStopWhenSceneAppears()
    {
        var scene = FrameScenes.World;
        var game = new FakeActionGame { State = () => FakeActionGame.Scene(scene) };
        game.BuiltInTask = async token =>
        {
            scene = FrameScenes.Dialog;
            await Task.Delay(TimeSpan.FromSeconds(20), token);
        };

        var outcome = await Run(game, new GameAction { Kind = "path", File = "路线", Until = new AiScriptCondition { Scene = FrameScenes.Dialog } });

        Assert.True(outcome.Completed);
        Assert.Equal(FrameScenes.Dialog, outcome.Details["stoppedAt"]);
    }

    [Fact]
    public async Task Path_ShouldFailWhenTakingTooLong()
    {
        var game = new FakeActionGame { BuiltInTask = token => Task.Delay(TimeSpan.FromSeconds(20), token) };

        var outcome = await Run(game, new GameAction { Kind = "path", File = "路线", Seconds = 0.2 });

        Assert.False(outcome.Completed);
    }

    /// <summary>看剧情的那一路一直截不到图，到点照样停，并说明漏看过</summary>
    [Fact]
    public async Task Path_ShouldStopOnTimeWhenCaptureKeepsFailing()
    {
        var isWalking = false;
        var game = new FakeActionGame { State = () => isWalking ? throw new InvalidOperationException("截图器没有返回画面。") : FakeActionGame.World() };
        game.BuiltInTask = async token =>
        {
            isWalking = true;
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(20), token);
            }
            finally
            {
                isWalking = false;
            }
        };
        var clock = Stopwatch.StartNew();

        var outcome = await Run(game, new GameAction { Kind = "path", File = "路线", Seconds = 0.5, Until = new AiScriptCondition { Scene = FrameScenes.Dialog } });

        Assert.Equal(ActionStopReasons.Failed, outcome.StopReason);
        Assert.InRange(clock.Elapsed.TotalSeconds, 0.4, 3);
        Assert.Contains("没截到画面", Assert.Single(Warnings(outcome)));
    }

    /// <summary>中间截图失败几次，恢复后仍认得出剧情</summary>
    [Fact]
    public async Task Path_ShouldStillSeeSceneAfterCaptureRecovers()
    {
        var reads = 0;
        var game = new FakeActionGame { BuiltInTask = token => Task.Delay(TimeSpan.FromSeconds(20), token) };
        game.State = () => Interlocked.Increment(ref reads) switch
        {
            1 => FakeActionGame.World(),
            < 5 => throw new InvalidOperationException("截图器没有返回画面。"),
            _ => FakeActionGame.Scene(FrameScenes.Dialog)
        };

        var outcome = await Run(game, new GameAction { Kind = "path", File = "路线", Seconds = 10, Until = new AiScriptCondition { Scene = FrameScenes.Dialog } });

        Assert.True(outcome.Completed);
        Assert.Equal(FrameScenes.Dialog, outcome.Details["stoppedAt"]);
    }

    /// <summary>边走边看时截图失败一次，后面出现提示仍要停下</summary>
    [Fact]
    public async Task Move_ShouldStillStopAtPromptAfterCaptureFails()
    {
        var reads = 0;
        var game = new FakeActionGame();
        game.State = () => Interlocked.Increment(ref reads) switch
        {
            1 => FakeActionGame.World(),
            2 => throw new InvalidOperationException("截图器没有返回画面。"),
            _ => FakeActionGame.World("调查")
        };

        var outcome = await Run(game, new GameAction { Kind = "move", Direction = "forward", Seconds = 5 });

        Assert.Equal(ActionStopReasons.InteractPrompt, outcome.StopReason);
        Assert.Empty(game.Held);
    }

    [Fact]
    public async Task Fight_ShouldTellWhetherTimeIsUp()
    {
        var game = new FakeActionGame();
        var action = new GameAction { Kind = "fight", Seconds = 0.2 };
        Assert.Equal(false, (await Run(game, action)).Details["timeUp"]);
        game.BuiltInTask = _ => Task.Delay(300);
        Assert.Equal(true, (await Run(game, action)).Details["timeUp"]);
    }

    [Fact]
    public async Task Fight_ShouldWaitForMainUi()
    {
        var fought = false;
        var reads = 0;
        var game = new FakeActionGame { BuiltInTask = _ => { fought = true; return Task.CompletedTask; } };
        game.State = () => new FrameState { Scene = fought && reads++ < 2 ? "unknown" : "world" };
        Assert.True((await Run(game, new GameAction { Kind = "fight" })).Completed);
        Assert.True(reads > 2, $"只读了 {reads} 次状态，没有等到主界面");
    }

    /// <summary>例如有角色倒下、识别不出队伍，要照实说明</summary>
    [Fact]
    public async Task Failure_ShouldBeReportedWithReason()
    {
        var game = new FakeActionGame { BuiltInTask = _ => throw new InvalidOperationException("识别队伍角色失败") };
        var outcome = await Run(game, new GameAction { Kind = "fight" });
        Assert.False(outcome.Completed);
        Assert.Equal("failed", outcome.StopReason);
        Assert.Equal("识别队伍角色失败", outcome.Details["problem"]);
    }

    /// <summary>急停、失焦时，现有功能抛出的是别的异常，原因仍以看护为准</summary>
    [Fact]
    public async Task EmergencyStop_ShouldCancelBuiltInTask()
    {
        var game = new FakeActionGame();
        game.BuiltInTask = async token =>
        {
            game.StopReason = "user_stop";
            await Task.Delay(5000, token).ContinueWith(_ => { }, CancellationToken.None);
            throw new InvalidOperationException("取消自动任务");
        };
        var outcome = await Run(game, new GameAction { Kind = "fight" }).WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal("user_stop", outcome.StopReason);
        Assert.False(outcome.Details.ContainsKey("problem"));
    }

    [Theory]
    [InlineData("climb", 0)]
    [InlineData(null, 1)]
    public async Task Drop_ShouldPressKeyAndWarnWhenNotClimbing(string? motion, int warnings)
    {
        var game = new FakeActionGame { State = () => new FrameState { Scene = "world", Motion = motion } };
        var outcome = await Run(game, new GameAction { Kind = "drop" });
        Assert.Equal([User32.VK.VK_X], game.Pressed);
        Assert.Equal(warnings, Warnings(outcome).Count);
    }
}
