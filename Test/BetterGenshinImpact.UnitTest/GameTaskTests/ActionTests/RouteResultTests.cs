using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.AutoGeniusInvokation.Exception;
using BetterGenshinImpact.GameTask.AutoPathing;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests;

/// <summary>放弃了的路线不能当成走完：AI 会在错的地方接着做</summary>
public class RouteResultTests
{
    /// <summary>照地图追踪的顺序走几段：walked 走完，lost 认不出位置放弃，end 达成结束条件，stuck 重试完还没走完</summary>
    private static RouteResult Walk(params string[] parts)
    {
        var route = new RouteResult();
        foreach (var part in parts)
        {
            route.StartPart();
            switch (part)
            {
                case "walked":
                    route.FinishPart();
                    break;
                case "lost":
                    route.EndEarly(new RouteGivenUpException("放弃此路径！"));
                    break;
                case "end":
                    route.EndEarly(new HandledException("达成结束条件，结束地图追踪"));
                    break;
            }

            route.LeavePart();
        }

        return route;
    }

    [Theory]
    [InlineData("walked")]
    [InlineData("walked", "walked")]
    [InlineData("walked", "end")]
    public void EnsureFinished_ShouldPass_WhenEveryPartIsWalked(params string[] parts)
    {
        var route = Walk(parts);

        route.EnsureFinished(true);

        Assert.False(route.HasUnfinishedPart);
    }

    /// <summary>放弃时官方的结果也是“走完”，照样要说没走完；后面的段接着走到了终点的，要说清漏了一段</summary>
    [Theory]
    [InlineData("没有走到终点", "lost")]
    [InlineData("没有走到终点", "walked", "lost")]
    [InlineData("接着走到了终点", "lost", "walked")]
    public void EnsureFinished_ShouldTellWhereItIs_WhenGivenUp(string expected, params string[] parts)
    {
        var route = Walk(parts);

        var exception = Assert.Throws<RouteLostException>(() => route.EnsureFinished(true));

        Assert.True(route.HasUnfinishedPart);
        Assert.Contains(expected, exception.Message);
    }

    [Fact]
    public void EnsureFinished_ShouldFail_WhenAnEarlierPartWasNotFinished()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => Walk("stuck", "walked").EnsureFinished(true));

        Assert.Contains("接着走到了终点", exception.Message);
    }

    /// <summary>没开始走（例如队伍没换成）或最后一段没走完</summary>
    [Fact]
    public void EnsureFinished_ShouldFail_WhenOfficialResultFails()
    {
        Assert.Throws<InvalidOperationException>(() => Walk().EnsureFinished(false));
        Assert.Throws<InvalidOperationException>(() => Walk("walked", "stuck").EnsureFinished(false));
    }

    /// <summary>回放停在这一步，后面的不做，留下的原因能让弹窗说清楚</summary>
    [Fact]
    public async Task Replay_ShouldStop_WhenRouteIsGivenUp()
    {
        var game = new FakeActionGame();
        game.BuiltInTask = _ =>
        {
            Walk("lost").EnsureFinished(true);
            return Task.CompletedTask;
        };
        var assets = new AiScriptAssets();
        assets.Paths["路线"] = "路线.json";
        var progress = new AiScriptProgress();

        await new GameActionExecutor(game).RunScriptAsync([new GameAction { Kind = "path", File = "路线" }, new GameAction { Kind = "attack" }], progress, assets);

        Assert.False(progress.Completed);
        Assert.Empty(game.Pressed);
        Assert.Equal(("1", ActionStopReasons.Failed, TaskActions.RouteLost), (progress.Stop!.Step, progress.Stop.Reason, progress.Stop.Code));
        Assert.Contains("没有走到终点", progress.Stop.Problem);
    }
}
