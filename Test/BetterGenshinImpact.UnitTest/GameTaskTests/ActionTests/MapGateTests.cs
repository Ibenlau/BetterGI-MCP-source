using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.AutoGeniusInvokation.Exception;
using BetterGenshinImpact.GameTask.AutoPathing;
using BetterGenshinImpact.GameTask.Observation;
using static BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests.ActionTestHelper;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests;

/// <summary>AI 挑的路线，走之前和传送前先看开不开得了大地图：打不开时官方每段要空等两分钟多，还可能把人带出秘境</summary>
public class MapGateTests
{
    /// <summary>一直关不掉时按的 Esc</summary>
    private const string Escapes = "^^^^^^";

    /// <summary>传送前</summary>
    /// <returns>按了哪些键，有没有放弃</returns>
    private static async Task<(string Presses, bool GaveUp)> Check(string seen, RouteResult? route = null, bool isAiRun = true)
    {
        var gate = CreateGate(seen, isAiRun, out var getPresses);
        try
        {
            await gate.CheckAsync(route ?? new RouteResult());
            return (getPresses(), false);
        }
        catch (RetryException)
        {
            return (getPresses(), true);
        }
    }

    /// <summary>
    /// 依次看到这些界面，每个字母一次，最后一个一直看到。| 后面是按了地图键才看到的，^ 后面是按了 Esc 才看到的，
    /// 按别的键没有反应
    /// </summary>
    private static MapGate CreateGate(string seen, bool isAiRun, out Func<string> getPresses)
    {
        var (presses, index) = ("", 0);
        getPresses = () => presses;
        return new MapGate(() => isAiRun, () =>
        {
            var x = seen[index];
            if (index + 1 < seen.Length && char.IsLetter(seen[index + 1]))
            {
                index++;
            }

            return (x switch
            {
                'w' => FrameScenes.World, 'm' => FrameScenes.Map, 't' => FrameScenes.Dialog, 'c' => FrameScenes.Menu, 'd' => FrameScenes.Domain,
                'x' => FrameScenes.Defeated, 'l' => FrameScenes.Loading, _ => FrameScenes.Unknown
            }, x == 'b');
        }, () => Press('|'), () => Press('^'), _ => Task.CompletedTask);

        void Press(char key)
        {
            presses += key;
            var next = seen.IndexOfAny(['|', '^'], index);
            if (next >= 0 && seen[next] == key)
            {
                index = next + 1;
            }
        }
    }

    /// <summary>走之前：官方认队伍前要“返回主界面”，在秘境里会点退出，所以先拦下</summary>
    [Theory]
    [InlineData("d|d", "|", false)]
    [InlineData("lllbbuud|d", "|", false)] // 刚进秘境，还在加载
    [InlineData("d|uum", "|", true)]
    [InlineData("w", "", true)]
    [InlineData("d", "", true, false)]
    [InlineData("c", "", true, false)]
    public async Task Start_ShouldStayInDomain(string seen, string presses, bool canStart, bool isAiRun = true)
    {
        var route = new RouteResult();

        Assert.Equal(canStart, await CreateGate(seen, isAiRun, out var getPresses).CanStartAsync(route));

        Assert.Equal(presses, getPresses());
        Assert.Equal(!canStart, Record.Exception(() => route.EnsureFinished(false)) is MapClosedException);
    }

    /// <summary>
    /// 开着背包、复苏提示时看不出是不是在秘境里。官方按一次 Esc 关掉，再按一次弹出退出框就点，人被带出去。
    /// 所以先自己一级一级关，看清了再定；看得清以后一次都不能多按
    /// </summary>
    [Theory]
    [InlineData("c^ccd|d", "^|", false)]
    [InlineData("c^c^d|d", "^^|", false)]
    [InlineData("x^d|d", "^|", false)]
    [InlineData("t^tttd|d", "^|", false)] // 剧情自己放完了
    [InlineData("c^cw", "^", true)]
    [InlineData("u|u^w", "|^", true)] // 认不出的弹窗，关掉就是大世界
    [InlineData("u|u^d|d", "|^|", false)]
    [InlineData("u|um", "|", true)] // 大世界里也有认不出的时候
    [InlineData("x", Escapes, true)] // 全队倒下关不掉，由官方点复苏
    [InlineData("c", Escapes + "|", false)]
    [InlineData("u", "|" + Escapes + "|", false)]
    public async Task Start_ShouldCloseMenusFirst(string seen, string presses, bool canStart)
    {
        Assert.Equal(canStart, await CreateGate(seen, true, out var getPresses).CanStartAsync(new RouteResult()));
        Assert.Equal(presses, getPresses());
    }

    /// <summary>按了键画面进了加载、黑屏的，等它过去再看进了哪里。急着放行的话，官方会在加载时一直按 Esc，一进秘境就弹出退出框</summary>
    [Theory]
    [InlineData("t^tllbbd|d", "^|", false)]
    [InlineData("u|llllllllllllllllllllllllllllllllld|d", "||", false)] // 比看地图开没开的时间还久
    [InlineData("c^llw", "^", true)]
    [InlineData("c^l", "^", true)] // 一直在加载的，还是交给官方
    [InlineData("d|b", "|", true)]
    public async Task Start_ShouldWaitForLoading(string seen, string presses, bool canStart)
    {
        Assert.Equal(canStart, await CreateGate(seen, true, out var getPresses).CanStartAsync(new RouteResult()));
        Assert.Equal(presses, getPresses());
    }

    /// <summary>
    /// 连着跑几条，上一条走完正好进了剧情：队伍认过的，官方开头会自己把剧情点完，不能拦。
    /// 队伍没认过的，官方要先“返回主界面”，在剧情里走不了
    /// </summary>
    [Theory]
    [InlineData("t", true, "", true)]
    [InlineData("t", false, Escapes + "|", false)]
    [InlineData("d|d", true, "|", false)] // 秘境里照样拦
    [InlineData("c^d|d", true, "^|", false)]
    public async Task Start_ShouldLeaveDialogToOfficial_WhenPartyIsKnown(string seen, bool isPartyKnown, string presses, bool canStart)
    {
        Assert.Equal(canStart, await CreateGate(seen, true, out var getPresses).CanStartAsync(new RouteResult(), isPartyKnown: isPartyKnown));
        Assert.Equal(presses, getPresses());
    }

    /// <summary>数背包之前：官方也要先“返回主界面”。不按地图键；关掉菜单还认不出的不算</summary>
    [Theory]
    [InlineData("d", "", true)]
    [InlineData("lllbbuud", "", true)]
    [InlineData("c^d", "^", true)]
    [InlineData("c^lld", "^", true)]
    [InlineData("w", "", false)]
    [InlineData("c^w", "^", false)]
    [InlineData("u", Escapes, false)]
    public async Task Count_ShouldNotLeaveDomain(string seen, string presses, bool isInDomain)
    {
        Assert.Equal(isInDomain, await CreateGate(seen, true, out var getPresses).IsInDomainAsync());
        Assert.Equal(presses, getPresses());
    }

    /// <summary>队伍认过了、第一步又不用传送的，官方不会去“返回主界面”，在秘境里也走得了</summary>
    [Theory]
    [InlineData("path", true, false)]
    [InlineData("path", false, true)]
    [InlineData("teleport", true, true)]
    public void Start_ShouldNotCheckRoutesThatWorkInDomain(string firstType, bool isPartyKnown, bool isNeeded)
    {
        Assert.Equal(isNeeded, MapGate.NeedsWayOut(firstType, isPartyKnown));
    }

    /// <summary>用户自己跑的、看得出能接着走的，一个键都不按。加载、黑屏时等它过去，不算认不出</summary>
    [Theory]
    [InlineData("w")]
    [InlineData("m")]
    [InlineData("uuuw")]
    [InlineData("llllllllllllllllllllbbbbbbbbbbbbbbbbbbbbw")]
    [InlineData("d", false)]
    [InlineData("c", false)]
    public async Task ShouldNotPress(string seen, bool isAiRun = true)
    {
        Assert.Equal(("", false), await Check(seen, isAiRun: isAiRun));
    }

    /// <summary>在秘境里，或一直认不出界面：按地图键试，打开了放行，打不开就放弃。开着菜单的先关掉</summary>
    [Theory]
    [InlineData("d|dduum", "|", false)]
    [InlineData("u|um", "|", false)]
    [InlineData("u|uuw", "|", false)] // 过场放完，回到大世界了
    [InlineData("d|d", "|", true)]
    [InlineData("c^w", "^", false)]
    [InlineData("c^d|d", "^|", true)]
    [InlineData("u", "|" + Escapes + "|", true)]
    public async Task ShouldTryMap(string seen, string presses, bool isGivenUp)
    {
        Assert.Equal((presses, isGivenUp), await Check(seen));
    }

    /// <summary>同一条路线重来一遍、后面几段还在原地的，不用再等；换了路线，或者中间又走完过一段的，要重新试</summary>
    [Fact]
    public async Task ShouldGiveUpRestOfSameRouteAtOnce()
    {
        var route = new RouteResult();
        Assert.Equal(("|", true), await Check("d|d", route));
        Assert.Equal(("", true), await Check("d|d", route));
        Assert.Equal(("", true), await Check("c", route));
        Assert.Equal(("", true), await Check("u", route));
        Assert.Equal(("", false), await Check("w", route));
        Assert.Equal(("|", true), await Check("d|d", new RouteResult()));
        route.FinishPart();
        Assert.Equal(("|", true), await Check("d|d", route));
    }

    /// <summary>过场动画里认不出界面、按键也没反应，要等它放完，不能几秒就放弃。每 0.2 秒看一次</summary>
    [Fact]
    public async Task ShouldWaitForCutscene()
    {
        Assert.Equal(("", false), await Check(new string('u', 100) + "w"));
    }

    /// <summary>第一遍打不开、重来时放行了的，后来因为别的原因没走完，不能再说是开不了大地图</summary>
    [Fact]
    public async Task ShouldForgetClosedMap_WhenPassedLater()
    {
        var route = new RouteResult();
        route.StartPart();
        Assert.Equal(("|", true), await Check("d|d", route));
        Assert.Equal(("", false), await Check("w", route));
        route.LeavePart();

        Assert.IsNotType<MapClosedException>(Record.Exception(() => route.EnsureFinished(false)));
        Assert.Equal(("|", true), await Check("d|d", route)); // 又进了秘境，重新试
    }

    /// <summary>AI 脚本停在这条路线上，说清是开不了地图，不是认不出位置</summary>
    [Fact]
    public async Task Replay_ShouldTellMapIsClosed()
    {
        var game = new FakeActionGame();
        game.BuiltInTask = async _ =>
        {
            var route = new RouteResult();
            route.StartPart();
            await Check("d|d", route);
            route.LeavePart();
            route.EnsureFinished(false);
        };

        var outcome = await Run(game, new GameAction { Kind = "path", File = "路线" });

        Assert.Equal(ActionStopReasons.Failed, outcome.StopReason);
        Assert.Equal(TaskActions.MapClosed, outcome.Details["code"]);
        Assert.Contains("开不了大地图", (string)outcome.Details["problem"]!);
    }
}
