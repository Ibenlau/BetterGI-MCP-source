using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using BetterGenshinImpact.GameTask.Recording;
using BetterGenshinImpact.Service.Instance;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.Service.Control;

/// <summary>
/// 磁盘上的一次录制
/// </summary>
/// <param name="Session">名称，也是文件名</param>
/// <param name="Header">开头信息</param>
/// <param name="Result">整理的结果，还没整理完时为 null</param>
/// <param name="MiniMapBytes">小地图占了多少</param>
internal sealed record RecordedSession(string Session, RecordHeader Header, ControlRecordJob? Result, long MiniMapBytes)
{
    /// <summary>录完了却还没存成脚本。以前的版本不记结果，不知道存没存成，不算</summary>
    internal bool IsUnfinished => Result is null && Header.Format >= RecordHeader.CurrentFormat;

    /// <summary>位置都认过了，小地图删掉也不影响脚本。有地图没加载成的不算，它还要再认一次</summary>
    internal bool IsLocated => Result is { } result && result.Problem?.Contains(RecordingOrganizer.MapMissing) != true;
}

/// <summary>
/// 录过的都放在这个文件夹。每次录制有：原始记录 .jsonl 和同名文件夹里的小地图，录完就不再改；
/// 认出的位置 .positions 和整理的结果 .result.json 是从它们算出来的，随时可以重算
/// </summary>
/// <param name="folder">文件夹</param>
internal sealed class RecordingArchive(string folder)
{
    /// <summary>录过的小地图一共最多占这么多，大约 11 个小时的量，见 <see cref="RecordingOrganizer.Trim"/></summary>
    internal const long MaxMiniMapBytes = 5L << 30;

    /// <summary>每次的小地图占了多少。录完就不再变，删了文件夹的修改时间会变，不用每次都把几万个文件数一遍</summary>
    private readonly ConcurrentDictionary<string, (DateTime Changed, long Bytes)> _sizes = new();

    internal string GetPath(string session) => Path.Combine(folder, session + RecordJournal.Extension);

    /// <summary>在现有的录制里找，给的名称碰不到别处</summary>
    /// <param name="session">名称，不给时为最近一次</param>
    /// <param name="except">找最近一次时不算它，它还在录</param>
    internal string? Find(string? session, string? except) =>
        GetSessions().LastOrDefault(x => string.IsNullOrWhiteSpace(session) ? x != except : x == session);

    /// <summary>录过的，旧的在前。开头都读不出的跳过</summary>
    /// <param name="except">不列这一次，它还在录</param>
    internal IReadOnlyList<RecordedSession> List(string? except = null) => GetSessions().Where(x => x != except).Select(ReadSummary).OfType<RecordedSession>().ToList();

    /// <summary>小地图一共太多时该删哪几次的：从最旧的开始，直到不超过。只算认过位置的，不够时就让它超着</summary>
    /// <param name="sessions">录过的，旧的在前</param>
    /// <param name="max">一共最多占多少字节</param>
    internal static IReadOnlyList<string> FindExcess(IReadOnlyList<RecordedSession> sessions, long max)
    {
        var excess = sessions.Sum(x => x.MiniMapBytes) - max;
        var found = new List<string>();
        foreach (var session in sessions.Where(x => x.IsLocated && x.MiniMapBytes > 0))
        {
            if (excess <= 0)
            {
                break;
            }

            excess -= session.MiniMapBytes;
            found.Add(session.Session);
        }

        return found;
    }

    internal MiniMapStore GetMiniMaps(string session) => MiniMapStore.For(GetPath(session));

    /// <summary>数不出来时当作没有：不能因此整次都不列，只是暂时删不了它的小地图</summary>
    private long GetMiniMapBytes(string session)
    {
        try
        {
            var miniMaps = GetMiniMaps(session);
            var changed = miniMaps.Changed;
            return (_sizes.TryGetValue(session, out var known) && known.Changed == changed ? known : _sizes[session] = (changed, miniMaps.GetSize())).Bytes;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    /// <summary>原始记录，还没补上认出的位置</summary>
    internal RecordSession Read(string session) => RecordJournal.Read(GetPath(session));

    /// <summary>上次认出的位置，没有认过时为空</summary>
    internal IReadOnlyList<RecordPosition> ReadPositions(string session) => File.Exists(GetPositionPath(session)) ? RecordJournal.ReadPositions(GetPositionPath(session)) : [];

    internal void SavePositions(string session, IEnumerable<RecordPosition> positions) => AiScriptStore.WriteFile(folder, GetPositionPath(session), RecordJournal.ToLines(positions));

    internal void SaveResult(ControlRecordJob result) =>
        AiScriptStore.WriteFile(folder, GetResultPath(result.Session), Encoding.UTF8.GetBytes(JObject.FromObject(result, InstanceIpcProtocol.Serializer).ToString(Formatting.Indented)));

    /// <summary>以前整理时存成过脚本。结果暂时读不出来时也算，免得把它盖掉</summary>
    internal bool HasScripts(string session)
    {
        try
        {
            return ParseResult(session)?.Scripts is { Count: > 0 };
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>有原始记录的都算，旧的在前。文件夹读不出来时当作没有</summary>
    private IEnumerable<string> GetSessions()
    {
        try
        {
            return Directory.Exists(folder)
                ? Directory.GetFiles(folder, "*" + RecordJournal.Extension).Select(x => Path.GetFileNameWithoutExtension(x)!).Where(IsInFolder).Order(StringComparer.Ordinal).ToList()
                : [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>
    /// 同名文件夹是不是就在这里。文件叫“...jsonl”时，去掉后缀剩下“..”，删它的小地图会把上一层整个删掉；叫“.jsonl”的会删掉所有录制
    /// </summary>
    private bool IsInFolder(string session) => session.Length > 0 && Path.GetFullPath(Path.Combine(folder, session)) == Path.Combine(Path.GetFullPath(folder), session);

    private RecordedSession? ReadSummary(string session)
    {
        try
        {
            return RecordJournal.ReadHeader(GetPath(session)) is { } header
                ? new RecordedSession(session, header, ReadResult(session), GetMiniMapBytes(session))
                : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>读不出时当作还没整理，可以再整理一次</summary>
    private ControlRecordJob? ReadResult(string session)
    {
        try
        {
            return ParseResult(session);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>没有整理过，或内容坏了时为 null</summary>
    private ControlRecordJob? ParseResult(string session)
    {
        try
        {
            return File.Exists(GetResultPath(session))
                ? JToken.Parse(File.ReadAllText(GetResultPath(session))).ToObject<ControlRecordJob>(InstanceIpcProtocol.Serializer)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private string GetPositionPath(string session) => Path.Combine(folder, session + ".positions");

    private string GetResultPath(string session) => Path.Combine(folder, session + ".result.json");
}
