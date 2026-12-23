using BetterGenshinImpact.Core.Script.Group;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Observation;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests;

/// <summary>给 AI 的三档权限</summary>
public sealed class AiAccessTests
{
    /// <summary>领奖励的界面：每种树脂一行，名称和“使用”在同一行</summary>
    private static readonly ScreenText[] ResinRows =
    [
        new("选择使用的树脂", 420, 240, 580, 270),
        new("原粹树脂", 330, 400, 420, 425), new("使用", 640, 400, 680, 425),
        new("浓缩树脂", 330, 480, 420, 505), new("使用", 640, 480, 680, 505),
        new("脆弱树脂", 330, 560, 420, 585), new("使用", 640, 560, 680, 585),
        new("须臾树脂", 330, 640, 420, 665), new("使用", 640, 640, 680, 665)
    ];

    /// <summary>部分访问只放开会自己恢复的树脂，用一个少一个的仍然拦</summary>
    [Theory]
    [InlineData(412, false)]
    [InlineData(492, false)]
    [InlineData(572, true)]
    [InlineData(652, true)]
    public void Partial_ShouldAllowOnlyDailyResin(int y, bool isBlocked)
    {
        Assert.Equal(isBlocked, ClickSafety.FindBlockedWord(ResinRows, 660, y, AiAccessLevel.Partial) is not null);
        Assert.NotNull(ClickSafety.FindBlockedWord(ResinRows, 660, y));
    }

    /// <summary>背包里的“使用”说明不了用的是哪种树脂</summary>
    [Fact]
    public void Partial_ShouldBlockUseWithoutResinName()
    {
        ScreenText[] bag = [new("原粹树脂", 700, 200, 800, 230), new("使用", 850, 900, 900, 930)];
        Assert.NotNull(ClickSafety.FindBlockedWord(bag, 875, 915, AiAccessLevel.Partial));
    }

    [Theory]
    [InlineData("合成")]
    [InlineData("锻造")]
    [InlineData("突破")]
    [InlineData("升级")]
    [InlineData("鍛造")]
    [InlineData("アップグレード")]
    [InlineData("Craft")]
    [InlineData("Ascend")]
    [InlineData("Forger")]
    [InlineData("Forgia")]
    public void Partial_ShouldAllowDailySpending(string button)
    {
        ScreenText[] texts = [new(button, 600, 700, 700, 730)];
        Assert.NotNull(ClickSafety.FindBlockedWord(texts, 650, 715));
        Assert.Null(ClickSafety.FindBlockedWord(texts, 650, 715, AiAccessLevel.Partial));
    }

    [Theory]
    [InlineData("祈愿")]
    [InlineData("购买")]
    [InlineData("兑换")]
    [InlineData("强化")]
    [InlineData("精炼")]
    [InlineData("分解")]
    [InlineData("命之座")]
    [InlineData("原石")]
    [InlineData("脆弱树脂")]
    [InlineData("Wish")]
    [InlineData("Enhance")]
    [InlineData("Fragile Resin")]
    [InlineData("Migliora")] // 意大利语的精炼
    [InlineData("Miglioramento")]
    public void Partial_ShouldStillBlockTheRest(string button)
    {
        Assert.NotNull(ClickSafety.FindBlockedWord([new ScreenText(button, 600, 700, 700, 730)], 650, 715, AiAccessLevel.Partial));
    }

    /// <summary>放开的日常词里不能混进底线；底线在每一档都拦，前两档还要拦稀缺材料</summary>
    [Fact]
    public void Levels_ShouldAllKeepHardFloor()
    {
        string[] floor = [.. ClickSafetyWords.HardFloorCjk, .. ClickSafetyWords.HardFloorLatin];
        Assert.Empty(floor.Intersect([.. ClickSafetyWords.DailyCjk, .. ClickSafetyWords.DailyLatin]));
        Assert.All(floor, word => Assert.All(Enum.GetValues<AiAccessLevel>(), level => Assert.NotNull(Find(word, level))));
        Assert.All(ClickSafetyWords.ScarceMaterials, word =>
        {
            Assert.NotNull(Find(word, AiAccessLevel.Restricted));
            Assert.NotNull(Find(word, AiAccessLevel.Partial));
            Assert.Null(Find(word, AiAccessLevel.Full));
        });

        static string? Find(string word, AiAccessLevel level) => ClickSafety.FindBlockedWord([new ScreenText(word, 600, 700, 700, 730)], 650, 715, level);
    }

    /// <summary>完全访问放开养成和游戏内购买，确认框里写着底线的照样拦</summary>
    [Theory]
    [InlineData("强化", false)]
    [InlineData("精炼", false)]
    [InlineData("购买", false)]
    [InlineData("脆弱树脂", false)]
    [InlineData("Refine", false)]
    [InlineData("创世结晶", true)]
    [InlineData("天空纪行", true)]
    [InlineData("Genesis Crystals", true)]
    [InlineData("Supprimer", true)]
    [InlineData("Desideri", true)]
    [InlineData("アカウント", true)]
    public void Full_ShouldBlockOnlyHardFloor(string text, bool isBlocked)
    {
        ScreenText[] dialog = [new(text, 400, 400, 600, 430), new("确认", 600, 830, 660, 860), new("13451246/450000", 473, 745, 591, 770)];
        Assert.Equal(isBlocked, ClickSafety.FindBlockedWord(dialog, 500, 415, AiAccessLevel.Full) is not null);
        Assert.Equal(isBlocked, ClickSafety.FindBlockedWord(dialog, 630, 845, AiAccessLevel.Full) is not null);
    }

    /// <summary>确认框里写着稀缺材料的，部分访问也要拦。写法取自各语言的游戏数据</summary>
    [Theory]
    [InlineData("智识之冕×1")]
    [InlineData("北陸單手劍原胚")]
    [InlineData("知恵の冠")]
    [InlineData("中央大陸片手剣の原型")]
    [InlineData("Midlander Sword Billet")]
    [InlineData("Base d'épée à deux mains du nord")]
    [InlineData("Polvere dell'illuminazione")]
    public void Partial_ShouldBlockScarceMaterials(string material)
    {
        ScreenText[] dialog = [new(material, 400, 400, 600, 430), new("确认", 600, 830, 660, 860)];
        Assert.NotNull(ClickSafety.FindBlockedWord(dialog, 630, 845, AiAccessLevel.Partial));
    }

    /// <summary>天赋升级要花摩拉，部分访问里 10 万以内能确认，再多就拦；确认框里写着购买的照样拦</summary>
    [Fact]
    public void Partial_ShouldAllowSmallMoraButNotPurchase()
    {
        ScreenText ok = new("确认", 600, 830, 660, 860), mora = new("13451246/100000", 473, 745, 591, 770);
        Assert.NotNull(ClickSafety.FindBlockedWord([ok, new ScreenText("13,451,246/120,000", 473, 745, 591, 770)], 630, 845, AiAccessLevel.Partial));
        Assert.Equal("摩拉", ClickSafety.FindBlockedWord([ok, mora], 630, 845));
        Assert.Null(ClickSafety.FindBlockedWord([ok, mora], 630, 845, AiAccessLevel.Partial));
        Assert.NotNull(ClickSafety.FindBlockedWord([ok, mora, new ScreenText("是否购买", 450, 400, 550, 430)], 630, 845, AiAccessLevel.Partial));
    }

    /// <summary>新装的从限制开始；部分访问会记住，完全访问只在这次运行有效</summary>
    [Fact]
    public void Level_ShouldForgetFullAccess()
    {
        var store = new FakeStore();
        var access = new AiAccess(store, "没有这个文件");
        Assert.True(access.IsRestricted);
        Assert.False(access.NeedsChoice);

        Assert.True(access.Choose(AiAccessLevel.Partial));
        Assert.True(access.Choose(AiAccessLevel.Full));
        Assert.True(access.IsFull);
        Assert.Equal(AiAccessLevel.Partial, new AiAccess(store, "没有这个文件").Level);

        // 直接改存储也换不成完全访问
        store.Level = AiAccessLevel.Full;
        Assert.Equal(AiAccessLevel.Restricted, new AiAccess(store, "没有这个文件").Level);
    }

    /// <summary>升级后就想留在限制：选一次原来的档位，提醒就不再出现，重启后也不出现</summary>
    [Fact]
    public void KeepRestricted_ShouldDismissReminder()
    {
        var path = Path.Combine(Path.GetTempPath(), $"BetterGI.UnitTest.{Guid.NewGuid():N}.json");
        File.WriteAllText(path, "{\"fullAccess\":true}");
        try
        {
            var store = new FakeStore();
            var access = new AiAccess(store, path);
            var changes = new List<string?>();
            access.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
            access.Choose(access.Level);
            Assert.Contains(nameof(AiAccess.NeedsChoice), changes);
            Assert.False(access.NeedsChoice);
            Assert.False(new AiAccess(store, path).NeedsChoice);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>旧文件谁都能写，只用来提醒，不能换档</summary>
    [Theory]
    [InlineData("{\"fullAccess\":true}", true)]
    [InlineData("{\"fullAccess\":\"true\"}", false)]
    [InlineData("[true]", false)]
    [InlineData("{坏的", false)]
    public void OldFile_ShouldOnlyRemind(string text, bool reminds)
    {
        var path = Path.Combine(Path.GetTempPath(), $"BetterGI.UnitTest.{Guid.NewGuid():N}.json");
        File.WriteAllText(path, text);
        try
        {
            var store = new FakeStore();
            var access = new AiAccess(store, path);
            Assert.True(access.IsRestricted);
            Assert.Equal(reminds, access.NeedsChoice);

            access.Choose(AiAccessLevel.Restricted);
            Assert.False(access.NeedsChoice);
            Assert.False(new AiAccess(store, path).NeedsChoice);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>存不下来时这次运行照样有效；读不出来时从最严的一档开始</summary>
    [Fact]
    public void BrokenStore_ShouldFallBackToRestricted()
    {
        var access = new AiAccess(new FakeStore { Level = AiAccessLevel.Partial, IsBroken = true }, "没有这个文件");
        Assert.True(access.IsRestricted);
        Assert.False(access.Choose(AiAccessLevel.Partial));
        Assert.True(access.IsPartial);
    }

    /// <summary>带命令的配置组：默认不让 AI 启动，打开后记住；完全访问也不会顺带打开</summary>
    [Fact]
    public void Commands_ShouldNeedTheirOwnSwitch()
    {
        var store = new FakeStore();
        var access = new AiAccess(store, "没有这个文件");
        var command = ScriptGroupProject.BuildShellProject("echo 1");
        ScriptGroupProject[] projects = [ScriptGroupProject.BuildPathingProject("a.json", ""), command];
        Assert.Same(command, access.FindBlockedCommand(projects));

        access.Choose(AiAccessLevel.Full);
        Assert.Same(command, access.FindBlockedCommand(projects));

        Assert.True(access.SetAllowsCommands(true));
        Assert.Null(access.FindBlockedCommand(projects));
        Assert.True(new AiAccess(store, "没有这个文件").AllowsCommands);

        Assert.True(access.SetAllowsCommands(false));
        Assert.Same(command, access.FindBlockedCommand(projects));
        Assert.False(new AiAccess(store, "没有这个文件").AllowsCommands);
    }

    /// <summary>没有命令，或命令项停用着的配置组照常启动</summary>
    [Fact]
    public void GroupsWithoutCommands_ShouldNotBeBlocked()
    {
        var access = new AiAccess(new FakeStore(), "没有这个文件");
        var disabled = ScriptGroupProject.BuildShellProject("echo 1");
        disabled.Status = "Disabled";
        Assert.Null(access.FindBlockedCommand([]));
        Assert.Null(access.FindBlockedCommand([ScriptGroupProject.BuildKeyMouseProject("a.json"), disabled]));
    }

    /// <summary>读不出来时当作没有允许</summary>
    [Fact]
    public void BrokenStore_ShouldNotAllowCommands()
    {
        var access = new AiAccess(new FakeStore { AllowsCommands = true, IsBroken = true }, "没有这个文件");
        Assert.False(access.AllowsCommands);
        Assert.False(access.SetAllowsCommands(true));
        Assert.True(access.AllowsCommands);
    }

    private sealed class FakeStore : IAiAccessStore
    {
        public AiAccessLevel? Level { get; set; }

        public bool AllowsCommands { get; set; }

        public bool IsBroken { get; init; }

        public AiAccessLevel? ReadLevel() => Check(Level);

        public void WriteLevel(AiAccessLevel level) => Level = Check(level);

        public bool ReadAllowsCommands() => Check(AllowsCommands);

        public void WriteAllowsCommands(bool isAllowed) => AllowsCommands = Check(isAllowed);

        private T Check<T>(T value) => IsBroken ? throw new UnauthorizedAccessException() : value;
    }
}
