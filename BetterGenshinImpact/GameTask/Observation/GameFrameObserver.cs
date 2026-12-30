using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Mask;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using BetterGenshinImpact.GameTask.Model.Area;
using BetterGenshinImpact.GameTask.Runtime;
using Fischless.GameCapture;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.Observation;

/// <summary>
/// 一次观察的结果
/// </summary>
/// <param name="FrameId">递增的帧编号</param>
/// <param name="CapturedAt">截图时刻，取自 <see cref="Stopwatch.GetTimestamp"/>；多帧时为最后一帧</param>
/// <param name="Foreground">游戏窗口是否在前台</param>
/// <param name="GameSize">游戏画面的实际尺寸</param>
/// <param name="State">从画面读出的状态；多帧时取最后一帧</param>
/// <param name="Image">JPEG 图像</param>
/// <param name="ImageSize">图像尺寸</param>
/// <param name="Seconds">每一帧相对第一帧的时刻</param>
internal sealed record GameObservation(
    long FrameId,
    long CapturedAt,
    bool Foreground,
    Size GameSize,
    FrameState State,
    byte[] Image,
    Size ImageSize,
    IReadOnlyList<double> Seconds);

/// <summary>
/// 从当前运行环境的截图器取帧，读取状态并加工成图。只读画面，不发送任何输入，也不在遮罩上绘制。
/// 截图器自带锁，可以和实时触发器、正在跑的任务同时取帧
/// </summary>
internal sealed class GameFrameObserver : IDisposable
{
    /// <summary>单次取帧失败后的重试次数</summary>
    private const int CaptureRetries = 5;

    /// <summary>取帧重试间隔</summary>
    private static readonly TimeSpan CaptureRetryDelay = TimeSpan.FromMilliseconds(40);

    /// <summary>记住最近多少帧的界面，用来判断动作依据的画面是否过时</summary>
    private const int RememberedFrames = 64;

    private readonly FrameStateReader _stateReader = new();
    private readonly (long Id, string Scene)[] _frameScenes = new (long, string)[RememberedFrames];
    private long _lastFrameId;

    public void Dispose() => _stateReader.Dispose();

    /// <summary>
    /// 截取一帧或连续多帧。取不到画面时抛出 <see cref="InvalidOperationException"/>
    /// </summary>
    /// <param name="runtime">当前运行环境</param>
    /// <param name="area">要看的区域</param>
    /// <param name="grid">是否叠坐标网格</param>
    /// <param name="maxWidth">输出图像的最大宽度，多帧时为整张拼图的宽度</param>
    /// <param name="maxBytes">输出图像的最大字节数</param>
    /// <param name="frames">帧数，1 表示单张</param>
    /// <param name="duration">多帧时首尾两帧的间隔</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <param name="small">压得小一些，见 <see cref="FrameRenderer.EncodeJpeg"/></param>
    /// <param name="draw">在要给出去的图上再画点东西，参数是原画面和这张图</param>
    internal async Task<GameObservation> ObserveAsync(
        GameRuntime runtime,
        FrameArea area,
        bool grid,
        int maxWidth,
        int maxBytes,
        int frames,
        TimeSpan duration,
        CancellationToken cancellationToken,
        bool small = false,
        Action<Mat, Mat>? draw = null)
    {
        var tiles = new List<Mat>();
        var capturedAt = new List<long>();
        var tileWidth = frames == 1 ? maxWidth : maxWidth / FrameRenderer.GetSheetColumns(frames);
        ImageRegion? last = null;
        try
        {
            var gameSize = default(Size);
            var foreground = false;
            for (var i = 0; i < frames; i++)
            {
                if (i > 0)
                {
                    // 按计划时刻等待，处理耗时不会逐帧累积
                    var wait = duration * i / (frames - 1) - Stopwatch.GetElapsedTime(capturedAt[0]);
                    if (wait > TimeSpan.Zero)
                    {
                        await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
                    }
                }

                var frame = await CaptureAsync(runtime.Capture, cancellationToken).ConfigureAwait(false);
                capturedAt.Add(Stopwatch.GetTimestamp());
                foreground = runtime.Window.IsForeground;
                gameSize = frame.Size();

                last?.Dispose();
                last = ToRegion(frame);
                var tile = FrameRenderer.Render(last.SrcMat, area, tileWidth, grid);
                if (tiles.Count > 0 && tile.Size() != tiles[0].Size())
                {
                    tile.Dispose();
                    throw new InvalidOperationException("截图过程中游戏窗口大小变了。");
                }

                tiles.Add(tile);
                draw?.Invoke(last.SrcMat, tile);
            }

            var seconds = capturedAt.Select(x => Math.Round(Stopwatch.GetElapsedTime(capturedAt[0], x).TotalSeconds, 2)).ToList();
            using var sheet = frames == 1 ? null : FrameRenderer.RenderSheet(tiles, seconds.Select((x, i) => FormattableString.Invariant($"#{i + 1}  {x:0.00}s")).ToList());
            var image = FrameRenderer.EncodeJpeg(sheet ?? tiles[0], maxBytes, out var imageSize, small);
            var state = _stateReader.Read(last!);
            var frameId = Interlocked.Increment(ref _lastFrameId);
            lock (_frameScenes)
            {
                _frameScenes[frameId % RememberedFrames] = (frameId, state.Scene);
            }

            return new GameObservation(frameId, capturedAt[^1], foreground, gameSize, state, image, imageSize, seconds);
        }
        finally
        {
            last?.Dispose();
            foreach (var tile in tiles)
            {
                tile.Dispose();
            }
        }
    }

    /// <summary>某一帧当时的界面，太旧或不存在时返回 null</summary>
    internal string? GetFrameScene(long frameId)
    {
        lock (_frameScenes)
        {
            var frame = _frameScenes[(int)((ulong)frameId % RememberedFrames)];
            return frame.Id == frameId ? frame.Scene : null;
        }
    }

    /// <summary>截一帧，只读取状态</summary>
    internal FrameState ReadState(GameRuntime runtime)
    {
        using var region = ToRegion(Capture(runtime.Capture));
        return _stateReader.Read(region);
    }

    /// <summary>截一帧，交给调用方认，不读取状态</summary>
    internal T ReadRegion<T>(GameRuntime runtime, Func<ImageRegion, T> read)
    {
        using var region = ToRegion(Capture(runtime.Capture));
        return read(region);
    }

    /// <summary>截一帧，读取状态后再从同一帧里读别的内容</summary>
    internal T Read<T>(GameRuntime runtime, Func<ImageRegion, FrameState, T> read)
    {
        using var region = ToRegion(Capture(runtime.Capture));
        return read(region, _stateReader.Read(region));
    }

    /// <summary>截一帧（彩色，原始大小），交给调用方读，不识别状态</summary>
    internal T ReadFrame<T>(GameRuntime runtime, Func<Mat, T> read)
    {
        using var region = ToRegion(Capture(runtime.Capture));
        return read(region.SrcMat);
    }

    /// <summary>截一帧，只读取朝向，看不清时返回 null</summary>
    internal double? ReadYaw(GameRuntime runtime)
    {
        using var region = ToRegion(Capture(runtime.Capture));
        return _stateReader.ReadYaw(region.SrcMat);
    }

    /// <summary>截一帧，识别一块区域里的文字，坐标是在整张画面里的位置</summary>
    internal IReadOnlyList<ScreenText> ReadTexts(GameRuntime runtime, FrameArea area) => ReadFrame(runtime, frame => ReadTexts(frame, area));

    /// <summary>识别画面上一块区域里的文字，坐标是在整张画面里的位置</summary>
    internal static IReadOnlyList<ScreenText> ReadTexts(Mat frame, FrameArea area)
    {
        var pixels = area.ToPixels(frame.Width, frame.Height);
        using var part = new Mat(frame, pixels);
        double width = frame.Width, height = frame.Height;
        return ScreenTextOcr.Read(part).Regions
            .Select(x =>
            {
                var rect = x.Rect.BoundingRect();
                return new ScreenText(x.Text,
                    (int)((rect.Left + pixels.X) * FrameArea.Max / width), (int)((rect.Top + pixels.Y) * FrameArea.Max / height),
                    (int)((rect.Right + pixels.X) * FrameArea.Max / width), (int)((rect.Bottom + pixels.Y) * FrameArea.Max / height));
            })
            .ToList();
    }

    /// <summary>截一帧，在一块区域里找识别图</summary>
    internal ImageMatch FindImage(GameRuntime runtime, Mat image, FrameArea area)
    {
        using var region = ToRegion(Capture(runtime.Capture));
        return ImageMatch.Find(region.SrcMat, image, area);
    }

    /// <summary>截一帧，按区域裁成识别图，大小换算到 1920×1080，由调用方释放</summary>
    internal IReadOnlyList<Mat> CropImages(GameRuntime runtime, IEnumerable<FrameArea> areas)
    {
        using var region = ToRegion(Capture(runtime.Capture));
        var frame = region.SrcMat;
        var scale = ImageMatch.ReferenceWidth / (double)frame.Width;
        return areas.Select(area =>
        {
            using var part = new Mat(frame, area.ToPixels(frame.Width, frame.Height));
            var image = new Mat();
            Cv2.Resize(part, image, default, scale, scale, InterpolationFlags.Cubic);
            return image;
        }).ToList();
    }

    /// <summary>截一帧，看右上角有没有白色关闭按钮</summary>
    internal bool HasCloseButton(GameRuntime runtime)
    {
        using var region = ToRegion(Capture(runtime.Capture));
        using var button = region.Find(ElementRecognition.Get("PageCloseWhite", region));
        return button.IsExist();
    }

    /// <summary>截一帧，看左上角有没有圆形返回按钮</summary>
    internal bool HasReturnButton(GameRuntime runtime) => ReadRegion(runtime, FrameStateReader.HasReturnButton);

    /// <summary>画面上有没有退出秘境的红色门</summary>
    internal bool HasExitDoor(GameRuntime runtime) => ReadRegion(runtime, FrameStateReader.HasExitDoor);

    /// <summary>截一帧，缩成很小的灰度图，用来比较画面有没有变化</summary>
    internal byte[] ReadThumbnail(GameRuntime runtime, int width = 64, int height = 36)
    {
        using var gray = ReadGray(runtime, new Size(width, height));
        gray.GetArray(out byte[] pixels);
        return pixels;
    }

    /// <summary>截一帧并缩小成灰度图，由调用方释放</summary>
    internal Mat ReadGray(GameRuntime runtime, Size size)
    {
        using var region = ToRegion(Capture(runtime.Capture));
        using var small = new Mat();
        var gray = new Mat();
        Cv2.Resize(region.SrcMat, small, size, 0, 0, InterpolationFlags.Area);
        Cv2.CvtColor(small, gray, ColorConversionCodes.BGR2GRAY);
        return gray;
    }

    /// <summary>在后台线程上同步取帧</summary>
    private static Mat Capture(IGameCapture capture)
    {
        return CaptureAsync(capture, CancellationToken.None).GetAwaiter().GetResult();
    }

    private static async Task<Mat> CaptureAsync(IGameCapture capture, CancellationToken cancellationToken)
    {
        for (var i = 0; ; i++)
        {
            if (capture.Capture()?.Frame is { } frame)
            {
                return frame;
            }

            if (i >= CaptureRetries)
            {
                throw new InvalidOperationException("截图器没有返回画面。");
            }

            await Task.Delay(CaptureRetryDelay, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 转成识别用的区域，超过 1080P 时缩小。根节点不带绘制入口，识别过程不会在用户的遮罩上画框或清掉已有的框
    /// </summary>
    private static ImageRegion ToRegion(Mat frame)
    {
        return new DesktopRegion((IMaskWindowDrawingBoard?)null).Derive(frame, 0, 0).DeriveTo1080P();
    }
}
