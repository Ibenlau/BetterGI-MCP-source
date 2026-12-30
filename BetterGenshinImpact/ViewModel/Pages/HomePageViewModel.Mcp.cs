using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.Service.I18n;
using CommunityToolkit.Mvvm.Input;
using Wpf.Ui.Violeta.Controls;

namespace BetterGenshinImpact.ViewModel.Pages;

/// <summary>首页上和 AI 有关的几条提醒</summary>
public partial class HomePageViewModel
{
    /// <summary>是否允许 MCP 操控角色，MCP 操控过之后才在首页显示</summary>
    public ActionPermission ActionPermission => ActionPermission.Instance;

    /// <summary>AI 在哪个桌面操作，怎么停下它要跟着变</summary>
    public AiDesktop AiDesktop => AiDesktop.Instance;

    /// <summary>用户选了完全访问后，首页一直提醒；以前开过、升级后还没选档位的也提醒</summary>
    public AiAccess AiAccess => AiAccess.Instance;

    /// <summary>升级后就想留在“限制”。它本来就选中着，在“MCP”页再点一次没有反应，所以在提醒旁边给一个按钮</summary>
    [RelayCommand]
    private void KeepRestricted()
    {
        if (!AiAccess.Choose(AiAccessLevel.Restricted))
        {
            Toast.Warning(I18nService.Instance.Translate("没能记住你的选择，下次打开 BetterGI 要重新选"));
        }
    }
}
