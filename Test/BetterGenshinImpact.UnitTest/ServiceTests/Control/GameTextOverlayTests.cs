using BetterGenshinImpact.GameTask.I18n;
using BetterGenshinImpact.Service.I18n;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Control;

/// <summary>补官方漏掉的游戏识别文字：官方有的一律用官方的</summary>
public class GameTextOverlayTests
{
    [Theory]
    [InlineData("en", GameTextKeys.Domain.QuickSetup, "Quick Setup")]
    [InlineData("it", GameTextKeys.Resin.Original, "Resina primordiale")]
    [InlineData("it", GameTextKeys.Map.Area.Snezhnaya, "Snezhnaya")]
    [InlineData("fr", GameTextKeys.Common.Revive, null)] // 没有补充文件的语言照旧
    public void Get_ShouldFillWhatOfficialTableLacks(string language, string key, string? expected)
    {
        var official = GameTextService.Instance.TryGet(key, language, out var value) ? value : null;

        Assert.Equal(expected ?? official, GameTextService.Instance.Get(key, language));
        Assert.True(expected is null || official is null, "官方已经补上了，把我们这一条删掉");
    }

    /// <summary>官方补上以后，我们那一条就没有用了，要删</summary>
    [Theory]
    [InlineData("en", 5)]
    [InlineData("it", 7)]
    public void Overlay_ShouldOnlyContainWhatOfficialLacks(string language, int count)
    {
        var overlay = I18nOverlay.Read(Path.Combine(GameTextOverlay.Folder, $"{language}.json"));

        Assert.Equal(count, overlay.Count);
        Assert.All(overlay, x => Assert.False(GameTextService.Instance.TryGet(x.Key, language, out _), $"官方已经有 {x.Key}"));
        Assert.All(overlay, x => Assert.True(GameTextService.Instance.TryGet(x.Key, GameTextService.BaseLanguage, out _), $"没有 {x.Key} 这个名称"));
    }
}
