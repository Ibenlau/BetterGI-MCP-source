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
        }, _ => Task.FromResult<IReadOnlyList<string>?>(party), new FakeLogger(), CancellationToken.None);
        return used;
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
