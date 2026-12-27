using System;
using System.Collections.Generic;
using System.Linq;

namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>
/// 镜头比例：水平转 1 度对应的鼠标移动量，从每次转向的实际效果中学习。
/// 每个样本直接算出比例本身，合不合理只和固定的物理范围比，不和学到的值比：
/// 以前和学到的值比，一旦学偏，正常的转动反而都被当成误读丢掉，再也回不来（2026-12-26 实机，学到的值只剩约 1/17）
/// </summary>
/// <param name="basis">物理上合理的比例，范围按它算</param>
/// <param name="start">还没学到时用哪个值，不给时用 <paramref name="basis"/></param>
internal sealed class CameraGain(Func<double> basis, Func<double>? start = null)
{
    /// <summary>合理范围是 <c>basis</c> 的多少倍。实测过的在 0.55–2.7 倍之间</summary>
    internal const double MinScale = 0.5, MaxScale = 4;

    /// <summary>命令和实际都要转过这么多度才用来学，太少时读数误差占比大</summary>
    private const double MinCommanded = 8, MinActual = 3;

    /// <summary>取最近几个样本的中位数，零星的坏样本左右不了它</summary>
    private const int MaxSamples = 5;

    /// <summary>连着几次没转到位，就清掉学到的值重新学</summary>
    internal const int MaxMisses = 2;

    private readonly Queue<double> _samples = new();
    private double? _learned;
    private int _misses;

    /// <summary>还没学到时用初始值</summary>
    internal double CountsPerDegree => _learned ?? start?.Invoke() ?? basis();

    /// <summary>因为转不到位而清掉过几次</summary>
    internal int Resets { get; private set; }

    /// <summary>按这一步的实际效果修正。转得太少、转反了、比例不合理的都不用</summary>
    /// <param name="expected">按现在的比例，这一步该转多少度</param>
    /// <param name="actual">实际转了多少度</param>
    internal void Learn(double expected, double actual)
    {
        if (Math.Abs(expected) < MinCommanded || Math.Abs(actual) < MinActual || expected * actual < 0)
        {
            return;
        }

        var sample = CountsPerDegree * expected / actual;
        if (sample < basis() * MinScale || sample > basis() * MaxScale)
        {
            return;
        }

        _samples.Enqueue(sample);
        if (_samples.Count > MaxSamples)
        {
            _samples.Dequeue();
        }

        var sorted = _samples.Order().ToList();
        _learned = (sorted[(sorted.Count - 1) / 2] + sorted[sorted.Count / 2]) / 2;
    }

    /// <summary>记下一次转向到没到位。连着没到位时清掉学到的值，下一次从初始值重新学</summary>
    internal void Report(bool isReached)
    {
        _misses = isReached ? 0 : _misses + 1;
        if (_misses < MaxMisses || _learned is null)
        {
            return;
        }

        _misses = 0;
        _learned = null;
        _samples.Clear();
        Resets++;
    }
}
