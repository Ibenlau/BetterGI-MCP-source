using BetterGenshinImpact.Service.I18n;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Control;

/// <summary>英文译文齐不齐由 tools/i18n-check.mjs 查，这里查文件有没有跟着程序走，和没有译文时显示什么</summary>
public sealed class I18nOverlayTests : IDisposable
{
    private const string Own = "允许 MCP 操控角色";
    private static readonly string Shipped = Path.Combine(AppContext.BaseDirectory, "User", "I18n");
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"bgi-i18n-{Guid.NewGuid():N}");

    [Theory]
    [InlineData("en")]
    [InlineData("ja")]
    [InlineData("ru")]
    [InlineData("it")]
    public void OwnTextsAreEnglish_UnlessChinese(string language)
    {
        Assert.Equal(I18nOverlay.Read(Path.Combine(Shipped, "mcp", "en.json"))[Own], I18nOverlay.Build(Shipped, language)[Own]);
    }

    /// <summary>简体是原文，繁体由上游自动转换。混进英文就错了</summary>
    [Theory]
    [InlineData("zh-Hans")]
    [InlineData("zh-Hant")]
    public void ChineseHasNoOverlay(string language)
    {
        Assert.Empty(I18nOverlay.Build(Shipped, language));
    }

    [Fact]
    public void OtherLanguages_KeepUpstream_AndIgnoreOldFiles()
    {
        Write("en.json", """{"甲":"A","乙":"B","丙":"C"}""");
        Write("ja.json", """{"甲":"あ","乙":""}""");
        Write("mcp/en.json", """{"我们的":"Ours"}""");
        // 老用户电脑上留着的
        Write("mcp/ja.json", """{"我们的":"古い訳"}""");
        Write("zh-Hant.json", """{"我们的":"舊譯文"}""");

        // 上游译了的“甲”不能被英文盖掉；空着的、没有的显示英文
        Assert.Equal(new Dictionary<string, string> { ["乙"] = "B", ["丙"] = "C", ["我们的"] = "Ours" }, I18nOverlay.Build(_directory, "ja"));
        Assert.Empty(I18nOverlay.Build(_directory, "zh-Hant"));
        // 用户自己加的语言
        Assert.Equal(4, I18nOverlay.Build(_directory, "xx").Count);
    }

    [Fact]
    public void MissingOrBrokenFiles_MeanNoOverlay()
    {
        Assert.Empty(I18nOverlay.Build(_directory, "ja"));
        Write("mcp/en.json", "{ 坏了");
        Assert.Empty(I18nOverlay.Build(_directory, "en"));
    }

    private void Write(string name, string json)
    {
        var path = Path.Combine(_directory, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, json);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, true);
        }
    }
}
