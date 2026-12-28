using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.Helpers;
using Microsoft.Extensions.Logging;
using Vanara.PInvoke;

namespace BetterGenshinImpact.Service.Control;

internal sealed partial class BetterGiControlTarget
{
    private const int FocusAttempts = 3;
    private const int FocusWaitMs = 400;

    /// <summary>
    /// 用户在设置里开了“游戏失去焦点时候，强制恢复激活游戏窗口”时，AI 看画面、动作、跑脚本前先把游戏切回最前面。
    /// 没开就照旧，由前台检查拒绝。切不回来也照旧拒绝，不在这里报错。
    /// 用户急停后不再切：这时用户多半在用别的窗口
    /// </summary>
    private async Task BringGameToFrontAsync(GameRuntime runtime, CancellationToken cancellationToken)
    {
        if (!_permission.IsAllowed)
        {
            return;
        }

        var window = runtime.Window;
        if (!window.RequiresForeground || window.IsForeground || !window.IsAlive
            || !BgiHost.Config.OtherConfig.RestoreFocusOnLostEnabled
            // 正在弹窗确认权限，不去挡住它
            || UserConfirm.Instance.IsAsking)
        {
            return;
        }

        logger.LogInformation("游戏窗口不在最前面（当前是 {Name}），按设置切回游戏", SystemControl.GetActiveByProcess());
        for (var i = 0; i < FocusAttempts && !window.IsForeground && _permission.IsAllowed; i++)
        {
            AllowActivation();
            window.Activate();
            User32.BringWindowToTop(window.Handle);
            await Task.Delay(FocusWaitMs, cancellationToken).ConfigureAwait(false);
        }

        if (!window.IsForeground && _permission.IsAllowed)
        {
            logger.LogWarning("没能把游戏切回最前面，当前是 {Name}", SystemControl.GetActiveByProcess());
        }
    }

    /// <summary>
    /// 用户刚在别的窗口打过字、点过鼠标时，系统不让后台程序换前台窗口，而给 AI 发完消息正是这种时候。
    /// 最后一次输入来自本进程就允许换，所以先发一个什么都不做的鼠标事件。PowerToys Run 也是这样做的
    /// </summary>
    private static void AllowActivation()
    {
        User32.SendInput(1, [new User32.INPUT { type = User32.INPUTTYPE.INPUT_MOUSE }], Marshal.SizeOf<User32.INPUT>());
    }

    /// <summary>
    /// BetterGI 是普通权限而游戏权限更高时，按键、鼠标都送不进去，而且系统不报错。
    /// 还没连上游戏时看已经打开的游戏窗口；游戏没开时看不出来，为 false
    /// </summary>
    private static bool IsInputBlocked()
    {
        if (RuntimeHelper.IsElevated)
        {
            return false;
        }

        if (BgiHost.Runtime is { } runtime)
        {
            return runtime.Kind == GameRuntimeKind.Win32Window && InputPrivilege.IsBlocked(runtime.Window.ProcessId);
        }

        var window = SystemControl.FindGenshinImpactHandle();
        return window != 0 && User32.GetWindowThreadProcessId(window, out var processId) != 0 && InputPrivilege.IsBlocked((int)processId);
    }

    private static void EnsureInputReachesGame(string what)
    {
        if (IsInputBlocked())
        {
            throw new ControlException("input_blocked",
                $"BetterGI 没有管理员权限，而游戏有，按键和鼠标都送不进游戏，{what}。请让用户退出 BetterGI，重新打开，弹出权限框时点“是”。");
        }
    }

    /// <summary>拒绝时说清是哪个窗口挡在前面，并提示可以打开自动切回</summary>
    private static ControlException NotForeground(string what)
    {
        if (User32.GetForegroundWindow().IsNull)
        {
            return new ControlException("no_foreground",
                $"{(IsChildSession ? "桌面分身里" : "桌面上")}没有任何窗口在最前面，{what}。多半是电脑锁屏了{(IsChildSession ? "，或分身断开了" : string.Empty)}，这时按键和鼠标送不进游戏。请让用户解锁{(IsChildSession ? "，看看分身的画面还在不在" : string.Empty)}。");
        }

        var restores = BgiHost.Config.OtherConfig.RestoreFocusOnLostEnabled;
        return new ControlException("game_not_foreground", $"游戏窗口不在最前面（当前是 {SystemControl.GetActiveByProcess()}），{what}。"
               + (restores
                   ? "已试过自动切回但没成功，请让用户点一下游戏窗口。"
                   : "请让用户点一下游戏窗口；想让 BetterGI 自动切回，请用户在 BetterGI 设置里打开“游戏失去焦点时候，强制恢复激活游戏窗口”。"));
    }
}
