using BetterGenshinImpact.Service.ChildSession;
using BetterGenshinImpact.Service.Control;
using BetterGenshinImpact.View.Pages;
using BetterGenshinImpact.View.Windows;
using BetterGenshinImpact.ViewModel.Pages;
using BetterGenshinImpact.ViewModel.Pages.View;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.Helpers.Extensions;

/// <summary>增强版要登记的服务都在这里，App.xaml.cs 里只有一行调用</summary>
internal static class McpServiceCollectionExtensions
{
    /// <summary>要紧跟在主界面的服务后面调用：控制口开始接受请求时，界面已经就绪</summary>
    internal static IServiceCollection AddMcpControl(this IServiceCollection services)
    {
        services.AddHostedService<ControlService>();
        services.AddView<McpPage, McpPageViewModel>();
        // 官方那份在前面已经登记，后登记的生效
        services.AddSingleton<IInferenceSettingsInteraction, RecordingInferenceInteraction>();
        if (LabMode.IsEnabled)
        {
            services.AddHostedService<LabWindowTitle>();
        }

        return services;
    }

    /// <summary>要跟在官方登记桌面分身窗口的后面调用，后登记的生效。窗口还是官方那个，只在用户让 AI 在分身里操作时，多设一个鼠标选项、自动启动里面的 BetterGI</summary>
    internal static IServiceCollection AddChildSessionForAi(this IServiceCollection services)
    {
        return services.AddTransient(provider =>
        {
            var window = ActivatorUtilities.CreateInstance<ChildSessionWindow>(provider);
            var logger = provider.GetRequiredService<ILogger<ChildSessionService>>();
            ChildSessionMouseGuard.Attach(window.RdpHost, logger);
            ChildSessionAutoLaunch.Attach(window.RdpHost, provider.GetRequiredService<ChildSessionService>, logger);
            return window;
        });
    }
}
