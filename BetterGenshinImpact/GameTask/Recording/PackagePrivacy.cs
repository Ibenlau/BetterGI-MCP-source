using System.Text.RegularExpressions;

namespace BetterGenshinImpact.GameTask.Recording;

/// <summary>
/// 一段文字里有没有能认出人、账号或这台电脑的内容。宁可多拦，但坐标不能误伤：小数部分也常有 9 位以上数字，不是 UID
/// </summary>
internal static partial class PackagePrivacy
{
    /// <summary>查到的第一处，没有时为 null</summary>
    internal static (PackageIssueKind Kind, string Problem)? Find(string text)
    {
        return AbsolutePath().IsMatch(text) ? (PackageIssueKind.LocalPath, "写着这台电脑上的路径")
            : ParentPath().IsMatch(text) ? (PackageIssueKind.Traversal, "写着指到脚本包外面的路径")
            : Secret().IsMatch(text) ? (PackageIssueKind.Personal, "像是密钥或登录凭据")
            : Email().IsMatch(text) ? (PackageIssueKind.Personal, "像是邮箱")
            : Phone().IsMatch(text) ? (PackageIssueKind.Personal, "像是手机号")
            : LabeledAccount().IsMatch(text) || Uid().IsMatch(text) ? (PackageIssueKind.Personal, "像是 UID 或账号")
            : null;
    }

    /// <summary>名称就说明里面是账号信息的，填了什么都不行</summary>
    internal static bool IsAccountProperty(string name) => AccountProperty().IsMatch(name);

    /// <summary>盘符、网络共享、file 网址，以及 Windows、macOS、Linux 的用户目录</summary>
    [GeneratedRegex(@"(?<![A-Za-z])[A-Z]:[\\/]|(?<!\\)\\\\[^\\/\s]+[\\/]|file:/|(?:^|[\\/\s""'])(?:Users|home)[\\/]+[^\\/\s]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AbsolutePath();

    [GeneratedRegex(@"(?:^|[\\/])\.\.(?:[\\/]|$)")]
    private static partial Regex ParentPath();

    [GeneratedRegex(@"-----BEGIN [A-Z ]*PRIVATE KEY-----|\b(?:gh[pousr]_|github_pat_|sk-)[\w-]{20,}|\beyJ[\w-]{10,}\.[\w-]{10,}|\b\w*(?:token|passwd|password|secret|api_?key|ltuid|ltoken|session_?id|cookie)(?:_v2)?[""']?\s*[=:：]\s*[""']?[^\s""',;&]{4,}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Secret();

    [GeneratedRegex(@"[\w.+-]+@[\w-]+(?:\.[\w-]+)+")]
    private static partial Regex Email();

    /// <summary>11 位手机号，中间可以用空格或短横隔开</summary>
    [GeneratedRegex(@"(?<![\d.])1[3-9]\d[ -]?\d{4}[ -]?\d{4}(?!\d|\.\d)")]
    private static partial Regex Phone();

    /// <summary>写明了是 UID、QQ、微信的，位数少也算</summary>
    [GeneratedRegex(@"uid\D{0,3}\d{6,}|qq\D{0,3}\d{5,11}|(?:微信|wechat)号?\s*[:：]\s*\w", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LabeledAccount();

    [GeneratedRegex(@"(?<![\d.])\d{9,10}(?!\d|\.\d)")]
    private static partial Regex Uid();

    [GeneratedRegex(@"^(?:(?:game_?|role_?|user_?|account_?)?(?:uid|id_?card)|account(?:_?(?:id|name))?|user_?name|role_?id|nick_?name|e?mail|phone|mobile|qq|wechat|cookie|password|token)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AccountProperty();
}
