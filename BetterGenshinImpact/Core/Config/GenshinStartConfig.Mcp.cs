using CommunityToolkit.Mvvm.ComponentModel;

namespace BetterGenshinImpact.Core.Config;

/// <summary>增强版加的启动设置，在“MCP”页上改</summary>
public partial class GenshinStartConfig
{
    /// <summary>
    ///     加强自动开门：登录页的按钮看得更勤，点之前先把鼠标移过去。关掉就和官方一样
    /// </summary>
    [ObservableProperty]
    private bool _enhancedEnterGameEnabled = true;
}
