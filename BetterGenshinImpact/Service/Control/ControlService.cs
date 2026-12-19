using System;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.Service.Instance;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.Service.Control;

/// <summary>
/// 供 MCP 服务端使用的本地控制口。只在根实例上开启，桌面分身和网页版实例不开启。
/// </summary>
public sealed class ControlService(
    InstanceBootstrap bootstrap,
    IServiceProvider serviceProvider,
    ILogger<ControlService> logger) : IHostedService
{
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(2);

    private readonly CancellationTokenSource _lifetimeCancellationTokenSource = new();
    private Task _serverTask = Task.CompletedTask;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!bootstrap.Context.IsRoot)
        {
            return Task.CompletedTask;
        }

        // 写进日志，用户在游戏遮罩上就能看到急停起了作用
        ActionPermission.Instance.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ActionPermission.IsAllowed))
            {
                logger.LogWarning(ActionPermission.Instance.IsAllowed
                    ? "已允许 MCP 操控角色"
                    : "已停止 MCP 操控角色，需要恢复时请在首页重新打开");
            }
        };

        FullAccess.Instance.Watch();
        _serverTask = Task.Run(() => RunServerAsync(_lifetimeCancellationTokenSource.Token), CancellationToken.None);
        return Task.CompletedTask;
    }

    /// <summary>控制口出任何错都只记日志，不能影响 BetterGI 启动和其他功能</summary>
    private async Task RunServerAsync(CancellationToken cancellationToken)
    {
        try
        {
            var handler = new ControlRequestHandler(new BetterGiControlTarget(serviceProvider, logger), logger);
            var server = new ControlPipeServer(InstancePipeNames.ControlForCurrentUser(), handler.HandleAsync, logger);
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
        await _lifetimeCancellationTokenSource.CancelAsync().ConfigureAwait(false);
        await Task.WhenAny(_serverTask, Task.Delay(StopTimeout, CancellationToken.None)).ConfigureAwait(false);
    }
}
