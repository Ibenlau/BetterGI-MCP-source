using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Observation;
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

    /// <summary>从脚下朝一个方向（正前方为 0，向右为正）铺出去的一串星光，一闪一闪，每看一次有三分之一是灭的</summary>
    /// <param name="direction">方向，度</param>
    /// <param name="reach">铺多远，1080p 画面的像素</param>
    private static Func<GuideTrail> Blink(double direction, int reach)
    {
        var looks = 0;
        return () =>
        {
            looks++;
            return Look(Enumerable.Range(1, reach / 30).Where(i => i % 3 != looks % 3).Select(i => GetPoint(direction, i * 30)));
        };
    }

    private static Point GetPoint(double direction, double distance) =>
        new(960 + distance * Math.Sin(direction * Math.PI / 180), 760 - distance * Math.Cos(direction * Math.PI / 180));

    /// <summary>镜头压到底时，从脚下朝一个方向铺出去的星光</summary>
    private static Func<GuideTrail> BlinkFromAbove(double direction, Func<bool>? isLit = null)
    {
        var looks = 0;
        return () =>
        {
            looks++;
            var points = Enumerable.Range(2, 10).Where(i => i % 3 != looks % 3).Select(i => GetPoint(direction, i * 30) + new Point(0, 560 - 760));
            return Look(isLit?.Invoke() == false ? [] : points, true);
        };
    }

    private static GuideTrail Look(IEnumerable<Point> sparks, bool fromAbove = false)
    {
        using var frame = new Mat(1080, 1920, MatType.CV_8UC3, new Scalar(70, 60, 55));
        foreach (var spark in sparks)
        {
            Cv2.Circle(frame, spark, 4, Spark, -1);
        }

        return GuideTrail.Find(frame, fromAbove);
    }

    /// <summary>按 V 之前没有、按完才亮起来的才是星光；本来就在的不算，哪怕有几颗忽明忽暗</summary>
    [Fact]
    public void Confirm_ShouldCompareWithFrameBeforePressing()
    {
        var points = Enumerable.Range(1, 12).Select(i => GetPoint(0, i * 30)).ToList();
        var lit = Look(points);

        Assert.True(GuideTrail.Confirm([lit, lit], Look([])).IsFound);
        Assert.False(GuideTrail.Confirm([lit, lit], lit).IsFound);
        // 按之前只差中间两颗没认到，断成两截不算一串；其余的都没变
        Assert.False(GuideTrail.Confirm([lit, lit], Look(points.Where((_, i) => i is not (3 or 4)))).IsFound);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(120)]
    [InlineData(-90)]
    [InlineData(175)]
    public void GetTurnFromAbove_ShouldTellWhichSideTheRouteStarts(double direction)
    {
        var trail = BlinkFromAbove(direction)();

        Assert.True(trail.IsFound);
        Assert.InRange(Math.Abs(CameraActions.Normalize(trail.GetTurnFromAbove() - direction)), 0, 3);
    }

    [Fact]
    public void Draw_ShouldMarkTheRouteAndEnlargeMinimap()
    {
        using var frame = new Mat(1080, 1920, MatType.CV_8UC3, Scalar.Black);
        Cv2.Rectangle(frame, new Rect(62, 19, 212, 212), Scalar.White, -1);
        using var image = new Mat(540, 960, MatType.CV_8UC3, Scalar.Black);

        GuideSight.Draw(frame, image, BlinkFromAbove(0)());

        Assert.Equal(new Vec3b(255, 255, 255), image.At<Vec3b>(430, 110));
        // 箭头从脚下往正上方
        Assert.Equal(new Vec3b(255, 0, 255), image.At<Vec3b>(250, 480));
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

    /// <summary>草地上的花只比草黄一点，不像星光自己会发光（2026-12-23 实机把花丛、屋顶认成了星光）</summary>
    [Fact]
    public void Find_ShouldIgnoreFlowersOnGrass()
    {
        using var frame = new Mat(1080, 1920, MatType.CV_8UC3, new Scalar(60, 190, 160));
        for (var i = 1; i < 12; i++)
        {
            Cv2.Circle(frame, GetPoint(-30, i * 40), 4, new Scalar(120, 235, 235), -1);
        }

        Assert.False(GuideTrail.Find(frame).IsFound);
    }

    /// <summary>跑过之后角色右边有一条橙黄的体力条，描边的颜色和星光一样</summary>
    [Fact]
    public void Find_ShouldIgnoreStaminaBar()
    {
        using var frame = new Mat(1080, 1920, MatType.CV_8UC3, new Scalar(110, 100, 100));
        Cv2.Ellipse(frame, new Point(960, 560), new Size(100, 100), 0, -35, 35, new Scalar(0, 190, 255), 9, LineTypes.AntiAlias);

        Assert.False(GuideTrail.Find(frame).IsFound);
    }

    /// <summary>直走一段就急转弯，弯后面的星光往旁边铺得很长。只算到拐弯处，不然会走过头撞墙（2026-12-23 蒙德城实机）</summary>
    [Fact]
    public void FromPoints_ShouldMeasureReachUntilBend()
    {
        List<Point2d> straight = [new(470, 340), new(468, 310), new(466, 280), new(470, 255)];
        var bend = Enumerable.Range(1, 8).Select(i => new Point2d(470 + i * 35, 250));

        var trail = GuideTrail.FromPoints([.. straight, .. bend]);

        Assert.Equal(12, trail.Count);
        Assert.InRange(trail.Reach, 200, 400);
    }

    [Theory]
    [InlineData("高处 30m", 30, "高处")]
    [InlineData("▼低处 43m", 43, "低处")]
    [InlineData("28m", 28, null)]
    public void ReadDistance_ShouldReadQuestDistance(string line, int meters, string? height)
    {
        Assert.Equal((meters, height), GuideActions.ReadDistance(["前往至冬宫", line]));
    }

    /// <summary>附近的任务排在下面、没有距离，不能和在追踪的那个的距离配在一起（2026-12-30 实机）</summary>
    [Theory]
    [InlineData("送人回家", "送人回家", "8046m", "动物密友", "给小狗喂食")]
    [InlineData("前往花羽会", "特拉洛坎的失翼者", "前往花羽会", "▼低处 43m", "动物密友", "给小狗喂食")]
    [InlineData("给小狗喂食", "动物密友", "给小狗喂食")]
    [InlineData("送人回家", "8046m", "送人回家")]
    [InlineData(null, "8046m")]
    public void ReadTrackedQuest_ShouldMatchDistance(string? expected, params string[] lines)
    {
        Assert.Equal(expected, GuideActions.ReadTrackedQuest(lines));
    }

    /// <summary>走远后附近的任务从任务栏消失，在追踪的没变，不能当成任务变了</summary>
    [Fact]
    public async Task FollowGuide_ShouldIgnoreNearbyQuestGoingAway()
    {
        var walks = 0;
        var game = new FakeActionGame
        {
            Trail = Blink(0, 300),
            QuestLines = () => walks switch
            {
                0 => ["前往至冬宫", "30m", "动物密友", "给小狗喂食"],
                1 => ["前往至冬宫", "20m"],
                _ => ["前往至冬宫", "3m"]
            },
            ThumbnailSource = () => Enumerable.Repeat((byte)(walks * 90), 64 * 36).ToArray()
        };
        game.KeyPressed = key => walks += key == User32.VK.VK_W ? 1 : 0;

        var outcome = await Run(game, new GameAction { Kind = GameActionKinds.FollowGuide, Seconds = 15 });

        Assert.Equal(("arrived", "前往至冬宫", 2), (outcome.Details["result"], outcome.Details["quest"], outcome.Details["rounds"]));
    }

    [Fact]
    public async Task FollowGuide_ShouldStopPressVTurnAndWalkUntilArrived()
    {
        var walked = false;
        var game = new FakeActionGame
        {
            Trail = Blink(66, 300),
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
        // 没读到距离先按一次开始追踪，平视、俯视各再按一次
        Assert.Equal(3, game.Pressed.Count(x => x == User32.VK.VK_V));
        Assert.DoesNotContain(User32.VK.VK_W, game.Pressed);
        Assert.Equal(["guide", "after"], outcome.Images.Select(x => x.Label));
        Assert.Equal(false, outcome.Details["guideVisible"]);
    }

    /// <summary>
    /// 没有星光，只有一直亮着的金色小点（花、灯、窗户）时不能走：2026-12-23 实机在塔顶认错，走下去摔倒了
    /// </summary>
    [Fact]
    public async Task FollowGuide_ShouldNotWalkTowardDotsThatNeverBlink()
    {
        var dots = Enumerable.Range(1, 12).Select(i => GetPoint(0, i * 30)).ToList();
        var game = new FakeActionGame { Trail = () => Look(dots) };

        var outcome = await Run(game, new GameAction { Kind = GameActionKinds.FollowGuide, Seconds = 10 });

        Assert.Equal("no_trail", outcome.Details["result"]);
        Assert.DoesNotContain(User32.VK.VK_W, game.Pressed);
    }

    /// <summary>朝星光转过去却看不到了，多半是认错了，不能往前走</summary>
    [Fact]
    public async Task FollowGuide_ShouldNotWalkWhenTrailIsGoneAfterTurning()
    {
        FakeActionGame game = null!;
        var trail = Blink(60, 300);
        game = new FakeActionGame { Trail = () => Math.Abs(CameraActions.Normalize(game.Yaw)) < 2 ? trail() : default };

        var outcome = await Run(game, new GameAction { Kind = GameActionKinds.FollowGuide, Seconds = 10 });

        Assert.Equal(ActionStopReasons.GuideLost, outcome.StopReason);
        Assert.DoesNotContain(User32.VK.VK_W, game.Pressed);
    }

    /// <summary>路线在身后或侧面时平视看不到，从头顶往下看一眼就知道往哪转</summary>
    [Theory]
    [InlineData(-100)]
    [InlineData(170)]
    public async Task FollowGuide_ShouldLookDownForTrail(double route)
    {
        FakeActionGame game = null!;
        var trail = Blink(0, 300);
        game = new FakeActionGame
        {
            Trail = () => Math.Abs(CameraActions.Normalize(game.Yaw - route)) < 32 ? trail() : default,
            TrailFromAbove = BlinkFromAbove(route),
            QuestLines = () => ["前往至冬宫", game.Pressed.Contains(User32.VK.VK_W) ? "3m" : "30m"]
        };

        var outcome = await Run(game, new GameAction { Kind = GameActionKinds.FollowGuide, Seconds = 10 });

        Assert.Equal("arrived", outcome.Details["result"]);
        Assert.InRange(Math.Abs(CameraActions.Normalize(game.Yaw - route)), 0, 5);
        Assert.True(game.PitchCounts > 0, "应把镜头往下压");
        Assert.Contains(User32.VK.VK_MBUTTON, game.Pressed);
        Assert.Equal(["after"], outcome.Images.Select(x => x.Label));
    }

    /// <summary>俯视看到了，转过去平视却看不到：不走，但告诉模型路线在哪个方位</summary>
    [Fact]
    public async Task FollowGuide_ShouldReportHeading_WhenTrailIsOnlySeenFromAbove()
    {
        var game = new FakeActionGame { TrailFromAbove = BlinkFromAbove(90), QuestLines = () => ["前往至冬宫", "30m"] };

        var outcome = await Run(game, new GameAction { Kind = GameActionKinds.FollowGuide, Seconds = 10 });

        Assert.Equal(("no_trail", true), (outcome.Details["result"], outcome.Details["guideVisible"]));
        Assert.InRange((double)outcome.Details["guideYawDeg"]!, 86, 94);
        Assert.DoesNotContain(User32.VK.VK_W, game.Pressed);
    }

    /// <summary>
    /// 只看不走。任务没在追踪时第一次按 V 只是开始追踪，要再按一次才有星光（2026-12-27 实机截图）。
    /// 看完镜头要回正，方向和原来一样
    /// </summary>
    [Fact]
    public async Task LookOnly_ShouldTrackLookDownAndRestoreCamera()
    {
        FakeActionGame game = null!;
        int Presses() => game.Pressed.Count(x => x == User32.VK.VK_V);
        game = new FakeActionGame
        {
            Yaw = 40,
            TrailFromAbove = BlinkFromAbove(-60, () => Presses() >= 2),
            QuestLines = () => Presses() == 0 ? ["特拉洛坎的失翼者", "前往花羽会", "[V]点击追踪"] : ["前往花羽会", "高处 29m"]
        };

        var outcome = await Run(game, new GameAction { Kind = GameActionKinds.FollowGuide, LookOnly = true });

        Assert.True(outcome.Completed);
        Assert.Equal(("looked", true, "前往花羽会"), (outcome.Details["result"], outcome.Details["guideVisible"], outcome.Details["quest"]));
        Assert.Equal((29, "高处"), (outcome.Details["distanceM"], outcome.Details["height"]));
        Assert.InRange((double)outcome.Details["guideYawDeg"]!, 336, 344);
        Assert.InRange(game.Yaw, 38, 42);
        Assert.Equal(User32.VK.VK_MBUTTON, game.Pressed[^1]);
        Assert.Equal(["guide"], outcome.Images.Select(x => x.Label));
        Assert.DoesNotContain(User32.VK.VK_W, game.Pressed);
    }

    /// <summary>走着走着攀上墙、滑翔、血条变红、离目标一下子远了，都马上停下交回</summary>
    [Theory]
    [InlineData("left_route", FrameMotions.Climb, false, 30, false)]
    [InlineData("low_health", null, true, 30, false)]
    [InlineData("left_route", null, false, 52, true)]
    public async Task FollowGuide_ShouldStopWhenInDanger(string expected, string? motion, bool isLow, int metersAfter, bool hasView)
    {
        var game = Walking();
        bool Walked() => game.Pressed.Contains(User32.VK.VK_W);
        game.State = () => new FrameState
        {
            Scene = FrameScenes.World, ActiveCharacter = 1, Motion = Walked() ? motion : null, LowHealth = Walked() && isLow ? true : null
        };
        game.QuestLines = () => ["前往至冬宫", Walked() ? $"高处 {metersAfter}m" : "30m"];

        var outcome = await Run(game, new GameAction { Kind = GameActionKinds.FollowGuide, Seconds = 15 });

        Assert.Equal((ActionStopReasons.GuideLost, expected, 1), (outcome.StopReason, outcome.Details["result"], outcome.Details["rounds"]));
        Assert.Empty(game.Held);
        Assert.Equal(hasView, outcome.Images.Any(x => x.Label == "guide"));
    }

    /// <summary>路线在侧面时横着铺得很长，转过去才看得出前面不远就要拐弯，走多久按转过之后的算</summary>
    [Fact]
    public async Task FollowGuide_ShouldWalkByTrailSeenAfterTurning()
    {
        FakeActionGame game = null!;
        var walked = 0d;
        Func<GuideTrail> side = Blink(-60, 510), ahead = Blink(0, 240);
        game = new FakeActionGame
        {
            Trail = () => Math.Abs(CameraActions.Normalize(game.Yaw)) < 5 ? side() : ahead(),
            QuestLines = () => ["与维多利亚对话", walked > 0 ? "3m" : "184m"],
            // 只记第一次：走到以后找提示时还会按
            KeyReleased = (key, seconds) => walked = key == User32.VK.VK_W && walked == 0 ? seconds : walked
        };

        await Run(game, new GameAction { Kind = GameActionKinds.FollowGuide, Seconds = 10 });

        Assert.InRange(walked, 0.7, 1.2);
    }

    /// <summary>走近的人头顶的名牌会落进任务栏那块区域，任务没变就不能算走到</summary>
    [Theory]
    [InlineData("time_up", "与维多利亚对话", "184m", "雷蒙德", "<西风骑士>")]
    [InlineData("quest_changed", "回去找凯瑟琳", "120m")]
    public async Task FollowGuide_ShouldTellQuestChangeFromNameplate(string expected, params string[] linesAfter)
    {
        var game = Walking();
        var walked = false;
        game.QuestLines = () => walked ? linesAfter : ["与维多利亚对话", "203m"];
        game.KeyPressed = key => walked |= key == User32.VK.VK_W;

        var outcome = await Run(game, new GameAction { Kind = GameActionKinds.FollowGuide, Seconds = 5 });

        Assert.Equal(expected, outcome.Details["result"]);
    }

    /// <summary>一直在走、一直没到的导航</summary>
    private static FakeActionGame Walking()
    {
        var shade = 0;
        return new FakeActionGame
        {
            Trail = Blink(0, 600),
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

    /// <summary>结束时那一次没认出距离，要报路上读到的，不能说成不知道</summary>
    [Fact]
    public async Task FollowGuide_ShouldKeepLastDistance_WhenFinalReadFails()
    {
        var game = Walking();
        var reads = 0;
        // 开始前读一次，走完一轮读一次，结束时再读一次
        game.QuestLines = () => ++reads < 3 ? ["前往至冬宫", "高处 30m"] : [];

        var outcome = await Run(game, new GameAction { Kind = GameActionKinds.FollowGuide, Seconds = 5 });

        Assert.Equal(3, reads);
        Assert.Equal((30, "高处"), (outcome.Details["distanceM"], outcome.Details["height"]));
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
