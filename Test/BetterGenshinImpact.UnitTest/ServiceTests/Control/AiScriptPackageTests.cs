using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Observation;
using BetterGenshinImpact.Service.Control;
using BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests;
using Newtonsoft.Json.Linq;
using OpenCvSharp;
using Vanara.PInvoke;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Control;

/// <summary>脚本包：存下来再读、展开指令、拒绝不该有的内容，以及从头到尾跑一遍</summary>
public sealed class AiScriptPackageTests : IDisposable
{
    private const string Route = """{"info":{},"positions":[{"x":1,"y":2}]}""";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"BetterGI.UnitTest.{Guid.NewGuid():N}", "McpScripts");

    private string Package => Path.Combine(_folder, "支线");

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(Path.GetDirectoryName(_folder)!, true); // 备份在旁边的 McpScriptsBackups，一起删掉
        }
    }

    private static byte[] Picture(int seed)
    {
        var pixels = new Vec3b[40, 60];
        var random = new Random(seed);
        for (var i = 0; i < pixels.Length; i++)
        {
            pixels[i / 60, i % 60] = new Vec3b((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256));
        }

        using var image = Mat.FromArray(pixels);
        return image.ToBytes();
    }

    private void Write(string path, string text)
    {
        var file = Path.Combine(Package, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }

    private ControlAiScriptSaved Save(string json, bool withFiles = true)
    {
        var (script, parts) = ControlInput.ReadAiScriptSave(JToken.Parse(json));
        return new AiScriptStore(_folder).Save(script, !withFiles ? null : new AiScriptFiles
        {
            Commands = parts.Commands ?? [],
            Paths = new Dictionary<string, string> { ["去雪山"] = Route },
            Images = new Dictionary<string, byte[]> { ["按钮"] = Picture(1) }
        });
    }

    private const string Steps = """
        {"name":"支线","steps":[
          {"kind":"path","file":"去雪山.json"},
          {"kind":"call","command":"对话","args":{"NPC":"小安","等待":0.2}},
          {"kind":"handoff","message":"解开机关"},
          {"kind":"click_ui","image":"按钮"},
          {"kind":"press","key":"t"}],
         "commands":{"对话":{"params":["NPC","等待"],"steps":[
          {"kind":"wait_for","until":{"prompt":"{NPC}"},"seconds":"{等待}"},{"kind":"interact","prompt":"和{NPC}说话"}]}}}
        """;

    [Fact]
    public void SaveAndLoad_ShouldExpandCommandsAndKeepOtherFiles()
    {
        var saved = Save(Steps);
        Assert.False(saved.Replaced);
        Assert.Equal(["对话"], saved.Commands);
        Assert.Equal(["按钮"], saved.Images);
        Assert.DoesNotContain("expanded", File.ReadAllText(Path.Combine(Package, "process.json")), StringComparison.OrdinalIgnoreCase);

        // 同名再存单独的步骤，只换主流程，指令和图还在
        Assert.True(Save(Steps, withFiles: false).Replaced);
        var (script, _, assets) = new AiScriptStore(_folder).Load("支线");
        using (assets)
        {
            var expanded = script.Steps![1].Expanded!;
            Assert.Equal("小安", expanded[0].Until!.Prompt);
            Assert.Equal(0.5, expanded[0].Seconds); // 0.2 低于下限，照样调整
            Assert.Equal("和小安说话", expanded[1].Prompt);
            Assert.Equal(Path.Combine(Package, "paths", "去雪山.json"), assets.Paths["去雪山"]);
        }

        Assert.Equal(["支线"], Directory.GetFileSystemEntries(_folder).Select(Path.GetFileName));
    }

    /// <summary>别人给的包里不该有的东西，说清是哪个，不运行</summary>
    [Theory]
    [InlineData("main.js", "x", "main.js")]
    [InlineData("templates/a.exe", "x", "templates/a.exe")]
    [InlineData("paths/control.json5", "{}", "control.json5")]
    [InlineData("tools/a.json", "{}", "tools")]
    [InlineData("paths/b.json", "{}", "没有路径点")]
    [InlineData("templates/b.png", "不是图", "读不出来")]
    [InlineData("commands/对话.json", """{"params":["NPC","等待"],"steps":[{"kind":"look_around"}]}""", "只能是")]
    [InlineData("commands/对话.json", """{"params":["NPC","等待"],"steps":[{"kind":"call","command":"对话","args":{"NPC":"a","等待":1}}]}""", "调用了自己")]
    [InlineData("commands/对话.json", """{"params":["NPC","等待"],"steps":[{"kind":"path","file":"..\\..\\x"}]}""", "没有叫")]
    [InlineData("commands/对话.json", """{"params":["别的"],"steps":[{"kind":"jump"}]}""", "缺少参数")]
    [InlineData("commands/对话.json", """{"params":["NPC","等待",null],"steps":[{"kind":"jump"}]}""", "params")]
    public void Load_ShouldRejectWhatIsNotAllowed(string path, string content, string message)
    {
        Save(Steps);
        Write(path, content);
        var exception = Assert.Throws<ControlException>(() => new AiScriptStore(_folder).Load("支线"));
        Assert.Equal("script_invalid", exception.Code);
        Assert.Contains(message, exception.Message);
    }

    /// <summary>单个脚本和脚本包的主流程也一样，大得离谱的不读进来</summary>
    [Theory]
    [InlineData("支线.json")]
    [InlineData("支线/process.json")]
    public void Load_ShouldRejectHugeFile(string file)
    {
        var path = Path.Combine(_folder, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, """{"name":"支线","steps":[{"kind":"jump"}]}""" + new string(' ', 4 << 20));

        var exception = Assert.Throws<ControlException>(() => new AiScriptStore(_folder).Load("支线"));

        Assert.Equal("script_invalid", exception.Code);
        Assert.Contains("太大", exception.Message);
    }

    private static string Repeat(string text, int count) => string.Concat(Enumerable.Repeat(text, count));

    /// <summary>一条指令，里面每一步的 label 都是同一段文字，用参数 p 调用一次</summary>
    private static string LabelScript(string label, int argLength, int steps = 1) => new JObject
    {
        ["name"] = "支线",
        ["steps"] = new JArray(new JObject { ["kind"] = "call", ["command"] = "截图", ["args"] = new JObject { ["p"] = new string('长', argLength) } }),
        ["commands"] = new JObject
        {
            ["截图"] = new JObject
            {
                ["params"] = new JArray("p"),
                ["steps"] = new JArray(Enumerable.Range(0, steps).Select(_ => new JObject { ["kind"] = "snap", ["label"] = label }))
            }
        }
    }.ToString();

    /// <summary>参数、换好参数的一段文字、整个脚本都有上限，刚好到上限的照常能用</summary>
    [Theory]
    [InlineData(1, 1000, 1, null)]
    [InlineData(1, 1001, 1, "最多 1000 字")]
    [InlineData(10, 1000, 1, null)]
    [InlineData(11, 1000, 1, "最多 10000 字")]
    [InlineData(10, 1000, 50, "内容太多")]
    [InlineData(300_000, 1000, 1, "最多 10000 字")]
    [InlineData(300_000, 0, 1, "最多 10000 字")]
    public void Save_ShouldLimitExpandedText(int uses, int argLength, int steps, string? message)
    {
        var json = LabelScript(Repeat("{p}", uses), argLength, steps);
        if (message is null)
        {
            Assert.Contains(Save(json).Notes!, x => x.Contains("已截短"));
            return;
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        var exception = Assert.Throws<ControlException>(() => Save(json));
        Assert.Equal("invalid_request", exception.Code);
        Assert.Contains(message, exception.Message);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 100 << 20); // 先查再换，不会真的展开
        Assert.False(Directory.Exists(_folder)); // 没通过就什么也不写
    }

    /// <summary>一层层往里传，每一层都放大，也拦得住</summary>
    [Fact]
    public void Save_ShouldLimitNestedArgs()
    {
        var json = JObject.Parse(LabelScript("{p}", 600));
        json["commands"]!["外层"] = JObject.Parse("""{"params":["p"],"steps":[{"kind":"call","command":"截图","args":{"p":"{p}{p}"}}]}""");
        json["steps"]![0]!["command"] = "外层";

        var exception = Assert.Throws<ControlException>(() => Save(json.ToString()));

        Assert.Equal("invalid_request", exception.Code);
        Assert.Contains("有 1200 字", exception.Message);
    }

    /// <summary>别人给的包直接放进文件夹、没经过保存的，运行前也拦</summary>
    [Fact]
    public void Load_ShouldLimitExpandedText()
    {
        Save(LabelScript("{p}", 1000));
        Write("commands/截图.json", $$"""{"params":["p"],"steps":[{"kind":"snap","label":"{{Repeat("{p}", 11)}}"}]}""");

        var exception = Assert.Throws<ControlException>(() => new AiScriptStore(_folder).Load("支线"));

        Assert.Equal("script_invalid", exception.Code);
        Assert.Contains("最多 10000 字", exception.Message);
    }

    [Fact]
    public void Save_ShouldRejectPlainImageAndUnsafeNames()
    {
        using var plain = new Mat(40, 60, MatType.CV_8UC3, Scalar.Gray);
        var bytes = plain.ToBytes();
        Assert.Contains("纯色", Assert.Throws<ControlException>(() => AiScriptPackage.DecodeImage("a", bytes)).Message);
        Assert.Throws<ControlException>(() => ControlInput.ReadAiScriptSave(JToken.Parse("""{"name":"a","images":{"..\\a":[0,0,50,50]}}""")));
        Assert.Throws<ControlException>(() => ControlInput.ReadAiScriptSave(JToken.Parse("""{"name":"a","images":{"a":[0,0,1920,1080]}}""")));
    }

    /// <summary>文件名不分大小写，也可以带扩展名写：存下来是同一个文件的，不能悄悄盖掉一个</summary>
    [Theory]
    [InlineData("A", "a")]
    [InlineData("a", "a.json")]
    public void Save_ShouldRejectSameFileTwice(string first, string second)
    {
        var command = JObject.Parse("""{"steps":[{"kind":"jump"}]}""");
        var json = new JObject { ["name"] = "支线", ["commands"] = new JObject { [first] = command, [second] = command } };
        var exception = Assert.Throws<ControlException>(() => ControlInput.ReadAiScriptSave(json));
        Assert.Equal("invalid_request", exception.Code);
        Assert.Contains("同一个文件", exception.Message);
    }

    /// <summary>走路线、执行指令、停下来交接，再从下一步接着跑到底</summary>
    [Fact]
    public async Task Run_ShouldStopAtHandoffAndResume()
    {
        Save(Steps);
        var (script, _, assets) = new AiScriptStore(_folder).Load("支线");
        using var _ = assets;
        var game = new FakeActionGame { State = () => FakeActionGame.World("和小安说话"), Image = (_, _) => new ImageMatch(300, 400, 0.95) };
        var progress = new AiScriptProgress();
        await new GameActionExecutor(game).RunScriptAsync(script.Steps!, progress, assets);

        Assert.Equal([assets.Paths["去雪山"]], game.Followed);
        Assert.Equal([User32.VK.VK_F], game.Pressed);
        Assert.Equal((false, ActionStopReasons.Handoff, 4), (progress.Completed, progress.StopReason, progress.ResumeFrom));
        Assert.Equal("解开机关", progress.GetSteps().Steps[^1]["message"]);
        Assert.Equal(["1", "2.1", "2.2", "2", "3"], progress.GetSteps().Steps.Select(x => x["step"]));

        progress = new AiScriptProgress();
        await new GameActionExecutor(game).RunScriptAsync(script.Steps!, progress, assets, 4);
        Assert.True(progress.Completed);
        Assert.Null(progress.ResumeFrom);
        Assert.Equal((300, 400), game.Cursor);
        Assert.Equal([User32.VK.VK_F, User32.VK.VK_LBUTTON, User32.VK.VK_T], game.Pressed);
    }

    /// <summary>找到图以后还是走同一套点击检查；找不到就停下，不乱点</summary>
    [Fact]
    public async Task ClickImage_ShouldStillBeCheckedAndNeverGuess()
    {
        using var assets = new AiScriptAssets();
        assets.Images["按钮"] = new Mat();
        var game = new FakeActionGame { State = () => FakeActionGame.Scene(FrameScenes.Menu), Image = (_, _) => new ImageMatch(500, 500, 0.9) };
        game.Texts.Add(new ScreenText("祈愿", 480, 490, 520, 510));
        GameAction[] steps = [new() { Kind = "click_ui", Image = "按钮" }];
        var progress = new AiScriptProgress();
        await new GameActionExecutor(game).RunScriptAsync(steps, progress, assets);
        Assert.Equal("needs_user", progress.GetSteps().Steps[0]["code"]);

        game.Image = (_, _) => new ImageMatch(500, 500, 0.6);
        progress = new AiScriptProgress();
        await new GameActionExecutor(game).RunScriptAsync(steps, progress, assets);
        Assert.Contains("0.6", (string)progress.GetSteps().Steps[0]["problem"]!);
        Assert.Equal(1, progress.ResumeFrom);
        Assert.Empty(game.Pressed);
    }

    /// <summary>真的在图上找一次，坐标要对；画面小于 1080P 时也能找到</summary>
    [Theory]
    [InlineData(1920)]
    [InlineData(1600)]
    public void ImageMatch_ShouldLocatePicture(int width)
    {
        using var picture = AiScriptPackage.DecodeImage("a", Picture(1));
        using var smooth = picture.GaussianBlur(new Size(9, 9), 3);
        using var full = new Mat(1080, 1920, MatType.CV_8UC3, Scalar.Gray);
        using (var place = new Mat(full, new Rect(960, 540, 60, 40)))
        {
            smooth.CopyTo(place);
        }

        using var frame = full.Resize(new Size(width, width * 9 / 16), 0, 0, InterpolationFlags.Area);
        var match = ImageMatch.Find(frame, smooth, FrameArea.Full);
        Assert.True(match.Score > 0.9, $"{match.Score}");
        Assert.InRange(match.X, 514, 517);
        Assert.InRange(match.Y, 516, 521);
        Assert.True(ImageMatch.Find(frame, smooth, new FrameArea(0, 0, 400, 400)).Score < 0.5);
    }
}
