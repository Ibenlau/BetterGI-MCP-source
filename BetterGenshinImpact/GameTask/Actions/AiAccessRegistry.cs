using System;
using System.Security.Principal;
using BetterGenshinImpact.Helpers;
using Microsoft.Win32;

namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>
/// 把档位存在 HKLM。BetterGI 是管理员，写得进去；AI 客户端是普通权限，只能看不能改。
/// 不放 User 文件夹：那里的文件本机任何程序都能改。每个 Windows 用户、隔离模式各存各的
/// </summary>
internal sealed class AiAccessRegistry : IAiAccessStore
{
    private const string LevelName = "Level";
    private const string AllowsCommandsName = "AllowsCommands";

    private static readonly string KeyPath = GetKeyPath();

    public AiAccessLevel? ReadLevel()
    {
        return Read(LevelName) is { } text && Enum.TryParse<AiAccessLevel>(text, out var level) && Enum.IsDefined(level) ? level : null;
    }

    public void WriteLevel(AiAccessLevel level) => Write(LevelName, level.ToString());

    public bool ReadAllowsCommands() => bool.TryParse(Read(AllowsCommandsName), out var isAllowed) && isAllowed;

    public void WriteAllowsCommands(bool isAllowed) => Write(AllowsCommandsName, isAllowed.ToString());

    private static string? Read(string name)
    {
        using var root = OpenRoot();
        using var key = root.OpenSubKey(KeyPath);
        return key?.GetValue(name) as string;
    }

    private static void Write(string name, string value)
    {
        using var root = OpenRoot();
        using var key = root.CreateSubKey(KeyPath);
        key.SetValue(name, value, RegistryValueKind.String);
    }

    private static RegistryKey OpenRoot() => RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);

    private static string GetKeyPath()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return $@"SOFTWARE\BetterGI-MCP\{(LabMode.IsEnabled ? "Lab" : "Access")}\{identity.User?.Value ?? "unknown"}";
    }
}
