using System.Diagnostics;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Observation;
using BetterGenshinImpact.GameTask.Recording;
using Vanara.PInvoke;
using static BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests.ActionTestHelper;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests;

/// <summary>AI 脚本：主路径和红线</summary>
public sealed class AiScriptTests
{
    private static async Task<AiScriptProgress> RunScript(FakeActionGame game, params GameAction[] steps)
    {
        var progress = new AiScriptProgress();
        await new GameActionExecutor(game).RunScriptAsync(steps, progress);
        return progress;
    }

    private static Dictionary<string, object?> Step(AiScriptProgress progress, int index) => progress.GetSteps().Steps[index];

    /// <summary>限时段要一边按住前进一边做别的：后台按住不挡后面的步骤，到时间自动抬起</summary>
    [Fact]
    public async Task Hold_ShouldKeepKeyDownWhileLaterStepsRun()
    {
        var game = new FakeActionGame();
        List<User32.VK>? heldAtSkill = null;
        game.KeyPressed = key =>
        {
            if (key == User32.VK.VK_E)
            {
                heldAtSkill = game.Held;
            }
        };
        var startedAt = Stopwatch.GetTimestamp();
        var progress = await RunScript(game,
            new GameAction { Kind = "hold", Key = "forward", Seconds = 0.4 },
            new GameAction { Kind = "cast", Skill = "skill" },
            new GameAction { Kind = "wait", Seconds = 0.6 });

        Assert.True(progress.Completed);
        Assert.Equal([User32.VK.VK_W, User32.VK.VK_E], game.Pressed);
        Assert.Contains(User32.VK.VK_W, heldAtSkill!);
        Assert.InRange(Stopwatch.GetElapsedTime(startedAt, game.ReleasedAt(User32.VK.VK_W)!.Value).TotalSeconds, 0.35, 0.6);
        Assert.Empty(game.Held);
    }

    /// <summary>hold 不等人，后面没有 wait 时脚本马上结束，键也跟着松开。实机上 AI 以为按满了 3 秒</summary>
    [Theory]
    [InlineData(0.1, true)]
    [InlineData(0.6, false)]
    public async Task Hold_ShouldWarnWhenScriptEndsTooEarly(double wait, bool warns)
    {
        var game = new FakeActionGame();
        var progress = await RunScript(game,
            new GameAction { Kind = "hold", Key = "jump", Seconds = wait > 0.5 ? 0.4 : 3 },
            new GameAction { Kind = "wait", Seconds = wait });

        Assert.True(progress.Completed);
        Assert.Equal(warns, progress.Warning is not null);
        Assert.Empty(game.Held);
    }

    /// <summary>移动只抬起自己按的键，后台按住的冲刺不受影响；release 不给键时全部抬起</summary>
    [Fact]
    public async Task MoveAndRelease_ShouldOnlyTouchTheirOwnKeys()
    {
        var game = new FakeActionGame();
        var progress = await RunScript(game,
            new GameAction { Kind = "hold", Key = "sprint", Seconds = 30 },
            new GameAction { Kind = "move", Direction = "left", Seconds = 0.2 },
            new GameAction { Kind = "release" });

        Assert.True(progress.Completed);
        Assert.True(game.ReleasedAt(User32.VK.VK_RBUTTON)!.Value >= game.ReleasedAt(User32.VK.VK_A)!.Value, "移动结束时把后台的冲刺也抬起了");
        Assert.Empty(game.Held);
    }

    /// <summary>后台一直按着前进，中间又有一小步前进：那一步做完不能把后台的也松开</summary>
    [Fact]
    public async Task Hold_ShouldSurviveMoveInSameDirection()
    {
        var game = new FakeActionGame();
        var startedAt = Stopwatch.GetTimestamp();
        var progress = await RunScript(game,
            new GameAction { Kind = "hold", Key = "forward", Seconds = 0.8 },
            new GameAction { Kind = "move", Direction = "forward", Seconds = 0.1 },
            new GameAction { Kind = "wait", Seconds = 1 });

        Assert.True(progress.Completed);
        Assert.Equal([User32.VK.VK_W], game.Pressed);
        Assert.InRange(Stopwatch.GetElapsedTime(startedAt, game.ReleasedAt(User32.VK.VK_W)!.Value).TotalSeconds, 0.75, 1);
        Assert.Empty(game.Held);
    }

    [Fact]
    public async Task At_ShouldStartOnScheduleAndWarnWhenLate()
    {
        var game = new FakeActionGame();
        var progress = await RunScript(game,
            new GameAction { Kind = "cast", Skill = "skill", At = 0.3 },
            new GameAction { Kind = "wait", Seconds = 0.4 },
            new GameAction { Kind = "attack", At = 0.2 });

        Assert.InRange((double)Step(progress, 0)["t"]!, 0.28, 0.45);
        Assert.Contains("晚了", ((IReadOnlyList<string>)Step(progress, 2)["warnings"]!)[0]);
        Assert.True(progress.Completed);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("continue", true)]
    public async Task WaitFor_ShouldStopOrGoOnWhenTimedOut(string? onTimeout, bool goesOn)
    {
        var game = new FakeActionGame();
        var progress = await RunScript(game,
            new GameAction { Kind = "wait_for", Until = new AiScriptCondition { Prompt = "调查" }, Seconds = 0.3, OnTimeout = onTimeout },
            new GameAction { Kind = "attack" });

        Assert.Equal(ActionStopReasons.WaitTimeout, Step(progress, 0)["stopReason"]);
        Assert.Equal(goesOn, progress.Completed);
        Assert.Equal(goesOn, game.Pressed.Count == 1);
    }

    /// <summary>停在交互范围外时挪一小步找到提示，秘境里也一样；别的提示不算</summary>
    [Theory]
    [InlineData(FrameScenes.World)]
    [InlineData(FrameScenes.Domain)]
    public async Task WaitFor_ShouldSearchNearbyForPrompt(string scene)
    {
        var game = new FakeActionGame();
        var position = 0;
        game.KeyPressed = key => position += key == User32.VK.VK_S ? 1 : 0;
        game.State = () => FakeActionGame.Playing(scene, position > 0 ? "玛乔丽" : "米哈伊尔");

        var progress = await RunScript(game,
            new GameAction { Kind = "wait_for", Until = new AiScriptCondition { Prompt = "玛乔丽" }, Seconds = 0.1, Nearby = true });

        Assert.Null(progress.StopReason);
        Assert.Equal([User32.VK.VK_W, User32.VK.VK_S], game.Pressed);
        Assert.Empty(game.Held);
    }

    /// <summary>爬墙：转到正对着墙，爬到顶就松手；前面没有墙要说没做成</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Climb_ShouldStopAtTop(bool hasWall)
    {
        var game = new FakeActionGame { Yaw = 4 };
        var reads = 0;
        game.State = () => new FrameState { Scene = FrameScenes.World, Motion = hasWall && game.Held.Contains(User32.VK.VK_W) && ++reads is > 2 and < 8 ? FrameMotions.Climb : null };

        var progress = await RunScript(game, new GameAction { Kind = "climb", YawDeg = 90, Seconds = 20 });

        Assert.Equal(hasWall, progress.StopReason is null);
        Assert.InRange(game.Yaw, 87, 93);
        Assert.Empty(game.Held);
    }

    /// <summary>被挡住时朝录制的位置横挪，再接着爬</summary>
    [Fact]
    public async Task Climb_ShouldShiftTowardsRecordedSpotWhenBlocked()
    {
        var game = new FakeActionGame { Yaw = 90, Position = new MapPoint("Teyvat", 0, 0) };
        var (isShifted, isOver) = (false, false);
        game.KeyPressed = key =>
        {
            isOver |= isShifted && key == User32.VK.VK_W;
            isShifted |= key == User32.VK.VK_A;
        };
        game.State = () => new FrameState { Scene = FrameScenes.World, Motion = isOver ? null : FrameMotions.Climb };

        // 朝东时，北边是左边
        var progress = await RunScript(game, new GameAction { Kind = "climb", YawDeg = 90, Seconds = 20, Top = new MapPoint("Teyvat", 0, 1) });

        Assert.Null(progress.StopReason);
        Assert.Contains(User32.VK.VK_A, game.Pressed);
        Assert.DoesNotContain(User32.VK.VK_D, game.Pressed);
    }

    /// <summary>爬之前按坐标走准：过拐点，走到墙根，左右偏差小到不会被横梁挡住。被挡住走不动时只提醒，照样去爬</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Climb_ShouldWalkPreciselyToFootOfWall(bool isBlocked)
    {
        var game = new FakeActionGame { Yaw = 200, Position = new MapPoint("Teyvat", 0, 0) };
        var foot = new MapPoint("Teyvat", -2, 3);
        MapPoint? climbedFrom = null;
        // 按住多久走多远，松手后还滑一点。朝东爬，所以走到墙根以前不会贴上墙
        game.KeyReleased = (key, seconds) =>
        {
            if (isBlocked || climbedFrom is not null)
            {
                return;
            }

            var yaw = (game.Yaw + (key == User32.VK.VK_D ? 90 : key == User32.VK.VK_A ? -90 : 0)) * Math.PI / 180;
            var distance = seconds * 5 + 0.05;
            game.Position = game.Position! with { X = game.Position.X - Math.Sin(yaw) * distance, Y = game.Position.Y + Math.Cos(yaw) * distance };
        };
        var (reads, isClimbing) = (0, false);
        game.State = () =>
        {
            // 按住前进超过一次走路的时长，才是在爬
            isClimbing = game.Held.Contains(User32.VK.VK_W) && ++reads is > 2 and < 8;
            climbedFrom ??= isClimbing ? game.Position : null;
            return new FrameState { Scene = FrameScenes.World, Motion = isClimbing ? FrameMotions.Climb : null };
        };

        var progress = await RunScript(game, new GameAction { Kind = "climb", YawDeg = 90, Seconds = 20, Approach = [new MapPoint("Teyvat", 0, 3), foot] });

        Assert.Null(progress.StopReason);
        Assert.InRange(game.Yaw, 87, 93);
        Assert.Empty(game.Held);
        Assert.Equal(isBlocked, Step(progress, 0).ContainsKey("warnings"));
        if (!isBlocked)
        {
            Assert.InRange(climbedFrom!.Y, foot.Y - 0.15, foot.Y + 0.15);
            Assert.InRange(climbedFrom.X, foot.X - 0.7, foot.X + 0.7);
        }
    }

    /// <summary>爬到顶之后走准头几步；走不到就停下，不让后面的路线在下面乱跑</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Climb_ShouldWalkPreciselyAfterTop(bool isBlocked)
    {
        var game = new FakeActionGame { Yaw = 90, Position = new MapPoint("Teyvat", 0, 0) };
        var (reads, isOnTop) = (0, false);
        game.State = () =>
        {
            var isClimbing = !isOnTop && game.Held.Contains(User32.VK.VK_W) && ++reads is > 2 and < 8;
            isOnTop |= reads >= 8;
            return new FrameState { Scene = FrameScenes.World, Motion = isClimbing ? FrameMotions.Climb : null };
        };
        game.KeyReleased = (_, seconds) =>
        {
            if (isOnTop && !isBlocked && seconds < 1)
            {
                var yaw = game.Yaw * Math.PI / 180;
                game.Position = game.Position! with { X = game.Position.X - Math.Sin(yaw) * seconds * 5, Y = game.Position.Y + Math.Cos(yaw) * seconds * 5 };
            }
        };

        var progress = await RunScript(game, new GameAction { Kind = "climb", YawDeg = 90, Seconds = 20, Leave = [new MapPoint("Teyvat", -1, 0), new MapPoint("Teyvat", 1, 4)] });

        Assert.Equal(isBlocked, progress.StopReason is not null);
        Assert.Empty(game.Held);
        if (!isBlocked)
        {
            Assert.InRange(game.Position!.X, 0.5, 1.5);
            Assert.InRange(game.Position.Y, 3.5, 4.5);
        }
    }

    /// <summary>旁边有怪时按交互键没反应，打完再按一次，不乱走</summary>
    [Fact]
    public async Task WaitFor_ShouldFightThenInteractAgain()
    {
        var game = new FakeActionGame();
        var (isCleared, isTalking) = (false, false);
        game.BuiltInTask = _ =>
        {
            isCleared = true;
            return Task.CompletedTask;
        };
        game.KeyPressed = key => isTalking |= isCleared && key == User32.VK.VK_F;
        game.State = () => isTalking ? FakeActionGame.Scene(FrameScenes.Dialog) : FakeActionGame.World("亚历山德拉");

        var progress = await RunScript(game,
            new GameAction { Kind = "interact" },
            new GameAction { Kind = "wait_for", Until = new AiScriptCondition { Scene = FrameScenes.Dialog }, Seconds = 0.1, Nearby = true });

        Assert.Null(progress.StopReason);
        Assert.Equal([User32.VK.VK_F, User32.VK.VK_F], game.Pressed);
    }

    /// <summary>先打怪再交互的那一场，也要知道录制时是谁出手。做完就放开，流程里还没停下的不再受限制</summary>
    [Fact]
    public async Task WaitFor_ShouldFightWithRecordedFighters()
    {
        IReadOnlyList<string>? fighters = null;
        var ended = new TaskCompletionSource();
        Task<IReadOnlyList<string>?>? later = null;
        var isCleared = false;
        var game = new FakeActionGame { State = () => isCleared ? FakeActionGame.Scene(FrameScenes.Dialog) : FakeActionGame.World("亚历山德拉") };
        game.BuiltInTask = _ =>
        {
            fighters = RecordedFighters.Current;
            later = Task.Run(async () =>
            {
                await ended.Task;
                return RecordedFighters.Current;
            });
            isCleared = true;
            return Task.CompletedTask;
        };

        await new GameActionExecutor(game).RunScriptAsync(
            [new GameAction { Kind = "wait_for", Until = new AiScriptCondition { Scene = FrameScenes.Dialog }, Seconds = 0.1, Nearby = true }],
            new AiScriptProgress(), new AiScriptAssets { Fighters = ["可莉"] });

        ended.SetResult();
        Assert.Equal(["可莉"], fighters!);
        Assert.Null(await later!);
    }

    /// <summary>停在剧情触发区外时往前走几步</summary>
    [Fact]
    public async Task WaitFor_ShouldWalkForwardIntoScene()
    {
        var game = new FakeActionGame();
        var steps = 0;
        game.KeyPressed = _ => steps++;
        game.State = () => steps >= 2 ? FakeActionGame.Scene(FrameScenes.Dialog) : FakeActionGame.World();

        var progress = await RunScript(game,
            new GameAction { Kind = "wait_for", Until = new AiScriptCondition { Scene = FrameScenes.Dialog }, Seconds = 0.1, Nearby = true });

        Assert.Null(progress.StopReason);
        Assert.Equal([User32.VK.VK_W, User32.VK.VK_W], game.Pressed);
        Assert.Empty(game.Held);
    }

    [Fact]
    public async Task WaitFor_ShouldGoOnOnceConditionIsMet()
    {
        var reads = 0;
        var game = new FakeActionGame { State = () => FakeActionGame.World(Interlocked.Increment(ref reads) > 3 ? "调查石碑" : null) };
        var progress = await RunScript(game,
            new GameAction { Kind = "wait_for", Until = new AiScriptCondition { Scene = FrameScenes.World, Prompt = "调查" }, Seconds = 5 },
            new GameAction { Kind = "interact" });

        Assert.True(progress.Completed);
        Assert.InRange((double)Step(progress, 0)["waited"]!, 0, 1);
    }

    /// <summary>重复到画面上出现指定文字就提前结束，只认区域里的</summary>
    [Fact]
    public async Task Repeat_ShouldEndEarlyWhenConditionIsMet()
    {
        var game = new FakeActionGame();
        // 就在区域边上，识别时会一起读到，但不算
        game.Texts.Add(new ScreenText("挑战完成", 310, 300, 390, 320));
        var presses = 0;
        game.KeyPressed = _ =>
        {
            if (++presses == 3)
            {
                game.Texts.Add(new ScreenText("挑战完成", 450, 300, 550, 320));
            }
        };
        var progress = await RunScript(game, new GameAction
        {
            Kind = "repeat", Times = 10,
            Until = new AiScriptCondition { Text = "挑战完成", Region = [400, 250, 600, 350] },
            Steps = [new GameAction { Kind = "cast", Skill = "skill" }]
        });

        var steps = progress.GetSteps().Steps;
        Assert.True(progress.Completed);
        Assert.Equal(3, presses);
        Assert.Equal(["1#1.1", "1#2.1", "1#3.1", "1"], steps.Select(x => (string)x["step"]!));
        Assert.Equal(true, steps[^1]["untilMet"]);
        // 等待时会反复识字，不能每次都认整张画面
        Assert.Equal([new FrameArea(300, 210, 700, 390)], game.TextAreas.Distinct().Select(x => x!.Value));
    }

    /// <summary>按文字选选项，回到大世界才算完。有好几项却没说选哪项时停下，一项都不点</summary>
    [Theory]
    [InlineData("炼金术")]
    [InlineData(null)]
    public async Task Talk_ShouldPickRecordedOption(string? choice)
    {
        var stage = 0;
        var game = new FakeActionGame
        {
            State = () => stage switch
            {
                0 => FakeActionGame.Scene(FrameScenes.Dialog),
                1 => new FrameState { Scene = FrameScenes.Dialog, InteractPrompt = "想要借用工作台。" },
                _ => FakeActionGame.World("蒂玛乌斯")
            }
        };
        game.Texts.AddRange([
            new ScreenText("你好，你也对炼金术有兴趣吗？", 388, 860, 606, 890), new ScreenText("想要借用工作台。", 691, 525, 800, 549),
            new ScreenText("炼金术？", 691, 571, 745, 595), new ScreenText("再见。", 691, 731, 728, 755)
        ]);
        (int X, int Y)? clicked = null;
        game.KeyPressed = key =>
        {
            clicked = key == User32.VK.VK_LBUTTON ? game.Cursor : clicked;
            stage++;
        };
        var progress = await RunScript(game, new GameAction { Kind = "talk", Choices = choice is null ? null : ["没出现过的", choice] });

        if (choice is null)
        {
            Assert.False(progress.Completed);
            Assert.Null(clicked);
            Assert.Equal(["想要借用工作台。", "炼金术？", "再见。"], (IEnumerable<string>)Step(progress, 0)["options"]!);
            return;
        }

        Assert.True(progress.Completed);
        Assert.Equal([User32.VK.VK_F, User32.VK.VK_LBUTTON], game.Pressed);
        Assert.Equal(583, clicked!.Value.Y);
        Assert.False(Step(progress, 0).ContainsKey("warnings"));
    }

    [Fact]
    public async Task Snap_ShouldKeepImagesUpToLimit()
    {
        var game = new FakeActionGame();
        var steps = Enumerable.Range(0, AiScriptProgress.MaxSnaps + 1).Select(i => new GameAction { Kind = "snap", Label = $"图{i}" }).ToArray();
        var progress = await RunScript(game, steps);

        Assert.True(progress.Completed);
        Assert.Equal(AiScriptProgress.MaxSnaps, progress.GetSnapLabels().Count);
        Assert.Equal("图0", progress.GetSnap(0)!.Label);
        Assert.Null(progress.GetSnap(AiScriptProgress.MaxSnaps));
        Assert.Contains("最多", ((IReadOnlyList<string>)Step(progress, AiScriptProgress.MaxSnaps)["warnings"]!)[0]);
    }

    /// <summary>验收标准：急停、失焦后整串停下，后台按住的键在 500 毫秒内抬起</summary>
    [Theory]
    [InlineData("user_stop")]
    [InlineData("focus_lost")]
    public async Task StopCondition_ShouldEndScriptAndReleaseBackgroundKeys(string reason)
    {
        var game = new FakeActionGame();
        var running = RunScript(game,
            new GameAction { Kind = "hold", Key = "forward", Seconds = 30 },
            new GameAction { Kind = "wait", Seconds = 30 },
            new GameAction { Kind = "attack" });
        await WaitUntil(() => game.Held.Count > 0);

        var stoppedAt = Stopwatch.GetTimestamp();
        game.StopReason = reason;
        var progress = await running.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(reason, progress.StopReason);
        Assert.False(progress.Completed);
        Assert.Empty(game.Held);
        Assert.InRange(Stopwatch.GetElapsedTime(stoppedAt, game.ReleasedAt(User32.VK.VK_W)!.Value).TotalMilliseconds, 0, 500);
        Assert.DoesNotContain(User32.VK.VK_LBUTTON, game.Pressed);
    }

    /// <summary>步骤里抛出别的异常，例如一直截不到图，也要留下停在哪一步、为什么，按里面那一步算</summary>
    [Fact]
    public async Task UnexpectedError_ShouldLeaveWhereItStopped()
    {
        var reads = 0;
        // 第一步还截得到图，到第二步就截不到了
        var game = new FakeActionGame { State = () => Interlocked.Increment(ref reads) == 1 ? FakeActionGame.World() : throw new InvalidOperationException("截图器没有返回画面。") };
        var progress = new AiScriptProgress();

        await Assert.ThrowsAsync<InvalidOperationException>(() => new GameActionExecutor(game).RunScriptAsync([
            new GameAction { Kind = "wait", Seconds = 0.05 },
            new GameAction { Kind = "repeat", Times = 2, Steps = [new GameAction { Kind = "wait_for", Until = new AiScriptCondition { Scene = FrameScenes.Dialog }, Seconds = 1 }] }
        ], progress));

        Assert.Equal((false, ActionStopReasons.Failed, 2), (progress.Completed, progress.StopReason, progress.ResumeFrom));
        Assert.Equal(new AiScriptStop("2#1.1", GameActionKinds.WaitFor, ActionStopReasons.Failed, null, "截图器没有返回画面。"), progress.Stop);
    }

    /// <summary>没等到画面也要留下停在哪一步；步骤写了没等到也接着做的不算停</summary>
    [Fact]
    public async Task Stop_ShouldOnlyBeLeftWhenScriptDidNotFinish()
    {
        var wait = new GameAction { Kind = "wait_for", Until = new AiScriptCondition { Scene = FrameScenes.Dialog }, Seconds = 0.1 };

        var stopped = await RunScript(new FakeActionGame(), wait);
        var goneOn = await RunScript(new FakeActionGame(), wait with { OnTimeout = "continue" });

        Assert.Equal(("1", ActionStopReasons.WaitTimeout), (stopped.Stop!.Step, stopped.Stop.Reason));
        Assert.True(goneOn.Completed);
        Assert.Null(goneOn.Stop);
    }

    /// <summary>跑满最长时间就整串停下并抬键，不会无限跑下去</summary>
    [Fact]
    public async Task Timeout_ShouldEndScriptAndReleaseKeys()
    {
        var game = new FakeActionGame();
        var progress = new AiScriptProgress();
        await new GameActionExecutor(game).RunScriptAsync([
            new GameAction { Kind = "hold", Key = "forward", Seconds = 30 },
            new GameAction { Kind = "repeat", Times = 100, Steps = [new GameAction { Kind = "wait", Seconds = 1 }] }
        ], progress, maxDuration: TimeSpan.FromMilliseconds(300)).WaitAsync(TimeSpan.FromSeconds(3));

        Assert.Equal(ActionStopReasons.Timeout, progress.StopReason);
        Assert.False(progress.Completed);
        Assert.Empty(game.Held);
    }

    [Fact]
    public async Task Release_ShouldStopRunningScript()
    {
        var game = new FakeActionGame();
        var executor = new GameActionExecutor(game);
        var progress = new AiScriptProgress();
        var running = executor.RunScriptAsync([new GameAction { Kind = "hold", Key = "forward", Seconds = 30 }, new GameAction { Kind = "wait", Seconds = 30 }], progress);
        await WaitUntil(() => game.Held.Count > 0);

        Assert.True(executor.Stop(ActionStopReasons.Released));
        await running.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(ActionStopReasons.Released, progress.StopReason);
        Assert.Empty(game.Held);
    }

    /// <summary>红线：脚本里的点击和按键照样过消耗资源的拦截，拦下后整个脚本停下</summary>
    [Theory]
    [InlineData("click_ui")]
    [InlineData("hold")]
    public async Task Spending_ShouldBeBlockedInsideScript(string kind)
    {
        var game = new FakeActionGame { State = () => FakeActionGame.Scene(FrameScenes.Menu) };
        game.Texts.Add(new ScreenText("祈愿", 480, 490, 520, 510));
        var progress = await RunScript(game,
            new GameAction { Kind = kind, X = 500, Y = 500, Key = "jump", Seconds = 1 },
            new GameAction { Kind = "attack" });

        Assert.Equal(ActionStopReasons.StepRejected, progress.StopReason);
        Assert.Equal("needs_user", Step(progress, 0)["code"]);
        Assert.Empty(game.Pressed);
        Assert.Single(progress.GetSteps().Steps);
    }
}
