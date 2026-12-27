using System.Collections.Generic;
using BetterGenshinImpact.GameTask.Actions;

namespace BetterGenshinImpact.GameTask.Recording;

/// <summary>
/// 某一刻看到的游戏状态。录制以它为主干，不看键鼠，所以人在玩、脚本在跑、AI 在操控时录法都一样。
/// 读不出的一律为 null，不猜
/// </summary>
internal sealed record RecordSample
{
    /// <summary>从开始录算起的秒数</summary>
    public double T { get; init; }

    /// <summary>所处界面，见 FrameScenes</summary>
    public string Scene { get; init; } = string.Empty;

    /// <summary>游戏坐标。原始记录里没有，认好了从 <see cref="RecordPosition"/> 补上，认不出来的一直为 null</summary>
    public double? X { get; init; }

    public double? Y { get; init; }

    /// <summary>坐标在哪张地图上，与路线里的 map_name 相同。没有坐标时为 null</summary>
    public string? Map { get; init; }

    /// <summary>定位的可信度，0–1。整理时不用，用来核对定位为什么认错</summary>
    public double? Confidence { get; init; }

    /// <summary>镜头朝向，正北 0，顺时针。爬墙要按它转到正对着墙，坐标看不出来</summary>
    public double? Yaw { get; init; }

    /// <summary>攀爬或滑翔，见 FrameMotions</summary>
    public string? Motion { get; init; }

    /// <summary>交互提示的文字，对话里是高亮的选项，没有时为 null</summary>
    public string? Prompt { get; init; }

    /// <summary>对话里的全部选项，没有选项时为 null</summary>
    public IReadOnlyList<ScreenText>? Options { get; init; }

    /// <summary>对话里光标的位置 [x, y]，0–1000，没有显示光标时为 null。用鼠标点的是哪个选项只能靠它，高亮只跟着 W、S 键和滚轮走</summary>
    public int[]? Cursor { get; init; }

    /// <summary>出战角色的编号</summary>
    public int? Slot { get; init; }

    /// <summary>画面上有几条敌人血条</summary>
    public int Enemies { get; init; }

    /// <summary>左上角的任务文字，一行一句，不含距离。这一刻没有读时为 null</summary>
    public string? Quest { get; init; }

    /// <summary>站着没动，小地图和这一刻存下的一样，没有另存。自己存了一张，或者没有小地图的，为 null</summary>
    public double? MiniMap { get; init; }

    /// <summary>它的小地图存在哪一刻的名下</summary>
    internal double MiniMapTime => MiniMap ?? T;
}

/// <summary>
/// 某一刻的位置，与同一时刻的样本对应。它是从小地图算出来的，可以随时重算，所以不和原始记录放在一起
/// </summary>
/// <param name="T">样本的时刻</param>
/// <param name="X">游戏坐标</param>
/// <param name="Y">游戏坐标</param>
/// <param name="Confidence">定位的可信度，0–1，给不出时为 null</param>
/// <param name="Map">在哪张地图上，不写时为开头信息里的那张</param>
internal sealed record RecordPosition(double T, double X, double Y, double? Confidence, string? Map = null);

/// <summary>
/// 录制的最后一行
/// </summary>
/// <param name="T">录到哪一刻</param>
/// <param name="Problem">自己停下的原因，用户结束的为 null</param>
internal sealed record RecordEnd(double T, string? Problem);

/// <summary>
/// 某一刻发生的事。与样本在同一条时间线上，AI 跑图时由控制口的动作补充
/// </summary>
internal sealed record RecordEvent
{
    /// <summary>手动标记：这里要停下来处理</summary>
    internal const string Mark = "mark";

    /// <summary>MCP 经控制口做了一个动作。时刻是做完、画面稳定并截好图的时候，不是按下的时候</summary>
    internal const string McpAction = "mcp_action";

    /// <summary>从开始录算起的秒数</summary>
    public double T { get; init; }

    public string Kind { get; init; } = string.Empty;

    /// <summary>标记的说明</summary>
    public string? Message { get; init; }

    /// <summary>控制口做的动作</summary>
    public GameAction? Action { get; init; }

    /// <summary>动作有没有按计划做完</summary>
    public bool? Completed { get; init; }
}

/// <summary>
/// 队伍里的一个角色
/// </summary>
/// <param name="Slot">编号</param>
/// <param name="Name">角色名</param>
/// <param name="Body">体型，查不到时为 null</param>
internal sealed record RecordedCharacter(int Slot, string Name, string? Body);

/// <summary>
/// 一次录制的开头信息
/// </summary>
internal sealed record RecordHeader
{
    /// <summary>2 起小地图都留着，站着没动时的几张一样的只留一张；录完有结束行。更早的为 0</summary>
    internal const int CurrentFormat = 2;

    public int Format { get; init; }

    /// <summary>用户起的名称，没起时为 null</summary>
    public string? Name { get; init; }

    public System.DateTimeOffset StartedAt { get; init; }

    public string? GameVersion { get; init; }

    public string BgiVersion { get; init; } = string.Empty;

    /// <summary>先在哪张地图上认位置，认不出再换别的</summary>
    public string MapName { get; init; } = string.Empty;

    public string MapMatchMethod { get; init; } = string.Empty;

    public IReadOnlyList<RecordedCharacter> Party { get; init; } = [];
}

/// <summary>
/// 写进脚本包的录制信息。换账号、换队伍回放时，用来提醒体型和能力可能不同
/// </summary>
internal sealed record RecordingInfo
{
    public System.DateTimeOffset RecordedAt { get; init; }

    public string? GameVersion { get; init; }

    public string? BgiVersion { get; init; }

    /// <summary>主要在哪张地图</summary>
    public string? MapName { get; init; }

    /// <summary>录了多少秒</summary>
    public double Seconds { get; init; }

    /// <summary>任务阶段，取自任务文字</summary>
    public IReadOnlyList<string>? Stages { get; init; }

    public IReadOnlyList<RecordedCharacter>? Party { get; init; }

    /// <summary>录制时大部分时间出战的角色</summary>
    public RecordedCharacter? MainCharacter { get; init; }

    /// <summary>打怪时出手的角色，出战最久的在前。回放时只用他们打，删掉就用整支队伍</summary>
    public IReadOnlyList<string>? Fighters { get; init; }

    /// <summary>路上用到的能力：climb 攀爬、glide 滑翔、fight 战斗</summary>
    public IReadOnlyList<string>? Needs { get; init; }

    /// <summary>整理时认不准的地方</summary>
    public IReadOnlyList<string>? Warnings { get; init; }

    private static readonly IReadOnlyDictionary<string, string> NeedNames = new Dictionary<string, string>
    {
        ["climb"] = "攀爬", ["glide"] = "滑翔", ["fight"] = "战斗"
    };

    /// <summary>回放前给用户和模型的提醒，没有可提醒的时为 null</summary>
    internal string? Describe()
    {
        var parts = new List<string>();
        if (MainCharacter is { } main)
        {
            parts.Add($"录制时主要用{main.Name}{(main.Body is { } body ? $"（{body}）" : string.Empty)}");
        }

        var needs = new List<string>();
        foreach (var need in Needs ?? [])
        {
            needs.Add(NeedNames.TryGetValue(need, out var name) ? name : need);
        }

        if (needs.Count > 0)
        {
            parts.Add($"路上需要{string.Join("、", needs)}");
        }

        if (Fighters is { Count: > 0 } fighters)
        {
            parts.Add($"打怪只用{string.Join("、", fighters)}");
        }

        return parts.Count == 0 ? null : $"这是录制的脚本：{string.Join("，", parts)}。现在的角色体型或能力不同时，可能卡在地形上。";
    }
}
