using System;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Service.Instance;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;

namespace BetterGenshinImpact.Service.Control;

/// <summary>
/// 控制口的命名管道服务端。权限与根管道相同：只允许当前 Windows 用户，拒绝网络访问。
/// </summary>
internal sealed class ControlPipeServer(
    string pipeName,
    Func<InstanceIpcEnvelope, int?, CancellationToken, CancellationToken, Task<ControlReply>> handleAsync,
    ILogger logger,
    TimeSpan? ioTimeout = null)
{
    /// <summary>
    /// 同时服务的连接数上限
    /// </summary>
    private const int MaxConnections = 8;

    /// <summary>
    /// 连接空闲或对方不读取答复时的最长等待，避免占满连接数。不限制处理请求的时间：战斗、传送可能要几分钟
    /// </summary>
    private readonly TimeSpan _ioTimeout = ioTimeout ?? TimeSpan.FromSeconds(30);

    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);

    /// <summary>处理请求期间，检查对方是否还连着的间隔</summary>
    private static readonly TimeSpan PeerCheckInterval = TimeSpan.FromMilliseconds(50);

    /// <summary>
    /// 持续接受连接，直到取消。控制口不可用时只记录日志，不影响 BetterGI 的其他功能
    /// </summary>
    internal async Task RunAsync(CancellationToken cancellationToken)
    {
        var slots = new SemaphoreSlim(MaxConnections, MaxConnections);
        var isFirst = true;
        while (!cancellationToken.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            var slotTaken = false;
            try
            {
                await slots.WaitAsync(cancellationToken).ConfigureAwait(false);
                slotTaken = true;
                server = InstancePipeFactory.CreateServer(pipeName, firstPipeInstance: isFirst);
                isFirst = false;
                await server.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);

                _ = ServeAsync(server, slots, cancellationToken);
                server = null;
                slotTaken = false;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                if (isFirst)
                {
                    // 管道名已被别的程序占用，继续创建会和对方混在一起
                    logger.LogWarning(exception, "控制口启动失败，MCP 暂时无法控制 BetterGI");
                    return;
                }

                logger.LogDebug(exception, "控制口接受连接失败");
                await Task.Delay(RetryDelay, CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                server?.Dispose();
                if (slotTaken)
                {
                    slots.Release();
                }
            }
        }
    }

    /// <summary>
    /// 依次处理一个连接上的请求，直到对方断开、超时或发来无效数据
    /// </summary>
    private async Task ServeAsync(
        NamedPipeServerStream server,
        SemaphoreSlim slots,
        CancellationToken cancellationToken)
    {
        try
        {
            int? clientProcessId = InstancePipePeerInfo.TryGetClientProcessAndSession(
                server.SafePipeHandle,
                out var processId,
                out _)
                ? processId
                : null;

            while (true)
            {
                using var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                readTimeout.CancelAfter(_ioTimeout);
                var frame = await InstanceIpcProtocol.ReadFrameAsync(server, readTimeout.Token).ConfigureAwait(false);
                if (frame is null)
                {
                    return;
                }

                var request = InstanceIpcProtocol.ReadJson(frame.Value);
                using var disconnected = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                var handling = handleAsync(request, clientProcessId, disconnected.Token, cancellationToken);
                while (await Task.WhenAny(handling, Task.Delay(PeerCheckInterval, CancellationToken.None)).ConfigureAwait(false) != handling)
                {
                    if (!disconnected.IsCancellationRequested && !InstancePipePeerInfo.IsConnected(server.SafePipeHandle))
                    {
                        await disconnected.CancelAsync().ConfigureAwait(false);
                    }
                }

                var reply = await handling.ConfigureAwait(false);

                // 重新计时：处理得久时，读请求的计时早已到期
                using var writeTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                writeTimeout.CancelAfter(_ioTimeout);
                try
                {
                    await InstanceIpcProtocol.WriteJsonAsync(server, reply.Envelope, writeTimeout.Token)
                        .ConfigureAwait(false);
                }
                finally
                {
                    // 对方没收到答复也要执行：请求已经被接受
                    reply.AfterSent?.Invoke();
                }
            }
        }
        catch (Exception exception) when (exception is IOException
                                              or InvalidDataException
                                              or JsonException
                                              or OperationCanceledException
                                              or ObjectDisposedException)
        {
            logger.LogDebug("控制口连接结束：{Reason}", exception.GetType().Name);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "控制口连接异常");
        }
        finally
        {
            server.Dispose();
            slots.Release();
        }
    }
}
