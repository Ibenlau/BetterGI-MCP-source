using System.Text.Json;
using BetterGenshinImpact.Model;
using BetterGenshinImpact.Service.Control;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Control;

/// <summary>
/// 临时运行的输入核对：只认 User 目录里已有的文件和脚本自己声明的设置
/// </summary>
public sealed class ControlRunTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("bgi-control-run-").FullName;
    private readonly string _root;

    public ControlRunTests()
    {
        _root = Path.Combine(_folder, "AutoPathing");
        Directory.CreateDirectory(Path.Combine(_root, "地方特产", "风车菊"));
        Directory.CreateDirectory(Path.Combine(_root, "脚本"));
        File.WriteAllText(Path.Combine(_root, "地方特产", "风车菊", "01-风车菊-10个.json"), "{}");
        File.WriteAllText(Path.Combine(_root, "根目录.json"), "{}");
        File.WriteAllText(Path.Combine(_root, "说明.txt"), "x");
        File.WriteAllText(Path.Combine(_root, "脚本", "manifest.json"), "{}");
        File.WriteAllText(Path.Combine(_folder, "外面.json"), "{}");
        // 名字以根目录开头的兄弟目录，不能当成在根目录里
        Directory.CreateDirectory(_root + "2");
        File.WriteAllText(Path.Combine(_root + "2", "a.json"), "{}");
    }

    public void Dispose() => Directory.Delete(_folder, true);

    [Fact]
    public void ResolveRoute_ShouldSplitFolderAndName()
    {
        Assert.Equal((Path.Combine("地方特产", "风车菊"), "01-风车菊-10个.json"), ControlRunInput.ResolveRoute(_root, @"地方特产\风车菊\01-风车菊-10个.json"));
        Assert.Equal((Path.Combine("地方特产", "风车菊"), "01-风车菊-10个.json"), ControlRunInput.ResolveRoute(_root, "地方特产/风车菊/01-风车菊-10个.json"));
        Assert.Equal((".", "根目录.json"), ControlRunInput.ResolveRoute(_root, "根目录.json"));
    }

    [Theory]
    [InlineData(@"..\外面.json")]
    [InlineData(@"地方特产\..\..\外面.json")]
    [InlineData(@"..\AutoPathing2\a.json")]
    [InlineData("说明.txt")]
    [InlineData("地方特产")]
    [InlineData("没有.json")]
    public void ResolveRoute_ShouldRejectAnythingElse(string route)
    {
        Assert.Equal("script_not_found", Assert.Throws<ControlException>(() => ControlRunInput.ResolveRoute(_root, route)).Code);
    }

    [Fact]
    public void ResolveRoute_ShouldRejectAbsolutePathOutsideRoot()
    {
        Assert.Throws<ControlException>(() => ControlRunInput.ResolveRoute(_root, Path.Combine(_folder, "外面.json")));
    }

    [Fact]
    public void EnsureScript_ShouldOnlyAcceptFolderWithManifest()
    {
        ControlRunInput.EnsureScript(_root, "脚本");
        foreach (var name in new[] { "地方特产", "..", ".", @"..\AutoPathing\脚本", "脚本/", "没有" })
        {
            Assert.Throws<ControlException>(() => ControlRunInput.EnsureScript(_root, name));
        }
    }

    private static readonly List<SettingItem> Items = JsonSerializer.Deserialize<List<SettingItem>>("""
        [
          {"name":"mode","type":"select","label":"模式","options":["扫描","采集"],"default":"扫描"},
          {"type":"separator"},
          {"name":"party","type":"input-text","label":"队伍"},
          {"name":"count","type":"input-text","label":"数量","default":"10"},
          {"name":"fast","type":"checkbox","label":"快","default":true},
          {"name":"slow","type":"checkbox","label":"慢"},
          {"name":"items","type":"multi-checkbox","label":"材料","options":["风车菊","薄荷"]},
          {"name":"areas","type":"multi-checkbox","label":"地区","options":["蒙德","璃月"],"default":["蒙德"]}
        ]
        """, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

    [Fact]
    public void BuildSettings_ShouldUseDeclaredDefaults()
    {
        IDictionary<string, object?> settings = ControlRunInput.BuildSettings(Items, null);

        Assert.Equal("扫描", settings["mode"]);
        Assert.Equal("10", settings["count"]);
        Assert.Equal(true, settings["fast"]);
        Assert.Equal(["蒙德"], (List<string>)settings["areas"]!);
        Assert.Empty((List<string>)settings["items"]!);
        // 没有默认值的不写，脚本里读到的是 undefined，与没打开过设置界面时一致
        Assert.False(settings.ContainsKey("party"));
        Assert.False(settings.ContainsKey("slow"));
    }

    [Fact]
    public void BuildSettings_ShouldApplyGivenValues()
    {
        IDictionary<string, object?> settings = ControlRunInput.BuildSettings(Items,
            JObject.Parse("""{"mode":"采集","count":25,"fast":false,"items":["薄荷"]}"""));

        Assert.Equal("采集", settings["mode"]);
        Assert.Equal("25", settings["count"]);
        Assert.Equal(false, settings["fast"]);
        Assert.Equal(["薄荷"], (List<string>)settings["items"]!);
    }

    [Theory]
    [InlineData("""{"unknown":1}""", "没有“unknown”")]
    [InlineData("""{"mode":"别的"}""", "没有“别的”这个选项")]
    [InlineData("""{"items":["霓裳花"]}""", "没有“霓裳花”这个选项")]
    [InlineData("""{"items":"薄荷"}""", "文字数组")]
    [InlineData("""{"fast":"是"}""", "true 或 false")]
    [InlineData("""{"party":{"a":1}}""", "应为文字")]
    public void BuildSettings_ShouldRejectInvalidValues(string given, string message)
    {
        var exception = Assert.Throws<ControlException>(() => ControlRunInput.BuildSettings(Items, JObject.Parse(given)));
        Assert.Equal("invalid_settings", exception.Code);
        Assert.Contains(message, exception.Message);
    }

    [Fact]
    public void ToAccount_ShouldBeStableAndHideUid()
    {
        Assert.Null(ControlRunInput.ToAccount(0));
        Assert.Equal(ControlRunInput.ToAccount(123456789), ControlRunInput.ToAccount(123456789));
        Assert.NotEqual(ControlRunInput.ToAccount(123456789), ControlRunInput.ToAccount(123456780));
        Assert.DoesNotContain("123456789", ControlRunInput.ToAccount(123456789));
    }

    [Fact]
    public void ItemCount_ShouldNotTurnUncertaintyIntoZero()
    {
        var counts = new Dictionary<string, int> { ["风车菊"] = 12, ["薄荷"] = -2 };

        Assert.Equal(new ControlItemCount("风车菊", 12, "counted"), ControlItemCount.From("风车菊", true, counts));
        Assert.Equal(new ControlItemCount("薄荷", null, "unreadable"), ControlItemCount.From("薄荷", true, counts));
        Assert.Equal(new ControlItemCount("清心", null, "not_found"), ControlItemCount.From("清心", true, counts));
        Assert.Equal(new ControlItemCount("不存在", null, "unknown_item"), ControlItemCount.From("不存在", false, counts));
    }
}
