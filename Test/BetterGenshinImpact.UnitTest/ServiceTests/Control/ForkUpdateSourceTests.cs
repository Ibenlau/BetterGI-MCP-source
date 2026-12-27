using System.Net;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Service;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Control;

/// <summary>
/// 增强版的更新源：用假的网络答复，不联网
/// </summary>
public sealed class ForkUpdateSourceTests
{
    [Fact]
    public void NormalBuild_ShouldKeepOfficialUpdate()
    {
        Assert.False(ForkUpdateSource.IsEnabled);
    }

    private const string MirrorZip = "https://dl.monodock.org/bettergi-mcp/BetterGI-MCP-0.68.0-mcp.20261220.zip";

    private const string GitHubPage = "https://github.com/Ibenlau/BetterGI-MCP/releases/latest";

    private const string GitHubRelease = """{"tag_name":"v0.68.0+mcp.20261213"}""";

    [Fact]
    public async Task NoReleaseYet_ShouldNotBeAnError()
    {
        Assert.Null(await GetAsync(null, null));
    }

    [Fact]
    public async Task Mirror_ShouldBeUsedFirst()
    {
        var release = await GetAsync($$"""{"version":"0.68.0+mcp.20261220","url":"{{MirrorZip}}"}""", GitHubRelease);

        Assert.Equal(new ForkRelease("0.68.0+mcp.20261220", MirrorZip), release);
    }

    /// <summary>两边都能用时取版本新的，一样新时用下载站的</summary>
    [Theory]
    [InlineData("0.68.0+mcp.20261212", false)]
    [InlineData("0.68.0+mcp.20261213", true)]
    [InlineData("0.68.0+mcp.20261214", true)]
    public async Task NewerVersion_ShouldWin(string mirrorVersion, bool isMirror)
    {
        var release = await GetAsync($$"""{"version":"{{mirrorVersion}}","url":"{{MirrorZip}}"}""", GitHubRelease);

        Assert.Equal(isMirror ? new ForkRelease(mirrorVersion, MirrorZip) : new ForkRelease("0.68.0+mcp.20261213", GitHubPage), release);
    }

    /// <summary>GitHub 一直不答复时，等够时间就用下载站的</summary>
    [Fact]
    public async Task SlowGitHub_ShouldNotHoldTheAnswer()
    {
        var never = new TaskCompletionSource();
        using var httpClient = new HttpClient(new FakeHandler($$"""{"version":"0.68.0+mcp.20261220","url":"{{MirrorZip}}"}""", GitHubRelease, never.Task));
        var release = await ForkUpdateSource.GetLatestAsync(httpClient, CancellationToken.None, TimeSpan.FromMilliseconds(50))
            .WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(new ForkRelease("0.68.0+mcp.20261220", MirrorZip), release);
    }

    /// <summary>下载站先坏了，GitHub 再慢也要等它</summary>
    [Fact]
    public async Task BrokenMirror_ShouldWaitForSlowGitHub()
    {
        using var httpClient = new HttpClient(new FakeHandler(null, GitHubRelease, Task.Delay(300)));
        var release = await ForkUpdateSource.GetLatestAsync(httpClient, CancellationToken.None, TimeSpan.FromMilliseconds(1));

        Assert.Equal(new ForkRelease("0.68.0+mcp.20261213", GitHubPage), release);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("<html>不是清单</html>")]
    [InlineData("""{"url":"https://dl.monodock.org/bettergi-mcp/a.zip"}""")]
    [InlineData("""{"version":"最新版","url":"https://dl.monodock.org/bettergi-mcp/a.zip"}""")]
    [InlineData("""{"version":"0.68.0+mcp.20261220","url":"https://example.com/a.zip"}""")]
    // 开头都对，但会跳出文件夹，或者多带一个参数
    [InlineData("""{"version":"0.68.0+mcp.20261220","url":"https://dl.monodock.org/bettergi-mcp/../a.zip"}""")]
    [InlineData("""{"version":"0.68.0+mcp.20261220","url":"https://dl.monodock.org/bettergi-mcp/%2e%2e/a.zip"}""")]
    [InlineData("""{"version":"0.68.0+mcp.20261220","url":"https://dl.monodock.org/bettergi-mcp/..\\a.zip"}""")]
    [InlineData("""{"version":"0.68.0+mcp.20261220","url":"https://dl.monodock.org/bettergi-mcp/a.zip\" \"C:\\a.exe"}""")]
    [InlineData("""{"version":"0.68.0+mcp.20261220","url":"https://dl.monodock.org/bettergi-mcp/a.zip /select,C:"}""")]
    [InlineData("""{"version":"0.68.0+mcp.20261220","url":"https://dl.monodock.org/bettergi-mcp/a.zip\n"}""")]
    [InlineData("""{"version":"0.68.0+mcp.20261220","url":"https://dl.monodock.org/bettergi-mcp/a.zip?to=https://example.com"}""")]
    [InlineData("""{"version":"0.68.0+mcp.20261220","url":"http://dl.monodock.org/bettergi-mcp/a.zip"}""")]
    [InlineData("""{"version":"0.68.0+mcp.20261220","url":"https://dl.monodock.org:8443/bettergi-mcp/a.zip"}""")]
    // 拆开写，免得公开导出的检查把它当成邮箱
    [InlineData("""{"version":"0.68.0+mcp.20261220","url":"https://a""" + "@" + """dl.monodock.org/bettergi-mcp/a.zip"}""")]
    public async Task BadMirror_ShouldFallBackToGitHub(string? manifest)
    {
        var release = await GetAsync(manifest, GitHubRelease);

        Assert.Equal(new ForkRelease("0.68.0+mcp.20261213", GitHubPage), release);
    }

    [Fact]
    public void Updater_ShouldNotBeTheOfficialOne()
    {
        Assert.NotEqual("BetterGI.update.exe", ForkUpdateSource.UpdaterName, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>网址里的引号会让后面的内容变成另一个参数，直接不打开</summary>
    [Fact]
    public void Browser_ShouldNotTakeExtraArguments()
    {
        Assert.Throws<ArgumentException>(() => UserProcess.Open(MirrorZip + "\" \"C:\\a.exe"));
    }

    [Fact]
    public void MissingOrBrokenUpdater_ShouldFallBackToBrowser()
    {
        var broken = Path.GetTempFileName();
        try
        {
            Assert.False(ForkUpdateSource.TryStartUpdater(broken + ".missing.exe"));
            Assert.False(ForkUpdateSource.TryStartUpdater(broken));
        }
        finally
        {
            File.Delete(broken);
        }
    }

    [Theory]
    [InlineData("0.68.0", "0.68.0+mcp.20261213", true)]
    [InlineData("0.68.0+mcp.20261231", "0.68.0+mcp.20270101", true)]
    [InlineData("0.68.0+mcp.20270101", "0.69.0+mcp.20270101", true)]
    // 同一天发第二版时加 .2
    [InlineData("0.68.0+mcp.20261215", "0.68.0+mcp.20261215.2", true)]
    [InlineData("0.68.0+mcp.20261215.2", "0.68.0+mcp.20261216", true)]
    [InlineData("0.68.0+mcp.20261213", "0.68.0+mcp.20261213", false)]
    [InlineData("0.68.0+mcp.20261213", "0.68.0+mcp.20261212", false)]
    public void ForkVersion_ShouldCompareByDate(string current, string latest, bool expected)
    {
        Assert.Equal(expected, Global.IsNewVersion(current, latest));
    }

    /// <param name="mirror">下载站清单的内容，null 表示 404</param>
    /// <param name="gitHub">GitHub 接口的内容，null 表示 404</param>
    private static async Task<ForkRelease?> GetAsync(string? mirror, string? gitHub)
    {
        using var httpClient = new HttpClient(new FakeHandler(mirror, gitHub));
        return await ForkUpdateSource.GetLatestAsync(httpClient, CancellationToken.None);
    }

    /// <param name="mirror">下载站清单的内容，null 表示 404</param>
    /// <param name="gitHub">GitHub 接口的内容，null 表示 404</param>
    /// <param name="gitHubDelay">GitHub 等它完成才答复</param>
    private sealed class FakeHandler(string? mirror, string? gitHub, Task? gitHubDelay = null) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var isMirror = request.RequestUri!.Host == "dl.monodock.org";
            if (!isMirror && gitHubDelay is not null)
            {
                await gitHubDelay.WaitAsync(cancellationToken);
            }

            var body = isMirror ? mirror : gitHub;
            return new HttpResponseMessage(body is null ? HttpStatusCode.NotFound : HttpStatusCode.OK)
            {
                Content = new StringContent(body ?? "Not Found")
            };
        }
    }
}
