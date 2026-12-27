using BetterGenshinImpact.GameTask.Observation;
using BetterGenshinImpact.GameTask.Recording;
using BetterGenshinImpact.Service.Control;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Control;

/// <summary>磁盘满了、录下的压在内存里：不能越积越多，把内存吃光</summary>
public sealed partial class RecordingOrganizerTests
{
    /// <summary>录完了，但一部分小地图写不进磁盘</summary>
    private RecordingJob RecordWithFullDisk(string session, int saved, int unsaved)
    {
        var store = Start(session);
        var job = _organizer.Follow(store);
        Walk(store, saved);
        _freeSpace = 0;
        Walk(store, unsaved);
        End(store, SessionRecorder.OutOfMemory);
        _organizer.Show(job);
        return job;
    }

    /// <summary>上一次的还压在内存里，不能再录一次叠上去；腾出空间后马上就能录，不用等下一次重试</summary>
    [Fact]
    public async Task NextRecording_IsRefusedWhilePreviousIsUnsaved()
    {
        _organizer.EnsureSaved();
        var job = RecordWithFullDisk("a", 10, 30);

        Assert.True(_organizer.UnsavedBytes > 0);
        Assert.Equal("disk_full", Assert.Throws<ControlException>(_organizer.EnsureSaved).Code);

        _freeSpace = long.MaxValue;
        _organizer.EnsureSaved();

        Assert.Equal(0, _organizer.UnsavedBytes);
        Assert.Equal(SessionRecorder.OutOfMemory, (await FinishAsync(job)).Problem);
        Assert.Equal(40, Directory.GetFiles(Path.Combine(_folder, "a")).Length);
    }

    /// <summary>腾不出磁盘空间时，用户可以丢掉没写进去的：内存放开，写进去的都在，认好的位置照样成脚本，也能接着录</summary>
    [Fact]
    public async Task Abandoned_FreesMemoryAndKeepsTheRest()
    {
        var job = RecordWithFullDisk("a", 10, 30);
        await WaitAsync(() => job.Pending == 0);

        _organizer.Abandon();

        Assert.Equal(0, _organizer.UnsavedBytes);
        _organizer.EnsureSaved();
        var result = await FinishAsync(job);
        Assert.NotNull(result.Scripts);
        Assert.Equal([SessionRecorder.OutOfMemory, RecordingJob.Abandoned], result.Problem!.Split(RecordingJob.ProblemSeparator));
        Assert.Null(job.Store);
        Assert.Equal(10, Directory.GetFiles(Path.Combine(_folder, "a")).Length);
        Assert.Equal(40, _archive.Read("a").Samples.Count);
        Assert.Equal(40, _archive.ReadPositions("a").Count);

        // 没有写不进去的，什么都不丢
        _freeSpace = long.MaxValue;
        await RecordAsync("b", 40);
        _organizer.Abandon();
        Assert.Null(_organizer.Jobs[^1].ToControl().Problem);
    }

    /// <summary>位置还没认完就丢掉：图没了的那些当作没认出来，不出错</summary>
    [Fact]
    public async Task Abandoned_WhileStillLocating()
    {
        using var canLoad = new ManualResetEventSlim();
        var openMap = _openMap;
        _openMap = name =>
        {
            canLoad.Wait(Timeout);
            return openMap(name);
        };
        var job = RecordWithFullDisk("a", 10, 30);

        _organizer.Abandon();
        canLoad.Set();

        Assert.NotNull((await FinishAsync(job)).Scripts);
        Assert.Equal(10, Assert.Single(_saved).Samples.Count(x => x.X is not null));
    }

    /// <summary>文字记录写不进去时也占内存，要一起算；能写了就按原来的顺序补上</summary>
    [Fact]
    public void Journal_CountsUnsavedText()
    {
        using var store = Start("a");
        var path = _archive.GetPath("a");
        using (var blocker = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            blocker.Lock(0, long.MaxValue);
            for (var i = 0; i < 20; i++)
            {
                store.Add(new RecordSample { T = i, Scene = FrameScenes.Dialog }, null);
            }

            Assert.True(store.HasUnsaved);
            Assert.InRange(store.UnsavedBytes, 20 * 10, 20 * 1000);
            Assert.Equal(0, store.MiniMaps.UnsavedBytes);
            blocker.Unlock(0, long.MaxValue);
        }

        Assert.True(store.Flush());
        Assert.Equal(0, store.UnsavedBytes);
        Assert.Equal(Enumerable.Range(0, 20).Select(x => (double)x), _archive.Read("a").Samples.Select(x => x.T));
    }

    /// <summary>文件已经关了，晚到的不记，也不出错</summary>
    [Fact]
    public void ClosedJournal_IgnoresLateWrites()
    {
        var journal = new RecordJournal(_archive.GetPath("a"), new RecordHeader { Format = RecordHeader.CurrentFormat, MapName = "Teyvat" });
        journal.End(new RecordEnd(1, null));
        journal.Dispose();

        journal.Add(new RecordEvent { T = 2, Kind = RecordEvent.Mark });

        Assert.True(journal.Flush());
        Assert.Equal(0, journal.UnsavedBytes);
        Assert.Empty(_archive.Read("a").Events);
    }
}
