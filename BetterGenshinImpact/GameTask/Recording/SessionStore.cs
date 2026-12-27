using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Channels;
using System.Threading.Tasks;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.Recording;

/// <summary>
/// 正在录的这一次的原始记录：样本和事件写进 .jsonl，小地图写进同名文件夹。
/// 这些存完整了，录制就算成了；认位置、整理脚本都是以后的事，出了错随时能重来
/// </summary>
internal sealed class SessionStore : IDisposable
{
    private readonly RecordJournal _journal;
    private readonly object _lock = new();
    private readonly List<RecordSample> _samples = [];
    private readonly List<RecordEvent> _events = [];
    private readonly Channel<RecordSample> _added = Channel.CreateUnbounded<RecordSample>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
    private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly StillMiniMap _still = new();
    private RecordHeader _header;

    /// <param name="path">原始记录的路径</param>
    /// <param name="header">开头信息</param>
    /// <param name="miniMaps">小地图放哪，不给时放在旁边的同名文件夹</param>
    internal SessionStore(string path, RecordHeader header, MiniMapStore? miniMaps = null)
    {
        Session = Path.GetFileNameWithoutExtension(path);
        MiniMaps = miniMaps ?? MiniMapStore.For(path);
        _header = header;
        _journal = new RecordJournal(path, header);
    }

    /// <summary>这次录制的名称，也是文件名</summary>
    internal string Session { get; }

    internal MiniMapStore MiniMaps { get; }

    internal RecordHeader Header
    {
        get
        {
            lock (_lock)
            {
                return _header;
            }
        }
    }

    /// <summary>存下来的样本，按顺序给出，录完才结束。只能有一处在读</summary>
    internal IAsyncEnumerable<RecordSample> Samples => _added.Reader.ReadAllAsync();

    internal int Count
    {
        get
        {
            lock (_lock)
            {
                return _samples.Count;
            }
        }
    }

    /// <summary>有一部分写不进磁盘，还只在内存里。正在写的不算</summary>
    internal bool HasUnsaved => _journal.Problem is not null || MiniMaps.Problem is not null;

    /// <summary>有多少字节还只在内存里</summary>
    internal long UnsavedBytes => _journal.UnsavedBytes + MiniMaps.UnsavedBytes;

    /// <summary>自己停下的原因，还在录或用户结束的为 null</summary>
    internal string? Problem { get; private set; }

    /// <summary>录完时完成</summary>
    internal Task Ended => _ended.Task;

    internal void Add(RecordSample sample, Mat? miniMap)
    {
        // 先存图再记样本，中途退出后有样本的都找得到图。站着不动时每一刻都一样，只留第一张
        if (miniMap is not null && _still.FindSame(sample.T, miniMap) is { } same)
        {
            (sample, miniMap) = (sample with { MiniMap = same }, null);
        }

        if (miniMap is null)
        {
            MiniMaps.Flush(MiniMapStore.WritesPerSample);
        }
        else
        {
            MiniMaps.Save(sample.T, miniMap);
        }

        lock (_lock)
        {
            _samples.Add(sample);
        }

        _journal.Add(sample);
        _added.Writer.TryWrite(sample);
    }

    /// <summary>录完以后的不记</summary>
    internal void Add(RecordEvent item)
    {
        lock (_lock)
        {
            if (!_ended.Task.IsCompleted)
            {
                _events.Add(item);
                _journal.Add(item);
            }
        }
    }

    internal void SetParty(IReadOnlyList<RecordedCharacter> party)
    {
        lock (_lock)
        {
            _header = _header with { Party = party };
        }

        _journal.Add(party);
    }

    /// <param name="end">录到哪、为什么停</param>
    internal void End(RecordEnd end)
    {
        lock (_lock)
        {
            Problem = end.Problem;
            _journal.End(end);
            _added.Writer.TryComplete();
            _ended.TrySetResult();
        }
    }

    /// <summary>把还在内存里的都写进磁盘，正在写的等它写完</summary>
    /// <returns>是不是全写进去了</returns>
    internal bool Flush() => _journal.Flush() && MiniMaps.Flush();

    /// <summary>录完了却写不进磁盘的不要了，把内存让出来。已经写进去的都留着</summary>
    internal void Abandon()
    {
        // 文字记录很小，往往还写得下
        _journal.Flush();
        _journal.Abandon();
        MiniMaps.Abandon();
    }

    /// <summary>全部记录，还没有位置</summary>
    internal RecordSession ToSession()
    {
        lock (_lock)
        {
            return new RecordSession(_header, _samples.ToList(), _events.ToList(), Problem);
        }
    }

    public void Dispose()
    {
        _journal.Dispose();
        _still.Dispose();
    }
}
