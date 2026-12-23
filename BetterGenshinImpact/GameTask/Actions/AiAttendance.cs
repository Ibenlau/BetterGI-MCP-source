using System;
using System.IO;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.Common;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>
/// 有人值守还是无人值守，对 AI 做的所有事都有效。只决定 AI 拿不准时能不能来问用户：
/// 无人值守（默认）时自己查清楚、自己决定，有人值守时可以问。
/// 只有用户能在“MCP”页改，控制口只能看。权限、消耗拦截、急停都不受它影响
/// </summary>
public sealed partial class AiAttendance : ObservableObject
{
    private readonly string _path;
    private readonly Action<Exception>? _saveFailed;

    /// <param name="path">记住开关的文件</param>
    /// <param name="saveFailed">没能存下来时调用，这次运行里仍然有效</param>
    internal AiAttendance(string path, Action<Exception>? saveFailed = null)
    {
        _path = path;
        _saveFailed = saveFailed;
        _isAttended = ReadSwitch(path);
    }

    /// <summary>全程序共用：“MCP”页和控制口看到的是同一个开关</summary>
    public static AiAttendance Instance { get; } = new(Global.Absolute(@"User\mcp-attendance.json"),
        exception => TaskControl.Logger.LogWarning(exception, "有人值守的开关没能保存，重启后会恢复原样"));

    /// <summary>是否有人值守</summary>
    [ObservableProperty]
    private bool _isAttended;

    partial void OnIsAttendedChanged(bool value)
    {
        try
        {
            File.WriteAllText(_path, new JObject { ["attended"] = value }.ToString(Formatting.None));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _saveFailed?.Invoke(exception);
        }
    }

    /// <summary>没有文件、读不出、写得不对都算无人值守</summary>
    private static bool ReadSwitch(string path)
    {
        try
        {
            return File.Exists(path) && JToken.Parse(File.ReadAllText(path)) is JObject settings
                                     && settings["attended"] is { Type: JTokenType.Boolean } value && (bool)value;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }
}
