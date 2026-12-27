using System.Linq;
using BetterGenshinImpact.Service.Control;
using BetterGenshinImpact.Service.I18n;

namespace BetterGenshinImpact.ViewModel.Pages;

/// <summary>
/// “录过的”里的一行
/// </summary>
/// <param name="Session">录制的名称，重新整理和删小地图时用</param>
/// <param name="Title">什么时候录的、叫什么</param>
/// <param name="Detail">存成了什么脚本，或为什么没存成</param>
/// <param name="DeleteText">删小地图的按钮，写明能腾出多少</param>
/// <param name="CanDelete">有没有小地图可以删。还没整理完的不能删，删了就认不出位置了</param>
/// <param name="CanRebuild">正在整理的不用再点</param>
/// <param name="IsRunning">正在整理，可以停下</param>
public sealed record RecordedSessionItem(string Session, string Title, string Detail, string DeleteText, bool CanDelete, bool CanRebuild, bool IsRunning)
{
    internal static RecordedSessionItem Create(RecordedSession session, bool isRunning)
    {
        var scripts = session.Result?.Scripts ?? [];
        var problems = session.Result?.Problem?.Split(RecordingJob.ProblemSeparator).Select(I18nService.Instance.Translate) ?? [];
        var detail = session switch
        {
            _ when isRunning => I18nText.T("正在整理"),
            { IsUnfinished: true } => I18nText.T("还没存成脚本，点“重新整理”"),
            { Result: null } => I18nText.T("以前的版本录的，可以重新整理一遍"),
            _ when scripts.Count > 0 => string.Join("\n", problems.Prepend(I18nText.F("已存成脚本：{0}", string.Join(I18nText.T("、"), scripts.Select(x => x.Name))))),
            _ => string.Join("\n", problems)
        };
        var time = session.Header.StartedAt.LocalDateTime.ToString("yyyy-MM-dd HH:mm");
        return new RecordedSessionItem(session.Session, session.Header.Name is { } name ? $"{time}  {name}" : time, detail,
            I18nText.F("删掉小地图（{0} MB）", (session.MiniMapBytes + (1 << 20) - 1) >> 20), session.MiniMapBytes > 0 && session.Result is not null && !isRunning, !isRunning, isRunning);
    }
}
