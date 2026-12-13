using System;
using System.Collections.Generic;
using BetterGenshinImpact.GameTask.Observation;
using Newtonsoft.Json;

namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>
/// 支持的全部动作。只在这里增加，不提供按任意键、操作其他窗口等通用能力
/// </summary>
internal static class GameActionKinds
{
    /// <summary>转动镜头</summary>
    internal const string Look = "look";

    /// <summary>把画面上的一点转到正中</summary>
    internal const string LookAt = "look_at";

    /// <summary>转一圈，每个方向截一张图</summary>
    internal const string LookAround = "look_around";

    /// <summary>相对镜头移动</summary>
    internal const string Move = "move";

    /// <summary>跳跃</summary>
    internal const string Jump = "jump";

    /// <summary>攀爬时松手</summary>
    internal const string Drop = "drop";

    /// <summary>按交互键</summary>
    internal const string Interact = "interact";

    /// <summary>元素视野</summary>
    internal const string ElementalSight = "elemental_sight";

    /// <summary>切换出战角色</summary>
    internal const string SwitchCharacter = "switch_character";

    /// <summary>元素战技、元素爆发</summary>
    internal const string Cast = "cast";

    /// <summary>普通攻击，按住为重击</summary>
    internal const string Attack = "attack";

    /// <summary>场景里的特殊动作或小道具</summary>
    internal const string UseSpecial = "use_special";

    /// <summary>弓箭角色瞄准射击</summary>
    internal const string AimShot = "aim_shot";

    /// <summary>点击界面上的一点</summary>
    internal const string ClickUi = "click_ui";

    /// <summary>在界面上的一点滚动滚轮，或在大世界切换并列的交互提示</summary>
    internal const string Scroll = "scroll";

    /// <summary>打开固定的几种界面</summary>
    internal const string Open = "open";

    /// <summary>返回或关闭当前界面</summary>
    internal const string Back = "back";

    /// <summary>用派蒙菜单里的时钟调整游戏时间</summary>
    internal const string SetTime = "set_time";

    /// <summary>用 BetterGI 的自动战斗打一会儿</summary>
    internal const string Fight = "fight";

    /// <summary>用 BetterGI 的传送去某个传送点</summary>
    internal const string Teleport = "teleport";

    /// <summary>按顺序连着做几个动作，只在最后截图</summary>
    internal const string Sequence = "sequence";

    /// <summary>等待一会儿，只能作为 <see cref="Sequence"/> 的一步</summary>
    internal const string Wait = "wait";

    /// <summary>
    /// 可以放进 <see cref="Sequence"/> 的动作。不含点击界面：连着做时看不到新画面，不能凭旧坐标点；
    /// 也不含自己要附图或耗时很长的动作
    /// </summary>
    internal static readonly IReadOnlySet<string> Steps = new HashSet<string>
    {
        Look, LookAt, Move, Jump, Drop, Interact, SwitchCharacter, Cast, Attack, UseSpecial, Wait
    };
}

/// <summary>
/// 一次动作请求。各动作只使用自己需要的字段
/// </summary>
internal sealed record GameAction
{
    /// <summary>动作名称，见 <see cref="GameActionKinds"/></summary>
    public string Kind { get; init; } = string.Empty;

    /// <summary>向右转的度数，负数向左</summary>
    public double? TurnDeg { get; init; }

    /// <summary>转到这个方位角，正北为 0，顺时针</summary>
    public double? YawDeg { get; init; }

    /// <summary>在当前俯仰的基础上再向上抬的度数，负数向下。读不出当前俯仰，所以没有绝对角度</summary>
    public double? PitchDeg { get; init; }

    /// <summary>画面坐标 0–1000</summary>
    public int? X { get; init; }

    /// <summary>画面坐标 0–1000</summary>
    public int? Y { get; init; }

    /// <summary>移动方向，见 <see cref="MovementActions.Directions"/>；滚动时为 up 或 down</summary>
    public string? Direction { get; init; }

    /// <summary>滚轮滚动的格数。不给时界面里滚 5 格，大世界里切换交互提示滚 1 格</summary>
    public int? Clicks { get; init; }

    /// <summary>持续或按住的秒数</summary>
    public double? Seconds { get; init; }

    /// <summary>移动时是否冲刺</summary>
    public bool Sprint { get; init; }

    /// <summary>移动时是否跳一下</summary>
    public bool Jump { get; init; }

    /// <summary>移动途中出现新的交互提示时是否停下</summary>
    public bool StopAtPrompt { get; init; } = true;

    /// <summary>跳起后是否展开风之翼</summary>
    public bool Glide { get; init; }

    /// <summary>角色编号 1–4</summary>
    public int? Slot { get; init; }

    /// <summary>skill 元素战技，burst 元素爆发</summary>
    public string? Skill { get; init; }

    /// <summary>scene 场景特殊动作，gadget 小道具</summary>
    public string? Target { get; init; }

    /// <summary>要打开的界面，见 <see cref="UiActions.Menus"/></summary>
    public string? Menu { get; init; }

    /// <summary>期望的交互提示文字，对不上时附警告</summary>
    public string? Prompt { get; init; }

    /// <summary>传送到哪里，见 <see cref="TeleportTargets.Find"/></summary>
    public string? To { get; init; }

    /// <summary>要调到的小时，0–23</summary>
    public int? Hour { get; init; }

    /// <summary>要调到的分钟，0–59，默认 0</summary>
    public int? Minute { get; init; }

    /// <summary>连着做的各个动作，只能是 <see cref="GameActionKinds.Steps"/> 里的</summary>
    public IReadOnlyList<GameAction>? Steps { get; init; }

    /// <summary>决定这个动作时看的是哪一帧。画面已经换了界面时附警告</summary>
    public long? FrameId { get; init; }

    /// <summary>控制口调整过参数时的说明，随结果告诉客户端</summary>
    [JsonIgnore]
    public IReadOnlyList<string> Notes { get; init; } = [];
}

/// <summary>
/// 动作的执行结果
/// </summary>
internal sealed class GameActionOutcome
{
    /// <summary>是否按计划做完。只表示输入已全部发出，游戏里有没有生效要看 <see cref="Details"/> 和画面</summary>
    public bool Completed { get; set; }

    /// <summary>提前停止的原因，见 <see cref="ActionStopReasons"/></summary>
    public string? StopReason { get; set; }

    /// <summary>各动作自己的结果，读不出的为 null</summary>
    public Dictionary<string, object?> Details { get; } = [];

    /// <summary>附带的画面</summary>
    public List<GameActionImage> Images { get; } = [];

    private readonly List<string> _warnings = [];

    /// <summary>提醒可能的问题，不影响执行</summary>
    internal void Warn(string warning) => _warnings.Add(warning);

    /// <summary>把警告写进结果。动作过程中可能清空 <see cref="Details"/>，所以最后才写</summary>
    internal void ShowWarnings()
    {
        if (_warnings.Count > 0)
        {
            Details["warnings"] = _warnings;
        }
    }

    /// <summary>没能做成。只保留最先发生的原因</summary>
    internal void Fail(string problem)
    {
        StopReason = ActionStopReasons.Failed;
        Details.TryAdd("problem", problem);
    }
}

/// <summary>
/// 动作附带的画面
/// </summary>
/// <param name="Label">截取时机</param>
/// <param name="Observation">画面和状态</param>
internal sealed record GameActionImage(string Label, GameObservation Observation);

/// <summary>
/// 动作提前停止的原因
/// </summary>
internal static class ActionStopReasons
{
    /// <summary>游戏窗口失去焦点</summary>
    internal const string FocusLost = "focus_lost";

    /// <summary>用户急停</summary>
    internal const string UserStop = "user_stop";

    /// <summary>客户端断开</summary>
    internal const string Disconnected = "disconnected";

    /// <summary>客户端要求抬起所有键</summary>
    internal const string Released = "released";

    /// <summary>超过动作的最长时间</summary>
    internal const string Timeout = "timeout";

    /// <summary>与游戏的连接断开，或游戏窗口大小变了</summary>
    internal const string GameUnavailable = "game_unavailable";

    /// <summary>移动途中界面变了，例如进入对话、角色倒下</summary>
    internal const string SceneChanged = "scene_changed";

    /// <summary>移动途中出现了交互提示</summary>
    internal const string InteractPrompt = "interact_prompt";

    /// <summary>交接期间脚本恢复运行了</summary>
    internal const string TaskResumed = "task_resumed";

    /// <summary>连着做的动作中，有一步碰到安全红线或做不到</summary>
    internal const string StepRejected = "step_rejected";

    /// <summary>动作中途没能继续，原因写在 problem 里</summary>
    internal const string Failed = "failed";
}

/// <summary>
/// 动作碰到安全红线，或客观上做不到。原因可以原样告诉客户端
/// </summary>
internal sealed class GameActionRejectedException(string code, string message) : Exception(message)
{
    /// <summary>供程序判断的错误码</summary>
    internal string Code { get; } = code;
}
