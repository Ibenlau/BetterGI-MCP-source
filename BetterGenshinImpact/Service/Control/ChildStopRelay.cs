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
/// 把主桌面上的“停”传给桌面分身里的 BetterGI。急停键只看得到自己桌面的按键，不传的话，用户在主桌面停不下分身里的 AI
/// </summary>
internal sealed class ChildStopRelay(string pipeName, ILogger logger)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);

    /// <returns>分身有没有答复已经停下</returns>
    internal async Task<bool> SendAsync()
    {
        try
        {
            using var timeout = new CancellationTokenSource(Timeout);
            await using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.WriteThrough);
            await client.ConnectAsync(timeout.Token).ConfigureAwait(false);
            await InstanceIpcProtocol.WriteJsonAsync(client, InstanceIpcEnvelope.Request(ControlOperations.Stop), timeout.Token).ConfigureAwait(false);
            if (await InstanceIpcProtocol.ReadFrameAsync(client, timeout.Token).ConfigureAwait(false) is { } frame
                && InstanceIpcProtocol.ReadJson(frame).Success == true)
            {
                logger.LogWarning("已停下桌面分身里的 AI 和任务。需要恢复时，请在分身里的 BetterGI 首页重新打开");
                return true;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or OperationCanceledException
                                              or InvalidDataException or JsonException)
        {
            logger.LogDebug(exception, "没能把停止传给桌面分身");
        }

        logger.LogWarning("没有连上桌面分身里的 BetterGI。分身里还有东西在跑的话，请点一下分身的画面再按 F12，或在分身里注销");
        return false;
    }
}
