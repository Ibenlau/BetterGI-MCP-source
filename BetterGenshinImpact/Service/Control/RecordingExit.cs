using System;
using System.Diagnostics;
using System.Threading.Tasks;
using BetterGenshinImpact.Service.I18n;

namespace BetterGenshinImpact.Service.Control;

/// <summary>
/// 退出 BetterGI 会不会丢录制。所有退出都按这一份规则：有人在时先问；没人看着时先把录制结束存好，存不下来就不退出
/// </summary>
/// <param name="organizer">正在录的，和录完在后台整理的</param>
/// <param name="end">结束正在录的这一次</param>
internal sealed class RecordingExit(RecordingOrganizer organizer, Func<Task> end)
{
    private long? _confirmedAt;

    /// <summary>退出要经过关窗口、退出程序几步，每一步都会来问。同意后这么久还没退成的（例如更新程序没启动起来），下次重新问</summary>
    internal TimeSpan ConfirmedTime { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>没人看着时，最多等这么久把录下的写进磁盘。还没写完就当作没存好，不能一直卡着</summary>
    internal TimeSpan FlushTime { get; init; } = TimeSpan.FromSeconds(60);

    internal static readonly string Unsaved = I18nText.Key("有一次录制因为磁盘满了还没全写进去，现在退出会丢。请先腾出磁盘空间，几秒后会自动写好");

    internal static readonly string Recording = I18nText.Key("正在自动录制。已经录下的不会丢，重新打开后能整理成脚本；但退出以后的就录不到了");

    /// <summary>现在退出会少录或丢东西时，说明是什么；可以放心退出时为 null。界面线程会来问，所以只看一眼，不写磁盘</summary>
    internal string? Problem => organizer.HasUnsaved ? Unsaved : organizer.Following is not null ? Recording : null;

    /// <summary>用户刚同意过退出</summary>
    internal bool IsConfirmed => _confirmedAt is { } at && Stopwatch.GetElapsedTime(at) < ConfirmedTime;

    /// <summary>用户要退出时先问一句。没有在录、都存好了，或者刚同意过，就不问</summary>
    /// <param name="ask">把问题给用户看，返回同不同意退出</param>
    /// <returns>可不可以退出</returns>
    internal bool Confirm(Func<string, bool> ask)
    {
        if (IsConfirmed || Problem is not { } problem)
        {
            return true;
        }

        if (!ask(problem))
        {
            return false;
        }

        _confirmedAt = Stopwatch.GetTimestamp();
        return true;
    }

    /// <summary>没人看着的退出：结束录制，存好就能退出。磁盘满了存不下来时不能退出，在录的也接着录</summary>
    /// <returns>不能退出的原因，可以退出时为 null</returns>
    internal async Task<string?> EndAsync()
    {
        if (await FlushAsync().ConfigureAwait(false) && organizer.Following is not null)
        {
            await end().ConfigureAwait(false);
        }

        return await FlushAsync().ConfigureAwait(false) ? null : Unsaved;
    }

    /// <summary>把录下的都写进磁盘。正写到一半的等它写完，真的写不进去，或者太久写不完，才算没存好</summary>
    private async Task<bool> FlushAsync()
    {
        var flushing = Task.Run(organizer.Flush);
        return await Task.WhenAny(flushing, Task.Delay(FlushTime)).ConfigureAwait(false) == flushing && await flushing.ConfigureAwait(false);
    }
}
