using System;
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
}

/// <summary>
/// 录过的都放在这个文件夹。每次录制有：原始记录 .jsonl 和同名文件夹里的小地图，录完就不再改；
/// 认出的位置 .positions 和整理的结果 .result.json 是从它们算出来的，随时可以重算
/// </summary>
/// <param name="folder">文件夹</param>
internal sealed class RecordingArchive(string folder)
{
    internal string GetPath(string session) => Path.Combine(folder, session + RecordJournal.Extension);

    /// <summary>在现有的录制里找，给的名称碰不到别处</summary>
    /// <param name="session">名称，不给时为最近一次</param>
    /// <param name="except">不算这一次，它还在录</param>
    internal string? Find(string? session, string? except) =>
        GetSessions().LastOrDefault(x => x != except && (string.IsNullOrWhiteSpace(session) || x == session));

    /// <summary>录过的，旧的在前。开头都读不出的跳过</summary>
    internal IReadOnlyList<RecordedSession> List() => GetSessions().Select(ReadSummary).OfType<RecordedSession>().ToList();

    internal MiniMapStore GetMiniMaps(string session) => MiniMapStore.For(GetPath(session));

    /// <summary>原始记录，还没补上认出的位置</summary>
    internal RecordSession Read(string session) => RecordJournal.Read(GetPath(session));

    /// <summary>上次认出的位置，没有认过时为空</summary>
    internal IReadOnlyList<RecordPosition> ReadPositions(string session) => File.Exists(GetPositionPath(session)) ? RecordJournal.ReadPositions(GetPositionPath(session)) : [];

    internal void SavePositions(string session, IEnumerable<RecordPosition> positions) => AiScriptStore.WriteFile(folder, GetPositionPath(session), RecordJournal.ToLines(positions));

    internal void SaveResult(ControlRecordJob result) =>
        AiScriptStore.WriteFile(folder, GetResultPath(result.Session), Encoding.UTF8.GetBytes(JObject.FromObject(result, InstanceIpcProtocol.Serializer).ToString(Formatting.Indented)));

    /// <summary>以前整理时存成过脚本</summary>
    internal bool HasScripts(string session) => ReadResult(session)?.Scripts is { Count: > 0 };

    private IEnumerable<string> GetSessions() => Directory.Exists(folder)
        ? Directory.GetFiles(folder, "*" + RecordJournal.Extension).Select(x => Path.GetFileNameWithoutExtension(x)!).Order(StringComparer.Ordinal)
        : [];

    private RecordedSession? ReadSummary(string session)
    {
        try
        {
            return RecordJournal.ReadHeader(GetPath(session)) is { } header
                ? new RecordedSession(session, header, ReadResult(session), GetMiniMaps(session).GetSize())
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
