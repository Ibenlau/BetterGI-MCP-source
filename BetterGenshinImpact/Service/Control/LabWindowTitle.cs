using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.View;
using Microsoft.Extensions.Hosting;

namespace BetterGenshinImpact.Service.Control;

/// <summary>隔离模式下改主窗口的标题，和正在用的那份 BetterGI 区分开。只在 --lab 时登记</summary>
internal sealed class LabWindowTitle : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        // 排在主界面之后启动，这时窗口已经建好；网页版实例没有主窗口
        await Application.Current.Dispatcher.InvokeAsync(() =>
        {
            if (Application.Current.MainWindow is MainWindow window)
            {
                window.Title = LabMode.DisplayName;
            }
        });
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
