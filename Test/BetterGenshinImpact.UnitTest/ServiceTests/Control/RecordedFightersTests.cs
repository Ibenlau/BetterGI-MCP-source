using BetterGenshinImpact.GameTask.AutoFight.Script;
using BetterGenshinImpact.GameTask.Recording;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Control;

/// <summary>回放录制的脚本时，每一场都换成只有录制时出手的角色的策略；别的时候不动</summary>
public sealed class RecordedFightersTests : IDisposable
{
    private readonly string _strategy = Path.GetTempFileName() + ".txt";

    public RecordedFightersTests()
    {
        File.WriteAllLines(_strategy, ["钟离 s(0.2), e(hold)", "仆人 e, charge(0.35)", "班尼特 q"]);
    }

    public void Dispose() => File.Delete(_strategy);

    /// <summary>打一场，返回打的时候用的策略文件和内容</summary>
    private async Task<(string Path, string Text)> Fight(params string[]? party)
    {
        var used = (string.Empty, string.Empty);
        await RecordedFighters.FightAsync(_strategy, path =>
        {
            used = (path, File.ReadAllText(path));
            return Task.CompletedTask;
        }, () => party ?? throw new InvalidOperationException("识别队伍角色失败"), new FakeLogger(), CancellationToken.None);
        return used;
    }

    /// <summary>
    /// 剧情试用角色：用户的策略里一个都没写到，官方报错、一下都不打。换成每人一套最简单的打法再打，用完删掉。
    /// 还没收录的新角色都认成“未知角色”，策略里只认“未知”这个写法
    /// </summary>
    [Theory]
    [InlineData("达达利亚,可莉", "达达利亚 e, attack(3), check\n可莉 e, attack(3), check")]
    [InlineData("未知角色,可莉,未知角色", "未知 e, attack(3), check\n可莉 e, attack(3), check")]
    public async Task Fight_ShouldUseSimpleStrategy_WhenNobodyIsInTheStrategy(string team, string expected)
    {
        var names = team.Split(',');
        List<(string Path, string Text)> used = [];
        await RecordedFighters.FightAsync(_strategy, path =>
        {
            used.Add((path, File.ReadAllText(path)));
            // 官方真的会这样报：这句话变了，这里要跟着改
            new CombatScriptBag(CombatScriptParser.Parse(path)).SelectCombatScript(names);
            return Task.CompletedTask;
        }, () => names, new FakeLogger(), CancellationToken.None);

        Assert.Equal(2, used.Count);
        Assert.Equal(_strategy, used[0].Path);
        Assert.Equal(expected, used[1].Text);
        Assert.False(File.Exists(used[1].Path));
    }

    /// <summary>json 策略里没有队里的人时，官方不报错，一下都不打就当打完了。有通用动作的、写坏了的照原样交给官方</summary>
    [Theory]
    [InlineData("""{"actions":[{"character":"钟离"},{"character":"仆人"}]}""", false)]
    [InlineData("""{"actions":[{"character":"钟离"},{"character":"可莉"}]}""", true)]
    [InlineData("""{"actions":[{"character":"钟离"},{"character":""}]}""", true)]
    [InlineData("""{"actions":""", true)]
    public async Task Fight_ShouldNotSkipJsonStrategyWithoutAnyoneInTeam(string json, bool isKept)
    {
        var strategy = Path.ChangeExtension(_strategy, ".json");
        File.WriteAllText(strategy, json);
        List<string> used = [];
        try
        {
            await RecordedFighters.FightAsync(strategy, path =>
            {
                used.Add(isKept ? path : File.ReadAllText(path));
                return Task.CompletedTask;
            }, () => ["可莉"], new FakeLogger(), CancellationToken.None);
        }
        finally
        {
            File.Delete(strategy);
        }

        Assert.Equal(isKept ? strategy : "可莉 e, attack(3), check", Assert.Single(used));
    }

    /// <summary>别的错误照原样报，不重打</summary>
    [Fact]
    public async Task Fight_ShouldNotRetry_WhenItFailsForAnotherReason()
    {
        var fights = 0;
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => RecordedFighters.FightAsync(_strategy, _ =>
        {
            fights++;
            throw new InvalidOperationException("识别队伍角色失败");
        }, () => ["可莉"], new FakeLogger(), CancellationToken.None));

        Assert.Equal("识别队伍角色失败", exception.Message);
        Assert.Equal(1, fights);
    }

    [Fact]
    public async Task Fight_ShouldOnlyUseRecordedFighters()
    {
        using var _ = RecordedFighters.Use(["阿蕾奇诺", "没带的角色"]);

        var (path, text) = await Fight("钟离", "阿蕾奇诺", "班尼特");

        Assert.NotEqual(_strategy, path);
        Assert.Equal("仆人 e, charge(0.35)", text);
    }

    /// <summary>两处同时回放各用各的策略文件；放开后文件删掉，流程里还没停下的也不再限制</summary>
    [Fact]
    public async Task Use_ShouldCleanUpAfterwards()
    {
        var released = new TaskCompletionSource();
        Task<IReadOnlyList<string>?> later;
        string first, second;
        using (RecordedFighters.Use(["阿蕾奇诺"]))
        {
            first = (await Fight("阿蕾奇诺")).Path;
            later = Task.Run(async () =>
            {
                await released.Task;
                return RecordedFighters.Current;
            });
            using (RecordedFighters.Use(["班尼特"]))
            {
                second = (await Fight("班尼特")).Path;
                Assert.True(File.Exists(first));
            }
        }

        released.SetResult();
        Assert.Null(await later);
        Assert.Null(RecordedFighters.Current);
        Assert.NotEqual(first, second);
        Assert.All([first, second], x => Assert.False(Directory.Exists(Path.GetDirectoryName(x))));
    }

    /// <summary>不是在回放、录制的角色都不在队里、认不出队伍，都按用户选的策略打</summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task Fight_ShouldKeepStrategy_WhenThereIsNoOneToUse(bool isReplay, bool isPartyKnown)
    {
        using var _ = RecordedFighters.Use(isReplay ? ["可莉"] : null);

        Assert.Equal(_strategy, (await Fight(isPartyKnown ? ["钟离", "班尼特"] : null)).Path);
    }
}
