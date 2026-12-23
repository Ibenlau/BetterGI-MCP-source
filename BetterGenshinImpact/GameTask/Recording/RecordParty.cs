using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.AutoFight;
using BetterGenshinImpact.GameTask.AutoFight.Model;
using BetterGenshinImpact.GameTask.Model.Area;
using Newtonsoft.Json;

namespace BetterGenshinImpact.GameTask.Recording;

/// <summary>
/// 认出队伍里是谁、什么体型。体型不同，攀爬、滑翔和过窄处的表现也不同
/// </summary>
internal static class RecordParty
{
    /// <summary>角色名对应的体型。数据来自 genshin-db（MIT），出新角色后要补</summary>
    private static readonly Lazy<IReadOnlyDictionary<string, string>> Bodies = new(() =>
        JsonConvert.DeserializeObject<Dictionary<string, string[]>>(File.ReadAllText(Global.Absolute(@"GameTask\Recording\Assets\avatar_body.json")))!
            .SelectMany(x => x.Value.Select(name => (name, body: x.Key)))
            .ToDictionary(x => x.name, x => x.body));

    /// <summary>只看画面，认不出时返回空列表</summary>
    internal static IReadOnlyList<RecordedCharacter> Read(ImageRegion region)
    {
        // 用全新的配置，不受用户手填的队伍影响
        using var scenes = new CombatScenes();
        return scenes.InitializeTeamSilent(region, new AutoFightConfig()).GetAvatars()
            .Select((x, i) => new RecordedCharacter(i + 1, x.Name, Bodies.Value.GetValueOrDefault(x.Name)))
            .ToList();
    }
}
