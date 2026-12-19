using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Script;
using BetterGenshinImpact.Core.Script.Group;
using BetterGenshinImpact.Core.Script.Project;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Common.BgiVision;
using BetterGenshinImpact.GameTask.Common.Job;
using BetterGenshinImpact.GameTask.LogParse;
using BetterGenshinImpact.Service.Interface;
using BetterGenshinImpact.ViewModel.Pages;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.Service.Control;

/// <summary>
/// 临时运行已安装的路线、脚本，或数背包。与用户在界面上点“运行”走同一套流程，不创建配置组。
/// 启动后立即返回，结果留在 <see cref="Current"/>，到下一次运行为止
/// </summary>
internal sealed class ControlScriptRunner(ActionPermission permission, ILogger logger)
{
    private static readonly TimeSpan WatchInterval = TimeSpan.FromMilliseconds(200);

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

    /// <summary>
    /// 依次运行几条路线。需要在 UI 线程调用
    /// </summary>
    /// <param name="service">脚本服务</param>
    /// <param name="routes">相对 User\AutoPathing 的路径</param>
    /// <param name="party">先切换到的队伍。不指定时按用户在“地图追踪”里的设置</param>
    internal ControlRun RunRoutes(IScriptService service, IReadOnlyList<string> routes, string? party)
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

        return RunProjects(service, "pathing", projects, routes);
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
        return Start("inventory", new TaskRunner().RunSoloTaskAsync(task), run => run with
        {
            Items = task.Items,
            Account = task.Account,
            Problem = task.Items is null && !run.Cancelled ? task.Problem ?? "没有执行，原因见 BetterGI 日志" : null
        });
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
        return Start(AiScriptKind, Task.Run(() => work(progress)), run => WithProgress(run, progress) with
        {
            Results = [new ControlRunResult(name, progress.Completed ? "succeeded" : progress.StopReason == ActionStopReasons.Handoff ? "handoff" : "failed")],
            // 任务的手动取消标记可能是以前留下的，以脚本自己的停止原因为准
            Cancelled = progress.StopReason is ActionStopReasons.Released or ActionStopReasons.UserStop,
            Notes = notes.Count > 0 ? notes : null
        }) with { Notes = notes.Count > 0 ? notes : null };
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
            Seconds = run.Running ? null : progress.Seconds
        };
    }

    private ControlRun RunProjects(IScriptService service, string kind, IReadOnlyList<ScriptGroupProject> projects, IReadOnlyList<string> names)
    {
        var startedAt = DateTime.Now;
        return Start(kind, service.RunMulti(projects, "MCP"), run =>
        {
            var results = GetResults(projects, names, startedAt);
            return run with
            {
                Results = results,
                Problem = run.Problem ?? (!run.Cancelled && results.All(x => x.Status == "not_run") ? "没有执行，原因见 BetterGI 日志" : null)
            };
        });
    }

    /// <summary>从执行记录读取每一项的结果。没有记录表示没有轮到它</summary>
    private static List<ControlRunResult> GetResults(IReadOnlyList<ScriptGroupProject> projects, IReadOnlyList<string> names, DateTime startedAt)
    {
        var records = ExecutionRecordStorage.GetRecentExecutionRecords(2)
            .SelectMany(x => x.ExecutionRecords).Where(x => x.StartTime >= startedAt).ToList();
        return projects.Select((project, i) =>
        {
            var record = records.FindLast(x => x.Type == project.Type && x.FolderName == project.FolderName && x.ProjectName == project.Name);
            return new ControlRunResult(names[i], record is null ? "not_run" : record.IsSuccessful ? "succeeded" : "failed");
        }).ToList();
    }

    private ControlRun Start(string kind, Task work, Func<ControlRun, ControlRun> complete)
    {
        var run = new ControlRun { Id = ++_lastId, Kind = kind, Running = true };
        _current = run;
        _ = Task.Run(async () =>
        {
            string? problem = null;
            try
            {
                await WatchAsync(work).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "控制口：运行脚本失败");
                problem = exception.Message;
            }

            var finished = run with { Running = false, Cancelled = CancellationContext.Instance.IsManualStop, Problem = problem };
            try
            {
                finished = complete(finished);
            }
            catch (Exception exception) when (exception is IOException or Newtonsoft.Json.JsonException or UnauthorizedAccessException)
            {
                logger.LogWarning(exception, "控制口：读取执行记录失败");
                finished = finished with { Problem = "已经运行完，但读不到执行记录，不知道是否成功" };
            }

            _current = finished;
        });
        return run;
    }

    /// <summary>等待运行结束。期间急停键一直有效，用户急停就取消</summary>
    private async Task WatchAsync(Task work)
    {
        while (!work.IsCompleted)
        {
            permission.MarkUsed();
            if (!permission.IsAllowed)
            {
                CancellationContext.Instance.ManualCancel();
            }

            await Task.WhenAny(work, Task.Delay(WatchInterval)).ConfigureAwait(false);
        }

        await work.ConfigureAwait(false);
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
