using System.Text;
using BetterGenshinImpact.Service.Control;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Control;

/// <summary>AI 覆盖脚本之前，旧的要整份留下，用户手动调过的不能丢</summary>
public sealed class AiScriptBackupTests : IDisposable
{
    private const string Route = """{"info":{},"positions":[{"x":1,"y":2}]}""";

    private readonly string _root = Directory.CreateTempSubdirectory("BetterGI.UnitTest.").FullName;

    private string Scripts => Path.Combine(_root, "McpScripts");

    private string Backups => Path.Combine(_root, "McpScriptsBackups", "赛道");

    private string[] Kept => Directory.GetDirectories(Backups, "*" + AiScriptBackups.KeepMark);

    public void Dispose() => Directory.Delete(_root, true);

    private ControlAiScriptSaved Save(int seconds, AiScriptFiles? files = null)
    {
        var json = $$"""{"name":"赛道","steps":[{"kind":"hold","key":"forward","seconds":{{seconds}}}]}""";
        return new AiScriptStore(Scripts).Save(ControlInput.ReadAiScriptSave(JToken.Parse(json)).Script, files);
    }

    private static AiScriptFiles Files(string route) => new() { Paths = new Dictionary<string, string> { ["去雪山"] = route } };

    [Fact]
    public void Save_ShouldKeepReplacedScript()
    {
        Assert.Null(Save(1).Backup);
        Assert.False(Directory.Exists(Backups));
        var file = Path.Combine(Scripts, "赛道.json");
        File.WriteAllText(file, File.ReadAllText(file).Replace("赛道", "我调过的"));
        var mine = File.ReadAllText(file);

        var saved = Save(2);

        Assert.True(saved.Replaced);
        Assert.Equal(mine, File.ReadAllText(Path.Combine(saved.Backup!, "赛道.json")));
        Assert.NotEqual(mine, File.ReadAllText(file));
    }

    /// <summary>AI 反复改只留最近几份；第一版和中间手动改过的那一份一直在</summary>
    [Fact]
    public void Save_ShouldNeverDropEditedVersion()
    {
        Save(1);
        Save(2);
        var file = Path.Combine(Scripts, "赛道.json");
        var mine = File.ReadAllText(file) + "\n";
        File.WriteAllText(file, mine);

        for (var i = 0; i < AiScriptBackups.MaxVersions + 5; i++)
        {
            Save(3 + i);
        }

        Assert.Equal(2, Kept.Length);
        Assert.Contains(Kept, x => File.ReadAllText(Path.Combine(x, "赛道.json")) == mine);
        Assert.Equal(AiScriptBackups.MaxVersions + 2, Directory.GetDirectories(Backups).Length);
        // 留下的是最近的，最新一份就是上一次存的
        Assert.Contains("\"seconds\": 16", File.ReadAllText(Path.Combine(Directory.GetDirectories(Backups).Max(StringComparer.Ordinal)!, "赛道.json")));
    }

    /// <summary>脚本包整份备份，只改过里面的路线也算改过</summary>
    [Fact]
    public void Save_ShouldKeepWholePackage()
    {
        Save(1, Files(Route));
        Save(2);
        var path = Path.Combine(Scripts, "赛道", "paths", "去雪山.json");
        var mine = Route.Replace("2", "20");
        File.WriteAllText(path, mine);

        var backup = Save(3, Files(Route)).Backup!;

        Assert.EndsWith(AiScriptBackups.KeepMark, backup);
        Assert.Equal(mine, File.ReadAllText(Path.Combine(backup, "赛道", "paths", "去雪山.json"), Encoding.UTF8));
        Assert.True(File.Exists(Path.Combine(backup, "赛道", "process.json")));
        Assert.Equal(Route, File.ReadAllText(path));
    }

    /// <summary>单个脚本改成脚本包时，原来的文件会删掉，备份里要有</summary>
    [Fact]
    public void Save_ShouldKeepFileTurnedIntoPackage()
    {
        Save(1);
        var backup = Save(2, Files(Route)).Backup!;
        Assert.False(File.Exists(Path.Combine(Scripts, "赛道.json")));
        Assert.True(File.Exists(Path.Combine(backup, "赛道.json")));
    }

    /// <summary>单个脚本改存成脚本包，写到一半出错：旧的照样能跑，并说明包没存完整；再存一次就好</summary>
    [Fact]
    public void Load_ShouldUseOldFileWhenPackageIsIncomplete()
    {
        Save(1);
        var path = Path.Combine(Scripts, "赛道", "paths", "去雪山.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, Route);
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            // 路线换不掉，主流程还没写就出错了
            Assert.ThrowsAny<Exception>(() => Save(2, Files(Route)));
        }

        Assert.False(File.Exists(Path.Combine(Scripts, "赛道", "process.json")));
        var (script, notes, assets) = new AiScriptStore(Scripts).Load("赛道");
        using (assets)
        {
            Assert.Equal(1, script.Steps![0].Seconds);
            Assert.Contains("没有存完整", Assert.Single(notes));
            Assert.Empty(assets.Paths);
        }

        Save(2, Files(Route));
        (script, notes, assets) = new AiScriptStore(Scripts).Load("赛道");
        using (assets)
        {
            Assert.Equal(2, script.Steps![0].Seconds);
            Assert.Empty(notes);
        }
    }

    /// <summary>包里没有主流程，也没有旧的单个脚本可用，还是照实说</summary>
    [Fact]
    public void Load_ShouldFailWhenNothingIsUsable()
    {
        Directory.CreateDirectory(Path.Combine(Scripts, "赛道"));

        var exception = Assert.Throws<ControlException>(() => new AiScriptStore(Scripts).Load("赛道"));

        Assert.Equal("script_not_found", exception.Code);
        Assert.Contains("process.json", exception.Message);
    }

    /// <summary>备份不了就不覆盖</summary>
    [Fact]
    public void Save_ShouldNotReplaceWithoutBackup()
    {
        Save(1);
        var file = Path.Combine(Scripts, "赛道.json");
        var old = File.ReadAllText(file);
        File.WriteAllText(Path.Combine(_root, "McpScriptsBackups"), "占着名字，建不了文件夹");

        Assert.ThrowsAny<IOException>(() => Save(2));
        Assert.Equal(old, File.ReadAllText(file));
    }
}
