using System.Collections.Generic;
using BetterGenshinImpact.GameTask.Recording;

namespace BetterGenshinImpact.Service.Control;

/// <summary>
/// 自动录制的参数。各操作只用自己需要的字段
/// </summary>
internal sealed class ControlRecordRequest
{
    /// <summary>录好后的脚本名称，不给时用任务文字</summary>
    public string? Name { get; init; }

    /// <summary>标记的说明：这里要做什么</summary>
    public string? Message { get; init; }

    /// <summary>要重新整理的记录，不给时为最近一次</summary>
    public string? Session { get; init; }
}

/// <summary>
/// 自动录制的情况。除了 <see cref="Enabled"/>、<see cref="Jobs"/> 和 <see cref="Unfinished"/>，都只说正在录的这一次
/// </summary>
internal sealed record ControlRecording
{
    /// <summary>用户是否打开了自动录制。只能看，控制口不能改</summary>
    public bool Enabled { get; init; }

    /// <summary>是否正在录。自己停下时变成 false，原因在 <see cref="Jobs"/> 里</summary>
    public bool Active { get; init; }

    /// <summary>录了多少秒</summary>
    public double? Seconds { get; init; }

    /// <summary>现在能不能认出角色在哪。认不出也照样录，录完再认</summary>
    public bool? Located { get; init; }

    /// <summary>最近读到的任务文字</summary>
    public string? Quest { get; init; }

    /// <summary>正在录时出了什么问题，例如磁盘写不进去、截不到画面。录制还在继续</summary>
    public string? Problem { get; init; }

    /// <summary>在后台整理的和刚整理完的，最近的在后。重启 BetterGI 后清空</summary>
    public IReadOnlyList<ControlRecordJob> Jobs { get; init; } = [];

    /// <summary>还没存成脚本的录制，可以重新整理，最近的在后。重启后也在</summary>
    public IReadOnlyList<string>? Unfinished { get; init; }
}

/// <summary>
/// 停止录制或重新整理的答复。脚本在后台整理，进度和结果看 <see cref="ControlRecording.Jobs"/>
/// </summary>
/// <param name="Session">这次录制的名称</param>
/// <param name="Pending">还有几处位置没认</param>
/// <param name="Problem">录的时候出了什么问题</param>
internal sealed record ControlRecordStopped(string Session, int Pending, string? Problem);

/// <summary>
/// 把一次录制整理成脚本的进度和结果
/// </summary>
internal sealed record ControlRecordJob
{
    /// <summary>录制的名称，重新整理时用</summary>
    public string Session { get; init; } = string.Empty;

    /// <summary>还在整理</summary>
    public bool Running { get; init; }

    /// <summary>还有几处位置没认，整理完就没有这一项</summary>
    public int? Pending { get; init; }

    /// <summary>存成的脚本包，按顺序跑。没存成时为 null</summary>
    public IReadOnlyList<ControlAiScriptSaved>? Scripts { get; init; }

    /// <summary>回放到这些地方会停下来，要 AI 或用户处理</summary>
    public IReadOnlyList<string>? Handoffs { get; init; }

    /// <summary>录制信息，含体型、需要的能力、整理时的提醒，以及分享前要处理的地方</summary>
    public RecordingInfo? Info { get; init; }

    /// <summary>自检没查出不适合分享的内容。没存成脚本，或是以前的版本整理的，为 null</summary>
    public bool? Shareable { get; init; }

    /// <summary>录的时候出了什么问题、有没有地图没加载成，或为什么没存成脚本。前两种可以和脚本一起出现</summary>
    public string? Problem { get; init; }
}

/// <summary>
/// 存成的脚本包
/// </summary>
internal sealed record ControlRecordResult(IReadOnlyList<ControlAiScriptSaved> Scripts, IReadOnlyList<string> Handoffs, RecordingInfo Info)
{
    /// <summary>自检没查出不适合分享的内容，没有自检过为 null</summary>
    internal bool? Shareable { get; init; }
}
