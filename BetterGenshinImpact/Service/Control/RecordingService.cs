using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Media;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using BetterGenshinImpact.GameTask.Common.Map.Maps;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using BetterGenshinImpact.GameTask.Observation;
using BetterGenshinImpact.GameTask.Recording;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.Service.I18n;
using BetterGenshinImpact.View.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.Service.Control;

/// <summary>
/// 自动录制的开始、标记、停止和重新整理。“MCP”页和控制口共用这一份，同时只能录一次。
/// 录制只管把原始记录存完整，认位置和存脚本由 <see cref="RecordingOrganizer"/> 在后台做，不耽误接着录下一次。
/// 默认关闭，只有用户能在“MCP”页打开
/// </summary>
public sealed partial class RecordingService : ObservableObject
{
    /// <summary>录 1 小时大约 1.4 GB，不到两小时的量就提醒</summary>
    private const long LowSpace = 3L << 30;

    internal static readonly string LowSpaceNotice = I18nText.Key("磁盘空间不多了，录 1 小时大约要 1.4 GB，最好先腾出空间");

    private static readonly string SwitchFile = Global.Absolute(@"User\mcp-recording.json");
    private static readonly string SessionFolder = Global.Absolute(@"User\McpRecordings");
    private static readonly string ScriptFolder = Global.Absolute(@"User\McpScripts");

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly GameFrameObserver _observer = new();
    private readonly ILogger _logger = App.GetLogger<RecordingService>();
    private readonly RecordingArchive _archive = new(SessionFolder);
    private readonly RecordingOrganizer _organizer;
    private readonly RecordingExit _exit;

    /// <summary>正在录的这一次，和跟着它认位置的那一份</summary>
    private volatile Active? _active;

    /// <summary>自己停下的那一次，还没有人来停过它</summary>
    private volatile RecordingJob? _stoppedItself;

    /// <summary>录制或整理时，每秒让界面更新一次</summary>
    private readonly Timer _timer;

    private int _refreshes;

    public static RecordingService Instance { get; } = new();

    private RecordingService()
    {
        _isEnabled = ReadSwitch();
        _organizer = new RecordingOrganizer(_archive, CreateLocator, Build, Refresh, _logger);
        _exit = new RecordingExit(() => _active?.Recorder.Store, _organizer, EndForExitAsync);
        Refresh();
        _timer = new Timer(_ =>
        {
            if (_active is not null || _organizer.Jobs.Any(x => x.IsRunning))
            {
                Progress++;
            }
        }, null, 1000, 1000);
    }

    /// <summary>用户是否打开了自动录制</summary>
    [ObservableProperty]
    private bool _isEnabled;

    /// <summary>是否正在录</summary>
    [ObservableProperty]
    private bool _isRecording;

    /// <summary>录过的，最近的在后。不含正在录的</summary>
    internal IReadOnlyList<RecordedSession> Sessions { get; private set; } = [];

    /// <summary>每变一次，就该重新看看录到哪、认到哪了</summary>
    [ObservableProperty]
    private int _progress;

    partial void OnIsEnabledChanged(bool value)
    {
        try
        {
            File.WriteAllText(SwitchFile, new JObject { ["enabled"] = value }.ToString(Formatting.None));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(exception, "自动录制的开关没能保存，重启后会恢复原样");
        }
    }

    private static bool ReadSwitch()
    {
        try
        {
            return File.Exists(SwitchFile) && JObject.Parse(File.ReadAllText(SwitchFile))["enabled"] is { Type: JTokenType.Boolean } value && (bool)value;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }

    internal ControlRecording GetStatus()
    {
        var active = _active;
        var unfinished = GetUnfinished();
        return new ControlRecording
        {
            Enabled = IsEnabled,
            Active = active is not null,
            Seconds = active?.Recorder.Seconds,
            Located = active?.Job.IsLocated,
            Quest = active?.Recorder.Quest,
            Problem = active?.Problem,
            Jobs = _organizer.Jobs.Select(x => x.ToControl()).ToList(),
            Unfinished = unfinished.Count > 0 ? unfinished : null
        };
    }

    /// <summary>正在录的这一次出了什么问题</summary>
    internal string? Problem => _active?.Problem;

    /// <summary>正在录的这一次，已经多少秒认不出位置</summary>
    internal double LostSeconds => _active?.Job.Locator?.LostSeconds ?? 0;

    /// <summary>在后台整理的和刚整理完的，最近的在后</summary>
    internal IReadOnlyList<RecordingJob> Jobs => _organizer.Jobs;

    /// <summary>还没存成脚本，也不在整理的，最近的在后</summary>
    internal IReadOnlyList<string> GetUnfinished()
    {
        var running = _organizer.Jobs.Where(x => x.IsRunning).Select(x => x.Session).Append(_active?.Job.Session).ToHashSet();
        return Sessions.Where(x => x.IsUnfinished && !running.Contains(x.Session)).Select(x => x.Session).ToList();
    }

    /// <summary>重新看一遍文件夹。小地图可能有几万张，放到后台数</summary>
    private void Refresh()
    {
        var version = Interlocked.Increment(ref _refreshes);
        _ = Task.Run(() =>
        {
            try
            {
                var sessions = _archive.List().Where(x => x.Session != _active?.Job.Session).ToList();
                if (version == Volatile.Read(ref _refreshes))
                {
                    Sessions = sessions;
                    OnPropertyChanged(nameof(Sessions));
                }
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "录过的列不出来");
            }
        });
    }

    /// <summary>开始录，马上就开始存。认位置要的地图在后台加载，不耽误录</summary>
    /// <param name="runtime">已经连上的游戏</param>
    /// <param name="name">录好后的脚本名称，已经检查过</param>
    internal async Task StartAsync(GameRuntime runtime, string? name)
    {
        if (!IsEnabled)
        {
            throw new ControlException("recording_disabled", I18nText.Key("自动录制默认关闭。请用户在 BetterGI 左侧的“MCP”页打开“自动录制”。"));
        }

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_active is not null)
            {
                throw new ControlException("busy", I18nText.Key("已经在录了，先停止这一次。"));
            }

            if (runtime.Kind != GameRuntimeKind.Win32Window)
            {
                throw new ControlException("unsupported_game", I18nText.Key("自动录制只支持本机运行的原神窗口，不支持云原神网页版。"));
            }

            var active = await Task.Run(() => Create(runtime, name)).ConfigureAwait(false);
            _stoppedItself = null;
            _active = active;
            IsRecording = true;
            _logger.LogInformation("开始自动录制");
            _ = FinishAfterEndAsync(active);
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            throw new ControlException("record_failed", $"没能开始录制：{exception.Message}", exception);
        }
        finally
        {
            _gate.Release();
        }
    }

    private Active Create(GameRuntime runtime, string? name)
    {
        var config = TaskContext.Instance().Config;
        var header = new RecordHeader
        {
            Format = RecordHeader.CurrentFormat,
            Name = string.IsNullOrWhiteSpace(name) ? null : name,
            StartedAt = DateTimeOffset.Now,
            GameVersion = ReadGameVersion(runtime.Window.ProcessId),
            BgiVersion = Global.Version,
            MapName = string.IsNullOrEmpty(config.DevConfig.RecordMapName) ? nameof(MapTypes.Teyvat) : config.DevConfig.RecordMapName,
            MapMatchMethod = config.PathingConditionConfig.MapMatchingMethod
        };
        var notice = MiniMapStore.GetFreeSpace(SessionFolder) < LowSpace ? LowSpaceNotice : null;
        var store = new SessionStore(_archive.GetPath($"{header.StartedAt:yyyyMMdd_HHmmss}"), header);
        return new Active(new SessionRecorder(runtime, _observer, store, _logger), _organizer.Follow(store), notice);
    }

    /// <summary>录制自己停下时（游戏断开、录满时间等），和用户点了结束一样接着整理，并马上让人知道</summary>
    private async Task FinishAfterEndAsync(Active active)
    {
        await active.Recorder.Store.Ended.ConfigureAwait(false);
        if (Finish(active) is { RecordProblem: { } problem } job)
        {
            _stoppedItself = job;
            // 写进日志，用户在游戏遮罩上就能看到
            _logger.LogWarning("自动录制停下了：{Problem}。前面录下的都在，正在整理成脚本", problem);
            SystemSounds.Exclamation.Play();
        }
    }

    /// <summary>录完了，交给后台整理。已经交过的返回 null</summary>
    private RecordingJob? Finish(Active active)
    {
        lock (_organizer)
        {
            if (!ReferenceEquals(_active, active))
            {
                return null;
            }

            active.Job.RecordProblem = active.Recorder.Store.Problem;
            _active = null;
            _organizer.Show(active.Job);
        }

        IsRecording = false;
        _logger.LogInformation("自动录制已停止，共 {Seconds} 秒，还有 {Pending} 处位置要认", active.Recorder.Seconds, active.Job.Pending);
        return active.Job;
    }

    /// <summary>认不出时依次换别的地图</summary>
    private static SampleLocator CreateLocator(RecordHeader header, MiniMapStore miniMaps)
    {
        string[] maps = [header.MapName, .. Enum.GetNames<MapTypes>().Where(x => x != header.MapName)];
        return new SampleLocator(maps,
            name => new GameLocator(name, MapManager.GetMap(name, header.MapMatchMethod), (x, y) => FindTeleport(name, x, y, RecordingBuilder.LandingRange) is not null),
            miniMaps, App.GetLogger<SampleLocator>());
    }

    /// <summary>游戏目录的 config.ini 里写着版本号，读不到为 null</summary>
    private static string? ReadGameVersion(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            var file = Path.Combine(Path.GetDirectoryName(process.MainModule!.FileName)!, "config.ini");
            return GameVersion().Match(File.ReadAllText(file)) is { Success: true } match ? match.Groups[1].Value : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    [GeneratedRegex(@"^\s*game_version\s*=\s*([\d.]+)", RegexOptions.Multiline)]
    private static partial Regex GameVersion();

    internal void Mark(string? message)
    {
        (_active ?? throw NotRecording()).Recorder.Mark(message);
    }

    /// <summary>控制口做完一个动作。没在录时什么也不做</summary>
    internal void AddAction(GameAction action, bool isCompleted) => _active?.Recorder.AddAction(action, isCompleted);

    /// <summary>停止录制，存完最后一帧就返回。位置和脚本在后台整理，可以马上再录</summary>
    internal async Task<ControlRecordStopped> StopAsync()
    {
        var active = _active;
        if (active is not null)
        {
            await active.Recorder.StopAsync().ConfigureAwait(false);
            Finish(active);
        }

        // 已经自己停下的，也当作这一次来停
        var job = active?.Job ?? Interlocked.Exchange(ref _stoppedItself, null) ?? throw NotRecording();
        return ToStopped(job);
    }

    /// <summary>用原始记录重新整理一遍，存成新的脚本，不动以前的。在后台做，马上返回</summary>
    /// <param name="session">记录的名称，不给时为最近一次</param>
    internal ControlRecordStopped Rebuild(string? session)
    {
        var recording = _active?.Job.Session;
        if (recording is not null && session == recording)
        {
            throw new ControlException("busy", I18nText.Key("这一次还在录，先停止再整理。"));
        }

        var job = _organizer.Rebuild(_archive.Find(session, recording) ?? throw new ControlException("session_not_found", I18nText.Key("没有找到这次录制的记录。")));
        return ToStopped(job);
    }

    /// <summary>删掉一次录制的小地图，只给用户用。原始记录、认出的位置和脚本都留着</summary>
    internal async Task DeleteMiniMapsAsync(string session)
    {
        if (_organizer.Jobs.Any(x => x.IsRunning && x.Session == session))
        {
            throw new ControlException("busy", I18nText.Key("正在整理这一次，整理完再删。"));
        }

        try
        {
            await Task.Run(() => _archive.GetMiniMaps(session).Delete()).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(exception, "小地图没能全删掉");
            throw new ControlException("delete_failed", I18nText.Key("小地图没能全删掉，可能有文件正打开着。"));
        }
        finally
        {
            Refresh();
        }
    }

    /// <summary>现在退出会少录或丢东西时，说明是什么；可以放心退出时为 null</summary>
    internal string? GetExitProblem() => _exit.Problem;

    /// <summary>自动重启、一条龙跑完关软件这些没人看着的退出，退出前调用：不弹窗问，先把正在录的结束存好</summary>
    /// <returns>存不下来、不能退出的原因，可以退出时为 null</returns>
    internal Task<string?> EndBeforeExitAsync() => _exit.EndAsync();

    private async Task EndForExitAsync()
    {
        if (_active is { } active)
        {
            await active.Recorder.StopAsync(RecordJournal.Interrupted).ConfigureAwait(false);
            if (Finish(active) is { } job)
            {
                _stoppedItself = job;
            }
        }
    }

    /// <summary>用户要退出时先问一句。没有在录、都存好了就不问。只能在 UI 线程调用</summary>
    /// <returns>可不可以退出</returns>
    internal bool ConfirmExit() => GetExitProblem() is not { } problem
        || ThemedMessageBox.ShowTranslated(I18nService.Instance.Translate(problem), ThemedMessageBox.MessageBoxIcon.Question, I18nService.Instance.Translate("仍要退出 BetterGI 吗？"), MessageBoxButton.YesNo, MessageBoxResult.No) == MessageBoxResult.Yes;

    private static ControlRecordStopped ToStopped(RecordingJob job) => new(job.Session, job.Pending, job.RecordProblem);

    private static ControlRecordResult Build(RecordSession session)
    {
        var header = session.Header;
        var scripts = new RecordingBuilder(header, session.Samples, session.Events, (at, range) => FindTeleport(at.Map ?? header.MapName, at.X, at.Y, range)).Build();
        if (scripts.Count == 0)
        {
            throw new ControlException(RecordingOrganizer.NothingRecorded, I18nText.Key("没有录到可以回放的内容：角色没有移动，也没有对话和交互。"));
        }

        return RecordedScriptSaver.Save(ScriptFolder, GetFreeName(header, scripts), scripts);
    }

    /// <summary>不覆盖已有的脚本，重名时加编号</summary>
    private static string GetFreeName(RecordHeader header, IReadOnlyList<RecordedScript> scripts)
    {
        var name = RecordingBuilder.ToFileName(header.Name ?? scripts[0].Info.Stages?[0] ?? string.Empty);
        if (name.Length == 0)
        {
            name = $"录制 {header.StartedAt:MMdd-HHmm}";
        }

        return Enumerable.Range(1, int.MaxValue).Select(x => x == 1 ? name : $"{name}({x})")
            .First(x => Enumerable.Range(0, scripts.Count).All(i => !Exists(RecordedScriptSaver.GetPartName(x, i))));

        static bool Exists(string name) => Directory.Exists(Path.Combine(ScriptFolder, name)) || File.Exists(Path.Combine(ScriptFolder, name + ".json"));
    }

    private static RecordedTeleport? FindTeleport(string mapName, double x, double y, double range)
    {
        if (!MapLazyAssets.Get().ScenesDic.TryGetValue(mapName, out var scene))
        {
            return null;
        }

        // 落地的位置和图标的位置可能差一截，离哪个近都算。一次性秘境做完任务可能消失，正好落在上面才算，那是刚传过来的
        var (point, distance) = scene.Points
            .Select(p => (Point: p, Distance: Math.Min(GetDistance(p.X, p.Y), GetDistance(p.TranX, p.TranY))))
            .Where(p => p.Point.Type != TeleportTargets.OneTimeDomainType || p.Distance <= 2)
            .MinBy(p => p.Distance);
        return point is not null && distance <= range ? new RecordedTeleport(point.X, point.Y, TeleportTargets.Describe(point)) : null;

        double GetDistance(double toX, double toY) => Math.Sqrt((toX - x) * (toX - x) + (toY - y) * (toY - y));
    }

    private static ControlException NotRecording() => new("not_recording", I18nText.Key("现在没有在录。"));

    /// <param name="Recorder">看画面、存原始记录</param>
    /// <param name="Job">跟着它认位置</param>
    /// <param name="Notice">开录时就有的提醒</param>
    private sealed record Active(SessionRecorder Recorder, RecordingJob Job, string? Notice)
    {
        internal string? Problem => Recorder.Problem ?? Notice;
    }
}
