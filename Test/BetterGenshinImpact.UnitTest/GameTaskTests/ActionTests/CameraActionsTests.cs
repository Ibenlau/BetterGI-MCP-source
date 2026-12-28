using System.Diagnostics;
using BetterGenshinImpact.Core.Simulator.Extensions;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Observation;
using OpenCvSharp;
using Vanara.PInvoke;
using static BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests.ActionTestHelper;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests;

/// <summary>转动镜头：按小地图和画面校正</summary>
public sealed class CameraActionsTests
{
    /// <summary>比例估计偏差在一倍以内、读数有误差时，都要转到 3 度以内</summary>
    [Theory]
    [InlineData(4, 90, 0)]
    [InlineData(8, 90, 0.5)]
    [InlineData(2.2, 90, 0.5)]
    [InlineData(7.3, -170, 0.5)]
    [InlineData(2.5, 180, 0.5)]
    [InlineData(5, 5, 0.5)]
    public async Task Look_ShouldReachRelativeAngle(double actual, double turn, double noise)
    {
        var game = new FakeActionGame { ActualCountsPerDegree = actual, YawNoise = noise, Yaw = 300 };
        var outcome = await Run(game, new GameAction { Kind = "look", TurnDeg = turn });

        Assert.True(outcome.Completed);
        Assert.InRange(Math.Abs(CameraActions.Normalize(300 + turn - game.Yaw)), 0, 3);
        Assert.Equal("after", Assert.Single(outcome.Images).Label);
    }

    [Fact]
    public async Task Look_ShouldTakeShortestWayToAbsoluteYaw()
    {
        var game = new FakeActionGame { Yaw = 350, ActualCountsPerDegree = 5 };
        var outcome = await Run(game, new GameAction { Kind = "look", YawDeg = 20, PitchDeg = 10 });

        Assert.InRange(Math.Abs(CameraActions.Normalize(20 - game.Yaw)), 0, 3);
        Assert.InRange((double)outcome.Details["turnedDeg"]!, 27, 33);
        // 抬头是鼠标向上，垂直方向要多移动几倍
        Assert.InRange(game.PitchCounts, -10 * 5 * 4 * 1.2, -10 * 5 * 4 * 0.8);
    }

    [Fact]
    public async Task Look_ShouldNotGuessWhenYawIsUnreadable()
    {
        var game = new FakeActionGame { IsYawReadable = false };
        Assert.Equal(ActionStopReasons.Failed, (await Run(game, new GameAction { Kind = "look", YawDeg = 90 })).StopReason);
        Assert.Equal(0, game.CameraMoves);

        // 相对角度仍然可以转，但要说明没有核对过
        var outcome = await Run(game, new GameAction { Kind = "look", TurnDeg = 30 });
        Assert.True(game.CameraMoves > 0);
        Assert.Null(outcome.Details["yawAfter"]);
    }

    /// <summary>刚传送完时游戏先不接受镜头输入，要等一下再转，不能当成转完了</summary>
    [Fact]
    public async Task Look_ShouldRetryWhenGameIgnoresCamera()
    {
        var game = new FakeActionGame { Yaw = 271 };
        game.AcceptsCamera = () => game.CameraMoves > 8;
        var outcome = await Run(game, new GameAction { Kind = "look", YawDeg = 80 });

        Assert.InRange(Math.Abs(CameraActions.Normalize(80 - game.Yaw)), 0, 3);
        Assert.NotNull(outcome.Details["yawAfter"]);
        Assert.False(outcome.Details.ContainsKey("warnings"));

        // 一直不接受时，照实说没转到位
        game.AcceptsCamera = () => false;
        outcome = await Run(game, new GameAction { Kind = "look", TurnDeg = 90 });
        Assert.InRange((double)outcome.Details["yawErrorDeg"]!, 85, 95);
        Assert.True(outcome.Details.ContainsKey("warnings"));
    }

    /// <summary>快转到位时的小幅微调没有反应，不代表朝向是假的，要接着转到位</summary>
    [Fact]
    public async Task Look_ShouldKeepTrustingYawAfterItMoved()
    {
        var ignored = 0;
        var game = new FakeActionGame { Yaw = 0, ActualCountsPerDegree = 6 };
        game.AcceptsCamera = () => Math.Abs(90 - game.Yaw) is > 8 or < 3 || ignored++ > 1;
        var outcome = await Run(game, new GameAction { Kind = "look", YawDeg = 90 });

        Assert.True(ignored > 0);
        Assert.InRange(Math.Abs(90 - game.Yaw), 0, 3);
        Assert.NotNull(outcome.Details["yawAfter"]);
    }

    /// <summary>没有小地图时读出的假朝向不变，画面却在转，只转一次，不能一直加量</summary>
    [Fact]
    public async Task Look_ShouldNotTurnAgainWhenYawIsFake()
    {
        var game = new FakeActionGame { FakeYaw = 10 };
        game.ThumbnailSource = () => Enumerable.Repeat((byte)(game.CameraMoves * 20), 64 * 36).ToArray();
        var outcome = await Run(game, new GameAction { Kind = "look", TurnDeg = 60 });

        Assert.InRange(game.Yaw, 55, 65);
        Assert.Null(outcome.Details["yawAfter"]);
    }

    [Fact]
    public void ToAngles_ShouldBeZeroAtCenterAndPositiveToRightAndUp()
    {
        Assert.Equal((0, 0), CameraActions.ToAngles(500, 500));
        var (turn, pitch) = CameraActions.ToAngles(1000, 0);
        Assert.InRange(turn, 34.5, 35.5);
        Assert.InRange(pitch, 17.5, 18.5);
    }

    /// <summary>垂直灵敏度与估计相差一倍时，也要靠画面把目标转到正中</summary>
    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    [InlineData(34)]
    public async Task LookAt_ShouldCenterTargetByImage(double pitchCounts)
    {
        using var scenery = CreateScenery();
        var game = new FakeActionGame { Scenery = scenery, ActualPitchCountsPerDegree = pitchCounts };
        var (turn, pitch) = CameraActions.ToAngles(650, 330);
        var outcome = await Run(game, new GameAction { Kind = "look_at", X = 650, Y = 330 });

        Assert.Equal(true, outcome.Details["centered"]);
        Assert.InRange(game.Yaw - turn, -1, 1);
        Assert.InRange(game.Pitch - pitch, -1, 1);

        // 看不出目标在哪时不能说已对准
        outcome = await Run(new FakeActionGame(), new GameAction { Kind = "look_at", X = 650, Y = 330 });
        Assert.True(outcome.Completed);
        Assert.Null(outcome.Details["centered"]);
    }

    /// <summary>
    /// 实际灵敏度比初始估计低得多（2026-12-23 实机约为 2.6 倍）。先量出垂直方向动得少；
    /// 之后灵敏度学准了，垂直方向不能再补一次。
    /// 挪了几步后画面被挡住，剩下的只能推算
    /// </summary>
    [Theory]
    [InlineData(1, 0)]
    [InlineData(3, 0)]
    [InlineData(1, 2)] // 小地图朝向晚两拍才跟上
    public async Task LookAt_ShouldNotOvershootPitchAfterLearningGain(int visible, int yawLag)
    {
        using var scenery = CreateScenery();
        var game = new FakeActionGame { Scenery = scenery, ActualCountsPerDegree = 10.5, ActualPitchCountsPerDegree = 42, YawLag = yawLag };
        foreach (var isHidden in Enumerable.Repeat(false, visible + 1).Concat(Enumerable.Repeat(true, 20)))
        {
            game.HiddenFrames.Enqueue(isHidden);
        }

        await Run(game, new GameAction { Kind = "look_at", X = 800, Y = 700 });

        Assert.InRange(game.Pitch - CameraActions.ToAngles(800, 700).Pitch, -1.5, 1.5);
    }

    /// <summary>小地图把朝向认反、或突然跳到别的方向时，这次读数不能算，否则会以为目标到了画面外面，越转越远</summary>
    [Theory]
    [InlineData(40)] // 看着像转反了
    [InlineData(-20)] // 看着像多转了好几倍
    public async Task LookAt_ShouldIgnoreYawThatJumps(double yawNoise)
    {
        // 画面是空白的，跟踪不到目标，只能靠朝向和推算
        var game = new FakeActionGame { YawNoise = yawNoise };

        await Run(game, new GameAction { Kind = "look_at", X = 760, Y = 500 });

        Assert.InRange(game.Yaw - CameraActions.ToAngles(760, 500).Turn, -2, 2);
    }

    /// <summary>
    /// 目标下面紧挨着近处的窗台，镜头转动时窗台在画面上只移动约三分之一。
    /// 已经知道目标会动多少时，不能认成窗台，否则会以为转少了而转过头
    /// </summary>
    [Fact]
    public void Tracker_ShouldNotFollowNearbyLedge()
    {
        using var scenery = CreateScenery(1, 500);
        using var ledge = CreateScenery(2);
        using var mask = new Mat(TargetTracker.FrameSize, MatType.CV_8UC1, Scalar.Black);
        Cv2.Rectangle(mask, new Rect(0, 360, 960, 180), Scalar.White, -1);
        var game = new FakeActionGame { Scenery = scenery, Ledge = (ledge, mask) };
        var (turn, pitch) = CameraActions.ToAngles(640, 660);
        using var before = game.ReadGrayFrame();
        using var tracker = new TargetTracker(before, turn, pitch);
        game.MoveCamera(0, (int)(7 * game.ActualPitchCountsPerDegree));
        game.Yaw = 9;
        using var after = game.ReadGrayFrame();

        bool IsTarget((double Turn, double Pitch) x) => Math.Abs(x.Turn - (turn - 9)) < 1.5 && Math.Abs(x.Pitch - (pitch + 7)) < 1.5;
        var free = tracker.Locate(after, turn - 9, pitch + 7);
        Assert.False(free is { } place && IsTarget(place));
        Assert.True(tracker.Locate(after, turn - 9, pitch + 7, IsTarget) is { } found && IsTarget(found));
    }

    [Fact]
    public async Task LookAround_ShouldReturnToStart()
    {
        var game = new FakeActionGame { Yaw = 30 };
        var outcome = await Run(game, new GameAction { Kind = "look_around" });
        Assert.Equal("around", Assert.Single(outcome.Images).Label);
        Assert.Equal(6, game.AroundCaptions.Count);
        var yaws = Assert.IsType<List<double?>>(outcome.Details["yaws"]);
        for (var i = 0; i < 6; i++)
        {
            Assert.InRange(Math.Abs(CameraActions.Normalize(yaws[i]!.Value - 30 - i * 60)), 0, 6);
            Assert.EndsWith($"yawDeg {yaws[i]}", game.AroundCaptions[i]);
        }

        Assert.InRange(Math.Abs(CameraActions.Normalize(game.Yaw - 30)), 0, 6);
    }

    /// <summary>蓄满的特效会盖住画面一会儿，要等它散开再校正；一直看不见就要提醒</summary>
    [Theory]
    [InlineData(0, 0, 0, true)]
    [InlineData(1, 3, 2, true)] // 挪的时候才盖上来，小地图朝向又在漂，推算会偏
    [InlineData(2, 3, 3, true)]
    [InlineData(2, 1000, 0, null)] // 挪完再没看清，不能说已对准
    [InlineData(0, 1000, 0, null)]
    public async Task AimShot_ShouldCenterAgainAfterEnteringAimMode(int visible, int hidden, double yawNoise, bool? centered)
    {
        using var scenery = CreateScenery();
        var game = new FakeActionGame { Scenery = scenery, YawNoise = yawNoise };
        game.KeyPressed = key =>
        {
            if (key == User32.VK.VK_R && game.Pressed.Count == 1)
            {
                game.MoveCamera(-16, 80);
                foreach (var isHidden in Enumerable.Repeat(false, visible).Concat(Enumerable.Repeat(true, hidden)))
                {
                    game.HiddenFrames.Enqueue(isHidden);
                }
            }
        };
        var (turn, pitch) = CameraActions.ToAngles(600, 380);
        var outcome = await Run(game, new GameAction { Kind = "aim_shot", X = 600, Y = 380, Seconds = 0.2 });

        Assert.Equal(centered, outcome.Details["centered"]);
        Assert.Equal(centered is null, outcome.Details.TryGetValue("warnings", out var warnings) && ((IEnumerable<string>)warnings!).Any(x => x.Contains("准星")));
        if (centered is null)
        {
            return;
        }

        Assert.InRange(game.Yaw - turn, -1, 1);
        Assert.InRange(game.Pitch - pitch, -1, 1);
    }

    [Fact]
    public void Tracker_ShouldNotMatchUnrelatedImage()
    {
        using var before = CreateScenery(1);
        using var after = CreateScenery(2);
        using var tracker = new TargetTracker(before, 5, 5);
        Assert.Null(tracker.Locate(after, 0, 0));
    }

    /// <summary>随机色块组成的画面，处处都有可辨认的纹理</summary>
    private static Mat CreateScenery(int seed = 1, int count = 1500)
    {
        var random = new Random(seed);
        var image = new Mat(TargetTracker.FrameSize, MatType.CV_8UC1, Scalar.Gray);
        for (var i = 0; i < count; i++)
        {
            var rect = new Rect(random.Next(960), random.Next(540), random.Next(10, 50), random.Next(10, 50));
            Cv2.Rectangle(image, rect, new Scalar(random.Next(256)), -1);
        }

        return image;
    }
}
