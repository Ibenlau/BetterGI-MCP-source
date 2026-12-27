using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.GameTask.Runtime.Win32;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Vanara.PInvoke;

namespace BetterGenshinImpact.Service.Control;

/// <summary>
/// 连上已经打开的游戏。游戏关掉再打开（例如切换账号）后，不用用户再点一次“启动”
/// </summary>
internal sealed partial class BetterGiControlTarget
{
    /// <summary>游戏启动后这段时间内，窗口大小可能还在变</summary>
    private static readonly TimeSpan GameStartingTime = TimeSpan.FromSeconds(30);

    /// <summary>看到刚启动的游戏窗口后再等一会儿，与上游“同时启动原神”的等待时间相当</summary>
    private static readonly TimeSpan GameWindowDelay = TimeSpan.FromSeconds(5);

    /// <summary>游戏退出后，截图器最迟多久会自动停止</summary>
    private static readonly TimeSpan DetachTimeout = TimeSpan.FromSeconds(3);

    /// <summary>取得当前的运行环境。还没连上、但游戏开着时，先自动连上</summary>
    private async Task<GameRuntime> GetRuntimeAsync(CancellationToken cancellationToken)
    {
        if (BgiHost.Runtime is { } current && IsUsable(current))
        {
            return current;
        }

        await AttachGameAsync(cancellationToken).ConfigureAwait(false);
        return BgiHost.Runtime
               ?? throw new ControlException("game_not_attached", "与游戏的连接刚刚断开了。");
    }

    /// <summary>网页版未就绪时也沿用原来的连接，由后面的检查报错</summary>
    private static bool IsUsable(GameRuntime runtime) => runtime.Kind != GameRuntimeKind.Win32Window || runtime.Window.IsAlive;

    public async Task<ControlAttachResult> AttachGameAsync(CancellationToken cancellationToken)
    {
        var runtimeService = serviceProvider.GetRequiredService<GameRuntimeService>();
        // 游戏刚退出时，旧连接要等下一轮调度才会解绑
        var since = Stopwatch.GetTimestamp();
        while (runtimeService.Current is { } current)
        {
            if (IsUsable(current))
            {
                return new ControlAttachResult(AlreadyAttached: true);
            }

            if (Stopwatch.GetElapsedTime(since) > DetachTimeout)
            {
                throw new ControlException("attach_failed", "上一次的游戏已经退出，但 BetterGI 还没有断开，没有重新连接。");
            }

            await Task.Delay(PollInterval, cancellationToken).ConfigureAwait(false);
        }

        EnsureAllowed();
        if (runtimeService.Kind != GameRuntimeKind.Win32Window)
        {
            throw new ControlException("not_supported", "网页版不支持自动连接，请在 BetterGI 里启动。");
        }

        if (runtimeService.IsStoppedManually)
        {
            throw new ControlException("stopped_by_user", "用户在 BetterGI 里点了“停止”，没有自动连接。要继续，请用户在 BetterGI 首页点“启动”。");
        }

        var window = FindGameWindow();
        if (IsGameStarting(window))
        {
            await Task.Delay(GameWindowDelay, cancellationToken).ConfigureAwait(false);
            window = FindGameWindow();
        }

        if (User32.IsIconic(window))
        {
            throw new ControlException("game_minimized", "游戏窗口已最小化，没有连接，请先还原窗口。");
        }

        bool started;
        try
        {
            started = await Application.Current.Dispatcher.InvokeAsync(() => AttachToAsync(runtimeService, window, cancellationToken)).Task.Unwrap().ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException && !User32.IsWindow(window))
        {
            throw GameExited();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new ControlException("attach_failed", $"连接游戏失败：{exception.Message}");
        }

        return started
            ? new ControlAttachResult(AlreadyAttached: false)
            : throw new ControlException("attach_failed", "没有连上游戏，请用户在 BetterGI 首页点“启动”。");
    }

    /// <summary>
    /// 连上刚才看过的那个窗口，不让启动流程自己再找一遍：游戏恰好在这时退出的话，它会弹窗等人点，或按“同时启动原神”的设置又把游戏打开。
    /// 和首页“手动选择窗口”走的是同一条路。在 UI 线程上调用
    /// </summary>
    private async Task<bool> AttachToAsync(GameRuntimeService runtimeService, nint window, CancellationToken cancellationToken)
    {
        // 用户刚点了“启动”，等那一次做完，不和它抢
        while (runtimeService.IsStarting)
        {
            await Task.Delay(PollInterval, cancellationToken);
        }

        // 已经连上了，或用户又点了“停止”
        if (runtimeService.IsRunning || runtimeService.IsStoppedManually)
        {
            return runtimeService.IsRunning;
        }

        // 启动流程找窗口之前还会做这一步，见 Win32RuntimeProvider.AcquireAsync
        if (BgiHost.Config.GenshinStartConfig.AutoDisableGenshinHdrEnabled && GenshinHdrRegistryHelper.TryDisableHdr(out _))
        {
            logger.LogWarning("检测到原神 HDR 已开启并已自动关闭。如游戏已在运行，请重启游戏后生效。");
        }

        return runtimeService.Start(serviceProvider.GetRequiredService<Win32RuntimeProvider>().AttachTo(window));
    }

    private static ControlException GameExited() => new("game_not_running", "游戏刚刚退出了。");

    private static nint FindGameWindow()
    {
        var window = SystemControl.FindGenshinImpactHandle();
        return window != 0
            ? window
            : throw new ControlException("game_not_running", "BetterGI 还没有连接游戏：游戏没有打开，或窗口还没出来。");
    }

    private static bool IsGameStarting(nint window)
    {
        User32.GetWindowThreadProcessId(window, out var processId);
        try
        {
            using var process = Process.GetProcessById((int)processId);
            return DateTime.Now - process.StartTime < GameStartingTime;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            throw GameExited();
        }
        catch (Win32Exception)
        {
            return false; // 查不到启动时间，当作早就打开了
        }
    }
}
