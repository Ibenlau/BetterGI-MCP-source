using System.IO;
using System.Linq;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.Helpers;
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
        WatchRecording();
        _activity.PropertyChanged += (_, _) => RefreshStatus();
        I18nService.Instance.PropertyChanged += (_, _) => RefreshStatus();
        Recording.PropertyChanged += (_, _) => RefreshStatus();
        Access.PropertyChanged += (_, _) => RefreshStatus();
    }

    public ActionPermission ActionPermission => ActionPermission.Instance;

    public AiAccess Access => AiAccess.Instance;

    public RecordingService Recording => RecordingService.Instance;

    public AiAttendance Attendance => AiAttendance.Instance;

    /// <summary>录到一半不能关开关</summary>
    public bool CanSwitchRecording => !Recording.IsRecording;

    public string RecordTitle => GetRecordTitle();

    public string RecordButtonText => I18nService.Instance.Translate(Recording.IsRecording ? "结束并保存" : "开始自动录制");

    public string StatusTitle => I18nService.Instance.Translate(
        !_activity.IsReady ? "AI 现在连不上" : _activity.LastUsedAt is null ? "已准备好，等 AI 连接" : "AI 已连上");

    public string StatusText => !_activity.IsReady
        ? I18nService.Instance.Translate("多半是还开着另一个 BetterGI。把它们都退出，再只打开这一个")
        : _activity.LastUsedAt is { } time
            ? string.Format(I18nService.Instance.Translate("最近一次操作：{0}"), time.ToString("HH:mm"))
            : I18nService.Instance.Translate("还没接入的，点下面的“打开设置窗口”；接入过的，直接跟 AI 说话就行");

    private void RefreshStatus()
    {
        OnPropertyChanged(nameof(IsRestricted));
        OnPropertyChanged(nameof(IsPartial));
        OnPropertyChanged(nameof(IsFull));
        OnPropertyChanged(nameof(AllowsCommands));
        OnPropertyChanged(nameof(StatusTitle));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(CanSwitchRecording));
        OnPropertyChanged(nameof(RecordTitle));
        OnPropertyChanged(nameof(RecordButtonText));
    }

    /// <summary>三个选项。点了只是发起换档，确认之前读回来的还是原来的档位</summary>
    public bool IsRestricted
    {
        get => Access.IsRestricted;
        set => OnAccessChecked(value, AiAccessLevel.Restricted);
    }

    public bool IsPartial
    {
        get => Access.IsPartial;
        set => OnAccessChecked(value, AiAccessLevel.Partial);
    }

    public bool IsFull
    {
        get => Access.IsFull;
        set => OnAccessChecked(value, AiAccessLevel.Full);
    }

    private void OnAccessChecked(bool isChecked, AiAccessLevel level)
    {
        // 选中一个时，另外两个也会来报告自己没选中
        if (isChecked && level != Access.Level)
        {
            _ = ChooseAccessAsync(level);
        }
    }

    /// <summary>换档。往上调要先弹窗确认，往下调马上生效</summary>
    private async Task ChooseAccessAsync(AiAccessLevel level)
    {
        if (level > Access.Level && !await ConfirmMoreAccessAsync(I18nText.T("放宽 AI 点击与按键拦截级别吗？"), I18nText.Key(level == AiAccessLevel.Full
                ? "完全访问：AI 可以点强化、精炼、购买这类按钮，会花掉你的原石、摩拉和材料。仍拦截充值、抽卡、销毁与账号操作。仅本次运行有效，下次打开 BetterGI 会回到原来的档位。这里仅拦截 AI 自己发起的点击和按键（含 AI 脚本）；现成 JS 脚本、键鼠宏和配置组内部点击不经此拦截。"
                : "部分访问：AI 可以替你花原粹树脂、浓缩树脂、摩拉和材料，用来领奖励、合成、锻造、升天赋、突破。祈愿、购买、分解、强化、精炼仍然拦下；确认框里写着稀缺材料，或一次要花超过 10 万摩拉的，也拦下。这里仅拦截 AI 自己发起的点击和按键（含 AI 脚本）；现成 JS 脚本、键鼠宏和配置组内部点击不经此拦截。")))
        {
            return;
        }

        ShowIfNotSaved(Access.Choose(level));
    }

    /// <summary>“加强自动开门”开关所在的配置</summary>
    public GenshinStartConfig StartConfig => TaskContext.Instance().Config.GenshinStartConfig;

    /// <summary>AI 能不能启动带命令的配置组。打开要先弹窗确认，关掉马上生效</summary>
    public bool AllowsCommands
    {
        get => Access.AllowsCommands;
        set
        {
            if (value != Access.AllowsCommands)
            {
                _ = SetAllowsCommandsAsync(value);
            }
        }
    }

    private async Task SetAllowsCommandsAsync(bool isAllowed)
    {
        if (!isAllowed || await ConfirmMoreAccessAsync(I18nText.T("给 AI 更多权限吗？"), I18nText.Key("打开后，AI 可以启动带命令的配置组。里面的命令会以管理员权限在这台电脑上运行，能改文件和系统设置。会一直开着，直到你在这里关掉。")))
        {
            ShowIfNotSaved(Access.SetAllowsCommands(isAllowed));
        }
    }

    /// <summary>给 AI 更多权限之前弹窗问用户。没有同意时把界面改回原样</summary>
    private async Task<bool> ConfirmMoreAccessAsync(string title, string message)
    {
        var answer = await UserConfirm.Instance.AskAsync(title, I18nService.Instance.Translate(message));
        if (answer == UserAnswer.Yes)
        {
            return true;
        }

        // 选项可能还显示成选中，改回来
        RefreshStatus();
        if (answer == UserAnswer.Busy)
        {
            Toast.Warning(I18nText.T("有任务在运行，这次没有改。先停下任务再试"));
        }

        return false;
    }

    private static void ShowIfNotSaved(bool isSaved)
    {
        if (!isSaved)
        {
            Toast.Warning(I18nService.Instance.Translate("没能记住你的选择，下次打开 BetterGI 要重新选"));
        }
    }

    [RelayCommand]
    private async Task ToggleRecording()
    {
        try
        {
            if (Recording.IsRecording)
            {
                // 整理的进度和结果写在这一栏的标题上
                await Task.Run(Recording.StopAsync);
            }
            else if (TaskContext.Instance().Runtime is { } runtime)
            {
                await Recording.StartAsync(runtime, null);
            }
            else
            {
                Toast.Warning(I18nService.Instance.Translate("还没有连上游戏，请先在首页点“启动”"));
            }
        }
        catch (ControlException exception)
        {
            Toast.Warning(exception is { Code: "record_failed", InnerException: { } reason }
                ? I18nText.F("没能开始录制：{0}", reason.Message)
                : I18nService.Instance.Translate(exception.Message));
        }
    }

    [RelayCommand]
    private void OpenSetup() => OpenEntry("Connect-AI-Client.cmd");

    [RelayCommand]
    private void OpenAccounts() => OpenEntry("Switch-Account.cmd");

    [RelayCommand]
    private void OpenFeedback() => ForkFeedback.Open();

    private static void OpenEntry(string fileName)
    {
        var path = Global.Absolute(fileName);
        if (!File.Exists(path))
        {
            Toast.Warning(string.Format(I18nService.Instance.Translate("没找到 {0}，安装不完整，请重新运行安装程序"), fileName));
            return;
        }

        UserProcess.Open(path);
    }
}
