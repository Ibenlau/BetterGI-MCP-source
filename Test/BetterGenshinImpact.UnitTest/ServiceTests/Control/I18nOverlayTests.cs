using BetterGenshinImpact.Service.I18n;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Control;

/// <summary>译文齐不齐由 tools/i18n-check.mjs 查，这里只查文件有没有跟着程序走、名字对不对得上</summary>
public sealed class I18nOverlayTests
{
    private static readonly string Directory = Path.Combine(AppContext.BaseDirectory, "User", "I18n");

    [Theory]
    [InlineData("zh-Hant")]
    [InlineData("en")]
    [InlineData("ja")]
    [InlineData("ru")]
    [InlineData("it")]
    public void OwnTextsAreTranslated(string language)
    {
        var translations = I18nOverlay.Read(Path.Combine(Directory, I18nOverlay.FileName(language)));

        Assert.NotEqual("允许 MCP 操控角色", translations["允许 MCP 操控角色"]);
    }

    [Fact]
    public void MissingLanguageMeansNoOverlay()
    {
        Assert.Empty(I18nOverlay.Read(Path.Combine(Directory, I18nOverlay.FileName("xx"))));
    }
}
