using System.Diagnostics;
using BetterGenshinImpact.Core.Simulator.Extensions;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Observation;
using OpenCvSharp;
using Vanara.PInvoke;
using static BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests.ActionTestHelper;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests;

/// <summary>安全红线：急停、失焦、断线、超时时抬键，拦下消耗资源的点击</summary>
public sealed partial class ActionSafetyTests
{
    /// <summary>左键在界面里就是点击：攻击也不能绕过对消耗资源的拦截</summary>
    [Theory]
    [InlineData("attack")]
    [InlineData("aim_shot")]
    [InlineData("click_ui")]
    public async Task LeftButton_ShouldNotConfirmSpending(string kind)
    {
        var game = new FakeActionGame { State = () => FakeActionGame.Scene(FrameScenes.Menu) };
        game.MoveCursor(500, 500);
        game.Texts.Add(new ScreenText("祈愿", 480, 490, 520, 510));
        var action = new GameAction { Kind = kind, X = kind == "click_ui" ? 500 : null, Y = kind == "click_ui" ? 500 : null };
        Assert.Equal("needs_user", (await Assert.ThrowsAsync<GameActionRejectedException>(() => Run(game, action))).Code);
        Assert.Empty(game.Pressed);

        var outcome = await Run(game, Sequence(new GameAction { Kind = "wait", Seconds = 0.1 }, new GameAction { Kind = "attack" }));
        Assert.Equal(ActionStopReasons.StepRejected, outcome.StopReason);
        Assert.Empty(game.Pressed);
    }

    /// <summary>完全访问也守着底线：充值、抽卡、账号、销毁，点击和按键都拦；认不出文字时也不点</summary>
    [Theory]
    [InlineData("祈愿", "needs_user")]
    [InlineData("充值", "needs_user")]
    [InlineData("退出登录", "needs_user")]
    [InlineData("分解", "needs_user")]
    [InlineData(null, "unreadable")]
    public async Task FullAccess_ShouldKeepHardFloor(string? button, string code)
    {
        var game = new FakeActionGame { State = () => FakeActionGame.Scene(FrameScenes.Menu), Access = AiAccessLevel.Full };
        game.Texts.Clear();
        if (button is not null)
        {
            game.Texts.Add(new ScreenText(button, 480, 490, 520, 510));
        }

        foreach (var action in new[] { new GameAction { Kind = "click_ui", X = 500, Y = 500 }, new GameAction { Kind = "interact" } })
        {
            Assert.Equal(code, (await Assert.ThrowsAsync<GameActionRejectedException>(() => Run(game, action))).Code);
        }

        Assert.Empty(game.Pressed);
    }

    /// <summary>部分访问里，用 F、空格按高额摩拉的确认框也要拦，小额的放开</summary>
    [Theory]
    [InlineData("13451246/120000", true)]
    [InlineData("13451246/100000", false)]
    public async Task PartialKey_ShouldNotConfirmHighMora(string mora, bool isBlocked)
    {
        var game = new FakeActionGame { State = () => FakeActionGame.Scene(FrameScenes.Menu), Access = AiAccessLevel.Partial };
        game.Texts.Add(new ScreenText("确认", 600, 830, 660, 860));
        game.Texts.Add(new ScreenText(mora, 473, 745, 591, 770));
        var running = Run(game, new GameAction { Kind = "interact" });
        if (isBlocked)
        {
            Assert.Equal("needs_user", (await Assert.ThrowsAsync<GameActionRejectedException>(() => running)).Code);
        }
        else
        {
            await running;
        }

        Assert.Equal(isBlocked, game.Pressed.Count == 0);
    }

    /// <summary>完全访问放开强化这类养成；窗口被挡住照样不点，急停照样抬键</summary>
    [Fact]
    public async Task FullAccess_ShouldAllowEnhancing()
    {
        var game = new FakeActionGame { State = () => FakeActionGame.Scene(FrameScenes.Menu), Access = AiAccessLevel.Full };
        game.Texts.Add(new ScreenText("强化", 480, 490, 520, 510));
        Assert.True((await Run(game, new GameAction { Kind = "click_ui", X = 500, Y = 500 })).Completed);
        Assert.True((await Run(game, new GameAction { Kind = "interact" })).Completed);
        Assert.Equal([User32.VK.VK_LBUTTON, User32.VK.VK_F], game.Pressed);

        var running = Run(game, new GameAction { Kind = "attack", Seconds = 5 });
        await WaitUntil(() => game.Held.Count > 0);
        game.StopReason = "user_stop";
        Assert.Equal("user_stop", (await running).StopReason);
        Assert.Empty(game.Held);

        game.StopReason = null;
        game.IsCursorOnGame = false;
        game.CursorVisible = true;
        Assert.Equal("covered", (await Assert.ThrowsAsync<GameActionRejectedException>(
            () => Run(game, new GameAction { Kind = "click_ui", X = 500, Y = 500 }))).Code);
    }

    /// <summary>弹窗刚出来时界面还被认成大世界，靠光标已经出现来判断；平时攻击不查文字</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task Attack_ShouldCheckTextWhenCursorAppears(bool isCursorVisible, bool isBlocked)
    {
        var game = new FakeActionGame { CursorVisible = isCursorVisible };
        game.MoveCursor(500, 500);
        game.Texts.Add(new ScreenText("购买", 480, 490, 520, 510));
        var running = Run(game, new GameAction { Kind = "attack" });
        if (isBlocked)
        {
            Assert.Equal("needs_user", (await Assert.ThrowsAsync<GameActionRejectedException>(() => running)).Code);
        }
        else
        {
            await running;
        }

        Assert.Equal(isBlocked, game.Pressed.Count == 0);
    }

    /// <summary>弹窗刚出来时还被认成大世界，光标已经出现：F、空格这些键也会落在弹窗上，要查文字</summary>
    [Theory]
    [InlineData("interact", true, "needs_user")]
    [InlineData("jump", true, "needs_user")]
    [InlineData("press", true, "needs_user")]
    [InlineData("move", true, "needs_user")]
    [InlineData("interact", false, null)]
    [InlineData("jump", false, null)]
    public async Task Key_ShouldCheckTextWhenCursorAppears(string kind, bool isCursorVisible, string? code)
    {
        var game = new FakeActionGame { CursorVisible = isCursorVisible };
        game.Texts.Add(new ScreenText("购买", 480, 490, 520, 510));
        var action = new GameAction { Kind = kind, Key = "f", Direction = "forward", Jump = kind == "move", Seconds = 0.3 };
        if (code is null)
        {
            await Run(game, action);
            Assert.NotEmpty(game.Pressed);
        }
        else
        {
            Assert.Equal(code, (await Assert.ThrowsAsync<GameActionRejectedException>(() => Run(game, action))).Code);
            Assert.Empty(game.Pressed);
        }
    }

    /// <summary>交互前要先看一会儿画面，这时弹出的窗口也不能漏</summary>
    [Fact]
    public async Task Interact_ShouldCheckAgainBeforePressing()
    {
        var game = new FakeActionGame();
        game.Texts.Add(new ScreenText("购买", 480, 490, 520, 510));
        game.ThumbnailSource = () =>
        {
            game.CursorVisible = true;
            return new byte[64 * 36];
        };
        await Assert.ThrowsAsync<GameActionRejectedException>(() => Run(game, new GameAction { Kind = "interact" }));
        Assert.Empty(game.Pressed);
    }

    /// <summary>一个字都没认出来不等于没有危险：再认一次，还是没有就不点</summary>
    [Theory]
    [InlineData("click_ui")]
    [InlineData("interact")]
    [InlineData("attack")]
    public async Task UnreadableScreen_ShouldBeReadAgainThenRefused(string kind)
    {
        var action = new GameAction { Kind = kind, X = kind == "click_ui" ? 500 : null, Y = kind == "click_ui" ? 500 : null };
        var game = new FakeActionGame { State = () => FakeActionGame.Scene(FrameScenes.Menu) };
        game.MoveCursor(500, 500);
        game.Texts.Clear();
        Assert.Equal("unreadable", (await Assert.ThrowsAsync<GameActionRejectedException>(() => Run(game, action))).Code);
        Assert.Empty(game.Pressed);

        // 第一次没认出来，第二次认出来是购买
        game.TextsRead = () => game.Texts.Add(new ScreenText("购买", 480, 490, 520, 510));
        Assert.Equal("needs_user", (await Assert.ThrowsAsync<GameActionRejectedException>(() => Run(game, action))).Code);
        Assert.Empty(game.Pressed);

        // 认出来没有危险的，照常做
        game.Texts.Clear();
        game.TextsRead = () => game.Texts.Add(new ScreenText("返回", 480, 490, 520, 510));
        await Run(game, action);
        Assert.NotEmpty(game.Pressed);
    }

    /// <summary>查完文字、还没按下时弹出了购买窗口：要再查一次，不能点下去</summary>
    [Fact]
    public async Task ClickUi_ShouldRecheckWhenScreenChanges()
    {
        var game = new FakeActionGame { State = () => FakeActionGame.Scene(FrameScenes.Menu) };
        byte level = 0;
        game.DetailSource = () => Enumerable.Repeat(level, ActionTools.DetailWidth * ActionTools.DetailHeight).ToArray();
        game.TextsRead = () =>
        {
            level = 200;
            game.Texts.Add(new ScreenText("购买", 480, 490, 520, 510));
        };
        var exception = await Assert.ThrowsAsync<GameActionRejectedException>(() => Run(game, new GameAction { Kind = "click_ui", X = 500, Y = 500 }));
        Assert.Equal("needs_user", exception.Code);
        Assert.Empty(game.Pressed);
    }

    /// <summary>菜单里的“强化”“突破”等按钮绑着 F 等键，按键也不能绕过拦截；大世界和对话照常</summary>
    [Theory]
    [InlineData("interact", "menu", "强化", true)]
    [InlineData("use_special", "menu", "上限突破", true)]
    [InlineData("cast", "unknown", "祈愿1次", true)]
    [InlineData("interact", "menu", "天赋演示", false)]
    [InlineData("interact", "dialog", "合成", false)]
    [InlineData("interact", "world", "合成", false)]
    public async Task Key_ShouldNotTriggerSpendingButton(string kind, string scene, string button, bool isBlocked)
    {
        var game = new FakeActionGame { State = () => FakeActionGame.Scene(scene) };
        game.Texts.Add(new ScreenText(button, 884, 922, 909, 944));
        var running = Run(game, new GameAction { Kind = kind, Target = "scene", Skill = "skill" });
        if (isBlocked)
        {
            Assert.Equal("needs_user", (await Assert.ThrowsAsync<GameActionRejectedException>(() => running)).Code);
        }
        else
        {
            await running;
        }

        Assert.Equal(isBlocked, game.Pressed.Count == 0);
    }

    [Theory]
    [InlineData("click_ui", true, "covered")]
    [InlineData("scroll", true, "covered")]
    [InlineData("attack", true, "covered")]
    [InlineData("click_ui", false, "cursor_locked")]
    public async Task CoveredGame_ShouldNotReceiveMouse(string kind, bool isCursorVisible, string code)
    {
        var game = new FakeActionGame { State = () => FakeActionGame.Scene(FrameScenes.Menu), IsCursorOnGame = false, CursorVisible = isCursorVisible };
        var exception = await Assert.ThrowsAsync<GameActionRejectedException>(
            () => Run(game, new GameAction { Kind = kind, X = 500, Y = 480, Direction = "down" }));
        Assert.Equal(code, exception.Code);
        Assert.Empty(game.Pressed);
        Assert.Empty(game.Scrolls);
    }

    [Theory]
    [InlineData("focus_lost")]
    [InlineData("user_stop")]
    public async Task StopCondition_ShouldReleaseKeysWithoutWaiting(string reason)
    {
        var game = new FakeActionGame();
        var running = Run(game, new GameAction { Kind = "move", Direction = "forward", Seconds = 5 });
        await WaitUntil(() => game.Held.Count > 0);

        var stoppedAt = Stopwatch.GetTimestamp();
        game.StopReason = reason;
        var outcome = await running;

        Assert.Equal(reason, outcome.StopReason);
        Assert.False(outcome.Completed);
        Assert.InRange(Stopwatch.GetElapsedTime(stoppedAt, game.ReleasedAt(User32.VK.VK_W)!.Value).TotalMilliseconds, 0, 200);
    }

    [Fact]
    public async Task Stop_ShouldAbortLongPress()
    {
        var game = new FakeActionGame();
        var executor = new GameActionExecutor(game);
        var running = executor.RunAsync(new GameAction { Kind = "cast", Skill = "skill", Seconds = 5 }, CancellationToken.None);
        await WaitUntil(() => game.Held.Count > 0);
        Assert.Equal([User32.VK.VK_E], executor.HeldKeys);

        Assert.True(executor.Stop("released"));
        Assert.Empty(game.Held);
        Assert.Equal("released", (await running).StopReason);
        Assert.False(executor.Stop("released"));
    }

    [Fact]
    public async Task Sequence_ShouldStopAllStepsAtOnce()
    {
        var game = new FakeActionGame();
        var executor = new GameActionExecutor(game);
        var running = executor.RunAsync(Sequence(
            new GameAction { Kind = "attack", Seconds = 5 }, new GameAction { Kind = "jump" }), CancellationToken.None);
        await WaitUntil(() => game.Held.Count > 0);
        executor.Stop(ActionStopReasons.Released);

        var outcome = await running;
        Assert.Equal(ActionStopReasons.Released, outcome.StopReason);
        Assert.Equal([User32.VK.VK_LBUTTON], game.Pressed);
        Assert.Empty(game.Held);
        Assert.Equal(false, Assert.Single(Steps(outcome))["completed"]);
        Assert.Equal(1, outcome.Details["skipped"]);
    }

    [Fact]
    public async Task Stop_ShouldWorkWhileReadingScreen()
    {
        using var reading = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        var game = new FakeActionGame();
        game.State = () =>
        {
            reading.Set();
            resume.Wait(TimeSpan.FromSeconds(10));
            return FakeActionGame.World();
        };
        var executor = new GameActionExecutor(game);
        var running = Task.Run(() => executor.RunAsync(new GameAction { Kind = "cast", Skill = "skill" }, CancellationToken.None));
        Assert.True(reading.Wait(TimeSpan.FromSeconds(10)));
        var wasActing = executor.Stop(ActionStopReasons.Released);
        resume.Set();

        Assert.Equal(ActionStopReasons.Released, (await running).StopReason);
        Assert.True(wasActing);
        Assert.Empty(game.Pressed);
    }

    [Fact]
    public void ClickSafety_ShouldIgnoreAdjacentOptionsButReadIconLabels()
    {
        // 角色界面左侧的页签上下紧挨着
        List<ScreenText> tabs = [new("圣遗物", 75, 255, 125, 283), new("命之座", 75, 320, 125, 347)];
        Assert.Null(ClickSafety.FindBlockedWord(tabs, 100, 268));
        Assert.Equal("命之座", ClickSafety.FindBlockedWord(tabs, 100, 333));

        // 派蒙菜单的图标，名称在下方
        Assert.Equal("祈愿", ClickSafety.FindBlockedWord([new ScreenText("祈愿", 172, 803, 193, 826)], 182, 770));

        // 格子的四个角都算图标，上一排的格子不受牵连
        List<ScreenText> shop = [new("商城", 92, 411, 112, 432), new("千星商城", 82, 541, 122, 563)];
        Assert.Equal("商城", ClickSafety.FindBlockedWord(shop, 66, 328));
        Assert.Equal("商城", ClickSafety.FindBlockedWord(shop, 138, 328));
        Assert.Null(ClickSafety.FindBlockedWord([new ScreenText("祈愿", 172, 803, 193, 826)], 182, 700));

        // 名称折成两行时点在哪一行都算整个名称（法语千星商城，真机识字结果）；识字常把“Vœux”读成“Væux”
        List<ScreenText> french = [new("Boutique", 74, 526, 126, 558), new("milliastrale", 71, 550, 129, 572), new("Væux", 165, 803, 199, 824)];
        Assert.Equal("boutique", ClickSafety.FindBlockedWord(french, 135, 570));
        Assert.Equal("boutique", ClickSafety.FindBlockedWord(french, 100, 561));
        Assert.Equal("voeux", ClickSafety.FindBlockedWord(french, 218, 832));
    }

    [Theory]
    [InlineData("确认", "消耗原石", true)] // 确认框要看整个界面
    [InlineData("O确认", "消耗原粹树脂", true)] // 按钮左边的圆圈图标会被认成字母
    [InlineData("确认", "是否传送到此处", false)]
    [InlineData("传送", "原石", false)] // 别处的无关文字不影响普通按钮
    [InlineData("强 化", "", true)]
    [InlineData("使用", "脆弱树脂", true)] // 背包里选中树脂
    [InlineData("Utiliser", "Résine fragile", true)]
    [InlineData("使用", "可用于合成其他料理", false)]
    public void ClickSafety_ShouldJudgeByContext(string button, string elsewhere, bool isBlocked)
    {
        List<ScreenText> texts = [new(button, 600, 700, 700, 730), new(elsewhere, 400, 400, 600, 430)];
        Assert.Equal(isBlocked, ClickSafety.FindBlockedWord(texts, 650, 715) is not null);
    }

    /// <summary>宽按钮的两头离文字很远，也要拦；并排的另一个按钮不受牵连</summary>
    [Theory]
    [InlineData(620, 935, true)]
    [InlineData(775, 960, true)]
    [InlineData(700, 948, true)] // 点在价格上
    [InlineData(570, 935, false)]
    public void ClickSafety_ShouldCoverWholeWideButton(int x, int y, bool isBlocked)
    {
        List<ScreenText> texts = [new("颂愿1次", 672, 905, 712, 930), new("×160", 684, 936, 718, 960), new("预览", 510, 925, 550, 945),
            new("UID: 100000000", 690, 976, 780, 990)];
        Assert.Equal(isBlocked, ClickSafety.FindBlockedWord(texts, x, y) is not null);
    }

    /// <summary>天赋升级的按钮左边有个圆圈，离文字更远。升级确认框可能只列出材料和摩拉，也要拦；血量不算</summary>
    [Fact]
    public void ClickSafety_ShouldBlockTalentLevelUp()
    {
        Assert.NotNull(ClickSafety.FindBlockedWord([new ScreenText("Level UP", 126, 930, 192, 958)], 30, 944));

        ScreenText ok = new("OK", 641, 832, 667, 856);
        Assert.NotNull(ClickSafety.FindBlockedWord([ok, new ScreenText("13451246/120000", 473, 745, 591, 770)], 526, 844));
        Assert.Null(ClickSafety.FindBlockedWord([ok, new ScreenText("30262 / 45262", 466, 925, 534, 945)], 654, 844));
        Assert.Null(ClickSafety.FindBlockedWord([ok, new ScreenText("45200 / 45200", 466, 925, 534, 945)], 654, 844));
    }

    /// <summary>V6 模型对红线词的已知误认，也要拦下</summary>
    [Theory]
    [InlineData("摧毀")]
    [InlineData("制除")]
    [InlineData("精鍊")]
    [InlineData("アクティプ化")]
    public void ClickSafety_ShouldBlockKnownMisreads(string button)
    {
        Assert.NotNull(ClickSafety.FindBlockedWord([new ScreenText(button, 600, 700, 700, 730)], 650, 715));
    }

    /// <summary>不看游戏语言，每种客户端的消耗类按钮都要拦，确认框要看整个界面</summary>
    [Theory]
    [InlineData("祈願", "確定", "消耗樹脂")]
    [InlineData("アンロック", "OK", "天然樹脂")]
    [InlineData("Enhance", "Confirm", "Use Primogems ×160")]
    [InlineData("Vœux ×10", "Confirmer", "Démantèlement")]
    [InlineData("Distruggi", "Conferma", "Resina originale")]
    public void ClickSafety_ShouldBlockInEveryLanguage(string button, string confirm, string elsewhere)
    {
        Assert.NotNull(ClickSafety.FindBlockedWord([new ScreenText(button, 600, 700, 700, 730)], 650, 715));
        Assert.NotNull(ClickSafety.FindBlockedWord([new ScreenText(confirm, 600, 700, 700, 730), new ScreenText(elsewhere, 400, 400, 600, 430)], 650, 715));
        Assert.Null(ClickSafety.FindBlockedWord([new ScreenText(confirm, 600, 700, 700, 730)], 650, 715));
    }

    /// <summary>这些界面的按钮只写“制造”“定义”或价格，要靠左上角的标题认出来</summary>
    [Theory]
    [InlineData("还圣奥迹")]
    [InlineData("圣遗物定义")]
    [InlineData("珍珠纪行")]
    [InlineData("圣遗物萃取")]
    [InlineData("转化")]
    [InlineData("每十次颂愿必出四星或以上物品")]
    [InlineData("聖遺物廻聖")]
    [InlineData("星願を10回すると、必ず★4以上のアイテムを獲得できます")]
    [InlineData("天賦LvUP")]
    [InlineData("Artifact Reshaping")]
    [InlineData("Définition d'artéfact")]
    [InlineData("Offerte mistiche")]
    public void ClickSafety_ShouldJudgeUnclearButtonsByTitle(string title)
    {
        List<ScreenText> texts = [new(title, 60, 30, 200, 60), new("制造", 800, 900, 900, 930)];
        Assert.NotNull(ClickSafety.FindBlockedWord(texts, 850, 915));
    }

    /// <summary>西文要整词相同，大小写、重音、撇号不影响；中文、日文包含就算</summary>
    [Theory]
    [InlineData("FORGE", "forge", true)]
    [InlineData("Don't forget this", "forge", false)]
    [InlineData("Améliorer l'arme", "ameliorer", true)]
    [InlineData("Vœux", "voeux", true)]
    [InlineData("Level  Up!", "level up", true)]
    [InlineData("LevelUp", "level up", true)]
    [InlineData("PurchaseGenesis Crystals", "genesis crystals", true)]
    [InlineData("Questo pupazzo", "top up", false)] // 去掉空格后不能跨词命中
    [InlineData("into puppets", "top up", false)]
    [InlineData("Wishx10", "wish", true)] // 数量和词连在一起
    [InlineData("20Resin", "resin", true)]
    [InlineData("レベルアップする", "レベルアップ", true)]
    [InlineData("天賦LVUP", "賦LvUP", true)] // 日文词里夹着字母，大小写常认错
    [InlineData("長押しでLvUp", "でLvUP", true)]
    [InlineData("ガチャ", "カチャ", false)] // 去重音不能把假名的浊点也去掉
    public void ScreenWords_ShouldMatchAcrossLanguages(string text, string word, bool isFound)
    {
        Assert.Equal(isFound, ScreenWords.Find(text, [word]) is not null);
    }

    [Theory]
    [InlineData("O Confirm", "confirm", true)]
    [InlineData("CONFIRMER", "confirmer", true)]
    [InlineData("はい", "はい", true)]
    [InlineData("Confirm your email address", "confirm", false)]
    public void ScreenWords_ShouldRecognizeButtons(string text, string name, bool isButton)
    {
        Assert.Equal(isButton, ScreenWords.IsButton(text, [name]));
    }

    [Fact]
    public async Task Guard_ShouldReleaseExpiredKeyAndRefuseInputAfterStop()
    {
        var game = new FakeActionGame();
        using var guard = new ActionGuard(game, TimeSpan.FromSeconds(10), CancellationToken.None);
        guard.Hold(User32.VK.VK_W, TimeSpan.FromMilliseconds(50));
        // 动作自己没有抬起，到期后由看护线程抬起
        await WaitUntil(() => game.Held.Count == 0);
        Assert.Null(guard.StopReason);

        guard.Stop("released");
        Assert.Throws<OperationCanceledException>(() => guard.Hold(User32.VK.VK_W, TimeSpan.FromSeconds(1)));
        Assert.Throws<OperationCanceledException>(() => guard.Send(() => game.MoveCamera(1, 1)));
        Assert.Empty(game.Held);
        Assert.Equal(0, game.CameraMoves);
    }

    [Fact]
    public async Task Guard_ShouldStopOnTimeout()
    {
        var game = new FakeActionGame();
        using var guard = new ActionGuard(game, TimeSpan.FromMilliseconds(100), CancellationToken.None);
        guard.Hold(User32.VK.VK_W, TimeSpan.FromSeconds(5));
        await WaitUntil(() => game.Held.Count == 0);
        Assert.Equal("timeout", guard.StopReason);
    }

    /// <summary>脚本写“按住前进 5 秒”，中间又有一步“前进 0.3 秒”，那一步做完前面的要继续按着</summary>
    [Fact]
    public async Task Guard_ShouldReleaseOnlyWhenActionAndBackgroundBothLetGo()
    {
        var game = new FakeActionGame();
        using var guard = new ActionGuard(game, TimeSpan.FromSeconds(10), CancellationToken.None);
        guard.HoldInBackground(User32.VK.VK_W, TimeSpan.FromSeconds(5));
        guard.HoldInBackground(User32.VK.VK_SHIFT, TimeSpan.FromSeconds(5));
        await guard.PressAsync(User32.VK.VK_W, TimeSpan.FromMilliseconds(50));
        // 多松一次也不能把后台按住的带走
        guard.Release(User32.VK.VK_W);
        Assert.Equal([User32.VK.VK_W, User32.VK.VK_SHIFT], game.Held);

        guard.Hold(User32.VK.VK_W, TimeSpan.FromSeconds(5));
        guard.ReleaseBackground();
        Assert.Equal([User32.VK.VK_W], game.Held);
        guard.Release(User32.VK.VK_W);
        Assert.Empty(game.Held);
        Assert.Equal([User32.VK.VK_W, User32.VK.VK_SHIFT], game.Pressed);
    }

    /// <summary>动作还按着时，后台那一份到期不能抬起它；反过来也一样</summary>
    [Fact]
    public async Task Guard_ShouldExpireActionAndBackgroundSeparately()
    {
        var game = new FakeActionGame();
        using var guard = new ActionGuard(game, TimeSpan.FromSeconds(10), CancellationToken.None);
        guard.HoldInBackground(User32.VK.VK_W, TimeSpan.FromMilliseconds(50));
        guard.Hold(User32.VK.VK_W, TimeSpan.FromSeconds(5));
        await Task.Delay(200);
        Assert.Equal([User32.VK.VK_W], game.Held);

        guard.Stop("released");
        Assert.Empty(game.Held);
    }

    [Fact]
    public async Task Permission_ShouldKeepWatchingStopKeyAfterUse()
    {
        var isDown = false;
        var permission = new ActionPermission(() => Volatile.Read(ref isDown));
        permission.MarkUsed();
        for (var i = 0; i < 2; i++)
        {
            await Task.Delay(100);
            Assert.True(permission.IsAllowed);
            Volatile.Write(ref isDown, true);
            await WaitUntil(() => !permission.IsAllowed);
            Volatile.Write(ref isDown, false);
            await Task.Delay(100);
            // 用户重新打开以后，不用等 AI 再做动作，急停键就有效
            permission.IsAllowed = true;
        }
    }

    [Fact]
    public void Permission_ShouldOnlyStopAfterUse()
    {
        var permission = new ActionPermission();
        Assert.False(permission.StopByUser());
        Assert.True(permission.IsAllowed);

        permission.IsUsed = true;
        Assert.True(permission.StopByUser());
        Assert.False(permission.IsAllowed);
        Assert.False(permission.StopByUser());
    }
}
