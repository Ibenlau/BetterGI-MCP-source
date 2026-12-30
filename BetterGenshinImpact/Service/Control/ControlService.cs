using System;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Observation;
using BetterGenshinImpact.Service.Instance;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.Service.Control;

/// <summary>
/// 供 MCP 服务端使用的本地控制口。主桌面和桌面分身各开一个，管道名不同；网页版实例不开。
/// </summary>
public sealed class ControlService(
    InstanceBootstrap bootstrap,
    IServiceProvider serviceProvider,
    ILogger<ControlService> logger) : IHostedService
{
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(2);

    private readonly CancellationTokenSource _lifetimeCancellationTokenSource = new();
    private Task _serverTask = Task.CompletedTask;
    private int _stopStarted;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (bootstrap.Context.IsWebView)
        {
            return Task.CompletedTask;
        }

        // 写进日志，用户在游戏遮罩上就能看到急停起了作用。任务有没有停下由 ControlStopGuard 写
        ActionPermission.Instance.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ActionPermission.IsAllowed))
            {
                logger.LogWarning(ActionPermission.Instance.IsAllowed
                    ? "已允许 MCP 操控角色"
                    : "已关闭 MCP 操控，AI 不能再操控角色。需要恢复时请在首页重新打开");
            }
        };

        if (bootstrap.Context.IsRoot)
        {
            var relay = new ChildStopRelay(InstancePipeNames.ChildControlForCurrentUser(), logger);
            ActionPermission.Instance.StopRequested += () =>
            {
                if (AiDesktop.Instance.IsChild)
                {
                    _ = Task.Run(relay.SendAsync);
                }
            };
            ChildStopKey.Create(() => AiDesktop.Instance.IsChild, () => _ = Task.Run(relay.SendAsync), logger).Start(_lifetimeCancellationTokenSource.Token);
        }

        AiStatusHud.Create(bootstrap.Context.IsRoot, logger).Start(_lifetimeCancellationTokenSource.Token);

        // 用户换了识字模型，看画面用的那份可能就多余了。放掉要等正在读的一次读完，不占着界面线程等
        BgiHost.Config.OtherConfig.OcrConfig.PropertyChanged += (_, _) => Task.Run(ScreenTextOcr.Unload);

        _serverTask = Task.Run(() => RunServerAsync(_lifetimeCancellationTokenSource.Token), CancellationToken.None);
        return Task.CompletedTask;
    }

    /// <summary>控制口出任何错都只记日志，不能影响 BetterGI 启动和其他功能</summary>
    private async Task RunServerAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var target = new BetterGiControlTarget(serviceProvider, logger);
            var isRoot = bootstrap.Context.IsRoot;
            var handler = new ControlRequestHandler(target, logger, isAiElsewhere: () => isRoot && AiDesktop.Instance.IsChild, status: AiStatus.Instance);
            // 分身里的 BetterGI 重启时，新的不等旧的退出，管道名要过一会儿才空出来
            var server = isRoot
                ? new ControlPipeServer(InstancePipeNames.ControlForCurrentUser(), handler.HandleAsync, logger)
                : new ControlPipeServer(InstancePipeNames.ChildControlForCurrentUser(), handler.HandleAsync, logger, nameAttempts: 20);
            ControlActivity.Instance.IsReady = true;
            await server.RunAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "控制口出错，MCP 暂时无法控制 BetterGI，其他功能不受影响");
        }
        finally
        {
            ControlActivity.Instance.IsReady = false;
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _stopStarted, 1) != 0)
        {
            return;
        }

        await _lifetimeCancellationTokenSource.CancelAsync().ConfigureAwait(false);
        await Task.WhenAny(_serverTask, Task.Delay(StopTimeout, CancellationToken.None)).ConfigureAwait(false);
        ScreenTextOcr.Unload();
        // 先取消再释放：到时间还没收尾的连接，照样看得到已经取消
        _lifetimeCancellationTokenSource.Dispose();
    }
}
