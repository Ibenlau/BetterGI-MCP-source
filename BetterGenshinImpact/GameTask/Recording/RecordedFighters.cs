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
using BetterGenshinImpact.GameTask.AutoFight.Script;
using BetterGenshinImpact.GameTask.Common;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.GameTask.Recording;

/// <summary>
/// 回放录制的路线时，打怪只让录制时出手的角色上。打法取自用户自己的战斗策略里这几个角色的行，
/// 循环和判断打没打完仍由自动战斗负责。没有在回放录制的脚本时什么都不改
/// </summary>
internal static class RecordedFighters
{
    private static readonly AsyncLocal<Replay?> Replays = new();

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
        FightAsync(path, fight, ReadPartyAsync, TaskControl.Logger, cancellationToken);

    /// <summary>同上，认队伍和日志由调用方给，不启动主程序就能测试</summary>
    internal static async Task FightAsync(string path, Func<string, Task> fight, Func<CancellationToken, Task<IReadOnlyList<string>?>> readParty,
        ILogger logger, CancellationToken cancellationToken) =>
        await fight(await ChooseStrategyAsync(path, readParty, logger, cancellationToken));

    /// <summary>队里有谁，认不出时为 null</summary>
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
        internal string GetStrategyFile() => Path.Combine(_folder ??= Directory.CreateTempSubdirectory("BetterGI-fight-").FullName, "录制时的打法.txt");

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
