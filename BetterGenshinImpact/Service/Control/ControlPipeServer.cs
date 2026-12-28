using System;
using System.Collections.Concurrent;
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
    TimeSpan? ioTimeout = null,
    int nameAttempts = 1)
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

    /// <summary>停下时最多等各个连接收尾多久。要比 <see cref="ControlService"/> 等控制口停下的时间短，没等到时才来得及写日志</summary>
    private static readonly TimeSpan DrainTimeout = TimeSpan.FromSeconds(1.5);

    /// <summary>
    /// 持续接受连接，直到取消，再等已有的连接收尾。控制口不可用时只记录日志，不影响 BetterGI 的其他功能
    /// </summary>
    internal async Task RunAsync(CancellationToken cancellationToken)
    {
        var connections = new ConcurrentDictionary<Task, byte>();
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

                var connection = ServeAsync(server, slots, cancellationToken);
                server = null;
                slotTaken = false;
                // 先登记，再等它结束时移掉，已经结束的也不会留在里面
                connections.TryAdd(connection, 0);
                _ = connection.ContinueWith(x => connections.TryRemove(x, out _), TaskScheduler.Default);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                if (isFirst && --nameAttempts <= 0)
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

        try
        {
            // 取消以后，正在做的动作还要抬起按键、写完日志。等太久就不等了，不能拖住 BetterGI 退出
            await Task.WhenAll(connections.Keys).WaitAsync(DrainTimeout, CancellationToken.None).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            logger.LogWarning("控制口停下时还有 {Count} 个连接没有收尾，不再等它们", connections.Count);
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
                await WatchPeerAsync(handling, server, disconnected).ConfigureAwait(false);
                var reply = await handling.ConfigureAwait(false);

                // 重新计时：处理得久时，读请求的计时早已到期
                using var writeTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                writeTimeout.CancelAfter(_ioTimeout);
                try
                {
                    await InstanceIpcProtocol.WriteJsonAsync(server, reply.Envelope, writeTimeout.Token)
                        .ConfigureAwait(false);
                }
                catch (InvalidDataException exception)
                {
                    // 发送前就查出超长，一个字节都没有发。对方只看得到连接断开，原因要在日志里写明
                    logger.LogWarning(exception, "控制口的答复太大，没有发出：{Operation}", request.Operation);
                    return;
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

    /// <summary>
    /// 处理请求期间看着对方还在不在，断开了就通知处理方。处理完或通知过以后返回，不抛出处理时的异常
    /// </summary>
    private static async Task WatchPeerAsync(Task handling, NamedPipeServerStream server, CancellationTokenSource disconnected)
    {
        while (!handling.IsCompleted && !disconnected.IsCancellationRequested)
        {
            // 处理完就醒，计时器随之释放。到时间还没处理完不算出错
            await handling.WaitAsync(PeerCheckInterval, CancellationToken.None).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (!handling.IsCompleted && !PipeConnection.IsAlive(server.SafePipeHandle))
            {
                await disconnected.CancelAsync().ConfigureAwait(false);
            }
        }
    }
}
