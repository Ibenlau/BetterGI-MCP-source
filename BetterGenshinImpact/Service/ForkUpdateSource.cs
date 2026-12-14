using System;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Model;
using BetterGenshinImpact.Service.I18n;
using BetterGenshinImpact.View.Windows;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.Service;

/// <summary>
/// 增强版自己的更新源。只有发包时用 -p:ForkRelease=true 编译才生效，平时编译与上游完全一致。
/// 官方更新包里没有 MCP，装上会把增强版换回官方版，所以发布包改查自己的发布页。
/// 换仓库只改 <see cref="Repository"/>。
/// 版本号写成“官方版本+mcp.日期”，如 0.68.0+mcp.20261213。后缀按文字比较，用固定位数的日期才不会比错
/// </summary>
internal static class ForkUpdateSource
{
    /// <summary>
    /// 发布页所在的 GitHub 仓库
    /// </summary>
    private const string Repository = "Ibenlau/BetterGI-MCP";

    private const string LatestReleaseApi = $"https://api.github.com/repos/{Repository}/releases/latest";

    private const string ReleasePage = $"https://github.com/{Repository}/releases/latest";

    /// <summary>
    /// 当前程序是否为增强版的发布包
    /// </summary>
    internal static bool IsEnabled { get; } =
#if FORK_RELEASE
        true;
#else
        false;
#endif

    /// <summary>
    /// 检查更新。有新版时只打开发布页，由用户自己下载
    /// </summary>
    internal static async Task CheckAsync(UpdateOption option, AllConfig config)
    {
        var isManual = option.Trigger == UpdateTrigger.Manual;
        string? newVersion;
        try
        {
            using var httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            newVersion = await GetLatestVersionAsync(httpClient, CancellationToken.None);
        }
        catch (Exception) when (isManual)
        {
            await ThemedMessageBox.WarningAsync(I18nService.Instance.Translate("暂时连不上增强版的发布页，请稍后再试。"));
            return;
        }

        if (newVersion is null || !Global.IsNewVersion(newVersion))
        {
            if (isManual)
            {
                await ThemedMessageBox.InformationAsync(I18nService.Instance.Translate("当前已是最新版本！"));
            }

            return;
        }

        if (!isManual && config.NotShowNewVersionNoticeEndVersion == newVersion)
        {
            return;
        }

        var answer = await ThemedMessageBox.QuestionAsync(
            string.Format(I18nService.Instance.Translate("增强版有新版本 {0}，是否打开下载页？\n选“否”不再提醒这个版本，选“取消”下次再说。"), newVersion),
            I18nService.Instance.Translate("发现新版本"),
            MessageBoxButton.YesNoCancel);
        if (answer == MessageBoxResult.Yes)
        {
            Process.Start(new ProcessStartInfo(ReleasePage) { UseShellExecute = true });
        }
        else if (answer == MessageBoxResult.No)
        {
            config.NotShowNewVersionNoticeEndVersion = newVersion;
        }
    }

    /// <summary>
    /// 读取最新正式版的版本号。还没有发布过时返回 null，不算出错
    /// </summary>
    internal static async Task<string?> GetLatestVersionAsync(HttpClient httpClient, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApi);
        request.Headers.UserAgent.ParseAdd("BetterGI");
        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        var release = JObject.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return ((string?)release["tag_name"])?.TrimStart('v', 'V');
    }
}
