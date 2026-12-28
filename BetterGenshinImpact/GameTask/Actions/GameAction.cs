using System;
using System.Collections.Generic;
using BetterGenshinImpact.GameTask.Observation;
using BetterGenshinImpact.Helpers;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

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

    /// <summary>在后台按住一个键，接着做后面的步骤，到时间自动抬起。只能用在 AI 脚本里</summary>
    internal const string Hold = "hold";

    /// <summary>抬起后台按住的键。只能用在 AI 脚本里</summary>
    internal const string Release = "release";

    /// <summary>等画面符合条件，带超时。只能用在 AI 脚本里</summary>
    internal const string WaitFor = "wait_for";

    /// <summary>把几步重复做几次，可以提前在条件满足时结束。只能用在 AI 脚本里</summary>
    internal const string Repeat = "repeat";

    /// <summary>截一张图留到结果里。只能用在 AI 脚本里</summary>
    internal const string Snap = "snap";

    /// <summary>点按或按住一个字母、数字键，用在小游戏这类有专用按键的地方。只能用在 AI 脚本里</summary>
    internal const string Press = "press";

    /// <summary>跑脚本包里的一条路线。只能用在 AI 脚本里</summary>
    internal const string Path = "path";

    /// <summary>执行脚本包里的一条自定义指令。只能用在 AI 脚本里</summary>
    internal const string Call = "call";

    /// <summary>推进对话直到回到大世界，按给定的文字选选项。只能用在 AI 脚本里</summary>
    internal const string Talk = "talk";

    /// <summary>镜头转到 yawDeg，按住前进贴墙往上爬，爬到顶就停。只能用在 AI 脚本里</summary>
    internal const string Climb = "climb";

    /// <summary>跟着任务导航走：停下按 V，看地上的星光，转向走一段，再停下重来。没走到时停下原因为 <see cref="ActionStopReasons.GuideLost"/></summary>
    internal const string FollowGuide = "follow_guide";

    /// <summary>停下来交给模型或用户，做完再从下一步接着跑。只能用在 AI 脚本里</summary>
    internal const string Handoff = "handoff";

    /// <summary>
    /// 可以放进 AI 脚本的动作。比 <see cref="Steps"/> 多了点击界面：脚本是看过画面后写的，每次点击仍现场检查。
    /// 不含要转一圈截图、调时间的动作
    /// </summary>
    internal static IReadOnlySet<string> ScriptSteps { get; } = new HashSet<string>(Steps)
    {
        ClickUi, Scroll, Open, Back, ElementalSight, AimShot, Hold, Release, WaitFor, Repeat, Snap,
        Press, Path, Teleport, Fight, Call, Talk, Climb, FollowGuide, Handoff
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

    /// <summary>爬墙时爬到顶的位置。被挡住时朝它横挪，不给就先往右试</summary>
    public MapPoint? Top { get; init; }

    /// <summary>爬墙前按坐标走准的拐点，最后一个是墙根。不给就从站的地方直接爬</summary>
    public IReadOnlyList<MapPoint>? Approach { get; init; }

    /// <summary>爬到顶之后按坐标走准的拐点：屋檐、崖边很窄，地图追踪会掉头或抄近路掉下去。不给就停在顶上</summary>
    public IReadOnlyList<MapPoint>? Leave { get; init; }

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

    /// <summary>持续或按住的秒数；path 为最多走多久，不给就不限</summary>
    public double? Seconds { get; init; }

    /// <summary>移动时是否冲刺</summary>
    public bool Sprint { get; init; }

    /// <summary>移动时是否跳一下</summary>
    public bool Jump { get; init; }

    /// <summary>移动途中出现新的交互提示时是否停下</summary>
    public bool StopAtPrompt { get; init; } = true;

    /// <summary>follow_guide 只从头顶往下看一眼路线，不走</summary>
    public bool LookOnly { get; init; }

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

    /// <summary>interact 时还没有提示，就先在附近走一小圈找，见 <see cref="PromptSearch"/>。找不到就不按</summary>
    public bool Search { get; init; }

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

    /// <summary>附的画面缩小、压得更小。给会话很长、图片越积越多的客户端用，只在最外层的动作上有效</summary>
    public bool SmallImage { get; init; }

    /// <summary>AI 脚本里：从脚本开始算，第几秒开始这一步。不给时紧接着上一步</summary>
    public double? At { get; init; }

    /// <summary>后台按住、抬起的键，见 <see cref="AiScriptPlayer.HoldKeys"/>，抬起时不给表示全部抬起；press 时为一个字母或数字</summary>
    public string? Key { get; init; }

    /// <summary>等待或提前结束重复的条件；path 只看其中的 scene，路上进入这个界面就停下，算走完</summary>
    public AiScriptCondition? Until { get; init; }

    /// <summary>重复的次数</summary>
    public int? Times { get; init; }

    /// <summary>等不到时怎么办：stop 停下整个脚本（默认），continue 接着做下一步</summary>
    public string? OnTimeout { get; init; }

    /// <summary>等不到交互提示时在附近小步挪动找，等不到剧情时往前走几步触发。自动录制写的步骤会带上</summary>
    public bool Nearby { get; init; }

    /// <summary>截图的说明，写在结果里</summary>
    public string? Label { get; init; }

    /// <summary>AI 脚本里：要点的识别图，代替坐标</summary>
    public string? Image { get; init; }

    /// <summary>只在这个区域里找识别图，[左, 上, 右, 下]，0–1000</summary>
    public int[]? Region { get; init; }

    /// <summary>识别图要多像才算找到，0.5–0.99</summary>
    public double? Threshold { get; init; }

    /// <summary>AI 脚本里：要跑的路线，写脚本包里的名称</summary>
    public string? File { get; init; }

    /// <summary>AI 脚本里：要执行的自定义指令</summary>
    public string? Command { get; init; }

    /// <summary>自定义指令的参数</summary>
    public JObject? Args { get; init; }

    /// <summary>对话里依次要选的选项文字</summary>
    public IReadOnlyList<string>? Choices { get; init; }

    /// <summary>停下来交接时，写给接手的模型或用户：现在要做什么</summary>
    public string? Message { get; init; }

    /// <summary>自定义指令换好参数、检查过的步骤。每次运行前现算，不保存</summary>
    [JsonIgnore]
    public IReadOnlyList<GameAction>? Expanded { get; init; }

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

    /// <summary>跟着任务导航没走到：没看到星光、卡住或到时间。具体是哪种在 result 里</summary>
    internal const string GuideLost = "guide_lost";

    /// <summary>移动途中出现了交互提示</summary>
    internal const string InteractPrompt = "interact_prompt";

    /// <summary>交接期间脚本恢复运行了</summary>
    internal const string TaskResumed = "task_resumed";

    /// <summary>连着做的动作中，有一步碰到安全红线或做不到</summary>
    internal const string StepRejected = "step_rejected";

    /// <summary>动作中途没能继续，原因写在 problem 里</summary>
    internal const string Failed = "failed";

    /// <summary>AI 脚本等画面时超时</summary>
    internal const string WaitTimeout = "wait_timeout";

    /// <summary>AI 脚本走到了要交接的一步，这是有意安排的</summary>
    internal const string Handoff = "handoff";
}

/// <summary>
/// 地图上的一点
/// </summary>
/// <param name="Map">地图名称，与路线里的 map_name 相同</param>
/// <param name="X">游戏坐标</param>
/// <param name="Y">游戏坐标</param>
internal sealed record MapPoint(string Map, double X, double Y)
{
    /// <summary>爬墙前后按坐标走准的那两段，各最多这么多点</summary>
    internal const int MaxCount = 100;
}

/// <summary>
/// AI 脚本里等待的条件。给了的几项要同时满足
/// </summary>
internal sealed record AiScriptCondition
{
    /// <summary>界面，见 <see cref="FrameScenes"/></summary>
    public string? Scene { get; init; }

    /// <summary>交互提示里含有这些字。空字符串表示出现任意交互提示</summary>
    public string? Prompt { get; init; }

    /// <summary>画面上出现含有这些字的文字</summary>
    public string? Text { get; init; }

    /// <summary>画面上出现这张识别图，写脚本包里的名称</summary>
    public string? Image { get; init; }

    /// <summary>识别图要多像才算找到，0.5–0.99</summary>
    public double? Threshold { get; init; }

    /// <summary>只在这个区域里找文字或识别图，[左, 上, 右, 下]，0–1000</summary>
    public int[]? Region { get; init; }
}

/// <summary>
/// 动作碰到安全红线，或客观上做不到。原因可以原样告诉客户端
/// </summary>
internal sealed class GameActionRejectedException(string code, string message) : Exception(message)
{
    /// <summary>供程序判断的错误码</summary>
    internal string Code { get; } = code;
}
