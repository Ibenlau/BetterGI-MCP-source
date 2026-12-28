using System;
using System.Collections.Generic;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Observation;
using BetterGenshinImpact.Service.Instance;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.Service.Control;

/// <summary>
/// 控制口支持的全部操作。只在这里增加，不提供执行命令、读写文件等通用能力。
/// </summary>
internal static class ControlOperations
{
    /// <summary>查询状态</summary>
    internal const string Status = "status";

    /// <summary>取消当前任务，等同于按下“停止当前脚本/独立任务”快捷键</summary>
    internal const string TaskCancel = "task.cancel";

    /// <summary>让正在运行的脚本停在原地，把操控权交给客户端</summary>
    internal const string TaskPause = "task.pause";

    /// <summary>把操控权还给脚本，让它继续</summary>
    internal const string TaskResume = "task.resume";

    /// <summary>启动一个配置组</summary>
    internal const string GroupRun = "group.run";

    /// <summary>临时运行已安装的路线或 JS 脚本，不必先建配置组。启动后立即返回，结果从状态里查</summary>
    internal const string ProjectRun = "project.run";

    /// <summary>打开背包数物品。启动后立即返回，结果从状态里查</summary>
    internal const string InventoryCount = "inventory.count";

    /// <summary>下载脚本仓库并订阅采集路线。启动后立即返回，结果从状态里查</summary>
    internal const string RoutesSubscribe = "routes.subscribe";

    /// <summary>连上已经打开的游戏，等同于在首页点“启动”，但不会替用户打开游戏，也不弹窗</summary>
    internal const string GameAttach = "game.attach";

    /// <summary>截取游戏画面并读取状态，只看不动</summary>
    internal const string Frame = "frame";

    /// <summary>做一个游戏动作，做完后附上新画面。客户端断开时立即停止并抬键</summary>
    internal const string Act = "act";

    /// <summary>停止正在做的动作，抬起所有按键</summary>
    internal const string Release = "release";

    /// <summary>用户急停：停下动作和任务，并且不再允许操控。只能停，不能重新打开。主桌面的 BetterGI 用它停下分身里的</summary>
    internal const string Stop = "stop";

    /// <summary>取消任务并正常退出 BetterGI</summary>
    internal const string Shutdown = "shutdown";

    /// <summary>检查并保存一个 AI 脚本，之后用 <see cref="ProjectRun"/> 运行</summary>
    internal const string AiScriptSave = "aiscript.save";

    /// <summary>取最近一次 AI 脚本运行时截下的一张图</summary>
    internal const string AiScriptSnap = "aiscript.snap";

    /// <summary>开始自动录制。只看画面，不操控</summary>
    internal const string RecordStart = "record.start";

    /// <summary>在录制中标记：这里回放时要停下来处理</summary>
    internal const string RecordMark = "record.mark";

    /// <summary>停止录制并整理成脚本包</summary>
    internal const string RecordStop = "record.stop";

    /// <summary>用以前的原始记录重新整理一遍</summary>
    internal const string RecordRebuild = "record.rebuild";
}

/// <summary>
/// 控制口返回的状态
/// </summary>
internal sealed class ControlStatus
{
    /// <summary>控制协议版本，有不兼容改动时递增</summary>
    public int ControlVersion { get; init; } = 1;

    /// <summary>BetterGI 版本号</summary>
    public string Version { get; init; } = string.Empty;

    /// <summary>BetterGI 进程 ID，供客户端核对连上的是哪一份</summary>
    public int ProcessId { get; init; }

    /// <summary>是否处于开发隔离模式</summary>
    public bool LabMode { get; init; }

    /// <summary>BetterGI 的安装目录。从主桌面读不到分身里进程的路径，客户端靠它认出是不是同一份</summary>
    public string Root { get; init; } = string.Empty;

    /// <summary>是不是桌面分身里的那一份</summary>
    public bool ChildSession { get; init; }

    /// <summary>在哪个 Windows 会话里。游戏要在同一个会话里才操控得到</summary>
    public int SessionId { get; init; }

    /// <summary>是否有任务正在运行</summary>
    public bool TaskRunning { get; init; }

    /// <summary>任务已由客户端暂停，现在可以操控角色</summary>
    public bool TaskPaused { get; init; }

    /// <summary>正在执行的配置组名称，不是通过配置组执行时为 null</summary>
    public string? Group { get; init; }

    /// <summary>配置组里正在执行的脚本名称</summary>
    public string? Project { get; init; }

    /// <summary>由控制口启动的路线、脚本、数背包或配置组。没有运行过为 null，结束后保留到下一次运行</summary>
    public ControlRun? Run { get; init; }

    /// <summary>由控制口订阅采集路线的情况。没有订阅过为 null，结束后保留到下一次</summary>
    public ControlSubscription? Subscription { get; init; }

    /// <summary>截图器是否已启动并绑定游戏</summary>
    public bool GameAttached { get; init; }

    /// <summary>BetterGI 是否以管理员权限运行</summary>
    public bool Elevated { get; init; }

    /// <summary>游戏的权限比 BetterGI 高，按键、鼠标都送不进去。要用户退出 BetterGI，用管理员权限重新打开</summary>
    public bool InputBlocked { get; init; }

    /// <summary>用户是否允许操控角色。急停后为 false，只有用户能在首页重新打开</summary>
    public bool ActionsAllowed { get; init; }

    /// <summary>用户给 AI 选了哪一档权限：restricted、partial、full。只能看，控制口不能改</summary>
    public string? AccessLevel { get; init; }

    /// <summary>是不是完全访问。旧的 MCP 服务端只认这一项</summary>
    public bool FullAccess { get; init; }

    /// <summary>用户是否允许 AI 启动带命令的配置组。只能看，控制口不能改</summary>
    public bool CommandGroupsAllowed { get; init; }

    /// <summary>自动录制的情况</summary>
    public ControlRecording? Recording { get; init; }

    /// <summary>是否有人值守。false 时 AI 拿不准也不要问用户，自己查清楚再决定；true 时可以问。只能看，控制口不能改</summary>
    public bool Attended { get; init; }

    /// <summary>动作正按住的键</summary>
    public IReadOnlyList<string> HeldKeys { get; init; } = [];
}

/// <summary>
/// 取消任务的结果
/// </summary>
/// <param name="WasRunning">收到请求时是否有任务在运行</param>
/// <param name="Stopped">返回时任务是否已经停止</param>
internal sealed record ControlCancelResult(bool WasRunning, bool Stopped);

/// <summary>
/// 连上游戏的结果。连不上时返回错误
/// </summary>
/// <param name="AlreadyAttached">本来就连着</param>
internal sealed record ControlAttachResult(bool AlreadyAttached);

/// <summary>
/// 让脚本继续的参数
/// </summary>
internal sealed class ControlResumeRequest
{
    /// <summary>有的脚本要用户按某个键才继续，填了就先替用户按一下</summary>
    public string? Key { get; init; }
}

/// <summary>
/// 暂停或继续的结果
/// </summary>
/// <param name="Paused">脚本现在是否停着</param>
/// <param name="Warnings">提醒，没有时为 null</param>
internal sealed record ControlPauseResult(bool Paused, IReadOnlyList<string>? Warnings = null);

/// <summary>
/// 启动配置组的参数
/// </summary>
internal sealed class ControlGroupRunRequest
{
    /// <summary>配置组名称</summary>
    public string? Name { get; init; }
}

/// <summary>
/// 临时运行的参数。路线和脚本只能给一种
/// </summary>
internal sealed class ControlProjectRunRequest
{
    /// <summary>要依次运行的路线，相对 User\AutoPathing 的路径</summary>
    public string[]? Routes { get; init; }

    /// <summary>跑路线前切换到的队伍。不填时按用户在“地图追踪”里的设置</summary>
    public string? Party { get; init; }

    /// <summary>不把跑完的路线记成已采。在别人的世界里跑时用，免得以为自己世界里的也采过了</summary>
    public bool SkipHistory { get; init; }

    /// <summary>要运行的 JS 脚本，User\JsScript 下的文件夹名</summary>
    public string? Script { get; init; }

    /// <summary>脚本设置，只能用脚本自己声明过的。没给的用默认值</summary>
    public JObject? Settings { get; init; }

    /// <summary>要运行的 AI 脚本，User\McpScripts 下的文件名（不带扩展名）或文件夹名</summary>
    public string? AiScript { get; init; }

    /// <summary>AI 脚本从第几步开始，不给时从头。用来在交接或失败之后接着跑</summary>
    public int? FromStep { get; init; }
}

/// <summary>
/// 数背包的参数
/// </summary>
internal sealed class ControlInventoryCountRequest
{
    /// <summary>物品名称</summary>
    public string[]? Names { get; init; }
}

/// <summary>
/// 控制口启动的一次运行的情况
/// </summary>
internal sealed record ControlRun
{
    /// <summary>编号，每次运行递增，BetterGI 重启后重新计数</summary>
    public long Id { get; init; }

    /// <summary>pathing 路线，javascript 脚本，inventory 数背包，ai_script AI 脚本，group 配置组</summary>
    public string Kind { get; init; } = string.Empty;

    /// <summary>配置组：名称</summary>
    public string? Group { get; init; }

    /// <summary>是否还在运行</summary>
    public bool Running { get; init; }

    /// <summary>是否被用户或客户端取消</summary>
    public bool Cancelled { get; init; }

    /// <summary>没能执行的原因</summary>
    public string? Problem { get; init; }

    /// <summary>运行结束后，每条路线或脚本的结果。配置组超过 100 项时只列没成功的，最多 100 项，总数看 <see cref="Counts"/></summary>
    public IReadOnlyList<ControlRunResult>? Results { get; init; }

    /// <summary>配置组：运行结束后，成功、失败和没跑的各有多少项</summary>
    public ControlRunCounts? Counts { get; init; }

    /// <summary>数背包结束后，每种物品的数量</summary>
    public IReadOnlyList<ControlItemCount>? Items { get; init; }

    /// <summary>数背包时认出的账号代号，供客户端分账号记录哪些路线跑过。不是 UID 本身，认不出为 null</summary>
    public string? Account { get; init; }

    /// <summary>AI 脚本：提前停下的原因，见 ActionStopReasons</summary>
    public string? StopReason { get; init; }

    /// <summary>AI 脚本：没做完时，从顶层第几步接着跑</summary>
    public int? ResumeFrom { get; init; }

    /// <summary>AI 脚本：正在做的一步</summary>
    public string? CurrentStep { get; init; }

    /// <summary>AI 脚本：做过的每一步的结果</summary>
    public IReadOnlyList<Dictionary<string, object?>>? Steps { get; init; }

    /// <summary>AI 脚本：步数太多、没有记下结果的步数</summary>
    public int? UnrecordedSteps { get; init; }

    /// <summary>AI 脚本：截图的说明，按编号排列，用 aiscript.snap 取图</summary>
    public IReadOnlyList<string>? Snaps { get; init; }

    /// <summary>AI 脚本：运行了多少秒</summary>
    public double? Seconds { get; init; }

    /// <summary>要让 AI 知道的说明：AI 脚本读文件时检查出的调整，跑过哪些路线没能存下来等</summary>
    public IReadOnlyList<string>? Notes { get; init; }
}

/// <summary>
/// 配置组里各项的总数，不含停用的
/// </summary>
/// <param name="Total">一共多少项</param>
/// <param name="Succeeded">成功</param>
/// <param name="Failed">失败，或跑到一半被停下</param>
/// <param name="NotRun">没有跑：没轮到，或按配置组的规则跳过</param>
internal sealed record ControlRunCounts(int Total, int Succeeded, int Failed, int NotRun);

/// <summary>
/// 一次订阅采集路线的情况
/// </summary>
internal sealed record ControlSubscription
{
    /// <summary>编号，每次递增，BetterGI 重启后重新计数</summary>
    public long Id { get; init; }

    /// <summary>是否还在下载或导入</summary>
    public bool Running { get; init; }

    /// <summary>进行中时，正在做什么</summary>
    public string? Progress { get; init; }

    /// <summary>是否被客户端取消</summary>
    public bool Cancelled { get; init; }

    /// <summary>没能完成的原因</summary>
    public string? Problem { get; init; }

    /// <summary>这次新订阅的分类。原来就有路线的，和下载期间用户自己加了路线的，都不动，所以可能是空的</summary>
    public IReadOnlyList<string> Added { get; init; } = [];
}

/// <summary>
/// 一条路线或一个脚本的结果
/// </summary>
/// <param name="Name">请求里给的路径或名称</param>
/// <param name="Status">succeeded 走完全程或脚本没有报错，failed 中途失败，handoff AI 脚本停下来等交接，not_run 没有轮到</param>
internal sealed record ControlRunResult(string Name, string Status);

/// <summary>
/// 一种物品的数量
/// </summary>
/// <param name="Name">物品名称</param>
/// <param name="Count">数量，不确定时为 null</param>
/// <param name="Status">counted 数到了，not_found 背包里没看到（没有，或图标没认出来），unreadable 找到了但数字没认出，unknown_item 不认识这个名称</param>
internal sealed record ControlItemCount(string Name, int? Count, string Status)
{
    /// <summary>整理计数任务的结果。没看到的不当成 0，由客户端判断</summary>
    internal static ControlItemCount From(string name, bool isKnown, IReadOnlyDictionary<string, int> counts)
    {
        if (!isKnown)
        {
            return new ControlItemCount(name, null, "unknown_item");
        }

        if (!counts.TryGetValue(name, out var count))
        {
            return new ControlItemCount(name, null, "not_found");
        }

        // 计数任务用负数表示数字没认出
        return count < 0 ? new ControlItemCount(name, null, "unreadable") : new ControlItemCount(name, count, "counted");
    }
}

/// <summary>
/// 截取画面的参数
/// </summary>
internal sealed record ControlFrameRequest
{
    /// <summary>是否叠坐标网格</summary>
    public bool Grid { get; init; } = true;

    /// <summary>要看的区域 [左, 上, 右, 下]，以整张画面归一化到 0–1000。不填为整张画面</summary>
    public int[]? Region { get; init; }

    /// <summary>输出图像的最大宽度</summary>
    public int MaxWidth { get; init; } = 1536;

    /// <summary>压得更小，字还看得清。宽度仍由 <see cref="MaxWidth"/> 决定</summary>
    public bool SmallImage { get; init; }

    /// <summary>帧数。大于 1 时把各帧拼成一张图</summary>
    public int Frames { get; init; } = 1;

    /// <summary>多帧时，首尾两帧间隔的秒数</summary>
    public double Seconds { get; init; }

    /// <summary>调整过参数时的说明，随结果告诉客户端</summary>
    [JsonIgnore]
    public IReadOnlyList<string> Notes { get; init; } = [];
}

/// <summary>
/// 截取画面的结果
/// </summary>
internal sealed class ControlFrame
{
    /// <summary>递增的帧编号</summary>
    public long FrameId { get; init; }

    /// <summary>从截图到答复经过的毫秒数</summary>
    public int AgeMs { get; init; }

    /// <summary>截图时游戏窗口是否在前台</summary>
    public bool Foreground { get; init; }

    /// <summary>是否有任务正在运行</summary>
    public bool TaskRunning { get; init; }

    /// <summary>游戏画面的实际宽度</summary>
    public int GameWidth { get; init; }

    /// <summary>游戏画面的实际高度</summary>
    public int GameHeight { get; init; }

    /// <summary>从画面读出的状态。多帧时取最后一帧</summary>
    public FrameState State { get; init; } = new();

    /// <summary>提醒可能的问题，没有时为 null</summary>
    public IReadOnlyList<string>? Warnings { get; init; }

    /// <summary>每一帧相对第一帧的秒数</summary>
    public IReadOnlyList<double> FrameSeconds { get; init; } = [];

    /// <summary>图像类型</summary>
    public string MimeType { get; init; } = "image/jpeg";

    /// <summary>图像宽度</summary>
    public int ImageWidth { get; init; }

    /// <summary>图像高度</summary>
    public int ImageHeight { get; init; }

    /// <summary>Base64 编码的图像</summary>
    public string Image { get; init; } = string.Empty;
}

/// <summary>
/// 动作的结果
/// </summary>
internal sealed class ControlActResult
{
    /// <summary>是否按计划做完。只表示输入已发出，是否生效要看 <see cref="Details"/> 和画面</summary>
    public bool Completed { get; init; }

    /// <summary>提前停止的原因，见 <see cref="ActionStopReasons"/></summary>
    public string? StopReason { get; init; }

    /// <summary>各动作自己的结果，读不出的为 null</summary>
    public IReadOnlyDictionary<string, object?> Details { get; init; } = new Dictionary<string, object?>();

    /// <summary>附带的画面，至少一张</summary>
    public IReadOnlyList<ControlActFrame> Frames { get; init; } = [];
}

/// <summary>
/// 动作附带的一张画面
/// </summary>
/// <param name="Label">截取时机：after 动作之后，elemental_sight 元素视野中，before_release 射出前，after_shot 射出后，around 环顾时，clock 调时间点确认之前</param>
/// <param name="Frame">画面和状态</param>
internal sealed record ControlActFrame(string Label, ControlFrame Frame);

/// <summary>
/// 抬起按键的结果
/// </summary>
/// <param name="WasActing">收到请求时是否有动作在进行</param>
/// <param name="ReleasedKeys">动作当时按住的键</param>
internal sealed record ControlReleaseResult(bool WasActing, IReadOnlyList<string> ReleasedKeys);

/// <summary>
/// 一次请求的答复
/// </summary>
/// <param name="Envelope">发回客户端的消息</param>
/// <param name="AfterSent">答复发出后才执行的动作，用于退出程序</param>
internal sealed record ControlReply(InstanceIpcEnvelope Envelope, Action? AfterSent = null);

/// <summary>
/// 可以原样告诉客户端的失败
/// </summary>
internal sealed class ControlException(string code, string message, Exception? innerException = null) : Exception(message, innerException)
{
    /// <summary>供程序判断的错误码</summary>
    internal string Code { get; } = code;
}
