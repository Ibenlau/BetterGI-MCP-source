using System;
using System.Linq;
using BetterGenshinImpact.GameTask.Recording;

namespace BetterGenshinImpact.Service.Control;

/// <summary>
/// 把一次录制整理成脚本：认位置、理出步骤、存下来。边录边认的那一次，从开录起就有了
/// </summary>
/// <param name="session">录制的名称</param>
/// <param name="store">边录边认的那一次的原始记录，从磁盘重新整理时为 null</param>
internal sealed class RecordingJob(string session, SessionStore? store = null)
{
    /// <summary>录的时候和整理的时候都有问题时，各句之间的符号</summary>
    internal const char ProblemSeparator = '；';

    private volatile SessionStore? _store = store;
    private volatile int _handled;
    private volatile bool _isRunning = true;

    internal string Session => session;

    internal bool IsRunning => _isRunning;

    /// <summary>认到最近一个样本时有没有位置，不在大世界时为 null</summary>
    internal bool? IsLocated { get; private set; }

    /// <summary>认位置的那一步，还没开始时为 null</summary>
    internal SampleLocator? Locator { get; set; }

    /// <summary>重新整理时一共有多少个样本</summary>
    internal int Count { get; set; }

    /// <summary>边录边认的那一次的原始记录，整理完就放开。从磁盘重新整理时为 null</summary>
    internal SessionStore? Store => _store;

    /// <summary>有一部分写不进磁盘，还只在内存里</summary>
    internal bool HasUnsaved => _store?.HasUnsaved == true;

    /// <summary>录的时候出了什么问题</summary>
    internal string? RecordProblem { get; set; }

    /// <summary>整理时有一部分没做成，但不影响存脚本</summary>
    internal string? Notice { get; set; }

    /// <summary>为什么没存成脚本</summary>
    internal string? Failure { get; private set; }

    /// <summary>存成的脚本</summary>
    internal ControlRecordResult? Result { get; private set; }

    /// <summary>还有几处位置要认</summary>
    internal int Pending => IsRunning ? Math.Max(0, (_store?.Count ?? Count) - _handled) + (Locator?.Remaining ?? 0) : 0;

    /// <summary>认完一个样本</summary>
    internal void Handle(bool? isLocated)
    {
        IsLocated = isLocated;
        _handled++;
    }

    internal void Complete(ControlRecordResult result) => Result = result;

    internal void Fail(string reason) => Failure ??= reason;

    /// <summary>不管成没成，都结束了</summary>
    internal void End()
    {
        Locator = null;
        _store = null;
        _isRunning = false;
    }

    internal ControlRecordJob ToControl() => IsRunning
        ? new ControlRecordJob { Session = Session, Running = true, Pending = Pending, Problem = HasUnsaved ? SessionRecorder.DiskFull : RecordProblem }
        : ToResult();

    /// <summary>整理的结果</summary>
    internal ControlRecordJob ToResult() => new()
    {
        Session = Session,
        Scripts = Result?.Scripts,
        Handoffs = Result?.Handoffs,
        Info = Result?.Info,
        Shareable = Result?.Shareable,
        Problem = new[] { RecordProblem, Notice, Failure }.OfType<string>().ToList() is { Count: > 0 } problems ? string.Join(ProblemSeparator, problems) : null
    };
}
