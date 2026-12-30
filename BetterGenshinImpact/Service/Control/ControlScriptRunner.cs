using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Script.Group;
using BetterGenshinImpact.Core.Script.Project;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.AutoPathing;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.Common.BgiVision;
using BetterGenshinImpact.GameTask.Common.Job;
using BetterGenshinImpact.GameTask.LogParse;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Service.Interface;
using BetterGenshinImpact.ViewModel.Pages;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.Service.Control;

/// <summary>
/// AI 启动的运行：临时跑已安装的路线、脚本，数背包，或跑一个配置组。与用户在界面上点“运行”走同一套流程。
/// 启动后立即返回，结果留在 <see cref="Current"/>，到下一次运行为止。急停、状态、结果和自动重启都以这一份为准
/// </summary>
/// <param name="permission">用户是否允许操控</param>
/// <param name="logger">日志</param>
/// <param name="readRecords">读最近几天的执行记录</param>
/// <param name="history">哪个账号跑完过哪条路线</param>
/// <param name="giveUps">哪条路线在什么时候放弃过</param>
internal sealed class ControlScriptRunner(
    ActionPermission permission, ILogger logger, Func<int, List<DailyExecutionRecord>> readRecords, RouteHistory history, RouteGiveUps giveUps)
{
    /// <summary>运行结果里路线的类别</summary>
    internal const string RouteKind = "pathing";

    /// <summary>运行结果里配置组的类别</summary>
    internal const string GroupKind = "group";

    /// <summary>配置组的结果最多逐项列这么多，再多就只列没成功的。状态每次都带着它，不能太长</summary>
    internal const int MaxGroupResults = 100;

    private readonly ControlStopGuard _stopGuard = new(permission, CancelRunning, logger);

    private long _lastId;
    private volatile ControlRun? _current;

    /// <summary>最近一次 AI 脚本的进度，用来在运行中给出每一步的结果、取截图</summary>
    private volatile AiScriptProgress? _aiProgress;

    /// <summary>正在运行的，或最近一次运行的结果。AI 脚本运行中时带上已做完的步骤</summary>
    internal ControlRun? Current => _current is { Running: true, Kind: AiScriptKind } run && _aiProgress is { } progress
        ? WithProgress(run, progress)
        : _current;

    /// <summary>是否正在运行。等待游戏进入主界面时还没有占用任务锁，也算在内</summary>
    internal bool IsRunning => _current is { Running: true };

    /// <summary>正在跑 AI 自己挑的路线，或 AI 脚本。JS 脚本和配置组不算：它们是照官方的样子写的，AI 启动的和用户自己启动的要一样</summary>
    internal bool IsRunningOwnRoutes => _current is { Running: true, Kind: RouteKind or AiScriptKind };

    /// <summary>控制口和 BetterGI 重启后接着跑时共用</summary>
    internal static ControlScriptRunner Instance => Shared.Value;

    /// <summary>AI 启动的任务正在停下</summary>
    internal bool IsStopping => IsRunning && (!permission.IsAllowed || BgiHost.IsCancellationRequested);

    /// <summary>BetterGI 要自动重启接着跑时，多带的启动参数：是 AI 启动的，重启后也要能急停、给出结果</summary>
    internal string[] RestartArguments => _current is { Running: true, Kind: GroupKind } ? [CommandLineOptions.StartedByMcpArgument] : [];

    /// <summary>
    /// 依次运行几条路线。需要在 UI 线程调用
    /// </summary>
    /// <param name="service">脚本服务</param>
    /// <param name="routes">相对 User\AutoPathing 的路径</param>
    /// <param name="party">先切换到的队伍。不指定时按用户在“地图追踪”里的设置</param>
    /// <param name="skipHistory">不记成已采，在别人的世界里跑时用</param>
    internal ControlRun RunRoutes(IScriptService service, IReadOnlyList<string> routes, string? party, bool skipHistory = false)
    {
        var projects = routes.Select(route =>
        {
            var (folder, name) = ControlRunInput.ResolveRoute(MapPathingViewModel.PathJsonPath, route);
            return ScriptGroupProject.BuildPathingProject(name, folder);
        }).ToList();
        if (!string.IsNullOrWhiteSpace(party))
        {
            var group = new ScriptGroup { Name = "MCP" };
            group.Config.PathingConfig.PartyName = party;
            projects.ForEach(x => x.GroupInfo = group);
        }

        return RunProjects(service, RouteKind, projects, routes, skipHistory);
    }

    /// <summary>
    /// 运行一个 JS 脚本。需要在 UI 线程调用
    /// </summary>
    internal ControlRun RunScript(IScriptService service, string script, Newtonsoft.Json.Linq.JObject? settings)
    {
        ControlRunInput.EnsureScript(Global.ScriptPath(), script);
        ScriptGroupProject project;
        try
        {
            project = new ScriptGroupProject(new ScriptProject(script));
        }
        catch (Exception exception) when (exception is not ControlException)
        {
            throw new ControlException("script_invalid", $"脚本读取失败：{exception.Message}");
        }

        project.JsScriptSettingsObject = ControlRunInput.BuildSettings(project.Project!.Manifest.LoadSettingItems(project.Project.ProjectPath), settings);
        return RunProjects(service, "javascript", [project], [script]);
    }

    /// <summary>
    /// 打开背包数物品。需要在 UI 线程调用
    /// </summary>
    internal ControlRun CountItems(IReadOnlyList<string> names)
    {
        var task = new InventoryCountTask(names);
        return Start(new ControlRun { Kind = "inventory" }, new TaskRunner().RunSoloTaskAsync(task), run =>
        {
            if (task.Items is not null)
            {
                history.SetAccount(task.Account);
            }

            return run with
            {
                Items = task.Items,
                Account = task.Account,
                Problem = task.Items is null && !run.Cancelled ? task.Problem ?? "没有执行，原因见 BetterGI 日志" : null
            };
        });
    }

    /// <summary>
    /// 跑一个配置组。它由调度器运行，这里看着它：期间能急停，结束后留下每一项的结果
    /// </summary>
    /// <param name="name">配置组名称</param>
    /// <param name="projects">组里启用的项目</param>
    /// <param name="startedAt">从什么时候开始跑的，更早的执行记录不算</param>
    /// <param name="work">调度器正在运行的任务</param>
    internal ControlRun RunGroup(string name, IReadOnlyList<ScriptGroupProject> projects, DateTime startedAt, Task work)
    {
        var names = projects.Select(x => x.Type == "Pathing" ? Path.Combine(x.FolderName, x.Name) : x.Name).ToList();
        return Start(new ControlRun { Kind = GroupKind, Group = name }, work, run => WithGroupResults(run, ToResults(names, FindRecords(projects, startedAt))));
    }

    /// <summary>
    /// 自动重启之前由 AI 启动的配置组，重启后接着跑时调用。需要在 UI 线程上、调度器刚接着跑之后调用
    /// </summary>
    /// <param name="groups">所有配置组</param>
    /// <param name="work">调度器正在运行的任务</param>
    internal void ContinueGroup(IEnumerable<ScriptGroup> groups, Task work)
    {
        // 没找到能接着跑的项目时，调度器不会写进度
        if (RunnerContext.Instance.taskProgress is { CurrentScriptGroupName: { } name } progress && groups.FirstOrDefault(x => x.Name == name) is { } group)
        {
            RunGroup(name, group.Projects.Where(x => x.Status == "Enabled").ToList(), progress.StartTime, work);
        }
    }

    internal static ControlRun WithGroupResults(ControlRun run, IReadOnlyList<ControlRunResult> results)
    {
        var failed = results.Where(x => x.Status != "succeeded").ToList();
        return run with
        {
            Problem = run.Problem ?? (!run.Cancelled && failed.Count == results.Count && failed.All(x => x.Status == "not_run")
                ? "一项都没有跑，可能都按配置组的规则跳过了，原因见 BetterGI 日志"
                : null),
            Counts = new ControlRunCounts(results.Count, results.Count - failed.Count, failed.Count(x => x.Status == "failed"), failed.Count(x => x.Status == "not_run")),
            Results = results.Count <= MaxGroupResults ? results : failed.Take(MaxGroupResults).ToList()
        };
    }

    /// <summary>运行结果里 AI 脚本的类别</summary>
    internal const string AiScriptKind = "ai_script";

    /// <summary>
    /// 运行一个 AI 脚本。调用方已持有任务锁，<paramref name="work"/> 结束前要放开
    /// </summary>
    /// <param name="name">脚本名称</param>
    /// <param name="notes">读文件时检查出的调整</param>
    /// <param name="work">执行脚本，把结果写进给它的进度</param>
    internal ControlRun RunAiScript(string name, IReadOnlyList<string> notes, Func<AiScriptProgress, Task> work)
    {
        var progress = new AiScriptProgress();
        _aiProgress = progress;
        return Start(new ControlRun { Kind = AiScriptKind, Notes = notes.Count > 0 ? notes : null }, Task.Run(() => work(progress)), run => WithProgress(run, progress) with
        {
            Results = [new ControlRunResult(name, progress.Completed ? "succeeded" : progress.StopReason == ActionStopReasons.Handoff ? "handoff" : "failed")],
            // 任务的手动取消标记可能是以前留下的，以脚本自己的停止原因为准
            Cancelled = progress.StopReason is ActionStopReasons.Released or ActionStopReasons.UserStop
        });
    }

    /// <summary>最近一次 AI 脚本运行时截下的图，没有时为 null</summary>
    internal GameActionImage? GetAiScriptSnap(int index) => _aiProgress?.GetSnap(index);

    private static ControlRun WithProgress(ControlRun run, AiScriptProgress progress)
    {
        var (steps, unrecorded) = progress.GetSteps();
        return run with
        {
            StopReason = progress.StopReason,
            ResumeFrom = run.Running ? null : progress.ResumeFrom,
            CurrentStep = progress.Current,
            Steps = steps,
            UnrecordedSteps = unrecorded > 0 ? unrecorded : null,
            Snaps = progress.GetSnapLabels(),
            Notes = progress.Warning is { } warning ? [.. run.Notes ?? [], warning] : run.Notes,
            Seconds = run.Running ? null : progress.Seconds
        };
    }

    /// <summary>由调度器依次运行几个项目，结束后留下每一项的结果</summary>
    /// <param name="names">每一项在请求里的写法</param>
    /// <param name="skipHistory">跑完的路线不记成已采</param>
    internal ControlRun RunProjects(IScriptService service, string kind, IReadOnlyList<ScriptGroupProject> projects, IReadOnlyList<string> names, bool skipHistory = false)
    {
        var startedAt = DateTime.Now;
        return Start(new ControlRun { Kind = kind }, service.RunMulti(projects, "MCP"), run =>
        {
            var records = FindRecords(projects, startedAt);
            var results = ToResults(names, records);
            var note = kind == RouteKind && !skipHistory
                ? history.Add(records.Zip(names).Where(x => IsDone(x.First)).Select(x => (x.Second, x.First!.EndTime)).ToList())
                : null;
            return run with
            {
                Results = results,
                Notes = note is null ? run.Notes : [note],
                Problem = run.Problem ?? (run.Cancelled ? null
                    : results.All(x => x.Status == "not_run") ? "没有执行，原因见 BetterGI 日志"
                    : records.LastOrDefault(x => x is not null) is { } last && giveUps.IsMapClosed(last) ? MapGate.Advice
                    : null)
            };
        });
    }

    /// <summary>每一项最近一次的执行记录。没有记录表示没有轮到它</summary>
    private List<ExecutionRecord?> FindRecords(IReadOnlyList<ScriptGroupProject> projects, DateTime startedAt)
    {
        // 新的在前
        var records = readRecords(Math.Max(1, (DateTime.Today - startedAt.Date).Days + 1))
            .SelectMany(x => x.ExecutionRecords).Where(x => x.StartTime >= startedAt).ToList();
        return projects.Select(project =>
            records.Find(x => x.Type == project.Type && x.FolderName == project.FolderName && x.ProjectName == project.Name)).ToList();
    }

    private List<ControlRunResult> ToResults(IReadOnlyList<string> names, IReadOnlyList<ExecutionRecord?> records) =>
        names.Zip(records, (name, record) => new ControlRunResult(name, record is null ? "not_run" : IsDone(record) ? "succeeded" : "failed")).ToList();

    /// <summary>真的做完了。官方把放弃了的路线也算成功，那样的不算</summary>
    private bool IsDone(ExecutionRecord? record) =>
        record is { IsSuccessful: true } && !(record.Type == "Pathing" && giveUps.Contains(record));

    /// <summary>登记一次运行并看着它，直到结束</summary>
    /// <param name="template">类别等启动时就知道的内容</param>
    /// <param name="work">已经启动的任务</param>
    /// <param name="complete">结束后补上结果</param>
    private ControlRun Start(ControlRun template, Task work, Func<ControlRun, ControlRun> complete)
    {
        permission.MarkUsed();
        var run = template with { Id = ++_lastId, Running = true };
        _current = run;
        _ = Task.Run(() => FinishAsync(run, work, complete));
        return run;
    }

    /// <summary>等任务结束，补上结果。不管出什么错，最后都要变成已结束，否则之后什么都启动不了</summary>
    private async Task FinishAsync(ControlRun run, Task work, Func<ControlRun, ControlRun> complete)
    {
        var finished = run with { Running = false };
        try
        {
            await _stopGuard.WatchAsync(GetDisplayName(run), work).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "控制口：运行失败");
            finished = finished with { Problem = exception.Message };
        }

        finished = finished with { Cancelled = BgiHost.IsManualStop };
        try
        {
            finished = complete(finished);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "控制口：读取运行结果失败");
            finished = finished with { Problem = finished.Problem ?? $"已经运行完，但读不到结果，不知道是否成功：{exception.Message}" };
        }

        _current = finished;
    }

    private static string GetDisplayName(ControlRun run) => run.Kind switch
    {
        GroupKind => $"配置组“{run.Group}”",
        RouteKind => "路线",
        "inventory" => "背包数物品",
        AiScriptKind => " AI 脚本",
        _ => "脚本"
    };

    /// <summary>取消正在运行的任务</summary>
    internal static void CancelRunning()
    {
        try
        {
            BgiHost.CancelTask();
        }
        catch (AggregateException exception)
        {
            // 取消时会顺便抬键，锁屏等情况下抬不起来。令牌已经取消了，任务照样会停
            TaskControl.Logger.LogWarning(exception, "取消任务时没能抬起按键");
        }

        // 暂停中的任务不检查取消，放开后它才会结束
        RunnerContext.Instance.IsSuspend = false;
    }

    /// <summary>单独放一层：用到时才创建，单测里不会碰到 App</summary>
    private static class Shared
    {
        internal static readonly ControlScriptRunner Value = new(
            ActionPermission.Instance,
            App.GetLogger<ControlScriptRunner>(),
            ExecutionRecordStorage.GetRecentExecutionRecords,
            new RouteHistory(Global.Absolute(@"User\McpRoutes.json")),
            RouteGiveUps.Instance);
    }

    /// <summary>
    /// 数背包，并留下结果和失败原因：任务框架会吞掉异常，返回值也取不到
    /// </summary>
    private sealed class InventoryCountTask(IReadOnlyList<string> names) : ISoloTask
    {
        public string Name => "背包数物品";

        internal IReadOnlyList<ControlItemCount>? Items { get; private set; }

        internal string? Account { get; private set; }

        internal string? Problem { get; private set; }

        public async Task Start(CancellationToken ct)
        {
            try
            {
                if (await MapGate.IsInDomainAsync(ct))
                {
                    throw new InvalidOperationException("现在在秘境里，没有数：BetterGI 数背包前后都要回大世界，会退出秘境，这次的进度会作废。出了秘境再数。");
                }

                var known = names.Where(x => ItemMetadataCache.TryGetPage(x, out _)).ToList();
                var counts = known.Count == 0
                    ? []
                    : (Dictionary<string, int>)await new CountInventoryItem(new CountInventoryItemParam { ItemNames = known }).Start(ct);
                Items = names.Select(x => ControlItemCount.From(x, known.Contains(x), counts)).ToList();
                // 数完会回到主界面，这时右下角有 UID
                Account = ControlRunInput.ToAccount(Bv.Uid());
            }
            catch (Exception exception)
            {
                Problem = exception.Message;
                throw;
            }
        }
    }
}
