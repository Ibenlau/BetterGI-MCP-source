using BetterGenshinImpact.GameTask.Recording;
using BetterGenshinImpact.Service.Control;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Control;

/// <summary>录制中退出，只问用户一次</summary>
public sealed partial class RecordingOrganizerTests
{
    /// <summary>点叉退出要经过关窗口、退出程序两步，两步都会来问。第二次问时托盘已经没了，再选“否”就只剩一个看不见的进程</summary>
    [Fact]
    public async Task Exit_AsksOnlyOnce()
    {
        var asked = new List<string>();
        var answer = false;
        var exit = new RecordingExit(_organizer, () => Task.CompletedTask);

        // 没在录就直接退出
        Assert.True(exit.Confirm(Ask));
        Assert.Empty(asked);

        // 选“否”不算数，下次照样问
        var store = Start("a");
        var job = _organizer.Follow(store);
        Assert.False(exit.Confirm(Ask));
        Assert.False(exit.IsConfirmed);
        answer = true;
        Assert.True(exit.Confirm(Ask));
        Assert.Equal([RecordingExit.Recording, RecordingExit.Recording], asked);

        answer = false;
        Assert.True(exit.IsConfirmed);
        Assert.True(exit.Confirm(Ask));
        Assert.Equal(2, asked.Count);
        End(store);
        _organizer.Show(job);
        await FinishAsync(job);

        bool Ask(string problem)
        {
            asked.Add(problem);
            return answer;
        }
    }

    /// <summary>同意了却没退成，例如更新程序没启动起来：隔一阵再退出时重新问</summary>
    [Fact]
    public async Task Exit_AsksAgainLater()
    {
        var store = Start("a");
        var job = _organizer.Follow(store);
        var asked = 0;
        var exit = new RecordingExit(_organizer, () => Task.CompletedTask) { ConfirmedTime = TimeSpan.Zero };
        Assert.True(exit.Confirm(_ => ++asked > 0));
        Assert.False(exit.IsConfirmed);
        Assert.True(exit.Confirm(_ => ++asked > 0));
        Assert.Equal(2, asked);
        End(store);
        _organizer.Show(job);
        await FinishAsync(job);
    }
}
