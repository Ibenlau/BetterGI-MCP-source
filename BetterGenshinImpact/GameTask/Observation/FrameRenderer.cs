using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.Observation;

/// <summary>
/// 把游戏画面加工成给视觉模型看的图：裁剪、缩放、叠坐标网格、多帧拼图、压缩。只处理图像，不依赖运行环境
/// </summary>
internal static class FrameRenderer
{
    /// <summary>
    /// 局部放大的倍数。原图就这么多像素，再大只是更糊、更费流量：1、2、4 倍比过认字和认小图标，正确率一样，
    /// 4 倍的图却有 2 倍的 4 倍大。不直接用原大小，是给看小图吃力的模型留余地
    /// </summary>
    private const double Upscale = 2;

    /// <summary>很小的一块多放大一些，长边放到这么多像素为止</summary>
    private const double SmallSide = 512;

    /// <summary>再小的也最多放大这么多倍</summary>
    private const double MaxUpscale = 4;

    /// <summary>拼图里每张小图上方的标题栏高度</summary>
    private const int CaptionHeight = 24;

    /// <summary>网格线的不透明度，不能盖住机关细节</summary>
    private const double GridOpacity = 0.38;

    /// <summary>相邻网格线的最小像素间距</summary>
    private const int MinGridSpacing = 56;

    private const HersheyFonts Font = HersheyFonts.HersheySimplex;

    /// <summary>横坐标数字的颜色（黄，BGR）</summary>
    private static readonly Scalar XLabelColor = new(80, 255, 255);

    /// <summary>纵坐标数字的颜色（青，BGR）</summary>
    private static readonly Scalar YLabelColor = new(255, 255, 80);

    /// <summary>
    /// 截取一块区域并缩放到指定宽度以内。网格始终标整张画面的坐标，从放大图上读到的坐标可以直接使用
    /// </summary>
    internal static Mat Render(Mat frame, FrameArea area, int maxWidth, bool grid)
    {
        using var crop = new Mat(frame, area.ToPixels(frame.Width, frame.Height));
        // 竖长的区域同时受高度限制，避免输出过大
        var maxHeight = maxWidth * 9 / 16;
        var limit = area == FrameArea.Full ? 1 : Math.Clamp(SmallSide / Math.Max(crop.Width, crop.Height), Upscale, MaxUpscale);
        var scale = Math.Min(limit, Math.Min(maxWidth / (double)crop.Width, maxHeight / (double)crop.Height));
        var size = new Size(Math.Max(1, (int)Math.Round(crop.Width * scale)), Math.Max(1, (int)Math.Round(crop.Height * scale)));

        var image = new Mat();
        try
        {
            Cv2.Resize(crop, image, size, 0, 0, scale < 1 ? InterpolationFlags.Area : InterpolationFlags.Cubic);
            if (grid)
            {
                DrawGrid(image, area);
            }

            return image;
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }

    /// <summary>
    /// 把多张小图拼成一张，从左到右、从上到下，每张上方标一行字
    /// </summary>
    /// <param name="tiles">尺寸相同的小图</param>
    /// <param name="captions">每张上方的字。画图用的字体没有中文</param>
    internal static Mat RenderSheet(IReadOnlyList<Mat> tiles, IReadOnlyList<string> captions)
    {
        var columns = GetSheetColumns(tiles.Count);
        var rows = (tiles.Count + columns - 1) / columns;
        var width = tiles[0].Width;
        var height = tiles[0].Height;
        var cellHeight = height + CaptionHeight;
        var sheet = new Mat(rows * cellHeight, columns * width, MatType.CV_8UC3, Scalar.Black);
        try
        {
            for (var i = 0; i < tiles.Count; i++)
            {
                var x = i % columns * width;
                var y = i / columns * cellHeight;
                using (var target = new Mat(sheet, new Rect(x, y + CaptionHeight, width, height)))
                {
                    tiles[i].CopyTo(target);
                }

                Cv2.PutText(sheet, captions[i], new Point(x + 6, y + CaptionHeight - 7), Font, 0.55, Scalar.White, 1, LineTypes.AntiAlias);
            }

            return sheet;
        }
        catch
        {
            sheet.Dispose();
            throw;
        }
    }

    /// <summary>拼图的列数</summary>
    internal static int GetSheetColumns(int count) => count <= 4 ? 2 : 3;

    /// <summary>
    /// 压缩成不超过指定大小的 JPEG。先降质量，仍然超限再缩小尺寸
    /// </summary>
    /// <param name="image">要压缩的图</param>
    /// <param name="maxBytes">最大字节数</param>
    /// <param name="size">最后的尺寸</param>
    /// <param name="small">从低一档的质量起，字还看得清，大小约是原来的一半</param>
    internal static byte[] EncodeJpeg(Mat image, int maxBytes, out Size size, bool small = false)
    {
        var current = image;
        try
        {
            while (true)
            {
                foreach (var quality in small ? (int[])[76, 62] : [88, 76, 62])
                {
                    Cv2.ImEncode(".jpg", current, out var bytes, new ImageEncodingParam(ImwriteFlags.JpegQuality, quality));
                    if (bytes.Length <= maxBytes)
                    {
                        size = current.Size();
                        return bytes;
                    }
                }

                if (current.Width < 64 || current.Height < 64)
                {
                    throw new InvalidDataException("图像无法压缩到允许的大小。");
                }

                var smaller = new Mat();
                try
                {
                    Cv2.Resize(current, smaller, new Size(current.Width * 3 / 4, current.Height * 3 / 4), 0, 0, InterpolationFlags.Area);
                }
                catch
                {
                    smaller.Dispose();
                    throw;
                }

                if (!ReferenceEquals(current, image))
                {
                    current.Dispose();
                }

                current = smaller;
            }
        }
        finally
        {
            if (!ReferenceEquals(current, image))
            {
                current.Dispose();
            }
        }
    }

    /// <summary>选最密但又不拥挤的网格间距：整张画面为 100，拼图里的小图更稀，局部放大更密</summary>
    internal static int GetGridStep(FrameArea area, Size imageSize)
    {
        var pixelsPerUnit = Math.Min(imageSize.Width / (double)area.SpanX, imageSize.Height / (double)area.SpanY);
        foreach (var step in (int[])[10, 20, 50, 100, 200])
        {
            if (step * pixelsPerUnit >= MinGridSpacing)
            {
                return step;
            }
        }

        return 500;
    }

    private static void DrawGrid(Mat image, FrameArea area)
    {
        var step = GetGridStep(area, image.Size());
        using (var lines = image.Clone())
        {
            foreach (var value in GridValues(area.Left, area.Right, step))
            {
                var x = ToPixel(value, area.Left, area.SpanX, image.Width);
                DrawLine(lines, new Point(x, 0), new Point(x, image.Height - 1), new Point(1, 0));
            }

            foreach (var value in GridValues(area.Top, area.Bottom, step))
            {
                var y = ToPixel(value, area.Top, area.SpanY, image.Height);
                DrawLine(lines, new Point(0, y), new Point(image.Width - 1, y), new Point(0, 1));
            }

            Cv2.AddWeighted(lines, GridOpacity, image, 1 - GridOpacity, 0, image);
        }

        // 数字不透明，四条边都标，中间的目标离哪边近就看哪边
        foreach (var value in GridValues(area.Left, area.Right, step))
        {
            var x = ToPixel(value, area.Left, area.SpanX, image.Width);
            DrawLabel(image, value, XLabelColor, size => new Point(x - size.Width / 2, size.Height + 4));
            DrawLabel(image, value, XLabelColor, size => new Point(x - size.Width / 2, image.Height - 5));
        }

        foreach (var value in GridValues(area.Top, area.Bottom, step))
        {
            var y = ToPixel(value, area.Top, area.SpanY, image.Height);
            DrawLabel(image, value, YLabelColor, size => new Point(4, y + size.Height / 2));
            DrawLabel(image, value, YLabelColor, size => new Point(image.Width - size.Width - 4, y + size.Height / 2));
        }
    }

    /// <summary>区域内部的网格坐标，不含贴着边缘的线</summary>
    private static IEnumerable<int> GridValues(int from, int to, int step)
    {
        for (var value = (from / step + 1) * step; value < to; value += step)
        {
            yield return value;
        }
    }

    private static int ToPixel(int value, int from, int span, int length) => (int)Math.Round((value - from) * length / (double)span);

    /// <summary>白线旁边紧贴一条黑线，亮处和暗处都看得见</summary>
    private static void DrawLine(Mat image, Point from, Point to, Point shadowOffset)
    {
        Cv2.Line(image, from + shadowOffset, to + shadowOffset, Scalar.Black);
        Cv2.Line(image, from, to, Scalar.White);
    }

    private static void DrawLabel(Mat image, int value, Scalar color, Func<Size, Point> locate)
    {
        var text = value.ToString(CultureInfo.InvariantCulture);
        const double fontScale = 0.45;
        var origin = locate(Cv2.GetTextSize(text, Font, fontScale, 1, out _));
        Cv2.PutText(image, text, origin, Font, fontScale, Scalar.Black, 3, LineTypes.AntiAlias);
        Cv2.PutText(image, text, origin, Font, fontScale, color, 1, LineTypes.AntiAlias);
    }
}
