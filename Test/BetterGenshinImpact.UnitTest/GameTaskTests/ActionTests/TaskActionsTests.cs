using System.Diagnostics;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.AutoGeniusInvokation.Exception;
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

    /// <summary>
    /// 秘境、对话里打不开大地图。这时交给官方去传，它会“返回主界面”，把人带出秘境，所以自己按一次地图键没反应就照实报错
    /// </summary>
    [Theory]
    [InlineData(FrameScenes.Domain)]
    [InlineData(FrameScenes.Dialog)]
    public async Task Teleport_ShouldGiveUp_WhenMapStaysClosed(string scene)
    {
        var isHandedOver = false;
        var game = new FakeActionGame { State = () => FakeActionGame.Scene(scene) };
        game.BuiltInTask = _ => Task.FromResult(isHandedOver = true);

        var outcome = await Run(game, new GameAction { Kind = "teleport", To = "statue" });

        Assert.False(isHandedOver);
        Assert.Equal([User32.VK.VK_M], game.Pressed);
        Assert.Equal(ActionStopReasons.Failed, outcome.StopReason);
        Assert.Contains("开不了大地图", (string)outcome.Details["problem"]!);
        Assert.False(outcome.Details.ContainsKey("to"));
    }

    /// <summary>没认出是哪里，但按一次地图键就打开了；停在菜单里的，先按 Esc 回去。都照常传送</summary>
    [Theory]
    [InlineData(FrameScenes.Unknown, User32.VK.VK_M, FrameScenes.Map)]
    [InlineData(FrameScenes.Menu, User32.VK.VK_ESCAPE, FrameScenes.World)]
    public async Task Teleport_ShouldGoOn_WhenMapCanOpen(string start, User32.VK key, string next)
    {
        var scene = start;
        var startedAt = string.Empty;
        var game = new FakeActionGame { State = () => FakeActionGame.Scene(scene) };
        game.KeyPressed = _ => scene = next;
        game.BuiltInTask = _ => Task.FromResult(startedAt = scene);

        var outcome = await Run(game, new GameAction { Kind = "teleport", To = "雪山" });

        Assert.True(outcome.Completed);
        Assert.Equal([key], game.Pressed);
        Assert.Equal(next, startedAt);
    }

    /// <summary>普通秘境里大地图打得开，会直接离开秘境。照常传送，但要提醒；从大世界动身的不提</summary>
    [Theory]
    [InlineData(FrameScenes.Domain, true)]
    [InlineData(FrameScenes.World, false)]
    public async Task Teleport_ShouldWarn_WhenLeavingDomain(string start, bool isWarned)
    {
        var scene = start;
        var game = new FakeActionGame { State = () => FakeActionGame.Scene(scene) };
        game.KeyPressed = _ => scene = FrameScenes.Map;
        game.BuiltInTask = _ => Task.FromResult(scene = FrameScenes.World);

        var outcome = await Run(game, new GameAction { Kind = "teleport", To = "雪山" });

        Assert.True(outcome.Completed);
        Assert.Equal(isWarned, outcome.Details.ContainsKey("warnings"));
    }

    /// <summary>落地就进了剧情，左上角一直没有派蒙，官方会一直等到时限</summary>
    [Fact]
    public async Task Teleport_ShouldFinish_WhenLandingInStory()
    {
        var scene = FrameScenes.World;
        var game = new FakeActionGame { State = () => FakeActionGame.Scene(scene), Position = new MapPoint("Teyvat", -1019, 1177) };
        game.BuiltInTask = async token =>
        {
            foreach (var next in new[] { FrameScenes.Map, FrameScenes.Loading, FrameScenes.Dialog })
            {
                scene = next;
                await Task.Delay(next == FrameScenes.Dialog ? 20000 : 400, token);
            }
        };

        var outcome = await Run(game, new GameAction { Kind = "teleport", To = "statue" }).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(outcome.Completed);
        Assert.Equal("statue旁边的锚点", outcome.Details["to"]);
        Assert.Equal(FrameScenes.Dialog, outcome.Details["landed"]);
        Assert.Empty(game.Pressed); // 在剧情里，走不到神像跟前
    }

    /// <summary>什么时候才算落地。w 大世界，m 地图，l 加载，b 黑屏，t 剧情，d 秘境，u 认不出</summary>
    [Theory]
    [InlineData('w', "mmllttt", true)]
    [InlineData('w', "mmbddd", true)]
    [InlineData('w', "mmutttttttttt", true)] // 很短的加载漏看了，多看几次才算
    [InlineData('w', "mmttt", false)]
    [InlineData('w', "tttttttttttt", false)] // 地图还没打开，是动身前的剧情
    [InlineData('w', "mmllttmmddd", false)] // 没传成，官方又打开了地图
    [InlineData('w', "mmllttuttu", false)] // 一闪而过的不算
    [InlineData('d', "mmdddddddddddd", false)] // 本来就在秘境里，地图关了还是原来的画面
    [InlineData('d', "mmllddd", true)]
    public void LandingWatch_ShouldNotTakeStartForLanding(char start, string seen, bool expected)
    {
        var watch = new LandingWatch(ToState(start).Scene);
        Assert.Equal(expected, seen.Select(x => watch.IsLanded(ToState(x))).ToList()[^1]);

        static FrameState ToState(char x) => new()
        {
            Scene = x switch
            {
                'w' => FrameScenes.World, 'm' => FrameScenes.Map, 'l' => FrameScenes.Loading, 't' => FrameScenes.Dialog, 'd' => FrameScenes.Domain, _ => FrameScenes.Unknown
            },
            Blank = x == 'b'
        };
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
            await new TaskActions(game, Points) { HealTime = TimeSpan.Zero }.TeleportAsync(
                new GameAction { Kind = "teleport", To = "statue" }, FakeActionGame.World(), guard, outcome);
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

    /// <summary>秘境里有人倒下，官方照样要去神像，地图打不开就会退出秘境。看到倒下就停手，不等它去</summary>
    [Fact]
    public async Task Fight_ShouldStopAtOnce_WhenDefeatedInDomain()
    {
        var scene = FrameScenes.Domain;
        var game = new FakeActionGame { State = () => FakeActionGame.Scene(scene) };
        game.BuiltInTask = async token =>
        {
            scene = FrameScenes.Defeated;
            await Task.Delay(TimeSpan.FromSeconds(10), token);
        };
        var clock = Stopwatch.StartNew();

        var outcome = await Run(game, new GameAction { Kind = "fight" });

        Assert.InRange(clock.Elapsed.TotalSeconds, 0, 3);
        Assert.Equal(ActionStopReasons.Failed, outcome.StopReason);
        Assert.Contains("没有去七天神像", (string)outcome.Details["problem"]!);
    }

    /// <summary>
    /// 官方看到倒下马上按 Esc 关掉提示，我们可能没看到。它打不开地图后再按 Esc，弹出退出门，要赶在它点之前停手。
    /// 门后面的秘境图标可能还认得出。有一次没截到画面，接着看
    /// </summary>
    [Theory]
    [InlineData(FrameScenes.Menu)]
    [InlineData(FrameScenes.Domain)]
    public async Task Fight_ShouldStopBeforeLeavingDomain_WhenDefeatWasMissed(string sceneWithDoor)
    {
        var scene = FrameScenes.Domain;
        var (looks, hasLeft) = (0, false);
        var game = new FakeActionGame
        {
            State = () => FakeActionGame.Scene(scene),
            ExitDoor = () => ++looks > 1 ? true : throw new InvalidOperationException("没截到")
        };
        game.BuiltInTask = async token =>
        {
            scene = sceneWithDoor;
            await Task.Delay(TimeSpan.FromSeconds(3), token);
            hasLeft = true;
        };

        var outcome = await Run(game, new GameAction { Kind = "fight" });

        Assert.False(hasLeft);
        Assert.Contains("没有去七天神像", (string)outcome.Details["problem"]!);
    }

    /// <summary>
    /// 开打时看不出人在哪：换到倒下的角色弹出了复苏提示，开着菜单，或刚进秘境还在加载。提示和菜单先关掉再看。
    /// 秘境里照样要停手；后来看到是大世界的，由官方去神像
    /// </summary>
    [Theory]
    [InlineData(FrameScenes.Defeated, FrameScenes.Domain, true)]
    [InlineData(FrameScenes.Menu, FrameScenes.Domain, true)]
    [InlineData(FrameScenes.Loading, FrameScenes.Domain, true)]
    [InlineData(FrameScenes.Defeated, FrameScenes.World, false)]
    [InlineData(FrameScenes.Loading, FrameScenes.World, false)]
    [InlineData(FrameScenes.Unknown, FrameScenes.World, false)]
    public async Task Fight_ShouldFindOutWhereItIs(string start, string place, bool isStopped)
    {
        var isClosedFirst = start is FrameScenes.Defeated or FrameScenes.Menu;
        var (scene, sceneAtStart) = (start, "");
        var game = new FakeActionGame { State = () => FakeActionGame.Scene(scene) };
        game.KeyPressed = _ => scene = place;
        game.BuiltInTask = async token =>
        {
            sceneAtStart = scene;
            await Task.Delay(200, token);
            scene = place;
            await Task.Delay(500, token);
            scene = FrameScenes.Defeated;
            await Task.Delay(1000, token);
            throw new RetryException("检测到复苏界面，存在角色被击败，前往七天神像复活");
        };

        var outcome = await Run(game, new GameAction { Kind = "fight" });

        Assert.Equal(isStopped, ((string)outcome.Details["problem"]!).Contains("没有去七天神像"));
        Assert.Equal(isClosedFirst ? place : start, sceneAtStart);
        User32.VK[] pressed = isClosedFirst ? [User32.VK.VK_ESCAPE] : [];
        Assert.Equal(pressed, game.Pressed);
    }

    /// <summary>全队倒下时复苏界面按 Esc 关不掉，大世界里也一样。不开打，直接说该点“复苏”</summary>
    [Fact]
    public async Task Fight_ShouldAskToRevive_WhenWholePartyIsDown()
    {
        var hasFought = false;
        var game = new FakeActionGame { State = () => FakeActionGame.Scene(FrameScenes.Defeated) };
        game.BuiltInTask = _ => { hasFought = true; return Task.CompletedTask; };

        var outcome = await Run(game, new GameAction { Kind = "fight" });

        Assert.False(hasFought);
        Assert.Contains("点“复苏”", (string)outcome.Details["problem"]!);
    }

    /// <summary>打完前官方会开一下队伍界面，看还在不在战斗，不能当成要退出秘境</summary>
    [Fact]
    public async Task Fight_ShouldGoOn_WhenMenuIsNotExit()
    {
        var scene = FrameScenes.Domain;
        var game = new FakeActionGame { State = () => FakeActionGame.Scene(scene) };
        game.BuiltInTask = async token =>
        {
            scene = FrameScenes.Menu;
            await Task.Delay(500, token);
            scene = FrameScenes.Domain;
        };

        Assert.True((await Run(game, new GameAction { Kind = "fight" })).Completed);
    }

    /// <summary>大世界里由官方去神像。它不管传没传成都说同一句，要提醒看画面</summary>
    [Fact]
    public async Task Fight_ShouldLetOfficialRecover_WhenDefeatedInWorld()
    {
        var scene = FrameScenes.World;
        var game = new FakeActionGame { State = () => FakeActionGame.Scene(scene) };
        game.BuiltInTask = async token =>
        {
            scene = FrameScenes.Defeated;
            await Task.Delay(500, token);
            throw new RetryException("检测到复苏界面，存在角色被击败，前往七天神像复活");
        };

        var outcome = await Run(game, new GameAction { Kind = "fight" });

        var problem = (string)outcome.Details["problem"]!;
        Assert.StartsWith("检测到复苏界面", problem);
        Assert.Contains("以画面为准", problem);
    }

    /// <summary>官方有没人等的走位任务：按下方向键，过一秒再抬起，中途取消就不抬了。战斗正常打完不能取消它</summary>
    [Theory]
    [InlineData(FrameScenes.World)]
    [InlineData(FrameScenes.Domain)]
    public async Task Fight_ShouldLetLeftoverTaskReleaseKey(string scene)
    {
        var leftover = Task.CompletedTask;
        var game = new FakeActionGame { State = () => FakeActionGame.Scene(scene) };
        game.BuiltInTask = token =>
        {
            leftover = Task.Delay(500, token);
            return Task.CompletedTask;
        };

        Assert.True((await Run(game, new GameAction { Kind = "fight" })).Completed);

        await leftover; // 被取消时会抛异常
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
