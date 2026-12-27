using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Observation;
using BetterGenshinImpact.GameTask.Recording;
using BetterGenshinImpact.Service.Control;
using BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests;
using Vanara.PInvoke;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Control;

/// <summary>AI 跑图的整理：犹豫、没生效的、走错的不写，做成的写成步骤，照做不准的写成交接</summary>
public sealed partial class RecordingTests
{
    private static readonly IReadOnlyList<ScreenText> Choices = [new("打听消息", 691, 571, 745, 595), new("再见。", 691, 731, 728, 755)];

    /// <summary>AI 刚做完一个动作。时间线上只有做完的时刻，按下是在这之前</summary>
    private void Act(string kind, bool isCompleted = true) => Act(new GameAction { Kind = kind }, isCompleted);

    private void Act(GameAction action, bool isCompleted = true) =>
        _events.Add(new RecordEvent { T = _time, Kind = RecordEvent.McpAction, Action = action, Completed = isCompleted });

    /// <summary>AI 按住前进走过去，走到就停</summary>
    private void Move(double x, double y, bool isCompleted = true)
    {
        var since = _time;
        Walk(x, y);
        var seconds = _time - since;
        Stay(0.75);
        Act(new GameAction { Kind = GameActionKinds.Move, Direction = "forward", Seconds = seconds }, isCompleted);
    }

    /// <summary>站着不动，可以指定谁在场上、镜头朝哪</summary>
    private void Hold(double seconds, string? prompt = null, int enemies = 0, int slot = 1, double? yaw = null, bool located = true)
    {
        for (var i = 0; i < seconds * 4; i++)
        {
            World(prompt, enemies: enemies, yaw: yaw, located: located);
            _samples[^1] = _samples[^1] with { Slot = slot };
        }
    }

    /// <summary>看着提示想一会儿，再按交互键，提示不见了</summary>
    private void Press(string prompt, string? then = null)
    {
        Hold(4, prompt);
        Hold(1, then);
        Act(GameActionKinds.Interact);
    }

    private void Click(int x, int y) => Act(new GameAction { Kind = GameActionKinds.ClickUi, X = x, Y = y });

    /// <summary>AI 用传送动作走</summary>
    private void Teleport(string to, double x, double y)
    {
        Travel(x, y);
        Hold(0.5);
        Act(new GameAction { Kind = GameActionKinds.Teleport, To = to });
    }

    private static List<string> Handoffs(RecordedScript script) => script.Steps.Where(x => x.Kind == GameActionKinds.Handoff).Select(x => x.Message!).ToList();

    private static List<string?> Prompts(RecordedScript script) => script.Steps.Where(x => x.Kind == GameActionKinds.Interact).Select(x => x.Prompt).ToList();

    /// <summary>一段完整的 AI 跑图：犹豫、走错、没按上、失败重试、对话、传送、战斗、技能、界面、解谜、射箭</summary>
    private void RecordWholeRun()
    {
        // 开头来回看，走错一小段再退回来
        Hold(5);
        Act(GameActionKinds.LookAround);
        foreach (var yaw in new[] { 30, 300, 90 })
        {
            Hold(5, yaw: yaw);
            Act(new GameAction { Kind = GameActionKinds.Look, YawDeg = yaw });
        }

        Move(20, 0);
        Hold(20);
        Move(20, 12);
        Hold(8);
        Move(20, 0);
        Move(40, 0, false); // 看到提示就停下，不算没走

        // 第一次没按上；第二次进了对话，点第二个选项
        Hold(3, "凯瑟琳");
        Act(GameActionKinds.Interact);
        Hold(6, "凯瑟琳");
        Scene(FrameScenes.Dialog, 1);
        Act(GameActionKinds.Interact);
        for (var i = 0; i < 24; i++)
        {
            Add(new RecordSample { Scene = FrameScenes.Dialog, Prompt = "打听消息", Options = Choices });
        }

        Scene(FrameScenes.Dialog, 1.5);
        Click(710, 743);
        Scene(FrameScenes.Dialog, 2);

        // 往错的方向走了很远，传送第一次没成，第二次才走
        Move(80, -60);
        Hold(6);
        Scene(FrameScenes.Map, 3);
        Act(new GameAction { Kind = GameActionKinds.Teleport, To = "远处" }, false);
        Scene(FrameScenes.Map, 1);
        Hold(5);
        Teleport("远处", 1002, 1000);

        // 自动战斗，中间断开过；打完用技能解机关
        Move(1030, 1000);
        Hold(3, enemies: 2);
        Act(new GameAction { Kind = GameActionKinds.Fight, Seconds = 10 }, false);
        Hold(8, enemies: 2);
        Hold(4, enemies: 1);
        Hold(1);
        Act(new GameAction { Kind = GameActionKinds.Fight, Seconds = 20 });
        Hold(6);
        Move(1060, 1000);
        Hold(6, slot: 2, yaw: 90);
        Act(new GameAction { Kind = GameActionKinds.Cast, Skill = "skill" });
        Hold(5);

        // 打开界面点两下再关掉，第一下点偏了
        Move(1080, 1000);
        Hold(4, "合成台");
        Scene(FrameScenes.Menu, 1);
        Act(GameActionKinds.Interact);
        Scene(FrameScenes.Menu, 6);
        Click(500, 480);
        Scene(FrameScenes.Menu, 6);
        Click(505, 500);
        Scene(FrameScenes.Menu, 6);
        Click(800, 900);
        Scene(FrameScenes.Menu, 5);
        Hold(1);
        Act(GameActionKinds.Back);

        // 解谜：在一处反复打
        Move(1110, 1000);
        for (var i = 0; i < 8; i++)
        {
            Hold(5, yaw: 45 * i);
            Act(GameActionKinds.Attack);
        }

        // 传送后没抬过头就射箭，照着射
        Teleport("起点", 0, 0);
        Move(20, 0);
        Hold(6, yaw: 270);
        Act(new GameAction { Kind = GameActionKinds.AimShot });
        Hold(3);
        Move(40, 0);
        Press("调查");
        Hold(5);
    }

    [Fact]
    public void AiRun_BecomesCleanPackage()
    {
        RecordWholeRun();

        var script = Assert.Single(Build());

        Assert.Equal(
            [
                "path", "wait_for", "interact", "wait_for", "talk", // 走错的、没按上的、来回看的都不写
                "path", "look", "switch_character", "cast", // 打错方向又传送走的那段没有了；战斗在路线里
                "path", "wait_for", "interact", "wait_for", "wait", "click_ui", "wait", "click_ui", "wait", "back", "wait_for", // 点偏的那一下不写
                "path", "handoff", // 解谜
                "path", "look", "aim_shot", "path", "wait_for", "interact"
            ],
            Kinds(script));
        Assert.Equal(["凯瑟琳", "合成台", "调查"], Prompts(script));
        Assert.Equal(["再见。"], script.Steps[4].Choices);

        var paths = script.Steps.Where(x => x.Kind == GameActionKinds.Path).Select(x => Positions(script, x)).ToList();
        Assert.All(paths[0], x => Assert.InRange((double)x["y"]!, -0.5, 3)); // 走错的一小段剪掉了
        Assert.Equal((1000, 1000), ((double)paths[1][0]["x"]!, (double)paths[1][0]["y"]!));
        Assert.Equal(1030, (double)Assert.Single(paths[1], x => (string?)x["action"] == "fight")["x"]!); // 两次自动战斗是一场
        Assert.DoesNotContain(paths.SelectMany(x => x), x => (double)x["y"]! < -1);

        Assert.Equal((90, 2), (script.Steps[6].YawDeg, script.Steps[7].Slot));
        Assert.Equal([(505, 500), (800, 900)], script.Steps.Where(x => x.Kind == GameActionKinds.ClickUi).Select(x => (x.X!.Value, x.Y!.Value)));
        Assert.Contains("普通攻击 8 次", Assert.Single(Handoffs(script)));
        Assert.Equal(["fight"], script.Info.Needs);

        var warnings = string.Join("\n", script.Info.Warnings!);
        Assert.Contains("有 1 段路 AI 走完就传送走了", warnings);
        Assert.Contains("有 1 处界面是照着 AI 点过的位置点的", warnings);
        Assert.Contains("当作没按上，没有写进步骤。如果是并排的几个同名东西，回放时会少拿：凯瑟琳", warnings);
    }

    /// <summary>存成包后能分享，读得出来，执行器从头做到交接，再从下一步做完</summary>
    [Fact]
    public async Task AiRun_IsAcceptedByInspectorAndPlayer()
    {
        RecordWholeRun();
        var result = RecordedScriptSaver.Save(_folder, "跑图", Build());
        Assert.True(result.Shareable);
        Assert.Empty(ScriptPackageInspector.Inspect(Path.Combine(_folder, "跑图")));

        var (script, _, assets) = new AiScriptStore(_folder).Load("跑图");
        using var _ = assets;
        var (scene, slot, prompt) = (FrameScenes.World, 1, "凯瑟琳");
        var game = new FakeActionGame { State = () => scene == FrameScenes.World ? FakeActionGame.World(prompt, slot) : FakeActionGame.Scene(scene) };
        var talked = 0;
        game.KeyPressed = key =>
        {
            // 按一下进对话，再按两下说完；合成台打开界面，按返回关掉
            (scene, talked) = (key, scene) switch
            {
                (User32.VK.VK_F, FrameScenes.World) => (prompt == "凯瑟琳" ? FrameScenes.Dialog : prompt == "合成台" ? FrameScenes.Menu : scene, 0),
                (User32.VK.VK_F, FrameScenes.Dialog) => (talked > 0 ? FrameScenes.World : scene, talked + 1),
                (User32.VK.VK_ESCAPE, _) => (FrameScenes.World, 0),
                _ => (scene, talked)
            };
            prompt = scene == FrameScenes.Dialog ? "合成台" : scene == FrameScenes.Menu ? "调查" : prompt;
            slot = key == User32.VK.VK_2 ? 2 : slot;
        };

        var progress = new AiScriptProgress();
        await new GameActionExecutor(game).RunScriptAsync(script.Steps!, progress, assets);
        Assert.Equal((ActionStopReasons.Handoff, 23), (progress.StopReason, progress.ResumeFrom));
        Assert.All(progress.GetSteps().Steps, x => Assert.False(x.ContainsKey("searched"))); // 每一处等的都等到了
        Assert.Contains((505, 500), game.CursorPath);
        Assert.Contains((800, 900), game.CursorPath);

        progress = new AiScriptProgress();
        await new GameActionExecutor(game).RunScriptAsync(script.Steps!, progress, assets, 23);
        Assert.True(progress.Completed);
        Assert.Equal(6, game.Followed.Count);
    }

    /// <summary>AI 每走一步都要想，想多久都不是停下来解谜；长时间没有动作的才是</summary>
    [Fact]
    public void Thinking_IsNotAPuzzle()
    {
        Move(30, 0);
        Press("调查");
        for (var i = 0; i < 6; i++)
        {
            Hold(20);
            Act(GameActionKinds.LookAround);
        }

        Move(60, 0);
        Assert.Equal(["path", "wait_for", "interact", "path"], Kinds(Assert.Single(Build())));

        Hold(120); // 45 秒以内算在想，更久的是没有人在管，整段都不算
        Move(90, 0);
        Assert.Contains("停了约 116 秒", Assert.Single(Handoffs(Assert.Single(Build()))));
    }

    /// <summary>想的时候认不出位置，人没有动，路线不算断；走动过的才算，做过的事写进交接</summary>
    [Fact]
    public void Lost_OnlyWhenItMoved()
    {
        Move(30, 0);
        Hold(15, located: false);
        Act(GameActionKinds.LookAround);
        Hold(5);
        Move(60, 0);
        Assert.Equal(["path"], Kinds(Assert.Single(Build())));

        Hold(4, located: false);
        Act(new GameAction { Kind = GameActionKinds.Move, Direction = "forward", Seconds = 3 });
        Hold(4, "机关", located: false);
        Hold(1, located: false);
        Act(GameActionKinds.Interact);
        _at = (80, 0);
        Hold(1);
        Move(110, 0);

        var script = Assert.Single(Build());
        Assert.Equal(["path", "handoff", "path"], Kinds(script));
        Assert.EndsWith("当时 AI 做了：按交互键 1 次", Assert.Single(Handoffs(script)));
    }

    /// <summary>位置反复认错时，一样的交接只留一次</summary>
    [Fact]
    public void RepeatedHandoffs_AreMerged()
    {
        Move(30, 0);
        foreach (var x in new[] { 300, 30, 300 })
        {
            _at = (x, 0);
            Hold(3);
            Act(GameActionKinds.LookAround);
        }

        Move(330, 0);

        Assert.Equal(["path", "handoff", "path"], Kinds(Assert.Single(Build())));
    }

    /// <summary>站着没动，刚好认不出位置时按的交互键照样写</summary>
    [Fact]
    public void PressWithoutPosition_IsKeptWhenStandingStill()
    {
        Move(30, 0);
        Hold(3, "宝箱");
        Hold(4, "宝箱", located: false);
        Hold(1, located: false);
        Act(GameActionKinds.Interact);
        Move(60, 0);

        Assert.Equal(["path", "wait_for", "interact", "path"], Kinds(Assert.Single(Build())));
    }

    /// <summary>人走开了提示才不见，AI 没有按：不算交互，但要说出来。没有 AI 时照旧算</summary>
    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public void VanishedPrompt_NeedsAPress(bool isAi, int expected)
    {
        Walk(30, 0);
        Stay(3, "米哈伊尔");
        Stay(3);
        if (isAi)
        {
            Act(GameActionKinds.LookAround);
        }

        Walk(60, 0);

        var script = Assert.Single(Build());
        Assert.Equal(expected, Prompts(script).Count);
        Assert.Equal(isAi, script.Info.Warnings?.Any(x => x.Contains("没有按交互键") && x.Contains("米哈伊尔")) == true);
    }

    /// <summary>几条提示并列，滚到第二条才按：回放时也先滚；接着按第一条，不会丢</summary>
    [Fact]
    public void ParallelPrompts_AreSwitched()
    {
        Move(30, 0);
        Hold(4, "甜甜花");
        Hold(1, "普通的宝箱");
        Act(new GameAction { Kind = GameActionKinds.Scroll, X = 500, Y = 500, Direction = "down", Clicks = 1 });
        Press("普通的宝箱", "甜甜花");
        Press("甜甜花");
        Move(60, 0);

        var steps = Assert.Single(Build()).Steps;
        Assert.Equal(["path", "wait_for", "scroll", "interact", "wait_for", "interact", "path"], steps.Select(x => x.Kind));
        Assert.Equal("甜甜花", steps[1].Until!.Prompt);
        Assert.Equal(("down", 1), (steps[2].Direction, steps[2].Clicks));
        Assert.Equal(["普通的宝箱", "甜甜花"], steps.Where(x => x.Kind == GameActionKinds.Interact).Select(x => x.Prompt));
    }

    /// <summary>传送走之前白走的路不写，留到最后做成事的地方；可能有用的、说不准的都留着</summary>
    [Theory]
    [InlineData("什么都没有", null)]
    [InlineData("开宝箱", 32d)]
    [InlineData("打怪", 30d)]
    [InlineData("自动拾取", 60d)]
    [InlineData("换任务", 60d)]
    [InlineData("没人管", 60d)]
    public void TeleportedAway_KeepsWhatWasDone(string what, double? until)
    {
        Move(30, 0);
        switch (what)
        {
            case "开宝箱":
                Press("宝箱");
                break;
            case "自动拾取":
                Hold(0.5, "甜甜花");
                Hold(2);
                break;
            case "打怪":
                Hold(6, enemies: 2);
                Hold(1);
                Act(new GameAction { Kind = GameActionKinds.Fight, Seconds = 10 });
                break;
            case "没人管":
                Hold(100);
                break;
        }

        Move(60, 0);
        Hold(4);
        Stay(1, quest: "序章\n去找凯瑟琳");
        Stay(12, quest: "序章\n去找凯瑟琳");
        Teleport("远处", 1000, 1000);
        Stay(12, quest: what == "换任务" ? "序章\n调查遗迹深处" : "序章\n去找凯瑟琳");
        Act(GameActionKinds.LookAround);
        Move(1030, 1000);

        var script = Assert.Single(Build());
        var paths = script.Steps.Where(x => x.Kind == GameActionKinds.Path).Select(x => Positions(script, x)).ToList();
        Assert.Equal(until, paths.Count > 1 ? Last(paths[0]).Item1 : null);
        Assert.Equal(until != 60, script.Info.Warnings?.Any(x => x.Contains("走完就传送走了")) == true);
        Assert.Equal((1000, 1000), ((double)Positions(script, script.Steps[^1])[0]["x"]!, (double)Positions(script, script.Steps[^1])[0]["y"]!));
    }

    /// <summary>人自己玩的，传送走之前的路一步不少</summary>
    [Fact]
    public void TeleportedAway_IsKeptWithoutAi()
    {
        Walk(60, 0);
        Travel(1000, 1000);
        Walk(1030, 1000);

        var script = Assert.Single(Build());
        Assert.Equal(["path", "path"], Kinds(script));
        Assert.Null(script.Info.Warnings);
    }

    /// <summary>落点认不出来，就照着 AI 说的地名传；没做成的传送不照着做</summary>
    [Theory]
    [InlineData(true, "teleport")]
    [InlineData(false, "handoff")]
    public void UnknownLanding_UsesTheTeleportAction(bool isCompleted, string expected)
    {
        Move(30, 0);
        Press("调查");
        Travel(500, 500);
        Hold(1);
        Act(new GameAction { Kind = GameActionKinds.Teleport, To = "龙脊雪山" }, isCompleted);
        Move(530, 500);

        var script = Assert.Single(Build());
        Assert.Equal(["path", "wait_for", "interact", expected, "path"], Kinds(script));
        Assert.Equal(isCompleted ? "龙脊雪山" : null, script.Steps[3].To);
    }
}
