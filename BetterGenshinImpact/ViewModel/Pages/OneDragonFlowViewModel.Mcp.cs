using System.Threading.Tasks;
using BetterGenshinImpact.Service.Control;
using BetterGenshinImpact.Service.I18n;
using BetterGenshinImpact.View.Windows;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.ViewModel.Pages;

public partial class OneDragonFlowViewModel
{
    /// <summary>
    /// 先把正在录的存好。磁盘满了存不下来时不退出，留一个弹窗说明为什么，不等人回答
    /// </summary>
    private async Task<bool> CanExitAsync()
    {
        if (await RecordingService.Instance.EndBeforeExitAsync() is not { } problem)
        {
            return true;
        }

        _logger.LogWarning("一条龙结束后没有退出：{Problem}", problem);
        _ = ThemedMessageBox.ShowTranslatedAsync(I18nService.Instance.Translate(problem), ThemedMessageBox.MessageBoxIcon.Warning);
        return false;
    }
}
