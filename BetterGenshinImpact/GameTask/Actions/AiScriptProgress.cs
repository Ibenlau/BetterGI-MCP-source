using System;
using System.Collections.Generic;
using System.Linq;

namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>
/// 一次 AI 脚本运行的进度和结果。执行线程写，查询状态的线程读，所以都加锁
/// </summary>
internal sealed class AiScriptProgress
{
    /// <summary>最多记下多少步的结果。重复很多次时，后面的只计数</summary>
    internal const int MaxRecordedSteps = 200;

    /// <summary>一次运行最多留几张截图</summary>
    internal const int MaxSnaps = 10;

    private readonly object _lock = new();
    private readonly List<Dictionary<string, object?>> _steps = [];
    private readonly List<GameActionImage> _snaps = [];
    private int _unrecorded;
    private string? _current;

    /// <summary>是否全部做完</summary>
    internal bool Completed { get; set; }

    /// <summary>提前停下的原因，见 <see cref="ActionStopReasons"/></summary>
    internal string? StopReason { get; set; }

    /// <summary>没做完时，从顶层第几步接着跑</summary>
    internal int? ResumeFrom { get; set; }

    /// <summary>运行了多少秒</summary>
    internal double Seconds { get; set; }

    /// <summary>正在做哪一步，例如 3、5#2.1（第 5 步重复的第 2 轮里的第 1 步）</summary>
    internal string? Current
    {
        get
        {
            lock (_lock)
            {
                return _current;
            }
        }
        set
        {
            lock (_lock)
            {
                _current = value;
            }
        }
    }

    /// <summary>记下做完的一步。调用之后不再修改它</summary>
    internal void AddStep(Dictionary<string, object?> result)
    {
        lock (_lock)
        {
            if (_steps.Count < MaxRecordedSteps)
            {
                _steps.Add(result);
            }
            else
            {
                _unrecorded++;
            }
        }
    }

    /// <summary>留下一张截图</summary>
    /// <returns>截图的编号，从 0 开始；已满时为 null</returns>
    internal int? AddSnap(GameActionImage image)
    {
        lock (_lock)
        {
            if (_snaps.Count >= MaxSnaps)
            {
                return null;
            }

            _snaps.Add(image);
            return _snaps.Count - 1;
        }
    }

    /// <summary>截图数是否已满</summary>
    internal bool IsSnapFull
    {
        get
        {
            lock (_lock)
            {
                return _snaps.Count >= MaxSnaps;
            }
        }
    }

    /// <summary>各步的结果，超出上限没记下的步数</summary>
    internal (IReadOnlyList<Dictionary<string, object?>> Steps, int Unrecorded) GetSteps()
    {
        lock (_lock)
        {
            return (_steps.ToList(), _unrecorded);
        }
    }

    /// <summary>各张截图的说明，按编号排列</summary>
    internal IReadOnlyList<string> GetSnapLabels()
    {
        lock (_lock)
        {
            return _snaps.Select(x => x.Label).ToList();
        }
    }

    /// <summary>取一张截图，没有这个编号时为 null</summary>
    internal GameActionImage? GetSnap(int index)
    {
        lock (_lock)
        {
            return index >= 0 && index < _snaps.Count ? _snaps[index] : null;
        }
    }

    /// <summary>从开始到现在的秒数，保留两位小数</summary>
    internal static double Round(TimeSpan elapsed) => Math.Round(elapsed.TotalSeconds, 2);
}
