using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;

namespace BetterGenshinImpact.Service.Control;

/// <summary>
/// 哪个账号什么时候跑完过哪条路线，用来判断采集点有没有刷新。只由 BetterGI 写，MCP 服务端只读：
/// 同时开几个 AI 时，各写各的会互相盖掉
/// </summary>
/// <param name="path">记录文件</param>
internal sealed class RouteHistory(string path)
{
    /// <summary>认不出是哪个账号时用的名称</summary>
    internal const string UnknownAccount = "unknown";

    private readonly object _lock = new();

    /// <summary>还没存进文件的，下次一起存</summary>
    private readonly List<(string Account, string Route, DateTime FinishedAt)> _pending = [];

    private string? _account;

    /// <summary>
    /// 数完背包后记下当前账号，之后跑完的路线都算它的。认不出时为 null
    /// </summary>
    internal void SetAccount(string? account)
    {
        lock (_lock)
        {
            _account = account ?? UnknownAccount;
        }
    }

    /// <summary>
    /// 记下跑完的路线。这次运行里还没数过背包时，不知道是哪个账号，按文件里最近一次的算
    /// </summary>
    /// <param name="routes">路线和跑完的时刻，路线写法和请求里的完全一样</param>
    /// <returns>没能照常存下来时的说明，正常时为 null</returns>
    internal string? Add(IReadOnlyList<(string Route, DateTime FinishedAt)> routes)
    {
        if (routes.Count == 0)
        {
            return null;
        }

        lock (_lock)
        {
            string? note = null;
            HistoryFile? file = null;
            try
            {
                file = Read(ref note);
                var account = _account ?? file.Last ?? UnknownAccount;
                _pending.AddRange(routes.Select(x => (account, x.Route, x.FinishedAt)));
                foreach (var (owner, route, finishedAt) in _pending)
                {
                    if (!file.Accounts!.TryGetValue(owner, out var finished))
                    {
                        file.Accounts[owner] = finished = [];
                    }

                    finished[route] = finishedAt.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
                }

                file.Last = account;
                Write(file);
                _pending.Clear();
                return note;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                if (file is null)
                {
                    // 连读都没读成，不知道最近是哪个账号
                    _pending.AddRange(routes.Select(x => (_account ?? UnknownAccount, x.Route, x.FinishedAt)));
                }

                return $"{note}跑过哪些路线没能存下来，下次跑完再一起存：{exception.Message}";
            }
        }
    }

    private HistoryFile Read(ref string? note)
    {
        if (!File.Exists(path))
        {
            return new HistoryFile { Accounts = [] };
        }

        try
        {
            // 时刻按文字原样保留，不能解析后再写成别的格式
            var settings = new JsonSerializerSettings { DateParseHandling = DateParseHandling.None };
            if (JsonConvert.DeserializeObject<HistoryFile>(File.ReadAllText(path), settings) is { } file)
            {
                file.Accounts ??= [];
                foreach (var account in file.Accounts.Where(x => x.Value is null).Select(x => x.Key).ToList())
                {
                    file.Accounts.Remove(account);
                }

                return file;
            }
        }
        catch (JsonException)
        {
            // 下面换个名字留着
        }

        // 不能当成空的直接盖掉，里面可能还有救
        var kept = Path.Combine(Path.GetDirectoryName(path)!, $"{Path.GetFileNameWithoutExtension(path)}.damaged-{DateTime.Now:yyyyMMddHHmmss}.json");
        File.Move(path, kept, true);
        note = $"跑过哪些路线的记录文件坏了，已改名为 {Path.GetFileName(kept)} 留着，从现在起重新记，没刷新的路线可能会再跑一遍。";
        return new HistoryFile { Accounts = [] };
    }

    /// <summary>先写到旁边再换上去，写到一半断电也不会坏</summary>
    private void Write(HistoryFile file)
    {
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonConvert.SerializeObject(file, Formatting.Indented), new UTF8Encoding(false));
        File.Move(temporary, path, true);
    }

    private sealed class HistoryFile
    {
        /// <summary>最近一次是哪个账号</summary>
        [JsonProperty("last")]
        public string? Last { get; set; }

        /// <summary>账号 → 路线 → 跑完的时刻（UTC）</summary>
        [JsonProperty("accounts")]
        public Dictionary<string, Dictionary<string, string>>? Accounts { get; set; }
    }
}
