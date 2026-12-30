using BetterGenshinImpact.Core.Mask;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Observation;
using BetterGenshinImpact.Service.Control;
using BetterGenshinImpact.Service.Instance;
using Microsoft.Extensions.Logging.Abstractions;
using OpenCvSharp;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Control;

/// <summary>游戏画面上的 AI 状态：数得对、该收起时收起、不显示过时的距离，出错也不影响正在做的事</summary>
public sealed class AiStatusTests : IDisposable
{
    private static readonly AiScriptState Idle = new();
    private readonly FakeControlTarget _target = new();
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"BetterGI.UnitTest.{Guid.NewGuid():N}.json");
    private TimeSpan _now = TimeSpan.FromHours(1);
    private bool _showsTargets;

    private AiStatus Create() => new(() => _now, () => _showsTargets);

    public void Dispose() => File.Delete(_path);

    private static void Do(AiStatus status, string kind, object? result, bool lookOnly = false)
    {
        var work = status.Begin(ControlOperations.Act)!;
        work.Action = new GameAction { Kind = kind, LookOnly = lookOnly };
        status.End(work, result);
    }

    private static ControlActResult Moved(string? quest, int? distance) => new()
    {
        Completed = true,
        Details = quest is null ? [] : new Dictionary<string, object?> { ["quest"] = quest, ["distanceM"] = distance },
        Frames = [new ControlActFrame("after", new ControlFrame())]
    };

    [Fact]
    public async Task Handler_ShouldCountImagesGivenToAi_AndSkipFailures()
    {
        var status = Create();
        var handler = new ControlRequestHandler(_target, NullLogger.Instance, new ControlActivity(), status: status);
        Task Send(string operation) => handler.HandleAsync(InstanceIpcEnvelope.Request(operation), null, default, default);

        await Send(ControlOperations.Status);
        Assert.Null(status.Read(Idle, "F12"));

        // 还没连上游戏，截不到
        await Send(ControlOperations.Frame);
        Assert.Contains("截图 0 张", status.Read(Idle, "F12")!.Summary);
        Assert.Equal("等 AI 下一步", status.Read(Idle, "F12")!.Doing);

        _target.Frame = new ControlFrame { FrameSeconds = [0, 1, 2] };
        await Send(ControlOperations.Frame);
        Assert.Contains("截图 1 张", status.Read(Idle, "F12")!.Summary);
        Assert.Equal("等 AI 下一步，刚才：看画面", status.Read(Idle, "F12")!.Doing);

        Do(status, GameActionKinds.LookAround, new ControlActResult { Frames = [new("a", new ControlFrame()), new("b", new ControlFrame())] });
        Assert.Contains("截图 3 张", status.Read(Idle, "F12")!.Summary);
    }

    [Fact]
    public void Read_ShouldHideWhenAiStops_AndStartNewRoundAfterLongBreak()
    {
        var status = Create();
        Do(status, GameActionKinds.Move, Moved("旧任务", 30));
        _now += TimeSpan.FromMinutes(1.9);
        Assert.NotNull(status.Read(Idle, "F12"));
        _now += TimeSpan.FromMinutes(0.2);
        Assert.Null(status.Read(Idle, "F12"));

        _now += TimeSpan.FromMinutes(5);
        Do(status, GameActionKinds.Look, Moved(null, null));
        Assert.Contains("截图 2 张 · 旧任务 30 米", status.Read(Idle, "F12")!.Summary);

        _now += TimeSpan.FromMinutes(10.1);
        Do(status, GameActionKinds.Look, Moved(null, null));
        Assert.Equal("截图 1 张 · 停下按 F12 · N 隐藏", status.Read(Idle, "F12")!.Summary);
    }

    [Fact]
    public void Read_ShouldStayWhileScriptRuns()
    {
        var status = Create();
        var work = status.Begin(ControlOperations.ProjectRun)!;
        work.Script = "开宝箱";
        status.End(work, new ControlRun { Running = true });
        var running = new AiScriptState(new ControlRun { Running = true, Kind = ControlScriptRunner.AiScriptKind, CurrentStep = "5#2.1" });

        for (var i = 0; i < 20; i++)
        {
            _now += TimeSpan.FromMinutes(1);
            Assert.Equal("AI 正在跑脚本：开宝箱，第 5 步", status.Read(running, "F12")!.Doing);
        }

        var route = new AiScriptState(new ControlRun { Running = true, Kind = ControlScriptRunner.RouteKind }, "01-蒙德.json");
        Assert.Equal("AI 正在跑脚本：01-蒙德", status.Read(route, "F12")!.Doing);
        Assert.Equal("AI 已接手脚本", status.Read(route with { IsHandedOff = true }, "F12")!.Doing);

        _now += TimeSpan.FromMinutes(2.1);
        Assert.Null(status.Read(Idle, "F12"));
    }

    [Fact]
    public void Quest_ShouldBeForgottenWhenItMayBeOutdated()
    {
        var status = Create();
        string GetSummary() => status.Read(Idle, "F12")!.Summary;

        Do(status, GameActionKinds.FollowGuide, Moved("寻找线索", 123));
        Assert.Contains("寻找线索 123 米", GetSummary());
        Do(status, GameActionKinds.Look, Moved(null, null));
        Do(status, GameActionKinds.FollowGuide, Moved(null, null), lookOnly: true);
        Assert.Contains("寻找线索 123 米", GetSummary());

        // 中途断开，可能走了一半
        Do(status, GameActionKinds.Move, null);
        Assert.DoesNotContain("寻找线索", GetSummary());

        Do(status, GameActionKinds.Move, Moved("寻找线索", 99));
        status.End(status.Begin(ControlOperations.ProjectRun), null);
        Assert.Contains("99 米", GetSummary());
        status.End(status.Begin(ControlOperations.ProjectRun), new ControlRun { Running = true });
        Assert.DoesNotContain("99 米", GetSummary());
    }

    [Fact]
    public void Read_ShouldTellWhatIsGoingOn_AndHowToStop()
    {
        var status = Create();
        var work = status.Begin(ControlOperations.Act)!;
        work.Action = new GameAction { Kind = GameActionKinds.Move };

        var view = status.Read(Idle, "Ctrl+Alt+F12")!;
        Assert.Equal("AI 正在移动", view.Doing);
        Assert.Equal("截图 0 张 · 停下按 Ctrl+Alt+F12 · N 隐藏", view.Summary);
        Assert.Equal("一二三四五六七八九十一二三四五六…", AiStatus.Shorten("一二三四五六七八九十一二三四五六七"));
    }

    /// <summary>AI 只看过画面时，主桌面没人在看 F12，写了用户按下去也停不住</summary>
    [Fact]
    public void StopKey_ShouldBeShownOnlyWhenItWorks()
    {
        var status = Create();
        var permission = new ActionPermission(() => false);
        string GetSummary(bool isRoot) => status.Read(Idle, AiStatusHud.GetStopKey(isRoot, permission))!.Summary;

        status.End(status.Begin(ControlOperations.Frame), new ControlFrame());
        Assert.Equal("截图 1 张 · N 隐藏", GetSummary(isRoot: true));
        Assert.Equal("截图 1 张 · 停下按 Ctrl+Alt+F12 · N 隐藏", GetSummary(isRoot: false));

        // 首页显示着开关，但没在看 F12
        permission.IsUsed = true;
        Assert.Equal("截图 1 张 · N 隐藏", GetSummary(isRoot: true));

        permission.MarkUsed();
        Assert.Equal("截图 1 张 · 停下按 F12 · N 隐藏", GetSummary(isRoot: true));

        // 看急停键的线程不会结束，关掉开关让它停着
        permission.IsAllowed = false;
    }

    [Fact]
    public void Read_ShouldTellThatAiIsStopped()
    {
        var status = Create();
        Do(status, GameActionKinds.Move, Moved("寻找线索", 123));

        // 任务停下要一会儿，没停完不能说已经停下
        var running = new AiScriptState(new ControlRun { Running = true, Kind = ControlScriptRunner.RouteKind }, "01-蒙德.json");
        Assert.Equal("正在停下 AI 跑的脚本", status.Read(running, "F12", isStopped: true)!.Doing);

        var view = status.Read(Idle, "F12", isStopped: true)!;
        Assert.Equal("AI 已停下，要继续就到 BetterGI 首页重新打开", view.Doing);
        Assert.Equal("截图 1 张 · N 隐藏", view.Summary);

        Assert.Contains("停下按 F12", status.Read(Idle, "F12")!.Summary);
    }

    [Fact]
    public void Marks_ShouldBeKeptOnlyWhenDebugging_AndDisappearSoon()
    {
        var status = Create();
        void NoteAll()
        {
            status.Begin(ControlOperations.Act);
            status.NoteClick(500, 250);
            status.NotePrompt(new FrameState { InteractPromptY = 400 });
            status.NoteTrail(GuideTrail.FromPoints([.. Enumerable.Range(0, 12).Select(i => new Point2d(480, 370 - i * 20))]));
        }

        NoteAll();
        _showsTargets = true;
        Assert.Empty(status.Read(Idle, "F12")!.Marks);

        NoteAll();
        Assert.Equal([AiTarget.Click, AiTarget.Prompt, AiTarget.Trail], status.Read(Idle, "F12")!.Marks.Select(x => x.Target).Order());
        _now += TimeSpan.FromSeconds(3.1);
        Assert.Empty(status.Read(Idle, "F12")!.Marks);
    }

    [Fact]
    public async Task Failure_ShouldNotReachTheRequest()
    {
        var reported = 0;
        var status = new AiStatus(() => throw new InvalidOperationException("时钟坏了"), () => throw new InvalidOperationException("开关坏了"), _ =>
        {
            reported++;
            throw new InvalidOperationException("日志也坏了");
        });
        _target.Frame = new ControlFrame();
        var handler = new ControlRequestHandler(_target, NullLogger.Instance, new ControlActivity(), status: status);

        var reply = await handler.HandleAsync(InstanceIpcEnvelope.Request(ControlOperations.Frame), null, default, default);
        status.NoteClick(1, 1);

        Assert.True(reply.Envelope.Success);
        Assert.Equal(1, reported);
    }

    [Fact]
    public void Settings_ShouldDefaultToStatusOnly_AndSurviveRestart()
    {
        var settings = new AiStatusSettings(_path);
        Assert.True(settings.IsShown);
        Assert.False(settings.ShowsTargets);

        settings.IsShown = false;
        settings.ShowsTargets = true;
        settings = new AiStatusSettings(_path);
        Assert.False(settings.IsShown);
        Assert.True(settings.ShowsTargets);

        // 主桌面和分身是两个进程，共用一个文件，改一个开关不能把对方改过的另一个带回去
        var other = new AiStatusSettings(_path);
        settings.IsShown = true;
        other.ShowsTargets = false;
        settings = new AiStatusSettings(_path);
        Assert.True(settings.IsShown);
        Assert.False(settings.ShowsTargets);

        File.WriteAllText(_path, "{坏的");
        Assert.True(new AiStatusSettings(_path).IsShown);
    }
}
