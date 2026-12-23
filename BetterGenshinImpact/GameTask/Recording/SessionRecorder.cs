using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Recognition.OpenCv;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using BetterGenshinImpact.GameTask.Model.Area;
using BetterGenshinImpact.GameTask.Observation;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.Service.I18n;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.Recording;

/// <summary>
/// 录制中的一次：在后台定时看画面，把状态、小地图和发生的事存下来。只看，不发任何输入，也不占用任务锁。
/// 这里不认位置，认得慢、认错、出错都不影响录
/// </summary>
internal sealed class SessionRecorder
{
    internal static readonly string Disconnected = I18nText.Key("与游戏的连接断开了，后面的没有录到");

    internal static readonly string TooLong = I18nText.Key("录满了 6 小时，后面的没有录到");

    internal static readonly string OutOfMemory = I18nText.Key("磁盘满了，内存里也放不下了，后面的没有录到");

    internal static readonly string Broken = I18nText.Key("录制出错停下了，后面的没有录到");

    internal static readonly string NoFrame = I18nText.Key("截不到游戏画面，这一段没有录到");

    internal static readonly string DiskFull = I18nText.Key("磁盘空间不够，新录的先放在内存里。请腾出空间，之后会自动写进去；在那之前不要关 BetterGI");

    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(250);

    private static readonly TimeSpan QuestInterval = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan PartyInterval = TimeSpan.FromSeconds(5);

    private const int PartySize = 4;

    private const int MaxPartyReads = 6;

    /// <summary>最长录多久，免得忘了停一直占磁盘</summary>
    private static readonly TimeSpan MaxDuration = TimeSpan.FromHours(6);

    /// <summary>磁盘写不进去时，内存里最多放这么多。再放下去整个程序会退出，全都保不住</summary>
    private const long MaxUnsavedBytes = 1L << 30;

    /// <summary>这么多秒都没读到画面才提醒</summary>
    private const double NoFrameSeconds = 10;

    private readonly GameRuntime _runtime;
    private readonly GameFrameObserver _observer;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _cancellation = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Task _loop;
    private TimeSpan _nextQuest;
    private TimeSpan _nextParty;
    private double? _failingSince;
    private volatile string? _stopReason;
    private int _partyReads;

    /// <param name="runtime">已经连上的游戏</param>
    /// <param name="observer">看画面</param>
    /// <param name="store">存到哪里</param>
    /// <param name="logger">日志</param>
    internal SessionRecorder(GameRuntime runtime, GameFrameObserver observer, SessionStore store, ILogger logger)
    {
        _runtime = runtime;
        _observer = observer;
        _logger = logger;
        Store = store;
        _loop = Task.Run(RunAsync);
    }

    internal SessionStore Store { get; }

    internal double Seconds => Math.Round(_clock.Elapsed.TotalSeconds);

    /// <summary>正在录时出了什么问题，好了就变回 null。自己停下的原因不在这里，写在记录的结尾</summary>
    internal string? Problem => Store.DiskProblem is not null ? DiskFull : _failingSince is { } since && Now - since >= NoFrameSeconds ? NoFrame : null;

    /// <summary>最近一次读到的任务文字</summary>
    internal string? Quest { get; private set; }

    internal void Mark(string? message) => Store.Add(new RecordEvent { T = Now, Kind = RecordEvent.Mark, Message = message });

    /// <summary>记下控制口做的动作。第一版整理时还不用，以后 AI 跑图录制靠它</summary>
    internal void AddAction(GameAction action, bool isCompleted) =>
        Store.Add(new RecordEvent { T = Now, Kind = RecordEvent.McpAction, Action = action, Completed = isCompleted });

    /// <summary>停止录制，最后一帧存完就返回</summary>
    /// <param name="reason">不是用户要停的时候，写进记录的原因</param>
    internal async Task StopAsync(string? reason = null)
    {
        _stopReason = reason;
        await _cancellation.CancelAsync().ConfigureAwait(false);
        await _loop.ConfigureAwait(false);
    }

    private double Now => Math.Round(_clock.Elapsed.TotalSeconds, 2);

    private async Task RunAsync()
    {
        string? problem = null;
        try
        {
            problem = await WatchAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            problem = _stopReason;
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "自动录制中断");
            problem = Broken;
        }
        finally
        {
            _clock.Stop();
            Store.End(new RecordEnd(Now, problem));
        }
    }

    /// <returns>自己停下的原因</returns>
    private async Task<string> WatchAsync()
    {
        using var timer = new PeriodicTimer(Interval);
        while (true)
        {
            await timer.WaitForNextTickAsync(_cancellation.Token).ConfigureAwait(false);
            if (!ReferenceEquals(TaskContext.Instance().Runtime, _runtime) || !_runtime.Window.IsAlive)
            {
                return Disconnected;
            }

            if (_clock.Elapsed > MaxDuration)
            {
                return TooLong;
            }

            if (Store.MiniMaps.UnsavedBytes > MaxUnsavedBytes)
            {
                return OutOfMemory;
            }

            // 切出游戏时不记，整理时会当作暂停
            if (_runtime.Window.IsForeground)
            {
                TakeSample();
            }
        }
    }

    private void TakeSample()
    {
        try
        {
            var time = Now;
            var (sample, miniMap) = _observer.Read(_runtime, (region, state) => ReadSample(region, state, time));
            using (miniMap)
            {
                Quest = sample.Quest ?? Quest;
                Store.Add(sample, miniMap);
            }

            _failingSince = null;
        }
        catch (Exception exception)
        {
            // 一帧没截到、没认成，不影响后面的
            if (_failingSince is null)
            {
                _failingSince = Now;
                _logger.LogDebug(exception, "自动录制：有一帧没读到");
            }
        }
    }

    private (RecordSample Sample, Mat? MiniMap) ReadSample(ImageRegion region, FrameState state, double time)
    {
        var sample = new RecordSample { T = time, Scene = state.Scene, Yaw = state.YawDeg, Motion = state.Motion, Prompt = state.InteractPrompt, Slot = state.ActiveCharacter };
        if (state.Scene == FrameScenes.Dialog)
        {
            sample = sample with
            {
                Cursor = RuntimeActionGame.IsCursorShown() && RuntimeActionGame.GetCursor(_runtime) is var (x, y) ? [x, y] : null,
                Options = state.InteractPrompt is null ? null : DialogOptions.Find(GameFrameObserver.ReadTexts(region.SrcMat, DialogOptions.Area))
            };
        }

        if (state.Scene != FrameScenes.World)
        {
            return (sample, null);
        }

        if (_partyReads < MaxPartyReads && Store.Header.Party.Count < PartySize && state.ActiveCharacter is not null && _clock.Elapsed >= _nextParty)
        {
            ReadParty(region);
        }

        string? quest = null;
        if (_clock.Elapsed >= _nextQuest)
        {
            _nextQuest = _clock.Elapsed + QuestInterval;
            quest = ReadQuest(region.SrcMat);
        }

        // 小地图一律留下，能不能用以后再判断
        sample = sample with { Enemies = CountEnemies(region.SrcMat), Quest = quest };
        return (sample, new Mat(region.SrcMat, MapAssets.Get(region).MimiMapRect).Clone());
    }

    /// <summary>认队伍。点开始时游戏多半在后台，所以录的时候再认；认不全就过一会儿再试</summary>
    private void ReadParty(ImageRegion region)
    {
        _partyReads++;
        _nextParty = _clock.Elapsed + PartyInterval;
        var party = RecordParty.Read(region);
        if (party.Count > Store.Header.Party.Count)
        {
            Store.SetParty(party);
        }
    }

    private static string? ReadQuest(Mat frame)
    {
        var area = new FrameArea(QuestText.Region[0], QuestText.Region[1], QuestText.Region[2], QuestText.Region[3]);
        using var part = new Mat(frame, area.ToPixels(frame.Width, frame.Height));
        return QuestText.Clean(ScreenTextOcr.Service.OcrResult(part).Regions.OrderBy(x => x.Rect.Center.Y).Select(x => x.Text));
    }

    /// <summary>敌人血条是细长的纯红色。颜色与自动战斗找敌人时相同，范围避开小地图、队伍和技能</summary>
    internal static int CountEnemies(Mat frame)
    {
        var scale = frame.Width / 1920d;
        using var part = new Mat(frame, new Rect((int)(260 * scale), 0, (int)(1240 * scale), (int)(900 * scale)));
        using var mask = OpenCvCommonHelper.Threshold(part, new Scalar(255, 90, 90));
        using var labels = new Mat();
        using var stats = new Mat();
        using var centroids = new Mat();
        var count = Cv2.ConnectedComponentsWithStats(mask, labels, stats, centroids, PixelConnectivity.Connectivity4, MatType.CV_32S);
        return Enumerable.Range(1, count - 1).Count(i =>
            stats.At<int>(i, (int)ConnectedComponentsTypes.Height) is var height && height > 2 * scale && height < 13 * scale
            && stats.At<int>(i, (int)ConnectedComponentsTypes.Width) >= 12 * scale);
    }
}
