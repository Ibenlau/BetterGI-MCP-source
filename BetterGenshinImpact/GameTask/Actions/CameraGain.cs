using System;

namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>镜头比例：水平转 1 度对应的鼠标移动量，从每次转向的实际效果中学习</summary>
internal sealed class CameraGain(Func<double> initial)
{
    private double? _learned;

    /// <summary>还没学到时用初始值</summary>
    internal double CountsPerDegree => _learned ?? initial();

    /// <summary>按这一步的实际效果修正。转得太少时误差占比大，不用来学习</summary>
    internal void Learn(double expected, double actual)
    {
        var ratio = actual / expected;
        // 超出这个范围多半是朝向读错了，或者镜头被挡住
        if (Math.Abs(expected) >= 8 && ratio is > 0.2 and < 2.9)
        {
            _learned = CountsPerDegree * (0.3 + 0.7 / ratio);
        }
    }
}
