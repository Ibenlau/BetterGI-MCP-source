using BetterGenshinImpact.GameTask.Actions;
using OpenCvSharp;
using Vanara.PInvoke;
using static BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests.ActionTestHelper;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests;

public class GuideActionsTests
{
    private static readonly Scalar Spark = new(92, 250, 250);

    /// <summary>深色地面上从脚下往右前方弯过去的一串星光，旁边有散落的金色小点和一大块金色装饰</summary>
    private static Mat DrawTrail()
    {
        var frame = new Mat(1080, 1920, MatType.CV_8UC3, new Scalar(70, 60, 55));
        for (var i = 0; i < 16; i++)
        {
            var x = 960 + i * i * 2.2;
            var y = 740 - i * 38;
            Cv2.Circle(frame, new Point(x, y), 4, Spark, -1);
        }

        foreach (var (x, y) in new[] { (400, 300), (480, 900), (1300, 850), (600, 500) })
        {
            Cv2.Circle(frame, new Point(x, y), 4, Spark, -1);
        }

        Cv2.Rectangle(frame, new Rect(300, 600, 200, 120), Spark, -1);
        return frame;
    }

    [Fact]
    public void Find_ShouldFollowTheChainFromFeet()
    {
        using var frame = DrawTrail();
        var trail = GuideTrail.Find(frame);

        Assert.True(trail.IsFound);
        Assert.True(trail.Count >= 12, $"连成一串的应有十几颗，实际 {trail.Count}");
        Assert.InRange(trail.Aim!.Value.X, 520, 800);
        Assert.True(trail.Aim.Value.Y < 600);
        Assert.True(trail.Reach > 500);
    }

    [Fact]
    public void Find_ShouldIgnoreScatteredSparks()
    {
        using var frame = new Mat(1080, 1920, MatType.CV_8UC3, new Scalar(70, 60, 55));
        foreach (var (x, y) in new[] { (400, 300), (1300, 850), (600, 500), (1200, 300) })
        {
            Cv2.Circle(frame, new Point(x, y), 4, Spark, -1);
        }

        Assert.False(GuideTrail.Find(frame).IsFound);
    }

    [Theory]
    [InlineData("高处 30m", 30, "高处")]
    [InlineData("▼低处 43m", 43, "低处")]
    [InlineData("28m", 28, null)]
    public void ReadDistance_ShouldReadQuestDistance(string line, int meters, string? height)
    {
        Assert.Equal((meters, height), GuideActions.ReadDistance(["前往至冬宫", line]));
    }

    [Fact]
    public async Task FollowGuide_ShouldStopPressVTurnAndWalkUntilArrived()
    {
        var walked = false;
        var game = new FakeActionGame
        {
            Trail = () => new GuideTrail(12, (700, 550), 300),
            QuestLines = () => walked ? ["前往至冬宫", "3m"] : ["前往至冬宫", "高处 30m"],
            ThumbnailSource = () => walked ? new byte[64 * 36] : Enumerable.Repeat((byte)200, 64 * 36).ToArray()
        };
        game.KeyPressed = key => walked |= key == User32.VK.VK_W;

        var outcome = await Run(game, new GameAction { Kind = GameActionKinds.FollowGuide, Seconds = 10 });

        Assert.True(outcome.Completed);
        Assert.Equal("arrived", outcome.Details["result"]);
        Assert.Contains(User32.VK.VK_V, game.Pressed);
        Assert.True(game.Yaw > 2, "星光在右前方，应向右转");
        Assert.Empty(game.Held);
    }

    [Fact]
    public async Task FollowGuide_ShouldHandBackWhenNoTrail()
    {
        var game = new FakeActionGame();

        var outcome = await Run(game, new GameAction { Kind = GameActionKinds.FollowGuide, Seconds = 10 });

        Assert.False(outcome.Completed);
        Assert.Equal(ActionStopReasons.GuideLost, outcome.StopReason);
        Assert.Equal("no_trail", outcome.Details["result"]);
        Assert.Equal(2, game.Pressed.Count(x => x == User32.VK.VK_V));
        Assert.DoesNotContain(User32.VK.VK_W, game.Pressed);
    }

    /// <summary>一直在走、一直没到的导航</summary>
    private static FakeActionGame Walking()
    {
        var shade = 0;
        return new FakeActionGame
        {
            Trail = () => new GuideTrail(12, (500, 550), 600),
            QuestLines = () => ["前往至冬宫", "高处 30m"],
            ThumbnailSource = () => Enumerable.Repeat((byte)(++shade * 40), 64 * 36).ToArray()
        };
    }

    /// <summary>剩下的时间不够一轮就不再开始，不会超出给的时间，并说清还差多远</summary>
    [Fact]
    public async Task FollowGuide_ShouldNotStartRoundItCannotFinish()
    {
        var game = Walking();

        var outcome = await Run(game, new GameAction { Kind = GameActionKinds.FollowGuide, Seconds = 5 });

        Assert.Equal(ActionStopReasons.GuideLost, outcome.StopReason);
        Assert.Equal(("time_up", 1, 30), (outcome.Details["result"], outcome.Details["rounds"], outcome.Details["distanceM"]));
        Assert.InRange((double)outcome.Details["seconds"]!, 3, 5);
    }

    /// <summary>走到一半被看护停下时，也要带上走了几轮、还差多远</summary>
    [Fact]
    public async Task FollowGuide_ShouldTellWhereItIsWhenInterrupted()
    {
        var game = Walking();
        var progress = new AiScriptProgress();

        await new GameActionExecutor(game).RunScriptAsync([new GameAction { Kind = GameActionKinds.FollowGuide, Seconds = 60 }], progress,
            maxDuration: TimeSpan.FromSeconds(1.5));

        Assert.Equal((ActionStopReasons.Timeout, "1"), (progress.StopReason, progress.Stop!.Step));
        var step = Assert.Single(progress.GetSteps().Steps);
        Assert.Equal((ActionStopReasons.Timeout, 1, 30), (step["result"], step["rounds"], step["distanceM"]));
        Assert.Empty(game.Held);
    }
}
