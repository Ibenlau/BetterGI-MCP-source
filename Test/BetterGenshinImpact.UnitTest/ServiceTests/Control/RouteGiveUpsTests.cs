using BetterGenshinImpact.GameTask.AutoPathing;
using BetterGenshinImpact.GameTask.LogParse;
using Newtonsoft.Json;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Control;

/// <summary>官方的执行记录把放弃了的路线也算成功，靠时刻和文件名对上是哪一次</summary>
public sealed class RouteGiveUpsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("mcp-give-ups").FullName;

    public void Dispose() => Directory.Delete(_folder, true);

    private string FilePath => Path.Combine(_folder, "log", "McpRouteGiveUps.json");

    private static ExecutionRecord Record(string name, int startSeconds, int endSeconds) => new()
    {
        Type = "Pathing", ProjectName = name, IsSuccessful = true, StartTime = DateTime.Now.AddSeconds(startSeconds), EndTime = DateTime.Now.AddSeconds(endSeconds)
    };

    /// <summary>BetterGI 自动重启后读的是文件，也要认得出；执行记录本身也是从文件里读的</summary>
    [Fact]
    public void Contains_ShouldMatchOnlyThatRunAfterRestart()
    {
        new RouteGiveUps(FilePath).Add("a.json");
        var reopened = new RouteGiveUps(FilePath);
        var record = JsonConvert.DeserializeObject<ExecutionRecord>(JsonConvert.SerializeObject(Record("a.json", -5, 5)))!;

        Assert.True(reopened.Contains(record));
        Assert.False(reopened.Contains(Record("b.json", -5, 5))); // 别的路线
        Assert.False(reopened.Contains(Record("a.json", -60, -30))); // 同一条路线，早先走完的那次
        Assert.False(reopened.Contains(Record("a.json", 30, 60))); // 之后重试走完的那次
    }

    /// <summary>为什么没走完也要记得住；以前的版本没记原因，照样读得出</summary>
    [Fact]
    public void IsMapClosed_ShouldTellWhyTheLastPartStopped()
    {
        var giveUps = new RouteGiveUps(FilePath);
        giveUps.Add("a.json", true);
        giveUps.Add("b.json", true);
        giveUps.Add("b.json");
        File.WriteAllText(FilePath, File.ReadAllText(FilePath).Replace(",\"IsMapClosed\":false", ""));

        var reopened = new RouteGiveUps(FilePath);
        Assert.True(reopened.IsMapClosed(Record("a.json", -5, 5)));
        Assert.False(reopened.IsMapClosed(Record("b.json", -5, 5)));
        Assert.True(reopened.Contains(Record("b.json", -5, 5)));
        Assert.False(reopened.IsMapClosed(Record("c.json", -5, 5)));
    }

    /// <summary>文件写不进去时，这次运行里仍然要算数</summary>
    [Fact]
    public void Add_ShouldStillCountWhenFileCannotBeWritten()
    {
        File.WriteAllText(Path.Combine(_folder, "log"), "占住文件夹的名字");
        var giveUps = new RouteGiveUps(FilePath);

        giveUps.Add("a.json");

        Assert.True(giveUps.Contains(Record("a.json", -5, 5)));
    }

    [Fact]
    public void Add_ShouldRecoverFromDamagedFileAndDropOldOnes()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, "[ 坏了");
        var giveUps = new RouteGiveUps(FilePath);
        Assert.False(giveUps.Contains(Record("a.json", -5, 5)));

        var old = Enumerable.Range(0, RouteGiveUps.MaxCount).Select(i => new { File = $"{i}.json", Time = DateTime.Now });
        File.WriteAllText(FilePath, JsonConvert.SerializeObject(old));
        giveUps.Add("a.json");

        Assert.True(giveUps.Contains(Record("a.json", -5, 5)));
        Assert.True(giveUps.Contains(Record("1.json", -5, 5)));
        Assert.False(giveUps.Contains(Record("0.json", -5, 5)));
    }
}
