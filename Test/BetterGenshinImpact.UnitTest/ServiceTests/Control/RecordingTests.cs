using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Observation;
using BetterGenshinImpact.GameTask.Recording;
using BetterGenshinImpact.Service.Control;
using Newtonsoft.Json.Linq;
using OpenCvSharp;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Control;

/// <summary>自动录制的整理：模拟玩一遍，看整理出的脚本包对不对、能不能被现有的脚本包检查接受</summary>
public sealed partial class RecordingTests : IDisposable
{
    private static readonly RecordedTeleport[] Teleports = [new(0, 0, "起点"), new(1000, 1000, "远处")];

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"BetterGI.UnitTest.{Guid.NewGuid():N}", "McpScripts");
    private readonly List<RecordSample> _samples = [];
    private readonly List<RecordEvent> _events = [];
    private double _time;
    private (double X, double Y) _at;

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(Path.GetDirectoryName(_folder)!, true); // 备份在旁边的 McpScriptsBackups，一起删掉
        }
    }

    private void Add(RecordSample sample)
    {
        _samples.Add(sample with { T = _time });
        _time = Math.Round(_time + 0.25, 2);
    }

    private void World(string? prompt = null, string? motion = null, int enemies = 0, string? quest = null, bool located = true, double? yaw = null) =>
        Add(new RecordSample
        {
            Scene = FrameScenes.World, X = located ? _at.X : null, Y = located ? _at.Y : null,
            Prompt = prompt, Motion = motion, Yaw = yaw, Enemies = enemies, Quest = quest, Slot = 1
        });

    /// <summary>每次样本走 1.5，相当于每秒 6</summary>
    private void Walk(double x, double y, string? motion = null)
    {
        var from = _at;
        var count = (int)Math.Ceiling(Math.Sqrt(Math.Pow(x - from.X, 2) + Math.Pow(y - from.Y, 2)) / 1.5);
        for (var i = 1; i <= count; i++)
        {
            _at = (from.X + (x - from.X) * i / count, from.Y + (y - from.Y) * i / count);
            World(motion: motion);
        }
    }

    private void Stay(double seconds, string? prompt = null, int enemies = 0, string? quest = null, bool located = true)
    {
        for (var i = 0; i < seconds * 4; i++)
        {
            World(prompt, enemies: enemies, quest: quest, located: located);
        }
    }

    private void Scene(string scene, double seconds, string? prompt = null)
    {
        for (var i = 0; i < seconds * 4; i++)
        {
            Add(new RecordSample { Scene = scene, Prompt = prompt });
        }
    }

    private IReadOnlyList<RecordedScript> Build()
    {
        var header = new RecordHeader
        {
            StartedAt = DateTimeOffset.Now, BgiVersion = "0.68.0", MapName = "Teyvat", MapMatchMethod = "TemplateMatch",
            Party = [new RecordedCharacter(1, "可莉", "萝莉"), new RecordedCharacter(2, "钟离", "成男")]
        };
        return new RecordingBuilder(header, _samples, _events, (at, range) =>
            Teleports.FirstOrDefault(t => Math.Sqrt(Math.Pow(t.X - at.X, 2) + Math.Pow(t.Y - at.Y, 2)) <= range)).Build();
    }

    private static List<JToken> Positions(RecordedScript script, GameAction step) => JObject.Parse(script.Paths[step.File!])["positions"]!.ToList();

    private static (double, double) Last(List<JToken> positions) => ((double)positions[^1]["x"]!, (double)positions[^1]["y"]!);

    [Fact]
    public void WholeQuest_BecomesReplayablePackage()
    {
        Stay(12, quest: "序章\n去找凯瑟琳");
        Walk(40, 0);
        Stay(1, "凯瑟琳");
        Scene(FrameScenes.Dialog, 5);
        Scene(FrameScenes.Dialog, 1, "每日委托");
        Scene(FrameScenes.Dialog, 1, "打听消息"); // 滚到第二项按交互键
        Scene(FrameScenes.Dialog, 3);
        IReadOnlyList<ScreenText> options = [new("打听消息", 691, 571, 745, 595), new("再见。", 691, 731, 728, 755)];
        Add(new RecordSample { Scene = FrameScenes.Dialog, Prompt = "打听消息", Options = options, Cursor = [500, 500] });
        Add(new RecordSample { Scene = FrameScenes.Dialog, Cursor = [820, 750] }); // 最后一刻移过去，用鼠标点的，高亮没变
        Scene(FrameScenes.Dialog, 1);
        Stay(12, quest: "序章\n调查遗迹深处");
        Walk(60, 0);
        Scene(FrameScenes.Map, 4);
        Scene(FrameScenes.Loading, 4);
        Add(new RecordSample { Scene = FrameScenes.World, X = 4031, Y = 4118 }); // 画面淡入时定位认错
        _at = (1003, 1002);
        Stay(5, quest: "新任务\n莉安的苦恼"); // 弹窗，不算换了任务
        Walk(1030, 1002);
        for (var i = 0; i < 12; i++)
        {
            World(motion: FrameMotions.Climb, yaw: 90.4); // 直上的墙，坐标不变
        }

        Walk(1036, 1002);
        Walk(1060, 1002, FrameMotions.Glide);
        Stay(4, enemies: 2);
        Stay(4, enemies: 1);
        Scene(FrameScenes.Defeated, 0.25); // 复苏提示闪了一下，马上切了人
        Walk(1080, 1002);
        Stay(1, "调查");
        Stay(2);

        var script = Assert.Single(Build());
        var kinds = script.Steps.Select(x => x.Kind).ToList();

        Assert.Equal(
            [
                "path", "wait_for", "interact", "wait_for", "talk", // 走过去，对话
                "wait_for", "path", "path", "climb", "path", "wait_for", "interact" // 新阶段，传送，爬墙，路上打架，调查
            ],
            kinds);
        Assert.Equal("凯瑟琳", script.Steps[2].Prompt);
        Assert.Equal(["打听消息", "再见。"], script.Steps[4].Choices);
        Assert.Equal("调查", script.Steps[^1].Prompt);

        var paths = script.Steps.Where(x => x.Kind == GameActionKinds.Path).Select(x => Positions(script, x)).ToList();
        Assert.Equal("teleport", (string?)paths[0][0]["type"]);
        Assert.Equal("target", (string?)paths[0][^1]["type"]);
        Assert.Equal((42, 0), Last(paths[0])); // 停在刚出现提示的地方，回放时再往里走一点
        Assert.Equal((1000, 1000), ((double)paths[2][0]["x"]!, (double)paths[2][0]["y"]!));
        Assert.Equal("teleport", (string?)paths[2][0]["type"]);
        Assert.Equal("target", (string?)paths[2][^1]["type"]); // 走准到墙根再爬
        Assert.Equal(90, script.Steps.Single(x => x.Kind == GameActionKinds.Climb).YawDeg);
        Assert.Equal("walk", (string?)paths[3][^1]["move_mode"]);
        Assert.Contains(paths[3], x => (string?)x["move_mode"] == "fly");
        Assert.Equal(1060, (double)Assert.Single(paths[3], x => (string?)x["action"] == "fight")["x"]!); // 打完接着走，失败时能从传送点重来

        Assert.Equal(["去找凯瑟琳", "调查遗迹深处"], script.Info.Stages);
        Assert.Equal(["climb", "fight", "glide"], script.Info.Needs);
        Assert.Equal("萝莉", script.Info.MainCharacter!.Body);
        Assert.Equal(["可莉"], script.Info.Fighters);

        // 现有的脚本包检查要能原样接受，再读出来时带上体型提醒
        var store = new AiScriptStore(_folder);
        var saved = store.Save(new ControlAiScript { Name = "录制", Steps = script.Steps, Recording = script.Info },
            new AiScriptFiles { Paths = script.Paths });
        Assert.DoesNotContain(saved.Notes ?? [], x => x.Contains("没有用到"));
        var (loaded, notes, assets) = store.Load("录制");
        using (assets)
        {
            Assert.Equal(script.Steps.Count, loaded.Steps!.Count);
            Assert.Equal(["可莉"], assets.Fighters);
            Assert.Contains(notes, x => x.Contains("可莉") && x.Contains("萝莉") && x.Contains("攀爬"));
        }

        // 改过再存，录制信息还在
        store.Save(new ControlAiScript { Name = "录制", Steps = loaded.Steps }, null);
        Assert.NotNull(JObject.Parse(File.ReadAllText(Path.Combine(_folder, "录制", "process.json")))["recording"]);
    }

    [Fact]
    public void Detour_IsCutButRouteStaysOnTrack()
    {
        Walk(50, 0);
        Walk(50, 30); // 走错了，原路返回
        Walk(50, 0);
        Walk(100, 0);
        var track = _samples.Select(x => new TrackPoint(x.X!.Value, x.Y!.Value, null)).ToList();

        var route = RouteCleaner.Clean(track);

        Assert.All(route, x => Assert.InRange(x.Y, -0.1, 3));
        Assert.Equal(100, route[^1].X, 3);
        Assert.InRange(route.Count, 2, 8);
        Assert.All(route.Zip(route.Skip(1)), x => Assert.True(x.First.DistanceTo(x.Second) <= 50.1));
    }

    [Fact]
    public void Loop_IsKept()
    {
        // 旋转楼梯：坐标没有高度，绕一圈回到原处也不能剪
        for (var i = 0; i <= 72; i++)
        {
            _at = (10 * Math.Cos(i * Math.PI / 18), 10 * Math.Sin(i * Math.PI / 18));
            World();
        }

        var route = RouteCleaner.Clean(_samples.Select(x => new TrackPoint(x.X!.Value, x.Y!.Value, null)).ToList());
        var length = route.Zip(route.Skip(1)).Sum(x => x.First.DistanceTo(x.Second));

        Assert.InRange(length, 110, 127); // 两圈约 125.7
    }

    [Fact]
    public void UnclearParts_BecomeHandoffsInOrder()
    {
        Walk(30, 0);
        _events.Add(new RecordEvent { T = _time, Kind = RecordEvent.Mark, Message = "这里要选第二个选项" });
        World();
        Walk(60, 0);
        Stay(30); // 停很久
        Walk(90, 0);
        Stay(12, located: false); // 定位丢失
        _at = (120, 0);
        Walk(150, 0);
        Stay(1, "提交道具");
        Scene(FrameScenes.Menu, 3);
        Walk(180, 0);
        Stay(1, "进入秘境");
        Scene(FrameScenes.Domain, 20);
        Stay(2);

        var handoffs = Build().SelectMany(x => x.Steps).Where(x => x.Kind == GameActionKinds.Handoff).Select(x => x.Message!).ToList();

        Assert.Equal(5, handoffs.Count);
        Assert.Equal("这里要选第二个选项", handoffs[0]);
        Assert.Contains("停了约", handoffs[1]);
        Assert.Contains("定位不到", handoffs[2]);
        Assert.Contains("打开了一个界面", handoffs[3]);
        Assert.Contains("秘境", handoffs[4]);
    }

    [Fact]
    public void BriefMisreads_AreIgnored()
    {
        Walk(30, 0);
        Scene(FrameScenes.Unknown, 0.5);
        Walk(60, 0);
        Add(new RecordSample { Scene = FrameScenes.World, X = 4000, Y = -3000 }); // 定位认错一次
        Walk(90, 0);
        Stay(2, enemies: 1); // 只是路过敌人
        Walk(120, 0);

        var script = Assert.Single(Build());

        Assert.Equal(GameActionKinds.Path, Assert.Single(script.Steps).Kind);
        Assert.Equal((120, 0), Last(Positions(script, script.Steps[0])));
    }

    [Fact]
    public void LongRecording_IsSplitIntoPackages()
    {
        for (var i = 0; i < 60; i++)
        {
            Walk(_at.X + 10, 0);
            Stay(1, "调查");
            Stay(1);
        }

        var scripts = Build();

        Assert.True(scripts.Count >= 2);
        Assert.Equal(60, scripts.Sum(x => x.Paths.Count));
        Assert.All(scripts, x =>
        {
            Assert.InRange(x.Steps.Count, 1, 100);
            Assert.InRange(x.Paths.Count, 1, 50);
        });
    }

    [Fact]
    public void Interaction_IsSeenWhenStoppingLate()
    {
        Walk(30, 0);
        World("调查");
        World("调查");
        _at = (_at.X + 1.5, _at.Y); // 按下后才停住
        Stay(2);
        Walk(60, 0);
        for (var i = 0; i < 4; i++)
        {
            Walk(_at.X + 1.5, 0);
            _samples[^1] = _samples[^1] with { Prompt = "甜甜花" }; // 跑过去，没有停
        }

        Walk(90, 0);
        World("米哈伊尔");
        World("米哈伊尔");
        foreach (var step in new[] { 1.4, 0.5, 0.2 }) // 路过，正好慢下来
        {
            _at = (_at.X + step, _at.Y);
            World();
        }

        Walk(120, 0);

        Assert.Equal(["调查"], Assert.Single(Build()).Steps.Where(x => x.Kind == GameActionKinds.Interact).Select(x => x.Prompt));
    }

    /// <summary>远处先看到血条，跑过去两下打死，也算打过</summary>
    [Fact]
    public void QuickKill_IsStillAFight()
    {
        Stay(1, enemies: 1);
        Walk(30, 0);
        Stay(2.5, enemies: 3);
        Stay(1);

        var script = Assert.Single(Build());

        var fight = Assert.Single(Positions(script, script.Steps[0]), x => (string?)x["action"] == "fight");
        Assert.InRange((double)fight["x"]!, 20, 30);
        Assert.Equal(["可莉"], script.Info.Fighters);
    }

    /// <summary>开宝箱后进剧情，只交互一次；走进去触发的剧情，路上看到就停，没触发就往前走</summary>
    [Fact]
    public void ChestThenTalk_InteractsOnce()
    {
        Walk(30, 0);
        Stay(0.5, "普通的宝箱");
        Stay(0.5);
        Scene(FrameScenes.Unknown, 1);
        Scene(FrameScenes.Dialog, 3);
        Stay(5.5, enemies: 1); // 受伤的同伴头上也有血条
        Walk(80, 0);
        Scene(FrameScenes.Unknown, 2);
        Scene(FrameScenes.Dialog, 3);
        Stay(1);

        var steps = Assert.Single(Build()).Steps;

        Assert.Equal(["path", "wait_for", "interact", "wait_for", "talk", "path", "wait_for", "talk"], steps.Select(x => x.Kind));
        Assert.False(steps[3].Nearby);
        Assert.Equal(FrameScenes.Dialog, steps[5].Until!.Scene);
        Assert.True(steps[6].Nearby);
    }

    /// <summary>滑翔时就看到血条，打怪的地方要记在落地后站住打的那里</summary>
    [Fact]
    public void Fight_IsPlacedWhereItHappened()
    {
        Walk(20, 0, FrameMotions.Glide);
        Stay(0.5, enemies: 1);
        for (var i = 0; i < 11; i++)
        {
            _at = (_at.X + 1.5, 0);
            World(enemies: 1);
        }

        Stay(4, enemies: 3);

        var script = Assert.Single(Build());

        var fight = Assert.Single(Positions(script, script.Steps[0]), x => (string?)x["action"] == "fight");
        Assert.InRange((double)fight["x"]!, 26, 37);
        Assert.Equal("walk", (string?)fight["move_mode"]);
    }

    /// <summary>地图追踪离目标 2 以内就算到，爬墙不够准：最后 10 以内的拐点交给爬墙那一步走准，小弯也留着</summary>
    [Fact]
    public void Climb_ReachesLastCornerPrecisely()
    {
        Walk(40, 0);
        Walk(40, 3);
        Walk(41, 4);
        Walk(41, 6);
        for (var i = 0; i < 6; i++)
        {
            World(motion: FrameMotions.Climb, yaw: 0);
        }

        var script = Assert.Single(Build());
        Assert.Equal(["path", "climb"], script.Steps.Select(x => x.Kind));

        var approach = script.Steps[1].Approach!;
        Assert.Equal((41, 6), (approach[^1].X, approach[^1].Y));
        Assert.Contains(approach, x => Math.Abs(x.X - 40) < 0.5 && Math.Abs(x.Y) < 0.5);
        Assert.Contains(approach, x => Math.Abs(x.X - 40) < 0.5 && Math.Abs(x.Y - 3) < 0.6);
        var last = Positions(script, script.Steps[0])[^1];
        Assert.Equal("target", (string?)last["type"]);
        Assert.Equal((approach[0].X, approach[0].Y), ((double)last["x"]!, (double)last["y"]!));
    }

    /// <summary>爬上去之后的头几步也走准，而且不回头踩爬到顶的那个点，否则会从屋檐边掉下去</summary>
    [Fact]
    public void Climb_KeepsFirstStepsOnTop()
    {
        Walk(40, 0);
        for (var i = 0; i < 6; i++)
        {
            World(motion: FrameMotions.Climb, yaw: 270);
        }

        Walk(40.7, 0); // 先往前一小步，过了屋檐的缺口再转
        Walk(40.7, 3);
        Walk(60, 3);

        var script = Assert.Single(Build());
        Assert.Equal(["path", "climb", "path"], script.Steps.Select(x => x.Kind));

        var leave = script.Steps[1].Leave!;
        Assert.DoesNotContain(leave, x => x.X == 40 && x.Y == 0);
        Assert.Equal((40.7, 0), (leave[0].X, leave[0].Y));
        Assert.Contains(leave, x => Math.Abs(x.X - 40.7) < 0.3 && Math.Abs(x.Y - 3) < 0.6);
        Assert.All(Positions(script, script.Steps[2]), x => Assert.True((double)x["x"]! > leave[^1].X));
    }

    /// <summary>上面只走了几步就要交互：全程走准，不再加一条只有一个点的路线</summary>
    [Fact]
    public void Climb_ThenInteractNearby_WalksAllTheWay()
    {
        Walk(40, 0);
        for (var i = 0; i < 6; i++)
        {
            World(motion: FrameMotions.Climb, yaw: 270);
        }

        Walk(44, 0);
        Walk(44, 3);
        Stay(1, "调查");
        Stay(2);

        var script = Assert.Single(Build());
        Assert.Equal(["path", "climb", "wait_for", "interact"], script.Steps.Select(x => x.Kind));
        Assert.True(script.Steps[1].Leave![^1].Y >= 3);
    }

    [Fact]
    public void Climb_WithoutYaw_IsHandedOff()
    {
        Walk(20, 0);
        for (var i = 0; i < 6; i++)
        {
            World(motion: FrameMotions.Climb);
        }

        Walk(20, 20);
        World(motion: FrameMotions.Climb); // 一步就翻过去的矮坎
        World(motion: FrameMotions.Climb);
        Walk(20, 40);

        Assert.Equal(["path", "handoff", "path"], Assert.Single(Build()).Steps.Select(x => x.Kind));
    }

    [Fact]
    public void Nothing_ProducesNothing()
    {
        Stay(5);
        Assert.Empty(Build());
    }

    /// <summary>几秒认不出位置时路线直接连过去，要说出来；站着没动的不用说</summary>
    [Fact]
    public void ShortGap_IsConnectedButReported()
    {
        Walk(30, 0);
        Stay(3, located: false);
        Walk(33, 0);
        Assert.Null(Assert.Single(Build()).Info.Warnings);

        Stay(3, located: false);
        _at = (50, 0);
        Walk(80, 0);

        var script = Assert.Single(Build());
        Assert.Equal([GameActionKinds.Path], script.Steps.Select(x => x.Kind));
        Assert.Contains("有 1 段认不出位置", Assert.Single(script.Info.Warnings!));
    }

    /// <summary>没有坐标时，提示消失了也看不出按没按交互键：不写进步骤，但要说出来</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SparsePositions_DoNotInventInteractions(bool isLocatedAtPrompt)
    {
        Walk(30, 0);
        for (var i = 0; i < 4; i++)
        {
            _at = (_at.X + 1.5, 0);
            World("甜甜花", located: isLocatedAtPrompt); // 跑过去，没有停
        }

        for (var i = 0; i < 6; i++)
        {
            _at = (_at.X + 1.5, 0);
            World(located: i == 2);
        }

        Walk(80, 0);

        var script = Assert.Single(Build());

        Assert.DoesNotContain(script.Steps, x => x.Kind == GameActionKinds.Interact);
        Assert.Contains("甜甜花", Assert.Single(script.Info.Warnings!, x => x.Contains("交互键")));
    }

    /// <summary>中途去了别的地图：路线分开写，各用各的地图，坐标不混在一起</summary>
    [Fact]
    public void OtherMap_GetsItsOwnRoute()
    {
        Walk(30, 0);
        Scene(FrameScenes.Map, 2);
        Scene(FrameScenes.Loading, 2);
        var arrival = _samples.Count;
        _at = (30, 0); // 数字碰巧接得上，其实在另一张地图
        Stay(1);
        Walk(60, 0);
        for (var i = 0; i < _samples.Count; i++)
        {
            _samples[i] = _samples[i] with { Map = _samples[i].X is null ? null : i < arrival ? "Teyvat" : "Enkanomiya" };
        }

        var script = Assert.Single(Build());

        var maps = script.Steps.Where(x => x.Kind == GameActionKinds.Path).Select(x => (string?)JObject.Parse(script.Paths[x.File!])["info"]!["map_name"]);
        Assert.Equal(["Teyvat", "Enkanomiya"], maps);
        Assert.All(script.Paths.Values, x => Assert.DoesNotContain("Infinity", x));
    }

    /// <summary>别名也认；策略里没有的角色用最简单的打法</summary>
    [Fact]
    public void FighterStrategy_KeepsOnlyRecordedFighters()
    {
        string[] lines = ["// 说明 仆人", "钟离 s(0.2), e(hold)", "仆人 e, charge(0.35)", "", "班尼特 q", "仆人 attack(1)"];

        Assert.Equal("仆人 e, charge(0.35)\n仆人 attack(1)\n可莉 e, attack(3), check", RecordedFighters.BuildStrategy(lines, ["阿蕾奇诺", "可莉"]));
    }

    [Fact]
    public void Journal_RoundTripsAndSurvivesCut()
    {
        var path = Path.Combine(_folder, "a.jsonl");
        using (var journal = new RecordJournal(path, new RecordHeader { MapName = "Teyvat", Party = [new RecordedCharacter(1, "可莉", "萝莉")] }))
        {
            journal.Add([new RecordedCharacter(1, "可莉", "萝莉"), new RecordedCharacter(2, "钟离", "成男")]);
            journal.Add(new RecordSample { T = 1.5, Scene = FrameScenes.World, X = 1.25, Y = -2, Quest = "甲\n乙" });
            journal.Add(new RecordSample { T = 1.75, Scene = FrameScenes.Dialog, Prompt = "打听消息", Options = [new("再见。", 691, 731, 728, 755)], Cursor = [820, 750] });
            journal.Add(new RecordEvent { T = 2, Kind = RecordEvent.McpAction, Action = new GameAction { Kind = GameActionKinds.Interact }, Completed = true });
        }

        File.AppendAllText(path, "{\"sample\":{\"t\":3,");
        var session = RecordJournal.Read(path);

        Assert.Equal(["可莉", "钟离"], session.Header.Party.Select(x => x.Name));
        Assert.Equal(new RecordSample { T = 1.5, Scene = FrameScenes.World, X = 1.25, Y = -2, Map = "Teyvat", Quest = "甲\n乙" }, session.Samples[0]);
        Assert.Equal(new ScreenText("再见。", 691, 731, 728, 755), Assert.Single(session.Samples[1].Options!));
        Assert.Equal([820, 750], session.Samples[1].Cursor!);
        Assert.Equal(GameActionKinds.Interact, Assert.Single(session.Events).Action!.Kind);
    }

    [Theory]
    [InlineData("调查遗迹深处", "调查遣迹深处", true)]
    [InlineData("调查遗迹深处", "去找凯瑟琳", false)]
    public void QuestText_ToleratesMisreads(string a, string b, bool isSame) => Assert.Equal(isSame, QuestText.IsSame(a, b));

    [Fact]
    public void QuestText_DropsDistance() => Assert.Equal("去找凯瑟琳", QuestText.Clean(["去找凯瑟琳", "123m", " 45 м", "·", "I v.88", "Lv.90"]));

    /// <summary>位置取自 2026-12-23 实机截图：走近的人名牌落进了任务栏那块区域，留着会被录成新阶段</summary>
    [Fact]
    public void QuestText_IgnoresNameplates()
    {
        ScreenText[] texts =
        [
            new("雷蒙德", 88, 270, 131, 293), new("与维多利亚对话", 41, 232, 131, 256), new("<西风骑士>", 81, 301, 138, 318),
            new("高处 184m", 55, 258, 90, 278)
        ];

        Assert.Equal(["与维多利亚对话", "高处 184m"], QuestText.PickLines(texts));
    }

    [Fact]
    public void EnemyBars_AreCountedByShape()
    {
        using var frame = new Mat(1080, 1920, MatType.CV_8UC3, Scalar.Black);
        var red = new Scalar(90, 90, 255);
        Cv2.Rectangle(frame, new Rect(800, 300, 80, 5), red, -1);
        Cv2.Rectangle(frame, new Rect(900, 400, 5, 5), red, -1); // 太短
        Cv2.Rectangle(frame, new Rect(1000, 500, 80, 60), red, -1); // 太高

        Assert.Equal(1, SessionRecorder.CountEnemies(frame));
    }
}
