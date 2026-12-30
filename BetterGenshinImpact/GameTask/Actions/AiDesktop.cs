using System;
using System.IO;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.Service.Instance;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>
/// AI 在哪个桌面操作：主桌面（默认）还是桌面分身。只有用户能在主桌面的“MCP”页改。
/// 不自动判断：分身会断，自动退回主桌面就会抢用户的鼠标。
/// MCP 服务端直接读同一个文件，所以先存下来才算改了，两边不会对不上
/// </summary>
public sealed class AiDesktop : ObservableObject
{
    private readonly string _path;
    private readonly Action<Exception>? _saveFailed;
    private volatile bool _isChild;

    internal AiDesktop(string path, Action<Exception>? saveFailed = null)
    {
        _path = path;
        _saveFailed = saveFailed;
        _isChild = Read(path);
    }

    /// <summary>全程序共用</summary>
    public static AiDesktop Instance { get; } = new(Global.Absolute(@"User\mcp-desktop.json"),
        exception => TaskControl.Logger.LogWarning(exception, "AI 在哪个桌面操作没能保存，没有改"));

    /// <summary>用户选了桌面分身</summary>
    public bool IsChild => _isChild;

    /// <summary>AI 在桌面分身里操作，而这一份在主桌面：这边的 F12 停不了它</summary>
    public bool IsElsewhere => IsChild && InstanceBootstrap.Current.Context.IsRoot;

    /// <returns>有没有存下来。没存下来就不改</returns>
    internal bool Choose(bool isChild)
    {
        try
        {
            File.WriteAllText(_path, new JObject { ["child"] = isChild }.ToString(Formatting.None));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _saveFailed?.Invoke(exception);
            return false;
        }

        _isChild = isChild;
        OnPropertyChanged(nameof(IsChild));
        OnPropertyChanged(nameof(IsElsewhere));
        return true;
    }

    /// <summary>没有文件、读不出、写得不对都算主桌面。MCP 服务端的 desktop.mjs 用同样的规则</summary>
    private static bool Read(string path)
    {
        try
        {
            return File.Exists(path) && JToken.Parse(File.ReadAllText(path)) is JObject settings
                                     && settings["child"] is { Type: JTokenType.Boolean } value && (bool)value;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }
}
