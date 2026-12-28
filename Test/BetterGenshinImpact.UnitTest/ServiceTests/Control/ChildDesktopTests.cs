using System.IO.Pipes;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.Service.ChildSession;
using BetterGenshinImpact.Service.Control;
using BetterGenshinImpact.Service.Instance;
using Microsoft.Extensions.Logging.Abstractions;
using Vanara.PInvoke;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Control;

/// <summary>AI 在桌面分身里操作：主桌面那一份不接受操控，“停”传得到分身。用真实的命名管道，不启动 BetterGI</summary>
public sealed class ChildDesktopTests : IDisposable
{
    private readonly string _pipeName = $"BetterGI.UnitTest.{Guid.NewGuid():N}.control.child";
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"mcp-desktop-{Guid.NewGuid():N}.json");
    private readonly FakeControlTarget _target = new();

    public void Dispose() => File.Delete(_file);

    [Fact]
    public void Choice_ShouldDefaultToMainDesktopAndSurviveRestart()
    {
        Assert.False(new AiDesktop(_file).IsChild);
        Assert.True(new AiDesktop(_file).Choose(isChild: true));
        Assert.True(new AiDesktop(_file).IsChild);
        // MCP 服务端读的就是这个文件
        Assert.Equal("""{"child":true}""", File.ReadAllText(_file));

        foreach (var broken in new[] { "", "{", "[]", """{"child":"true"}""" })
        {
            File.WriteAllText(_file, broken);
            Assert.False(new AiDesktop(_file).IsChild);
        }
    }

    [Fact]
    public void Choice_ShouldNotChangeWhenItCannotBeSaved()
    {
        var failures = new List<Exception>();
        var desktop = new AiDesktop(Path.Combine(_file, "没有这个文件夹", "a.json"), failures.Add);

        Assert.False(desktop.Choose(isChild: true));
        Assert.False(desktop.IsChild);
        Assert.Single(failures);
    }

    [Fact]
    public async Task MainDesktop_ShouldOnlyAcceptStoppingWhenAiIsElsewhere()
    {
        var isElsewhere = true;
        var handler = new ControlRequestHandler(_target, NullLogger.Instance, new ControlActivity(), () => isElsewhere);
        async Task<string?> SendAsync(string operation, object? data = null) =>
            (await handler.HandleAsync(InstanceIpcEnvelope.Request(operation, data), null, default, default)).Envelope.ErrorCode;

        string[] refused =
        [
            ControlOperations.Frame, ControlOperations.Act, ControlOperations.GroupRun, ControlOperations.ProjectRun, ControlOperations.InventoryCount,
            ControlOperations.TaskPause, ControlOperations.TaskResume, ControlOperations.RecordStart
        ];
        foreach (var operation in refused)
        {
            Assert.Equal("other_desktop", await SendAsync(operation, new { name = "每日", kind = "jump" }));
        }

        Assert.Null(_target.Action);
        Assert.Empty(_target.StartedGroups);
        Assert.Null(await SendAsync(ControlOperations.Status));
        Assert.Null(await SendAsync(ControlOperations.TaskCancel));
        Assert.Null(await SendAsync(ControlOperations.Release));

        // 改回主桌面马上生效
        isElsewhere = false;
        Assert.Null(await SendAsync(ControlOperations.GroupRun, new { name = "每日" }));
    }

    [Fact]
    public async Task Stop_ShouldReachChild()
    {
        using var stop = new CancellationTokenSource();
        var activity = new ControlActivity();
        var handler = new ControlRequestHandler(_target, NullLogger.Instance, activity);
        var server = new ControlPipeServer(_pipeName, handler.HandleAsync, NullLogger.Instance).RunAsync(stop.Token);

        Assert.True(await new ChildStopRelay(_pipeName, NullLogger.Instance).SendAsync());
        Assert.Equal(1, _target.StopCount);
        Assert.Null(activity.LastUsedAt);

        await stop.CancelAsync();
        await server.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Stop_ShouldReportWhenChildIsMissing()
    {
        Assert.False(await new ChildStopRelay(_pipeName, NullLogger.Instance).SendAsync());
    }

    [Fact]
    public async Task Restart_ShouldTakeOverPipeNameOnceOldOneExits()
    {
        using var stop = new CancellationTokenSource();
        var handler = new ControlRequestHandler(_target, NullLogger.Instance, new ControlActivity());
        Task server;
        await using (InstancePipeFactory.CreateServer(_pipeName, firstPipeInstance: true))
        {
            server = new ControlPipeServer(_pipeName, handler.HandleAsync, NullLogger.Instance, nameAttempts: 5).RunAsync(stop.Token);
            await Task.Delay(300);
            Assert.False(server.IsCompleted);
        }

        await using var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(5000);
        await stop.CancelAsync();
        await server.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Theory]
    [InlineData(true, false, 2u, true)]
    [InlineData(false, false, 2u, false)] // 没选分身，和官方一样
    [InlineData(true, true, 2u, false)] // 新建的分身，官方自己会启动
    [InlineData(true, false, 3u, false)] // 里面已经有了
    [InlineData(true, false, null, false)]
    public void AutoLaunch_ShouldOnlyFillInForLeftoverSession(bool isChosen, bool isOwned, uint? sessionId, bool expected)
    {
        Assert.Equal(expected, ChildSessionAutoLaunch.ShouldLaunch(isChosen, isOwned, sessionId, [1, 3]));
    }

    [Fact]
    public void StopKey_ShouldNeedWholeCombinationAndFireOncePerPress()
    {
        var keys = new HashSet<User32.VK>();
        var isChosen = true;
        var stops = 0;
        var key = new ChildStopKey(keys.Contains, () => isChosen, () => stops++, NullLogger.Instance);
        void Press(params User32.VK[] down)
        {
            keys.Clear();
            keys.UnionWith(down);
            key.Check();
        }

        Press(User32.VK.VK_F12); // 浏览器里常按，不算
        Press(User32.VK.VK_F12, User32.VK.VK_CONTROL);
        Assert.Equal(0, stops);

        Press(User32.VK.VK_F12, User32.VK.VK_CONTROL, User32.VK.VK_MENU);
        key.Check(); // 还按着
        Assert.Equal(1, stops);

        Press();
        Press(User32.VK.VK_F12, User32.VK.VK_CONTROL, User32.VK.VK_MENU);
        Assert.Equal(2, stops);

        isChosen = false;
        Press();
        Press(User32.VK.VK_F12, User32.VK.VK_CONTROL, User32.VK.VK_MENU);
        Assert.Equal(2, stops);
    }

    [Fact]
    public void StopRequested_ShouldFireForHotkeyAndSwitchButNotStopKey()
    {
        var isDown = false;
        var permission = new ActionPermission(() => Volatile.Read(ref isDown));
        var requests = 0;
        permission.StopRequested += () => requests++;

        // 这一份没有被操控过也要传：AI 在分身里
        Assert.False(permission.StopByUser());
        Assert.True(permission.IsAllowed);
        Assert.Equal(1, requests);

        permission.IsAllowed = false;
        permission.IsAllowed = true;
        Assert.Equal(2, requests);

        // 用户在主桌面用别的程序时也会按 F12，只停这一份
        permission.MarkUsed();
        Volatile.Write(ref isDown, true);
        Assert.True(SpinWait.SpinUntil(() => !permission.IsAllowed, TimeSpan.FromSeconds(3)));
        Assert.Equal(2, requests);
    }
}
