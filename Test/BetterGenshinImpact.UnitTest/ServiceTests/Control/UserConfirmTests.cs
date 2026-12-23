using BetterGenshinImpact.Service.Control;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Control;

/// <summary>往上调档位的弹窗：弹着的时候有任务在跑，回答就不算数</summary>
public sealed class UserConfirmTests
{
    [Theory]
    [InlineData(true, false, "Yes")]
    [InlineData(false, false, "No")]
    [InlineData(true, true, "Busy")]
    public async Task Answer_ShouldNotCountWhenTaskRuns(bool clicksYes, bool runsTask, string expected)
    {
        var isBusy = false;
        var dialog = new TaskCompletionSource<bool>();
        var confirm = new UserConfirm(() => Volatile.Read(ref isBusy), (_, _) => dialog.Task);
        var asking = confirm.AskAsync("标题", "内容");
        Assert.True(confirm.IsAsking);
        // 已经在问的时候不再弹第二个
        Assert.Equal(UserAnswer.Busy, await confirm.AskAsync("标题", "内容"));
        if (runsTask)
        {
            Volatile.Write(ref isBusy, true);
            await Task.Delay(300);
            // 任务在回答之前就结束了也不算
            Volatile.Write(ref isBusy, false);
        }

        dialog.SetResult(clicksYes);
        Assert.Equal(expected, (await asking).ToString());
        Assert.False(confirm.IsAsking);
    }

    [Fact]
    public async Task Ask_ShouldNotShowWhileTaskRuns()
    {
        var confirm = new UserConfirm(() => true, (_, _) => throw new InvalidOperationException("不该弹窗"));
        Assert.Equal(UserAnswer.Busy, await confirm.AskAsync("标题", "内容"));
        Assert.False(confirm.IsAsking);
    }
}
