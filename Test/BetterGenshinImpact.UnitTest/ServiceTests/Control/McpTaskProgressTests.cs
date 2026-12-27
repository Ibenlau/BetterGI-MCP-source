using BetterGenshinImpact.GameTask.TaskProgress;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Service.Control;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Control;

/// <summary>带命令的配置组，AI 启动的要拦，用户自己启动的不拦，所以不能认错是谁启动的</summary>
public class McpTaskProgressTests
{
    [Fact]
    public void Mark_ShouldOnlyCoverThatProgress()
    {
        var marked = McpTaskProgress.Mark(new TaskProgress());

        Assert.True(McpTaskProgress.IsStartedByMcp(marked));
        Assert.False(McpTaskProgress.IsStartedByMcp(new TaskProgress { Name = marked.Name }));
        Assert.False(McpTaskProgress.IsStartedByMcp(null));
        Assert.DoesNotContain("mcp", marked.ToJson(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>重启后接着跑的，进度是调度器自己读的：从头到尾都要认得出，包括换了线程以后；用户同时点的不受影响</summary>
    [Fact]
    public async Task StartMarked_ShouldCoverWholeRunAndNothingElse()
    {
        var progress = new TaskProgress();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var seen = new List<bool>();

        var work = McpTaskProgress.StartMarked(async () =>
        {
            seen.Add(McpTaskProgress.IsStartedByMcp(progress));
            await gate.Task;
            seen.Add(McpTaskProgress.IsStartedByMcp(progress));
            await Task.Run(() => seen.Add(McpTaskProgress.IsStartedByMcp(progress)));
        });

        Assert.False(McpTaskProgress.IsStartedByMcp(progress));
        gate.SetResult();
        await work;

        Assert.Equal([true, true, true], seen);
        Assert.False(McpTaskProgress.IsStartedByMcp(progress));
    }

    /// <summary>自动重启后要知道配置组是 AI 启动的，又不能把这个标记当成进度名称</summary>
    [Fact]
    public void CommandLineParser_ShouldKeepMcpMarkOutOfTaskArguments()
    {
        var options = CommandLineOptions.Parse(["BetterGI.exe", "--TaskProgress", "20261222120000", CommandLineOptions.StartedByMcpArgument]);

        Assert.True(options.IsStartedByMcp);
        Assert.Equal(CommandLineAction.TaskProgress, options.Action);
        Assert.Equal(["20261222120000"], options.GroupNames);
        Assert.False(CommandLineOptions.Parse(["BetterGI.exe", "--TaskProgress", "20261222120000"]).IsStartedByMcp);
    }
}
