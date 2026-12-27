using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Hashing;
using System.Linq;
using System.Text;
using BetterGenshinImpact.Service.Control;
using Newtonsoft.Json;
using Vanara.PInvoke;

namespace BetterGenshinImpact.GameTask.Recording;

/// <summary>
/// 不能分享的原因
/// </summary>
internal enum PackageIssueKind
{
    /// <summary>不在白名单里的文件，或者内容和扩展名对不上</summary>
    FileType,

    /// <summary>写着这台电脑上的路径</summary>
    LocalPath,

    /// <summary>账号、手机号、邮箱、密钥</summary>
    Personal,

    /// <summary>太大</summary>
    Size,

    /// <summary>指到了脚本包外面</summary>
    Traversal,

    /// <summary>读不出来，没法确认</summary>
    Unreadable
}

/// <summary>
/// 脚本包里的一处问题
/// </summary>
/// <param name="Kind">哪一类</param>
/// <param name="File">在哪个文件，相对脚本包的路径</param>
/// <param name="Message">怎么回事、在哪一处。不带查到的内容本身，免得又写进日志</param>
internal sealed record PackageIssue(PackageIssueKind Kind, string File, string Message);

/// <summary>
/// 脚本包分享出去之前的最后一道检查。只查不改：查到一处就不能分享，由调用方决定怎么办；读不出来的也算没通过。
/// 看不出图片画面里拍到了什么，识别图要由用户自己看一眼
/// </summary>
internal static class ScriptPackageInspector
{
    /// <summary>整个包最大多少字节</summary>
    internal const long MaxBytes = 2 * 1024 * 1024;

    private static readonly IReadOnlyDictionary<string, string> Folders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [AiScriptPackage.CommandsFolder] = ".json",
        [AiScriptPackage.PathsFolder] = ".json",
        [AiScriptPackage.ImagesFolder] = ".png"
    };

    /// <summary>这几项只能写包里的名称，写成路径就可能指到外面</summary>
    private static readonly HashSet<string> NameProperties = new(["file", "image", "command"], StringComparer.OrdinalIgnoreCase);

    /// <summary>只和画面有关的 PNG 数据块。文字说明、拍摄信息和别的私有数据块里可能带着路径或作者</summary>
    private static readonly HashSet<string> ImageChunks = ["IHDR", "PLTE", "IDAT", "IEND", "tRNS", "gAMA", "cHRM", "sRGB", "sBIT", "pHYs", "bKGD"];

    private static ReadOnlySpan<byte> PngSignature => [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>检查整个脚本包</summary>
    /// <param name="folder">脚本包的文件夹</param>
    /// <returns>全部问题，没有时为空，才可以分享</returns>
    internal static IReadOnlyList<PackageIssue> Inspect(string folder)
    {
        var issues = new List<PackageIssue>();
        try
        {
            var root = new DirectoryInfo(folder);
            if (!root.Exists)
            {
                return [Issue(PackageIssueKind.Unreadable, root.Name, "没有这个脚本包。")];
            }

            // 名称会跟着一起分享
            CheckText(root.Name, root.Name, "脚本包的名称", issues);
            if (root.LinkTarget is not null)
            {
                return [.. issues, Issue(PackageIssueKind.Traversal, root.Name, "脚本包是一个链接，指向别的地方。")];
            }

            var files = FindFiles(root, issues);
            if (!files.Any(x => x.Label.Equals(AiScriptPackage.ProcessFile, StringComparison.OrdinalIgnoreCase)))
            {
                issues.Add(Issue(PackageIssueKind.Unreadable, AiScriptPackage.ProcessFile, "脚本包里没有主流程。"));
            }

            var total = files.Sum(x => x.File.Length);
            if (total > MaxBytes)
            {
                // 不再读内容：可能大得离谱
                issues.Add(Issue(PackageIssueKind.Size, root.Name, $"一共 {total / 1024.0 / 1024:0.0} MB，不能超过 {MaxBytes / 1024 / 1024} MB。"));
                return issues;
            }

            foreach (var (label, file) in files)
            {
                CheckFile(label, file, issues);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 系统给的原因里带着完整路径，不往外说
            issues.Add(Issue(PackageIssueKind.Unreadable, Path.GetFileName(folder), "有文件读不出来，可能正被别的程序占用。"));
        }

        return issues;
    }

    /// <summary>列出白名单里的文件，其余的记成问题。不走进链接和不认识的文件夹</summary>
    private static List<(string Label, FileInfo File)> FindFiles(DirectoryInfo root, List<PackageIssue> issues)
    {
        var files = new List<(string, FileInfo)>();
        foreach (var entry in root.EnumerateFileSystemInfos())
        {
            if (entry is DirectoryInfo folder && entry.LinkTarget is null && Folders.TryGetValue(entry.Name, out var extension))
            {
                foreach (var child in folder.EnumerateFileSystemInfos())
                {
                    Add($"{folder.Name}/{child.Name}", child, extension);
                }
            }
            else
            {
                Add(entry.Name, entry, null);
            }
        }

        return files;

        void Add(string label, FileSystemInfo entry, string? extension)
        {
            CheckText(entry.Name, label, "文件名", issues);
            if (entry.LinkTarget is not null)
            {
                issues.Add(Issue(PackageIssueKind.Traversal, label, "这是一个链接，可能指到脚本包外面。"));
            }
            else if (entry is FileInfo file && (IsNote(label) || (extension is null
                         ? label.Equals(AiScriptPackage.ProcessFile, StringComparison.OrdinalIgnoreCase)
                         : file.Extension.Equals(extension, StringComparison.OrdinalIgnoreCase))))
            {
                files.Add((label, file));
                if (IsHardLinked(file))
                {
                    issues.Add(Issue(PackageIssueKind.Traversal, label, "它和别处的文件是同一份（硬链接），那边一改这里也跟着变。请复制一份普通文件换掉它。"));
                }
            }
            else
            {
                issues.Add(Issue(PackageIssueKind.FileType, label, "脚本包里不该有它，只能放 JSON、PNG 和 txt、md 说明。"));
            }
        }
    }

    /// <summary>硬链接看着是普通文件，<see cref="FileSystemInfo.LinkTarget"/> 看不出来</summary>
    private static bool IsHardLinked(FileInfo file)
    {
        using var handle = File.OpenHandle(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Kernel32.GetFileInformationByHandle(handle, out var info) && info.nNumberOfLinks > 1;
    }

    private static bool IsNote(string name) => Path.GetExtension(name).ToLowerInvariant() is ".txt" or ".md";

    private static void CheckFile(string label, FileInfo file, List<PackageIssue> issues)
    {
        var content = File.ReadAllBytes(file.FullName);
        if (file.Extension.Equals(".png", StringComparison.OrdinalIgnoreCase))
        {
            if (!IsPlainPng(content))
            {
                issues.Add(Issue(PackageIssueKind.FileType, label, "不是只有画面的 PNG，里面可能夹着别的内容。请重新截图裁一张。"));
            }

            return;
        }

        string text;
        try
        {
            text = new UTF8Encoding(false, true).GetString(content).TrimStart('\uFEFF');
        }
        catch (DecoderFallbackException)
        {
            text = "\0";
        }

        if (text.Any(x => char.IsControl(x) && x is not ('\r' or '\n' or '\t')))
        {
            issues.Add(Issue(PackageIssueKind.FileType, label, "不是 UTF-8 的文字文件。"));
        }
        else if (IsNote(label))
        {
            CheckText(text, label, "说明文字", issues);
        }
        else
        {
            CheckJson(text, label, issues);
        }
    }

    /// <summary>
    /// 逐个读出名称、值和注释再查：转义过的、重复的名称、藏在注释里的，都在这里还原成原样
    /// </summary>
    private static void CheckJson(string json, string label, List<PackageIssue> issues)
    {
        using var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None };
        var isComplete = false;
        // 外面一层层的名称。数组里的值归外面那个名称，一层套一层的也一样
        var outer = new Stack<string>();
        try
        {
            for (var property = string.Empty; reader.Read();)
            {
                // 写到一半断掉的不会报错，要看最外层有没有收尾
                isComplete |= reader is { TokenType: JsonToken.EndObject, Depth: 0 };
                switch (reader.TokenType)
                {
                    case JsonToken.PropertyName:
                        property = (string)reader.Value!;
                        break;

                    case JsonToken.StartObject or JsonToken.StartArray:
                        outer.Push(property);
                        break;

                    case JsonToken.EndObject or JsonToken.EndArray:
                        property = outer.Pop();
                        break;
                }

                if (reader.Value is null)
                {
                    continue;
                }

                var where = reader.Path.Length > 0 ? reader.Path : "开头";
                // 名称本身可能就是要查的内容，说位置时只说行号
                where = PackagePrivacy.Find(where).Count == 0 ? where : $"第 {reader.LineNumber} 行";
                var value = Convert.ToString(reader.Value, CultureInfo.InvariantCulture)!;
                CheckText(value, label, where, issues);
                if (reader.TokenType is JsonToken.PropertyName or JsonToken.Comment)
                {
                    continue;
                }

                if (NameProperties.Contains(property) && value.AsSpan().IndexOfAny('/', '\\', ':') >= 0)
                {
                    issues.Add(Issue(PackageIssueKind.Traversal, label, $"{where}：只能写包里的名称，不能写路径。"));
                }

                // 只是个开关的不算，例如 useCookie: true
                if (value.Length > 0 && reader.TokenType != JsonToken.Boolean && outer.Append(property).Any(PackagePrivacy.IsAccountProperty))
                {
                    issues.Add(Issue(PackageIssueKind.Personal, label, $"{where}：写着账号信息。"));
                }
            }
        }
        catch (JsonException)
        {
            isComplete = false;
        }

        if (!isComplete)
        {
            issues.Add(Issue(PackageIssueKind.Unreadable, label, "不是能读的 JSON。"));
        }
    }

    private static void CheckText(string text, string label, string where, List<PackageIssue> issues) =>
        issues.AddRange(PackagePrivacy.Find(text).Select(x => Issue(x.Kind, label, $"{where}：{x.Problem}。")));

    /// <summary>文件名本身就有问题时，不在结果里再写一遍</summary>
    private static PackageIssue Issue(PackageIssueKind kind, string label, string message) =>
        new(kind, PackagePrivacy.Find(label).Count == 0 ? label : "（名称有问题的文件）", message);

    /// <summary>从头到尾只有画面的数据块，IHDR 打头，每块的校验都对，后面也没有多余的内容</summary>
    private static bool IsPlainPng(ReadOnlySpan<byte> png)
    {
        if (!png.StartsWith(PngSignature))
        {
            return false;
        }

        // 每块是长度、名称、内容、校验
        var isFirst = true;
        for (png = png[PngSignature.Length..]; png.Length >= 12; isFirst = false)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(png);
            var name = Encoding.ASCII.GetString(png.Slice(4, 4));
            if (length > png.Length - 12 || !ImageChunks.Contains(name) || isFirst != (name == "IHDR")
                || Crc32.HashToUInt32(png.Slice(4, 4 + (int)length)) != BinaryPrimitives.ReadUInt32BigEndian(png[(8 + (int)length)..]))
            {
                return false;
            }

            png = png[(12 + (int)length)..];
            if (name == "IEND")
            {
                return length == 0 && png.IsEmpty;
            }
        }

        return false;
    }
}
