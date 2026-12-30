using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.LogParse;
using Newtonsoft.Json;

namespace BetterGenshinImpact.GameTask.AutoPathing;

/// <summary>
/// 哪条路线在什么时候有一段没走完。官方的执行记录把放弃了的也算成功，这里另外记下时刻，对上执行记录的起止时间就知道是哪一次。
/// 只给 AI 启动的运行看。存成文件：BetterGI 自动重启后接着跑时，重启之前的也要认得出
/// </summary>
/// <param name="path">记录文件</param>
internal sealed class RouteGiveUps(string path)
{
    /// <summary>最多留这么多条，旧的先丢</summary>
    internal const int MaxCount = 1000;

    private readonly object _lock = new();

    /// <summary>没能写进文件的，这次运行里仍然算数</summary>
    private readonly List<GiveUp> _unsaved = [];

    internal static RouteGiveUps Instance => Shared.Value;

    /// <summary>记下这条路线刚有一段没走完</summary>
    /// <param name="fileName">路线的文件名</param>
    /// <param name="isMapClosed">是不是因为开不了大地图，见 <see cref="MapGate"/></param>
    internal void Add(string fileName, bool isMapClosed = false)
    {
        lock (_lock)
        {
            _unsaved.Add(new GiveUp(fileName, DateTime.Now, isMapClosed));
            var all = Read();
            all.AddRange(_unsaved);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                // 先写到旁边再换上去，写到一半断电也不会坏
                File.WriteAllText(path + ".tmp", JsonConvert.SerializeObject(all.TakeLast(MaxCount)));
                File.Move(path + ".tmp", path, true);
                _unsaved.Clear();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // 留在 _unsaved 里，下次一起存
            }
        }
    }

    /// <summary>这条执行记录跑的那一次，有没有哪一段没走完</summary>
    internal bool Contains(ExecutionRecord record) => Find(record) is not null;

    /// <summary>这条执行记录跑的那一次，是不是停在开不了大地图的地方</summary>
    internal bool IsMapClosed(ExecutionRecord record) => Find(record) is { IsMapClosed: true };

    /// <summary>那一次里最后没走完的一段</summary>
    private GiveUp? Find(ExecutionRecord record)
    {
        var fileName = Path.GetFileName(record.ProjectName);
        lock (_lock)
        {
            return Read().Concat(_unsaved).LastOrDefault(x => x.File == fileName && x.Time >= record.StartTime && x.Time <= record.EndTime);
        }
    }

    private List<GiveUp> Read()
    {
        try
        {
            return File.Exists(path) ? JsonConvert.DeserializeObject<List<GiveUp>>(File.ReadAllText(path)) ?? [] : [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    private sealed record GiveUp(string File, DateTime Time, bool IsMapClosed = false);

    /// <summary>单独放一层：用到时才定位文件，单测里不会写到程序目录</summary>
    private static class Shared
    {
        internal static readonly RouteGiveUps Value = new(Global.Absolute(@"log\McpRouteGiveUps.json"));
    }
}
