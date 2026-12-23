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
/// <param name="createLocator">按开头信息准备认位置要用的地图</param>
/// <param name="save">理出步骤，存成脚本</param>
/// <param name="changed">有一次开始或结束整理了</param>
/// <param name="logger">日志</param>
internal sealed class RecordingOrganizer(
    RecordingArchive archive,
    Func<RecordHeader, MiniMapStore, SampleLocator> createLocator,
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

    /// <summary>整理完的留几个给人看</summary>
    private const int KeptJobs = 3;

    private readonly List<RecordingJob> _jobs = [];

    /// <summary>重新整理的一次一个，不和正在录的抢太多</summary>
    private readonly SemaphoreSlim _rebuilding = new(1, 1);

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

    /// <summary>跟着正在录的这一次认位置，录完接着整理。录完后要调用 <see cref="Show"/> 才列出来</summary>
    internal RecordingJob Follow(SessionStore store)
    {
        var job = new RecordingJob(store.Session, store);
        _ = Task.Run(() => FollowAsync(job, store));
        return job;
    }

    /// <summary>录完了，列出来</summary>
    internal void Show(RecordingJob job)
    {
        lock (_jobs)
        {
            _jobs.Add(job);
            while (_jobs.Count > KeptJobs && _jobs.Find(x => !x.IsRunning) is { } old)
            {
                _jobs.Remove(old);
            }
        }

        changed();
    }

    /// <summary>从原始记录重新整理。正在整理的不重复开始</summary>
    internal RecordingJob Rebuild(string session)
    {
        RecordingJob job;
        lock (_jobs)
        {
            if (_jobs.Find(x => x.IsRunning && x.Session == session) is { } running)
            {
                return running;
            }

            _jobs.RemoveAll(x => x.Session == session);
            job = new RecordingJob(session);
            _ = Task.Run(() => RebuildAsync(job));
        }

        Show(job);
        return job;
    }

    private async Task FollowAsync(RecordingJob job, SessionStore store)
    {
        try
        {
            var saving = SaveRestAsync(store);
            var positions = await LocateAsync(job, store.Header, store.MiniMaps, store.Samples).ConfigureAwait(false);
            // 认位置出错时，也要等录完、全写进磁盘才算结束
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
    private async Task SaveRestAsync(SessionStore store)
    {
        await store.Ended.ConfigureAwait(false);
        while (!store.Flush())
        {
            await Task.Delay(RetryInterval).ConfigureAwait(false);
        }

        store.Dispose();
    }

    private async Task RebuildAsync(RecordingJob job)
    {
        await _rebuilding.WaitAsync().ConfigureAwait(false);
        try
        {
            var session = archive.Read(job.Session);
            job.RecordProblem = session.Problem;
            var miniMaps = archive.GetMiniMaps(job.Session);
            var known = archive.ReadPositions(job.Session);
            IReadOnlyList<RecordPosition>? positions = known;
            // 图还在的从头认：上次可能认错了，或者这一版认得更好。图不在的用上次认好的，挨着的也能从那里接着认
            if (session.Samples.Any(x => miniMaps.Contains(x.T)))
            {
                var samples = session.WithPositions(known.Where(x => !miniMaps.Contains(x.T))).Samples;
                job.Count = samples.Count;
                positions = Merge(known, await LocateAsync(job, session.Header, miniMaps, ReadAllAsync(samples)).ConfigureAwait(false));
            }

            Save(job, session, positions);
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
            _rebuilding.Release();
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

    /// <returns>认出的位置。出错时为 null</returns>
    private async Task<IReadOnlyList<RecordPosition>?> LocateAsync(RecordingJob job, RecordHeader header, MiniMapStore miniMaps, IAsyncEnumerable<RecordSample> samples)
    {
        try
        {
            var locator = job.Locator = createLocator(header, miniMaps);
            await foreach (var sample in samples.ConfigureAwait(false))
            {
                var isLocated = locator.Add(sample);
                job.Handle(sample.Scene == FrameScenes.World ? isLocated : null);
            }

            locator.Complete();
            job.Notice = locator.IsMapMissing ? MapMissing : null;
            return locator.Positions;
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
