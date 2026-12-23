using BetterGenshinImpact.Service.Control;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Control;

/// <summary>导入采集路线只添不删，用户自己的文件要原样留着</summary>
public sealed class RouteFolderTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("BetterGI.UnitTest.").FullName;

    private string Source => Path.Combine(_root, "下载的");

    private string Target => Path.Combine(_root, "矿物");

    public void Dispose() => Directory.Delete(_root, true);

    private static void Write(string folder, string path, string content)
    {
        var file = Path.Combine(folder, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
    }

    [Fact]
    public void AddTo_ShouldKeepUserFiles()
    {
        Write(Source, Path.Combine("水晶块", "1.json"), "仓库");
        Write(Source, Path.Combine("水晶块", "2.json"), "仓库");
        Write(Source, Path.Combine("萃凝晶", "1.json"), "仓库");
        Write(Target, Path.Combine("水晶块", "1.json"), "我的");
        Write(Target, Path.Combine("自己录的", "a.json"), "我的");
        Write(Target, "笔记.txt", "我的");

        RouteFolder.AddTo(Source, Target);

        Assert.Equal("我的", File.ReadAllText(Path.Combine(Target, "水晶块", "1.json")));
        Assert.Equal("我的", File.ReadAllText(Path.Combine(Target, "自己录的", "a.json")));
        Assert.Equal("我的", File.ReadAllText(Path.Combine(Target, "笔记.txt")));
        Assert.Equal("仓库", File.ReadAllText(Path.Combine(Target, "水晶块", "2.json")));
        Assert.Equal("仓库", File.ReadAllText(Path.Combine(Target, "萃凝晶", "1.json")));
    }

    [Fact]
    public void IsMissing_ShouldNoticeRoutesAnywhereInside()
    {
        Assert.True(RouteFolder.IsMissing(Target));
        Write(Target, "笔记.txt", string.Empty);
        Assert.True(RouteFolder.IsMissing(Target));
        Write(Target, Path.Combine("自己录的", "a.json"), "{}");
        Assert.False(RouteFolder.IsMissing(Target));
    }
}
