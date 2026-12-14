namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>
/// 派蒙菜单时钟页上的文字，各语言放在一起。只作辅助，认时钟页主要靠画面中间的两个时间。
/// 中文、日文去掉空格和标点；英文、法文、意大利文的写法与 <see cref="ClickSafetyWords.BlockedLatin"/> 相同
/// </summary>
internal static class ClockWords
{
    /// <summary>
    /// 表盘中间两个时间的标题：“当前时间”和“调整到”。看到一个就当成时钟页，接着会去点确认，
    /// 所以不收别处也常见的写法：日文的“調整”、英文的 “Wait Until”、法文的 “Attendre jusqu'à”
    /// </summary>
    internal static readonly string[] Titles =
    [
        // zh-Hans
        "当前时间", "调整到",
        // zh-Hant
        "目前時間", "調整到",
        // ja
        "現在時刻",
        // en
        "current time",
        // fr
        "heure actuelle",
        // it
        "ora attuale", "attendi fino alle ore"
    ];

    /// <summary>今日</summary>
    internal static readonly string[] Today =
    [
        // zh-Hans，繁中相同
        "今日",
        // ja
        "本日",
        // en、fr、it
        "today", "aujourd hui", "oggi"
    ];

    /// <summary>次日</summary>
    internal static readonly string[] NextDay =
    [
        // zh-Hans，繁中相同
        "次日",
        // ja
        "翌日",
        // en、fr、it
        "tomorrow", "demain", "domani"
    ];

    /// <summary>离要调的时间不到 30 分钟、游戏不让调时的提示，取其中固定不变的一小段</summary>
    internal static readonly string[] TooClose =
    [
        // zh-Hans
        "30分钟",
        // zh-Hant
        "30分鐘",
        // ja
        "30分未満",
        // en
        "30 mins",
        // fr、it
        "30 min"
    ];
}
