using BetterGenshinImpact.Service.Control;
using BetterGenshinImpact.View.Pages;
using BetterGenshinImpact.ViewModel.Pages;
using BetterGenshinImpact.ViewModel.Pages.View;
using Microsoft.Extensions.DependencyInjection;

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
}
