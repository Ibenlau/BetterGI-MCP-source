using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.AutoFight;
using BetterGenshinImpact.GameTask.AutoFight.Config;
using BetterGenshinImpact.GameTask.AutoFight.Model;
using BetterGenshinImpact.GameTask.AutoFight.Script;
using BetterGenshinImpact.GameTask.Common;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;

namespace BetterGenshinImpact.GameTask.Recording;

/// <summary>
/// 回放录制的路线时，打怪只让录制时出手的角色上。打法取自用户自己的战斗策略里这几个角色的行，
/// 循环和判断打没打完仍由自动战斗负责。没有在回放录制的脚本时，只管一件事：
/// 用户的策略里一个队里的角色都没写到，AI 的 fight 就用最简单的打法，不然官方一下都不打
/// </summary>
internal static class RecordedFighters
{
    private static readonly AsyncLocal<Replay?> Replays = new();

    /// <summary>官方在策略里一个队里的角色都找不到时，报的就是这一句（CombatScriptBag）</summary>
    internal const string NoMatch = "未匹配到任何战斗脚本";

    /// <summary>当前流程里的战斗只用这些角色，为空时不限</summary>
    internal static IReadOnlyList<string>? Current => Replays.Value?.Fighters;

    /// <summary>从现在起，当前流程里的战斗只用这些角色。放开后不再限制，换出来的策略文件也一起删掉</summary>
    /// <param name="fighters">录制时出手的角色，为空时不限</param>
    internal static IDisposable Use(IReadOnlyList<string>? fighters) => Replays.Value = new Replay(fighters);

    /// <summary>换成只有这几个角色的策略。他们都不在队里时保持原样</summary>
    internal static async Task ApplyAsync(AutoFightParam param, CancellationToken cancellationToken) =>
        param.CombatStrategyPath = await ChooseStrategyAsync(param.CombatStrategyPath, ReadPartyAsync, TaskControl.Logger, cancellationToken);

    /// <summary>打一场，策略换成只有这几个角色的</summary>
    /// <param name="path">用户选的策略</param>
    /// <param name="fight">按给它的策略打</param>
    /// <param name="cancellationToken">取消令牌</param>
    internal static Task FightAsync(string path, Func<string, Task> fight, CancellationToken cancellationToken) =>
        FightAsync(path, fight, ReadTeam, TaskControl.Logger, cancellationToken);

    /// <summary>同上，认队伍（认不出时抛异常）和日志由调用方给，不启动主程序就能测试</summary>
    internal static async Task FightAsync(string path, Func<string, Task> fight, Func<IReadOnlyList<string>> readTeam,
        ILogger logger, CancellationToken cancellationToken)
    {
        var strategy = await ChooseStrategyAsync(path, _ => Task.FromResult(TryRead(readTeam)), logger, cancellationToken);
        try
        {
            if (!IsForOthers(strategy, readTeam))
            {
                await fight(strategy);
                return;
            }
        }
        catch (Exception exception) when (exception.Message == NoMatch && !cancellationToken.IsCancellationRequested)
        {
            // 还没出过手，往下换一种打法
        }

        // 剧情里的试用角色常这样。给队里每个人配上最简单的打法。没认出来的统一叫“未知角色”，在策略里要写成“未知”
        var team = readTeam().Select(x => x == "未知角色" ? "未知" : x).Distinct().ToList();
        logger.LogWarning("战斗策略里没有写到现在的队伍，用最简单的打法：{Names}", string.Join("、", team));
        using var simple = new Replay(null);
        var file = simple.GetStrategyFile("最简单的打法");
        await File.WriteAllTextAsync(file, BuildStrategy([], team), new UTF8Encoding(false), cancellationToken);
        await fight(file);
    }

    /// <summary>json 策略里一个队里的角色都没写到时，官方不报错，一下都不打就当打完了，所以自己先看</summary>
    private static bool IsForOthers(string path, Func<IReadOnlyList<string>> readTeam)
    {
        if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        try
        {
            var names = JsonConvert.DeserializeObject<JsonCombatStrategy>(File.ReadAllText(path))?.Actions?.Select(x => x.Character).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return names is { Count: > 0 } && !names.Any(string.IsNullOrEmpty) && !readTeam().Any(names.Contains);
        }
        catch (JsonException)
        {
            // 写坏了的交给官方，它会说清哪里不对
            return false;
        }
    }

    private static IReadOnlyList<string>? TryRead(Func<IReadOnlyList<string>> readTeam)
    {
        try
        {
            return readTeam();
        }
        catch (Exception)
        {
            // 认不出就按原来的策略打，战斗自己还会再认
            return null;
        }
    }

    /// <summary>
    /// 队里有谁，和战斗自己认队伍的方法一样，认不出会抛异常。
    /// 不用 <see cref="ReadPartyAsync"/>：它会先“返回主界面”，在秘境里会一直按 Esc，看到退出门就点
    /// </summary>
    private static IReadOnlyList<string> ReadTeam()
    {
        using var scenes = CombatScenes.GetCombatScenesWithRetry();
        return scenes.GetAvatars().Select(x => x.Name).ToList();
    }

    /// <summary>队里有谁，认不出时为 null。只给路线里的战斗用：路线走到这里，队伍早就认过了</summary>
    private static async Task<IReadOnlyList<string>?> ReadPartyAsync(CancellationToken cancellationToken) =>
        (await RunnerContext.Instance.GetCombatScenes(cancellationToken))?.GetAvatars().Select(x => x.Name).ToList();

    private static async Task<string> ChooseStrategyAsync(string path, Func<CancellationToken, Task<IReadOnlyList<string>?>> readParty,
        ILogger logger, CancellationToken cancellationToken)
    {
        if (Replays.Value is not { Fighters: { Count: > 0 } wanted } replay || await readParty(cancellationToken) is not { } party)
        {
            return path;
        }

        var fighters = wanted.Where(party.Contains).ToList();
        if (fighters.Count == 0)
        {
            logger.LogInformation("录制时打怪的角色不在队里，按原来的战斗策略打");
            return path;
        }

        var file = replay.GetStrategyFile();
        await File.WriteAllTextAsync(file, BuildStrategy(ReadLines(path, party), fighters), new UTF8Encoding(false), cancellationToken);
        logger.LogInformation("按录制时的打法，只用：{Names}", string.Join("、", fighters));
        return file;
    }

    /// <summary>用户选的策略。选的是文件夹、json 或自动连招时，从自带的策略里挑最配这支队伍的</summary>
    private static string[] ReadLines(string path, IReadOnlyCollection<string> party)
    {
        if (!path.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
        {
            try
            {
                path = CombatScriptParser.ReadAndParse(Global.Absolute(@"User\AutoFight\")).SelectCombatScript(party).Script.Path;
            }
            catch (Exception)
            {
                // 一个都没有，用最简单的打法
                return [];
            }
        }

        return File.ReadAllLines(path);
    }

    /// <summary>只留这几个角色的行，顺序不变。策略里没写到的角色就放元素战技加普通攻击</summary>
    internal static string BuildStrategy(IEnumerable<string> lines, IReadOnlyList<string> fighters)
    {
        var kept = lines.Select(x => (Line: x.Trim(), Name: GetName(x.Trim()))).Where(x => x.Name is not null && fighters.Contains(x.Name)).ToList();
        var missing = fighters.Where(x => kept.All(k => k.Name != x)).Select(x => $"{x} e, attack(3), check");
        return string.Join('\n', kept.Select(x => x.Line).Concat(missing));
    }

    private static string? GetName(string line)
    {
        var end = line.IndexOf(' ');
        if (end <= 0 || line.StartsWith("//", StringComparison.Ordinal) || line.StartsWith('#'))
        {
            return null;
        }

        try
        {
            return DefaultAutoFightConfig.AvatarAliasToStandardName(line[..end]);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>回放的一段。策略放在它自己的临时文件夹里，桌面分身和主程序同时回放也不会互相覆盖</summary>
    private sealed class Replay(IReadOnlyList<string>? fighters) : IDisposable
    {
        private string? _folder;

        /// <summary>放开后为 null：流程里另外起的、还没停下来的，拿着的是同一份，也跟着不限了</summary>
        internal IReadOnlyList<string>? Fighters { get; private set; } = fighters;

        /// <summary>文件名会显示在日志里</summary>
        internal string GetStrategyFile(string name = "录制时的打法") =>
            Path.Combine(_folder ??= Directory.CreateTempSubdirectory("BetterGI-fight-").FullName, name + ".txt");

        public void Dispose()
        {
            Fighters = null;
            if (_folder is null)
            {
                return;
            }

            try
            {
                Directory.Delete(_folder, true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // 只有几行字，留在系统的临时文件夹里也不碍事
            }
        }
    }
}
