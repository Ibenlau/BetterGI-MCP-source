using BetterGenshinImpact.GameTask.Actions;
using Vanara.PInvoke;
using static BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests.ActionTestHelper;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests;

/// <summary>锁屏时 Windows 不让发按键：抬键失败不能抛异常，也不能就此不管</summary>
public sealed class KeyReleaserTests
{
    private readonly object _lock = new();
    private readonly HashSet<User32.VK> _held = [];
    private readonly KeyReleaser _keys;
    private volatile bool _isBlocked;
    private int _releases;

    public KeyReleaserTests()
    {
        _keys = new KeyReleaser(key => Send(() => _held.Add(key)), key => Send(() =>
        {
            _releases++;
            _held.Remove(key);
        }), () => new FakeLogger());
    }

    private void Send(Action input)
    {
        if (_isBlocked)
        {
            throw new Exception("模拟键鼠消息发送失败！");
        }

        lock (_lock)
        {
            input();
        }
    }

    private int HeldCount
    {
        get
        {
            lock (_lock)
            {
                return _held.Count;
            }
        }
    }

    [Fact]
    public async Task Release_ShouldRetryUntilKeysAreUp()
    {
        _keys.Press(User32.VK.VK_W);
        _keys.Press(User32.VK.VK_SHIFT);
        _isBlocked = true;
        _keys.Release(User32.VK.VK_W);
        _keys.Release(User32.VK.VK_SHIFT);
        await Task.Delay(250);
        Assert.Equal(2, HeldCount);

        _isBlocked = false;
        await WaitUntil(() => HeldCount == 0);

        // 抬起之后不再重复发
        var releases = _releases;
        await Task.Delay(250);
        Assert.Equal(releases, _releases);
    }

    /// <summary>程序退出时可能已经取不到日志，也要接着抬</summary>
    [Fact]
    public async Task Release_ShouldNotDependOnLogger()
    {
        var keys = new KeyReleaser(key => Send(() => _held.Add(key)), key => Send(() => _held.Remove(key)), () => throw new ObjectDisposedException("日志"));
        for (var i = 0; i < 2; i++)
        {
            keys.Press(User32.VK.VK_W);
            _isBlocked = true;
            keys.Release(User32.VK.VK_W);
            _isBlocked = false;
            await WaitUntil(() => HeldCount == 0);
        }
    }

    /// <summary>上一次没抬起的键，新的动作又按住了，不能再替上一次抬起</summary>
    [Fact]
    public async Task Press_ShouldCancelPendingRelease()
    {
        _keys.Press(User32.VK.VK_W);
        _isBlocked = true;
        _keys.Release(User32.VK.VK_W);
        _isBlocked = false;
        _keys.Press(User32.VK.VK_W);

        await Task.Delay(250);
        Assert.Equal(1, HeldCount);
        _keys.Release(User32.VK.VK_W);
        Assert.Equal(0, HeldCount);
    }
}
