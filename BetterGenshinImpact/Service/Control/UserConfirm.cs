using System;
using System.Threading.Tasks;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.Service.I18n;
using BetterGenshinImpact.View.Windows;
using System.Windows;

namespace BetterGenshinImpact.Service.Control;

internal enum UserAnswer
{
    Yes,
    No,

    /// <summary>有任务在运行，没有问，或回答不作数</summary>
    Busy
}

/// <summary>
/// 用户往上调档位时，弹窗确认一次。
/// JS 脚本的点击和按键能发到任何窗口，所以只在没有任务运行时问；问的期间有任务跑起来，点了“是”也不算
/// </summary>
/// <param name="isBusy">有没有任务或动作在运行</param>
/// <param name="show">弹窗，返回用户是否点了“是”。关掉窗口算“否”</param>
internal sealed class UserConfirm(Func<bool> isBusy, Func<string, string, Task<bool>> show)
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    private readonly object _lock = new();
    private volatile bool _isAsking;

    internal static UserConfirm Instance { get; } = new(
        () => TaskControl.TaskSemaphore.CurrentCount == 0 || RunnerContext.Instance.IsContinuousRunGroup,
        async (title, message) => await ThemedMessageBox.ShowTranslatedAsync(message, ThemedMessageBox.MessageBoxIcon.Warning, title, MessageBoxButton.YesNo,
            MessageBoxResult.No).ConfigureAwait(false) == MessageBoxResult.Yes);

    /// <summary>正在问。这期间控制口不启动新的任务和动作</summary>
    internal bool IsAsking => _isAsking;

    /// <summary>
    /// 问一次，默认是“否”。已经在问别的时返回 <see cref="UserAnswer.Busy"/>
    /// </summary>
    internal async Task<UserAnswer> AskAsync(string title, string message)
    {
        lock (_lock)
        {
            if (_isAsking || isBusy())
            {
                return UserAnswer.Busy;
            }

            _isAsking = true;
        }

        try
        {
            var asking = show(title, message);
            var wasBusy = false;
            while (!asking.IsCompleted)
            {
                wasBusy |= isBusy();
                await Task.WhenAny(asking, Task.Delay(PollInterval)).ConfigureAwait(false);
            }

            var isYes = await asking.ConfigureAwait(false);
            return !isYes ? UserAnswer.No : wasBusy || isBusy() ? UserAnswer.Busy : UserAnswer.Yes;
        }
        finally
        {
            _isAsking = false;
        }
    }
}
