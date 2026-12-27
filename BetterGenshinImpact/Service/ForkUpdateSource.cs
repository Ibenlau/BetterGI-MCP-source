using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Helpers.Http;
using BetterGenshinImpact.Model;
using BetterGenshinImpact.Service.I18n;
using BetterGenshinImpact.View.Windows;
using Newtonsoft.Json.Linq;
using Semver;

namespace BetterGenshinImpact.Service;

/// <summary>
/// 增强版自己的更新源。只有发包时用 -p:ForkRelease=true 编译才生效，平时编译与上游完全一致。
/// 官方更新包里没有 MCP，装上会把增强版换回官方版，所以发布包改查自己的发布页。
/// 国内能直连的下载站和 GitHub 一起查，用版本新的那个。换地址只改 <see cref="MirrorBase"/> 和 <see cref="Repository"/>。
/// 版本号写成“官方版本+mcp.日期”，如 0.68.0+mcp.20261213。后缀按文字比较，用固定位数的日期才不会比错
/// </summary>
internal static class ForkUpdateSource
{
    /// <summary>
    /// 国内能直连的下载站。清单和发布包由 release/publish-r2.mjs 上传
    /// </summary>
    private const string MirrorBase = "https://dl.monodock.org/bettergi-mcp/";

    private const string MirrorManifest = MirrorBase + "latest.json";

    /// <summary>
    /// 发布页所在的 GitHub 仓库
    /// </summary>
    private const string Repository = "Ibenlau/BetterGI-MCP";

    private const string LatestReleaseApi = $"https://api.github.com/repos/{Repository}/releases/latest";

    private const string ReleasePage = $"https://github.com/{Repository}/releases/latest";

    /// <summary>
    /// 增强版自己的更新程序。不能沿用上游的 BetterGI.update.exe：
    /// 用户把增强版盖在官方版上时，文件夹里留着同名的官方更新程序，拉起它会换回官方版
    /// </summary>
    internal const string UpdaterName = "BetterGI-MCP.update.exe";

    /// <summary>
    /// 一边已经答复后，最多再等另一边这么久
    /// </summary>
    private static readonly TimeSpan SecondAnswerWait = TimeSpan.FromSeconds(10);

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
    /// 检查更新。有新版时拉起更新程序；没带更新程序或拉不起来，就用浏览器打开下载地址，由用户自己装
    /// </summary>
    internal static async Task CheckAsync(UpdateOption option, AllConfig config)
    {
        var isManual = option.Trigger == UpdateTrigger.Manual;
        ForkRelease? release;
        try
        {
            // 共用一份，不能用完就释放：先用一边的答复返回时，另一边可能还没停下
            var httpClient = HttpClientFactory.GetClient(nameof(ForkUpdateSource), () => new HttpClient { Timeout = TimeSpan.FromSeconds(15) });
            release = await GetLatestAsync(httpClient, CancellationToken.None);
        }
        catch (Exception) when (isManual)
        {
            await ThemedMessageBox.ShowTranslatedAsync(I18nService.Instance.Translate("暂时连不上增强版的发布页，请稍后再试。"), ThemedMessageBox.MessageBoxIcon.Warning);
            return;
        }

        if (release is null || !Global.IsNewVersion(release.Version))
        {
            if (isManual)
            {
                await ThemedMessageBox.ShowTranslatedAsync(I18nService.Instance.Translate("当前已是最新版本！"), ThemedMessageBox.MessageBoxIcon.Information);
            }

            return;
        }

        if (!isManual && config.NotShowNewVersionNoticeEndVersion == release.Version)
        {
            return;
        }

        var updater = Global.Absolute(UpdaterName);
        var question = File.Exists(updater)
            ? I18nService.Instance.Translate("增强版有新版本 {0}，现在更新吗？BetterGI 会先退出，你的配置会保留。\n选“否”不再提醒这个版本，选“取消”下次再说。")
            : I18nService.Instance.Translate("增强版有新版本 {0}，是否去下载？\n选“否”不再提醒这个版本，选“取消”下次再说。");
        var answer = await ThemedMessageBox.ShowTranslatedAsync(
            string.Format(question, release.Version),
            ThemedMessageBox.MessageBoxIcon.Question,
            I18nService.Instance.Translate("发现新版本"),
            MessageBoxButton.YesNoCancel);
        if (answer == MessageBoxResult.Yes)
        {
            // 没带更新程序时只打开网页，不用退出
            if (File.Exists(updater) && !Control.RecordingService.Instance.ConfirmExit())
            {
                return;
            }

            if (TryStartUpdater(updater))
            {
                Application.Current.Shutdown();
                return;
            }

            UserProcess.Open(release.DownloadUrl);
        }
        else if (answer == MessageBoxResult.No)
        {
            config.NotShowNewVersionNoticeEndVersion = release.Version;
        }
    }

    /// <summary>
    /// 用普通权限拉起更新程序，参数和上游一致。没有这个文件或系统不让启动时返回 false
    /// </summary>
    internal static bool TryStartUpdater(string path) => UserProcess.TryStart(path, "-I");

    /// <summary>
    /// 读取最新正式版。下载站和 GitHub 一起查，取版本新的，一样新时用下载站的。还没有发布过时返回 null，不算出错
    /// </summary>
    /// <param name="httpClient">发请求用的</param>
    /// <param name="cancellationToken">取消查询</param>
    /// <param name="secondAnswerWait">一边已经答复后，最多再等另一边多久。不给时用默认值</param>
    internal static async Task<ForkRelease?> GetLatestAsync(HttpClient httpClient, CancellationToken cancellationToken, TimeSpan? secondAnswerWait = null)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var mirror = GetFromMirrorAsync(httpClient, cancellation.Token);
        var gitHub = GetFromGitHubAsync(httpClient, cancellation.Token);
        try
        {
            var first = await Task.WhenAny(mirror, gitHub);
            var second = first == mirror ? gitHub : mirror;
            // 先答复的那边没有给出版本时，只能等另一边
            var wait = GetAnswer(first) is null ? Timeout.InfiniteTimeSpan : secondAnswerWait ?? SecondAnswerWait;
            await Task.WhenAny(second, Task.Delay(wait, cancellation.Token));
            cancellationToken.ThrowIfCancellationRequested();

            var (fromMirror, fromGitHub) = (GetAnswer(mirror), GetAnswer(gitHub));
            if (fromMirror is null && fromGitHub is null)
            {
                // 两边都没查到：GitHub 说还没发布过时返回 null，连不上时抛出原来的错误
                return await gitHub;
            }

            return fromMirror is null || fromGitHub is not null && Global.IsNewVersion(fromMirror.Version, fromGitHub.Version) ? fromGitHub : fromMirror;
        }
        finally
        {
            // 不再等的那一边：停下，并把它的错误当作已处理
            await cancellation.CancelAsync();
            _ = Task.WhenAll(mirror, gitHub).ContinueWith(x => x.Exception, TaskScheduler.Default);
        }
    }

    /// <summary>已经成功的答复。还没答复或出错时为 null</summary>
    private static ForkRelease? GetAnswer(Task<ForkRelease?> task) => task.IsCompletedSuccessfully ? task.Result : null;

    private static async Task<ForkRelease?> GetFromMirrorAsync(HttpClient httpClient, CancellationToken cancellationToken)
    {
        var manifest = JObject.Parse(await httpClient.GetStringAsync(MirrorManifest, cancellationToken));
        var version = (string?)manifest["version"];
        if (!SemVersion.TryParse(version, SemVersionStyles.Strict, out _) || ToMirrorUrl((string?)manifest["url"]) is not { } url)
        {
            throw new FormatException("下载站的更新清单不对");
        }

        return new ForkRelease(version!, url);
    }

    /// <summary>
    /// 只认本站这个文件夹里的下载地址，清单被改坏时不会把用户带到别处。
    /// 开头对上了还不够：“..”会跳出文件夹，引号、空白会变成浏览器命令行里的另一个参数
    /// </summary>
    /// <returns>规范写法的地址，不能用时为 null</returns>
    private static string? ToMirrorUrl(string? url)
    {
        if (url is null || url.Any(x => char.IsWhiteSpace(x) || char.IsControl(x) || x is '"' or '\'' or '\\')
            || !Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0)
        {
            return null;
        }

        // 规范写法里协议、主机、默认端口和“..”都已经算清楚，一次比完
        return uri.AbsoluteUri.StartsWith(MirrorBase, StringComparison.Ordinal) ? uri.AbsoluteUri : null;
    }

    private static async Task<ForkRelease?> GetFromGitHubAsync(HttpClient httpClient, CancellationToken cancellationToken)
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
        var version = ((string?)release["tag_name"])?.TrimStart('v', 'V');
        return version is null ? null : new ForkRelease(version, ReleasePage);
    }
}

/// <summary>
/// 增强版的一个发布版本
/// </summary>
/// <param name="Version">版本号</param>
/// <param name="DownloadUrl">让用户下载的地址：下载站的压缩包，或 GitHub 发布页</param>
internal sealed record ForkRelease(string Version, string DownloadUrl);
