using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace BetterGenshinImpact.GameTask.Recording;

/// <summary>
/// 一段文字里有没有能认出人、账号或这台电脑的内容。宁可多拦，但坐标不能误伤：小数部分也常有 9 位以上数字，不是 UID。
/// 共享库投稿时服务端还会再查一遍（sensitive.mjs），这里查得到的不能比那边少，不然用户要到投稿才知道
/// </summary>
internal static partial class PackagePrivacy
{
    /// <summary>查到的每一类，没有时为空。同一处可能不止一类，一次都说出来，免得改完一类再查又冒出一类</summary>
    internal static IReadOnlyList<(PackageIssueKind Kind, string Problem)> Find(string text)
    {
        var found = new List<(PackageIssueKind, string)>();
        // 网址里常有 /home/、/users/，不是这台电脑上的
        Add(AbsolutePath().IsMatch(text) || HomePath().IsMatch(WebAddress().Replace(text, " ")), PackageIssueKind.LocalPath, "写着这台电脑上的路径");
        Add(ParentPath().IsMatch(text), PackageIssueKind.Traversal, "写着指到脚本包外面的路径");
        Add(Secret().IsMatch(text), PackageIssueKind.Personal, "像是密钥或登录凭据");
        Add(Email().IsMatch(text), PackageIssueKind.Personal, "像是邮箱");
        Add(Phone().IsMatch(text), PackageIssueKind.Personal, "像是手机号");
        Add(LabeledAccount().IsMatch(text) || Uid().IsMatch(text), PackageIssueKind.Personal, "像是 UID 或账号");
        return found;

        void Add(bool isFound, PackageIssueKind kind, string problem)
        {
            if (isFound)
            {
                found.Add((kind, problem));
            }
        }
    }

    /// <summary>名称就说明里面是账号信息的，填了什么都不行</summary>
    internal static bool IsAccountProperty(string name) => AccountProperty().IsMatch(name);

    /// <summary>盘符、网络共享、file 网址</summary>
    [GeneratedRegex(@"(?<![A-Za-z])[A-Z]:[\\/]|(?<!\\)\\\\[^\\/\s]+[\\/]|file:/", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AbsolutePath();

    /// <summary>Windows、macOS、Linux 的用户目录</summary>
    [GeneratedRegex(@"(?:^|[\\/\s""'])(?:Users|home)[\\/]+[^\\/\s]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HomePath();

    /// <summary>网址只有这些符号，碰到中文或空格就算完，后面紧接着写的路径还要查</summary>
    [GeneratedRegex(@"https?://[A-Za-z0-9._~:/?#\[\]@!$&()*+,;=%-]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WebAddress();

    [GeneratedRegex(@"(?:^|[\\/])\.\.(?:[\\/]|$)")]
    private static partial Regex ParentPath();

    /// <summary>依次是私钥、有固定开头的令牌、JWT、Bearer、网址里的用户名和密码、写成“名称=值”的</summary>
    [GeneratedRegex(@"-----BEGIN [A-Z ]*PRIVATE KEY-----|\b(?:gh[pousr]_|github_pat_|bgis_|sk-)[\w-]{20,}|\b(?:AKIA[0-9A-Z]{16}|AIza[\w-]{30,})|\beyJ[\w-]{10,}\.[\w-]{10,}|\bbearer\s+[\w.~+/=-]{16,}|://[^\s/@]{1,200}@|\b\w*(?:token|passwd|password|pwd|secret|api_?key|ltuid|ltmid|account_(?:id|mid)|login_?ticket|session_?id|cookie|authorization)(?:_v2)?[""']?\s*[=:：]\s*[""']?[^\s""',;&]{4,}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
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

    /// <summary>前一半是账号，名称要正好是它；后一半是凭据，accessToken、cookie_token_v2 这样在末尾的也算</summary>
    [GeneratedRegex(@"^(?:(?:game_?|role_?|user_?|account_?)?(?:uid|id_?card)|account(?:_?(?:id|mid|name))?(?:_?v2)?|user_?name|role_?id|nick_?name|e?mail|phone|mobile|qq|wechat)$|(?:token|passwd|password|pwd|secret|api_?key|ltuid|ltmid|login_?ticket|session_?id|cookie|authorization)(?:_?v2)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AccountProperty();
}
