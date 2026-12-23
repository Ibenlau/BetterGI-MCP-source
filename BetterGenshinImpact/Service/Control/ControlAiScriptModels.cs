using System;
using System.Collections.Generic;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Recording;

namespace BetterGenshinImpact.Service.Control;

/// <summary>
/// AI 脚本：模型看过画面后写下的一串动作，存在 User\McpScripts\名称.json；
/// 带有自定义指令、路线或识别图的是脚本包，存在 User\McpScripts\名称\process.json。
/// 保存和运行前都在控制口检查，所以手改过的、别人给的也照样受红线约束
/// </summary>
internal sealed record ControlAiScript
{
    /// <summary>文件格式</summary>
    public string Format { get; init; } = ControlInput.AiScriptFormat;

    /// <summary>名称，也是文件名</summary>
    public string? Name { get; init; }

    /// <summary>做什么用、在哪里用、开始前要站在哪里</summary>
    public string? Description { get; init; }

    /// <summary>由谁写的。控制口保存的一律是 ai</summary>
    public string GeneratedBy { get; init; } = "ai";

    /// <summary>保存时间</summary>
    public DateTimeOffset? SavedAt { get; init; }

    /// <summary>自动录制时的情况，不是录出来的为 null</summary>
    public RecordingInfo? Recording { get; init; }

    /// <summary>各个步骤</summary>
    public IReadOnlyList<GameAction>? Steps { get; init; }
}

/// <summary>
/// 随 AI 脚本一起保存的内容。给了任何一种就存成脚本包；同名的包里原有的其他内容不动
/// </summary>
internal sealed class ControlAiScriptParts
{
    /// <summary>自定义指令，按名称</summary>
    public Dictionary<string, AiScriptCommand>? Commands { get; init; }

    /// <summary>路线，按名称，值为相对 User\AutoPathing 的路径，复制一份进来</summary>
    public Dictionary<string, string>? Paths { get; init; }

    /// <summary>识别图，按名称，值为 [左, 上, 右, 下]，从当前画面上裁</summary>
    public Dictionary<string, int[]>? Images { get; init; }

    /// <summary>有没有内容</summary>
    internal bool IsEmpty => Commands is not { Count: > 0 } && Paths is not { Count: > 0 } && Images is not { Count: > 0 };
}

/// <summary>
/// 保存 AI 脚本的结果
/// </summary>
/// <param name="Name">名称</param>
/// <param name="Replaced">是否覆盖了同名的旧脚本</param>
/// <param name="Steps">顶层步数</param>
/// <param name="Notes">检查时调整过的地方</param>
internal sealed record ControlAiScriptSaved(string Name, bool Replaced, int Steps, IReadOnlyList<string>? Notes)
{
    /// <summary>脚本包里现有的指令。不是脚本包时为 null，下面两项相同</summary>
    public IReadOnlyList<string>? Commands { get; init; }

    /// <summary>脚本包里现有的路线</summary>
    public IReadOnlyList<string>? Paths { get; init; }

    /// <summary>脚本包里现有的识别图</summary>
    public IReadOnlyList<string>? Images { get; init; }

    /// <summary>这次裁下的识别图，从上到下拼成一张，Base64 编码的 JPEG，供客户端核对有没有裁准</summary>
    public string? Preview { get; init; }

    /// <summary>被换掉的旧脚本备份在哪个文件夹。原来没有同名脚本时为 null</summary>
    public string? Backup { get; init; }
}

/// <summary>
/// 取 AI 脚本截图的参数
/// </summary>
internal sealed class ControlAiScriptSnapRequest
{
    /// <summary>截图编号，从 0 开始</summary>
    public int Index { get; init; }
}
