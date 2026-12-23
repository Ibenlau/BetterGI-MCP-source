using System;
using System.Threading.Tasks;

namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>
/// BetterGI 会记住认出的队伍，普通任务由 TaskRunner 在开始和结束时清掉。
/// MCP 的动作和 AI 脚本不经过 TaskRunner，在这里清，否则用户换了队伍或账号后还按旧的切人
/// </summary>
internal static class PartyRecord
{
    /// <summary>
    /// 忘掉队伍名和队里的角色。一个动作或一整个 AI 脚本开始、结束时调用，脚本中间不调用：
    /// 忘掉队伍名后，下一条要指定队伍的路线会重新打开队伍界面核对，打不开时还会传送去七天神像
    /// </summary>
    internal static void Forget(RunnerContext context)
    {
        context.PartyName = null;
        context.ClearCombatScenes();
    }

    /// <summary>
    /// 运行一次战斗、传送或路线，前后都忘掉队里的角色，用到时重新认。
    /// 记录里还存着上一次的取消令牌，留着的话，上一次被提前停下后，下一次切人会直接失败。
    /// 有脚本停着等交接时也这样做：不动它的队伍名和暂停状态，它用到时会自己重新认
    /// </summary>
    internal static async Task RunAsync(RunnerContext context, Func<Task> run)
    {
        context.ClearCombatScenes();
        try
        {
            await run().ConfigureAwait(false);
        }
        finally
        {
            context.ClearCombatScenes();
        }
    }
}
