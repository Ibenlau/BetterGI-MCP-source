using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BetterGenshinImpact.GameTask.Recording;
using BetterGenshinImpact.Service.I18n;

namespace BetterGenshinImpact.Service.Control;

/// <summary>
/// 退出 BetterGI 会不会丢录制。所有退出都按这一份规则：有人在时先问；没人看着时先把录制结束存好，存不下来就不退出
/// </summary>
/// <param name="getActive">正在录的这一次的原始记录，没在录时为 null</param>
/// <param name="organizer">录完在后台整理的</param>
/// <param name="end">结束正在录的这一次</param>
internal sealed class RecordingExit(Func<SessionStore?> getActive, RecordingOrganizer organizer, Func<Task> end)
{
    internal static readonly string Unsaved = I18nText.Key("有一次录制因为磁盘满了还没全写进去，现在退出会丢。请先腾出磁盘空间，几秒后会自动写好");

    internal static readonly string Recording = I18nText.Key("正在自动录制。已经录下的不会丢，重新打开后能整理成脚本；但退出以后的就录不到了");

    /// <summary>现在退出会少录或丢东西时，说明是什么；可以放心退出时为 null</summary>
    internal string? Problem => !Flush() ? Unsaved : getActive() is not null ? Recording : null;

    /// <summary>没人看着的退出：结束录制，存好就能退出。磁盘满了存不下来时不能退出，在录的也接着录</summary>
    /// <returns>不能退出的原因，可以退出时为 null</returns>
    internal async Task<string?> EndAsync()
    {
        if (Flush() && getActive() is not null)
        {
            await end().ConfigureAwait(false);
        }

        return Flush() ? null : Unsaved;
    }

    /// <summary>把录下的都写进磁盘。正写到一半的等它写完，真的写不进去才算没存好</summary>
    private bool Flush()
    {
        List<SessionStore> stores;
        // 录完交给后台整理的那一下也锁着它，不会两边都看不到
        lock (organizer)
        {
            stores = organizer.Jobs.Select(x => x.Store).Append(getActive()).OfType<SessionStore>().ToList();
        }

        return stores.All(x => x.Flush());
    }
}
