using System;
using System.Linq;
using System.Threading;
using BetterGenshinImpact.GameTask.Recording;
using BetterGenshinImpact.Service.I18n;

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

    internal static readonly string Abandoned = I18nText.Key("磁盘写不进去的那部分，已按你的要求丢掉");

    internal static readonly string Stopped = I18nText.Key("整理到一半停下了。录下的都还在，可以再整理一次");

    private readonly CancellationTokenSource _cancellation = new();
    private volatile SessionStore? _store = store;
    private volatile string? _recordProblem;
    private volatile bool _isAbandoned;
    private volatile int _handled;
    private volatile bool _isRunning = true;

    internal string Session => session;

    internal bool IsRunning => _isRunning;

    /// <summary>用户不想整理了，或者要退出了</summary>
    internal CancellationToken Cancellation => _cancellation.Token;

    /// <summary>认到最近一个样本时有没有位置，不在大世界时为 null</summary>
    internal bool? IsLocated { get; private set; }

    /// <summary>认位置的那一步，还没开始时为 null</summary>
    internal SampleLocator? Locator { get; set; }

    /// <summary>一共有多少个样本。还在录的不看它，看 <see cref="Store"/></summary>
    internal int Count { get; set; }

    /// <summary>边录边认的那一次的原始记录，全写进磁盘就放开。从磁盘重新整理时为 null</summary>
    internal SessionStore? Store => _store;

    /// <summary>有一部分写不进磁盘，还只在内存里</summary>
    internal bool HasUnsaved => _store?.HasUnsaved == true;

    /// <summary>录的时候出了什么问题。边录边认的直接问原始记录，录完就有；从磁盘重新整理的，读出来后填上</summary>
    internal string? RecordProblem
    {
        get => Join(_store is { } store ? store.Problem : _recordProblem, _isAbandoned ? Abandoned : null);
        set => _recordProblem = value;
    }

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

    /// <summary>停下整理。录下的照样写完，以后可以再整理一次</summary>
    internal void Cancel() => _cancellation.Cancel();

    /// <summary>写不进磁盘的不要了，已经写进去的接着整理</summary>
    internal void Abandon()
    {
        if (_store is { HasUnsaved: true } store)
        {
            _isAbandoned = true;
            store.Abandon();
        }
    }

    /// <summary>录下的都在磁盘上了，不用再看着它</summary>
    internal void Release()
    {
        if (_store is { } store)
        {
            Count = store.Count;
            _recordProblem = store.Problem;
            _store = null;
        }
    }

    /// <summary>不管成没成，都结束了</summary>
    internal void End()
    {
        Locator = null;
        Release();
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
        Problem = Join(RecordProblem, Notice, Failure)
    };

    private static string? Join(params string?[] problems) => problems.OfType<string>().ToList() is { Count: > 0 } some ? string.Join(ProblemSeparator, some) : null;
}
