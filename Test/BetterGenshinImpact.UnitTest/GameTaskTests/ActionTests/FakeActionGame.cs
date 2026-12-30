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

    public bool IsAttended { get; init; }

    public volatile string? StopReason;

    /// <summary>按下某个键时游戏的反应</summary>
    public Action<User32.VK>? KeyPressed { get; set; }

    /// <summary>松开某个键时游戏的反应，带上按住了多少秒</summary>
    public Action<User32.VK, double>? KeyReleased { get; set; }

    public byte[] Thumbnail { get; set; } = new byte[64 * 36];

    /// <summary>要画面随时间变化时用它代替 <see cref="Thumbnail"/></summary>
    public Func<byte[]>? ThumbnailSource { get; set; }

    /// <summary>细一些的灰度图，点击后看有没有小变化</summary>
    public Func<byte[]> DetailSource { get; set; } = () => new byte[ActionTools.DetailWidth * ActionTools.DetailHeight];

    public Func<FrameState> State { get; set; } = () => World();

    /// <summary>画面上的文字。默认只有右下角的 UID，和真的游戏一样总有字</summary>
    public List<ScreenText> Texts { get; } = [new("UID: 100000000", 880, 976, 960, 990)];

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

    public static FrameState World(string? prompt = null, int? active = 1) => Playing(GameTask.Observation.FrameScenes.World, prompt, active);

    /// <summary>在操控角色：大世界或秘境里</summary>
    public static FrameState Playing(string scene, string? prompt = null, int? active = 1) =>
        new() { Scene = scene, InteractPrompt = prompt, ActiveCharacter = active };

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

    public AiAccessLevel Access { get; set; }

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
            GIActions.QuestNavigation => User32.VK.VK_V,
            >= GIActions.SwitchMember1 and <= GIActions.SwitchMember4 => (User32.VK)((int)User32.VK.VK_1 + (action - GIActions.SwitchMember1)),
            _ => throw new ArgumentOutOfRangeException(nameof(action), action, null)
        };

    public void KeyDown(User32.VK key)
    {
        Record("down", key);
        KeyPressed?.Invoke(key);
    }

    public void KeyUp(User32.VK key)
    {
        long down;
        lock (_lock)
        {
            down = _events.LastOrDefault(x => x.Event == "down" && x.Key == key).Time;
        }

        Record("up", key);
        KeyReleased?.Invoke(key, Stopwatch.GetElapsedTime(down).TotalSeconds);
    }

    public void MoveCamera(int dx, int dy)
    {
        CameraMoves++;
        if (!AcceptsCamera())
        {
            return;
        }

        if (_staleReads <= 0)
        {
            _staleYaw = Yaw;
        }

        _staleReads = YawLag;
        Yaw = ((Yaw + dx / ActualCountsPerDegree) % 360 + 360) % 360;
        PitchCounts += dy;
        CameraMoved?.Invoke();
    }

    /// <summary>每挪一小步镜头之后，用来模拟同时有人在动鼠标</summary>
    public Action? CameraMoved { get; set; }

    /// <summary>每次读完朝向之后</summary>
    public Action? YawRead { get; set; }

    /// <summary>远处的景物。不设时画面是空白的，跟踪不到任何东西</summary>
    public Mat? Scenery { get; init; }

    /// <summary>实际上垂直方向转 1 度需要的移动量</summary>
    public double ActualPitchCountsPerDegree { get; init; } = 16;

    public double Pitch => -PitchCounts / ActualPitchCountsPerDegree;

    /// <summary>挡在景物前面、离角色很近的东西</summary>
    public (Mat Image, Mat Mask)? Ledge { get; init; }

    /// <summary>接下来的每一帧是否被特效盖住，看不见景物。用完后都看得见</summary>
    public Queue<bool> HiddenFrames { get; } = [];

    public Mat ReadGrayFrame()
    {
        var frame = new Mat(TargetTracker.FrameSize, MatType.CV_8UC1, Scalar.Gray);
        if (Scenery is not null && !(HiddenFrames.TryDequeue(out var isHidden) && isHidden))
        {
            using var view = Mat.FromArray(TargetTracker.GetHomography(CameraActions.Normalize(Yaw) * Math.PI / 180, Pitch * Math.PI / 180));
            Cv2.WarpPerspective(Scenery, frame, view, TargetTracker.FrameSize);
            if (Ledge is { } ledge)
            {
                // 镜头绕着角色转，近处的东西在画面上只移动约三分之一
                using var nearView = Mat.FromArray(TargetTracker.GetHomography(CameraActions.Normalize(Yaw) * Math.PI / 540, Pitch * Math.PI / 540));
                using var near = new Mat();
                using var mask = new Mat();
                Cv2.WarpPerspective(ledge.Image, near, nearView, TargetTracker.FrameSize);
                Cv2.WarpPerspective(ledge.Mask, mask, nearView, TargetTracker.FrameSize, InterpolationFlags.Nearest);
                near.CopyTo(frame, mask);
            }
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

    /// <summary>每次转动镜头后，接下来这么多次读到的还是转动前的朝向</summary>
    public int YawLag { get; init; }

    private int _staleReads;
    private double _staleYaw;

    public double? ReadYaw()
    {
        double? yaw = _staleReads-- > 0 ? _staleYaw : FakeYaw ?? (IsYawReadable ? (Yaw + (CameraMoves % 2 == 0 ? YawNoise : -YawNoise) + 360) % 360 : null);
        YawRead?.Invoke();
        return yaw;
    }

    public MapPoint? Position { get; set; }

    public MapPoint? ReadPosition(string map) => Position;

    /// <summary>每次识别文字之后做什么，用来模拟这时画面变了</summary>
    public Action? TextsRead { get; set; }

    /// <summary>每次识别的是画面上的哪一块，整张记为 null</summary>
    public List<FrameArea?> TextAreas { get; } = [];

    public IReadOnlyList<ScreenText> ReadTexts(FrameArea? area = null)
    {
        TextAreas.Add(area);
        // 裁掉的地方读不到
        var seen = area ?? FrameArea.Full;
        List<ScreenText> texts = [.. Texts.Where(x => x.Left < seen.Right && x.Right > seen.Left && x.Top < seen.Bottom && x.Bottom > seen.Top)];
        TextsRead?.Invoke();
        return texts;
    }

    /// <summary>识别图在画面上的位置和相似度</summary>
    public Func<Mat, FrameArea, ImageMatch> Image { get; set; } = (_, _) => default;

    public ImageMatch FindImage(Mat image, FrameArea area) => Image(image, area);

    public Func<bool> CloseButton { get; set; } = () => false;

    public bool HasCloseButton() => CloseButton();

    public Func<bool> ReturnButton { get; set; } = () => false;

    public bool HasReturnButton() => ReturnButton();

    public Func<bool> ExitDoor { get; set; } = () => false;

    public bool HasExitDoor() => ExitDoor();

    public byte[] ReadThumbnail() => ThumbnailSource?.Invoke() ?? Thumbnail;

    public byte[] ReadDetailThumbnail() => DetailSource();

    public Task<GameObservation> ObserveAsync(int imageCount, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        HeldWhenObserved.Add(Held);
        return Task.FromResult(new GameObservation(1, Stopwatch.GetTimestamp(), true, new Size(1920, 1080), State(), [1], new Size(1536, 864), [0]));
    }

    public Mat ReadAroundTile() => new(36, 64, MatType.CV_8UC3);

    /// <summary>环顾拼图每一格上方的字</summary>
    public IReadOnlyList<string> AroundCaptions { get; private set; } = [];

    public Task<GameObservation> ObserveAroundAsync(IReadOnlyList<Mat> tiles, IReadOnlyList<string> captions, CancellationToken cancellationToken)
    {
        Assert.Equal(tiles.Count, captions.Count);
        AroundCaptions = captions;
        return ObserveAsync(1, cancellationToken);
    }

    /// <summary>自动战斗、传送时做什么。默认立即做完</summary>
    public Func<CancellationToken, Task> BuiltInTask { get; set; } = _ => Task.CompletedTask;

    public Task FightAsync(TimeSpan duration, CancellationToken cancellationToken) => BuiltInTask(cancellationToken);

    public Task TeleportAsync(string to, Action<TeleportResult> chosen, CancellationToken cancellationToken)
    {
        chosen(new TeleportResult(to + "旁边的锚点", ["甲", "乙", "丙", "丁", "戊", "己"]));
        return BuiltInTask(cancellationToken);
    }

    /// <summary>跑过的路线</summary>
    public List<string> Followed { get; } = [];

    public Task FollowPathAsync(string file, CancellationToken cancellationToken)
    {
        Followed.Add(file);
        return BuiltInTask(cancellationToken);
    }

    public string? GetFrameScene(long frameId) => FrameScenes.GetValueOrDefault(frameId);

    /// <summary>每次读到的导航星光。默认看不到</summary>
    public Func<GuideTrail> Trail { get; set; } = () => default;

    /// <summary>镜头压到底往下看时读到的导航星光。默认看不到</summary>
    public Func<GuideTrail> TrailFromAbove { get; set; } = () => default;

    public GuideTrail ReadGuideTrail(bool fromAbove) => fromAbove ? TrailFromAbove() : Trail();

    public Task<GameObservation> ObserveGuideAsync(GuideTrail trail, CancellationToken cancellationToken) => ObserveAsync(2, cancellationToken);

    /// <summary>每次读到的任务栏文字</summary>
    public Func<IReadOnlyList<string>> QuestLines { get; set; } = () => [];

    public IReadOnlyList<string> ReadQuestLines() => QuestLines();

    private void Record(string name, User32.VK key)
    {
        lock (_lock)
        {
            _events.Add((name, key, Stopwatch.GetTimestamp()));
        }
    }
}
