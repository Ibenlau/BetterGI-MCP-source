using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.View.Controls.ChildSession;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.Service.ChildSession;

/// <summary>
/// 官方只在新建分身时自动启动里面的 BetterGI；接上以前留下的分身时，要用户自己点“控制中心 → 运行 BetterGI”。
/// 用户让 AI 在分身里操作时补上这一步，没选时和官方一样
/// </summary>
internal static class ChildSessionAutoLaunch
{
    /// <summary>登录完成后桌面还要一会儿才就绪；里面的 BetterGI 正在重启时也等它一下</summary>
    private static readonly TimeSpan Delay = TimeSpan.FromSeconds(3);

    internal static void Attach(RdpActiveXHost host, Func<ChildSessionService> getService, ILogger logger)
    {
        host.LoginCompleted += async (_, _) =>
        {
            try
            {
                await Task.Delay(Delay);
                var service = getService();
                if (!ShouldLaunch(AiDesktop.Instance.IsChild, service.HasActiveOwnedChildSession(), service.ChildSessionId, FindBetterGiSessions()))
                {
                    return;
                }

                logger.LogInformation("桌面分身是以前留下的，里面没有 BetterGI，自动启动它");
                await service.LaunchBetterGiAsync();
            }
            catch (Exception exception)
            {
                // 从事件里抛出去会让整个 BetterGI 退出
                logger.LogWarning(exception, "没能在桌面分身里自动启动 BetterGI，请点分身窗口上的“控制中心”，再点“运行 BetterGI”");
            }
        };
    }

    /// <param name="isChosen">用户让 AI 在分身里操作</param>
    /// <param name="isOwned">分身是这次新建的，官方自己会启动</param>
    /// <param name="childSessionId">分身的会话</param>
    /// <param name="betterGiSessions">正在运行的 BetterGI 各在哪个会话</param>
    internal static bool ShouldLaunch(bool isChosen, bool isOwned, uint? childSessionId, IEnumerable<int> betterGiSessions) =>
        isChosen && !isOwned && childSessionId is { } id && !betterGiSessions.Contains((int)id);

    private static List<int> FindBetterGiSessions()
    {
        var sessions = new List<int>();
        foreach (var process in Process.GetProcessesByName("BetterGI"))
        {
            using (process)
            {
                sessions.Add(process.SessionId);
            }
        }

        return sessions;
    }
}
