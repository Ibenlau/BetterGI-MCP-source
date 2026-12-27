using BetterGenshinImpact.Core.Simulator.Extensions;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Observation;
using Vanara.PInvoke;
using static BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests.ActionTestHelper;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests;

/// <summary>曾经绕得过拦截的几种情况：单字按钮、识字拆开的文字、按键和光标</summary>
public sealed partial class ActionSafetyTests
{
    /// <summary>“是”只有一个字，点按钮的空白处也要看整个界面；旁边的“否”照常能点</summary>
    [Theory]
    [InlineData("是")]
    [InlineData("O是")] // 按钮左边的图标
    public void OneCharConfirm_ShouldCheckWholeScreen(string yes)
    {
        ScreenText[] texts = [new("本次需要60创世结晶", 380, 400, 620, 426), new("否", 440, 700, 455, 730), new(yes, 640, 700, 655, 730)];
        Assert.All(Levels, level =>
        {
            Assert.Equal("创世结晶", ClickSafety.FindBlockedWord(texts, 650, 715, level));
            Assert.Equal("创世结晶", ClickSafety.FindBlockedWord(texts, 580, 715, level));
            Assert.Null(ClickSafety.FindBlockedWord(texts, 447, 715, level));
            Assert.Null(ClickSafety.FindBlockedWord(texts, 510, 715, level));
        });
    }

    /// <summary>识字把一行切成几块时，要连起来看。点在哪一块上、点按钮两头都一样</summary>
    [Theory]
    [InlineData(AiAccessLevel.Full, "¥", "68")]
    [InlineData(AiAccessLevel.Full, "68", "元")]
    [InlineData(AiAccessLevel.Full, "创世", "结晶")]
    [InlineData(AiAccessLevel.Full, "Genesis", "Crystals", "×60")]
    [InlineData(AiAccessLevel.Partial, "购", "买")]
    public void SplitRow_ShouldBeReadAsWhole(AiAccessLevel level, params string[] pieces)
    {
        var texts = Row(600, 700, pieces);
        foreach (var piece in texts)
        {
            Assert.NotNull(ClickSafety.FindBlockedWord(texts, (piece.Left + piece.Right) / 2, 713, level));
        }

        Assert.NotNull(ClickSafety.FindBlockedWord(texts, 540, 713, level));
        // 写在确认框里
        Assert.NotNull(ClickSafety.FindBlockedWord([.. texts, new ScreenText("确认", 640, 830, 680, 856)], 660, 843, level));
    }

    /// <summary>摩拉的“拥有/需要”也会被切开，或者折成两行</summary>
    [Fact]
    public void SplitMora_ShouldBeReadAsWhole()
    {
        ScreenText ok = new("OK", 641, 832, 667, 856);
        ScreenText[][] screens =
        [
            [.. Row(473, 745, "13,451,246", "/120,000"), ok],
            [.. Row(473, 745, "13,451,246/", "120,000"), ok],
            [new("13,451,246", 473, 715, 560, 741), new("/120,000", 480, 745, 550, 771), ok]
        ];
        Assert.All(screens, texts =>
        {
            Assert.NotNull(ClickSafety.FindBlockedWord(texts, 654, 844));
            Assert.NotNull(ClickSafety.FindBlockedWord(texts, 654, 844, AiAccessLevel.Partial));
        });
    }

    /// <summary>窄的地方一个词会折成三行，点哪一行、点上面的图标都算</summary>
    [Fact]
    public void ThreeLineLabel_ShouldBeReadAsWhole()
    {
        ScreenText[] texts = [new("Pierre de", 600, 700, 700, 726), new("la", 640, 730, 660, 756), new("fatalité", 605, 760, 695, 786)];
        Assert.All(new[] { 640, 713, 743, 773 }, y => Assert.NotNull(ClickSafety.FindBlockedWord(texts, 650, y, AiAccessLevel.Full)));
    }

    /// <summary>同一行里隔开的两个页签不能连成一个词</summary>
    [Fact]
    public void SeparateTabs_ShouldNotBeJoined()
    {
        ScreenText[] texts = [new("创世", 75, 255, 125, 283), new("结晶", 150, 255, 200, 283), new("确认", 600, 700, 660, 730)];
        Assert.All(Levels, level =>
        {
            Assert.Null(ClickSafety.FindBlockedWord(texts, 630, 715, level));
            Assert.Null(ClickSafety.FindBlockedWord(texts, 100, 268, level));
        });
    }

    [Theory]
    [InlineData("68元", true)]
    [InlineData("1,220円", true)]
    [InlineData("4.99 USD", true)]
    [InlineData("EUR 4,99", true)]
    [InlineData("4,99 euros", true)]
    [InlineData("₹449", true)]
    [InlineData("提升120元素精通", false)]
    [InlineData("半径5円形範囲", false)]
    [InlineData("耐久 100/100", false)]
    [InlineData("×160", false)]
    public void RealMoneyPrice_ShouldCoverMoreCurrencies(string text, bool isBlocked)
    {
        ScreenText[] texts = [new(text, 400, 400, 600, 426), new("确认", 600, 700, 660, 730)];
        Assert.All(Levels, level => Assert.Equal(isBlocked, ClickSafety.FindBlockedWord(texts, 630, 715, level) is not null));
    }

    /// <summary>道具说明只在点“确认”时放过，而且要有单独的提交按钮：标题里写着“交付”、点的是别的，都照常拦</summary>
    [Fact]
    public void ItemDetails_ShouldOnlyBeIgnoredWhenConfirming()
    {
        ScreenText submit = new("交付", 800, 700, 860, 730), title = new("交付", 60, 30, 120, 56), confirm = new("确认", 600, 700, 660, 730);
        Assert.Null(ClickSafety.FindBlockedWord([.. ItemDetails, submit, confirm], 630, 715));
        Assert.NotNull(ClickSafety.FindBlockedWord([.. ItemDetails, title, confirm], 630, 715));
        Assert.NotNull(ClickSafety.FindBlockedWord([.. ItemDetails, submit], 750, 412));
    }

    /// <summary>窗口淡入时除了 UID 可能还认得出网络延迟，UID 也可能认错大小写，都要再认一次</summary>
    [Theory]
    [InlineData(" uid: 100000000", "45ms")]
    [InlineData("UlD：100000000", "45 ms")]
    [InlineData("·UID 100000000", "128")]
    public async Task FadingDialog_ShouldIgnoreLatency(string uid, string latency)
    {
        var game = new FakeActionGame { State = () => FakeActionGame.Scene(FrameScenes.Menu) };
        game.Texts.Clear();
        game.Texts.AddRange([new ScreenText(uid, 880, 976, 960, 990), new ScreenText(latency, 820, 976, 850, 990)]);
        game.TextsRead = () => game.Texts.Add(new ScreenText("购买", 480, 490, 520, 510));
        Assert.Equal("needs_user", (await Assert.ThrowsAsync<GameActionRejectedException>(
            () => Run(game, new GameAction { Kind = "click_ui", X = 500, Y = 500 }))).Code);
        Assert.Empty(game.Pressed);
    }

    /// <summary>弹窗出来了、界面还被认成大世界时，光标要是不在游戏上，左键会点到别的窗口</summary>
    [Theory]
    [InlineData("attack")]
    [InlineData("aim_shot")]
    public async Task LeftButton_ShouldNotReachOtherWindows(string kind)
    {
        var game = new FakeActionGame { CursorVisible = true, IsCursorOnGame = false };
        Assert.Equal("covered", (await Assert.ThrowsAsync<GameActionRejectedException>(() => Run(game, new GameAction { Kind = kind }))).Code);
        Assert.Empty(game.Pressed);
    }

    /// <summary>对话里 press 按的可能是任何键，只有交互键是往下说，不用查</summary>
    [Theory]
    [InlineData("r", true)]
    [InlineData("1", true)]
    [InlineData("f", false)]
    [InlineData("F", false)]
    public async Task PressInDialog_ShouldCheckTextUnlessInteractKey(string key, bool isBlocked)
    {
        var game = new FakeActionGame { State = () => FakeActionGame.Scene(FrameScenes.Dialog) };
        game.Texts.Add(new ScreenText("购买", 884, 922, 909, 944));
        var running = Run(game, new GameAction { Kind = "press", Key = key });
        if (isBlocked)
        {
            Assert.Equal("needs_user", (await Assert.ThrowsAsync<GameActionRejectedException>(() => running)).Code);
        }
        else
        {
            await running;
        }

        Assert.Equal(isBlocked ? [] : [User32.VK.VK_F], game.Pressed);
    }

    /// <summary>同一行里紧挨着的几块文字，每块按字数给宽度，隔两三个像素</summary>
    private static ScreenText[] Row(int left, int top, params string[] pieces) => pieces.Select(piece =>
    {
        var text = new ScreenText(piece, left, top, left + piece.Length * 10, top + 26);
        left = text.Right + 3;
        return text;
    }).ToArray();
}
