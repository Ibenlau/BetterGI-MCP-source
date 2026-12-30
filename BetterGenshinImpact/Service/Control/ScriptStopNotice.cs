using System;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.Service.I18n;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.Service.Control;

/// <summary>
/// AI 脚本没做完就停下时，写日志并弹窗告诉用户。给 AI 的那份在这一步的结果里。
/// 弹窗只是提醒，不等用户回答，也不抢游戏的焦点；弹不出来不影响脚本的结果
/// </summary>
/// <param name="logger">日志，游戏遮罩上也看得到</param>
/// <param name="translate">换成界面语言</param>
/// <param name="show">弹窗：说明和接下来怎么办，都已经换成界面语言。要马上返回，不能等用户</param>
/// <param name="close">关掉弹窗，没有弹着时什么都不做</param>
internal sealed class ScriptStopNotice(ILogger logger, Func<string, string> translate, Action<string, string> show, Action close)
{
    /// <summary>脚本结束后调用，不管是怎么结束的。做完了、或者有意停下的不提醒</summary>
    /// <param name="script">脚本名称</param>
    /// <param name="progress">这次运行的结果</param>
    /// <param name="isAttended">是否有人值守</param>
    internal void Report(string script, AiScriptProgress progress, bool isAttended)
    {
        if (progress.Stop is not { } stop || IsIntended(stop.Reason))
        {
            return;
        }

        logger.LogWarning("AI 脚本“{Script}”停在第 {Step} 步（{Kind}，{Reason}）：{Problem}", script, stop.Step, stop.Kind, stop.Reason, stop.Problem ?? GetCause(stop));
        try
        {
            var cause = translate(GetCause(stop));
            if (stop.Options is { } options)
            {
                cause = string.Format(cause, string.Join(" / ", options));
            }

            show(string.Format(translate(I18nText.Key("AI 脚本“{0}”停在第 {1} 步：{2}")), script, stop.Step, cause), translate(GetNextStep(stop, isAttended)));
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "没能弹窗提醒，脚本的结果不受影响");
        }
    }

    /// <summary>AI 接着操作了，不用再提醒。留着还可能挡住它要点的地方</summary>
    internal void Close() => close();

    /// <summary>用户自己急停、AI 主动取消、脚本里写好的交接，都不是出了问题</summary>
    private static bool IsIntended(string reason) =>
        reason is ActionStopReasons.UserStop or ActionStopReasons.Released or ActionStopReasons.Handoff;

    /// <summary>
    /// 用一句用户看得懂的话说为什么停。结果里的 problem 是写给 AI 的，会提到它的工具，也没有翻译，所以只写进日志。
    /// 停在对话选项上的带一个 {0}，放屏幕上的选项
    /// </summary>
    internal static string GetCause(AiScriptStop stop) => stop switch
    {
        { Options: not null } => I18nText.Key("找不到录制时选的对话选项，或者分不清是哪一项，所以一项都没有点。现在的选项：{0}"),
        { Code: "needs_user" } => I18nText.Key("这里可能消耗资源或影响账号，没有点。"),
        { Code: "covered" } => I18nText.Key("游戏窗口被别的窗口挡住了，或有一部分在屏幕外。"),
        { Code: TaskActions.RouteLost } => I18nText.Key("路线没有走完：认不出角色在哪，或者离路线太远，所以放弃了。"),
        { Code: TaskActions.MapClosed } => I18nText.Key("这里打不开大地图，多半在秘境、剧情挑战或对话里，所以没有传送，也没有替你退出。"),
        { Reason: ActionStopReasons.FocusLost } => I18nText.Key("游戏窗口被切到了后面。"),
        { Reason: ActionStopReasons.GameUnavailable } => I18nText.Key("和游戏的连接断了，或者游戏窗口的大小变了。"),
        { Reason: ActionStopReasons.Timeout } => I18nText.Key("已经跑到最长时间，还没有做完。"),
        { Reason: ActionStopReasons.WaitTimeout } => I18nText.Key("等了很久，要等的画面一直没有出现。"),
        { Reason: ActionStopReasons.SceneChanged } => I18nText.Key("走到一半界面变了，例如进了对话，或者角色倒下了。"),
        { Reason: ActionStopReasons.GuideLost } => I18nText.Key("跟着任务导航没有走到。"),
        { Kind: GameActionKinds.Path } => I18nText.Key("路线没有走完，可能卡在墙边，或者走偏了。"),
        { Kind: GameActionKinds.Climb } => I18nText.Key("没有爬上去，可能被挡住了。"),
        { Kind: GameActionKinds.Talk } => I18nText.Key("对话没有走完，可能停在要你操作的界面上。"),
        _ => I18nText.Key("这一步没有做成，原因见 BetterGI 日志。")
    };

    /// <summary>告诉用户接下来会怎样</summary>
    internal static string GetNextStep(AiScriptStop stop, bool isAttended) => stop switch
    {
        // 这几种 AI 自己办不了，和有没有人值守无关
        { Code: "needs_user" } or { Code: "covered" } or { Reason: ActionStopReasons.FocusLost or ActionStopReasons.GameUnavailable } =>
            I18nText.Key("这个要你来处理。处理好以后，再让 AI 接着跑。"),
        { Options: not null } => isAttended
            ? I18nText.Key("现在是有人值守：AI 拿不准时可以来问你。你也可以自己在游戏里选好，再让 AI 接着跑。")
            : I18nText.Key("现在是无人值守：交给 AI 自己查清楚再选，不会来问你。想自己选，也可以直接在游戏里选。"),
        _ => isAttended
            ? I18nText.Key("现在是有人值守：AI 拿不准时可以来问你。你也可以自己在游戏里做完这一步，再让 AI 接着跑。")
            : I18nText.Key("现在是无人值守：交给 AI 自己看画面接着做，不会来问你。")
    };
}
