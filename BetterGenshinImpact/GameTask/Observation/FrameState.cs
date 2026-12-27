using Newtonsoft.Json;

namespace BetterGenshinImpact.GameTask.Observation;

/// <summary>
/// 从一帧画面里读出的状态。读不出的一律为 null，不猜
/// </summary>
internal sealed class FrameState
{
    /// <summary>所处界面，取值见 <see cref="FrameScenes"/></summary>
    public string Scene { get; init; } = FrameScenes.Unknown;

    /// <summary>镜头朝向，正北为 0，顺时针增加。小地图不可见或看不清时为 null</summary>
    [JsonProperty(NullValueHandling = NullValueHandling.Include)]
    public double? YawDeg { get; init; }

    /// <summary>交互键旁的文字，对话里是高亮的选项。没有交互键时为 null，有交互键但文字没认出时为空字符串</summary>
    [JsonProperty(NullValueHandling = NullValueHandling.Include)]
    public string? InteractPrompt { get; init; }

    /// <summary>交互键的纵向位置，占画面高度的千分比。并列的提示多一条少一条，它就会挪动。没有交互键时为 null</summary>
    [JsonIgnore]
    public int? InteractPromptY { get; init; }

    /// <summary>出战角色的编号（1–4）</summary>
    [JsonProperty(NullValueHandling = NullValueHandling.Include)]
    public int? ActiveCharacter { get; init; }

    /// <summary>特殊的移动状态，取值见 <see cref="FrameMotions"/>。平常走路、站立时为 null</summary>
    public string? Motion { get; init; }

    /// <summary>出战角色的血条已经变红。没变红或看不到血条时为 null</summary>
    public bool? LowHealth { get; init; }

    /// <summary>画面是否几乎是纯色，没有可看的内容</summary>
    public bool Blank { get; init; }
}

/// <summary>
/// 特殊的移动状态
/// </summary>
internal static class FrameMotions
{
    /// <summary>攀在墙、树或物体上</summary>
    internal const string Climb = "climb";

    /// <summary>展开风之翼滑翔</summary>
    internal const string Glide = "glide";
}

/// <summary>
/// 界面类别
/// </summary>
internal static class FrameScenes
{
    /// <summary>大世界，可以移动</summary>
    internal const string World = "world";

    /// <summary>秘境内</summary>
    internal const string Domain = "domain";

    /// <summary>剧情对话</summary>
    internal const string Dialog = "dialog";

    /// <summary>大地图</summary>
    internal const string Map = "map";

    /// <summary>带关闭按钮的界面</summary>
    internal const string Menu = "menu";

    /// <summary>角色倒下，等待复苏</summary>
    internal const string Defeated = "defeated";

    /// <summary>加载画面</summary>
    internal const string Loading = "loading";

    /// <summary>认不出，包括过场动画和转场</summary>
    internal const string Unknown = "unknown";
}
