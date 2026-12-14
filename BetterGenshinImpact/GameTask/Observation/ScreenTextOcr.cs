using System;
using System.Threading;
using BetterGenshinImpact.Core.Recognition.OCR;
using BetterGenshinImpact.Core.Recognition.OCR.Paddle;
using BetterGenshinImpact.Core.Recognition.ONNX;
using Microsoft.Extensions.DependencyInjection;

namespace BetterGenshinImpact.GameTask.Observation;

/// <summary>
/// 动作读画面文字专用的识别模型，固定用 V6，不跟随游戏语言设置。
/// 默认的 V4 模型读不出假名和“願”“認”等字，用户忘了切换游戏语言时会漏拦消耗资源的按钮。
/// 第一次用到时才加载，没有用 MCP 操控过就不占内存
/// </summary>
internal static class ScreenTextOcr
{
    /// <summary>加载失败时不缓存异常，下次再试。失败时动作不会执行</summary>
    private static readonly Lazy<IOcrService> Own = new(
        () => new PaddleOcrService(App.ServiceProvider.GetRequiredService<BgiOnnxFactory>(), PaddleOcrService.PaddleOcrModelType.V6),
        LazyThreadSafetyMode.PublicationOnly);

    /// <summary>用户本来就选了 V6 时直接共用，不重复加载</summary>
    internal static IOcrService Service =>
        App.ServiceProvider.GetRequiredService<OcrFactory>().ActiveModelType == PaddleOcrService.PaddleOcrModelType.V6
            ? OcrFactory.Paddle
            : Own.Value;
}
