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

    [Fact]
    public async Task Teleport_ShouldReportWhereItWent()
    {
        var outcome = await Run(new FakeActionGame(), new GameAction { Kind = "teleport", To = "雪山" });
        Assert.True(outcome.Completed);
        Assert.Equal("雪山旁边的锚点", outcome.Details["to"]);
        Assert.Equal(3, outcome.Details["otherMatches"]);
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
