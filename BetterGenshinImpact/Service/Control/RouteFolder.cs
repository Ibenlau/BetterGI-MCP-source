using System.IO;
using System.Linq;

namespace BetterGenshinImpact.Service.Control;

/// <summary>
/// 采集路线的一个分类文件夹。用户自己录的、加的路线也放在里面，所以只往里添加，不删也不覆盖
/// </summary>
internal static class RouteFolder
{
    /// <summary>还没有任何路线</summary>
    internal static bool IsMissing(string folder) =>
        !Directory.Exists(folder) || !Directory.EnumerateFiles(folder, "*.json", SearchOption.AllDirectories).Any();

    /// <summary>把 <paramref name="source"/> 里的文件都移过去。目标里已有同名文件时留着原来的</summary>
    internal static void AddTo(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source).ToList())
        {
            var destination = Path.Combine(target, Path.GetFileName(file));
            try
            {
                File.Move(file, destination, false);
            }
            catch (IOException) when (File.Exists(destination))
            {
                // 用户的文件，不动
            }
        }

        foreach (var folder in Directory.EnumerateDirectories(source))
        {
            AddTo(folder, Path.Combine(target, Path.GetFileName(folder)));
        }

        // 文件夹标成只读，Windows 才会显示 desktop.ini 里的图标
        if (File.GetAttributes(source).HasFlag(FileAttributes.ReadOnly))
        {
            File.SetAttributes(target, File.GetAttributes(target) | FileAttributes.ReadOnly);
        }
    }
}
