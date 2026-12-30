using System;
using System.IO;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.Common;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.Service.Control;

/// <summary>
/// 要不要在游戏画面上显示 AI 状态，用户在“MCP”页选。只影响显示，不影响 AI 能做什么
/// </summary>
public sealed partial class AiStatusSettings : ObservableObject
{
    private readonly string _path;
    private readonly Action<Exception>? _saveFailed;

    /// <param name="path">记住开关的文件</param>
    /// <param name="saveFailed">没能存下来时调用，这次运行里仍然有效</param>
    internal AiStatusSettings(string path, Action<Exception>? saveFailed = null)
    {
        _path = path;
        _saveFailed = saveFailed;
        (_isShown, _showsTargets) = Read(path);
    }

    /// <summary>全程序共用：“MCP”页和状态层看到的是同一份</summary>
    public static AiStatusSettings Instance { get; } = new(Global.Absolute(@"User\mcp-status.json"),
        exception => TaskControl.Logger.LogWarning(exception, "显示 AI 状态的开关没能保存，重启后会恢复原样"));

    /// <summary>显示状态层</summary>
    [ObservableProperty]
    private bool _isShown;

    /// <summary>调试用：框出 AI 看到的和点的地方。状态层关着时不起作用</summary>
    [ObservableProperty]
    private bool _showsTargets;

    partial void OnIsShownChanged(bool value) => Save(saved => saved with { IsShown = value });

    partial void OnShowsTargetsChanged(bool value) => Save(saved => saved with { ShowsTargets = value });

    /// <summary>只改动过的那一个。主桌面和分身共用这个文件，另一个可能在那边改过</summary>
    private void Save(Func<(bool IsShown, bool ShowsTargets), (bool IsShown, bool ShowsTargets)> change)
    {
        try
        {
            var (isShown, showsTargets) = change(Read(_path));
            File.WriteAllText(_path, new JObject { ["shown"] = isShown, ["targets"] = showsTargets }.ToString(Formatting.None));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _saveFailed?.Invoke(exception);
        }
    }

    /// <summary>没有文件、读不出、写得不对的，都用默认值：显示状态，不画框</summary>
    private static (bool IsShown, bool ShowsTargets) Read(string path)
    {
        try
        {
            if (File.Exists(path) && JToken.Parse(File.ReadAllText(path)) is JObject settings)
            {
                return (ReadSwitch(settings["shown"], true), ReadSwitch(settings["targets"], false));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
        }

        return (true, false);
    }

    private static bool ReadSwitch(JToken? token, bool fallback) => token is { Type: JTokenType.Boolean } value ? (bool)value : fallback;
}
