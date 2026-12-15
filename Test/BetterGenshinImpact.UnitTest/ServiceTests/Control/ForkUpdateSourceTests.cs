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

    [Fact]
    public async Task NoReleaseYet_ShouldNotBeAnError()
    {
        Assert.Null(await GetAsync(HttpStatusCode.NotFound, """{"message":"Not Found"}"""));
    }

    [Fact]
    public async Task Release_ShouldReturnVersionFromTag()
    {
        Assert.Equal("0.68.0+mcp.20261213", await GetAsync(HttpStatusCode.OK, """{"tag_name":"v0.68.0+mcp.20261213"}"""));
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

    private static async Task<string?> GetAsync(HttpStatusCode status, string body)
    {
        using var httpClient = new HttpClient(new FakeHandler(status, body));
        return await ForkUpdateSource.GetLatestVersionAsync(httpClient, CancellationToken.None);
    }

    private sealed class FakeHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }
}
