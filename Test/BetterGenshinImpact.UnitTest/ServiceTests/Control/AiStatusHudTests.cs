using BetterGenshinImpact.Core.Mask;
using BetterGenshinImpact.Service.Control;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Control;

/// <summary>画 AI 状态和看 N 键：只画自己那一组，按一次只切换一次，画不了也不影响别的</summary>
public sealed class AiStatusHudTests
{
    private readonly MaskWindowDrawingBoard _board = new();
    private AiStatusView? _view = new("AI 正在移动", "截图 1 张", [new AiMark(AiTarget.Click, [(500, 500)])]);
    private bool _isDown;
    private bool _isForeground = true;
    private bool _canDraw = true;

    private AiStatusHud Create() => new(() => _view, () => _canDraw ? new AiHudSurface(_board, 1280, 720) : null, () => _isDown, () => _isForeground, new CountingLogger());

    private bool IsShown => _board.Current.Entries.Any(x => x.Group == AiStatusHud.Group);

    [Fact]
    public void Draw_ShouldScaleWithTheGame_AndComeBackAfterClearAll()
    {
        var hud = Create();
        hud.Draw();
        var shapes = Assert.Single(_board.Current.Entries).Shapes;
        var text = Assert.Single(shapes.OfType<MaskWindowDrawingText>());
        Assert.Equal("AI 正在移动\n截图 1 张", text.Text);
        Assert.InRange(text.Origin.Y, 690 * 720 / 1080d, 742 * 720 / 1080d);
        var box = Assert.Single(shapes.OfType<MaskWindowDrawingRect>()).Bounds;
        Assert.Equal((640, 360), (Math.Round(box.X + box.Width / 2), Math.Round(box.Y + box.Height / 2)));

        var version = _board.Current.Version;
        hud.Draw();
        Assert.Equal(version, _board.Current.Version);

        _board.ClearAll();
        hud.Draw();
        Assert.True(IsShown);

        _canDraw = false;
        hud.Draw();
        Assert.False(IsShown);
    }

    [Fact]
    public void Key_ShouldToggleOncePerPress()
    {
        var hud = Create();
        hud.Draw();
        Press(hud, times: 4);
        Assert.False(IsShown);
        hud.Draw();
        Assert.False(IsShown);

        Press(hud, times: 1);
        Assert.True(IsShown);
    }

    [Fact]
    public void Key_ShouldBeIgnoredInBackground_AndWhenNothingToShow()
    {
        var hud = Create();
        hud.Draw();
        _isForeground = false;
        Press(hud, times: 2);

        // 按着 N 切回游戏
        _isDown = true;
        hud.CheckKey();
        _isForeground = true;
        hud.CheckKey();
        Assert.True(IsShown);

        var view = _view;
        _view = null;
        hud.Draw();
        Press(hud, times: 2);
        _view = view;
        hud.Draw();
        Assert.True(IsShown);
    }

    [Fact]
    public async Task Watch_ShouldSurviveBrokenBoard_AndLogOnce()
    {
        var board = new BrokenBoard();
        var logger = new CountingLogger();
        using var cancellation = new CancellationTokenSource();
        new AiStatusHud(() => _view, () => new AiHudSurface(board, 1920, 1080), () => false, () => true, logger).Start(cancellation.Token);

        await board.TriedTwice.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1, logger.Warnings);

        await cancellation.CancelAsync();
        await board.Cleared.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    private void Press(AiStatusHud hud, int times)
    {
        _isDown = false;
        hud.CheckKey();
        _isDown = true;
        for (var i = 0; i < times; i++)
        {
            hud.CheckKey();
        }

        _isDown = false;
        hud.CheckKey();
    }

    private sealed class BrokenBoard : IMaskWindowDrawingBoard
    {
        private int _count;

        public TaskCompletionSource TriedTwice { get; } = new();

        public TaskCompletionSource Cleared { get; } = new();

        public void Set(MaskWindowDrawingGroup group, IReadOnlyList<MaskWindowDrawingShape>? shapes)
        {
            // 第三次开始时，前两次的日志一定写完了
            if (Interlocked.Increment(ref _count) == 3)
            {
                TriedTwice.TrySetResult();
            }

            throw new InvalidOperationException("画板坏了");
        }

        public void Clear(MaskWindowDrawingGroup group) => Cleared.TrySetResult();

        public void ClearAll()
        {
        }
    }

    private sealed class CountingLogger : ILogger
    {
        public int Warnings { get; private set; }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
            {
                Warnings++;
            }
        }
    }
}
