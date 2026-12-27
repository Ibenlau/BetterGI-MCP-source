using BetterGenshinImpact.Service;
using CommunityToolkit.Mvvm.Input;

namespace BetterGenshinImpact.ViewModel.Pages;

public partial class CommonSettingsPageViewModel
{
    /// <summary>
    /// 反馈入口只在增强版的发布包里显示
    /// </summary>
    public bool ShowForkFeedback => ForkUpdateSource.IsEnabled;

    [RelayCommand]
    private void OpenForkFeedback() => ForkFeedback.Open();
}
