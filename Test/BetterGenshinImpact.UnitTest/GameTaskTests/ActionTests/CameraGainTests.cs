using BetterGenshinImpact.GameTask.Actions;
using static BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests.ActionTestHelper;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests;

/// <summary>学习镜头比例：坏样本带不偏，偏了也能自己回来</summary>
public sealed class CameraGainTests
{
    private const double Basis = 4;

    /// <summary>真实比例是 actual 时，命令转 command 度的结果</summary>
    private static void Turn(CameraGain gain, double command, double actual) => gain.Learn(command, command * gain.CountsPerDegree / actual);

    [Fact]
    public void Learn_ShouldMeasureDirectly()
    {
        var gain = new CameraGain(() => Basis);
        Assert.Equal(Basis, gain.CountsPerDegree);
        Turn(gain, 60, 10.5);
        Assert.Equal(10.5, gain.CountsPerDegree, 6);
    }

    [Theory]
    [InlineData(5, 5)] // 命令转得太少
    [InlineData(60, 2)] // 几乎没动：镜头被锁住
    [InlineData(60, -40)] // 转反了：有人在动鼠标，或者朝向认反
    [InlineData(60, 170)] // 多转了将近两倍，比例低于合理范围
    [InlineData(60, 12)] // 只转了一点，比例高于合理范围
    public void Learn_ShouldDropUnreliableSamples(double expected, double actual)
    {
        var gain = new CameraGain(() => Basis);
        gain.Learn(expected, actual);
        Assert.Equal(Basis, gain.CountsPerDegree);
    }

    [Fact]
    public void Learn_ShouldNotBeMovedByOneDirtySample()
    {
        var gain = new CameraGain(() => Basis);
        for (var i = 0; i < 3; i++)
        {
            Turn(gain, 60, 5);
        }

        gain.Learn(60, 110);
        Assert.Equal(5, gain.CountsPerDegree, 6);
    }

    /// <summary>不管坏样本多极端、来多少，都不出合理范围；之后几个正常样本就能拉回来</summary>
    [Fact]
    public void Learn_ShouldStayInRangeAndRecover()
    {
        const double truth = 9;
        for (var seed = 0; seed < 200; seed++)
        {
            var random = new Random(seed);
            var gain = new CameraGain(() => Basis);
            for (var i = 0; i < 50; i++)
            {
                gain.Learn(random.Next(-60, 60), random.Next(-180, 180));
                Assert.InRange(gain.CountsPerDegree, Basis * CameraGain.MinScale, Basis * CameraGain.MaxScale);
            }

            for (var i = 0; i < 3; i++)
            {
                Turn(gain, 60, truth);
            }

            Assert.Equal(truth, gain.CountsPerDegree, 6);
        }
    }

    [Fact]
    public void Report_ShouldResetOnlyAfterRepeatedMisses()
    {
        var gain = new CameraGain(() => Basis);
        Turn(gain, 60, 8);
        gain.Report(false);
        gain.Report(true);
        gain.Report(false);
        Assert.Equal((8, 0), (Math.Round(gain.CountsPerDegree, 6), gain.Resets));

        gain.Report(false);
        Assert.Equal((Basis, 1), (gain.CountsPerDegree, gain.Resets));

        // 本来就是初始值时没有东西可清
        gain.Report(false);
        gain.Report(false);
        Assert.Equal(1, gain.Resets);
    }

    /// <summary>瞄准时的比例从平时学到的开始，但合理范围仍按初始估计算，不会跟着平时的一起偏</summary>
    [Fact]
    public void Start_ShouldNotMoveTheRange()
    {
        var gain = new CameraGain(() => Basis, () => 15);
        Assert.Equal(15, gain.CountsPerDegree);
        Turn(gain, 60, 5);
        Assert.Equal(5, gain.CountsPerDegree, 6);
    }

    /// <summary>
    /// 2026-12-26 实机的情形：转镜头时有人在动鼠标，或朝向读数乱跳。以前学到的值会被带到真实值的约 1/17，
    /// 之后转 180 度只动 16 度，再也回不来。现在手一松开，下一次就要转到位
    /// </summary>
    [Theory]
    [InlineData(4)]
    [InlineData(10.5)]
    public Task Look_ShouldRecoverAfterForeignTurns(double truth) => Task.WhenAll(Enumerable.Range(0, 8).Select(async seed =>
    {
        var random = new Random(seed);
        var isDisturbed = true;
        var game = new FakeActionGame { ActualCountsPerDegree = truth, Yaw = 40.5 };
        // 每次转动里混进别人转的角度
        game.CameraMoved = () => game.Yaw = isDisturbed ? (game.Yaw + random.Next(-25, 40) + 360) % 360 : game.Yaw;
        var executor = new GameActionExecutor(game);
        await executor.RunAsync(new GameAction { Kind = "look", TurnDeg = 180 }, CancellationToken.None);

        isDisturbed = false;
        foreach (var turn in new[] { 180, -50, 90 })
        {
            var from = game.Yaw;
            var outcome = await executor.RunAsync(new GameAction { Kind = "look", TurnDeg = turn }, CancellationToken.None);
            Assert.InRange(Math.Abs(CameraActions.Normalize(from + turn - game.Yaw)), 0, 3);
            Assert.False(outcome.Details.ContainsKey("warnings"));
        }
    }));

    /// <summary>镜头被锁住（过场、技能动画）时不学；连着两次没到位就清掉重来，解锁后马上能转到位</summary>
    [Fact]
    public async Task Look_ShouldRecalibrateAfterRepeatedMisses()
    {
        var isLocked = false;
        var game = new FakeActionGame { ActualCountsPerDegree = 8, AcceptsCamera = () => !isLocked };
        var executor = new GameActionExecutor(game);
        Task<GameActionOutcome> Look() => executor.RunAsync(new GameAction { Kind = "look", TurnDeg = 90 }, CancellationToken.None);

        Assert.False((await Look()).Details.ContainsKey("cameraReset"));
        isLocked = true;
        Assert.False((await Look()).Details.ContainsKey("cameraReset"));
        var second = await Look();
        Assert.Equal(true, second.Details["cameraReset"]);
        Assert.Contains(Warnings(second), x => x.Contains("重新校准"));

        isLocked = false;
        var from = game.Yaw;
        await Look();
        Assert.InRange(Math.Abs(CameraActions.Normalize(from + 90 - game.Yaw)), 0, 3);
    }

    /// <summary>弹出光标（界面、对话）时镜头不归我们管，转了多少都不学；看不见光标时才学</summary>
    [Theory]
    [InlineData(true, Basis)]
    [InlineData(false, 8)]
    public async Task Turn_ShouldNotLearnWhileCursorIsVisible(bool isCursorVisible, double expected)
    {
        var game = new FakeActionGame { ActualCountsPerDegree = 8, CursorVisible = isCursorVisible };
        var camera = new CameraActions(game);
        using var guard = new ActionGuard(game, TimeSpan.FromSeconds(20), CancellationToken.None);
        await camera.TurnToAsync(0, 90, camera.AimGain, guard);
        Assert.InRange(camera.AimGain.CountsPerDegree, expected * 0.95, expected * 1.05);
    }

    /// <summary>
    /// 失焦、急停之后不再学，哪怕这时朝向已经读到了
    /// </summary>
    [Fact]
    public async Task Turn_ShouldNotLearnAfterBeingStopped()
    {
        var game = new FakeActionGame { ActualCountsPerDegree = 8 };
        var camera = new CameraActions(game);
        using var guard = new ActionGuard(game, TimeSpan.FromSeconds(20), CancellationToken.None);
        game.YawRead = () => guard.Stop(ActionStopReasons.FocusLost);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => camera.TurnToAsync(0, 30, camera.AimGain, guard));
        Assert.Equal(4, camera.AimGain.CountsPerDegree);
    }
}
