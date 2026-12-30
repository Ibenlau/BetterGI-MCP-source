using System.Diagnostics;
using BetterGenshinImpact.Core.Simulator.Extensions;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Observation;
using OpenCvSharp;
using Vanara.PInvoke;
using static BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests.ActionTestHelper;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests;

/// <summary>各类动作的主路径</summary>
public sealed class GameActionExecutorTests
{
    [Theory]
    [InlineData("scene", User32.VK.VK_T)]
    [InlineData("gadget", User32.VK.VK_Z)]
    public async Task UseSpecial_ShouldPressBoundKey(string target, User32.VK key)
    {
        var game = new FakeActionGame();
        await Run(game, new GameAction { Kind = "use_special", Target = target });
        Assert.Equal([key], game.Pressed);
        Assert.Empty(game.Held);
    }

    /// <summary>滑过头、提示消失后，要退回能交互的位置，秘境里也一样</summary>
    [Theory]
    [InlineData(FrameScenes.World)]
    [InlineData(FrameScenes.Domain)]
    public async Task Move_ShouldStepBackWhenPromptIsLost(string scene)
    {
        FakeActionGame game = null!;
        var reads = 0;
        game = new FakeActionGame
        {
            State = () => FakeActionGame.Playing(scene, game.Pressed.Contains(User32.VK.VK_S) || Interlocked.Increment(ref reads) == 3 ? "调查" : null)
        };
        var outcome = await Run(game, new GameAction { Kind = "move", Direction = "forward", Seconds = 2, StopAtPrompt = true });

        Assert.Equal("interact_prompt", outcome.StopReason);
        Assert.Equal([User32.VK.VK_W, User32.VK.VK_S], game.Pressed);
        Assert.Equal("调查", outcome.Details["prompt"]);
        Assert.Empty(game.Held);
    }

    [Fact]
    public async Task Move_ShouldHoldForRequestedTimeAndReleaseEverything()
    {
        var game = new FakeActionGame();
        var outcome = await Run(game, new GameAction { Kind = "move", Direction = "forward_left", Seconds = 0.5, Sprint = true, Jump = true });

        Assert.True(outcome.Completed);
        Assert.Equal([User32.VK.VK_W, User32.VK.VK_A, User32.VK.VK_RBUTTON, User32.VK.VK_SPACE], game.Pressed);
        Assert.Empty(game.Held);
        Assert.InRange((double)outcome.Details["seconds"]!, 0.45, 0.9);
        Assert.Empty(Assert.Single(game.HeldWhenObserved));
    }

    /// <summary>走了一段画面几乎没变，多半被挡住了，要说出来；很短的一步、连着做的不看</summary>
    [Fact]
    public async Task Move_ShouldReportStillView()
    {
        var game = new FakeActionGame();
        var move = new GameAction { Kind = "move", Direction = "forward", Seconds = 0.5 };
        Assert.Equal(true, (await Run(game, move)).Details["viewStill"]);

        game.ThumbnailSource = () => Enumerable.Repeat((byte)(game.Pressed.Count(x => x == User32.VK.VK_W) * 40), 64 * 36).ToArray();
        Assert.Equal(false, (await Run(game, move)).Details["viewStill"]);
        Assert.DoesNotContain("viewStill", (await Run(game, move with { Seconds = 0.2 })).Details.Keys);
        Assert.DoesNotContain("viewStill", (await Run(game, new GameAction { Kind = "sequence", Steps = [move] })).Details.Keys);
    }

    /// <summary>走完说清任务、距离和高低，不用再截小图；没有在追踪的任务时不说，转镜头也不说</summary>
    [Fact]
    public async Task Move_ShouldReportQuestDistance()
    {
        var game = new FakeActionGame();
        var move = new GameAction { Kind = "move", Direction = "forward", Seconds = 0.2 };
        Assert.DoesNotContain("distanceM", (await Run(game, move)).Details.Keys);

        game.QuestLines = () => ["聆听七七的故事", "高处 30m"];
        var details = (await Run(game, move)).Details;
        Assert.Equal(("聆听七七的故事", 30, "高处"), (details["quest"], details["distanceM"], details["height"]));
        Assert.DoesNotContain("distanceM", (await Run(game, new GameAction { Kind = "look", TurnDeg = 5 })).Details.Keys);
    }

    /// <summary>走到时间的同时才看到提示，也算因为提示停下，不能说成走完了</summary>
    [Fact]
    public async Task Move_ShouldReportPromptSeenAtTheEnd()
    {
        FakeActionGame game = null!;
        game = new FakeActionGame
        {
            State = () =>
            {
                if (!game.Held.Contains(User32.VK.VK_W))
                {
                    return FakeActionGame.World(game.Pressed.Count > 0 ? "调查" : null);
                }

                Thread.Sleep(500); // 这一次看得慢，看完时已经走到时间了
                return FakeActionGame.World("调查");
            }
        };
        var outcome = await Run(game, new GameAction { Kind = "move", Direction = "forward", Seconds = 0.3, StopAtPrompt = true });

        Assert.Equal("interact_prompt", outcome.StopReason);
        Assert.False(outcome.Completed);
        Assert.InRange((double)outcome.Details["seconds"]!, 0.25, 0.45);
    }

    [Theory]
    [InlineData(true, "interact_prompt")]
    [InlineData(false, null)]
    public async Task Move_ShouldStopWhenPromptAppears(bool stopAtPrompt, string? reason)
    {
        var reads = 0;
        var game = new FakeActionGame { State = () => FakeActionGame.World(Interlocked.Increment(ref reads) > 2 ? "调查" : null) };
        var outcome = await Run(game, new GameAction { Kind = "move", Direction = "forward", Seconds = 1, StopAtPrompt = stopAtPrompt });

        Assert.Equal(reason, outcome.StopReason);
        Assert.Equal(reason is null, outcome.Completed);
        Assert.Empty(game.Held);
    }

    [Fact]
    public async Task Move_ShouldStopWhenSceneChanges()
    {
        var reads = 0;
        var game = new FakeActionGame
        {
            State = () => FakeActionGame.Scene(Interlocked.Increment(ref reads) > 2 ? FrameScenes.Dialog : FrameScenes.World)
        };
        var outcome = await Run(game, new GameAction { Kind = "move", Direction = "forward", Seconds = 3 });
        Assert.Equal("scene_changed", outcome.StopReason);
        Assert.InRange((double)outcome.Details["seconds"]!, 0, 1);
    }

    [Fact]
    public async Task ElementalSight_ShouldObserveWhileHolding()
    {
        var game = new FakeActionGame();
        var outcome = await Run(game, new GameAction { Kind = "elemental_sight", Seconds = 0.5 });

        Assert.Equal("elemental_sight", Assert.Single(outcome.Images).Label);
        Assert.Equal([User32.VK.VK_MBUTTON], Assert.Single(game.HeldWhenObserved));
        Assert.Empty(game.Held);
    }

    [Fact]
    public async Task AimShot_ShouldObserveBeforeAndAfterShot()
    {
        var game = new FakeActionGame();
        // 真实游戏进入瞄准时镜头会偏几度
        game.KeyPressed = key => game.Yaw += key == User32.VK.VK_R && game.Pressed.Count == 1 ? -4 : 0;
        var outcome = await Run(game, new GameAction { Kind = "aim_shot", X = 600, Y = 400, Seconds = 0.2 });

        Assert.Equal(["before_release", "after_shot"], outcome.Images.Select(x => x.Label));
        Assert.Equal([User32.VK.VK_R, User32.VK.VK_LBUTTON, User32.VK.VK_R], game.Pressed);
        Assert.Equal([User32.VK.VK_LBUTTON], game.HeldWhenObserved[0]);
        Assert.Empty(game.HeldWhenObserved[1]);
        Assert.InRange(game.Yaw, 7, 10);
    }

    /// <summary>瞄准到一半出错，要把弓放下；急停、失焦之后不能再按键，要如实说还在瞄准</summary>
    [Fact]
    public async Task AimShot_ShouldNotLeaveCharacterAiming()
    {
        FakeActionGame game = null!;
        game = new FakeActionGame { State = () => game.Pressed.Contains(User32.VK.VK_LBUTTON) ? throw new InvalidOperationException("截图失败") : FakeActionGame.World() };
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(game, new GameAction { Kind = "aim_shot", Seconds = 0.2 }));
        Assert.Equal([User32.VK.VK_R, User32.VK.VK_LBUTTON, User32.VK.VK_R], game.Pressed);
        Assert.Empty(game.Held);

        game = new FakeActionGame();
        game.KeyPressed = key => game.StopReason = key == User32.VK.VK_LBUTTON ? "focus_lost" : null;
        var outcome = await Run(game, new GameAction { Kind = "aim_shot", Seconds = 1 });
        Assert.Equal("focus_lost", outcome.StopReason);
        Assert.Equal([User32.VK.VK_R, User32.VK.VK_LBUTTON], game.Pressed);
        Assert.Empty(game.Held);
        Assert.Equal(true, outcome.Details["aiming"]);
        Assert.Contains("瞄准", Assert.Single(Warnings(outcome)));
    }

    [Fact]
    public async Task SwitchCharacter_ShouldVerifyAndRetryOnce()
    {
        var game = new FakeActionGame();
        game.State = () => FakeActionGame.World(active: game.Pressed.Count >= 2 ? 3 : 1);
        var outcome = await Run(game, new GameAction { Kind = "switch_character", Slot = 3 });
        Assert.Equal([User32.VK.VK_3, User32.VK.VK_3], game.Pressed);
        Assert.Equal(true, outcome.Details["switched"]);

        // 读不出时不能说成功，也不能说失败
        var unreadable = new FakeActionGame { State = () => FakeActionGame.World(active: null) };
        outcome = await Run(unreadable, new GameAction { Kind = "switch_character", Slot = 3 });
        Assert.Null(outcome.Details["switched"]);
    }

    /// <summary>界面识别可能出错，只提醒不阻拦</summary>
    [Theory]
    [InlineData("look", FrameScenes.Menu)]
    [InlineData("jump", FrameScenes.Loading)]
    [InlineData("interact", FrameScenes.World)]
    [InlineData("attack", FrameScenes.Dialog)]
    [InlineData("move", FrameScenes.Map)]
    [InlineData("click_ui", FrameScenes.World)]
    [InlineData("back", FrameScenes.World)]
    [InlineData("open", FrameScenes.Dialog)]
    public async Task UnexpectedScene_ShouldWarnAndGoOn(string kind, string scene)
    {
        var game = new FakeActionGame { State = () => FakeActionGame.Scene(scene) };
        game.MoveCursor(500, 500);
        var outcome = await Run(game, new GameAction { Kind = kind, TurnDeg = 10, Direction = "forward", Seconds = 0.3, X = 500, Y = 500, Menu = "map" });

        Assert.True(outcome.Completed);
        Assert.Single(Warnings(outcome));
        Assert.True(game.Pressed.Count + game.CameraMoves > 0);
    }

    [Fact]
    public async Task StaleFrameOrPromptMismatch_ShouldOnlyWarn()
    {
        var game = new FakeActionGame { State = () => FakeActionGame.World("拾取 甜甜花") };
        game.FrameScenes[5] = FrameScenes.Map;
        var outcome = await Run(game, new GameAction { Kind = "interact", Prompt = "调查", FrameId = 5 });
        Assert.Equal([User32.VK.VK_F], game.Pressed);
        Assert.Equal(2, Warnings(outcome).Count);

        game.FrameScenes[6] = FrameScenes.World;
        Assert.Empty(Warnings(await Run(game, new GameAction { Kind = "interact", Prompt = "甜甜花", FrameId = 6 })));
    }

    [Fact]
    public async Task Interact_ShouldDetectDialogAdvance()
    {
        var game = new FakeActionGame { State = () => FakeActionGame.Scene(FrameScenes.Dialog) };
        Assert.Equal(false, (await Run(game, new GameAction { Kind = "interact" })).Details["changed"]);

        game.KeyPressed = _ => game.Thumbnail = Enumerable.Repeat((byte)200, 64 * 36).ToArray();
        Assert.Equal(true, (await Run(game, new GameAction { Kind = "interact" })).Details["changed"]);
    }

    /// <summary>
    /// 暂停中给棋子下命令，只多出一面小旗、一条路线，也要报变了：路线可能画在一直闪的棋子身上，也可能离点击处很远。
    /// 点击处本来就在闪、远处的雾慢慢变浓、点完一闪就消失的波纹，都不算
    /// </summary>
    [Theory]
    [InlineData(true, false, false, false, false, false, true)]
    [InlineData(false, true, false, false, false, false, false)]
    [InlineData(false, true, true, false, false, false, true)]
    [InlineData(false, false, false, true, false, false, true)]
    [InlineData(false, false, false, false, true, false, false)]
    [InlineData(false, false, false, false, false, true, false)]
    [InlineData(false, false, false, false, false, false, false)]
    public async Task ClickUi_ShouldNoticeSmallMarkButNotAnimation(bool addsMark, bool isAnimated, bool drawsLine, bool drawsFarLine, bool fogCreeps, bool flashesOnce, bool changed)
    {
        var reads = 0;
        var clicked = false;
        var game = new FakeActionGame { State = () => FakeActionGame.Scene(FrameScenes.Menu) };
        game.KeyPressed = key => clicked |= key == User32.VK.VK_LBUTTON;
        game.DetailSource = () =>
        {
            var read = reads++;
            var image = new byte[ActionTools.DetailWidth * ActionTools.DetailHeight];
            // 点击处（96,54）旁边一块 10×10 的特效每次都闪一下
            if (isAnimated && read % 2 == 1)
            {
                Fill(image, 92, 48, 10, 200);
            }

            // 点完多出一面 3×3 的小旗，只占全图的 0.04%
            if (addsMark && clicked)
            {
                Fill(image, 90, 50, 3, 200);
            }

            // 点完从左边画来一条白色路线，横穿点击处那块一直在闪的特效
            if (drawsLine && clicked)
            {
                Array.Fill(image, (byte)250, 54 * ActionTools.DetailWidth + 70, 40);
            }

            // 点完在远处画出一条路线，点击处一点没变
            if (drawsFarLine && clicked)
            {
                Array.Fill(image, (byte)120, 15 * ActionTools.DetailWidth + 20, 30);
            }

            // 远处一大团雾每半秒浓一点
            if (fogCreeps)
            {
                Fill(image, 140, 70, 30, (byte)(100 + read * 5));
            }

            // 点完第一次看时点击处有一圈波纹，第二次看已经消失
            if (flashesOnce && read == 2)
            {
                Fill(image, 90, 48, 12, 200);
            }

            return image;
        };

        static void Fill(byte[] image, int left, int top, int size, byte value)
        {
            for (var y = top; y < top + size; y++)
            {
                Array.Fill(image, value, y * ActionTools.DetailWidth + left, size);
            }
        }

        var outcome = await Run(game, new GameAction { Kind = "click_ui", X = 500, Y = 500 });
        Assert.Equal(changed, outcome.Details["changed"]);
    }

    /// <summary>同一处两株相同的植物，采走一株后提示文字不变，要看画面</summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, null)]
    public async Task Interact_ShouldCompareImageWhenPromptStaysSame(bool isMoving, bool? changed)
    {
        var level = 0;
        var game = new FakeActionGame { State = () => FakeActionGame.World("甜甜花") };
        byte[] Image() => Enumerable.Repeat((byte)(game.Pressed.Count * 100 + (isMoving ? level++ % 2 * 50 : 0)), 64 * 36).ToArray();
        game.ThumbnailSource = Image;
        Assert.Equal(changed, (await Run(game, new GameAction { Kind = "interact" })).Details["changed"]);

        game.ThumbnailSource = null;
        Assert.Equal(false, (await Run(game, new GameAction { Kind = "interact" })).Details["changed"]);
    }

    /// <summary>两株相同的植物采走一株，画面一直在动也看得出：提示少了一条，交互键会挪位置</summary>
    [Theory]
    [InlineData(498, true)]
    [InlineData(470, null)]
    public async Task Interact_ShouldNoticePromptListShrink(int yAfter, bool? changed)
    {
        var level = 0;
        var game = new FakeActionGame { ThumbnailSource = () => Enumerable.Repeat((byte)(level++ % 2 * 50), 64 * 36).ToArray() };
        game.State = () => new FrameState
        {
            Scene = FrameScenes.World, InteractPrompt = "胡萝卜", InteractPromptY = game.Pressed.Count > 0 ? yAfter : 465
        };
        Assert.Equal(changed, (await Run(game, new GameAction { Kind = "interact" })).Details["changed"]);
    }

    /// <summary>打开背包时先是认不出的过渡画面，要等认稳了再截图</summary>
    [Fact]
    public async Task Open_ShouldWaitForStableScene()
    {
        var reads = 0;
        // 第 1 次是执行前的读取，过渡超过 2 秒，中间还闪过一次
        var game = new FakeActionGame
        {
            State = () => FakeActionGame.Scene(Interlocked.Increment(ref reads) switch
            {
                1 => FrameScenes.World,
                5 => FrameScenes.Menu,
                <= 13 => FrameScenes.Unknown,
                _ => FrameScenes.Menu
            }),
            ThumbnailSource = () => Enumerable.Repeat((byte)(reads <= 13 ? reads * 15 : 200), 64 * 36).ToArray()
        };
        var outcome = await Run(game, new GameAction { Kind = "open", Menu = "map" });

        Assert.Equal(true, outcome.Details["changed"]);
        Assert.Equal(FrameScenes.Menu, Assert.Single(outcome.Images).Observation.State.Scene);
        Assert.Equal(16, reads);
    }

    /// <summary>操控角色时鼠标被游戏锁住，光标移不过去，滚轮照样能切换交互提示</summary>
    [Fact]
    public async Task Scroll_ShouldSwitchPromptInWorldWithoutMovingCursor()
    {
        var game = new FakeActionGame { IsCursorOnGame = false };
        game.State = () => FakeActionGame.World(game.Scrolls.Count > 0 ? "调查" : "合成台");
        var outcome = await Run(game, new GameAction { Kind = "scroll", X = 500, Y = 500, Direction = "down" });

        Assert.True(outcome.Completed);
        Assert.Equal([-1], game.Scrolls);
        Assert.Empty(game.CursorPath);
        Assert.Equal(("合成台", "调查", true), (outcome.Details["prompt"], outcome.Details["promptAfter"], outcome.Details["changed"]));
        Assert.Empty(Warnings(outcome));
    }

    [Theory]
    [InlineData("up", 1)]
    [InlineData("down", -1)]
    public async Task Scroll_ShouldSendOneClickAtATime(string direction, int step)
    {
        var game = new FakeActionGame { State = () => FakeActionGame.Scene(FrameScenes.Menu) };
        // 滚动不会确认任何操作，旁边有敏感文字也放行
        game.Texts.Add(new ScreenText("强化", 280, 490, 320, 510));
        var outcome = await Run(game, new GameAction { Kind = "scroll", X = 300, Y = 500, Direction = direction, Clicks = 3 });
        Assert.True(outcome.Completed);
        Assert.Equal((300, 500), game.Cursor);
        Assert.Equal([step, step, step], game.Scrolls);
        Assert.Empty(game.Pressed);
        // 画面没变，多半是已经到头
        Assert.Equal(false, outcome.Details["changed"]);
    }

    [Fact]
    public async Task UnboundKey_ShouldBeExplained()
    {
        var game = new FakeActionGame();
        game.UnboundActions.Add(GIActions.SprintMouse);
        var exception = await Assert.ThrowsAsync<GameActionRejectedException>(
            () => Run(game, new GameAction { Kind = "move", Direction = "forward", Sprint = true }));
        Assert.Equal("key_not_bound", exception.Code);
        Assert.Empty(game.Pressed);
    }

    [Fact]
    public async Task Sequence_ShouldRunStepsInOrderWithOneImage()
    {
        var game = new FakeActionGame();
        var outcome = await Run(game, Sequence(
            new GameAction { Kind = "cast", Skill = "skill" },
            new GameAction { Kind = "wait", Seconds = 0.2 },
            new GameAction { Kind = "use_special", Target = "gadget" },
            new GameAction { Kind = "attack" }));

        Assert.True(outcome.Completed);
        Assert.Equal([User32.VK.VK_E, User32.VK.VK_Z, User32.VK.VK_LBUTTON], game.Pressed);
        Assert.Equal(["cast", "wait", "use_special", "attack"], Steps(outcome).Select(x => x["kind"]));
        Assert.All(Steps(outcome), x => Assert.Equal(true, x["completed"]));
        Assert.Equal(0, outcome.Details["skipped"]);
        Assert.Equal("after", Assert.Single(outcome.Images).Label);
    }

    /// <summary>界面中途像是变了也接着做，由模型看结果判断</summary>
    [Fact]
    public async Task Sequence_ShouldKeepGoingWithWarnings()
    {
        var game = new FakeActionGame();
        game.MoveCursor(500, 500);
        game.State = () => game.Pressed.Count > 0 ? FakeActionGame.Scene(FrameScenes.Dialog) : FakeActionGame.World("对话");
        var outcome = await Run(game, Sequence(new GameAction { Kind = "interact" }, new GameAction { Kind = "attack" }, new GameAction { Kind = "jump" }));

        Assert.True(outcome.Completed);
        Assert.Equal([User32.VK.VK_F, User32.VK.VK_LBUTTON, User32.VK.VK_SPACE], game.Pressed);
        Assert.Equal([false, true, true], Steps(outcome).Select(x => x.ContainsKey("warnings")));
    }

    /// <summary>走到出现提示只有紧接着交互时才继续，否则位置已经和预想的不同</summary>
    [Theory]
    [InlineData("interact", true)]
    [InlineData("attack", false)]
    public async Task Sequence_ShouldContinueAfterPromptOnlyToInteract(string next, bool continues)
    {
        var game = new FakeActionGame();
        game.State = () => FakeActionGame.World(game.Pressed.Count > 0 ? "调查" : null);
        var outcome = await Run(game, Sequence(
            new GameAction { Kind = "move", Direction = "forward", Seconds = 3 }, new GameAction { Kind = next }));

        Assert.Equal(continues, outcome.Completed);
        Assert.Equal(continues ? null : ActionStopReasons.InteractPrompt, outcome.StopReason);
        Assert.Equal(continues ? [User32.VK.VK_W, User32.VK.VK_F] : [User32.VK.VK_W], game.Pressed);
    }
}
