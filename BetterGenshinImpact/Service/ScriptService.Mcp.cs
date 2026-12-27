using System.Collections.Generic;
using BetterGenshinImpact.Core.Script.Group;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.TaskProgress;
using BetterGenshinImpact.Service.Control;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.Service;

public partial class ScriptService
{
    /// <summary>AI 启动的配置组里有命令项，而用户没有允许时为 true。用户自己启动的不查</summary>
    private bool IsCommandBlocked(IEnumerable<ScriptGroupProject> projects, string groupName, TaskProgress? taskProgress)
    {
        if (!McpTaskProgress.IsStartedByMcp(taskProgress) || AiAccess.Instance.FindBlockedCommand(projects) is not { } command)
        {
            return false;
        }

        _logger.LogError("配置组 {Name} 没有运行：里面有命令项 {Command}，用户没有允许 AI 启动带命令的配置组。可以在“MCP”页打开，或由用户自己启动", groupName, command.Name);
        return true;
    }
}
