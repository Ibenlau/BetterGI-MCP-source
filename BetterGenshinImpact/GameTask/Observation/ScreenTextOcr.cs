using System;
using System.Linq;
using BetterGenshinImpact.Core.Recognition.OCR;
using BetterGenshinImpact.Core.Recognition.OCR.Paddle;
using BetterGenshinImpact.Core.Recognition.ONNX;
using Microsoft.Extensions.DependencyInjection;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.Observation;

/// <summary>
/// 动作读画面文字专用的识别模型，固定用 V6，不跟随游戏语言设置。
/// 默认的 V4 模型读不出假名和“願”“認”等字，用户忘了切换游戏语言时会漏拦消耗资源的按钮。
/// 第一次用到时才加载，没有用 MCP 操控过就不占内存；用户改了识字模型的设置，或退出程序时放掉
/// </summary>
internal static class ScreenTextOcr
{
    /// <summary>读的时候模型正好被放掉，一共试这么多次</summary>
    private const int MaxTries = 3;

    private static readonly ReloadableOcr Own = new(() =>
        new PaddleOcrService(App.ServiceProvider.GetRequiredService<BgiOnnxFactory>(), PaddleOcrService.PaddleOcrModelType.V6));

    /// <summary>用户本来就选了 V6 时直接共用官方那份，不重复加载</summary>
    private static IOcrService Service =>
        App.ServiceProvider.GetRequiredService<OcrFactory>().ActiveModelType == PaddleOcrService.PaddleOcrModelType.V6
            ? OcrFactory.Paddle
            : Own.Get();

    internal static OcrResult Read(Mat image) => Read(image, x => Retry(() => Service.OcrResult(x)));

    /// <summary>
    /// 找字之前，图的高会凑成 32 的整数倍。高 33–47 的（对话选项是 44）会被压扁成 32，偶尔漏字，先放大 2 倍再认，认到的位置再除回去。
    /// 别的都照原样：高 32 的交互提示不会被压扁，放大没有好处；高 48 以上的也没有，还会把任务栏的图标认成字；
    /// 宽 960 以上的放大了也会被缩回去
    /// </summary>
    /// <param name="image">要认的图</param>
    /// <param name="recognize">认一张图。只有测试会换</param>
    internal static OcrResult Read(Mat image, Func<Mat, OcrResult> recognize)
    {
        if (image.Height is <= 32 or >= 48 || image.Width >= 960)
        {
            return recognize(image);
        }

        using var enlarged = new Mat();
        Cv2.Resize(image, enlarged, default, 2, 2, InterpolationFlags.Cubic);
        return new OcrResult(recognize(enlarged).Regions.Select(x => x with
        {
            Rect = new RotatedRect(
                new Point2f(x.Rect.Center.X / 2, x.Rect.Center.Y / 2), new Size2f(x.Rect.Size.Width / 2, x.Rect.Size.Height / 2), x.Rect.Angle)
        }).ToArray());
    }

    /// <summary>
    /// 用户在设置里换识字模型或游戏语言时，官方会当场放掉旧的那份，手里正拿着它的就会报“已释放”。
    /// 重新取一份再读就行，不能让一次动作因此失败
    /// </summary>
    internal static T Retry<T>(Func<T> read)
    {
        for (var i = 1; ; i++)
        {
            try
            {
                return read();
            }
            catch (ObjectDisposedException) when (i < MaxTries)
            {
            }
        }
    }

    /// <summary>放掉自己加载的那份，下次要用时再加载</summary>
    internal static void Unload() => Own.Unload();
}

/// <summary>
/// 用到时才加载、随时可以放掉的识字服务。几个线程同时第一次用也只加载一份；加载失败不记住，下次再试
/// </summary>
internal sealed class ReloadableOcr(Func<IOcrService> load)
{
    private readonly object _lock = new();
    private IOcrService? _service;

    internal IOcrService Get()
    {
        lock (_lock)
        {
            return _service ??= load();
        }
    }

    /// <summary>正在读的那一次会读完再放</summary>
    internal void Unload()
    {
        IOcrService? old;
        lock (_lock)
        {
            old = _service;
            _service = null;
        }

        (old as IDisposable)?.Dispose();
    }
}
