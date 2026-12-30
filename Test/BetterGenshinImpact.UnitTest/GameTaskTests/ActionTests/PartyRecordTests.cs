using System.Reflection;
using System.Runtime.CompilerServices;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.AutoFight.Model;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests;

/// <summary>换了队伍或账号以后，不能再用上一次认出的队伍</summary>
public sealed class PartyRecordTests
{
    /// <summary>没有公开的读法：公开的方法在没有记录时会去截图识别</summary>
    private static readonly FieldInfo Scenes = typeof(RunnerContext).GetField("_combatScenes", BindingFlags.Instance | BindingFlags.NonPublic)!;

    private readonly RunnerContext _context = new() { PartyName = "采集队", IsSuspend = true };

    public PartyRecordTests() => Remember();

    /// <summary>构造函数要加载识别模型，这里只需要一个占位的对象</summary>
    private void Remember() => Scenes.SetValue(_context, RuntimeHelpers.GetUninitializedObject(typeof(CombatScenes)));

    private bool IsRemembered => PartyRecord.IsKnown(_context);

    [Fact]
    public void Forget_ShouldClearNameAndCharacters()
    {
        Assert.True(IsRemembered);

        PartyRecord.Forget(_context);

        Assert.Null(_context.PartyName);
        Assert.False(IsRemembered);
    }

    [Fact]
    public async Task Run_ShouldRecognizeCharactersAgainAndKeepName()
    {
        await PartyRecord.RunAsync(_context, () =>
        {
            Assert.False(IsRemembered);
            Remember();
            return Task.CompletedTask;
        });

        Assert.False(IsRemembered);
        // 同一个脚本里的下一条路线不用重新打开队伍界面；停着等交接的脚本也还停着
        Assert.Equal("采集队", _context.PartyName);
        Assert.True(_context.IsSuspend);
    }

    [Fact]
    public async Task Run_ShouldForgetCharactersWhenStoppedEarly()
    {
        await Assert.ThrowsAsync<OperationCanceledException>(() => PartyRecord.RunAsync(_context, () =>
        {
            Remember();
            throw new OperationCanceledException();
        }));

        Assert.False(IsRemembered);
    }
}
