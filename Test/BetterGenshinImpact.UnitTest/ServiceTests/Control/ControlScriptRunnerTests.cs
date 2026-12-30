using System.Diagnostics;
using BetterGenshinImpact.Core.Script.Group;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.AutoPathing;
using BetterGenshinImpact.GameTask.LogParse;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Service.Control;
using BetterGenshinImpact.Service.Interface;
using BetterGenshinImpact.GameTask.TaskProgress;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Control;

/// <summary>AI 启动的运行不管怎么结束，都要给出结果，不能一直停在“正在运行”</summary>
public sealed class ControlScriptRunnerTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("mcp-runner").FullName;
    private readonly DateTime _startedAt = DateTime.Now;
    private readonly List<ExecutionRecord> _records = [];
    private readonly TaskCompletionSource _work = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Func<int, List<DailyExecutionRecord>> _read;

    public ControlScriptRunnerTests()
    {
        // 和真的一样，新的在前
        _read = _ => [new DailyExecutionRecord { ExecutionRecords = Enumerable.Reverse(_records).ToList() }];
    }

    public void Dispose() => Directory.Delete(_folder, true);

    private string HistoryPath => Path.Combine(_folder, "McpRoutes.json");

    private RouteGiveUps GiveUps => new(Path.Combine(_folder, "McpRouteGiveUps.json"));

    private ControlScriptRunner CreateRunner() =>
        new(new ActionPermission(() => false), new FakeLogger(), days => _read(days), new RouteHistory(HistoryPath), GiveUps);

    private static ScriptGroupProject Route(string name) => new(name, "采集", "Pathing");

    private void Record(string name, bool isSuccessful, int seconds = 1) => _records.Add(new ExecutionRecord
    {
        Type = "Pathing", FolderName = "采集", ProjectName = name, IsSuccessful = isSuccessful, StartTime = _startedAt.AddSeconds(seconds)
    });

    private static async Task<ControlRun> Finish(ControlScriptRunner runner)
    {
        var stopwatch = Stopwatch.StartNew();
        while (runner.IsRunning)
        {
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), "一直停在正在运行");
            await Task.Delay(5);
        }

        return runner.Current!;
    }

    [Fact]
    public async Task Group_ShouldReportEachProject()
    {
        Record("a", true, -60); // 以前跑的不算
        Record("b", false);
        Record("b", true, 2); // 重试成功的以最后一次为准
        Record("c", false);
        var runner = CreateRunner();
        var started = runner.RunGroup("每日", [Route("a"), Route("b"), Route("c")], _startedAt, _work.Task);
        Assert.True(started is { Running: true, Kind: "group", Group: "每日" });
        Assert.Equal([CommandLineOptions.StartedByMcpArgument], runner.RestartArguments);

        _work.SetResult();
        var run = await Finish(runner);

        Assert.Equal(["not_run", "succeeded", "failed"], run.Results!.Select(x => x.Status));
        Assert.Equal(new ControlRunCounts(3, 1, 1, 1), run.Counts);
        Assert.Null(run.Problem);
        Assert.Empty(runner.RestartArguments);
    }

    /// <summary>大的配置组只列没成功的，状态不能太长</summary>
    [Fact]
    public void Group_ShouldOnlyListUnsuccessfulWhenTooMany()
    {
        var results = Enumerable.Range(0, 500).Select(i => new ControlRunResult($"{i}", i % 250 == 0 ? "failed" : "succeeded")).ToList();

        var run = ControlScriptRunner.WithGroupResults(new ControlRun(), results);

        Assert.Equal(["0", "250"], run.Results!.Select(x => x.Name));
        Assert.Equal(new ControlRunCounts(500, 498, 2, 0), run.Counts);
    }

    [Fact]
    public async Task Group_ShouldSayWhenNothingRan()
    {
        var runner = CreateRunner();
        runner.RunGroup("每日", [Route("a")], _startedAt, Task.CompletedTask);

        Assert.Contains("一项都没有跑", (await Finish(runner)).Problem);
    }

    /// <summary>当天的执行记录坏了时，读取会抛出各种异常，不能让 AI 一直以为还在跑</summary>
    [Fact]
    public async Task Run_ShouldEndWhenRecordsAreBroken()
    {
        _read = _ => throw new NullReferenceException("坏了");
        var runner = CreateRunner();
        runner.RunGroup("每日", [Route("a")], _startedAt, Task.CompletedTask);

        Assert.Contains("读不到结果", (await Finish(runner)).Problem);
    }

    /// <summary>看到“已结束”时，跑完的路线必须已经记下来了；写法和请求里的一样，失败的和没跑的不记</summary>
    [Fact]
    public async Task Routes_ShouldBeRememberedBeforeRunEnds()
    {
        var runner = CreateRunner();
        runner.RunProjects(new FakeScriptService(() =>
        {
            Record("a.json", true);
            Record("b.json", false);
            // 官方算成功，其实放弃了
            Record("d.json", true);
            _records[^1].StartTime = DateTime.Now;
            GiveUps.Add("d.json");
            _records[^1].EndTime = DateTime.Now;
        }), ControlScriptRunner.RouteKind, [Route("a.json"), Route("b.json"), Route("c.json"), Route("d.json")],
            ["采集/a.json", "采集/b.json", "采集/c.json", "采集/d.json"]);

        var run = await Finish(runner);

        Assert.Null(run.Notes);
        Assert.Equal(["succeeded", "failed", "not_run", "failed"], run.Results!.Select(x => x.Status));
        var saved = JObject.Parse(File.ReadAllText(HistoryPath));
        Assert.Equal("unknown", (string?)saved["last"]);
        Assert.Equal(["采集/a.json"], ((JObject)saved["accounts"]!["unknown"]!).Properties().Select(x => x.Name));
    }

    /// <summary>停在秘境里开不了大地图，后面的路线也都一样：直接说清原因，不用 AI 去翻日志。别的原因没走完的照旧</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Routes_ShouldTellWhenMapIsClosed(bool isMapClosed)
    {
        var runner = CreateRunner();
        runner.RunProjects(new FakeScriptService(() =>
        {
            Record("a.json", false);
            _records[^1].StartTime = DateTime.Now;
            GiveUps.Add("a.json", isMapClosed);
            _records[^1].EndTime = DateTime.Now;
        }), ControlScriptRunner.RouteKind, [Route("a.json"), Route("b.json")], ["采集/a.json", "采集/b.json"]);

        var run = await Finish(runner);

        Assert.Equal(isMapClosed ? MapGate.Advice : null, run.Problem);
        Assert.Equal(["failed", "not_run"], run.Results!.Select(x => x.Status));
    }

    /// <summary>JS 脚本和配置组照官方的样子跑：前一步停在秘境里时，后面的要靠官方退出去，不归 <see cref="MapGate"/> 管</summary>
    [Theory]
    [InlineData(ControlScriptRunner.GroupKind, false)]
    [InlineData("javascript", false)]
    [InlineData(ControlScriptRunner.RouteKind, true)]
    [InlineData(ControlScriptRunner.AiScriptKind, true)]
    public async Task IsRunningOwnRoutes_ShouldLeaveScriptsToOfficial(string kind, bool isOwn)
    {
        var runner = CreateRunner();
        Assert.False(runner.IsRunningOwnRoutes);
        _ = kind switch
        {
            ControlScriptRunner.GroupKind => runner.RunGroup("每日", [Route("a")], _startedAt, _work.Task),
            ControlScriptRunner.AiScriptKind => runner.RunAiScript("a", [], _ => _work.Task),
            _ => runner.RunProjects(new FakeScriptService(() => { }, _work.Task), kind, [Route("a")], ["采集/a"])
        };

        Assert.Equal(isOwn, runner.IsRunningOwnRoutes);

        _work.SetResult();
        await Finish(runner);
        Assert.False(runner.IsRunningOwnRoutes);
    }

    /// <summary>在别人的世界里跑的，不能算成自己的世界也采过了</summary>
    [Fact]
    public async Task Routes_ShouldNotBeRememberedWhenSkippingHistory()
    {
        var runner = CreateRunner();
        runner.RunProjects(new FakeScriptService(() => Record("a.json", true)), ControlScriptRunner.RouteKind, [Route("a.json")], ["采集/a.json"], true);

        var run = await Finish(runner);

        Assert.Equal("succeeded", Assert.Single(run.Results!).Status);
        Assert.False(File.Exists(HistoryPath));
    }

    [Fact]
    public async Task Routes_ShouldSayWhenHistoryWasDamaged()
    {
        File.WriteAllText(HistoryPath, "{ 坏了");
        var runner = CreateRunner();
        runner.RunProjects(new FakeScriptService(() => Record("a.json", true)), ControlScriptRunner.RouteKind, [Route("a.json")], ["采集/a.json"]);

        Assert.Contains("记录文件坏了", Assert.Single((await Finish(runner)).Notes!));
    }

    private sealed class FakeScriptService(Action run, Task? work = null) : IScriptService
    {
        public Task RunMulti(IEnumerable<ScriptGroupProject> projectList, string? groupName = null, TaskProgress? taskProgress = null)
        {
            run();
            return work ?? Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Run_ShouldKeepReasonWhenWorkFails()
    {
        var runner = CreateRunner();
        runner.RunGroup("每日", [Route("a")], _startedAt, Task.FromException(new InvalidOperationException("没连上游戏")));

        Assert.Equal("没连上游戏", (await Finish(runner)).Problem);
    }
}
