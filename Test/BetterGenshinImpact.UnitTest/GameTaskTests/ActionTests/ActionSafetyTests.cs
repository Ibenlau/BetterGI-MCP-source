using System.Diagnostics;
using BetterGenshinImpact.Core.Simulator.Extensions;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Observation;
using OpenCvSharp;
using Vanara.PInvoke;
using static BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests.ActionTestHelper;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests;

/// <summary>安全红线：急停、失焦、断线、超时时抬键，拦下消耗资源的点击</summary>
public sealed class ActionSafetyTests
{
    /// <summary>左键在界面里就是点击：攻击也不能绕过对消耗资源的拦截</summary>
    [Theory]
    [InlineData("attack")]
    [InlineData("aim_shot")]
    [InlineData("click_ui")]
    public async Task LeftButton_ShouldNotConfirmSpending(string kind)
    {
        var game = new FakeActionGame { State = () => FakeActionGame.Scene(FrameScenes.Menu) };
        game.MoveCursor(500, 500);
        game.Texts.Add(new ScreenText("祈愿", 480, 490, 520, 510));
        var action = new GameAction { Kind = kind, X = kind == "click_ui" ? 500 : null, Y = kind == "click_ui" ? 500 : null };
        Assert.Equal("needs_user", (await Assert.ThrowsAsync<GameActionRejectedException>(() => Run(game, action))).Code);
        Assert.Empty(game.Pressed);

        var outcome = await Run(game, Sequence(new GameAction { Kind = "wait", Seconds = 0.1 }, new GameAction { Kind = "attack" }));
        Assert.Equal(ActionStopReasons.StepRejected, outcome.StopReason);
        Assert.Empty(game.Pressed);
    }

    [Theory]
    [InlineData("click_ui")]
    [InlineData("scroll")]
    [InlineData("attack")]
    public async Task CoveredGame_ShouldNotReceiveMouse(string kind)
    {
        var game = new FakeActionGame { State = () => FakeActionGame.Scene(FrameScenes.Menu), IsCursorOnGame = false };
        var exception = await Assert.ThrowsAsync<GameActionRejectedException>(
            () => Run(game, new GameAction { Kind = kind, X = 500, Y = 480, Direction = "down" }));
        Assert.Equal("covered", exception.Code);
        Assert.Empty(game.Pressed);
        Assert.Empty(game.Scrolls);
    }

    [Theory]
    [InlineData("focus_lost")]
    [InlineData("user_stop")]
    public async Task StopCondition_ShouldReleaseKeysWithoutWaiting(string reason)
    {
        var game = new FakeActionGame();
        var running = Run(game, new GameAction { Kind = "move", Direction = "forward", Seconds = 5 });
        await WaitUntil(() => game.Held.Count > 0);

        var stoppedAt = Stopwatch.GetTimestamp();
        game.StopReason = reason;
        var outcome = await running;

        Assert.Equal(reason, outcome.StopReason);
        Assert.False(outcome.Completed);
        Assert.InRange(Stopwatch.GetElapsedTime(stoppedAt, game.ReleasedAt(User32.VK.VK_W)!.Value).TotalMilliseconds, 0, 200);
    }

    [Fact]
    public async Task Stop_ShouldAbortLongPress()
    {
        var game = new FakeActionGame();
        var executor = new GameActionExecutor(game);
        var running = executor.RunAsync(new GameAction { Kind = "cast", Skill = "skill", Seconds = 5 }, CancellationToken.None);
        await WaitUntil(() => game.Held.Count > 0);
        Assert.Equal([User32.VK.VK_E], executor.HeldKeys);

        Assert.True(executor.Stop("released"));
        Assert.Empty(game.Held);
        Assert.Equal("released", (await running).StopReason);
        Assert.False(executor.Stop("released"));
    }

    [Fact]
    public async Task Sequence_ShouldStopAllStepsAtOnce()
    {
        var game = new FakeActionGame();
        var executor = new GameActionExecutor(game);
        var running = executor.RunAsync(Sequence(
            new GameAction { Kind = "attack", Seconds = 5 }, new GameAction { Kind = "jump" }), CancellationToken.None);
        await WaitUntil(() => game.Held.Count > 0);
        executor.Stop(ActionStopReasons.Released);

        var outcome = await running;
        Assert.Equal(ActionStopReasons.Released, outcome.StopReason);
        Assert.Equal([User32.VK.VK_LBUTTON], game.Pressed);
        Assert.Empty(game.Held);
        Assert.Equal(false, Assert.Single(Steps(outcome))["completed"]);
        Assert.Equal(1, outcome.Details["skipped"]);
    }

    [Fact]
    public async Task Stop_ShouldWorkWhileReadingScreen()
    {
        using var reading = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        var game = new FakeActionGame();
        game.State = () =>
        {
            reading.Set();
            resume.Wait(TimeSpan.FromSeconds(10));
            return FakeActionGame.World();
        };
        var executor = new GameActionExecutor(game);
        var running = Task.Run(() => executor.RunAsync(new GameAction { Kind = "cast", Skill = "skill" }, CancellationToken.None));
        Assert.True(reading.Wait(TimeSpan.FromSeconds(10)));
        var wasActing = executor.Stop(ActionStopReasons.Released);
        resume.Set();

        Assert.Equal(ActionStopReasons.Released, (await running).StopReason);
        Assert.True(wasActing);
        Assert.Empty(game.Pressed);
    }

    [Fact]
    public void ClickSafety_ShouldIgnoreAdjacentOptionsButReadIconLabels()
    {
        // 角色界面左侧的页签上下紧挨着
        List<ScreenText> tabs = [new("圣遗物", 75, 255, 125, 283), new("命之座", 75, 320, 125, 347)];
        Assert.Null(ClickSafety.FindBlockedWord(tabs, 100, 268));
        Assert.Equal("命之座", ClickSafety.FindBlockedWord(tabs, 100, 333));

        // 派蒙菜单的图标，名称在下方
        Assert.Equal("祈愿", ClickSafety.FindBlockedWord([new ScreenText("祈愿", 172, 803, 193, 826)], 182, 770));
    }

    [Theory]
    [InlineData("确认", "消耗原石", true)] // 确认框要看整个界面
    [InlineData("O确认", "消耗原粹树脂", true)] // 按钮左边的圆圈图标会被认成字母
    [InlineData("确认", "是否传送到此处", false)]
    [InlineData("传送", "原石", false)] // 别处的无关文字不影响普通按钮
    [InlineData("强 化", "", true)]
    public void ClickSafety_ShouldJudgeByContext(string button, string elsewhere, bool isBlocked)
    {
        List<ScreenText> texts = [new(button, 600, 700, 700, 730), new(elsewhere, 400, 400, 600, 430)];
        Assert.Equal(isBlocked, ClickSafety.FindBlockedWord(texts, 650, 715) is not null);
    }

    [Fact]
    public async Task Guard_ShouldReleaseExpiredKeyAndRefuseInputAfterStop()
    {
        var game = new FakeActionGame();
        using var guard = new ActionGuard(game, TimeSpan.FromSeconds(10), CancellationToken.None);
        guard.Hold(User32.VK.VK_W, TimeSpan.FromMilliseconds(50));
        // 动作自己没有抬起，到期后由看护线程抬起
        await WaitUntil(() => game.Held.Count == 0);
        Assert.Null(guard.StopReason);

        guard.Stop("released");
        Assert.Throws<OperationCanceledException>(() => guard.Hold(User32.VK.VK_W, TimeSpan.FromSeconds(1)));
        Assert.Throws<OperationCanceledException>(() => guard.Send(() => game.MoveCamera(1, 1)));
        Assert.Empty(game.Held);
        Assert.Equal(0, game.CameraMoves);
    }

    [Fact]
    public async Task Guard_ShouldStopOnTimeout()
    {
        var game = new FakeActionGame();
        using var guard = new ActionGuard(game, TimeSpan.FromMilliseconds(100), CancellationToken.None);
        guard.Hold(User32.VK.VK_W, TimeSpan.FromSeconds(5));
        await WaitUntil(() => game.Held.Count == 0);
        Assert.Equal("timeout", guard.StopReason);
    }

    [Fact]
    public void Permission_ShouldOnlyStopAfterUse()
    {
        var permission = new ActionPermission();
        Assert.False(permission.StopByUser());
        Assert.True(permission.IsAllowed);

        permission.IsUsed = true;
        Assert.True(permission.StopByUser());
        Assert.False(permission.IsAllowed);
        Assert.False(permission.StopByUser());
    }
}
