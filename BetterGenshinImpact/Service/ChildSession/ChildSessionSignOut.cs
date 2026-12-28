using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ChildSession;

/// <summary>
/// 从主桌面注销分身，里面的程序全部关闭，内存和文件都放开。
/// 官方点分身窗口的 × 只注销这次新建的；以前留下的（比如主程序崩溃过）只隐藏，退出 BetterGI 也不清，会一直在后台占着
/// </summary>
internal static class ChildSessionSignOut
{
    /// <summary>有没有分身。断开、隐藏着的也算。查不出来当作没有</summary>
    internal static bool IsNeeded() => ChildSessionNativeMethods.TryGetChildSessionId() is not null;

    /// <summary>在界面线程上调用。没注销成会抛异常</summary>
    internal static async Task RunAsync(ChildSessionService service)
    {
        // 先走官方的：断开画面、隐藏窗口，是这次新建的就一起注销
        await service.LogoffAndHideAsync();
        if (ChildSessionNativeMethods.TryGetChildSessionId() is { } left)
        {
            await Task.Run(() => ChildSessionNativeMethods.TerminateChildSession(left, wait: true));
        }
    }
}
