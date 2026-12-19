using System.Diagnostics;
using BetterGenshinImpact.Core.Simulator.Extensions;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Observation;
using OpenCvSharp;
using Vanara.PInvoke;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests;

/// <summary>
/// 假的游戏：记录输入，并模拟镜头转动。不依赖主程序，也不发送真实按键
/// </summary>
internal sealed class FakeActionGame : IActionGame
{
    private readonly object _lock = new();
    private readonly List<(string Event, User32.VK Key, long Time)> _events = [];

    public double InitialCountsPerDegree { get; init; } = 4;

    /// <summary>游戏里实际的比例，与初始估计不同</summary>
    public double ActualCountsPerDegree { get; init; } = 4;

    /// <summary>小地图朝向的误差幅度</summary>
    public double YawNoise { get; init; }

    public double Yaw { get; set; }

    public bool IsYawReadable { get; set; } = true;

    /// <summary>没有小地图的画面里读出的假朝向，固定不变</summary>
    public double? FakeYaw { get; init; }

    /// <summary>游戏这时接不接受镜头输入</summary>
    public Func<bool> AcceptsCamera { get; set; } = () => true;

    public double PitchCounts { get; private set; }

    public int CameraMoves { get; private set; }

    public (int X, int Y)? Cursor { get; private set; }

    public bool IsCursorOnGame { get; set; } = true;

    public volatile string? StopReason;

    /// <summary>按下某个键时游戏的反应</summary>
    public Action<User32.VK>? KeyPressed { get; set; }

    public byte[] Thumbnail { get; set; } = new byte[64 * 36];

    /// <summary>要画面随时间变化时用它代替 <see cref="Thumbnail"/></summary>
    public Func<byte[]>? ThumbnailSource { get; set; }

    /// <summary>细一些的灰度图，点击后看有没有小变化</summary>
    public Func<byte[]> DetailSource { get; set; } = () => new byte[ActionTools.DetailWidth * ActionTools.DetailHeight];

    public Func<FrameState> State { get; set; } = () => World();

    public List<ScreenText> Texts { get; } = [];

    public Dictionary<long, string> FrameScenes { get; } = [];

    public HashSet<GIActions> UnboundActions { get; } = [];

    public List<User32.VK> Held
    {
        get
        {
            lock (_lock)
            {
                return _events.GroupBy(x => x.Key).Where(x => x.Last().Event == "down").Select(x => x.Key).ToList();
            }
        }
    }

    /// <summary>按下过的键，按先后顺序</summary>
    public List<User32.VK> Pressed
    {
        get
        {
            lock (_lock)
            {
                return _events.Where(x => x.Event == "down").Select(x => x.Key).ToList();
            }
        }
    }

    /// <summary>观察时按住的键</summary>
    public List<List<User32.VK>> HeldWhenObserved { get; } = [];

    public static FrameState World(string? prompt = null, int? active = 1) =>
        new() { Scene = GameTask.Observation.FrameScenes.World, InteractPrompt = prompt, ActiveCharacter = active };

    public static FrameState Scene(string scene) => new() { Scene = scene };

    /// <summary>某个键最后一次抬起的时刻</summary>
    public long? ReleasedAt(User32.VK key)
    {
        lock (_lock)
        {
            return _events.Where(x => x.Event == "up" && x.Key == key).Select(x => (long?)x.Time).LastOrDefault();
        }
    }

    public string? GetStopReason() => StopReason;

    public bool IsFullAccess { get; set; }

    public User32.VK? GetKey(GIActions action) => UnboundActions.Contains(action)
        ? null
        : action switch
        {
            GIActions.MoveForward => User32.VK.VK_W,
            GIActions.MoveBackward => User32.VK.VK_S,
            GIActions.MoveLeft => User32.VK.VK_A,
            GIActions.MoveRight => User32.VK.VK_D,
            GIActions.Jump => User32.VK.VK_SPACE,
            GIActions.Drop => User32.VK.VK_X,
            GIActions.SprintMouse => User32.VK.VK_RBUTTON,
            GIActions.PickUpOrInteract => User32.VK.VK_F,
            GIActions.ElementalSight => User32.VK.VK_MBUTTON,
            GIActions.NormalAttack => User32.VK.VK_LBUTTON,
            GIActions.SwitchAimingMode => User32.VK.VK_R,
            GIActions.ElementalSkill => User32.VK.VK_E,
            GIActions.ElementalBurst => User32.VK.VK_Q,
            GIActions.InteractionInSomeMode => User32.VK.VK_T,
            GIActions.QuickUseGadget => User32.VK.VK_Z,
            GIActions.OpenMap => User32.VK.VK_M,
            >= GIActions.SwitchMember1 and <= GIActions.SwitchMember4 => (User32.VK)((int)User32.VK.VK_1 + (action - GIActions.SwitchMember1)),
            _ => throw new ArgumentOutOfRangeException(nameof(action), action, null)
        };

    public void KeyDown(User32.VK key)
    {
        Record("down", key);
        KeyPressed?.Invoke(key);
    }

    public void KeyUp(User32.VK key) => Record("up", key);

    public void MoveCamera(int dx, int dy)
    {
        CameraMoves++;
        if (!AcceptsCamera())
        {
            return;
        }

        Yaw = ((Yaw + dx / ActualCountsPerDegree) % 360 + 360) % 360;
        PitchCounts += dy;
    }

    /// <summary>远处的景物。不设时画面是空白的，跟踪不到任何东西</summary>
    public Mat? Scenery { get; init; }

    /// <summary>实际上垂直方向转 1 度需要的移动量</summary>
    public double ActualPitchCountsPerDegree { get; init; } = 16;

    public double Pitch => -PitchCounts / ActualPitchCountsPerDegree;

    public Mat ReadGrayFrame()
    {
        var frame = new Mat(TargetTracker.FrameSize, MatType.CV_8UC1, Scalar.Gray);
        if (Scenery is not null)
        {
            using var view = Mat.FromArray(TargetTracker.GetHomography(CameraActions.Normalize(Yaw) * Math.PI / 180, Pitch * Math.PI / 180));
            Cv2.WarpPerspective(Scenery, frame, view, TargetTracker.FrameSize);
        }

        return frame;
    }

    /// <summary>光标到过的每一点，按先后顺序</summary>
    public List<(double X, double Y)> CursorPath { get; } = [];

    public bool MoveCursor(double x, double y)
    {
        Cursor = ((int)Math.Round(x), (int)Math.Round(y));
        CursorPath.Add((x, y));
        return IsCursorOnGame;
    }

    public (int X, int Y)? GetCursor() => IsCursorOnGame ? Cursor ?? (500, 500) : null;

    public bool CursorVisible { get; set; }

    public bool IsCursorVisible() => CursorVisible;

    /// <summary>每次滚动的格数，按先后顺序</summary>
    public List<int> Scrolls { get; } = [];

    public void Scroll(int clicks) => Scrolls.Add(clicks);

    public FrameState ReadState() => State();

    public double? ReadYaw() => FakeYaw ?? (IsYawReadable ? (Yaw + (CameraMoves % 2 == 0 ? YawNoise : -YawNoise) + 360) % 360 : null);

    /// <summary>每次识别文字之后做什么，用来模拟这时画面变了</summary>
    public Action? TextsRead { get; set; }

    public IReadOnlyList<ScreenText> ReadTexts()
    {
        List<ScreenText> texts = [.. Texts];
        TextsRead?.Invoke();
        return texts;
    }

    /// <summary>识别图在画面上的位置和相似度</summary>
    public Func<Mat, FrameArea, ImageMatch> Image { get; set; } = (_, _) => default;

    public ImageMatch FindImage(Mat image, FrameArea area) => Image(image, area);

    public Func<bool> CloseButton { get; set; } = () => false;

    public bool HasCloseButton() => CloseButton();

    public byte[] ReadThumbnail() => ThumbnailSource?.Invoke() ?? Thumbnail;

    public byte[] ReadDetailThumbnail() => DetailSource();

    public Task<GameObservation> ObserveAsync(int imageCount, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        HeldWhenObserved.Add(Held);
        return Task.FromResult(new GameObservation(1, Stopwatch.GetTimestamp(), true, new Size(1920, 1080), State(), [1], new Size(1536, 864), [0]));
    }

    /// <summary>自动战斗、传送时做什么。默认立即做完</summary>
    public Func<CancellationToken, Task> BuiltInTask { get; set; } = _ => Task.CompletedTask;

    public Task FightAsync(TimeSpan duration, CancellationToken cancellationToken) => BuiltInTask(cancellationToken);

    public async Task<TeleportResult> TeleportAsync(string to, CancellationToken cancellationToken)
    {
        await BuiltInTask(cancellationToken);
        return new TeleportResult(to + "旁边的锚点", 3);
    }

    /// <summary>跑过的路线</summary>
    public List<string> Followed { get; } = [];

    public Task FollowPathAsync(string file, CancellationToken cancellationToken)
    {
        Followed.Add(file);
        return BuiltInTask(cancellationToken);
    }

    public string? GetFrameScene(long frameId) => FrameScenes.GetValueOrDefault(frameId);

    private void Record(string name, User32.VK key)
    {
        lock (_lock)
        {
            _events.Add((name, key, Stopwatch.GetTimestamp()));
        }
    }
}
