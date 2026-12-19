using System;
using System.IO;
using BetterGenshinImpact.Core.Config;
using CommunityToolkit.Mvvm.ComponentModel;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>
/// 完全访问模式：不再检查点击会不会消耗资源。只有用户能在设置窗口里打开，默认关闭。
/// 控制口只能看到它开没开，没有打开它的操作。急停、失焦抬键、按键时限、窗口和分辨率检查、任务互斥都不受它影响
/// </summary>
public sealed partial class FullAccess : ObservableObject
{
    private readonly string _path;
    private FileSystemWatcher? _watcher;

    internal FullAccess(string path)
    {
        _path = path;
    }

    /// <summary>设置窗口写、这里读的文件。单独放：config.json 不热加载，退出时还会被回写</summary>
    public static FullAccess Instance { get; } = new(Global.Absolute(@"User\mcp-access.json"));

    /// <summary>给首页显示用，可能比文件晚一点。要不要拦点击以 <see cref="Read"/> 为准</summary>
    [ObservableProperty]
    private bool _isEnabled;

    /// <summary>现读文件，用户一改就生效。没有文件、读不出、写得不对都算关闭</summary>
    internal bool Read()
    {
        var isEnabled = false;
        try
        {
            if (File.Exists(_path))
            {
                isEnabled = JToken.Parse(File.ReadAllText(_path)) is JObject settings
                            && settings["fullAccess"] is { Type: JTokenType.Boolean } value && (bool)value;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
        }

        IsEnabled = isEnabled;
        return isEnabled;
    }

    /// <summary>留意文件变化，让首页的提示跟着变。盯不了也不影响点击时的判断</summary>
    internal void Watch()
    {
        Read();
        try
        {
            _watcher = new FileSystemWatcher(Path.GetDirectoryName(_path)!, Path.GetFileName(_path));
            _watcher.Changed += (_, _) => Read();
            _watcher.Created += (_, _) => Read();
            _watcher.Deleted += (_, _) => Read();
            _watcher.Renamed += (_, _) => Read();
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception exception) when (exception is IOException or ArgumentException or UnauthorizedAccessException)
        {
        }
    }
}
