using BetterGenshinImpact.GameTask.Actions;
using static BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests.ActionTestHelper;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests;

/// <summary>按键看护停下以后的收尾</summary>
public sealed class ActionGuardTests
{
    /// <summary>停下时动作的后续代码出错，不能弹出“未处理的错误”</summary>
    [Fact]
    public async Task Stop_ShouldNotLeaveErrorsUnobserved()
    {
        var problems = 0;
        void Count(object? sender, UnobservedTaskExceptionEventArgs e) => problems += e.Exception.ToString().Contains("收尾出错") ? 1 : 0;
        TaskScheduler.UnobservedTaskException += Count;
        try
        {
            var isCalled = false;
            await Task.Run(() =>
            {
                using var guard = new ActionGuard(new FakeActionGame(), TimeSpan.FromSeconds(10), CancellationToken.None);
                guard.Token.Register(() =>
                {
                    Volatile.Write(ref isCalled, true);
                    throw new InvalidOperationException("收尾出错");
                });
                guard.Stop("released");
            });
            await WaitUntil(() => Volatile.Read(ref isCalled));
            await Task.Delay(100);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            Assert.Equal(0, problems);
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= Count;
        }
    }
}
