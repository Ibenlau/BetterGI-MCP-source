using System;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.Recording;

/// <summary>
/// 看小地图和上一张存下的是不是一样。站着不动时一秒四张都一样，存一张就够
/// </summary>
internal sealed class StillMiniMap : IDisposable
{
    /// <summary>灰度差这么多以内不算变：小地图是半透明的，后面的草和水一直在动</summary>
    private const int Tolerance = 4;

    /// <summary>变了的像素不超过千分之一才算没动。实测走 1 格（0.6 个像素），一半的地方会变一成以上</summary>
    private const double MaxChange = 0.001;

    /// <summary>
    /// 自己和自己错开 2 个像素，变了的像素不到这么多，就是海面这类几乎没有纹理的地方：走没走都看不出来，每一张都要存。
    /// 实机截图里最少的也有 0.19；实测过的地方里，超过它而走了看不出来的，本来也认不出位置
    /// </summary>
    private const double MinTexture = 0.112;

    private const int TextureShift = 2;

    /// <summary>小地图露出来的圆，和中间人物箭头的大小，都是半径和图宽的比</summary>
    private const double CircleRadius = 78 / 212d;

    private const double ArrowRadius = 20 / 212d;

    /// <summary>上一张存下的，灰度</summary>
    private Mat? _last;

    private double _lastTime;

    /// <summary>上一张有没有纹理</summary>
    private bool _hasTexture;

    /// <param name="time">这一刻</param>
    /// <param name="miniMap">这一刻的小地图，彩色</param>
    /// <returns>和哪一刻存下的一样。没有一样的为 null，这一张要存，以后和它比</returns>
    internal double? FindSame(double time, Mat miniMap)
    {
        var gray = new Mat();
        Cv2.CvtColor(miniMap, gray, ColorConversionCodes.BGR2GRAY);
        if (_hasTexture && _last!.Size() == gray.Size() && GetChange(_last, gray, 0) <= MaxChange)
        {
            gray.Dispose();
            return _lastTime;
        }

        _last?.Dispose();
        (_last, _lastTime) = (gray, time);
        _hasTexture = HasTexture(gray);
        return null;
    }

    public void Dispose()
    {
        _last?.Dispose();
        _hasTexture = false;
    }

    private static bool HasTexture(Mat gray)
    {
        var size = gray.Size();
        if (size.Width <= TextureShift || size.Height <= TextureShift)
        {
            return false;
        }

        using var part = new Mat(gray, new Rect(0, 0, size.Width - TextureShift, size.Height - TextureShift));
        using var right = new Mat(gray, new Rect(TextureShift, 0, part.Width, part.Height));
        using var down = new Mat(gray, new Rect(0, TextureShift, part.Width, part.Height));
        // 箭头本身就有边，不能算进去
        return GetChange(part, right, ArrowRadius) >= MinTexture && GetChange(part, down, ArrowRadius) >= MinTexture;
    }

    /// <summary>小地图的圆里，有多大一部分像素变了</summary>
    /// <param name="hole">中间这么大一块不看</param>
    private static double GetChange(Mat first, Mat second, double hole)
    {
        using var mask = new Mat(first.Size(), MatType.CV_8UC1, Scalar.Black);
        var center = new Point(mask.Width / 2, mask.Height / 2);
        Cv2.Circle(mask, center, (int)(mask.Width * CircleRadius), Scalar.White, -1);
        if (hole > 0)
        {
            Cv2.Circle(mask, center, (int)(mask.Width * hole), Scalar.Black, -1);
        }

        var total = Cv2.CountNonZero(mask);
        using var change = new Mat();
        Cv2.Absdiff(first, second, change);
        Cv2.Threshold(change, change, Tolerance, 255, ThresholdTypes.Binary);
        Cv2.BitwiseAnd(change, mask, change);
        return (double)Cv2.CountNonZero(change) / total;
    }
}
