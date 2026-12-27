using System.Collections.Generic;
using System.IO;
using System.Linq;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Recording;

namespace BetterGenshinImpact.Service.Control;

/// <summary>
/// 把整理好的录制存成脚本包，存完马上查一遍能不能分享。只提醒，不改也不删文件：自己回放用不着干净
/// </summary>
internal static class RecordedScriptSaver
{
    /// <summary>最多逐条列出几处，其余的只说总数</summary>
    internal const int MaxListedIssues = 10;

    /// <summary>分成几个脚本时，每个的名称</summary>
    internal static string GetPartName(string name, int index) => index == 0 ? name : $"{name}-{index + 1}";

    /// <summary>用录制时给的名称或第一段任务起名。不覆盖已有的脚本，重名时加编号</summary>
    /// <param name="folder">存放 AI 脚本的文件夹</param>
    /// <param name="header">录制的开头信息</param>
    /// <param name="scripts">按顺序跑的脚本，至少一个</param>
    internal static string GetFreeName(string folder, RecordHeader header, IReadOnlyList<RecordedScript> scripts)
    {
        var name = RecordingBuilder.ToFileName(header.Name ?? scripts[0].Info.Stages?[0] ?? string.Empty);
        if (name.Length == 0)
        {
            name = $"录制 {header.StartedAt:MMdd-HHmm}";
        }
        else if (ControlInput.IsDeviceName(name))
        {
            // 截短后可能正好剩下 CON 这类名称，存不下来，再整理多少次都一样
            name = RecordingBuilder.ToFileName($"录制 {name}");
        }

        return Enumerable.Range(1, int.MaxValue).Select(x => x == 1 ? name : $"{name}({x})")
            .First(x => Enumerable.Range(0, scripts.Count).All(i => !Exists(GetPartName(x, i))));

        bool Exists(string part) => Directory.Exists(Path.Combine(folder, part)) || File.Exists(Path.Combine(folder, part + ".json"));
    }

    /// <param name="folder">存放 AI 脚本的文件夹</param>
    /// <param name="name">脚本名称，不能和已有的重名</param>
    /// <param name="scripts">按顺序跑的脚本，至少一个</param>
    internal static ControlRecordResult Save(string folder, string name, IReadOnlyList<RecordedScript> scripts)
    {
        var store = new AiScriptStore(folder);
        var saved = scripts.Select((script, i) => store.Save(
            new ControlAiScript { Name = GetPartName(name, i), Description = script.Description, Steps = script.Steps, Recording = script.Info },
            new AiScriptFiles { Paths = script.Paths })).ToList();
        var handoffs = scripts.SelectMany(x => x.Steps).Where(x => x.Kind == GameActionKinds.Handoff).Select(x => x.Message!).ToList();

        // 名称本身可能就是问题所在，所以只说第几个脚本
        var issues = saved.SelectMany((script, i) => ScriptPackageInspector.Inspect(Path.Combine(folder, script.Name))
            .Select(x => $"{(saved.Count > 1 ? $"第 {i + 1} 个脚本的 " : string.Empty)}{x.File}，{x.Message}")).ToList();
        var info = scripts[0].Info;
        if (issues.Count > 0)
        {
            info = info with
            {
                Warnings =
                [
                    .. info.Warnings ?? [],
                    $"有 {issues.Count} 处不适合分享给别人，自己回放不受影响，文件没有改动。",
                    .. issues.Take(MaxListedIssues).Select(x => $"分享前要处理：{x}")
                ]
            };
        }

        return new ControlRecordResult(saved, handoffs, info) { Shareable = issues.Count == 0 };
    }
}
