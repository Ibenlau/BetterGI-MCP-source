using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using BetterGenshinImpact.Helpers;

namespace BetterGenshinImpact.Service.Control;

/// <summary>
/// 覆盖 AI 脚本之前，把旧的整份留在 User\McpScriptsBackups\名称\时间 里。
/// 里面的样子和 User\McpScripts 一样，复制回去就能恢复
/// </summary>
/// <param name="scripts">存放脚本的文件夹</param>
internal sealed class AiScriptBackups(string scripts)
{
    /// <summary>AI 自己反复改的，每个脚本留最近几份</summary>
    internal const int MaxVersions = 10;

    /// <summary>名称带它的一直留着：第一版，以及上次保存以后被改过的（用户手动调过，或换成了别人给的）</summary>
    internal const string KeepMark = "_keep";

    /// <summary>上次保存后的内容摘要，和现在的对不上就是被改过</summary>
    private const string SavedFile = "saved.txt";

    private readonly string _root = Path.TrimEndingDirectorySeparator(scripts) + "Backups";

    /// <summary>留一份旧的。没备份成会抛出异常，这时不能覆盖</summary>
    /// <returns>备份所在的文件夹，没有同名的旧脚本时为 null</returns>
    internal string? Keep(string name)
    {
        var (file, package) = GetPaths(name);
        if (!File.Exists(file) && !Directory.Exists(package))
        {
            return null;
        }

        var folder = Path.Combine(_root, name);
        Directory.CreateDirectory(folder);
        var backup = Path.Combine(folder, GetFreeName(folder) + (IsUnchanged(name) ? string.Empty : KeepMark));
        try
        {
            Directory.CreateDirectory(backup);
            if (File.Exists(file))
            {
                File.Copy(file, Path.Combine(backup, Path.GetFileName(file)));
            }

            if (Directory.Exists(package))
            {
                DirectoryHelper.CopyDirectory(package, Path.Combine(backup, name));
            }

            return backup;
        }
        catch
        {
            // 备份了一半的不留，免得以后当成完整的
            DirectoryHelper.DeleteReadOnlyDirectory(backup);
            throw;
        }
    }

    /// <summary>新的已经写好：记下它的样子，清掉太旧的。没做成也不影响保存，只会多留几份</summary>
    internal void Finish(string name)
    {
        var folder = Path.Combine(_root, name);
        try
        {
            File.WriteAllText(Path.Combine(folder, SavedFile), GetDigest(name));
            foreach (var old in Directory.GetDirectories(folder)
                         .Where(x => !x.EndsWith(KeepMark, StringComparison.Ordinal))
                         .OrderDescending(StringComparer.Ordinal)
                         .Skip(MaxVersions))
            {
                DirectoryHelper.DeleteReadOnlyDirectory(old);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 对不上摘要的会一直留着，不会因此少留
        }
    }

    private bool IsUnchanged(string name)
    {
        var saved = Path.Combine(_root, name, SavedFile);
        return File.Exists(saved) && File.ReadAllText(saved) == GetDigest(name);
    }

    /// <summary>脚本全部文件的名称和内容的摘要</summary>
    private string GetDigest(string name)
    {
        var (file, package) = GetPaths(name);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var files = Directory.Exists(package) ? Directory.GetFiles(package, "*", SearchOption.AllDirectories) : [];
        foreach (var path in files.Append(file).Where(File.Exists).Order(StringComparer.Ordinal))
        {
            hash.AppendData(Encoding.UTF8.GetBytes(Path.GetRelativePath(scripts, path)));
            hash.AppendData(SHA256.HashData(File.ReadAllBytes(path)));
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>用时间命名，按名称排就是按先后排。同一毫秒里存两次时往后挪</summary>
    private static string GetFreeName(string folder)
    {
        for (var time = DateTime.Now;; time = time.AddMilliseconds(1))
        {
            var name = $"{time:yyyyMMdd_HHmmss_fff}";
            if (Directory.GetDirectories(folder, name + "*").Length == 0)
            {
                return name;
            }
        }
    }

    private (string File, string Package) GetPaths(string name) => (Path.Combine(scripts, name + ".json"), Path.Combine(scripts, name));
}
