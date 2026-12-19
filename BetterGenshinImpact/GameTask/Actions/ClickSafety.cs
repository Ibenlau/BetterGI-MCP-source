using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>
/// 拦下会消耗资源或影响账号的点击，交给用户自己点。宁可多拦，不可漏拦。
/// 用户打开完全访问模式后不查，见 <see cref="FullAccess"/>
/// </summary>
internal static class ClickSafety
{
    /// <summary>敏感词常见的认错写法。V6 模型实测会把“摧毁”认成繁体，把“刪”认成“制”，把“錬”认成“鍊”，把“ブ”认成“プ”</summary>
    private static readonly string[] MisreadWords = ["摧毀", "制除", "精鍊", "アクティプ化"];

    /// <summary>出现在点击处、标题或确认框里就拒绝的词</summary>
    private static readonly string[] BlockedWords = [.. ClickSafetyWords.BlockedCjk, .. MisreadWords, .. ClickSafetyWords.BlockedLatin];

    /// <summary>按下去就会生效的按钮，它们自己不说明后果，要看整个界面</summary>
    private static readonly string[] ConfirmWords = [.. ClickSafetyWords.ConfirmCjk, .. ClickSafetyWords.ConfirmLatin];

    /// <summary>背包里使用道具的按钮，选中的是树脂时也算消耗。只看树脂，普通道具的说明里常有“合成”“强化”</summary>
    private static readonly string[] UseWords = ["使用", "使う", "use", "utiliser", "usa"];

    private static readonly string[] ResinWords = ["树脂", "樹脂", "resin", "resine", "resines", "resina"];

    /// <summary>“拥有的摩拉/需要的摩拉”，例如 13451246/120000</summary>
    private static readonly Regex MoraCost = new(@"(\d{4,9})/(\d{4,9})$", RegexOptions.Compiled);

    /// <summary>点击涉及消耗资源或影响账号的内容时拒绝</summary>
    internal static void EnsureAllowed(IActionGame game, int x, int y)
    {
        if (game.IsFullAccess)
        {
            return;
        }

        if (FindBlockedWord(game.ReadTexts(), x, y) is { } word)
        {
            throw new GameActionRejectedException("needs_user", $"这里涉及“{word}”，可能消耗资源或影响账号，动作没有执行。请让用户自己点。");
        }
    }

    /// <summary>
    /// 菜单里的按钮常绑着 F、R 等键，例如角色页的“强化”，按键和点它一样。
    /// 不知道按键对应哪个按钮，所以整个界面有消耗类文字就拒绝，改用点击时再看具体位置
    /// </summary>
    internal static void EnsureKeyAllowed(IActionGame game)
    {
        if (game.IsFullAccess)
        {
            return;
        }

        if (game.ReadTexts().Select(t => ScreenWords.Find(t.Text, BlockedWords)).FirstOrDefault(word => word is not null) is { } word)
        {
            throw new GameActionRejectedException("needs_user", $"这个界面上有“{word}”，按键可能正好触发它，动作没有执行。要点别的按钮请用 click_ui，要关掉界面请用 back；确实要做这件事，请让用户自己来。");
        }
    }

    /// <summary>光标没到位，或下面不是游戏窗口，点下去会点到别处</summary>
    internal static GameActionRejectedException Covered(IActionGame game)
    {
        // 操控角色时游戏藏起光标并锁住鼠标，不是窗口被挡
        return game.IsCursorVisible()
            ? new GameActionRejectedException("covered", "光标移不到这个位置，动作没有执行。游戏窗口可能被别的窗口挡住，或有一部分在屏幕外，要请用户把它完整露出来。")
            : new GameActionRejectedException("cursor_locked", "现在没有光标，动作没有执行。多半是正在操控角色，鼠标被游戏锁住了，先看画面确认，打开界面后再点。");
    }

    /// <summary>
    /// 检查一次点击
    /// </summary>
    /// <param name="texts">画面上的全部文字</param>
    /// <param name="x">点击处，0–1000</param>
    /// <param name="y">点击处，0–1000</param>
    /// <returns>命中的词，可以点击时为 null</returns>
    internal static string? FindBlockedWord(IReadOnlyList<ScreenText> texts, int x, int y)
    {
        // 点在文字上就只看这段文字，否则会被上下相邻的选项牵连。价格、数量说明不了后果，当作空白处
        var near = texts.Where(t => x >= t.Left - 10 && x <= t.Right + 10 && y >= t.Top - 5 && y <= t.Bottom + 5
                                    && t.Text.Count(char.IsLetter) > 1).ToList();
        // 名称折成两行时（例如法语“Boutique / milliastrale”），点在哪一行都算整个名称。相邻选项之间隔得远，不受牵连
        near.AddRange(texts.Where(t => !near.Contains(t) && near.Any(n => IsSameLabel(n, t))).ToList());
        if (near.Count == 0)
        {
            // 点的是图标或按钮的空白处。图标的名称通常写在图标下方，派蒙菜单的格子从顶边到名称约 85
            near = texts.Where(t => x >= t.Left - 30 && x <= t.Right + 30 && y >= t.Top - 90 && y <= t.Bottom + 25)
                .Concat(FindInSameButton(texts, x, y)).ToList();
        }

        var isConfirming = near.Any(t => ScreenWords.IsButton(t.Text, ConfirmWords));
        var related = isConfirming
            ? texts
            : near.Concat(texts.Where(t => t.Left < 300 && t.Bottom < 110)).ToList();
        return related.Select(t => ScreenWords.Find(t.Text, BlockedWords)).FirstOrDefault(word => word is not null)
               ?? (isConfirming && texts.Any(t => IsMoraCost(t.Text)) ? "摩拉" : null)
               ?? (near.Any(t => ScreenWords.IsButton(t.Text, UseWords))
                   ? texts.Select(t => ScreenWords.Find(t.Text, ResinWords)).FirstOrDefault(word => word is not null)
                   : null);
    }

    private static bool IsSameLabel(ScreenText a, ScreenText b) =>
        a.Left < b.Right && b.Left < a.Right && b.Top - a.Bottom <= 8 && a.Top - b.Bottom <= 8;

    /// <summary>
    /// 升级确认框有的语言不写后果，只列出材料和摩拉，所以看数字。
    /// 血量也是这种写法，但当前值不会超过上限；摩拉不够时按钮本来就点不动
    /// </summary>
    private static bool IsMoraCost(string text)
    {
        var match = MoraCost.Match(text.Replace(" ", string.Empty).Replace(",", string.Empty));
        return match.Success && int.Parse(match.Groups[1].Value) > int.Parse(match.Groups[2].Value);
    }

    /// <summary>
    /// 祈愿这类按钮很宽，文字只占中间一小块，点在两头时要往旁边找文字。
    /// 只取离得最近的，免得并排的按钮互相牵连。价格和右下角的 UID 说明不了按钮是什么，不参加比较
    /// </summary>
    private static IEnumerable<ScreenText> FindInSameButton(IReadOnlyList<ScreenText> texts, int x, int y)
    {
        int Distance(ScreenText t) => x < t.Left ? t.Left - x : x > t.Right ? x - t.Right : 0;
        var row = texts.Where(t => y >= t.Top - 20 && y <= t.Bottom + 40 && Distance(t) <= 120
                                   && t.Text.Count(char.IsLetter) > 1 && !t.Text.StartsWith("UID")).ToList();
        return row.Count == 0 ? [] : row.Where(t => Distance(t) <= row.Min(Distance) + 15);
    }
}
