using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using BetterGenshinImpact.Service.I18n;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxResult = System.Windows.MessageBoxResult;

namespace BetterGenshinImpact.View.Windows;

/// <summary>
/// 增强版自己的弹窗用这两个方法：按钮和默认标题跟随界面语言。上游的 Show 里它们写死是中文，这里不改上游的
/// </summary>
public partial class ThemedMessageBox
{
    /// <summary>和 <see cref="Show"/> 一样，只能在 UI 线程调用。正文和标题要传翻译好的</summary>
    internal static MessageBoxResult ShowTranslated(string content, MessageBoxIcon icon, string? title = null,
        MessageBoxButton button = MessageBoxButton.OK, MessageBoxResult defaultResult = MessageBoxResult.None)
    {
        var messageBox = new ThemedMessageBox { Title = title ?? DefaultTitle(icon) };
        // 已经关掉的窗口没有句柄，设成 Owner 会抛异常
        if (Application.Current?.MainWindow is { } mainWindow && mainWindow != messageBox && new WindowInteropHelper(mainWindow).Handle != 0)
        {
            messageBox.Owner = mainWindow;
        }

        messageBox.MessageTextBlock.Text = content;
        SetIcon(messageBox, icon);
        messageBox._buttonType = button;
        SetButtons(messageBox, button);
        foreach (var item in new[] { messageBox.PrimaryButton, messageBox.SecondaryButton, messageBox.CloseButton })
        {
            item.Content = TranslateButton(item.Content);
        }

        var result = messageBox.ShowDialogWithResult();
        return result == MessageBoxResult.None ? defaultResult : result;
    }

    /// <summary>可以在任何线程调用</summary>
    internal static Task<MessageBoxResult> ShowTranslatedAsync(string content, MessageBoxIcon icon, string? title = null,
        MessageBoxButton button = MessageBoxButton.OK, MessageBoxResult defaultResult = MessageBoxResult.None)
    {
        return Application.Current.Dispatcher.InvokeAsync(() => ShowTranslated(content, icon, title, button, defaultResult)).Task;
    }

    private static string DefaultTitle(MessageBoxIcon icon) => icon switch
    {
        MessageBoxIcon.Warning => I18nText.T("警告"),
        MessageBoxIcon.Information => I18nText.T("信息"),
        _ => I18nText.T("提示")
    };

    private static object? TranslateButton(object? content) => content switch
    {
        "确定" => I18nText.T("确定"),
        "取消" => I18nText.T("取消"),
        "是" => I18nText.T("是"),
        "否" => I18nText.T("否"),
        _ => content
    };
}
