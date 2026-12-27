using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.GameTask.Observation;
using BetterGenshinImpact.GameTask.Recording;
using BetterGenshinImpact.Service.I18n;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.Service.Control;

/// <summary>
/// 在后台把录好的整理成脚本，和录制互不等待。只读原始记录，哪一步出错都能从头再来
/// </summary>
/// <param name="archive">录过的</param>
/// <param name="createLocator">按开头信息准备认位置要用的地图，不认了的时候停下</param>
/// <param name="save">理出步骤，存成脚本</param>
/// <param name="changed">有一次开始或结束整理了</param>
/// <param name="logger">日志</param>
internal sealed class RecordingOrganizer(
    RecordingArchive archive,
    Func<RecordHeader, MiniMapStore, CancellationToken, SampleLocator> createLocator,
    Func<RecordSession, ControlRecordResult> save,
    Action changed,
    ILogger logger)
{
    /// <summary>没有东西可以回放，再整理也一样</summary>
    internal const string NothingRecorded = "nothing_recorded";

    internal static readonly string ReadFailed = I18nText.Key("录制记录读不出来，文件可能坏了或正被别的程序占用");

    internal static readonly string LocateFailed = I18nText.Key("认位置时出错了。录下的都还在，可以再整理一次");

    internal static readonly string MapMissing = I18nText.Key("有地图没能加载，有一段可能因此没认出位置。录下的都还在，可以再整理一次");

    internal static readonly string SaveFailed = I18nText.Key("脚本没能存下来，多半是磁盘满了。录下的都还在，可以再整理一次");

    internal static readonly string BuildFailed = I18nText.Key("整理时出错了。录下的都还在，可以再整理一次");

    internal static readonly string PreviousUnsaved = I18nText.Key("上一次录的有一部分因为磁盘满了还没写进去，先占着内存，现在不能再录。请先腾出磁盘空间，之后会自动写好；实在腾不出来，可以在 BetterGI 的“MCP”页点“丢掉没写进去的”");

    private static readonly string Deleting = I18nText.Key("正在删这一次的小地图，删完再试。");

    /// <summary>整理完的留几个给人看</summary>
    private const int KeptJobs = 3;

    /// <summary>下面三样都要锁着它才能碰：同一次录制不能一边录、一边整理或删小地图</summary>
    private readonly List<RecordingJob> _jobs = [];

    /// <summary>跟着正在录的那一次认位置的，录完才列出来</summary>
    private RecordingJob? _following;

    private readonly HashSet<string> _deleting = [];

    /// <summary>重新整理，和录完以后的补认，都很费处理器，一次只做一个</summary>
    private readonly SemaphoreSlim _heavy = new(1, 1);

    /// <summary>磁盘写不进去时，隔这么久再试</summary>
    internal TimeSpan RetryInterval { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>正在整理的和刚整理完的，最近的在后</summary>
    internal IReadOnlyList<RecordingJob> Jobs
    {
        get
        {
            lock (_jobs)
            {
                return _jobs.ToList();
            }
        }
    }

    /// <summary>跟着正在录的那一次认位置的，没在录时为 null</summary>
    internal RecordingJob? Following
    {
        get
        {
            lock (_jobs)
            {
                return _following;
            }
        }
    }

    /// <summary>还没全写进磁盘的，连同正在录的</summary>
    private IReadOnlyList<SessionStore> Stores
    {
        get
        {
            lock (_jobs)
            {
                return _jobs.Append(_following).Select(x => x?.Store).OfType<SessionStore>().ToList();
            }
        }
    }

    /// <summary>有多少字节没写进磁盘、只在内存里，连同正在录的</summary>
    internal long UnsavedBytes => Stores.Sum(x => x.UnsavedBytes);

    /// <summary>有一部分写不进磁盘，还只在内存里。只看一眼，不去写</summary>
    internal bool HasUnsaved => Stores.Any(x => x.HasUnsaved);

    /// <summary>把录下的都写进磁盘。正写到一半的等它写完，可能要很久，不要在界面线程上调用</summary>
    /// <returns>是不是全写进去了</returns>
    internal bool Flush() => Stores.All(x => x.Flush());

    /// <summary>再录一次之前，以前录的都要写进磁盘。两次的都压在内存里会把内存吃光，全都保不住</summary>
    internal void EnsureSaved()
    {
        if (!Flush())
        {
            throw new ControlException("disk_full", PreviousUnsaved);
        }
    }

    /// <summary>录完了却写不进磁盘的不要了，只在用户要求时用</summary>
    internal void Abandon()
    {
        foreach (var job in Jobs)
        {
            job.Abandon();
        }

        changed();
    }

    /// <summary>跟着正在录的这一次认位置，录完接着整理。录完后要调用 <see cref="Show"/> 才列出来</summary>
    internal RecordingJob Follow(SessionStore store)
    {
        var job = new RecordingJob(store.Session, store);
        lock (_jobs)
        {
            _following = job;
        }

        _ = Task.Run(() => FollowAsync(job, store));
        return job;
    }

    /// <summary>录完了，列出来</summary>
    internal void Show(RecordingJob job)
    {
        lock (_jobs)
        {
            _following = ReferenceEquals(_following, job) ? null : _following;
            Add(job);
        }

        changed();
    }

    /// <summary>从原始记录重新整理。正在整理的不重复开始</summary>
    internal RecordingJob Rebuild(string session)
    {
        RecordingJob job;
        lock (_jobs)
        {
            if (_following?.Session == session)
            {
                throw new ControlException("busy", I18nText.Key("这一次还在录，先停止再整理。"));
            }

            if (_deleting.Contains(session))
            {
                throw new ControlException("busy", Deleting);
            }

            if (FindRunning(session) is { } running)
            {
                return running;
            }

            _jobs.RemoveAll(x => x.Session == session);
            Add(job = new RecordingJob(session));
        }

        _ = Task.Run(() => RebuildAsync(job));
        changed();
        return job;
    }

    /// <summary>停下整理，录下的都留着。没在整理的什么也不做</summary>
    internal void Stop(string session)
    {
        lock (_jobs)
        {
            FindRunning(session)?.Cancel();
        }
    }

    /// <summary>要退出了，都停下，不再占着处理器</summary>
    internal void StopAll()
    {
        foreach (var job in Jobs.Append(Following))
        {
            job?.Cancel();
        }
    }

    /// <summary>删掉一次录制的小地图。原始记录、认出的位置和脚本都留着</summary>
    internal void DeleteMiniMaps(string session)
    {
        lock (_jobs)
        {
            if (_following?.Session == session)
            {
                throw new ControlException("busy", I18nText.Key("这一次还在录，录完再删。"));
            }

            if (FindRunning(session) is not null)
            {
                throw new ControlException("busy", I18nText.Key("正在整理这一次，整理完再删。"));
            }

            if (!_deleting.Add(session))
            {
                throw new ControlException("busy", Deleting);
            }
        }

        try
        {
            archive.GetMiniMaps(session).Delete();
        }
        finally
        {
            lock (_jobs)
            {
                _deleting.Remove(session);
            }
        }
    }

    /// <summary>小地图一共太多时，从最旧的开始删，直到不超过。只删整理好了的，见 <see cref="RecordingArchive.FindExcess"/></summary>
    /// <param name="max">一共最多占多少字节</param>
    internal void Trim(long max = RecordingArchive.MaxMiniMapBytes)
    {
        foreach (var session in RecordingArchive.FindExcess(archive.List(Following?.Session), max))
        {
            try
            {
                DeleteMiniMaps(session);
                logger.LogInformation("自动录制的小地图一共超过了 {Max} GB，最旧的 {Session} 已经整理好，删掉了它的小地图，脚本还在", max >> 30, session);
            }
            catch (Exception exception) when (exception is ControlException or IOException or UnauthorizedAccessException)
            {
                logger.LogDebug(exception, "自动录制：最旧的小地图没删成，下次再删");
            }
        }
    }

    private RecordingJob? FindRunning(string session) => _jobs.Find(x => x.IsRunning && x.Session == session);

    private void Add(RecordingJob job)
    {
        _jobs.Add(job);
        while (_jobs.Count > KeptJobs && _jobs.Find(x => !x.IsRunning) is { } old)
        {
            _jobs.Remove(old);
        }
    }

    private async Task FollowAsync(RecordingJob job, SessionStore store)
    {
        try
        {
            var saving = SaveRestAsync(job, store);
            var positions = await LocateAsync(job, store.Header, store.MiniMaps, store.Samples, false).ConfigureAwait(false);
            // 认位置出错、半路停下时，也要等录完、全写进磁盘才算结束
            await saving.ConfigureAwait(false);
            Save(job, store.ToSession(), positions);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "整理录制时出错");
            job.Fail(BuildFailed);
        }
        finally
        {
            job.End();
            changed();
        }
    }

    /// <summary>录完时磁盘还写不进去的，等腾出空间接着写，写完为止</summary>
    private async Task SaveRestAsync(RecordingJob job, SessionStore store)
    {
        await store.Ended.ConfigureAwait(false);
        while (!store.Flush())
        {
            await Task.Delay(RetryInterval).ConfigureAwait(false);
        }

        job.Release();
        store.Dispose();
    }

    private async Task RebuildAsync(RecordingJob job)
    {
        var isMyTurn = false;
        try
        {
            await _heavy.WaitAsync(job.Cancellation).ConfigureAwait(false);
            isMyTurn = true;
            var session = archive.Read(job.Session);
            job.RecordProblem = session.Problem;
            var miniMaps = archive.GetMiniMaps(job.Session);
            var known = archive.ReadPositions(job.Session);
            IReadOnlyList<RecordPosition>? positions = known;
            // 图还在的从头认：上次可能认错了，或者这一版认得更好。图不在的用上次认好的，挨着的也能从那里接着认
            var left = session.Samples.Where(x => miniMaps.Contains(x.MiniMapTime)).Select(x => x.T).ToHashSet();
            if (left.Count > 0)
            {
                var samples = session.WithPositions(known.Where(x => !left.Contains(x.T))).Samples;
                job.Count = samples.Count;
                positions = Merge(known, await LocateAsync(job, session.Header, miniMaps, ReadAllAsync(samples), true).ConfigureAwait(false));
            }

            Save(job, session, positions);
        }
        catch (OperationCanceledException)
        {
            job.Fail(RecordingJob.Stopped);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(exception, "录制记录读不出来");
            job.Fail(ReadFailed);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "整理录制时出错");
            job.Fail(BuildFailed);
        }
        finally
        {
            if (isMyTurn)
            {
                _heavy.Release();
            }

            job.End();
            changed();
        }
    }

    /// <summary>这次认出来的算数，没认出来的留着上次的，只会多不会少</summary>
    private static IReadOnlyList<RecordPosition>? Merge(IReadOnlyList<RecordPosition> known, IReadOnlyList<RecordPosition>? found) =>
        found?.Concat(known).DistinctBy(x => x.T).OrderBy(x => x.T).ToList();

    private static async IAsyncEnumerable<RecordSample> ReadAllAsync(IReadOnlyList<RecordSample> samples)
    {
        await Task.CompletedTask.ConfigureAwait(false);
        foreach (var sample in samples)
        {
            yield return sample;
        }
    }

    /// <summary>边录边认不用排队，跟得上；录完以后的补认要反复拿整张地图找，几次录制的排队做。都认出来了就不用排</summary>
    private async Task CompleteInTurnAsync(SampleLocator locator, CancellationToken cancellation)
    {
        if (!locator.HasLeftover)
        {
            return;
        }

        await _heavy.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            locator.Complete();
        }
        finally
        {
            _heavy.Release();
        }
    }

    /// <param name="job">哪一次</param>
    /// <param name="header">开头信息</param>
    /// <param name="miniMaps">存着的小地图</param>
    /// <param name="samples">要认的样本</param>
    /// <param name="isMyTurn">已经排到了，补认时不用再排</param>
    /// <returns>认出的位置。出错或停下时为 null</returns>
    private async Task<IReadOnlyList<RecordPosition>?> LocateAsync(RecordingJob job, RecordHeader header, MiniMapStore miniMaps, IAsyncEnumerable<RecordSample> samples, bool isMyTurn)
    {
        try
        {
            using var locator = createLocator(header, miniMaps, job.Cancellation);
            job.Locator = locator;
            await foreach (var sample in samples.WithCancellation(job.Cancellation).ConfigureAwait(false))
            {
                var isLocated = locator.Add(sample);
                job.Handle(sample.Scene == FrameScenes.World ? isLocated : null);
            }

            if (isMyTurn)
            {
                locator.Complete();
            }
            else
            {
                await CompleteInTurnAsync(locator, job.Cancellation).ConfigureAwait(false);
            }

            job.Notice = locator.IsMapMissing ? MapMissing : null;
            return locator.Positions;
        }
        catch (OperationCanceledException)
        {
            job.Fail(RecordingJob.Stopped);
            return null;
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "自动录制认位置时出错");
            job.Fail(job.Locator?.IsMapMissing == true ? MapMissing : LocateFailed);
            return null;
        }
    }

    private void Save(RecordingJob job, RecordSession session, IReadOnlyList<RecordPosition>? positions)
    {
        if (positions is null)
        {
            return;
        }

        try
        {
            archive.SavePositions(job.Session, positions);
            job.Complete(save(session.WithPositions(positions)));
        }
        catch (ControlException exception)
        {
            if (exception.Code == NothingRecorded && job.Notice is { } notice)
            {
                // 多半就是因为地图没加载成。加载好了再整理就有了，不能当作整理过了
                job.Notice = null;
                job.Fail(notice);
                return;
            }

            job.Fail(exception.Message);
            // 以前存成过脚本的，不改成没有
            if (exception.Code != NothingRecorded || archive.HasScripts(job.Session))
            {
                return;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(exception, "录制的脚本没能存下来");
            job.Fail(SaveFailed);
            return;
        }

        try
        {
            // 记下整理过了，重启后不再提醒
            archive.SaveResult(job.ToResult());
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(exception, "没能记下这次录制整理过了，重启后会再提醒一次");
        }
    }
}
