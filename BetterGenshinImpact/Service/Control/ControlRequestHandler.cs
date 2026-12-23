using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Service.Instance;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;

namespace BetterGenshinImpact.Service.Control;

/// <summary>
/// 分派控制口请求
/// </summary>
internal sealed class ControlRequestHandler(IControlTarget target, ILogger logger, ControlActivity? activity = null)
{
    private static readonly TimeSpan CancelTimeout = TimeSpan.FromSeconds(10);

    private readonly ControlActivity _activity = activity ?? ControlActivity.Instance;

    private volatile bool _shutdownAccepted;

    /// <summary>
    /// 处理一次请求。业务失败写进答复，不抛出异常
    /// </summary>
    /// <param name="request">请求</param>
    /// <param name="clientProcessId">客户端进程</param>
    /// <param name="disconnected">客户端断开时触发，只用来中止截图和动作；其余操作一旦接受就会做完</param>
    /// <param name="cancellationToken">控制口关闭时触发</param>
    internal async Task<ControlReply> HandleAsync(
        InstanceIpcEnvelope request,
        int? clientProcessId,
        CancellationToken disconnected,
        CancellationToken cancellationToken)
    {
        try
        {
            if (request.Version != InstanceIpcProtocol.Version)
            {
                throw new ControlException("unsupported_version", $"不支持的协议版本：{request.Version}。");
            }

            // 已经答应退出后，只允许查询状态
            if (_shutdownAccepted && request.Operation != ControlOperations.Status)
            {
                throw new ControlException("shutting_down", "BetterGI 正在退出。");
            }

            _activity.Mark(request.Operation);
            switch (request.Operation)
            {
                case ControlOperations.Status:
                    return Ok(target.GetStatus());

                case ControlOperations.TaskCancel:
                    logger.LogInformation("控制口：取消当前任务，来自进程 {ProcessId}", clientProcessId);
                    return Ok(await target.CancelTaskAsync(CancelTimeout, cancellationToken).ConfigureAwait(false));

                case ControlOperations.TaskPause:
                    logger.LogInformation("控制口：暂停当前任务，来自进程 {ProcessId}", clientProcessId);
                    return Ok(await target.PauseTaskAsync(cancellationToken).ConfigureAwait(false));

                case ControlOperations.TaskResume:
                    var key = ControlInput.ReadContinueKey(request.Data);
                    logger.LogInformation("控制口：继续当前任务，先按键 {Key}，来自进程 {ProcessId}", key?.ToString() ?? "无", clientProcessId);
                    return Ok(await target.ResumeTaskAsync(key, cancellationToken).ConfigureAwait(false));

                case ControlOperations.GroupRun:
                    var name = ControlInput.ReadGroupName(request.Data);
                    var groupRun = await target.StartGroupAsync(name, cancellationToken).ConfigureAwait(false);
                    logger.LogInformation("控制口：启动配置组 {Name}，来自进程 {ProcessId}", name, clientProcessId);
                    return Ok(groupRun);

                case ControlOperations.ProjectRun:
                    var runRequest = ControlInput.ReadProjectRun(request.Data);
                    var run = await target.RunProjectAsync(runRequest, cancellationToken).ConfigureAwait(false);
                    logger.LogInformation("控制口：运行 {Names}，来自进程 {ProcessId}",
                        runRequest.AiScript ?? runRequest.Script ?? string.Join("、", runRequest.Routes!), clientProcessId);
                    return Ok(run);

                case ControlOperations.AiScriptSave:
                    var (script, parts) = ControlInput.ReadAiScriptSave(request.Data);
                    var saved = await target.SaveAiScriptAsync(script, parts, cancellationToken).ConfigureAwait(false);
                    logger.LogInformation("控制口：保存 AI 脚本 {Name}，共 {Steps} 步，来自进程 {ProcessId}", saved.Name, saved.Steps, clientProcessId);
                    return Ok(saved);

                case ControlOperations.AiScriptSnap:
                    return Ok(target.GetAiScriptSnap(ControlInput.ReadSnapIndex(request.Data)));

                case ControlOperations.RecordStart:
                    return Ok(await target.StartRecordingAsync(ControlInput.ReadRecord(request.Data).Name, cancellationToken).ConfigureAwait(false));

                case ControlOperations.RecordMark:
                    return Ok(target.MarkRecording(ControlInput.ReadRecord(request.Data).Message));

                case ControlOperations.RecordStop:
                    return Ok(await target.StopRecordingAsync().ConfigureAwait(false));

                case ControlOperations.RecordRebuild:
                    return Ok(target.RebuildRecording(ControlInput.ReadRecord(request.Data).Session));

                case ControlOperations.InventoryCount:
                    var names = ControlInput.ReadItemNames(request.Data);
                    logger.LogInformation("控制口：数背包 {Names}，来自进程 {ProcessId}", string.Join("、", names), clientProcessId);
                    return Ok(await target.CountItemsAsync(names, cancellationToken).ConfigureAwait(false));

                case ControlOperations.RoutesSubscribe:
                    logger.LogInformation("控制口：订阅采集路线，来自进程 {ProcessId}", clientProcessId);
                    return Ok(target.SubscribeRoutes());

                case ControlOperations.GameAttach:
                    var attached = await target.AttachGameAsync(cancellationToken).ConfigureAwait(false);
                    if (!attached.AlreadyAttached)
                    {
                        logger.LogInformation("控制口：已连上游戏，来自进程 {ProcessId}", clientProcessId);
                    }

                    return Ok(attached);

                case ControlOperations.Frame:
                    var frameRequest = ControlInput.ReadFrame(request.Data);
                    logger.LogDebug("控制口：截取画面，{Frames} 帧，来自进程 {ProcessId}", frameRequest.Frames, clientProcessId);
                    return Ok(await target.GetFrameAsync(frameRequest, disconnected).ConfigureAwait(false));

                case ControlOperations.Act:
                    var action = ControlInput.ReadAction(request.Data);
                    logger.LogInformation("控制口：动作 {Kind}，来自进程 {ProcessId}",
                        action.Steps is { } steps ? $"{action.Kind}（{string.Join("、", steps.Select(x => x.Kind))}）" : action.Kind, clientProcessId);
                    return Ok(await target.ActAsync(action, clientProcessId, disconnected).ConfigureAwait(false));

                case ControlOperations.Release:
                    logger.LogInformation("控制口：抬起所有按键，来自进程 {ProcessId}", clientProcessId);
                    return Ok(target.Release());

                case ControlOperations.Shutdown:
                    await target.EnsureCanShutdownAsync(cancellationToken).ConfigureAwait(false);
                    _shutdownAccepted = true;
                    logger.LogInformation("控制口：退出 BetterGI，来自进程 {ProcessId}", clientProcessId);
                    // 任务没能及时停下也照常退出，退出前会抬起按键
                    var result = await target.CancelTaskAsync(CancelTimeout, cancellationToken).ConfigureAwait(false);
                    return new ControlReply(InstanceIpcEnvelope.Response(request, result), target.Shutdown);

                default:
                    throw new ControlException("unknown_operation", "不支持的操作。");
            }
        }
        catch (ControlException exception)
        {
            return Fail(exception.Code, exception.Message);
        }
        catch (JsonException)
        {
            return Fail("invalid_request", "请求参数格式不正确。");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "控制口处理请求失败");
            return Fail("internal_error", "BetterGI 内部错误，详见日志。");
        }

        ControlReply Ok(object? data = null) => new(InstanceIpcEnvelope.Response(request, data));

        ControlReply Fail(string code, string message) => new(InstanceIpcEnvelope.Failure(request, code, message));
    }
}
