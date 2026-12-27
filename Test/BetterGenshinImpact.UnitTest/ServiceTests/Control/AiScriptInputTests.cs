using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.Service.Control;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Control;

/// <summary>AI 脚本的入口检查和存取：查过才存，读出来再查一遍</summary>
public sealed class AiScriptInputTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"BetterGI.UnitTest.{Guid.NewGuid():N}", "McpScripts");

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(Path.GetDirectoryName(_folder)!, true); // 备份在旁边的 McpScriptsBackups，一起删掉
        }
    }

    private static (ControlAiScript Script, IReadOnlyList<string> Notes) Read(string json) =>
        ControlInput.CheckAiScript(Raw(json), new AiScriptAssets());

    private static ControlAiScript Raw(string json) => ControlInput.ReadAiScriptSave(JToken.Parse(json)).Script;

    [Fact]
    public void Save_ShouldNormalizeAndExplain()
    {
        var (script, notes) = Read("""
            {"name":" 赛道一 ","description":"从起点出发","steps":[
              {"kind":"hold","key":"forward","seconds":90,"at":0},
              {"kind":"look","turnDeg":270},
              {"kind":"repeat","times":500,"until":{"scene":"world"},"steps":[{"kind":"wait","seconds":0.5}]},
              {"kind":"snap","label":"终点"}
            ]}
            """);

        Assert.Equal("赛道一", script.Name);
        Assert.Equal("ai", script.GeneratedBy);
        Assert.Equal(60, script.Steps![0].Seconds);
        Assert.Equal(-90, script.Steps[1].TurnDeg);
        Assert.Equal(100, script.Steps[2].Times);
        Assert.Contains(notes, x => x.StartsWith("第 1 步") && x.Contains("seconds"));
        Assert.Contains(notes, x => x.StartsWith("第 2 步") && x.Contains("turnDeg"));
        Assert.Contains(notes, x => x.StartsWith("第 3 步") && x.Contains("times"));
    }

    [Theory]
    [InlineData("""{"name":"a","steps":[]}""", "至少")]
    [InlineData("""{"name":"a","steps":[{"kind":"press_key","key":"F4"}]}""", "只能是")]
    [InlineData("""{"name":"a","steps":[{"kind":"look_around"}]}""", "只能是")]
    [InlineData("""{"name":"a","steps":[{"kind":"press","key":"F12"}]}""", "一个字母或数字")]
    [InlineData("""{"name":"a","steps":[{"kind":"press","key":"enter"}]}""", "一个字母或数字")]
    [InlineData("""{"name":"a","steps":[{"kind":"path","file":"去雪山"}]}""", "没有附带路线")]
    [InlineData("""{"name":"a","steps":[{"kind":"handoff"}]}""", "message")]
    [InlineData("""{"name":"a","steps":[{"kind":"repeat","times":2,"steps":[{"kind":"handoff","message":"解谜"}]}]}""", "最外层")]
    [InlineData("""{"name":"a","steps":[{"kind":"sequence","steps":[{"kind":"jump"}]}]}""", "只能是")]
    [InlineData("""{"name":"a","steps":[{"kind":"hold","key":"attack","seconds":1}]}""", "key")]
    [InlineData("""{"name":"a","steps":[{"kind":"hold","key":"forward"}]}""", "seconds")]
    [InlineData("""{"name":"a","steps":[{"kind":"click_ui","x":1500,"y":10}]}""", "不是像素")]
    [InlineData("""{"name":"a","steps":[{"kind":"wait_for","until":{}}]}""", "至少要给")]
    [InlineData("""{"name":"a","steps":[{"kind":"wait_for","until":{"scene":"shop"}}]}""", "scene")]
    [InlineData("""{"name":"a","steps":[{"kind":"repeat","times":2,"steps":[{"kind":"repeat","times":2,"steps":[{"kind":"jump"}]}]}]}""", "套")]
    [InlineData("""{"name":"a","steps":[{"kind":"repeat","times":2,"steps":[{"kind":"jump","at":3}]}]}""", "at")]
    [InlineData("""{"name":"../a","steps":[{"kind":"jump"}]}""", "文件名")]
    [InlineData("""{"name":"CON","steps":[{"kind":"jump"}]}""", "文件名")]
    [InlineData("""{"name":"con.a","steps":[{"kind":"jump"}]}""", "文件名")]
    [InlineData("""{"format":"js","name":"a","steps":[{"kind":"jump"}]}""", "格式")]
    public void Save_ShouldRejectWhatIsNotAllowed(string json, string message)
    {
        var exception = Assert.Throws<ControlException>(() => Read(json));
        Assert.Equal("invalid_request", exception.Code);
        Assert.Contains(message, exception.Message);
    }

    [Fact]
    public void Save_ShouldAlwaysWalkInFollowGuide()
    {
        var step = Assert.Single(Read("""{"name":"a","steps":[{"kind":"follow_guide","lookOnly":true}]}""").Script.Steps!);

        Assert.Equal((false, 60), (step.LookOnly, step.Seconds));
    }

    [Theory]
    [InlineData("""{"routes":["a.json",null]}""")]
    [InlineData("""{"routes":[" "]}""")]
    public void Run_ShouldRejectEmptyRoute(string json)
    {
        var exception = Assert.Throws<ControlException>(() => ControlInput.ReadProjectRun(JToken.Parse(json)));
        Assert.Equal("invalid_request", exception.Code);
        Assert.Contains("routes", exception.Message);
    }

    [Fact]
    public void Save_ShouldLimitStepCount()
    {
        var steps = string.Join(',', Enumerable.Repeat("""{"kind":"jump"}""", 101));
        Assert.Contains("最多 100 步", Assert.Throws<ControlException>(() => Read($$"""{"name":"a","steps":[{{steps}}]}""")).Message);
    }

    [Fact]
    public void Store_ShouldRoundTripAndOverwrite()
    {
        var store = new AiScriptStore(_folder);
        var script = Raw("""{"name":"赛道一","steps":[{"kind":"hold","key":"forward","seconds":3},{"kind":"wait_for","until":{"prompt":""},"seconds":5}]}""");

        Assert.False(store.Save(script).Replaced);
        Assert.True(store.Save(script).Replaced);
        var (loaded, loadNotes, _) = store.Load("赛道一");

        Assert.Empty(loadNotes);
        Assert.Equal("赛道一", loaded.Name);
        Assert.Equal(2, loaded.Steps!.Count);
        Assert.Equal("forward", loaded.Steps[0].Key);
        Assert.Equal(string.Empty, loaded.Steps[1].Until!.Prompt);
        Assert.NotNull(loaded.SavedAt);
        Assert.Single(Directory.GetFiles(_folder));
    }

    /// <summary>手改过的文件读出来再查一遍，红线照旧</summary>
    [Fact]
    public void Store_ShouldRecheckFileOnLoad()
    {
        var store = new AiScriptStore(_folder);
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "改过.json"),
            """{"format":"bettergi-ai-script/1","name":"改过","steps":[{"kind":"look_around"}]}""");

        Assert.Equal("script_invalid", Assert.Throws<ControlException>(() => store.Load("改过")).Code);
        Assert.Equal("script_not_found", Assert.Throws<ControlException>(() => store.Load("没有")).Code);
        Assert.Equal("invalid_request", Assert.Throws<ControlException>(() => store.Load("..\\改过")).Code);
    }
}
