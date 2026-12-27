using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Observation;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Control;

/// <summary>AI 跑图时单个动作怎么写：战斗、爬墙、界面、射箭、连着做的。帮助方法在 RecordingAiRunTests.cs</summary>
public sealed partial class RecordingTests
{
    /// <summary>手动一下一下打，中间想的时候血条不见了，也是一场；没有敌人时开的自动战斗不写</summary>
    [Fact]
    public void ManualFight_IsOneFight()
    {
        Move(30, 0);
        for (var i = 0; i < 4; i++)
        {
            Hold(1.5, enemies: 1);
            Act(new GameAction { Kind = GameActionKinds.Attack, Clicks = 3 });
            Hold(7);
        }

        Move(60, 0);
        Hold(3);
        Act(new GameAction { Kind = GameActionKinds.Fight, Seconds = 10 });
        Move(90, 0);

        var script = Assert.Single(Build());
        Assert.Equal(["path"], Kinds(script));
        Assert.Single(Positions(script, script.Steps[0]), x => (string?)x["action"] == "fight");
    }

    /// <summary>没有坐标时打的架不能悄悄没了</summary>
    [Fact]
    public void FightWithoutPosition_IsAStep()
    {
        Hold(6, enemies: 2, located: false);
        Hold(1, located: false);
        Act(new GameAction { Kind = GameActionKinds.Fight, Seconds = 10 });
        Hold(1);

        Assert.Equal(["fight"], Kinds(Assert.Single(Build())));
    }

    /// <summary>爬到一半松手的不写；掉下来退回去重爬的只留最后一次；台阶一样的两面墙都留着</summary>
    [Theory]
    [InlineData("松手", 1)]
    [InlineData("掉下来", 1)]
    [InlineData("两面墙", 2)]
    public void FailedClimb_IsNotRepeated(string what, int expected)
    {
        Move(40, 0);
        Climb(12, 270);
        if (what == "松手")
        {
            Hold(0.5);
            Act(GameActionKinds.Drop);
        }

        if (what == "两面墙")
        {
            Move(41.5, 0);
        }
        else
        {
            Hold(4);
            Move(34, 0);
            Move(40, 0);
        }

        Climb(16, 270);
        Act(new GameAction { Kind = GameActionKinds.Move, Direction = "forward", Seconds = 4 });
        Move(70, 0);

        var script = Assert.Single(Build());
        Assert.Equal(expected, script.Steps.Count(x => x.Kind == GameActionKinds.Climb));
        Assert.Equal("path", script.Steps[0].Kind);
        Assert.Equal((40, 0), (script.Steps[1].Approach![^1].X, script.Steps[1].Approach![^1].Y));
        Assert.Empty(Handoffs(script));
    }

    /// <summary>做不准的界面不照着点，说清楚做过什么</summary>
    [Theory]
    [InlineData("小游戏", "认不出的界面", "点了 3 次")]
    [InlineData("背包", "打开了一个界面", "点了 3 次")]
    [InlineData("点太多", "打开了一个界面", "点了 12 次")]
    [InlineData("剧情里的界面", "这段剧情中途要操作界面", "点了 3 次")]
    public void UnclearMenus_AreHandedOff(string what, string expected, string count)
    {
        Move(30, 0);
        if (what == "背包")
        {
            Hold(3);
            Scene(FrameScenes.Menu, 1);
            Act(new GameAction { Kind = GameActionKinds.Open, Target = "bag" });
        }
        else
        {
            Hold(4, "棋盘");
            Scene(what == "剧情里的界面" ? FrameScenes.Dialog : FrameScenes.Menu, 1);
            Act(GameActionKinds.Interact);
        }

        for (var i = 0; i < (what == "点太多" ? 12 : 3); i++)
        {
            Scene(what == "小游戏" ? FrameScenes.Unknown : FrameScenes.Menu, 6);
            Click(300 + 50 * i, 400);
        }

        Scene(what == "剧情里的界面" ? FrameScenes.Dialog : FrameScenes.Menu, 2);
        Hold(1);
        Act(GameActionKinds.Back);
        Move(60, 0);

        var script = Assert.Single(Build());
        var handoff = Assert.Single(Handoffs(script));
        Assert.Contains(expected, handoff);
        Assert.Contains(count, handoff);
        Assert.DoesNotContain(script.Steps, x => x.Kind is GameActionKinds.ClickUi or GameActionKinds.Talk);
        Assert.Equal(what == "背包" ? 0 : 1, Prompts(script).Count);
    }

    /// <summary>只是打开地图、背包看一眼就关掉，旁边刚好有提示：什么都不写</summary>
    [Theory]
    [InlineData(FrameScenes.Map, true)]
    [InlineData(FrameScenes.Menu, false)]
    public void JustLooking_IsIgnored(string scene, bool isClicked)
    {
        Move(30, 0);
        Hold(3, "米哈伊尔");
        Scene(scene, 1);
        Act(new GameAction { Kind = GameActionKinds.Open, Target = "map" });
        Scene(scene, 6);
        if (isClicked)
        {
            Click(400, 400);
            Scene(scene, 5);
        }

        Hold(1, "米哈伊尔");
        Act(GameActionKinds.Back);
        Move(60, 0);

        Assert.Equal(["path"], Kinds(Assert.Single(Build())));
    }

    /// <summary>抬头多高读不出来：从加载画面起都知道的照做，在别处对准过目标的交接，连着几箭只交接一次</summary>
    [Theory]
    [InlineData("抬头", "path,look,aim_shot")]
    [InlineData("就地对准", "path,look,look_at,look,aim_shot")]
    [InlineData("在别处对准", "path,handoff")]
    [InlineData("没有传送过", "path,handoff")]
    public void AimShot_NeedsKnownPitch(string what, string expected)
    {
        if (what != "没有传送过")
        {
            Teleport("远处", 1000, 1000);
        }

        Move(_at.X + 20, _at.Y);
        if (what == "抬头")
        {
            Hold(5, yaw: 80);
            Act(new GameAction { Kind = GameActionKinds.Look, YawDeg = 80, PitchDeg = 25 });
        }
        else if (what != "没有传送过")
        {
            Hold(5, yaw: 80);
            Act(new GameAction { Kind = GameActionKinds.LookAt, X = 600, Y = 300 });
        }

        if (what == "在别处对准")
        {
            Move(_at.X + 20, _at.Y);
        }

        Hold(6, yaw: 85);
        Act(new GameAction { Kind = GameActionKinds.AimShot });
        if (expected.EndsWith("handoff"))
        {
            Hold(6, yaw: 100);
            Act(new GameAction { Kind = GameActionKinds.AimShot, X = 500, Y = 400 });
        }

        var script = Assert.Single(Build());
        Assert.Equal(expected.Split(','), Kinds(script));
        if (what == "抬头")
        {
            Assert.Equal((85, 25), (script.Steps[1].YawDeg, script.Steps[1].PitchDeg));
        }
        else if (expected.EndsWith("handoff"))
        {
            Assert.Contains("85° 射正前方；镜头朝 100° 射画面上的 (500, 400)", Assert.Single(Handoffs(script)));
        }
    }

    /// <summary>脚本里做不了的、站在哪里做的看不准的，写成交接</summary>
    [Fact]
    public void Unrepeatable_IsHandedOff()
    {
        Move(30, 0);
        Hold(3);
        Scene(FrameScenes.Menu, 8);
        Hold(1);
        Act(new GameAction { Kind = GameActionKinds.SetTime, Hour = 6, Minute = 0 });
        Move(60, 0);
        Hold(5);
        Walk(66, 0);
        Hold(1);
        Act(new GameAction
        {
            Kind = GameActionKinds.Sequence,
            Steps = [new GameAction { Kind = GameActionKinds.Move, Direction = "forward", Seconds = 1 }, new GameAction { Kind = GameActionKinds.UseSpecial, Target = "gadget" }]
        });
        Move(90, 0);

        var handoffs = Handoffs(Assert.Single(Build()));
        Assert.Equal(2, handoffs.Count);
        Assert.Contains("06:00", handoffs[0]);
        Assert.Contains("边走边用特殊动作或小道具 1 次", handoffs[1]);
    }

    /// <summary>连着做的拆开写：换人、放技能、交互都在</summary>
    [Fact]
    public void Sequence_IsUnfolded()
    {
        Move(30, 0);
        Hold(4, "石碑", yaw: 10);
        Hold(0.5, "石碑", slot: 2, yaw: 10);
        Hold(1.5, slot: 2, yaw: 10);
        Act(new GameAction
        {
            Kind = GameActionKinds.Sequence,
            Steps =
            [
                new GameAction { Kind = GameActionKinds.SwitchCharacter, Slot = 2 }, new GameAction { Kind = GameActionKinds.Interact },
                new GameAction { Kind = GameActionKinds.Cast, Skill = "burst" }
            ]
        });
        Move(60, 0);

        var steps = Assert.Single(Build()).Steps;
        Assert.Equal(["path", "wait_for", "interact", "look", "switch_character", "cast", "path"], steps.Select(x => x.Kind));
        Assert.Equal((10, 2, "burst"), (steps[3].YawDeg, steps[4].Slot, steps[5].Skill));
    }

    /// <summary>时间线上只有没做成的动作时，和没有 AI 一样按画面整理路线</summary>
    [Fact]
    public void FailedActions_WriteNothing()
    {
        Move(30, 0);
        foreach (var kind in new[] { GameActionKinds.Cast, GameActionKinds.AimShot, GameActionKinds.UseSpecial, GameActionKinds.Fight, GameActionKinds.Interact })
        {
            Hold(4, yaw: 0);
            Act(kind, false);
        }

        Move(60, 0);

        var script = Assert.Single(Build());
        Assert.Equal(["path"], Kinds(script));
        Assert.Null(script.Info.Warnings);
    }
}
