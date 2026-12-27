using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using BetterGenshinImpact.GameTask.Observation;

namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>
/// 拦下会消耗资源或影响账号的点击，交给用户自己点。宁可多拦，不可漏拦。
/// 每一档拦哪些见 <see cref="AiAccessLevel"/>，完全访问也守着充值、抽卡、账号、销毁这条底线
/// </summary>
internal static class ClickSafety
{
    /// <summary>三档都拒绝的词，“完全访问”只查这些。出现在点击处、标题或确认框里就拒绝</summary>
    private static readonly string[] HardFloorWords = [.. ClickSafetyWords.HardFloorCjk, .. ClickSafetyWords.HardFloorLatin];

    /// <summary>“限制”这一档拒绝的词</summary>
    private static readonly string[] BlockedWords =
    [
        .. HardFloorWords, .. ClickSafetyWords.BlockedCjk, .. ClickSafetyWords.BlockedLatin, .. ClickSafetyWords.ScarceMaterials
    ];

    /// <summary>“部分访问”这一档拒绝的词：去掉日常消耗，换成其中用一个少一个的树脂</summary>
    private static readonly string[] PartialBlockedWords =
    [
        .. BlockedWords.Except(ClickSafetyWords.DailyCjk).Except(ClickSafetyWords.DailyLatin), .. ClickSafetyWords.ScarceResin
    ];

    /// <summary>按下去就会生效的按钮，它们自己不说明后果，要看整个界面</summary>
    private static readonly string[] ConfirmWords = [.. ClickSafetyWords.ConfirmCjk, .. ClickSafetyWords.ConfirmLatin];

    /// <summary>背包里使用道具的按钮，选中的是树脂时也算消耗。只看树脂，普通道具的说明里常有“合成”“强化”</summary>
    private static readonly string[] UseWords = ["使用", "使う", "use", "utiliser", "usa"];

    private static readonly string[] ResinWords = ["树脂", "樹脂", "resin", "resine", "resines", "resina"];

    /// <summary>
    /// 提交任务道具的界面里，道具说明中仍然要拦的词：底线、稀缺材料和树脂。
    /// 说明里常写着“可用于合成”“商店兑换”，点“确认”并不会做这些事
    /// </summary>
    private static readonly string[] ItemDetailWords =
        [.. HardFloorWords, .. ClickSafetyWords.ScarceMaterials, .. ClickSafetyWords.ScarceResin, .. ResinWords];

    /// <summary>说明至少有这么多字，标题和按钮没有这么长</summary>
    private const int MinDescriptionLength = 12;

    /// <summary>同一行里连起来的两段之间用制表符，上下两行之间用换行，和一段文字里本来就有的空格分开</summary>
    private const char RowJoint = '\t', LineJoint = '\n';

    /// <summary>最多把这么多行连成一句。窄的地方一个词会折成三行，例如“Pierre de / la / fatalité”</summary>
    private const int MaxJoinedLines = 3;

    /// <summary>“拥有的摩拉/需要的摩拉”，例如 13451246/120000，先去掉千分位。前面可能还有材料的数量，所以一段文字里不止一组</summary>
    private static readonly Regex MoraCost = new(@"(?<!\d)(\d{4,18})\s*/\s*(?=(\d{4,18})(?!\d))", RegexOptions.Compiled);

    /// <summary>千分位：有的语言写逗号，有的写点或撇号，后面正好三个数字</summary>
    private static readonly Regex Thousands = new(@"(?<=\d)[^\p{L}\d/\s] ?(?=\d{3}(?!\d))", RegexOptions.Compiled);

    /// <summary>写成空格的千分位，前面也不超过三个数字，免得把并排的两个数连成一个。要在去掉别的千分位之后再用</summary>
    private static readonly Regex SpacedThousands = new(@"(?<=(?<!\d)\d{1,3}) (?=\d{3}(?!\d))", RegexOptions.Compiled);

    /// <summary>
    /// 真钱的价格，例如 ¥68、US$0.99、9,99 €、68元、USD 4.99。付款按钮上常常只有它，三档都拦。
    /// “100元素充能”“3円形”这样的不是；¢ 不算，摩拉的图标可能认成它
    /// </summary>
    private static readonly Regex RealPrice = new(
        @"[\p{Sc}-[¢¤]]\s*\d|\d\s*[\p{Sc}-[¢¤]]|\d[ \t]*(?:元(?!\s*[素件能气氣宵])|円(?!\s*[形環盤陣]))"
        + @"|(?<![A-Za-z])(?:USD|EUR|GBP|JPY|CNY|RMB|HKD|TWD|KRW|RUB)[ \t]*\d|\d[ \t]*(?:USD|EUR|GBP|JPY|CNY|RMB|HKD|TWD|KRW|RUB|[Ee]uros?)(?![A-Za-z])",
        RegexOptions.Compiled);

    /// <summary>一直显示在画面上的 UID 和网络延迟，以及别的只有数字的，都说明不了界面出来了没有。UID 的 I 常被认成 l 或 1</summary>
    private static readonly Regex AlwaysShown = new(@"^\W*(?:U[IL1|]D|(?:\d[\d\W]*)?(?:ms|fps)?\W*$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>“部分访问”放开日常的摩拉，确认框里一次要花的超过这个数仍然拦</summary>
    private const int PartialMoraLimit = 100000;

    /// <summary>一个字都没认出来时，隔这么久再认一次。界面淡入比它快</summary>
    private static readonly TimeSpan RereadDelay = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// 是不是真的在操控角色。弹窗刚出来时主界面的图标还在，会被认成大世界，但这时光标已经出现了，
    /// 左键和 F、空格这些键都会落在弹窗上，要当成在菜单里
    /// </summary>
    internal static bool IsPlaying(IActionGame game, FrameState state) => state.Scene.IsPlaying() && !game.IsCursorVisible();

    /// <summary>点击涉及消耗资源或影响账号的内容时拒绝</summary>
    internal static async Task EnsureAllowedAsync(IActionGame game, int x, int y, ActionGuard guard)
    {
        // 只读一次：查到一半用户换了档，也按同一档查完
        var level = game.Access;
        if (FindBlockedWord(await ReadTextsAsync(game, guard).ConfigureAwait(false), x, y, level) is { } word)
        {
            throw new GameActionRejectedException("needs_user", $"这里涉及“{word}”，可能消耗资源或影响账号，动作没有执行。请让用户自己点。");
        }
    }

    /// <summary>
    /// 菜单里的按钮常绑着 F、R 等键，例如角色页的“强化”，按键和点它一样。
    /// 不知道按键对应哪个按钮，所以整个界面有消耗类文字就拒绝，改用点击时再看具体位置
    /// </summary>
    internal static async Task EnsureKeyAllowedAsync(IActionGame game, ActionGuard guard)
    {
        var level = game.Access;
        var texts = JoinRows(await ReadTextsAsync(game, guard).ConfigureAwait(false));
        var blocked = FindWord(texts, GetBlockedWords(level))
                      // F、空格也能按下确认框里的按钮
                      ?? (HasConfirmButton(texts) ? FindBlockedMora(texts, level) : null);
        if (blocked is { } word)
        {
            throw new GameActionRejectedException("needs_user", $"这个界面上有“{word}”，按键可能正好触发它，动作没有执行。要点别的按钮请用 click_ui，要关掉界面请用 back；确实要做这件事，请让用户自己来。");
        }
    }

    /// <summary>
    /// 读画面上的文字。游戏界面总有字，只有 UID、延迟这类一直显示的，或一个都没有，说明还在淡入，或没认出来，不能当成没有危险。
    /// 再认一次还是只有它们的，是本来就没有字的界面，照常做
    /// </summary>
    private static async Task<IReadOnlyList<ScreenText>> ReadTextsAsync(IActionGame game, ActionGuard guard)
    {
        var texts = game.ReadTexts();
        if (texts.All(t => IsAlwaysShown(t.Text)))
        {
            await guard.DelayAsync(RereadDelay).ConfigureAwait(false);
            texts = game.ReadTexts();
        }

        return texts.Count > 0
            ? texts
            : throw new GameActionRejectedException("unreadable", "画面上一个字都没认出来，看不出会不会消耗资源，动作没有执行。可能在过场或切换界面，等画面稳定后重新截图再试。");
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
    /// <param name="screen">画面上的全部文字</param>
    /// <param name="x">点击处，0–1000</param>
    /// <param name="y">点击处，0–1000</param>
    /// <param name="level">按哪一档检查</param>
    /// <returns>命中的词，可以点击时为 null</returns>
    internal static string? FindBlockedWord(IReadOnlyList<ScreenText> screen, int x, int y, AiAccessLevel level = AiAccessLevel.Restricted)
    {
        var texts = JoinRows(screen);
        // 点在文字上就只看这段文字，否则会被上下相邻的选项牵连。价格、数量说明不了后果，当作空白处
        var near = texts.Where(t => x >= t.Left - 10 && x <= t.Right + 10 && y >= t.Top - 5 && y <= t.Bottom + 5
                                    && IsLabel(t.Text)).ToList();
        if (near.Count == 0)
        {
            // 点的是图标或按钮的空白处。图标的名称通常写在图标下方，派蒙菜单的格子从顶边到名称约 85
            near = texts.Where(t => x >= t.Left - 30 && x <= t.Right + 30 && y >= t.Top - 90 && y <= t.Bottom + 25)
                .Concat(FindInSameButton(texts, x, y)).ToList();
        }

        // 名称折成几行时（例如法语“Boutique / milliastrale”），点在哪一行都算整个名称。相邻选项之间隔得远，不受牵连
        for (var i = 1; i < MaxJoinedLines; i++)
        {
            near.AddRange(texts.Where(t => !near.Contains(t) && near.Any(n => IsSameLabel(n, t))).ToList());
        }

        var isConfirming = HasConfirmButton(near);
        var related = isConfirming
            ? texts
            : near.Concat(texts.Where(IsInTitle)).ToList();
        var words = GetBlockedWords(level);
        var details = isConfirming ? FindItemDetails(texts, words) : [];
        return FindWord(related.Except(details).ToList(), words)
               ?? (details.Count > 0 ? FindWord(related, words.Intersect(ItemDetailWords).ToList()) : null)
               ?? (isConfirming ? FindBlockedMora(texts, level) : null)
               ?? (level != AiAccessLevel.Full && near.Any(t => ScreenWords.IsButton(t.Text, UseWords) && !(level == AiAccessLevel.Partial && IsUsingDailyResin(texts, t)))
                   ? texts.Select(t => ScreenWords.Find(t.Text, ResinWords)).FirstOrDefault(word => word is not null)
                   : null);
    }

    private static string[] GetBlockedWords(AiAccessLevel level) => level switch
    {
        AiAccessLevel.Full => HardFloorWords,
        AiAccessLevel.Partial => PartialBlockedWords,
        _ => BlockedWords
    };

    /// <summary>有没有确认类按钮。名称可能折成两行，例如法语“Confirmer la / sélection”</summary>
    private static bool HasConfirmButton(IReadOnlyList<ScreenText> texts) =>
        texts.Select(t => t.Text).Concat(JoinLines(texts)).Any(text => ScreenWords.IsButton(text, ConfirmWords));

    /// <summary>
    /// 在几段文字里找词，真钱的价格也算。词可能正好折在两三行里，例如“Cristaux / primaires”“创世 / 结晶”，所以上下相连的几行再连起来找一次
    /// </summary>
    private static string? FindWord(IReadOnlyList<ScreenText> texts, IReadOnlyList<string> words)
    {
        var lines = texts.Select(t => t.Text).Concat(JoinLines(texts)).ToList();
        return lines.Any(IsRealPrice) ? "真钱价格" : lines.Select(text => ScreenWords.Find(text, words)).FirstOrDefault(word => word is not null);
    }

    /// <summary>
    /// 同一行里紧挨着的几段再连成一段，加在后面。识字会把一行切成几块，例如“¥ / 68”“创世 / 结晶”“13,451,246 / /120,000”
    /// </summary>
    private static IReadOnlyList<ScreenText> JoinRows(IReadOnlyList<ScreenText> texts)
    {
        List<ScreenText> joined = [.. texts];
        foreach (var first in texts.Where(t => !texts.Any(left => IsNextInRow(left, t))))
        {
            var (row, last) = (first, first);
            while (texts.Where(t => IsNextInRow(last, t)).OrderBy(t => t.Left).Take(1).ToList() is [var next])
            {
                row = new ScreenText($"{row.Text}{RowJoint}{next.Text}", row.Left, Math.Min(row.Top, next.Top), next.Right, Math.Max(row.Bottom, next.Bottom));
                last = next;
            }

            if (last != first)
            {
                joined.Add(row);
            }
        }

        return joined;
    }

    /// <summary>
    /// 是不是同一行里紧挨着的下一段：高低差不多，间隔不到一个字宽。并排的按钮和页签隔得更远。
    /// 横竖都是 0–1000，画面是 16:9，所以一个字的宽度是高度的 9/16
    /// </summary>
    private static bool IsNextInRow(ScreenText left, ScreenText right)
    {
        var height = Math.Min(left.Bottom - left.Top, right.Bottom - right.Top);
        return right.Left > left.Left && right.Right > left.Right && (right.Left - left.Right) * 16 < height * 9
               && (Math.Min(left.Bottom, right.Bottom) - Math.Max(left.Top, right.Top)) * 2 > height;
    }

    /// <summary>把上下相连的几行连成一句，从两行到 <see cref="MaxJoinedLines"/> 行都给出来</summary>
    private static IEnumerable<string> JoinLines(IReadOnlyList<ScreenText> texts)
    {
        return texts.SelectMany(t => Follow(t, t.Text, 1));

        IEnumerable<string> Follow(ScreenText line, string text, int count)
        {
            foreach (var next in count < MaxJoinedLines ? texts.Where(t => IsNextLine(line, t)) : [])
            {
                var longer = $"{text}{LineJoint}{next.Text}";
                yield return longer;
                foreach (var more in Follow(next, longer, count + 1))
                {
                    yield return more;
                }
            }
        }
    }

    /// <summary>是不是同一段文字的下一行：左右有重叠，间隔不到一行高。上下相邻的页签和选项隔得更远</summary>
    private static bool IsNextLine(ScreenText upper, ScreenText lower) =>
        upper.Left < lower.Right && lower.Left < upper.Right
                                 && lower.Top >= (upper.Top + upper.Bottom) / 2 && lower.Top - upper.Bottom < upper.Bottom - upper.Top;

    /// <summary>
    /// 提交任务道具的界面里，哪些文字是道具的说明和类型，例如“可用于合成……”“角色与武器培养素材”。只在点确认类按钮时用。
    /// 要有“提交”或“交付”的按钮才算；标题区、短的文字和问要不要消耗的句子都不算，照常拦
    /// </summary>
    private static IReadOnlyList<ScreenText> FindItemDetails(IReadOnlyList<ScreenText> texts, IReadOnlyList<string> words)
    {
        return texts.Any(t => !IsInTitle(t) && ClickSafetyWords.Deliver.Any(name => ScreenWords.IsExactly(t.Text, name))) ? texts.Where(IsDetail).ToList() : [];

        bool IsDetail(ScreenText text)
        {
            // 单独写着“强化”的是按钮，不是说明
            if (IsInTitle(text) || ScreenWords.IsButton(text.Text, words))
            {
                return false;
            }

            // 整段一起看，免得只看到提示句折下来的后半句
            List<ScreenText> paragraph = [text];
            for (var i = 0; i < paragraph.Count; i++)
            {
                var line = paragraph[i];
                paragraph.AddRange(texts.Where(t => !paragraph.Contains(t) && (IsNextLine(line, t) || IsNextLine(t, line))).ToList());
            }

            return (paragraph.Sum(t => ScreenWords.Compact(t.Text).Length) >= MinDescriptionLength
                    || ScreenWords.Compact(text.Text).EndsWith(ClickSafetyWords.MaterialType))
                   && !paragraph.Any(t => t.Text.Contains('?') || t.Text.Contains('？') || ScreenWords.Find(t.Text, ClickSafetyWords.Prompt) is not null);
        }
    }

    /// <summary>左上角，界面的标题在这里</summary>
    private static bool IsInTitle(ScreenText text) => text is { Left: < 300, Bottom: < 110 };

    private static bool IsRealPrice(string text) => RealPrice.IsMatch(text.Normalize(NormalizationForm.FormKC));

    /// <summary>能不能说明点的是什么。数量、游戏里的价格和图标认成的单个字不能，真钱的价格、只有一个字的按钮能</summary>
    private static bool IsLabel(string text) =>
        text.Count(char.IsLetter) > 1 || ScreenWords.IsButton(text, ClickSafetyWords.OneCharButtons) || IsRealPrice(text);

    private static bool IsAlwaysShown(string text) => AlwaysShown.IsMatch(text.Normalize(NormalizationForm.FormKC)) && !IsRealPrice(text);

    /// <summary>天赋升级和突破都要摩拉，“部分访问”放开它们就要放开小额的摩拉</summary>
    private static string? FindBlockedMora(IReadOnlyList<ScreenText> texts, AiAccessLevel level) => level switch
    {
        AiAccessLevel.Full => null,
        AiAccessLevel.Partial => GetMoraCost(texts) > PartialMoraLimit ? "超过 10 万摩拉" : null,
        _ => GetMoraCost(texts) > 0 ? "摩拉" : null
    };

    /// <summary>屏幕底部正中的血条，满血时两个数一样大</summary>
    private static bool IsHealthBar(ScreenText text) => text is { Left: > 420, Right: < 580, Top: > 905, Bottom: < 965 };

    /// <summary>
    /// 领秘境、地脉奖励时，每种树脂占一行，名称和“使用”在同一行。看这一行写的是不是原粹树脂或浓缩树脂；
    /// 同一行没有名称的，例如在背包里使用，说明不了用的是哪种，仍然要拦
    /// </summary>
    private static bool IsUsingDailyResin(IReadOnlyList<ScreenText> texts, ScreenText button)
    {
        var row = texts.Where(t => t.Top < button.Bottom && button.Top < t.Bottom).ToList();
        return row.Any(t => ScreenWords.Find(t.Text, ClickSafetyWords.DailyResin) is not null)
               && row.All(t => ScreenWords.Find(t.Text, ClickSafetyWords.ScarceResin) is null);
    }

    private static bool IsSameLabel(ScreenText a, ScreenText b) =>
        a.Left < b.Right && b.Left < a.Right && b.Top - a.Bottom <= 8 && a.Top - b.Bottom <= 8;

    /// <summary>
    /// 升级确认框有的语言不写后果，只列出材料和摩拉，所以看数字，取需要得最多的一组。
    /// 血量也是这种写法，但当前值不会超过上限；摩拉不够时按钮本来就点不动
    /// </summary>
    /// <returns>需要的摩拉，没有这种写法时为 0</returns>
    private static long GetMoraCost(IReadOnlyList<ScreenText> texts)
    {
        var others = texts.Where(t => !IsHealthBar(t)).ToList();
        return texts.Where(IsHealthBar).Select(t => GetMoraCost(t.Text, false))
            .Concat(others.Select(t => t.Text).Concat(JoinLines(others)).Select(text => GetMoraCost(text, true)))
            .DefaultIfEmpty().Max();
    }

    /// <param name="text">一段文字</param>
    /// <param name="canBeEqual">
    /// 拥有的和需要的一样多时算不算。吃药时会列出每个角色的血量，满血的也是两个一样的数，但很少正好是整百，摩拉的花费多是整百
    /// </param>
    private static long GetMoraCost(string text, bool canBeEqual) =>
        MoraCost.Matches(SpacedThousands.Replace(Thousands.Replace(text.Normalize(NormalizationForm.FormKC), string.Empty), string.Empty))
            .Select(x => (Own: long.Parse(x.Groups[1].Value), Cost: long.Parse(x.Groups[2].Value)))
            .Where(x => x.Own > x.Cost || (canBeEqual && x.Own == x.Cost && x.Cost % 100 == 0))
            .Select(x => x.Cost).DefaultIfEmpty().Max();

    /// <summary>
    /// 祈愿这类按钮很宽，文字只占中间一小块，点在两头时要往旁边找文字。
    /// 只取离得最近的，免得并排的按钮互相牵连。游戏里的价格、右下角的 UID 和网络延迟说明不了按钮是什么，不参加比较
    /// </summary>
    private static IEnumerable<ScreenText> FindInSameButton(IReadOnlyList<ScreenText> texts, int x, int y)
    {
        int Distance(ScreenText t) => x < t.Left ? t.Left - x : x > t.Right ? x - t.Right : 0;
        var row = texts.Where(t => y >= t.Top - 20 && y <= t.Bottom + 40 && Distance(t) <= 120
                                   && IsLabel(t.Text) && !IsAlwaysShown(t.Text)).ToList();
        return row.Count == 0 ? [] : row.Where(t => Distance(t) <= row.Min(Distance) + 15);
    }
}
