using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using BetterGenshinImpact.GameTask.Recording;
using BetterGenshinImpact.Service.Control;
using BetterGenshinImpact.Service.I18n;
using BetterGenshinImpact.View.Windows;
using CommunityToolkit.Mvvm.Input;
using Wpf.Ui.Violeta.Controls;

namespace BetterGenshinImpact.ViewModel.Pages;

/// <summary>
/// 自动录制那几栏：录到哪了、出了什么问题、录过的有哪些
/// </summary>
public partial class McpPageViewModel
{
    /// <summary>认不出位置这么多秒才说，走进屋里、过场动画时难免会有几秒</summary>
    private const double LostNoticeSeconds = 10;

    private string GetRecordTitle() => Recording.IsRecording
        ? I18nService.Instance.Translate(Recording.LostSeconds >= LostNoticeSeconds ? "正在录。现在认不出你在哪，接着玩就行：画面都存着，录完再认一遍" : "正在录，切回游戏正常玩就行")
        : Recording.Jobs.LastOrDefault() is { } job ? GetJobTitle(job) : GetIdleTitle();

    /// <summary>录制或磁盘出了问题时的说明，没有时为空</summary>
    public string RecordProblem
    {
        get
        {
            var job = Recording.IsRecording ? null : Recording.Jobs.LastOrDefault();
            string?[] problems = Recording.Problem is { } problem ? [problem]
                : job?.HasUnsaved == true ? [SessionRecorder.DiskFull]
                : [job?.RecordProblem, job?.Notice];
            return string.Join("\n", problems.OfType<string>().Select(I18nService.Instance.Translate));
        }
    }

    public bool HasRecordProblem => RecordProblem.Length > 0;

    /// <summary>录过的，最近的在前</summary>
    public IReadOnlyList<RecordedSessionItem> Sessions { get; private set; } = [];

    public bool HasSessions => Sessions.Count > 0;

    private static string GetJobTitle(RecordingJob job) => job switch
    {
        { IsRunning: true } => string.Format(I18nService.Instance.Translate("录完了，正在后台整理，还有 {0} 处位置要认。可以接着录下一段"), job.Pending),
        { Result: { } result } => string.Format(I18nService.Instance.Translate("已存成脚本：{0}。让 AI 运行它就能回放"), string.Join(I18nText.T("、"), result.Scripts.Select(x => x.Name))),
        _ => I18nService.Instance.Translate(job.Failure ?? "还没开始录")
    };

    private string GetIdleTitle() => Recording.GetUnfinished().Count is > 0 and var count
        ? string.Format(I18nService.Instance.Translate("有 {0} 次录制还没存成脚本，录下的都在。在下面“录过的”里点“重新整理”"), count)
        : I18nService.Instance.Translate("还没开始录");

    private void WatchRecording()
    {
        I18nService.Instance.PropertyChanged += (_, _) => RefreshSessions();
        Recording.PropertyChanged += (_, e) =>
        {
            OnPropertyChanged(nameof(RecordProblem));
            OnPropertyChanged(nameof(HasRecordProblem));
            if (e.PropertyName == nameof(RecordingService.Sessions))
            {
                RefreshSessions();
            }
        };
        RefreshSessions();
    }

    private void RefreshSessions()
    {
        var running = Recording.Jobs.Where(x => x.IsRunning).Select(x => x.Session).ToHashSet();
        Sessions = Recording.Sessions.Reverse().Select(x => RecordedSessionItem.Create(x, running.Contains(x.Session))).ToList();
        OnPropertyChanged(nameof(Sessions));
        OnPropertyChanged(nameof(HasSessions));
    }

    [RelayCommand]
    private void Rebuild(RecordedSessionItem item)
    {
        try
        {
            Recording.Rebuild(item.Session);
        }
        catch (ControlException exception)
        {
            Toast.Warning(I18nService.Instance.Translate(exception.Message));
        }
    }

    [RelayCommand]
    private async Task DeleteMiniMaps(RecordedSessionItem item)
    {
        var answer = await ThemedMessageBox.ShowTranslatedAsync(
            I18nService.Instance.Translate("先让 AI 回放一遍，确认脚本能用再删。删掉后不能再重新认位置，已经认好的位置、录下的步骤和脚本都还在。现在删吗？"),
            ThemedMessageBox.MessageBoxIcon.Question, item.DeleteText, MessageBoxButton.YesNo, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            await Recording.DeleteMiniMapsAsync(item.Session);
        }
        catch (ControlException exception)
        {
            Toast.Warning(I18nService.Instance.Translate(exception.Message));
        }
    }
}
