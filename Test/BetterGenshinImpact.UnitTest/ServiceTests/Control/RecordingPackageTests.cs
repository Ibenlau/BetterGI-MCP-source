using System.Text;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Recording;
using BetterGenshinImpact.Service.Control;
using OpenCvSharp;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Control;

/// <summary>脚本包分享前的检查：干净的放行，带账号、路径、别的文件的都拦下。例子里的账号和路径都是编的</summary>
public sealed class RecordingPackageTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"BetterGI.UnitTest.{Guid.NewGuid():N}");
    private readonly string _package;

    public RecordingPackageTests()
    {
        // 用真的保存流程存一个，和用户录出来的一样
        using var image = new Mat(40, 60, MatType.CV_8UC3, Scalar.Black);
        Cv2.Circle(image, new Point(30, 20), 12, Scalar.White, -1);
        new AiScriptStore(Path.Combine(_root, "McpScripts")).Save(
            new ControlAiScript
            {
                Name = "录制 1223-1011",
                Description = "自动录制。任务阶段：去找凯瑟琳 → 调查遗迹深处",
                Steps =
                [
                    new GameAction { Kind = GameActionKinds.Path, File = "01-去找凯瑟琳" },
                    new GameAction { Kind = GameActionKinds.WaitFor, Until = new AiScriptCondition { Image = "图标" } },
                    new GameAction { Kind = GameActionKinds.Handoff, Message = "录制时在这里停了约 30 秒\n看画面处理：没有要做的就接着跑" }
                ],
                Recording = new RecordingInfo { RecordedAt = DateTimeOffset.Now, BgiVersion = "0.68.0", GameVersion = "6.3.0", MapName = "Teyvat", Seconds = 109 }
            },
            new AiScriptFiles
            {
                Paths = { ["01-去找凯瑟琳"] = """{"info":{"name":"01"},"positions":[{"x":-2296.123456789,"y":824.4000000001,"type":"teleport"}]}""" },
                Images = { ["图标"] = image.ToBytes(".png") }
            });
        _package = Path.Combine(_root, "McpScripts", "录制 1223-1011");
    }

    public void Dispose() => Directory.Delete(_root, true);

    private void Write(string file, string text) => Write(file, Encoding.UTF8.GetBytes(text));

    private void Write(string file, byte[] content)
    {
        var path = Path.Combine(_package, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
    }

    private List<PackageIssueKind> Kinds() => ScriptPackageInspector.Inspect(_package).Select(x => x.Kind).Distinct().ToList();

    [Fact]
    public void RecordedPackage_IsClean()
    {
        Write("说明.md", "从 (2296.4, -824.4) 开始，12:30 以后再跑。来源 https://github.com/babalae/bettergi-scripts-list");
        Assert.Empty(ScriptPackageInspector.Inspect(_package));
    }

    [Theory]
    [InlineData("run.exe")]
    [InlineData("main.js")]
    [InlineData("paths/01.json.ps1")]
    [InlineData("paths/说明.png")]
    [InlineData("templates/图标.dll")]
    [InlineData("没有后缀")]
    [InlineData("scripts/a.json")]
    [InlineData("paths/more/a.json")]
    public void UnknownFile_IsRejected(string file)
    {
        Write(file, "{}");
        Assert.Equal([PackageIssueKind.FileType], Kinds());
    }

    /// <summary>改了扩展名的程序，和图片后面、图片里夹带的内容</summary>
    [Fact]
    public void DisguisedContent_IsRejected()
    {
        var png = File.ReadAllBytes(Path.Combine(_package, "templates", "图标.png"));
        Write("说明.txt", [(byte)'M', (byte)'Z', 0x90, 0, 3]);
        Write("templates/程序.png", [(byte)'M', (byte)'Z', 0x90, 0, 3]);
        Write("templates/尾巴.png", [.. png, .. "PK"u8]);
        Write("templates/文字.png", [.. png[..33], 0, 0, 0, 3, .. "tEXt"u8, .. "a\0b"u8, 0, 0, 0, 0, .. png[33..]]);
        Write("templates/截断.png", png[..^4]);

        var issues = ScriptPackageInspector.Inspect(_package);

        Assert.Equal(5, issues.Count);
        Assert.All(issues, x => Assert.Equal(PackageIssueKind.FileType, x.Kind));
    }

    [Theory]
    [InlineData(@"脚本在 C:\Tools\a.json", PackageIssueKind.LocalPath)]
    [InlineData("d:/games/a.json", PackageIssueKind.LocalPath)]
    [InlineData(@"\\nas\share\a.json", PackageIssueKind.LocalPath)]
    [InlineData(@"Users\someone\a.json", PackageIssueKind.LocalPath)]
    [InlineData("/home/someone/a", PackageIssueKind.LocalPath)]
    [InlineData(@"..\..\config.json", PackageIssueKind.Traversal)]
    [InlineData("加 123456789 联机", PackageIssueKind.Personal)]
    [InlineData("1234567890", PackageIssueKind.Personal)]
    [InlineData("UID：12345678", PackageIssueKind.Personal)]
    [InlineData("电话 138-0000-0000", PackageIssueKind.Personal)]
    [InlineData("联系 someone@example.com", PackageIssueKind.Personal)]
    [InlineData("QQ群 12345", PackageIssueKind.Personal)]
    [InlineData("ltoken_v2=abcdefgh", PackageIssueKind.Personal)]
    public void Leak_IsFoundWhereverItIs(string text, object kind)
    {
        // 说明文字、转义过的 JSON 文字、JSON 名称、注释，哪里都查
        Write("说明.txt", text);
        var escaped = string.Concat(text.Select(x => $"\\u{(int)x:x4}"));
        Write("paths/文字.json", $$"""{"positions":[{"x":1}],"note":"{{escaped}}"}""");
        Write("paths/名称.json", $$"""{"positions":[{"x":1}],"{{escaped}}":1}""");
        Write("paths/注释.json", $$"""{"positions":[{"x":1}]/* {{text}} */}""");

        var issues = ScriptPackageInspector.Inspect(_package);

        Assert.Equal(["paths/名称.json", "paths/文字.json", "paths/注释.json", "说明.txt"], issues.Select(x => x.File).Distinct().Order(StringComparer.Ordinal));
        Assert.All(issues, x => Assert.Equal((PackageIssueKind)kind, x.Kind));
        Assert.All(issues, x => Assert.DoesNotContain(text, x.Message)); // 结果会写进日志，不能再带一遍
    }

    [Theory]
    [InlineData("""{"positions":[1],"uid":12345678}""", PackageIssueKind.Personal)]
    [InlineData("""{"positions":[1],"n":123456789}""", PackageIssueKind.Personal)]
    [InlineData("""{"positions":[1],"nickname":["某人"]}""", PackageIssueKind.Personal)]
    [InlineData("""{"steps":[{"kind":"path","file":"sub/a"}]}""", PackageIssueKind.Traversal)]
    [InlineData("""{"positions":[1]""", PackageIssueKind.Unreadable)]
    [InlineData("", PackageIssueKind.Unreadable)]
    public void BadJson_IsRejected(string json, object kind)
    {
        Write("paths/a.json", json);
        Assert.Equal([(PackageIssueKind)kind], Kinds());
    }

    /// <summary>文件名也会一起分享，查到了也不在结果里再写一遍</summary>
    [Fact]
    public void LeakInFileName_IsFoundButNotRepeated()
    {
        Write("paths/123456789.json", """{"positions":[1]}""");

        var issue = Assert.Single(ScriptPackageInspector.Inspect(_package));

        Assert.Equal(PackageIssueKind.Personal, issue.Kind);
        Assert.DoesNotContain("123456789", issue.ToString());
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public void Size_IsLimitedForTheWholePackage(int extra, bool isClean)
    {
        var used = Directory.GetFiles(_package, "*", SearchOption.AllDirectories).Sum(x => new FileInfo(x).Length);
        var rest = (int)(ScriptPackageInspector.MaxBytes - used) + extra;
        Write("a.txt", new string('a', rest / 2));
        Write("b.txt", new string('a', rest - rest / 2));

        Assert.Equal(isClean ? [] : [PackageIssueKind.Size], Kinds());
    }

    /// <summary>缺主流程、读不出来的，都不能当作没问题</summary>
    [Fact]
    public void Unconfirmed_IsNotClean()
    {
        using (File.Open(Path.Combine(_package, "process.json"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Equal([PackageIssueKind.Unreadable], Kinds());
        }

        File.Delete(Path.Combine(_package, "process.json"));
        Assert.Equal([PackageIssueKind.Unreadable], Kinds());
        Assert.Equal(PackageIssueKind.Unreadable, Assert.Single(ScriptPackageInspector.Inspect(Path.Combine(_root, "没有"))).Kind);
    }

    /// <summary>文件夹联接不用管理员权限就能建，会把外面的文件带进来</summary>
    [Fact]
    public void Junction_IsRejected()
    {
        var outside = Directory.CreateDirectory(Path.Combine(_root, "outside")).FullName;
        File.WriteAllText(Path.Combine(outside, "a.json"), "{}");
        var link = Path.Combine(_package, "commands");
        using (var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{outside}\"") { CreateNoWindow = true })!)
        {
            process.WaitForExit();
        }

        Assert.True(Directory.Exists(link));
        Assert.Equal([PackageIssueKind.Traversal], Kinds());
        Directory.Delete(link);
    }
}
