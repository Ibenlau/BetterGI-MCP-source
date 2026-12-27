using System.Collections.Concurrent;
using BetterGenshinImpact.GameTask.Observation;
using BetterGenshinImpact.GameTask.Recording;
using BetterGenshinImpact.Service.Control;
using Microsoft.Extensions.Logging.Abstractions;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Control;

/// <summary>录完以后的整理：哪一步出错都不丢录下的，随时能重来</summary>
public sealed partial class RecordingOrganizerTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"BetterGI.UnitTest.{Guid.NewGuid():N}");
    private readonly RecordingArchive _archive;
    private readonly RecordingOrganizer _organizer;
    private readonly ConcurrentQueue<RecordSession> _saved = [];
    private Func<string, GameLocator> _openMap = name => new GameLocator(name, new FakeMap(name == "Teyvat" ? 0 : 1), (_, _) => true);
    private Exception? _saveError;
    private long _freeSpace = long.MaxValue;

    public RecordingOrganizerTests()
    {
        _archive = new RecordingArchive(_folder);
        _organizer = new RecordingOrganizer(_archive,
            (_, miniMaps, cancellation) => new SampleLocator(["Teyvat", "TheChasm"], _openMap, miniMaps, NullLogger.Instance, cancellation),
            session =>
            {
                if (_saveError is { } error)
                {
                    throw error;
                }

                _saved.Enqueue(session);
                return new ControlRecordResult([new ControlAiScriptSaved("脚本", false, 1, null)], [], new RecordingInfo());
            },
            () => { },
            NullLogger.Instance) { RetryInterval = TimeSpan.FromMilliseconds(20) };
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, true);
        }
    }

    private SessionStore Start(string session)
    {
        var path = _archive.GetPath(session);
        return new SessionStore(path, new RecordHeader { Format = RecordHeader.CurrentFormat, MapName = "Teyvat" }, new MiniMapStore(Path.ChangeExtension(path, null), () => _freeSpace));
    }

    /// <summary>边走边录，每次样本走 2</summary>
    private static void Walk(SessionStore store, int count, int map = 0, MiniMapView view = MiniMapView.Clear)
    {
        for (var i = 0; i < count; i++)
        {
            var at = store.Count;
            using var miniMap = FakeMap.Draw(1000 + at * 2, view, map);
            store.Add(new RecordSample { T = at * 0.25, Scene = FrameScenes.World, Slot = 1 }, miniMap);
        }
    }

    private static void End(SessionStore store, string? problem = null) => store.End(new RecordEnd(store.Count * 0.25, problem));

    private static async Task<ControlRecordJob> FinishAsync(RecordingJob job)
    {
        await WaitAsync(() => !job.IsRunning);
        return job.ToControl();
    }

    private static async Task WaitAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(Timeout);
        while (!condition())
        {
            await Task.Delay(5, timeout.Token);
        }
    }

    private RecordedSession Only() => Assert.Single(_archive.List());

    [Fact]
    public async Task Finished_IsSavedWithEverythingKept()
    {
        var store = Start("a");
        var job = _organizer.Follow(store);
        store.Add(new RecordEvent { T = 0.1, Kind = RecordEvent.Mark, Message = "这里" });
        Walk(store, 40);
        End(store);
        _organizer.Show(job);

        var result = await FinishAsync(job);

        Assert.Null(result.Problem);
        Assert.Equal("脚本", Assert.Single(result.Scripts!).Name);
        Assert.True(Assert.Single(_saved).Samples.All(x => x is { X: not null, Map: "Teyvat" }));
        Assert.Equal(40, Directory.GetFiles(Path.Combine(_folder, "a")).Length);
        Assert.False(Only().IsUnfinished);
        var raw = _archive.Read("a");
        Assert.Null(raw.Problem);
        Assert.Single(raw.Events);
        Assert.All(raw.Samples, x => Assert.Null(x.X));
    }

    /// <summary>上一段还在认位置，下一段照样录、照样整理完</summary>
    [Fact]
    public async Task NextRecording_DoesNotWaitForThePrevious()
    {
        using var canLoad = new ManualResetEventSlim();
        var openMap = _openMap;
        _openMap = name =>
        {
            canLoad.Wait(Timeout);
            return openMap(name);
        };
        var first = Start("a");
        var firstJob = _organizer.Follow(first);
        Walk(first, 20);
        End(first);
        _organizer.Show(firstJob);
        await WaitAsync(() => firstJob.Locator is not null);

        _openMap = openMap;
        var second = Start("b");
        var secondJob = _organizer.Follow(second);
        Walk(second, 20);
        End(second);
        _organizer.Show(secondJob);

        Assert.NotNull((await FinishAsync(secondJob)).Scripts);
        var waiting = firstJob.ToControl();
        Assert.True(waiting.Running);
        Assert.Equal(20, waiting.Pending);
        canLoad.Set();
        Assert.NotNull((await FinishAsync(firstJob)).Scripts);
    }

    /// <summary>认位置的地图没加载成，或者存脚本时磁盘满了：录下的都在，再整理一次就好</summary>
    [Fact]
    public async Task Failure_CanBeRepeatedFromDisk()
    {
        var openMap = _openMap;
        _openMap = _ => throw new FileNotFoundException("地图");
        var store = Start("a");
        var job = _organizer.Follow(store);
        Walk(store, 40);
        End(store);
        _organizer.Show(job);
        Assert.Equal(RecordingOrganizer.MapMissing, (await FinishAsync(job)).Problem);
        Assert.True(Only().IsUnfinished);

        _openMap = openMap;
        _saveError = new IOException("磁盘满");
        Assert.Equal(RecordingOrganizer.SaveFailed, (await FinishAsync(_organizer.Rebuild("a"))).Problem);
        Assert.True(Only().IsUnfinished);

        _saveError = null;
        Assert.NotNull((await FinishAsync(_organizer.Rebuild("a"))).Scripts);
        Assert.False(Only().IsUnfinished);
        Assert.Equal(40, Assert.Single(_saved).Samples.Count(x => x.X is not null));
        Assert.Single(_organizer.Jobs);
    }

    /// <summary>磁盘满了接着录，腾出空间后一张不少</summary>
    [Fact]
    public async Task DiskFull_IsWrittenOnceThereIsRoom()
    {
        var store = Start("a");
        var job = _organizer.Follow(store);
        Walk(store, 10);
        _freeSpace = 0;
        Walk(store, 30);
        Assert.True(store.HasUnsaved);
        End(store);
        _organizer.Show(job);
        await WaitAsync(() => job.Pending == 0);
        await Task.Delay(100);
        Assert.True(job is { IsRunning: true, HasUnsaved: true });
        Assert.Equal(SessionRecorder.DiskFull, job.ToControl().Problem);

        _freeSpace = long.MaxValue;
        var result = await FinishAsync(job);

        Assert.NotNull(result.Scripts);
        Assert.Null(result.Problem);
        Assert.Equal(40, Directory.GetFiles(Path.Combine(_folder, "a")).Length);
    }

    /// <summary>自动重启、跑完关软件之前：先把正在录的结束存好，重开后还能整理</summary>
    [Fact]
    public async Task UnattendedExit_EndsRecordingFirst()
    {
        SessionStore? active = null;
        var exit = new RecordingExit(_organizer, () =>
        {
            End(active!, RecordJournal.Interrupted);
            _organizer.Show(_organizer.Following!);
            return Task.CompletedTask;
        });
        Assert.Null(exit.Problem);
        Assert.Null(await exit.EndAsync());

        active = Start("a");
        _organizer.Follow(active);
        Walk(active, 40);
        Assert.Equal(RecordingExit.Recording, exit.Problem);

        Assert.Null(await exit.EndAsync());

        Assert.Null(_organizer.Following);
        await WaitAsync(() => _organizer.Jobs.All(x => !x.IsRunning));
        Assert.Equal(40, _archive.Read("a").Samples.Count);
        Assert.Equal(RecordJournal.Interrupted, _archive.Read("a").Problem);
    }

    /// <summary>磁盘满了存不下来：不退出，在录的接着录；录完了也要等全写进去才能退出</summary>
    [Fact]
    public async Task UnattendedExit_WaitsForUnsaved()
    {
        var active = Start("a");
        var job = _organizer.Follow(active);
        var ends = 0;
        var exit = new RecordingExit(_organizer, () =>
        {
            ends++;
            return Task.CompletedTask;
        });
        _freeSpace = 0;
        Walk(active, 30);

        Assert.Equal(RecordingExit.Unsaved, await exit.EndAsync());
        Assert.Equal(0, ends);

        End(active);
        _organizer.Show(job);
        Assert.Equal(RecordingExit.Unsaved, exit.Problem);
        Assert.Equal(RecordingExit.Unsaved, await exit.EndAsync());

        _freeSpace = long.MaxValue;
        await FinishAsync(job);
        Assert.Null(exit.Problem);
        Assert.Null(await exit.EndAsync());
    }

    /// <summary>退出时正好有一张图写到一半：等它写完就能退出，不说成磁盘满了</summary>
    [Fact]
    public async Task UnattendedExit_WaitsForWriteInProgress()
    {
        using var writing = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        SessionStore active = new(_archive.GetPath("a"), new RecordHeader { Format = RecordHeader.CurrentFormat, MapName = "Teyvat" },
            new MiniMapStore(Path.Combine(_folder, "a"), () =>
            {
                writing.Set();
                release.Wait(Timeout);
                return long.MaxValue;
            }));
        var job = _organizer.Follow(active);
        var exit = new RecordingExit(_organizer, () =>
        {
            End(active);
            _organizer.Show(job);
            return Task.CompletedTask;
        });
        var walking = Task.Run(() => Walk(active, 1));
        Assert.True(writing.Wait(Timeout));
        Assert.True(active.MiniMaps.UnsavedBytes > 0);
        Assert.False(active.HasUnsaved);

        // 界面线程来问能不能退出时只看一眼，磁盘卡住了也不跟着卡
        Assert.Equal(RecordingExit.Recording, await Task.Run(() => exit.Problem).WaitAsync(TimeSpan.FromSeconds(5)));
        // 磁盘一直卡着，不能跟着一直等
        Assert.Equal(RecordingExit.Unsaved, await new RecordingExit(_organizer, () => Task.CompletedTask) { FlushTime = TimeSpan.FromMilliseconds(50) }.EndAsync());

        var ending = Task.Run(exit.EndAsync);
        await Task.Delay(100);
        Assert.False(ending.IsCompleted);
        release.Set();

        Assert.Null(await ending);
        await walking;
        Assert.Single(Directory.GetFiles(Path.Combine(_folder, "a")));
        await FinishAsync(job);
    }

    /// <summary>磁盘满着时进了对话、不存图：还是算没存好，腾出空间后接着写</summary>
    [Fact]
    public async Task DiskFull_IsRememberedWithoutNewMiniMaps()
    {
        var store = Start("a");
        var job = _organizer.Follow(store);
        _freeSpace = 0;
        Walk(store, 30);
        store.Add(new RecordSample { T = 100, Scene = FrameScenes.Dialog }, null);
        Assert.True(store.HasUnsaved);

        // 一次最多写 20 张：积着的还没写完，这时退出照样会丢，还算没存好
        _freeSpace = long.MaxValue;
        store.Add(new RecordSample { T = 101, Scene = FrameScenes.Dialog }, null);
        Assert.True(store.HasUnsaved);
        store.Add(new RecordSample { T = 102, Scene = FrameScenes.Dialog }, null);
        Assert.False(store.HasUnsaved);
        Assert.Equal(0, store.MiniMaps.UnsavedBytes);

        End(store);
        _organizer.Show(job);
        await FinishAsync(job);
    }

    /// <summary>录到一半 BetterGI 退出：重开后列得出来，整理时说明后面没录到</summary>
    [Fact]
    public async Task Interrupted_IsListedAndCanBeOrganized()
    {
        using (var store = Start("a"))
        {
            Walk(store, 40);
        }

        File.AppendAllText(_archive.GetPath("a"), "{\"sample\":{\"t\":10,");
        Assert.True(Only().IsUnfinished);

        var result = await FinishAsync(_organizer.Rebuild("a"));

        Assert.NotNull(result.Scripts);
        Assert.Equal(RecordJournal.Interrupted, result.Problem);
        Assert.Equal(40, Assert.Single(_saved).Samples.Count(x => x.X is not null));
        Assert.Equal(RecordJournal.Interrupted, Only().Result!.Problem);
    }

    /// <summary>录制自己停下时，原因跟着脚本一起给出来</summary>
    [Fact]
    public async Task StoppedItself_KeepsReason()
    {
        var store = Start("a");
        var job = _organizer.Follow(store);
        Walk(store, 40);
        End(store, SessionRecorder.Disconnected);
        _organizer.Show(job);

        var result = await FinishAsync(job);

        Assert.NotNull(result.Scripts);
        Assert.Equal(SessionRecorder.Disconnected, result.Problem);
        Assert.Equal(SessionRecorder.Disconnected, _archive.Read("a").Problem);
    }

    /// <summary>用户删了小地图，照样能用上次认好的位置重新整理</summary>
    [Fact]
    public async Task DeletedMiniMaps_StillHavePositions()
    {
        var store = Start("a");
        var job = _organizer.Follow(store);
        Walk(store, 40);
        End(store);
        _organizer.Show(job);
        await FinishAsync(job);
        Assert.True(Only().MiniMapBytes > 0);

        _archive.GetMiniMaps("a").Delete();
        Assert.Equal(0, Only().MiniMapBytes);
        await FinishAsync(_organizer.Rebuild("a"));

        Assert.Equal(2, _saved.Count);
        Assert.True(_saved.All(x => x.Samples.All(y => y.X is not null)));
    }

    /// <summary>录一段，整理好</summary>
    private async Task RecordAsync(string session, int count, int map = 0)
    {
        var store = Start(session);
        var job = _organizer.Follow(store);
        Walk(store, count, map);
        End(store);
        _organizer.Show(job);
        await FinishAsync(job);
    }

    /// <summary>小地图只剩一部分时重新整理，图不在的留着上次认好的位置</summary>
    [Theory]
    [InlineData(20)]
    [InlineData(3)]
    [InlineData(0)]
    public async Task PartlyDeletedMiniMaps_KeepKnownPositions(int left)
    {
        await RecordAsync("a", 40);
        var before = _archive.ReadPositions("a").OrderBy(x => x.T).ToList();
        Assert.Equal(40, before.Count);
        foreach (var file in Directory.GetFiles(Path.Combine(_folder, "a")).Order().SkipLast(left))
        {
            File.Delete(file);
        }

        await FinishAsync(_organizer.Rebuild("a"));
        await FinishAsync(_organizer.Rebuild("a"));

        Assert.Equal(before, _archive.ReadPositions("a").OrderBy(x => x.T));
        Assert.True(_saved.Last().Samples.All(x => x.X is not null));
    }

    /// <summary>重新整理时那张地图没加载成：以前认好的都在，说明原因，加载好了再整理就没有这句了</summary>
    [Fact]
    public async Task MissingMap_KeepsKnownPositionsAndSaysSo()
    {
        await RecordAsync("a", 200, 1);
        Assert.Equal(200, _archive.ReadPositions("a").Count);
        var openMap = _openMap;
        _openMap = name => name == "Teyvat" ? openMap(name) : throw new IOException("地图文件不在");

        var result = await FinishAsync(_organizer.Rebuild("a"));

        Assert.Equal(RecordingOrganizer.MapMissing, result.Problem);
        Assert.Equal(RecordingOrganizer.MapMissing, Only().Result!.Problem);
        Assert.All(_archive.ReadPositions("a"), x => Assert.Equal("TheChasm", x.Map));
        Assert.Equal(200, _saved.Last().Samples.Count(x => x.X is not null));

        _openMap = openMap;
        Assert.Null((await FinishAsync(_organizer.Rebuild("a"))).Problem);
        Assert.Equal(200, _archive.ReadPositions("a").Count);
    }

    /// <summary>刚录完就没加载成、一处都没认出来：不当作没录到，还列在没整理完的里</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task MissingMap_IsNotTakenAsNothingRecorded(int map)
    {
        var openMap = _openMap;
        var missing = map == 0 ? "Teyvat" : "TheChasm";
        _openMap = name => name != missing ? openMap(name) : throw new IOException("地图文件不在");
        _saveError = new ControlException(RecordingOrganizer.NothingRecorded, "没有录到");

        await RecordAsync("a", 200, map);

        Assert.Equal(RecordingOrganizer.MapMissing, Assert.Single(_organizer.Jobs).ToControl().Problem);
        Assert.True(Only().IsUnfinished);

        (_openMap, _saveError) = (openMap, null);
        Assert.Null((await FinishAsync(_organizer.Rebuild("a"))).Problem);
        Assert.Equal(200, _archive.ReadPositions("a").Count);
    }

    /// <summary>再整理时没理出东西，以前存成的脚本还列着</summary>
    [Fact]
    public async Task RebuildWithNothing_KeepsPreviousScripts()
    {
        await RecordAsync("a", 40);
        _saveError = new ControlException(RecordingOrganizer.NothingRecorded, "没有录到");

        Assert.Equal("没有录到", (await FinishAsync(_organizer.Rebuild("a"))).Problem);

        Assert.NotNull(Only().Result!.Scripts);
    }

    /// <summary>没有东西可以回放的，整理过就不再提醒</summary>
    [Fact]
    public async Task NothingRecorded_IsNotListedAgain()
    {
        _saveError = new ControlException(RecordingOrganizer.NothingRecorded, "没有录到");
        var store = Start("a");
        var job = _organizer.Follow(store);
        End(store);
        _organizer.Show(job);

        Assert.Equal("没有录到", (await FinishAsync(job)).Problem);
        Assert.False(Only().IsUnfinished);
    }

    /// <summary>以前录的没有结束行，也不知道存没存成脚本，不当作出了问题</summary>
    [Fact]
    public void OldRecording_IsNotReportedAsUnfinished()
    {
        new RecordJournal(_archive.GetPath("a"), new RecordHeader { MapName = "Teyvat" }).Dispose();

        Assert.False(Only().IsUnfinished);
        Assert.Null(_archive.Read("a").Problem);
    }
}
