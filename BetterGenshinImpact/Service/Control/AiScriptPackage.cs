using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.Service.Instance;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OpenCvSharp;

namespace BetterGenshinImpact.Service.Control;

/// <summary>
/// 读取并检查脚本包的文件夹。包可能是别人给的，所以只收固定几处的 JSON、PNG 和说明文字，
/// 多出别的文件就不运行；步骤里只能写名称，从这里列出的文件中找，碰不到文件夹外面
/// </summary>
internal static class AiScriptPackage
{
    /// <summary>主流程的文件名，格式与单个 AI 脚本相同</summary>
    internal const string ProcessFile = "process.json";

    internal const string CommandsFolder = "commands";

    internal const string PathsFolder = "paths";

    internal const string ImagesFolder = "templates";

    /// <summary>每种文件最多几个</summary>
    internal const int MaxFiles = 50;

    private const int MaxFileBytes = 4 * 1024 * 1024;

    /// <summary>图里的颜色起伏小于它就当成纯色，拿去找会到处都像</summary>
    private const double MinDeviation = 4;

    private static readonly IReadOnlyDictionary<string, string> Folders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [CommandsFolder] = ".json",
        [PathsFolder] = ".json",
        [ImagesFolder] = ".png"
    };

    /// <summary>读取全部附带内容，由调用方释放</summary>
    internal static AiScriptAssets Read(string folder)
    {
        var assets = new AiScriptAssets();
        try
        {
            var root = new DirectoryInfo(folder);
            EnsureNotLink(root);
            foreach (var entry in root.EnumerateFileSystemInfos())
            {
                EnsureNotLink(entry);
                if (entry is DirectoryInfo child)
                {
                    Require(Folders.ContainsKey(child.Name), $"脚本包里有不认识的文件夹：{child.Name}。只能有 {string.Join("、", Folders.Keys)}。");
                    ReadFolder(child, assets);
                }
                else if (entry.Name.Equals(ProcessFile, StringComparison.OrdinalIgnoreCase))
                {
                    EnsureReadable((FileInfo)entry, entry.Name);
                }
                else
                {
                    Require(IsNote(entry), NotAllowed(entry.Name));
                }
            }

            return assets;
        }
        catch
        {
            assets.Dispose();
            throw;
        }
    }

    /// <summary>解析一条自定义指令</summary>
    private static AiScriptCommand ReadCommand(string name, string json)
    {
        try
        {
            var command = JToken.Parse(json).ToObject<AiScriptCommand>(InstanceIpcProtocol.Serializer);
            Require(command is not null, $"指令“{name}”是空的。");
            Require(command!.Params?.Any(x => x is null) != true, $"指令“{name}”的 params 里有空的。");
            return command;
        }
        catch (JsonException exception)
        {
            throw Invalid($"指令“{name}”读不出来：{exception.Message}");
        }
    }

    /// <summary>确认是一条路线。内容由 BetterGI 的地图追踪解释，这里只看样子</summary>
    internal static void CheckPath(string name, string json)
    {
        try
        {
            Require(JToken.Parse(json) is JObject path && path["positions"] is JArray { Count: > 0 }, $"路线“{name}”里没有路径点。");
        }
        catch (JsonException exception)
        {
            throw Invalid($"路线“{name}”读不出来：{exception.Message}");
        }
    }

    /// <summary>解码识别图，由调用方释放</summary>
    internal static Mat DecodeImage(string name, byte[] png)
    {
        var image = Cv2.ImDecode(png, ImreadModes.Color);
        try
        {
            Require(!image.Empty(), $"识别图“{name}”读不出来。");
            Require(image.Width is >= 8 and <= ImageMatch.ReferenceWidth && image.Height is >= 8 and <= 1080,
                $"识别图“{name}”是 {image.Width}×{image.Height}，应按 1920×1080 的画面裁，边长不小于 8。");
            Cv2.MeanStdDev(image, out _, out var deviation);
            Require(deviation.Val0 + deviation.Val1 + deviation.Val2 >= MinDeviation * 3,
                $"识别图“{name}”几乎是纯色，画面上到处都像它，请裁有图案或文字的地方。");
            return image;
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }

    private static void ReadFolder(DirectoryInfo folder, AiScriptAssets assets)
    {
        var extension = Folders[folder.Name];
        var count = 0;
        foreach (var entry in folder.EnumerateFileSystemInfos())
        {
            EnsureNotLink(entry);
            if (IsNote(entry))
            {
                continue;
            }

            var label = $"{folder.Name}/{entry.Name}";
            Require(entry is FileInfo && entry.Extension.Equals(extension, StringComparison.OrdinalIgnoreCase), NotAllowed(label));
            EnsureReadable((FileInfo)entry, label);
            Require(++count <= MaxFiles, $"脚本包的 {folder.Name} 里最多 {MaxFiles} 个文件。");
            var name = Path.GetFileNameWithoutExtension(entry.Name);
            switch (folder.Name.ToLowerInvariant())
            {
                case CommandsFolder:
                    assets.Commands[name] = ReadCommand(name, File.ReadAllText(entry.FullName));
                    break;

                case PathsFolder:
                    CheckPath(name, File.ReadAllText(entry.FullName));
                    assets.Paths[name] = entry.FullName;
                    break;

                default:
                    assets.Images[name] = DecodeImage(name, File.ReadAllBytes(entry.FullName));
                    break;
            }
        }
    }

    private static bool IsNote(FileSystemInfo entry) => entry is FileInfo && entry.Extension.ToLowerInvariant() is ".txt" or ".md";

    /// <summary>读之前先看是不是链接、有没有大得离谱：别人给的文件可能把内存撑满。单个脚本也用它</summary>
    /// <param name="file">要读的文件</param>
    /// <param name="label">提示里怎么称呼它</param>
    internal static void EnsureReadable(FileInfo file, string label)
    {
        EnsureNotLink(file);
        Require(file.Length <= MaxFileBytes, $"{label} 太大，单个文件不超过 {MaxFileBytes / 1024 / 1024} MB。");
    }

    /// <summary>链接可能指到文件夹外面。网盘的占位文件不算链接</summary>
    private static void EnsureNotLink(FileSystemInfo entry) => Require(entry.LinkTarget is null, $"{entry.Name} 是一个链接，不能使用。");

    private static string NotAllowed(string name) => $"脚本包里有不该有的文件：{name}。只能放 JSON、PNG 和 txt、md 说明，删掉它再运行。";

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw Invalid(message);
        }
    }

    private static ControlException Invalid(string message) => new("script_invalid", message);
}
