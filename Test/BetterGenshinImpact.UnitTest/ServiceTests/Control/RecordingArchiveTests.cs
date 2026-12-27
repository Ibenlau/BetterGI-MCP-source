using BetterGenshinImpact.GameTask.Recording;
using BetterGenshinImpact.Service.Control;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Control;

/// <summary>录过的文件夹里有奇怪的文件名，或有文件一时读不出来</summary>
public sealed class RecordingArchiveTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("BetterGI.UnitTest.").FullName;
    private readonly RecordingArchive _archive;

    public RecordingArchiveTests()
    {
        _archive = new RecordingArchive(_folder);
        new RecordJournal(_archive.GetPath("a"), new RecordHeader { Format = RecordHeader.CurrentFormat, MapName = "Teyvat" }).Dispose();
    }

    public void Dispose() => Directory.Delete(_folder, true);

    /// <summary>去掉后缀剩下“..”“.”或什么都不剩的不算录制：删它的小地图会删到别处</summary>
    [Fact]
    public void NamesPointingElsewhere_AreNotListed()
    {
        foreach (var name in new[] { "...jsonl", "..jsonl", ".jsonl", "a..jsonl" })
        {
            File.Copy(_archive.GetPath("a"), Path.Combine(_folder, name));
        }

        Assert.Equal(["a"], _archive.List().Select(x => x.Session));
        Assert.Null(_archive.Find("..", null));
        Assert.Equal("a", _archive.Find(null, null));
    }

    /// <summary>整理的结果正被别的程序占着：照样列出来，也不当成没存过脚本而盖掉它</summary>
    [Fact]
    public void LockedResult_IsStillListed()
    {
        using var locked = File.Open(Path.Combine(_folder, "a.result.json"), FileMode.Create, FileAccess.Write, FileShare.None);

        Assert.Null(Assert.Single(_archive.List()).Result);
        Assert.True(_archive.HasScripts("a"));
    }
}
