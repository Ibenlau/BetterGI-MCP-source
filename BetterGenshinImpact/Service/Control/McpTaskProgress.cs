using System;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.GameTask.TaskProgress;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.ViewModel.Pages;

namespace BetterGenshinImpact.Service.Control;

/// <summary>
/// 哪些配置组进度是 AI 启动的。不写进进度文件：那个文件谁都能改。自动重启时由启动参数带过去
/// </summary>
internal static class McpTaskProgress
{
    private static readonly ConditionalWeakTable<TaskProgress, object> Marked = [];

    /// <summary>正在接着跑自动重启之前由 AI 启动的。进度由调度器从文件里读，这里拿不到，所以跟着这条调用链走</summary>
    private static readonly AsyncLocal<bool> IsContinuing = new();

    /// <summary>记为 AI 启动的</summary>
    internal static TaskProgress Mark(TaskProgress progress)
    {
        Marked.AddOrUpdate(progress, progress.Name);
        return progress;
    }

    internal static bool IsStartedByMcp(TaskProgress? progress) =>
        progress is not null && (IsContinuing.Value || Marked.TryGetValue(progress, out _));

    /// <summary>自动重启后接着跑。原来是 AI 启动的，重启后也算，并且继续看着它</summary>
    internal static void Continue(ScriptControlViewModel? scheduler, CommandLineOptions options)
    {
        if (scheduler is null)
        {
            return;
        }

        if (!options.IsStartedByMcp)
        {
            _ = scheduler.OnStartMultiScriptTaskProgressAsync(options.GroupNames);
            return;
        }

        ControlScriptRunner.Instance.ContinueGroup(scheduler.ScriptGroups, StartMarked(() => scheduler.OnStartMultiScriptTaskProgressAsync(options.GroupNames)));
    }

    /// <summary>启动一个任务，它里面用到的进度都算 AI 启动的，外面的不受影响</summary>
    internal static Task StartMarked(Func<Task> start)
    {
        IsContinuing.Value = true;
        try
        {
            return start();
        }
        finally
        {
            IsContinuing.Value = false;
        }
    }
}
