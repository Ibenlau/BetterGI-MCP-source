using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Observation;
using Vanara.PInvoke;
using static BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests.ActionTestHelper;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests;

public class PromptSearchTests
{
    private static readonly GameAction Search = new() { Kind = GameActionKinds.Interact, Search = true };

    /// <summary>往右走那一段才出现提示：找到就停，不再往后走，然后按交互键</summary>
    [Fact]
    public async Task Interact_ShouldSearchNearbyThenPress()
    {
        FakeActionGame game = null!;
        game = new FakeActionGame { State = () => FakeActionGame.World(game.Pressed.Contains(User32.VK.VK_D) ? "调查" : null) };

        var outcome = await Run(game, Search);

        Assert.True(outcome.Completed);
        Assert.Equal([User32.VK.VK_A, User32.VK.VK_W, User32.VK.VK_D, User32.VK.VK_F], game.Pressed);
        Assert.Equal("调查", outcome.Details["prompt"]);
        Assert.False(outcome.Details.ContainsKey("warnings"));
        Assert.Equal(0, game.CameraMoves);
        Assert.Empty(game.Held);
    }

    [Fact]
    public async Task Interact_ShouldNotPressWhenNothingFound()
    {
        var game = new FakeActionGame();

        var outcome = await Run(game, Search);

        Assert.Equal(ActionStopReasons.Failed, outcome.StopReason);
        Assert.Equal([User32.VK.VK_A, User32.VK.VK_W, User32.VK.VK_D, User32.VK.VK_S, User32.VK.VK_A, User32.VK.VK_W, User32.VK.VK_D, User32.VK.VK_S], game.Pressed);
        Assert.Empty(game.Held);
    }

    /// <summary>攀墙、血条变红就停在那一段，也不按交互键</summary>
    [Theory]
    [InlineData(FrameMotions.Climb, null)]
    [InlineData(null, true)]
    public async Task Interact_ShouldStopSearchingInDanger(string? motion, bool? isLow)
    {
        FakeActionGame game = null!;
        game = new FakeActionGame
        {
            State = () => game.Pressed.Count == 0
                ? FakeActionGame.World()
                : new FrameState { Scene = FrameScenes.World, ActiveCharacter = 1, Motion = motion, LowHealth = isLow }
        };

        var outcome = await Run(game, Search);

        Assert.Equal(ActionStopReasons.Failed, outcome.StopReason);
        Assert.Equal([User32.VK.VK_A], game.Pressed);
        Assert.Empty(game.Held);
    }

    /// <summary>跟着导航走到了却没有提示，自动找一次。目标在高处时不找，可能从边上掉下去</summary>
    [Theory]
    [InlineData("3m", "prompt")]
    [InlineData("高处 3m", "arrived")]
    public async Task FollowGuide_ShouldSearchOnceAfterArriving(string distance, string result)
    {
        FakeActionGame game = null!;
        game = new FakeActionGame
        {
            QuestLines = () => ["与七七对话", distance],
            State = () => FakeActionGame.World(game.Pressed.Contains(User32.VK.VK_D) ? "七七" : null)
        };

        var outcome = await Run(game, new GameAction { Kind = GameActionKinds.FollowGuide, Seconds = 10 });

        Assert.True(outcome.Completed);
        Assert.Equal(result, outcome.Details["result"]);
        Assert.Equal(result == "prompt", game.Pressed.Count > 0);
        Assert.DoesNotContain(User32.VK.VK_F, game.Pressed);
    }
}
