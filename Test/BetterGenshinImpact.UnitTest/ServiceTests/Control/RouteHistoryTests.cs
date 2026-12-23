using BetterGenshinImpact.Service.Control;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Control;

/// <summary>跑过哪些路线的记录：MCP 服务端按这个格式读，丢了会重复跑没刷新的路线</summary>
public sealed class RouteHistoryTests : IDisposable
{
    private const string Route = @"地方特产\风车菊\01.json";

    private static readonly DateTime FinishedAt = new(2026, 12, 22, 3, 4, 5, 678, DateTimeKind.Utc);

    private readonly string _folder = Directory.CreateTempSubdirectory("bgi-route-history-").FullName;
    private readonly string _path;
    private readonly RouteHistory _history;

    public RouteHistoryTests()
    {
        _path = Path.Combine(_folder, "McpRoutes.json");
        _history = new RouteHistory(_path);
    }

    public void Dispose() => Directory.Delete(_folder, true);

    private JObject Read() => JsonConvert.DeserializeObject<JObject>(File.ReadAllText(_path), new JsonSerializerSettings { DateParseHandling = DateParseHandling.None })!;

    [Fact]
    public void Add_ShouldKeepEverythingAlreadyThere()
    {
        File.WriteAllText(_path, """{"last":"甲","accounts":{"甲":{"旧.json":"2026-12-01T00:00:00.000Z"},"乙":{"别的.json":"2026-12-02T00:00:00.000Z"}}}""");
        _history.SetAccount("乙");

        Assert.Null(_history.Add([(Route, FinishedAt)]));

        var file = Read();
        Assert.Equal("乙", (string?)file["last"]);
        Assert.Equal("2026-12-01T00:00:00.000Z", (string?)file["accounts"]!["甲"]!["旧.json"]);
        Assert.Equal("2026-12-02T00:00:00.000Z", (string?)file["accounts"]!["乙"]!["别的.json"]);
        Assert.Equal("2026-12-22T03:04:05.678Z", (string?)file["accounts"]!["乙"]![Route]);
        Assert.Single(Directory.GetFiles(_folder));
    }

    /// <summary>还没数过背包时，按最近一次的账号算；数过但认不出时，不能算到别的账号头上</summary>
    [Fact]
    public void Add_ShouldChooseAccount()
    {
        _history.Add([(Route, FinishedAt)]);
        Assert.Equal("unknown", (string?)Read()["last"]);

        File.WriteAllText(_path, """{"last":"甲","accounts":{}}""");
        _history.Add([(Route, FinishedAt)]);
        Assert.NotNull(Read()["accounts"]!["甲"]![Route]);

        _history.SetAccount(null);
        _history.Add([(Route, FinishedAt)]);
        Assert.Equal("unknown", (string?)Read()["last"]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{\"last\":\"甲\",\"accounts\":{\"甲\"")]
    [InlineData("[1]")]
    public void Add_ShouldKeepDamagedFileAside(string content)
    {
        File.WriteAllText(_path, content);

        Assert.Contains("坏了", _history.Add([(Route, FinishedAt)]));

        Assert.Equal(content, File.ReadAllText(Assert.Single(Directory.GetFiles(_folder, "*damaged*"))));
        Assert.NotNull(Read()["accounts"]!["unknown"]![Route]);
    }

    [Fact]
    public void Add_ShouldRetryNextTimeWhenSavingFails()
    {
        // 同名的文件夹占着位置，写不进去
        Directory.CreateDirectory(_path + ".tmp");
        _history.SetAccount("甲");
        Assert.Contains("没能存下来", _history.Add([(Route, FinishedAt)]));
        Assert.False(File.Exists(_path));

        Directory.Delete(_path + ".tmp");
        _history.SetAccount("乙");
        Assert.Null(_history.Add([("另一条.json", FinishedAt)]));
        Assert.NotNull(Read()["accounts"]!["甲"]![Route]);
        Assert.NotNull(Read()["accounts"]!["乙"]!["另一条.json"]);
    }

    [Fact]
    public void Add_ShouldNotTouchFileWithoutRoutes()
    {
        Assert.Null(_history.Add([]));
        Assert.False(File.Exists(_path));
    }
}
