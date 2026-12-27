using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Observation;
using static BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests.ActionTestHelper;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests;

/// <summary>消耗类点击的边界：提交任务道具、折行、真钱价格、摩拉的千分位、刚弹出的窗口</summary>
public sealed partial class ActionSafetyTests
{
    private static readonly AiAccessLevel[] Levels = Enum.GetValues<AiAccessLevel>();

    /// <summary>选中要提交的道具后，旁边会列出名称、类型和说明</summary>
    private static readonly ScreenText[] ItemDetails =
    [
        new("史莱姆凝液", 620, 250, 710, 278),
        new("角色与武器培养素材", 620, 290, 770, 314),
        new("史莱姆身上的黏稠液体，可用于合成", 620, 400, 880, 424),
        new("更高级的素材，也能在商店兑换。", 620, 434, 860, 458)
    ];

    /// <summary>提交任务道具的界面实际用“放入”“交付”，说明里的“合成”“兑换”“培养”不能牵连它们</summary>
    [Theory]
    [InlineData("放入")]
    [InlineData("交付")]
    [InlineData("提交")]
    [InlineData("取消")]
    [InlineData("Consegna")]
    public void Deliver_ShouldNotBeBlockedByItemDetails(string button)
    {
        ScreenText[] texts = [.. ItemDetails, new(button, 600, 700, 660, 730)];
        Assert.All(Levels, level => Assert.Null(ClickSafety.FindBlockedWord(texts, 630, 715, level)));
    }

    /// <summary>界面上有单独的“提交”“交付”按钮时，“确认”也不受道具说明牵连；没有时照旧拦</summary>
    [Theory]
    [InlineData("提交", false)]
    [InlineData("交付", false)]
    [InlineData("O 交付", false)] // 按钮左边的图标
    [InlineData("", true)]
    [InlineData("快捷放入", true)] // 强化界面也有“放入”，不能当作在提交道具
    [InlineData("提交订单", true)]
    [InlineData("待交付", true)]
    [InlineData("可以把它提交给冒险家协会", true)] // 只是说明里提到
    public void Confirm_ShouldIgnoreItemDetailsOnlyWhenDelivering(string other, bool isBlocked)
    {
        ScreenText[] texts = [.. ItemDetails, new(other, 460, 180, 540, 210), new("确认", 600, 700, 660, 730)];
        Assert.Equal(isBlocked, ClickSafety.FindBlockedWord(texts, 630, 715) is not null);
        Assert.Equal(isBlocked, ClickSafety.FindBlockedWord(texts, 630, 715, AiAccessLevel.Partial) is not null);
    }

    /// <summary>在提交道具的界面里，除了道具说明，其他文字照样拦：标题、按钮、提示句、稀缺材料、树脂和底线</summary>
    [Theory]
    [InlineData(AiAccessLevel.Partial, "强化")]
    [InlineData(AiAccessLevel.Partial, "进行强化")]
    [InlineData(AiAccessLevel.Partial, "是否把选中的道具用于强化当前的武器？")]
    [InlineData(AiAccessLevel.Partial, "将消耗以下道具，用来兑换新的奖励道具")]
    [InlineData(AiAccessLevel.Partial, "强化成功后选中的道具会全部扣除不返还", "请再看一遍，确定要继续吗")] // 提示句折成两行
    [InlineData(AiAccessLevel.Partial, "能让角色的天赋更进一步，名叫智识之冕的珍宝")]
    [InlineData(AiAccessLevel.Partial, "放了很久的脆弱树脂，打开以后就会恢复")]
    [InlineData(AiAccessLevel.Restricted, "放了很久的树脂，打开以后就会恢复精力")]
    [InlineData(AiAccessLevel.Full, "交付以后背包里的这些道具会一并被摧毁")]
    [InlineData(AiAccessLevel.Full, "拿着它就能去参加祈愿，换来想要的东西")]
    public void Deliver_ShouldStillBlockRealSpending(AiAccessLevel level, string text, string? nextLine = null)
    {
        List<ScreenText> texts = [new("交付", 460, 180, 540, 210), new(text, 400, 400, 640, 424), new("确认", 600, 700, 660, 730)];
        if (nextLine is not null)
        {
            texts.Add(new ScreenText(nextLine, 400, 434, 600, 458));
        }

        Assert.NotNull(ClickSafety.FindBlockedWord(texts, 630, 715, level));
    }

    /// <summary>词折在两行里也要认出来，点哪一行都一样。前面几条是三档都拦的底线</summary>
    [Theory]
    [InlineData("Cristaux", "primaires", AiAccessLevel.Full)]
    [InlineData("Chant des", "perles", AiAccessLevel.Full)]
    [InlineData("Destini", "intrecciati", AiAccessLevel.Full)]
    [InlineData("Genesis", "Crystals", AiAccessLevel.Full)]
    [InlineData("紡がれた", "運命", AiAccessLevel.Full)]
    [InlineData("Fragile", "Resin", AiAccessLevel.Partial)]
    [InlineData("Definizione", "dei manufatti", AiAccessLevel.Partial)]
    [InlineData("Niveau", "supérieur", AiAccessLevel.Restricted)]
    public void WrappedLabel_ShouldBeReadAsWhole(string first, string second, AiAccessLevel level)
    {
        ScreenText[] texts = [new(first, 600, 700, 700, 726), new(second, 605, 730, 695, 756)];
        Assert.NotNull(ClickSafety.FindBlockedWord(texts, 650, 713, level));
        Assert.NotNull(ClickSafety.FindBlockedWord(texts, 650, 743, level));
    }

    /// <summary>确认框的提示句会折行，词正好断开也要认出来；确认按钮自己折成两行时照样看整个界面</summary>
    [Theory]
    [InlineData("确认", null, "本次购买需要使用60创世", "结晶，是否继续？", AiAccessLevel.Full)]
    [InlineData("Confirm", null, "This will use 60 Genesis", "Crystals. Continue?", AiAccessLevel.Full)]
    [InlineData("确认", null, "是否使用160个原", "石？", AiAccessLevel.Partial)]
    [InlineData("Confirmer la", "sélection", "Démantèlement", null, AiAccessLevel.Full)]
    [InlineData("Conferma la", "selezione", "Usare 160 Primogemme?", null, AiAccessLevel.Partial)]
    public void WrappedDialog_ShouldStillBeBlocked(string button, string? buttonEnd, string prompt, string? promptEnd, AiAccessLevel level)
    {
        List<ScreenText> texts = [new(prompt, 380, 400, 620, 426), new(button, 600, 700, 700, 726)];
        if (promptEnd is not null)
        {
            texts.Add(new ScreenText(promptEnd, 380, 440, 520, 466));
        }

        if (buttonEnd is not null)
        {
            texts.Add(new ScreenText(buttonEnd, 605, 730, 695, 756));
        }

        Assert.NotNull(ClickSafety.FindBlockedWord(texts, 650, 713, level));
    }

    /// <summary>上下两项隔得远，不能连成一个词</summary>
    [Fact]
    public void SeparateLabels_ShouldNotBeJoined()
    {
        ScreenText[] texts = [new("创世", 75, 255, 125, 283), new("结晶", 75, 320, 125, 347), new("确认", 600, 700, 660, 730)];
        Assert.All(Levels, level => Assert.Null(ClickSafety.FindBlockedWord(texts, 630, 715, level)));
    }

    /// <summary>付款按钮上常常只有价格。真钱的价格三档都拦，点文字、点按钮两头、在确认框里、用按键都一样</summary>
    [Theory]
    [InlineData("¥68")]
    [InlineData("￥ 6.00")]
    [InlineData("$9.99")]
    [InlineData("US$0.99")]
    [InlineData("HK$78")]
    [InlineData("€1,09")]
    [InlineData("9,99 €")]
    public async Task RealMoneyPrice_ShouldBeBlockedAtEveryLevel(string price)
    {
        ScreenText button = new(price, 620, 700, 680, 730);
        Assert.All(Levels, level =>
        {
            Assert.NotNull(ClickSafety.FindBlockedWord([button], 650, 715, level));
            Assert.NotNull(ClickSafety.FindBlockedWord([button], 580, 715, level));
            Assert.NotNull(ClickSafety.FindBlockedWord([new ScreenText(price, 450, 400, 520, 430), new ScreenText("确认", 600, 830, 660, 860)], 630, 845, level));
            // 旁边的“取消”不受牵连
            Assert.Null(ClickSafety.FindBlockedWord([button, new ScreenText("取消", 400, 700, 450, 730)], 425, 715, level));
        });

        var game = new FakeActionGame { State = () => FakeActionGame.Scene(FrameScenes.Menu), Access = AiAccessLevel.Full };
        game.Texts.Add(button);
        Assert.Equal("needs_user", (await Assert.ThrowsAsync<GameActionRejectedException>(() => Run(game, new GameAction { Kind = "interact" }))).Code);
        Assert.Empty(game.Pressed);
    }

    /// <summary>千分位有的语言写逗号，有的写点、空格或撇号；识字也可能读成全角</summary>
    [Theory]
    [InlineData("13451246/120000", 120000)]
    [InlineData("13,451,246/120,000", 120000)]
    [InlineData("13.451.246/120.000", 120000)]
    [InlineData("13 451 246 / 120 000", 120000)]
    [InlineData("13\u00a0451\u00a0246/120\u00a0000", 120000)]
    [InlineData("13\u202f451\u202f246/120\u202f000", 120000)]
    [InlineData("13’451’246/120’000", 120000)]
    [InlineData("13，451，246／120，000", 120000)]
    [InlineData("1,000,000,500/120,000", 120000)] // 摩拉可以超过 9 位数
    [InlineData("摩拉：13451246/120000（足够）", 120000)]
    [InlineData("1000/2000 13451246/120000", 120000)] // 前面是还不够的材料
    [InlineData("13,451,246/120,000 300/6", 120000)] // 后面还有材料
    [InlineData("2000/1000 13451246/120000", 120000)] // 有几组时看最多的
    [InlineData("120000/120000", 120000)] // 刚好够
    [InlineData("20,000/20,000", 20000)]
    [InlineData("18,234/18,234", 0)] // 吃药时列出的血量，满血
    [InlineData("13.451.246/100.000", 100000)]
    [InlineData("13.451.246/20.000", 20000)]
    [InlineData("30.262/45.262", 0)] // 血量，当前值不超过上限
    [InlineData("1.234/20", 0)] // 材料
    [InlineData("12/3", 0)]
    public void Mora_ShouldBeReadWithAnySeparator(string text, int cost)
    {
        ScreenText[] texts = [new(text, 473, 745, 591, 770), new("OK", 641, 832, 667, 856)];
        Assert.Equal(cost > 0, ClickSafety.FindBlockedWord(texts, 654, 844) is not null);
        Assert.Equal(cost > 100000, ClickSafety.FindBlockedWord(texts, 654, 844, AiAccessLevel.Partial) is not null);
        Assert.Null(ClickSafety.FindBlockedWord(texts, 654, 844, AiAccessLevel.Full));
    }

    /// <summary>纪行、领奖、购买弹窗在三档下各拦到哪里</summary>
    [Theory]
    // 标题、按钮、限制、部分访问、完全访问
    [InlineData("纪行", "一键领取", false, false, false)]
    [InlineData("纪行", "解锁珍珠纪行", true, true, true)]
    [InlineData("珍珠纪行", "解锁", true, true, true)] // 按钮说不清，靠左上角的标题
    [InlineData("Gnostic Hymn", "Unlock", true, true, true)]
    [InlineData("纪行", "购买等级", true, true, false)]
    [InlineData("冒险之证", "领取", false, false, false)]
    [InlineData("商店", "购买", true, true, false)]
    public void PassAndRewards_ShouldFollowLevels(string title, string button, bool restricted, bool partial, bool full)
    {
        ScreenText[] texts = [new(title, 60, 30, 160, 60), new("原石×60", 400, 400, 470, 425), new(button, 800, 900, 900, 930)];
        Assert.Equal([restricted, partial, full], Levels.Select(level => ClickSafety.FindBlockedWord(texts, 850, 915, level) is not null));
    }

    /// <summary>背包里的小道具：说明里写着消耗类的词，也不影响装备和卸下</summary>
    [Theory]
    [InlineData("装备", "可以用来合成其他道具")]
    [InlineData("卸下", "消耗材料就能强化")]
    [InlineData("裝備", "可以用來兌換獎勵")]
    [InlineData("装備", "素材を合成できる")]
    [InlineData("Equip", "Used to craft and forge")]
    [InlineData("Équiper", "Temps de recharge : 100 s")]
    [InlineData("Equipaggia", "Tempo di ricarica: 100 s")]
    public void Gadget_ShouldBeEquippable(string button, string description)
    {
        ScreenText[] texts = [new("背包", 60, 30, 110, 55), new("小道具", 60, 62, 120, 85), new(description, 700, 400, 900, 425), new(button, 860, 905, 910, 930)];
        Assert.All(Levels, level => Assert.Null(ClickSafety.FindBlockedWord(texts, 885, 917, level)));
    }

    /// <summary>窗口刚弹出还在淡入时，画面上可能只认得出 UID，它一直都在。要再认一次，不能当成没有危险</summary>
    [Theory]
    [InlineData("attack")]
    [InlineData("interact")]
    [InlineData("click_ui")]
    public async Task FadingDialog_ShouldBeReadAgain(string kind)
    {
        var game = new FakeActionGame { CursorVisible = true };
        game.MoveCursor(500, 500);
        game.TextsRead = () => game.Texts.Add(new ScreenText("购买", 480, 490, 520, 510));
        var action = new GameAction { Kind = kind, X = kind == "click_ui" ? 500 : null, Y = kind == "click_ui" ? 500 : null };
        Assert.Equal("needs_user", (await Assert.ThrowsAsync<GameActionRejectedException>(() => Run(game, action))).Code);
        Assert.Empty(game.Pressed);
    }
}
