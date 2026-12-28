using System;
using System.Threading.Tasks;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.Service.ChildSession;
using BetterGenshinImpact.Service.Control;
using BetterGenshinImpact.Service.I18n;
using BetterGenshinImpact.Service.Instance;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Wpf.Ui.Violeta.Controls;

namespace BetterGenshinImpact.ViewModel.Pages;

/// <summary>“AI 在哪里操作”这一栏。只在主桌面的 BetterGI 里选，分身里只说明</summary>
public partial class McpPageViewModel
{
    /// <summary>有分身可以注销。断开、隐藏着的也算。每次打开这一页时看一次</summary>
    [ObservableProperty]
    private bool _hasChildDesktop;

    public AiDesktop Desktop => AiDesktop.Instance;

    public bool IsRootInstance => InstanceBootstrap.Current.Context.IsRoot;

    /// <summary>AI 在分身里操作，而这是主桌面的那一份</summary>
    private bool IsAiElsewhere => IsRootInstance && Desktop.IsChild;

    public bool IsOnMainDesktop
    {
        get => !Desktop.IsChild;
        set => OnDesktopChecked(value, isChild: false);
    }

    public bool IsOnChildDesktop
    {
        get => Desktop.IsChild;
        set => OnDesktopChecked(value, isChild: true);
    }

    private void OnDesktopChecked(bool isChecked, bool isChild)
    {
        // 选中一个时，另一个也会来报告自己没选中
        if (isChecked && isChild != Desktop.IsChild)
        {
            ShowIfNotSaved(Desktop.Choose(isChild));
            // 没存下来时改回原样
            RefreshDesktop();
        }
    }

    internal void RefreshChildDesktop() => HasChildDesktop = IsRootInstance && ChildSessionSignOut.IsNeeded();

    [RelayCommand]
    private async Task SignOutChildDesktop()
    {
        var answer = await UserConfirm.Instance.AskAsync(I18nText.T("注销桌面分身吗？"),
            I18nText.T("分身里的游戏、BetterGI 和其他程序都会关闭，没存的东西会丢。"));
        if (answer == UserAnswer.Busy)
        {
            Toast.Warning(I18nText.T("有任务在运行，这次没有改。先停下任务再试"));
        }

        if (answer != UserAnswer.Yes || App.GetService<ChildSessionService>() is not { } service)
        {
            return;
        }

        try
        {
            await ChildSessionSignOut.RunAsync(service);
            Toast.Success(I18nText.T("桌面分身已注销，内存已释放"));
        }
        catch (Exception exception)
        {
            TaskControl.Logger.LogWarning(exception, "没能注销桌面分身");
            Toast.Warning(I18nText.T("没能注销桌面分身。请到分身里点“开始菜单 → 头像 → 注销”，或重启电脑"));
        }

        RefreshChildDesktop();
    }

    private void RefreshDesktop()
    {
        OnPropertyChanged(nameof(IsOnMainDesktop));
        OnPropertyChanged(nameof(IsOnChildDesktop));
        RefreshStatus();
    }
}
