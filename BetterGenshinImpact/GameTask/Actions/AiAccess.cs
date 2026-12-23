using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using CommunityToolkit.Mvvm.ComponentModel;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Script.Group;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>
/// AI 点击与按键的三档拦截级别。只管 AI 自己发起的点击和按键（含 AI 脚本）；现成 JS 脚本、键鼠宏、配置组里的点击不检查，用户自己操作不受影响
/// </summary>
public enum AiAccessLevel
{
    /// <summary>限制：消耗资源、影响账号的点击都拦下</summary>
    Restricted,

    /// <summary>部分访问：另外放开原粹树脂、合成、锻造、天赋升级、突破这类日常消耗，稀缺材料和一次超过 10 万摩拉的仍然拦</summary>
    Partial,

    /// <summary>完全访问：放开强化、精炼、购买等，仍然拦充值、抽卡、账号操作和销毁</summary>
    Full
}

/// <summary>
/// 档位存在哪里
/// </summary>
internal interface IAiAccessStore
{
    /// <summary>读出记住的档位，没存过时为 null</summary>
    AiAccessLevel? ReadLevel();

    void WriteLevel(AiAccessLevel level);

    bool ReadAllowsCommands();

    void WriteAllowsCommands(bool isAllowed);
}

/// <summary>
/// 现在是哪一档，以及 AI 能不能启动带命令的配置组。只有用户能在“MCP”页改，控制口只能看。
/// 急停、失焦抬键、按键时限、窗口和分辨率检查、任务互斥都不受它影响
/// </summary>
public sealed partial class AiAccess : ObservableObject
{
    private readonly object _lock = new();
    private readonly IAiAccessStore _store;
    private volatile AiAccessLevel _level;
    private volatile bool _allowsCommands;

    /// <summary>重启后回到哪一档。完全访问只在这次运行有效，不会记下来</summary>
    private AiAccessLevel _savedLevel;

    /// <param name="store">存档位的地方</param>
    /// <param name="oldFile">0.5 记录完全访问模式的文件</param>
    internal AiAccess(IAiAccessStore store, string oldFile)
    {
        _store = store;
        try
        {
            var saved = store.ReadLevel();
            // 就算存着完全访问也不认，它每次都要重新选
            _savedLevel = _level = saved == AiAccessLevel.Partial ? AiAccessLevel.Partial : AiAccessLevel.Restricted;
            NeedsChoice = saved is null && WasFullAccess(oldFile);
            _allowsCommands = store.ReadAllowsCommands();
        }
        catch (Exception exception) when (IsStoreError(exception))
        {
            // 读不出就从最严的一档开始
        }
    }

    public static AiAccess Instance { get; } = new(new AiAccessRegistry(), Global.Absolute(@"User\mcp-access.json"));

    /// <summary>现在的档位</summary>
    public AiAccessLevel Level => _level;

    public bool IsRestricted => _level == AiAccessLevel.Restricted;

    public bool IsPartial => _level == AiAccessLevel.Partial;

    public bool IsFull => _level == AiAccessLevel.Full;

    /// <summary>AI 能不能启动带命令的配置组。和档位分开，完全访问也不会自动打开它</summary>
    public bool AllowsCommands => _allowsCommands;

    /// <summary>以前开着完全访问模式，升级后还没选过档位。那个文件谁都能写，所以只用来提醒，不直接换档</summary>
    [ObservableProperty]
    private bool _needsChoice;

    /// <summary>
    /// 换档。只能由用户的操作调用，往上调之前要先弹窗确认
    /// </summary>
    /// <returns>是否记下来了。没有时只在这次运行有效</returns>
    internal bool Choose(AiAccessLevel level)
    {
        bool isSaved;
        lock (_lock)
        {
            _level = level;
            if (level != AiAccessLevel.Full)
            {
                _savedLevel = level;
            }

            isSaved = TryStore(() => _store.WriteLevel(_savedLevel));
        }

        NeedsChoice = false;
        OnPropertyChanged(nameof(Level));
        OnPropertyChanged(nameof(IsRestricted));
        OnPropertyChanged(nameof(IsPartial));
        OnPropertyChanged(nameof(IsFull));
        return isSaved;
    }

    /// <summary>
    /// 打开或关掉“允许 AI 启动带命令的配置组”。只能由用户的操作调用，打开之前要先弹窗确认
    /// </summary>
    /// <returns>是否记下来了。没有时只在这次运行有效</returns>
    internal bool SetAllowsCommands(bool isAllowed)
    {
        bool isSaved;
        lock (_lock)
        {
            _allowsCommands = isAllowed;
            isSaved = TryStore(() => _store.WriteAllowsCommands(isAllowed));
        }

        OnPropertyChanged(nameof(AllowsCommands));
        return isSaved;
    }

    /// <summary>AI 启动配置组时，里面有没有不能运行的命令项。没有时为 null</summary>
    internal ScriptGroupProject? FindBlockedCommand(IEnumerable<ScriptGroupProject> projects) =>
        _allowsCommands ? null : projects.FirstOrDefault(x => x is { Type: "Shell", Status: "Enabled" });

    private static bool WasFullAccess(string path)
    {
        try
        {
            return File.Exists(path)
                   && JToken.Parse(File.ReadAllText(path)) is JObject settings
                   && settings["fullAccess"] is { Type: JTokenType.Boolean } value && (bool)value;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }

    private static bool TryStore(Action write)
    {
        try
        {
            write();
            return true;
        }
        catch (Exception exception) when (IsStoreError(exception))
        {
            return false;
        }
    }

    private static bool IsStoreError(Exception exception) => exception is IOException or UnauthorizedAccessException or SecurityException;
}
