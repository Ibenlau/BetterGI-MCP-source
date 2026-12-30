using System.Diagnostics;
using BetterGenshinImpact.Core.Simulator.Extensions;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Observation;
using OpenCvSharp;
using Vanara.PInvoke;
using static BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests.ActionTestHelper;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests;

/// <summary>调整游戏时间</summary>
public sealed class ClockActionsTests
{
    /// <summary>拨动的位置要与 SetTimeTask 一致：正上方是 12 点，顺时针走</summary>
    [Theory]
    [InlineData(0, 1441, 801.6)]
    [InlineData(6, 1141, 501.6)]
    [InlineData(12, 1441, 201.6)]
    [InlineData(18, 1741, 501.6)]
    public void DialPoint_ShouldMatchClockFace(int hour, double x, double y)
    {
        var (actualX, actualY) = ClockActions.GetDialPoint(300, (hour + 6) * 60);
        Assert.Equal((x, y), (Math.Round(actualX, 3), Math.Round(actualY, 3)));
    }

    /// <summary>只拨到下一个目标时刻，不多走一天；读不出当前时间时按 SetTimeTask 的办法绕一圈</summary>
    [Theory]
    [InlineData(null, 420, 3)]
    [InlineData(171, 420, 1)]
    [InlineData(5, 1410, 3)]
    [InlineData(1400, 0, 0)]
    [InlineData(1380, 600, 2)]
    [InlineData(428, 430, 3)]
    [InlineData(432, 420, 3)]
    public void DialClicks_ShouldReachNextOccurrenceOnly(int? current, int target, int count)
    {
        var clicks = ClockActions.GetDialClicks(current, target);
        Assert.Equal(count, clicks.Count);
        Assert.Equal(count == 0 ? [] : [0], clicks.TakeLast(1));
        if (current is { } start && count > 0 && count < 3)
        {
            var first = (target - 20 + clicks[0] - start + 2880) % 1440;
            Assert.InRange(first, 10, 480);
        }
    }

    [Fact]
    public async Task SetTime_ShouldTurnDialAndReturnToWorld()
    {
        var game = new FakeClock();
        var outcome = await Run(game.Game, new GameAction { Kind = "set_time", Hour = 7 });

        Assert.True(outcome.Completed);
        Assert.Equal(true, outcome.Details["timeSet"]);
        Assert.Equal(("04:17", "07:00", "07:00"), (outcome.Details["from"], outcome.Details["to"], outcome.Details["now"]));
        Assert.Equal(["clock", "after"], outcome.Images.Select(x => x.Label));
        Assert.Equal(FrameScenes.World, game.Scene);
        Assert.Empty(game.Game.Held);
        // 最后一次点击之前停在拖动的终点：外圈上 7 点的位置
        var (x, y) = ClockActions.GetDialPoint(300, 13 * 60 + 0.5);
        var end = game.Game.CursorPath[^2];
        Assert.InRange(Math.Abs(end.X * 1.92 - x) + Math.Abs(end.Y * 1.08 - y), 0, 0.01);
    }

    /// <summary>游戏是别的语言、标题一个词都认不出时，靠两个时间的位置认时钟页</summary>
    [Fact]
    public async Task SetTime_ShouldNotDependOnGameLanguage()
    {
        var game = new FakeClock { Title = "????" };
        var outcome = await Run(game.Game, new GameAction { Kind = "set_time", Hour = 7 });
        Assert.Equal(true, outcome.Details["timeSet"]);
    }

    [Theory]
    [InlineData(false, true, "派蒙菜单没有打开")]
    [InlineData(true, false, "没有打开时钟页")]
    public async Task SetTime_ShouldNotClickBlindly(bool opensMenu, bool opensClock, string problem)
    {
        var game = new FakeClock { OpensMenu = opensMenu, OpensClock = opensClock };
        var outcome = await Run(game.Game, new GameAction { Kind = "set_time", Hour = 7 });

        Assert.False(outcome.Completed);
        Assert.Equal(ActionStopReasons.Failed, outcome.StopReason);
        Assert.Equal(false, outcome.Details["timeSet"]);
        Assert.Contains(problem, (string)outcome.Details["problem"]!);
        Assert.Equal(FrameScenes.World, game.Scene);
        Assert.True(game.Game.CursorPath.Count <= 1, "不能去拨表盘，也不能点确认");
    }

    /// <summary>秘境里打不开时钟页，关掉菜单就算回来了，不能接着按 Esc 把退出框开了又关</summary>
    [Fact]
    public async Task SetTime_ShouldCloseMenuOnlyOnceInDomain()
    {
        var game = new FakeClock(FrameScenes.Domain) { OpensClock = false };
        var outcome = await Run(game.Game, new GameAction { Kind = "set_time", Hour = 7 });

        Assert.Contains("没有打开时钟页", (string)outcome.Details["problem"]!);
        Assert.Equal(FrameScenes.Domain, game.Scene);
        Assert.Equal(2, game.Game.Pressed.Count(key => key == User32.VK.VK_ESCAPE));
    }

    /// <summary>一直回不到大世界时，再按 Esc 打开的不会是派蒙菜单，不能接着点</summary>
    [Fact]
    public async Task SetTime_ShouldStopWhenWorldIsOutOfReach()
    {
        var game = new FakeActionGame { State = () => FakeActionGame.Scene(FrameScenes.Menu) };
        var outcome = await Run(game, new GameAction { Kind = "set_time", Hour = 7 });
        Assert.Equal((ActionStopReasons.Failed, false), (outcome.StopReason, outcome.Details["timeSet"]));
        Assert.Contains("没能回到游戏主界面", (string)outcome.Details["problem"]!);
        Assert.All(game.Pressed, key => Assert.Equal(User32.VK.VK_ESCAPE, key));
    }

    /// <summary>认出是派蒙菜单才直接点时钟，玩家昵称里写着“祈愿”也不受影响；打开的是别的界面时先查文字</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SetTime_ShouldCheckTextUnlessPaimonMenu(bool isPaimonMenu)
    {
        var game = new FakeClock { IsPaimonMenu = isPaimonMenu };
        game.Game.Texts.Add(new ScreenText("祈愿必出金", 60, 30, 200, 60));
        var outcome = await Run(game.Game, new GameAction { Kind = "set_time", Hour = 7 });
        Assert.Equal(isPaimonMenu, outcome.Details["timeSet"]);
        Assert.Equal(isPaimonMenu, game.Game.Pressed.Contains(User32.VK.VK_LBUTTON));
        Assert.Equal(!isPaimonMenu, outcome.Details.GetValueOrDefault("problem") is string problem && problem.Contains("祈愿"));
        Assert.Equal(FrameScenes.World, game.Scene);
    }

    /// <summary>表盘读数对不上时不代替模型放弃：再拨一次，照常确认，最后以改完的时间为准</summary>
    [Fact]
    public async Task SetTime_ShouldConfirmWithWarningWhenDialLooksWrong()
    {
        var game = new FakeClock { Dial = "09:00" };
        var outcome = await Run(game.Game, new GameAction { Kind = "set_time", Hour = 7 });
        Assert.Contains("09:00", Assert.Single(Warnings(outcome)));
        Assert.Equal((false, false), (outcome.Completed, outcome.Details["timeSet"]));
        Assert.Equal("09:00", outcome.Details["now"]);
        Assert.Equal(FrameScenes.World, game.Scene);
    }

    /// <summary>离目标太近，游戏自己不让调</summary>
    [Fact]
    public async Task SetTime_ShouldExplainWhenGameRefuses()
    {
        var game = new FakeClock { Current = "06:45", Confirms = false };
        var outcome = await Run(game.Game, new GameAction { Kind = "set_time", Hour = 7 });
        Assert.Contains("不到 30 分钟", (string)outcome.Details["problem"]!);
        Assert.Equal(FrameScenes.World, game.Scene);
    }

    /// <summary>时间没走或读不出时，不能说成功</summary>
    [Theory]
    [InlineData("04:17", "07:00", false)]
    [InlineData("??", "07:00", null)]
    public async Task SetTime_ShouldNotClaimSuccessWithoutEvidence(string current, string dial, bool? expected)
    {
        var game = new FakeClock { Confirms = false, Current = current, Dial = dial };
        var outcome = await Run(game.Game, new GameAction { Kind = "set_time", Hour = 7 });
        Assert.Equal(expected, outcome.Details["timeSet"]);
        Assert.Equal(FrameScenes.World, game.Scene);
    }

    [Theory]
    [InlineData("04：17", "1738", 257, 1058)]
    [InlineData("25:00", "今日", null, null)]
    public void ReadClock_ShouldTolerateMisreadColon(string current, string target, int? currentMinutes, int? targetMinutes)
    {
        // 位置取自国服实机截图
        Assert.Equal((currentMinutes, targetMinutes), ClockActions.ReadClock(
            [new ScreenText(current, 474, 385, 526, 414), new ScreenText(target, 474, 519, 526, 548), new ScreenText("12:34", 10, 400, 60, 410)]));
    }

    [Fact]
    public async Task SetTime_ShouldStopWhenFocusIsLost()
    {
        var game = new FakeClock();
        var running = Run(game.Game, new GameAction { Kind = "set_time", Hour = 7 });
        await WaitUntil(() => game.Scene == FrameScenes.Menu);
        game.Game.StopReason = ActionStopReasons.FocusLost;
        Assert.Equal(ActionStopReasons.FocusLost, (await running).StopReason);
        Assert.Empty(game.Game.CursorPath);
        Assert.Empty(game.Game.Held);
    }

    /// <summary>模拟派蒙菜单和时钟页：Esc 逐级返回，点确认后关闭按钮消失一会儿再出现</summary>
    private sealed class FakeClock
    {
        private long _confirmedAt;

        public FakeClock(string home = FrameScenes.World)
        {
            Scene = home;
            Game = new FakeActionGame { State = () => FakeActionGame.Scene(Scene) };
            Game.KeyPressed = key =>
            {
                if (key == User32.VK.VK_ESCAPE)
                {
                    Scene = Scene == home ? OpensMenu ? FrameScenes.Menu : home
                        : Scene == FrameScenes.Menu ? home : FrameScenes.Menu;
                }
                else if (Scene == FrameScenes.Menu && OpensClock)
                {
                    // 时钟页没有 menu 的识别特征。刚打开时没有确认按钮
                    Scene = FrameScenes.Unknown;
                    Show(Current, Current);
                }
                else if (Game.Cursor == (781, 926))
                {
                    if (Confirms)
                    {
                        _confirmedAt = Stopwatch.GetTimestamp();
                        Show(Dial, Dial);
                    }
                }
                else if (Scene == FrameScenes.Unknown)
                {
                    Show(Current, Dial);
                }
            };
            Game.CloseButton = () => _confirmedAt == 0 || Stopwatch.GetElapsedTime(_confirmedAt).TotalSeconds > 0.5;
            Game.ReturnButton = () => IsPaimonMenu && Scene == FrameScenes.Menu;
        }

        private void Show(string current, string target)
        {
            Game.Texts.Clear();
            Game.Texts.Add(new ScreenText(Title, 474, 320, 526, 348));
            Game.Texts.Add(new ScreenText(current, 474, 385, 526, 414));
            Game.Texts.Add(new ScreenText(target, 474, 519, 526, 548));
            Game.Texts.Add(target == current || current == "06:45"
                ? new ScreenText("时间少于30分钟", 703, 868, 797, 896)
                : new ScreenText("确认", 742, 932, 774, 958));
        }

        public FakeActionGame Game { get; }

        public string Title { get; init; } = "当前时间";

        public string Current { get; init; } = "04:17";

        /// <summary>拨完后表盘停在哪里</summary>
        public string Dial { get; init; } = "07:00";

        public string Scene { get; private set; }

        public bool OpensMenu { get; init; } = true;

        /// <summary>按 Esc 打开的是派蒙菜单，左上角有圆形返回按钮</summary>
        public bool IsPaimonMenu { get; init; } = true;

        public bool OpensClock { get; init; } = true;

        public bool Confirms { get; init; } = true;
    }
}
