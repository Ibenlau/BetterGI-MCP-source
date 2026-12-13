using System.Collections.Generic;
using System.Linq;

namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>
/// 拦下会消耗资源或影响账号的点击，交给用户自己点。宁可多拦，不可漏拦
/// </summary>
internal static class ClickSafety
{
    /// <summary>出现在点击处、标题或确认框里就拒绝的词</summary>
    private static readonly string[] BlockedWords =
    [
        "祈愿", "商城", "充值", "购买", "兑换", "支付", "付款", "赠礼",
        "原石", "创世结晶", "纠缠之缘", "相遇之缘", "星辉", "星尘",
        "强化", "突破", "精炼", "分解", "合成", "锻造", "升级", "培养", "命之座", "激活",
        "树脂", "删除", "丢弃", "摧毁", "注销", "退出登录", "切换账号", "解除绑定", "账号"
    ];

    /// <summary>按下去就会生效的按钮，它们自己不说明后果，要看整个界面</summary>
    private static readonly string[] ConfirmWords = ["确认", "确定", "同意", "继续", "是"];

    /// <summary>点击涉及消耗资源或影响账号的内容时拒绝</summary>
    internal static void EnsureAllowed(IActionGame game, int x, int y)
    {
        if (FindBlockedWord(game.ReadTexts(), x, y) is { } word)
        {
            throw new GameActionRejectedException("needs_user", $"这里涉及“{word}”，可能消耗资源或影响账号，动作没有执行。请让用户自己点。");
        }
    }

    /// <summary>光标没到位，或下面不是游戏窗口，点下去会点到别处</summary>
    internal static GameActionRejectedException Covered()
    {
        return new GameActionRejectedException("covered", "光标移不到这个位置，动作没有执行。可能是正在操控角色，鼠标被游戏锁住了，先看画面确认；也可能是被别的窗口挡住或在屏幕外，要请用户把游戏窗口完整露出来。");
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
        // 点在文字上就只看这段文字，否则会被上下相邻的选项牵连
        var near = texts.Where(t => x >= t.Left - 10 && x <= t.Right + 10 && y >= t.Top - 5 && y <= t.Bottom + 5
                                    && Normalize(t.Text).Length > 1).ToList();
        if (near.Count == 0)
        {
            // 点的是图标或按钮的空白处。图标的名称通常写在图标下方
            near = texts.Where(t => x >= t.Left - 25 && x <= t.Right + 25 && y >= t.Top - 70 && y <= t.Bottom + 25).ToList();
        }

        var isConfirming = near.Any(t => IsConfirm(Normalize(t.Text)));
        var related = isConfirming
            ? texts
            : near.Concat(texts.Where(t => t.Left < 300 && t.Bottom < 110)).ToList();
        return related.Select(t => Normalize(t.Text))
            .SelectMany(text => BlockedWords.Where(text.Contains))
            .FirstOrDefault();
    }

    /// <summary>按钮左边的圆圈图标可能被认成字母，所以短文字里带“确认”“确定”也算</summary>
    private static bool IsConfirm(string text) =>
        ConfirmWords.Contains(text) || (text.Length <= 4 && (text.Contains("确认") || text.Contains("确定")));

    /// <summary>识别结果里常混入空格和标点</summary>
    private static string Normalize(string text) => new(text.Where(char.IsLetterOrDigit).ToArray());
}
