using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using BetterGenshinImpact.Service.I18n;
using BetterGenshinImpact.Service.Instance;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.GameTask.Recording;

/// <summary>
/// 一次录制的全部记录
/// </summary>
/// <param name="Header">开头信息</param>
/// <param name="Samples">看到的状态，按时间排好</param>
/// <param name="Events">发生的事，按时间排好</param>
/// <param name="Problem">录的时候出了什么问题，后面的没有录到。正常结束时为 null</param>
internal sealed record RecordSession(RecordHeader Header, IReadOnlyList<RecordSample> Samples, IReadOnlyList<RecordEvent> Events, string? Problem = null)
{
    /// <summary>给样本补上认好的坐标</summary>
    internal RecordSession WithPositions(IEnumerable<RecordPosition> positions)
    {
        var found = new Dictionary<double, RecordPosition>();
        foreach (var position in positions)
        {
            found[position.T] = position;
        }

        return this with
        {
            Samples = Samples.Select(x => found.TryGetValue(x.T, out var at) ? x with { X = at.X, Y = at.Y, Confidence = at.Confidence, Map = at.Map ?? Header.MapName } : x).ToList()
        };
    }
}

/// <summary>
/// 原始记录文件，一行一条，边录边写。只记看到的和发生的，不记认出来的位置：那是以后算的，见 <see cref="RecordPosition"/>。
/// 写不进去的先留着，下一次写时按原来的顺序补上
/// </summary>
internal sealed class RecordJournal : IDisposable
{
    internal const string Extension = ".jsonl";

    /// <summary>没有正常结束的录制，缺的就是这一句</summary>
    internal static readonly string Interrupted = I18nText.Key("录到一半 BetterGI 就退出了，后面的没有录到");

    private readonly FileStream _stream;
    private readonly Queue<byte[]> _unsaved = [];
    private readonly object _lock = new();
    private long _unsavedBytes;
    private bool _isDisposed;

    internal RecordJournal(string path, RecordHeader header)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // 不用缓冲：写成功就到了系统手里，BetterGI 突然退出也不丢；写失败时位置不动，下次从同一处重写
        _stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 0);
        Write("header", header);
        if (Problem is { } reason)
        {
            Dispose();
            File.Delete(path);
            throw new IOException(reason);
        }
    }

    /// <summary>有多少字节还只在内存里</summary>
    internal long UnsavedBytes => Interlocked.Read(ref _unsavedBytes);

    /// <summary>磁盘写不进去、只能先放在内存里时为原因</summary>
    internal string? Problem { get; private set; }

    internal void Add(RecordSample sample) => Write("sample", sample);

    internal void Add(RecordEvent item) => Write("event", item);

    /// <summary>队伍是录到一半才认出来的，后写的算数</summary>
    internal void Add(IReadOnlyList<RecordedCharacter> party) => Write("party", party);

    /// <summary>录完了。没有这一行就是中途退出了</summary>
    internal void End(RecordEnd end) => Write("end", end);

    private void Write(string kind, object value)
    {
        lock (_lock)
        {
            if (_isDisposed)
            {
                return;
            }

            var line = ToLine(kind, value);
            _unsaved.Enqueue(line);
            Interlocked.Add(ref _unsavedBytes, line.Length);
            Flush();
        }
    }

    /// <summary>把上次没写进去的写进磁盘</summary>
    /// <returns>是不是全写进去了</returns>
    internal bool Flush()
    {
        lock (_lock)
        {
            try
            {
                while (_unsaved.TryPeek(out var line))
                {
                    _stream.Write(line);
                    _unsaved.Dequeue();
                    Interlocked.Add(ref _unsavedBytes, -line.Length);
                }

                Problem = null;
                return true;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Problem = exception.Message;
                return false;
            }
        }
    }

    /// <summary>还没写进磁盘的不要了</summary>
    internal void Abandon()
    {
        lock (_lock)
        {
            _unsaved.Clear();
            Interlocked.Exchange(ref _unsavedBytes, 0);
            Problem = null;
        }
    }

    /// <summary>别处正在写时，等它写完再关。关了以后再来的不记</summary>
    public void Dispose()
    {
        lock (_lock)
        {
            _isDisposed = true;
            Abandon();
            _stream.Dispose();
        }
    }

    /// <summary>认好的位置，写法和原始记录一样，另存一个文件</summary>
    internal static byte[] ToLines(IEnumerable<RecordPosition> positions) => positions.SelectMany(x => ToLine("position", x)).ToArray();

    private static byte[] ToLine(string kind, object value) =>
        Encoding.UTF8.GetBytes(new JObject { [kind] = JToken.FromObject(value, InstanceIpcProtocol.Serializer) }.ToString(Formatting.None) + "\n");

    /// <summary>只读开头信息，读不出时为 null</summary>
    internal static RecordHeader? ReadHeader(string path) => ReadEntries(path).Take(1).Select(x => Get<RecordHeader>(x, "header")).FirstOrDefault();

    internal static List<RecordPosition> ReadPositions(string path) => ReadEntries(path).Select(x => Get<RecordPosition>(x, "position")).OfType<RecordPosition>().ToList();

    /// <summary>读回来</summary>
    internal static RecordSession Read(string path)
    {
        RecordHeader? header = null;
        RecordEnd? end = null;
        IReadOnlyList<RecordedCharacter>? party = null;
        var samples = new List<RecordSample>();
        var positions = new List<RecordPosition>();
        var events = new List<RecordEvent>();
        foreach (var entry in ReadEntries(path))
        {
            header ??= Get<RecordHeader>(entry, "header");
            end = Get<RecordEnd>(entry, "end") ?? end;
            party = Get<List<RecordedCharacter>>(entry, "party") ?? party;
            if (Get<RecordSample>(entry, "sample") is { } sample)
            {
                samples.Add(sample.X is null ? sample : sample with { Map = sample.Map ?? header?.MapName });
            }

            // 以前位置也写在这里
            if (Get<RecordPosition>(entry, "position") is { } position)
            {
                positions.Add(position);
            }

            if (Get<RecordEvent>(entry, "event") is { } item)
            {
                events.Add(item);
            }
        }

        header = header ?? throw new InvalidDataException("录制记录的开头读不出来。");
        var problem = end is not null ? end.Problem : header.Format >= RecordHeader.CurrentFormat ? Interrupted : null;
        return new RecordSession(party is null ? header : header with { Party = party }, samples, events, problem).WithPositions(positions);
    }

    /// <summary>最后一行可能只写了一半，忽略读不出的行。正在写的也能读</summary>
    private static IEnumerable<JObject> ReadEntries(string path)
    {
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        while (reader.ReadLine() is { } line)
        {
            JObject entry;
            try
            {
                entry = JObject.Parse(line);
            }
            catch (JsonException)
            {
                continue;
            }

            yield return entry;
        }
    }

    private static T? Get<T>(JObject entry, string kind) where T : class => entry[kind]?.ToObject<T>(InstanceIpcProtocol.Serializer);
}
