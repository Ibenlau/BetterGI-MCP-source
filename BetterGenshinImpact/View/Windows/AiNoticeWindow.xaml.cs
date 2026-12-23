using System;
using System.Windows;
using System.Windows.Interop;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Helpers.DpiAwareness;
using Vanara.PInvoke;

namespace BetterGenshinImpact.View.Windows;

/// <summary>
/// 贴在游戏画面左侧的提醒，同时只有一个。显示和点按钮都不激活窗口，游戏一直在最前面；
/// 对话选项在画面右侧，不会被它挡住。用户点“知道了”，或 AI 接着操作时关掉
/// </summary>
public partial class AiNoticeWindow : Window
{
    private const double LeftMargin = 20;

    /// <summary>离游戏画面顶边多远，占画面高度的比例。让开左上角的按钮</summary>
    private const double TopRatio = 0.22;

    private static AiNoticeWindow? _current;

    private AiNoticeWindow(string message, string nextStep)
    {
        InitializeComponent();
        this.InitializeDpiAwareness();
        MessageText.Text = message;
        NextStepText.Text = nextStep;
    }

    /// <summary>换成新的提醒。只能在 UI 线程调用，不等用户点</summary>
    internal static void Open(string message, string nextStep)
    {
        CloseCurrent();
        _current = new AiNoticeWindow(message, nextStep);
        _current.Show();
    }

    /// <summary>关掉现在的提醒，没有时什么都不做。只能在 UI 线程调用</summary>
    internal static void CloseCurrent()
    {
        _current?.Close();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        var exStyle = User32.GetWindowLong(hwnd, User32.WindowLongFlags.GWL_EXSTYLE);
        _ = User32.SetWindowLong(hwnd, User32.WindowLongFlags.GWL_EXSTYLE,
            exStyle | (int)User32.WindowStylesEx.WS_EX_TOOLWINDOW | (int)User32.WindowStylesEx.WS_EX_NOACTIVATE);
        PositionNearGame();
    }

    protected override void OnClosed(EventArgs e)
    {
        if (ReferenceEquals(_current, this))
        {
            _current = null;
        }

        base.OnClosed(e);
    }

    private void PositionNearGame()
    {
        if (!TaskContext.Instance().IsInitialized)
        {
            Left = SystemParameters.WorkArea.Left + LeftMargin;
            Top = SystemParameters.WorkArea.Top + SystemParameters.WorkArea.Height * TopRatio;
            return;
        }

        var rect = TaskContext.Instance().SystemInfo.CaptureAreaRect;
        var dpi = DpiHelper.ScaleY;
        Left = rect.Left / dpi + LeftMargin;
        Top = (rect.Top + rect.Height * TopRatio) / dpi;
    }

    private void OnCloseButtonClick(object sender, RoutedEventArgs e) => Close();
}
