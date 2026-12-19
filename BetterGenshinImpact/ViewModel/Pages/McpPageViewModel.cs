using System.Diagnostics;
using System.IO;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.Service;
using BetterGenshinImpact.Service.Control;
using BetterGenshinImpact.Service.I18n;
using CommunityToolkit.Mvvm.Input;
using Wpf.Ui.Violeta.Controls;

namespace BetterGenshinImpact.ViewModel.Pages;

/// <summary>
/// “MCP”页：看状态、开关操控，拉起现有的几个窗口。接入、切号、反馈都在那些窗口里做，这里不重复
/// </summary>
public partial class McpPageViewModel : ViewModel
{
    private readonly ControlActivity _activity = ControlActivity.Instance;

    public McpPageViewModel()
    {
        _activity.PropertyChanged += (_, _) => RefreshStatus();
        I18nService.Instance.PropertyChanged += (_, _) => RefreshStatus();
    }

    public ActionPermission ActionPermission => ActionPermission.Instance;

    public FullAccess FullAccess => FullAccess.Instance;

    public string StatusTitle => I18nService.Instance.Translate(
        !_activity.IsReady ? "AI 现在连不上" : _activity.LastUsedAt is null ? "已准备好，等 AI 连接" : "AI 已连上");

    public string StatusText => !_activity.IsReady
        ? I18nService.Instance.Translate("多半是还开着另一个 BetterGI。把它们都退出，再只打开这一个")
        : _activity.LastUsedAt is { } time
            ? string.Format(I18nService.Instance.Translate("最近一次操作：{0}"), time.ToString("HH:mm"))
            : I18nService.Instance.Translate("还没接入的，点下面的“打开设置窗口”；接入过的，直接跟 AI 说话就行");

    private void RefreshStatus()
    {
        OnPropertyChanged(nameof(StatusTitle));
        OnPropertyChanged(nameof(StatusText));
    }

    [RelayCommand]
    private void OpenSetup() => OpenEntry("Connect-AI-Client.cmd");

    [RelayCommand]
    private void OpenAccounts() => OpenEntry("Switch-Account.cmd");

    [RelayCommand]
    private void OpenFeedback() => ForkFeedback.Open();

    /// <summary>经资源管理器打开，和用户自己双击一样，不带 BetterGI 的管理员权限</summary>
    private static void OpenEntry(string fileName)
    {
        var path = Global.Absolute(fileName);
        if (!File.Exists(path))
        {
            Toast.Warning(string.Format(I18nService.Instance.Translate("没找到 {0}，安装不完整，请重新运行安装程序"), fileName));
            return;
        }

        using var process = Process.Start("explorer.exe", $"\"{path}\"");
    }
}
