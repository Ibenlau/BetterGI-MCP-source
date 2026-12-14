using System.Drawing;
using System.Globalization;
using BetterGenshinImpact.Core.Recognition.OCR.Paddle;
using BetterGenshinImpact.Core.Recognition.ONNX;
using BetterGenshinImpact.GameTask.Actions;
using OpenCvSharp.Extensions;
using static BetterGenshinImpact.Core.Recognition.OCR.Paddle.PaddleOcrService;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.ObservationTests;

/// <summary>红线靠读字，读不出的语言等于没有红线</summary>
public sealed class ScreenTextOcrTests
{
    /// <summary>动作固定用 V6 读字，不看游戏语言设置，所以它要认得出每种语言的按钮</summary>
    [Fact]
    public void V6_ShouldReadButtonsOfEveryGameLanguage()
    {
        string[] buttons = ["祈愿", "祈願", "購入", "レベルアップ", "ログアウト", "確認", "purchase", "ameliorer", "resine originelle", "conferma"];
        string[] shown = ["祈愿", "祈願", "購入", "レベルアップ", "ログアウト", "確認", "Purchase", "Améliorer", "Résine originelle", "Conferma"];
        using var bitmap = new Bitmap(1280, 720, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
        using (var graphics = Graphics.FromImage(bitmap))
        using (var font = new Font("Yu Gothic UI", 28, FontStyle.Bold, GraphicsUnit.Pixel))
        {
            graphics.Clear(Color.FromArgb(74, 83, 102));
            for (var i = 0; i < shown.Length; i++)
            {
                graphics.DrawString(shown[i], font, Brushes.White, 60 + i % 3 * 400, 60 + i / 3 * 140);
            }
        }

        using var mat = bitmap.ToMat();
        using var ocr = new PaddleOcrService(
            new BgiOnnxSessionFactory(new FakeLogger<BgiOnnxFactory>(), ResolvedInferenceRuntime.Cpu()), PaddleOcrModelType.V6);
        var texts = ocr.OcrResult(mat).Regions.Select(x => x.Text).ToList();
        Assert.All(buttons, button => Assert.Contains(texts, text => ScreenWords.Find(text, [button]) is not null));
    }

    /// <summary>默认设置下日语要用能读假名的模型，原有 5 种语言选的模型不变</summary>
    [Fact]
    public void DefaultModel_ShouldSuitGameLanguage()
    {
        (string Language, PaddleOcrModelType Model)[] expected =
        [
            ("ja", PaddleOcrModelType.V5), ("zh-Hans", PaddleOcrModelType.V4), ("zh-Hant", PaddleOcrModelType.V5),
            ("en", PaddleOcrModelType.V4En), ("fr", PaddleOcrModelType.V5Latin), ("it", PaddleOcrModelType.V5Latin)
        ];
        Assert.All(expected, x => Assert.Same(x.Model, PaddleOcrModelType.FromCultureInfoV4(new CultureInfo(x.Language))));
    }
}
