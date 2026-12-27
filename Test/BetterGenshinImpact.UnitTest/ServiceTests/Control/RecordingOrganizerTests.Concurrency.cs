using System.Collections.Concurrent;
using BetterGenshinImpact.GameTask.Recording;
using BetterGenshinImpact.Service.Control;
using OpenCvSharp;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Control;

/// <summary>同一次录制不能一边录、一边整理或删；很费处理器的一次只做一个，随时能停；小地图不能越积越多</summary>
public sealed partial class RecordingOrganizerTests
{
    /// <summary>站着不动，后面的草和水还在动</summary>
    private static void Stand(SessionStore store, int count)
    {
        using var place = FakeMap.Draw(1000 + (store.Count - 1) * 2, MiniMapView.Clear);
        for (var i = 0; i < count; i++)
        {
            using var noise = new Mat(place.Size(), place.Type());
            Cv2.Randu(noise, Scalar.All(0), Scalar.All(4));
            using var miniMap = new Mat();
            Cv2.Add(place, noise, miniMap);
            store.Add(new RecordSample { T = store.Count * 0.25, Scene = "world", Slot = 1 }, miniMap);
        }
    }

    /// <summary>站着不动时只存一张，每一刻照样都有位置，从磁盘重新整理也一样</summary>
    [Fact]
    public async Task StandingStill_KeepsOneMiniMap()
    {
        var store = Start("a");
        var job = _organizer.Follow(store);
        Walk(store, 10);
        Stand(store, 30);
        Walk(store, 10);
        End(store);
        _organizer.Show(job);

        Assert.NotNull((await FinishAsync(job)).Scripts);
        Assert.NotNull((await FinishAsync(_organizer.Rebuild("a"))).Scripts);

        Assert.Equal(20, Directory.GetFiles(Path.Combine(_folder, "a")).Length);
        Assert.Equal(50, _archive.ReadPositions("a").Count);
        Assert.Equal(2, _saved.Count);
        Assert.All(_saved, x => Assert.All(x.Samples, y => Assert.NotNull(y.X)));
    }

    /// <summary>认到一半叫停，马上就停。录下的照样写完，还算没整理完，再整理一次就好</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Stopped_KeepsRecordingAndCanBeRepeated(bool isRebuild)
    {
        // 哪里都认不出，补认时要拿整张地图找一百多次
        FakeMap Hard() => new(9) { OnGlobalMatch = () => Thread.Sleep(20) };
        var openMap = _openMap;
        var store = Start("a");
        var job = _organizer.Follow(store);
        if (isRebuild)
        {
            Walk(store, 400);
            End(store);
            _organizer.Show(job);
            await FinishAsync(job);
            File.Delete(Path.Combine(_folder, "a.result.json"));
            _openMap = name => new GameLocator(name, Hard(), (_, _) => true);
            job = _organizer.Rebuild("a");
        }
        else
        {
            _openMap = name => new GameLocator(name, Hard(), (_, _) => true);
            Walk(store, 400);
            End(store);
            _organizer.Show(job);
        }

        await WaitAsync(() => job.Locator is { Remaining: > 0 });
        _organizer.Stop("a");
        var result = await FinishAsync(job).WaitAsync(TimeSpan.FromSeconds(1));

        Assert.Equal(RecordingJob.Stopped, result.Problem);
        Assert.Null(result.Scripts);
        Assert.True(Only().IsUnfinished);
        Assert.Equal(400, Directory.GetFiles(Path.Combine(_folder, "a")).Length);
        Assert.Null(_archive.Read("a").Problem);

        _openMap = openMap;
        Assert.NotNull((await FinishAsync(_organizer.Rebuild("a"))).Scripts);
        Assert.Equal(400, _archive.ReadPositions("a").Count);
    }

    /// <summary>要退出了：正在录的不再认位置，但接着存完</summary>
    [Fact]
    public async Task StopAll_DoesNotStopRecording()
    {
        var store = Start("a");
        var job = _organizer.Follow(store);
        Walk(store, 10);

        _organizer.StopAll();
        Walk(store, 10);
        Assert.True(job.IsRunning);
        End(store);
        _organizer.Show(job);

        Assert.Equal(RecordingJob.Stopped, (await FinishAsync(job)).Problem);
        Assert.Equal(20, Directory.GetFiles(Path.Combine(_folder, "a")).Length);
        Assert.Equal(20, _archive.Read("a").Samples.Count);
    }

    /// <summary>录完以后的补认很费处理器，几次录制的排队做。全认出来了的不用排，马上就有脚本</summary>
    [Fact]
    public async Task Leftovers_AreSearchedInTurn()
    {
        using var isOpening = new ManualResetEventSlim();
        using var canOpen = new ManualResetEventSlim();
        var opened = 0;
        var openMap = _openMap;
        // 认不出的那一段不到 10 秒，边录边认时不换地图，补认时才会去加载
        _openMap = name =>
        {
            if (name != "Teyvat")
            {
                Interlocked.Increment(ref opened);
                isOpening.Set();
                canOpen.Wait(Timeout);
            }

            return openMap(name);
        };

        var first = Record("a", MiniMapView.Hidden);
        Assert.True(isOpening.Wait(Timeout));
        var second = Record("b", MiniMapView.Hidden);
        Assert.NotNull((await FinishAsync(Record("c", MiniMapView.Clear))).Scripts);
        await WaitAsync(() => second.Pending == 0);
        await Task.Delay(100);
        Assert.Equal(1, opened);

        // 排着队的也能停
        _organizer.Stop("b");
        Assert.Equal(RecordingJob.Stopped, (await FinishAsync(second)).Problem);
        canOpen.Set();
        Assert.NotNull((await FinishAsync(first)).Scripts);
        Assert.NotNull((await FinishAsync(_organizer.Rebuild("b"))).Scripts);

        RecordingJob Record(string session, MiniMapView view)
        {
            var store = Start(session);
            var job = _organizer.Follow(store);
            Walk(store, 20);
            Walk(store, 30, view: view);
            Walk(store, 20);
            End(store);
            _organizer.Show(job);
            return job;
        }
    }

    /// <summary>正在录的不能整理、不能删小地图；正在整理的不能删；同时点好几次，也只整理一遍</summary>
    [Fact]
    public async Task SameRecording_IsHandledOnce()
    {
        var store = Start("a");
        var following = _organizer.Follow(store);
        Walk(store, 40);
        Assert.Equal("busy", Assert.Throws<ControlException>(() => _organizer.Rebuild("a")).Code);
        Assert.Equal("busy", Assert.Throws<ControlException>(() => _organizer.DeleteMiniMaps("a")).Code);
        End(store);
        _organizer.Show(following);
        await FinishAsync(following);

        using var canLoad = new ManualResetEventSlim();
        var openMap = _openMap;
        _openMap = name =>
        {
            canLoad.Wait(Timeout);
            return openMap(name);
        };
        var job = _organizer.Rebuild("a");
        Assert.Same(job, _organizer.Rebuild("a"));
        Assert.Equal("busy", Assert.Throws<ControlException>(() => _organizer.DeleteMiniMaps("a")).Code);

        // 排在它后面的，八处同时点
        var jobs = new ConcurrentBag<RecordingJob>();
        using var together = new Barrier(8);
        await Task.WhenAll(Enumerable.Range(0, together.ParticipantCount).Select(_ => Task.Factory.StartNew(() =>
        {
            for (var i = 0; i < 200; i++)
            {
                together.SignalAndWait();
                jobs.Add(_organizer.Rebuild($"{i}"));
            }
        }, TaskCreationOptions.LongRunning)));
        Assert.Equal(200, jobs.Distinct().Count());
        canLoad.Set();
        await FinishAsync(job);
        await WaitAsync(() => jobs.All(x => !x.IsRunning));

        _organizer.DeleteMiniMaps("a");
        Assert.Equal(0, Only().MiniMapBytes);
    }

    /// <summary>小地图一共太多时，从最旧的开始删，够了就停。没整理好的、正在录的不删；脚本和认出的位置都留着</summary>
    [Fact]
    public async Task Excess_IsRemovedFromTheOldest()
    {
        _saveError = new IOException("磁盘满");
        await RecordAsync("a", 40);
        _saveError = null;
        await RecordAsync("b", 40);
        await RecordAsync("c", 40);
        var active = Start("d");
        var job = _organizer.Follow(active);
        Walk(active, 40);
        var before = GetSizes();
        Assert.All(before.Values, x => Assert.True(x > 0));

        _organizer.Trim(before["a"] + before["b"] + before["c"]);
        Assert.Equal(before, GetSizes());
        _organizer.Trim(before["a"] + before["c"]);
        Assert.Equal(before["b"], before.Values.Sum() - GetSizes().Values.Sum());
        Assert.Equal(0, GetSizes()["b"]);
        _organizer.Trim(0);
        Assert.Equal([before["a"], 0, 0, before["d"]], GetSizes().OrderBy(x => x.Key).Select(x => x.Value));

        Assert.Equal(40, _archive.ReadPositions("b").Count);
        Assert.NotNull((await FinishAsync(_organizer.Rebuild("b"))).Scripts);
        End(active);
        _organizer.Show(job);
        await FinishAsync(job);

        Dictionary<string, long> GetSizes() => _archive.List().ToDictionary(x => x.Session, x => x.MiniMapBytes);
    }

    /// <summary>有地图没加载成的还要再认一次，不算整理好了</summary>
    [Fact]
    public void Excess_KeepsWhatNeedsLocatingAgain()
    {
        var header = new RecordHeader { Format = RecordHeader.CurrentFormat };
        RecordedSession[] sessions =
        [
            new("a", header, new ControlRecordJob { Problem = $"{SessionRecorder.TooLong}{RecordingJob.ProblemSeparator}{RecordingOrganizer.MapMissing}" }, 100),
            new("b", header, null, 100),
            new("c", header, new ControlRecordJob { Problem = SessionRecorder.TooLong }, 100),
            new("d", header, new ControlRecordJob(), 100)
        ];

        Assert.Equal(["c"], RecordingArchive.FindExcess(sessions, 300));
        Assert.Equal(["c", "d"], RecordingArchive.FindExcess(sessions, 0));
        Assert.Empty(RecordingArchive.FindExcess(sessions, 400));
    }
}
