using System.Net;
using BetterGenshinImpact.Core.Config;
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

    [Theory]
    [InlineData(null)]
    [InlineData("<html>不是清单</html>")]
    [InlineData("""{"url":"https://dl.monodock.org/bettergi-mcp/a.zip"}""")]
    [InlineData("""{"version":"最新版","url":"https://dl.monodock.org/bettergi-mcp/a.zip"}""")]
    [InlineData("""{"version":"0.68.0+mcp.20261220","url":"https://example.com/a.zip"}""")]
    public async Task BadMirror_ShouldFallBackToGitHub(string? manifest)
    {
        var release = await GetAsync(manifest, GitHubRelease);

        Assert.Equal(new ForkRelease("0.68.0+mcp.20261213", "https://github.com/Ibenlau/BetterGI-MCP/releases/latest"), release);
    }

    [Fact]
    public void Updater_ShouldNotBeTheOfficialOne()
    {
        Assert.NotEqual("BetterGI.update.exe", ForkUpdateSource.UpdaterName, StringComparer.OrdinalIgnoreCase);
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

    private sealed class FakeHandler(string? mirror, string? gitHub) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.RequestUri!.Host == "dl.monodock.org" ? mirror : gitHub;
            return Task.FromResult(new HttpResponseMessage(body is null ? HttpStatusCode.NotFound : HttpStatusCode.OK)
            {
                Content = new StringContent(body ?? "Not Found")
            });
        }
    }
}
