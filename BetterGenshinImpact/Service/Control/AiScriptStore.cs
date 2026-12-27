using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Recording;
using BetterGenshinImpact.Service.Instance;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.Service.Control;

/// <summary>
/// AI 脚本的存取，放在 User\McpScripts，与用户的路线和 JS 脚本分开。
/// 单个脚本是一个文件；带自定义指令、路线或识别图的是一个文件夹，见 <see cref="AiScriptPackage"/>
/// </summary>
/// <param name="folder">存放的文件夹</param>
internal sealed class AiScriptStore(string folder)
{
    /// <summary>同时只有一处在存或读。几个客户端、录制整理会各用各的实例，所以全程序共用一把锁</summary>
    private static readonly object Lock = new();

    private readonly AiScriptBackups _backups = new(folder);

    /// <summary>
    /// 检查并保存。同名的旧脚本先备份再覆盖，便于改了再跑；同名的是脚本包时只换主流程和这次给的文件，其余不动
    /// </summary>
    /// <param name="script">还没检查过的脚本</param>
    /// <param name="files">一起保存的文件，给了就存成脚本包</param>
    internal ControlAiScriptSaved Save(ControlAiScript script, AiScriptFiles? files = null)
    {
        lock (Lock)
        {
            return SaveOnce(script, files);
        }
    }

    private ControlAiScriptSaved SaveOnce(ControlAiScript script, AiScriptFiles? files)
    {
        var name = ControlInput.CheckAiScriptName(script.Name);
        var (file, package) = (GetFile(name), GetPackage(name));
        var process = Path.Combine(package, AiScriptPackage.ProcessFile);
        var replaced = File.Exists(file) || File.Exists(process);
        var isPackage = files is not null || Directory.Exists(package);
        using var assets = Directory.Exists(package) ? AiScriptPackage.Read(package) : new AiScriptAssets();
        files?.AddTo(assets, package);
        var (checkedScript, notes) = ControlInput.CheckAiScript(script with { Recording = script.Recording ?? ReadRecording(process) }, assets);

        // 全部检查过才写，没备份成就不写；主流程最后写，写到一半断电时旧的主流程还在，Load 照样能用
        var json = JObject.FromObject(checkedScript with { SavedAt = DateTimeOffset.Now }, InstanceIpcProtocol.Serializer).ToString(Formatting.Indented);
        var backup = _backups.Keep(name);
        try
        {
            files?.Write(folder, package);
            WriteFile(folder, isPackage ? process : file, Encoding.UTF8.GetBytes(json));
            if (isPackage)
            {
                File.Delete(file);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            if (_backups.TryRestore(name, backup))
            {
                throw;
            }

            throw new ControlException("save_failed", $"AI 脚本没能保存：{exception.Message}脚本包 {package} 里新旧混在一起，没能恢复，"
                                                      + (backup is null ? "请把它删掉再存。" : $"原来的整份备份在 {backup}。"));
        }

        if (backup is not null)
        {
            _backups.Finish(name);
        }

        return new ControlAiScriptSaved(name, replaced, checkedScript.Steps!.Count, notes.Count > 0 ? notes : null)
        {
            Backup = backup,
            Commands = isPackage ? assets.Commands.Keys.ToList() : null,
            Paths = isPackage ? assets.Paths.Keys.ToList() : null,
            Images = isPackage ? assets.Images.Keys.ToList() : null
        };
    }

    /// <summary>读取并重新检查。文件可能被手改过，或是别人给的，所以和保存时一样查一遍</summary>
    /// <returns>可以直接执行的脚本、调整说明，以及附带内容，由调用方释放</returns>
    internal (ControlAiScript Script, IReadOnlyList<string> Notes, AiScriptAssets Assets) Load(string name)
    {
        lock (Lock)
        {
            return LoadOnce(name);
        }
    }

    private (ControlAiScript Script, IReadOnlyList<string> Notes, AiScriptAssets Assets) LoadOnce(string name)
    {
        name = ControlInput.CheckAiScriptName(name);
        var (path, package) = (GetFile(name), GetPackage(name));
        var process = Path.Combine(package, AiScriptPackage.ProcessFile);
        // 单个脚本改存成脚本包，写到一半出了错：包里还没有主流程，接着用原来的单个脚本
        var isIncomplete = Directory.Exists(package) && !File.Exists(process) && File.Exists(path);
        AiScriptAssets? assets = null;
        try
        {
            if (Directory.Exists(package) && !isIncomplete)
            {
                assets = AiScriptPackage.Read(package);
                path = process;
            }

            if (!File.Exists(path))
            {
                throw new ControlException("script_not_found", assets is null ? $"没有这个 AI 脚本：{name}" : $"脚本包“{name}”里没有 {AiScriptPackage.ProcessFile}。");
            }

            AiScriptPackage.EnsureReadable(new FileInfo(path), Path.GetFileName(path));
            var script = JToken.Parse(File.ReadAllText(path)).ToObject<ControlAiScript>(InstanceIpcProtocol.Serializer)
                         ?? throw new ControlException("script_invalid", "AI 脚本是空的。");
            assets ??= new AiScriptAssets();
            // 文件名为准，文件里的名称可能和文件名不同
            var (checkedScript, notes) = ControlInput.CheckAiScript(script with { Name = name }, assets);
            assets.Fighters = script.Recording?.Fighters;
            var reminders = new List<string>();
            if (isIncomplete)
            {
                reminders.Add($"脚本包“{name}”没有存完整，缺少 {AiScriptPackage.ProcessFile}，这次用的是原来的单个脚本。重新保存一次就好。");
            }

            if (script.Recording?.Describe() is { } reminder)
            {
                reminders.Add(reminder);
            }

            return (checkedScript, [.. reminders, .. notes], assets);
        }
        catch (Exception exception)
        {
            assets?.Dispose();
            throw exception switch
            {
                JsonException or IOException or UnauthorizedAccessException => new ControlException("script_invalid", $"AI 脚本读取失败：{exception.Message}"),
                ControlException { Code: "invalid_request" } => new ControlException("script_invalid", $"AI 脚本不能运行：{exception.Message}"),
                _ => exception
            };
        }
    }

    /// <summary>录出来的脚本改过再存时，保留原来的录制信息。读不出就算了</summary>
    private static RecordingInfo? ReadRecording(string process)
    {
        try
        {
            return File.Exists(process)
                ? JToken.Parse(File.ReadAllText(process)).ToObject<ControlAiScript>(InstanceIpcProtocol.Serializer)?.Recording
                : null;
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>先写临时文件再替换，写到一半出错也不会留下坏文件</summary>
    /// <param name="root">放临时文件的地方。在包外面：万一留下了，不会让整个包不能运行</param>
    /// <param name="path">写到哪里</param>
    /// <param name="content">内容</param>
    internal static void WriteFile(string root, string path, byte[] content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = Path.Combine(root, $"{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(temporary, content);
            File.Move(temporary, path, true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private string GetFile(string name) => Path.Combine(folder, name + ".json");

    private string GetPackage(string name) => Path.Combine(folder, name);
}

/// <summary>
/// 要写进脚本包的文件，内容已经取好
/// </summary>
internal sealed class AiScriptFiles
{
    /// <summary>自定义指令</summary>
    internal Dictionary<string, AiScriptCommand> Commands { get; init; } = [];

    /// <summary>路线的 JSON</summary>
    internal Dictionary<string, string> Paths { get; init; } = [];

    /// <summary>识别图的 PNG</summary>
    internal Dictionary<string, byte[]> Images { get; init; } = [];

    /// <summary>加进已有的内容里一起检查，同名的换掉</summary>
    internal void AddTo(AiScriptAssets assets, string package)
    {
        foreach (var (name, command) in Commands)
        {
            assets.Commands[name] = command;
        }

        foreach (var (name, json) in Paths)
        {
            AiScriptPackage.CheckPath(name, json);
            assets.Paths[name] = GetPath(package, name);
        }

        foreach (var (name, png) in Images)
        {
            var image = AiScriptPackage.DecodeImage(name, png);
            assets.Images.Remove(name, out var old);
            old?.Dispose();
            assets.Images[name] = image;
        }

        if (assets.Commands.Count > AiScriptPackage.MaxFiles || assets.Paths.Count > AiScriptPackage.MaxFiles || assets.Images.Count > AiScriptPackage.MaxFiles)
        {
            throw new ControlException("invalid_request", $"指令、路线、识别图各最多 {AiScriptPackage.MaxFiles} 个。");
        }
    }

    internal void Write(string root, string package)
    {
        foreach (var (name, command) in Commands)
        {
            var json = JObject.FromObject(command, InstanceIpcProtocol.Serializer).ToString(Formatting.Indented);
            AiScriptStore.WriteFile(root, Path.Combine(package, AiScriptPackage.CommandsFolder, name + ".json"), Encoding.UTF8.GetBytes(json));
        }

        foreach (var (name, json) in Paths)
        {
            AiScriptStore.WriteFile(root, GetPath(package, name), Encoding.UTF8.GetBytes(json));
        }

        foreach (var (name, png) in Images)
        {
            AiScriptStore.WriteFile(root, Path.Combine(package, AiScriptPackage.ImagesFolder, name + ".png"), png);
        }
    }

    private static string GetPath(string package, string name) => Path.Combine(package, AiScriptPackage.PathsFolder, name + ".json");
}
