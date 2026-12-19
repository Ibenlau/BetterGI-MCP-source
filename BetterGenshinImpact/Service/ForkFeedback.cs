using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using BetterGenshinImpact.Core.Config;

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
        var program = Global.Absolute(ForkUpdateSource.UpdaterName);
        if (File.Exists(program))
        {
            try
            {
                using var process = Process.Start(program, ["--feedback", "--from", "BetterGI"]);
                return;
            }
            catch (Win32Exception)
            {
                // 被系统或安全软件拦下了，改用网页
            }
        }

        Process.Start(new ProcessStartInfo(IssuePage) { UseShellExecute = true });
    }
}
