using BetterGenshinImpact.Service.Control;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Control;

/// <summary>AI 暂停脚本后没了动静，要提醒用户，但不能一直刷</summary>
public sealed class HandoffReminderTests
{
    private readonly Queue<int> _idleMinutes = new();
    private readonly List<int> _reminded = [];

    private Task Watch(params int[] idleMinutes)
    {
        foreach (var idle in idleMinutes)
        {
            _idleMinutes.Enqueue(idle);
        }

        return new HandoffReminder(() => _idleMinutes.Count > 0, () => TimeSpan.FromMinutes(_idleMinutes.Dequeue()),
            idle => _reminded.Add((int)idle.TotalMinutes), TimeSpan.FromMinutes(10), TimeSpan.Zero).WatchAsync();
    }

    [Fact]
    public async Task Watch_ShouldRemindLessAndLessOften()
    {
        await Watch(0, 9, 10, 11, 19, 20, 39, 41, 81, 82);
        Assert.Equal([10, 20, 41, 82], _reminded);
    }

    [Fact]
    public async Task Watch_ShouldStartOverWhenActiveAgain()
    {
        await Watch(10, 12, 1, 9, 10, 15);
        Assert.Equal([10, 10], _reminded);
    }

    [Fact]
    public async Task Watch_ShouldStayQuietWhenResumedSoon()
    {
        await Watch(0, 5, 9);
        Assert.Empty(_reminded);
    }
}
