using System;
using System.Collections.Generic;
using System.IO;
using BetterGenshinImpact.Service.Instance;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.Service.Control;

/// <summary>
/// AI 脚本的存取。一个脚本一个文件，放在 User\McpScripts，与用户的路线和 JS 脚本分开
/// </summary>
/// <param name="folder">存放的文件夹</param>
internal sealed class AiScriptStore(string folder)
{
    /// <summary>保存。同名的旧脚本会被覆盖，便于改了再跑</summary>
    internal ControlAiScriptSaved Save(ControlAiScript script, IReadOnlyList<string> notes)
    {
        var path = GetPath(script.Name!);
        var replaced = File.Exists(path);
        Directory.CreateDirectory(folder);
        var json = JObject.FromObject(script with { SavedAt = DateTimeOffset.Now }, InstanceIpcProtocol.Serializer).ToString(Formatting.Indented);
        // 先写临时文件再替换，写到一半出错也不会留下坏文件
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, json);
        File.Move(temporary, path, true);
        return new ControlAiScriptSaved(script.Name!, replaced, script.Steps!.Count, notes.Count > 0 ? notes : null);
    }

    /// <summary>读取并重新检查。文件可能被手改过，所以和保存时一样查一遍</summary>
    internal (ControlAiScript Script, IReadOnlyList<string> Notes) Load(string name)
    {
        var path = GetPath(ControlInput.CheckAiScriptName(name));
        if (!File.Exists(path))
        {
            throw new ControlException("script_not_found", $"没有这个 AI 脚本：{name}");
        }

        ControlAiScript? script;
        try
        {
            script = JToken.Parse(File.ReadAllText(path)).ToObject<ControlAiScript>(InstanceIpcProtocol.Serializer);
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            throw new ControlException("script_invalid", $"AI 脚本读取失败：{exception.Message}");
        }

        if (script is null)
        {
            throw new ControlException("script_invalid", "AI 脚本是空的。");
        }

        try
        {
            // 文件名为准，文件里的名称可能和文件名不同
            return ControlInput.CheckAiScript(script with { Name = Path.GetFileNameWithoutExtension(path) });
        }
        catch (ControlException exception)
        {
            throw new ControlException("script_invalid", $"AI 脚本不能运行：{exception.Message}");
        }
    }

    private string GetPath(string name) => Path.Combine(folder, ControlInput.CheckAiScriptName(name) + ".json");
}
