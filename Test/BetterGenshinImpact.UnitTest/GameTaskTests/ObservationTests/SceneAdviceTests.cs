using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Observation;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.ObservationTests;

/// <summary>认出界面以后给什么提醒。多余的提醒会让模型不敢做该做的事，所以没有问题时一条也不能有</summary>
public class SceneAdviceTests
{
    [Theory]
    // 半透明的剧情归为 dialog：推进、点选项都正常，走路不行
    [InlineData("interact", FrameScenes.Dialog, 0)]
    [InlineData("click_ui", FrameScenes.Dialog, 0)]
    [InlineData("talk", FrameScenes.Dialog, 0)]
    [InlineData("move", FrameScenes.Dialog, 1)]
    // 提交道具的界面归为 menu：点击、滚动、关闭都正常，交互键可能没用
    [InlineData("click_ui", FrameScenes.Menu, 0)]
    [InlineData("scroll", FrameScenes.Menu, 0)]
    [InlineData("back", FrameScenes.Menu, 0)]
    [InlineData("press", FrameScenes.Menu, 0)]
    [InlineData("interact", FrameScenes.Menu, 1)]
    // 操控角色时反过来
    [InlineData("click_ui", FrameScenes.World, 1)]
    [InlineData("scroll", FrameScenes.Domain, 1)]
    [InlineData("back", FrameScenes.Domain, 1)]
    [InlineData("attack", FrameScenes.World, 0)]
    [InlineData("drop", FrameScenes.World, 1)]
    // 认不出的多半是特殊玩法，不乱提醒
    [InlineData("move", FrameScenes.Unknown, 0)]
    [InlineData("interact", FrameScenes.Unknown, 0)]
    [InlineData("set_time", FrameScenes.Unknown, 1)]
    [InlineData("teleport", FrameScenes.Menu, 0)]
    [InlineData("teleport", FrameScenes.Dialog, 1)]
    // 战斗开打前会自己关掉菜单和复苏提示
    [InlineData("fight", FrameScenes.Menu, 0)]
    [InlineData("fight", FrameScenes.Defeated, 0)]
    [InlineData("fight", FrameScenes.Map, 1)]
    // 加载时只提醒一次，等待不用提醒
    [InlineData("click_ui", FrameScenes.Loading, 1)]
    [InlineData("wait", FrameScenes.Loading, 0)]
    public void Get_ShouldWarnOnlyWhenActionDoesNotFit(string kind, string scene, int count)
    {
        Assert.Equal(count, SceneAdvice.Get(new GameAction { Kind = kind }, new FrameState { Scene = scene }).Count());
    }

    /// <summary>有交互键、只是文字没认出来（空字符串），和没有交互键（null）不同</summary>
    [Theory]
    [InlineData(null, null, 1)]
    [InlineData("", null, 0)]
    [InlineData("调查", null, 0)]
    [InlineData("调查", "调查", 0)]
    [InlineData("", "调查", 1)]
    [InlineData("拾取", "调查", 1)]
    public void Interact_ShouldTellMissingPromptFromUnread(string? prompt, string? expected, int count)
    {
        var state = new FrameState { Scene = FrameScenes.World, InteractPrompt = prompt };
        Assert.Equal(count, SceneAdvice.Get(new GameAction { Kind = "interact", Prompt = expected }, state).Count());
        Assert.Equal(prompt is null ? 1 : 0, SceneAdvice.Get(new GameAction { Kind = "scroll" }, state).Count());
    }

    /// <summary>纯色画面多半在转场，不管认成什么界面都只提醒这一条</summary>
    [Fact]
    public void Blank_ShouldOnlyWarnAboutTransition()
    {
        Assert.Contains("转场", Assert.Single(SceneAdvice.Get(new GameAction { Kind = "interact" }, new FrameState { Blank = true })));
        Assert.Empty(SceneAdvice.Get(new GameAction { Kind = "drop" }, new FrameState { Scene = FrameScenes.World, Motion = FrameMotions.Climb }));
    }

    [Theory]
    [InlineData(FrameScenes.World, false)]
    [InlineData(FrameScenes.Domain, false)]
    [InlineData(FrameScenes.Unknown, false)]
    [InlineData(FrameScenes.Menu, true)] // 提交道具的界面还开着
    [InlineData(FrameScenes.Dialog, true)]
    public void ForResume_ShouldWarnWhenScreenIsStillOpen(string scene, bool warns)
    {
        Assert.Equal(warns, SceneAdvice.ForResume(scene) is not null);
    }
}
