using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.Control;

/// <summary>
/// 自动录制。录制只看画面，不占任务锁，所以可以一边跑脚本、一边操控、一边录
/// </summary>
internal sealed partial class BetterGiControlTarget
{
    public async Task<ControlRecording> StartRecordingAsync(string? name, CancellationToken cancellationToken)
    {
        var runtime = await GetRuntimeAsync(cancellationToken).ConfigureAwait(false);
        await RecordingService.Instance.StartAsync(runtime, name).ConfigureAwait(false);
        return RecordingService.Instance.GetStatus();
    }

    public ControlRecording MarkRecording(string? message)
    {
        RecordingService.Instance.Mark(message);
        return RecordingService.Instance.GetStatus();
    }

    public Task<ControlRecordStopped> StopRecordingAsync() => RecordingService.Instance.StopAsync();

    public ControlRecordStopped RebuildRecording(string? session) => RecordingService.Instance.Rebuild(session);
}
