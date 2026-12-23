using BetterGenshinImpact.Service.Control;
using Reading = BetterGenshinImpact.Service.Control.InputPrivilege.Reading;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Control;

/// <summary>游戏权限更高时要拦下，拿不准时不能误伤</summary>
public sealed class InputPrivilegeTests
{
    private const int Medium = 0x2000;
    private const int High = 0x3000;

    [Theory]
    [InlineData(Medium, High, false, true)]
    [InlineData(Medium, null, true, true)] // 令牌拒绝访问，说明对方权限更高
    [InlineData(Medium, Medium, false, false)]
    [InlineData(High, High, false, false)]
    [InlineData(Medium, null, false, false)] // 进程打不开，说明不了权限高低
    [InlineData(null, High, false, false)]
    public void IsBlocked_ShouldOnlyBeTrueWhenGameIsHigher(int? self, int? game, bool isTokenDenied, bool expected)
    {
        Assert.Equal(expected, InputPrivilege.IsBlocked(new Reading(self), new Reading(game, isTokenDenied)));
    }

    [Fact]
    public void Read_ShouldWorkOnRealProcesses()
    {
        Assert.True(InputPrivilege.Read(Environment.ProcessId).Level >= Medium);
        Assert.False(InputPrivilege.IsBlocked(Environment.ProcessId));
        // 编号 0 不是能打开的进程，等同于读不到
        Assert.Equal(default, InputPrivilege.Read(0));
    }
}
