using System.Drawing;
using BetterGenshinImpact.Core.Recognition.OCR;
using BetterGenshinImpact.Core.Recognition.OCR.Paddle;
using BetterGenshinImpact.Core.Recognition.ONNX;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Observation;
using OpenCvSharp;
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

    /// <summary>一份模型占一两百 MB，几个线程同时第一次读画面时不能各加载一份、再把多的丢着不放</summary>
    [Fact]
    public void ReloadableOcr_ShouldLoadOnlyOnce()
    {
        var loaded = new List<FakeOcr>();
        var ocr = new ReloadableOcr(() =>
        {
            Thread.Sleep(50);
            var one = new FakeOcr();
            lock (loaded)
            {
                loaded.Add(one);
            }

            return one;
        });
        using var start = new Barrier(6);
        var threads = Enumerable.Range(0, 6).Select(_ => new Thread(() =>
        {
            start.SignalAndWait();
            ocr.Get();
        })).ToList();
        threads.ForEach(x => x.Start());
        threads.ForEach(x => x.Join());

        var first = Assert.Single(loaded);
        Assert.Same(first, ocr.Get());

        // 放掉之后再要用时重新加载
        ocr.Unload();
        ocr.Unload();
        Assert.True(first.IsDisposed);
        Assert.NotSame(first, ocr.Get());
        Assert.Equal(2, loaded.Count);
    }

    /// <summary>加载失败不记住，下次再试</summary>
    [Fact]
    public void ReloadableOcr_ShouldLoadAgainAfterFailure()
    {
        var tries = 0;
        var ocr = new ReloadableOcr(() => ++tries == 1 ? throw new FileNotFoundException() : new FakeOcr());
        Assert.Throws<FileNotFoundException>(ocr.Get);
        Assert.NotNull(ocr.Get());
    }

    /// <summary>用户在设置里换模型时，正拿在手里的那份会被放掉。换新的一份接着读，一直读不了才算失败</summary>
    [Fact]
    public void Retry_ShouldTakeNewModelWhenDisposed()
    {
        var ocr = new ReloadableOcr(() => new FakeOcr());
        var reads = 0;
        Assert.Equal("读到了", ScreenTextOcr.Retry(() =>
        {
            var service = ocr.Get();
            if (++reads == 1)
            {
                ocr.Unload();
            }

            return service.Ocr(new Mat());
        }));
        Assert.Equal(2, reads);

        Assert.Throws<ObjectDisposedException>(() => ScreenTextOcr.Retry<string>(() =>
        {
            reads++;
            throw new ObjectDisposedException("OcrFactory");
        }));
        Assert.Equal(5, reads);
    }

    private sealed class FakeOcr : IOcrService, IDisposable
    {
        public bool IsDisposed { get; private set; }

        public string Ocr(Mat mat)
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            return "读到了";
        }

        public string OcrWithoutDetector(Mat mat) => Ocr(mat);

        public OcrResult OcrResult(Mat mat) => new([]);

        public void Dispose() => IsDisposed = true;
    }
}
