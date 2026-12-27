using System.ComponentModel;
using System.Windows;
using BetterGenshinImpact.Service.Control;

namespace BetterGenshinImpact.ViewModel;

public partial class MainWindowViewModel
{
    /// <summary>
    /// 还在录制时，关主窗口前先问一句。
    /// 先拦下，关窗口的事件走完再问：程序自己退出时关窗口拦不住，也等不到问，不会卡在没人回答的弹窗上
    /// </summary>
    private static void AskBeforeClosingWhileRecording(CancelEventArgs e)
    {
        if (RecordingService.Instance.CanExitWithoutAsking)
        {
            return;
        }

        e.Cancel = true;
        _ = Application.Current.Dispatcher.BeginInvoke(() =>
        {
            if (RecordingService.Instance.ConfirmExit())
            {
                Application.Current.MainWindow?.Close();
            }
        });
    }
}
