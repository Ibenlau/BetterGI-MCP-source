using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Helpers;

namespace BetterGenshinImpact.Service;

/// <summary>
/// 增强版的反馈入口。窗口在自己的更新程序里，BetterGI 出问题时也能单独打开；这里只负责拉起它。
/// 只在发布包里显示，平时编译与上游一致
/// </summary>
internal static class ForkFeedback
{
    private const string IssuePage = "https://github.com/Ibenlau/BetterGI-MCP/issues";

    internal static void Open()
    {
        if (!UserProcess.TryStart(Global.Absolute(ForkUpdateSource.UpdaterName), "--feedback", "--from", "BetterGI"))
        {
            UserProcess.Open(IssuePage);
        }
    }
}
