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

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"BetterGI.UnitTest.{Guid.NewGuid():N}");

    private string Package => Path.Combine(_folder, "支线");

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, true);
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
    public void Load_ShouldRejectWhatIsNotAllowed(string path, string content, string message)
    {
        Save(Steps);
        Write(path, content);
        var exception = Assert.Throws<ControlException>(() => new AiScriptStore(_folder).Load("支线"));
        Assert.Equal("script_invalid", exception.Code);
        Assert.Contains(message, exception.Message);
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
