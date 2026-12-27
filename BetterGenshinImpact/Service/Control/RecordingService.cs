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
using Microsoft.Extensions.Hosting;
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
    /// <summary>录 1 小时大约 0.5 GB，加上要留给系统的，不到两小时的量就提醒</summary>
    private const long LowSpace = (1L << 30) + MiniMapStore.MinFreeSpace;

    internal static readonly string LowSpaceNotice = I18nText.Key("磁盘空间不多了，录 1 小时大约要 0.5 GB，最好先腾出空间");

    private static readonly string SwitchFile = Global.Absolute(@"User\mcp-recording.json");
    private static readonly string SessionFolder = Global.Absolute(@"User\McpRecordings");
    private static readonly string ScriptFolder = Global.Absolute(@"User\McpScripts");

    /// <summary>开始、停止、退出前结束，一次只做一样。整理和删小地图由 <see cref="_organizer"/> 自己把关</summary>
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
        _exit = new RecordingExit(_organizer, async () => _stoppedItself = await EndAsync(RecordJournal.Interrupted).ConfigureAwait(false) ?? _stoppedItself);
        App.GetService<IHostApplicationLifetime>()?.ApplicationStopping.Register(_organizer.StopAll);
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
        var running = _organizer.Jobs.Where(x => x.IsRunning).Select(x => x.Session).Append(_organizer.Following?.Session).ToHashSet();
        return Sessions.Where(x => x.IsUnfinished && !running.Contains(x.Session)).Select(x => x.Session).ToList();
    }

    /// <summary>重新看一遍文件夹，小地图太多时先删掉最旧的。小地图可能有几万张，放到后台做</summary>
    private void Refresh()
    {
        var version = Interlocked.Increment(ref _refreshes);
        _ = Task.Run(() =>
        {
            try
            {
                _organizer.Trim();
                var sessions = _archive.List(_organizer.Following?.Session);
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

            await Task.Run(_organizer.EnsureSaved).ConfigureAwait(false);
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
        var config = BgiHost.Config;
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
        var store = new SessionStore(_archive.GetPath($"{header.StartedAt:yyyyMMdd_HHmmss_fff}"), header);
        var job = _organizer.Follow(store);
        return new Active(new SessionRecorder(runtime, _observer, store, () => _organizer.UnsavedBytes, _logger), job, notice);
    }

    /// <summary>录制自己停下时（游戏断开、录满时间等），和用户点了结束一样接着整理，并马上让人知道</summary>
    private async Task FinishAfterEndAsync(Active active)
    {
        await active.Recorder.Store.Ended.ConfigureAwait(false);
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (Finish(active) is { RecordProblem: { } problem } job)
            {
                _stoppedItself = job;
                // 写进日志，用户在游戏遮罩上就能看到
                _logger.LogWarning("自动录制停下了：{Problem}。前面录下的都在，正在整理成脚本", problem);
                SystemSounds.Exclamation.Play();
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>录完了，交给后台整理。已经交过的返回 null。在 <see cref="_gate"/> 里才能调用</summary>
    private RecordingJob? Finish(Active active)
    {
        if (!ReferenceEquals(_active, active))
        {
            return null;
        }

        active.Recorder.Dispose();
        _organizer.Show(active.Job);
        _active = null;
        IsRecording = false;
        _logger.LogInformation("自动录制已停止，共 {Seconds} 秒，还有 {Pending} 处位置要认", active.Recorder.Seconds, active.Job.Pending);
        return active.Job;
    }

    /// <summary>认不出时依次换别的地图</summary>
    private static SampleLocator CreateLocator(RecordHeader header, MiniMapStore miniMaps, CancellationToken cancellation)
    {
        string[] maps = [header.MapName, .. Enum.GetNames<MapTypes>().Where(x => x != header.MapName)];
        return new SampleLocator(maps, Open, miniMaps, App.GetLogger<SampleLocator>(), cancellation);

        // 提瓦特要占约 1 GB，和地图追踪共用一份；别的很小，平时又用不着，自己加载一份，认完就放掉
        GameLocator Open(string name) => new(name, MapManager.GetMap(name, header.MapMatchMethod),
            (x, y) => FindTeleport(name, x, y, RecordingBuilder.LandingRange) is not null, name == nameof(MapTypes.Teyvat));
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
        // 已经自己停下的，也当作这一次来停
        return ToStopped(await EndAsync(null).ConfigureAwait(false) ?? Interlocked.Exchange(ref _stoppedItself, null) ?? throw NotRecording());
    }

    /// <summary>用原始记录重新整理一遍，存成新的脚本，不动以前的。在后台做，马上返回</summary>
    /// <param name="session">记录的名称，不给时为最近一次</param>
    internal ControlRecordStopped Rebuild(string? session)
    {
        var found = _archive.Find(session, _organizer.Following?.Session) ?? throw new ControlException("session_not_found", I18nText.Key("没有找到这次录制的记录。"));
        return ToStopped(_organizer.Rebuild(found));
    }

    /// <summary>停下整理，录下的都留着，只给用户用</summary>
    internal void StopOrganizing(string session) => _organizer.Stop(session);

    /// <summary>删掉一次录制的小地图，只给用户用。原始记录、认出的位置和脚本都留着</summary>
    internal async Task DeleteMiniMapsAsync(string session)
    {
        try
        {
            await Task.Run(() => _organizer.DeleteMiniMaps(session)).ConfigureAwait(false);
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

    /// <summary>录完了却写不进磁盘的不要了，把内存让出来，只给用户用</summary>
    internal void AbandonUnsaved() => _organizer.Abandon();

    /// <summary>现在退出会少录或丢东西时，说明是什么；可以放心退出时为 null</summary>
    internal string? GetExitProblem() => _exit.Problem;

    /// <summary>自动重启、一条龙跑完关软件这些没人看着的退出，退出前调用：不弹窗问，先把正在录的结束存好</summary>
    /// <returns>存不下来、不能退出的原因，可以退出时为 null</returns>
    internal Task<string?> EndBeforeExitAsync() => _exit.EndAsync();

    /// <summary>停下正在录的，交给后台整理</summary>
    /// <param name="reason">不是用户要停的时候，写进记录的原因</param>
    /// <returns>停下的那一次，没在录时为 null</returns>
    private async Task<RecordingJob?> EndAsync(string? reason)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_active is not { } active)
            {
                return null;
            }

            await active.Recorder.StopAsync(reason).ConfigureAwait(false);
            return Finish(active);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>用户关主窗口时要不要先问。刚同意过就不用</summary>
    internal bool CanExitWithoutAsking => _exit.IsConfirmed || GetExitProblem() is null;

    /// <summary>用户要退出时先问一句。没有在录、都存好了，或者刚同意过，就不问。只能在 UI 线程调用</summary>
    /// <returns>可不可以退出</returns>
    internal bool ConfirmExit() =>
        // 主窗口已经关掉时托盘图标也没了，不退出只会剩一个看不见的进程，所以这时不再问
        Application.Current?.MainWindow is null || _exit.Confirm(problem =>
            ThemedMessageBox.ShowTranslated(I18nService.Instance.Translate(problem), ThemedMessageBox.MessageBoxIcon.Question, I18nService.Instance.Translate("仍要退出 BetterGI 吗？"), MessageBoxButton.YesNo, MessageBoxResult.No) == MessageBoxResult.Yes);

    private static ControlRecordStopped ToStopped(RecordingJob job) => new(job.Session, job.Pending, job.RecordProblem);

    private static ControlRecordResult Build(RecordSession session)
    {
        var header = session.Header;
        var scripts = new RecordingBuilder(header, session.Samples, session.Events, (at, range) => FindTeleport(at.Map ?? header.MapName, at.X, at.Y, range)).Build();
        if (scripts.Count == 0)
        {
            throw new ControlException(RecordingOrganizer.NothingRecorded, I18nText.Key("没有录到可以回放的内容：角色没有移动，也没有对话和交互。"));
        }

        return RecordedScriptSaver.Save(ScriptFolder, RecordedScriptSaver.GetFreeName(ScriptFolder, header, scripts), scripts);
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
