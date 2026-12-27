using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Recording;
using BetterGenshinImpact.Service.Control;
using BetterGenshinImpact.Service.Instance;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Control;

/// <summary>录好的存成脚本包后马上自检：只提醒，文件照样留着、照样能跑。例子里的账号都是编的</summary>
public sealed class RecordingSaverTests : IDisposable
{
    private const string Leak = "UID：12345678";

    private readonly string _root = Directory.CreateTempSubdirectory("BetterGI.UnitTest.").FullName;

    private string Scripts => Path.Combine(_root, "McpScripts");

    public void Dispose() => Directory.Delete(_root, true);

    private static RecordedScript Script(params string[] handoffs) => new(
        [new GameAction { Kind = GameActionKinds.Path, File = "01" }, .. handoffs.Select(x => new GameAction { Kind = GameActionKinds.Handoff, Message = x })],
        new Dictionary<string, string> { ["01"] = """{"info":{"name":"01"},"positions":[{"x":-2296.123456789,"y":824.4}]}""" },
        new RecordingInfo { RecordedAt = DateTimeOffset.Now, BgiVersion = "0.68.0", MapName = "Teyvat", Seconds = 10, Warnings = ["有一段认不出位置"] },
        "自动录制");

    /// <summary>整理完以后，控制口给出去的样子</summary>
    private static JObject ToControl(ControlRecordResult result)
    {
        var job = new RecordingJob("a");
        job.Complete(result);
        job.End();
        return JObject.FromObject(job.ToControl(), InstanceIpcProtocol.Serializer);
    }

    [Fact]
    public void Clean_IsShareable()
    {
        var result = RecordedScriptSaver.Save(Scripts, "录制", [Script("解开机关")]);

        Assert.Equal(["有一段认不出位置"], result.Info.Warnings);
        Assert.Equal(["解开机关"], result.Handoffs);
        Assert.True((bool)ToControl(result)["shareable"]!);
    }

    [Fact]
    public void Leak_IsReportedButKept()
    {
        var result = RecordedScriptSaver.Save(Scripts, "录制", [Script("解开机关"), Script(Leak)]);

        Assert.Equal(["录制", "录制-2"], result.Scripts.Select(x => x.Name));
        var warnings = result.Info.Warnings!;
        Assert.Equal(3, warnings.Count);
        Assert.Equal("有一段认不出位置", warnings[0]);
        Assert.Contains("有 1 处不适合分享", warnings[1]);
        Assert.Contains("第 2 个脚本的 process.json", warnings[2]);
        Assert.All(warnings, x => Assert.DoesNotContain("12345678", x));
        var control = ToControl(result);
        Assert.False((bool)control["shareable"]!);
        Assert.Equal(warnings, control["info"]!["warnings"]!.Values<string>());

        // 用户自己的文件原样留着，照样能跑
        var (script, _, assets) = new AiScriptStore(Scripts).Load("录制-2");
        using (assets)
        {
            Assert.Equal(Leak, script.Steps![1].Message);
        }
    }

    [Fact]
    public void ManyLeaks_AreCountedButNotAllListed()
    {
        var result = RecordedScriptSaver.Save(Scripts, "录制", [Script([.. Enumerable.Repeat(Leak, RecordedScriptSaver.MaxListedIssues + 5)])]);

        Assert.Contains($"有 {RecordedScriptSaver.MaxListedIssues + 5} 处", result.Info.Warnings![1]);
        Assert.Equal(2 + RecordedScriptSaver.MaxListedIssues, result.Info.Warnings.Count);
    }

    /// <summary>名称截短后正好剩下 CON 这类设备名的，换一个存得下来的；重名时加编号</summary>
    [Theory]
    [InlineData("日落果", "日落果")]
    [InlineData("CON                               x", "录制 CON")]
    [InlineData("aux.第一段", "录制 aux.第一段")]
    public void FreeName_CanBeSaved(string name, string expected)
    {
        var header = new RecordHeader { Name = name };
        var first = RecordedScriptSaver.GetFreeName(Scripts, header, [Script()]);

        RecordedScriptSaver.Save(Scripts, first, [Script()]);

        Assert.Equal(expected, first);
        Assert.Equal($"{expected}(2)", RecordedScriptSaver.GetFreeName(Scripts, header, [Script()]));
    }

    /// <summary>以前的版本记下的结果里没有这一项，读出来是不知道，不当成可以分享</summary>
    [Fact]
    public void OldResult_IsUnknown()
    {
        var control = JObject.Parse("""{"session":"a","scripts":[],"info":{"seconds":1}}""").ToObject<ControlRecordJob>(InstanceIpcProtocol.Serializer)!;

        Assert.Null(control.Shareable);
    }
}
