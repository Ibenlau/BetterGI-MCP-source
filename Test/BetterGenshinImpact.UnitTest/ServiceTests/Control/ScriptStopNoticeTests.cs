using System.Runtime.CompilerServices;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.Service.Control;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Control;

/// <summary>脚本没做完就停下时弹窗并写日志；弹不出来也不能影响脚本的结果</summary>
public class ScriptStopNoticeTests
{
    private const string Problem = "选项里没有要选的“我想买点东西”，现在是 “借用工作台”、“再见”，已停下，一项都没有点，免得走错剧情。";

    private static readonly AiScriptStop ChoiceStop = new("3", GameActionKinds.Talk, ActionStopReasons.Failed, Problem: Problem, Options: ["借用工作台", "再见"]);

    private static AiScriptProgress Stopped(AiScriptStop stop)
    {
        var progress = new AiScriptProgress();
        progress.StopAt(stop);
        return progress;
    }

    private static List<(string Message, string NextStep)> Report(AiScriptProgress progress, bool isAttended = false, ILogger? logger = null, Func<string, string>? translate = null)
    {
        var shown = new List<(string, string)>();
        new ScriptStopNotice(logger ?? new ListLogger(), translate ?? (x => x), (message, next) => shown.Add((message, next)), () => { }).Report("买东西", progress, isAttended);
        return shown;
    }

    [Theory]
    [InlineData(false, "不会来问你")]
    [InlineData(true, "可以来问你")]
    public void Report_ShouldLogTheProblemAndShowTheOptions(bool isAttended, string nextStep)
    {
        var logger = new ListLogger();

        var (text, hint) = Assert.Single(Report(Stopped(ChoiceStop), isAttended, logger));

        Assert.Contains("买东西", text);
        Assert.Contains("第 3 步", text);
        Assert.Contains("借用工作台 / 再见", text);
        Assert.Contains(nextStep, hint);
        var (level, line) = Assert.Single(logger.Lines);
        Assert.Equal(LogLevel.Warning, level);
        Assert.Contains(Problem, line);
    }

    /// <summary>不管为什么没做完都提醒，并说清是哪一种</summary>
    [Theory]
    [InlineData(GameActionKinds.WaitFor, ActionStopReasons.WaitTimeout, "一直没有出现")]
    [InlineData(GameActionKinds.Path, ActionStopReasons.Failed, "卡在墙边")]
    [InlineData(GameActionKinds.Climb, ActionStopReasons.Failed, "没有爬上去")]
    [InlineData(GameActionKinds.FollowGuide, ActionStopReasons.GuideLost, "没有走到")]
    [InlineData(GameActionKinds.Move, ActionStopReasons.SceneChanged, "界面变了")]
    [InlineData(GameActionKinds.Wait, ActionStopReasons.Timeout, "最长时间")]
    [InlineData(GameActionKinds.Wait, ActionStopReasons.FocusLost, "切到了后面")]
    [InlineData(GameActionKinds.Wait, ActionStopReasons.GameUnavailable, "连接断了")]
    [InlineData(GameActionKinds.Snap, ActionStopReasons.Failed, "见 BetterGI 日志")]
    public void Report_ShouldShowEveryUnplannedStop(string kind, string reason, string expected)
    {
        Assert.Contains(expected, Assert.Single(Report(Stopped(new AiScriptStop("5#2.1", kind, reason)))).Message);
    }

    /// <summary>只有用户能办的，无人值守时也不能说“不会来问你”</summary>
    [Fact]
    public void Report_ShouldAskForTheUser_WhenOnlyTheyCanFixIt()
    {
        var stop = new AiScriptStop("1", GameActionKinds.ClickUi, ActionStopReasons.StepRejected, "needs_user", "请让用户自己点。");

        Assert.Contains("要你来处理", Assert.Single(Report(Stopped(stop))).NextStep);
    }

    [Theory]
    [InlineData(GameActionKinds.Path, TaskActions.RouteLost, "认不出角色在哪")]
    [InlineData(GameActionKinds.Path, TaskActions.MapClosed, "打不开大地图")]
    [InlineData(GameActionKinds.Teleport, TaskActions.MapClosed, "打不开大地图")]
    public void Report_ShouldSayWhy_WhenItCannotGoOn(string kind, string code, string expected)
    {
        var stop = new AiScriptStop("2", kind, ActionStopReasons.Failed, code, "没有走到终点");

        Assert.Contains(expected, Assert.Single(Report(Stopped(stop))).Message);
    }

    [Theory]
    [InlineData(ActionStopReasons.UserStop)]
    [InlineData(ActionStopReasons.Released)]
    [InlineData(ActionStopReasons.Handoff)]
    public void Report_ShouldStaySilent_WhenStopIsIntended(string reason)
    {
        var logger = new ListLogger();

        Assert.Empty(Report(Stopped(new AiScriptStop("1", GameActionKinds.Wait, reason)), logger: logger));
        Assert.Empty(Report(new AiScriptProgress { Completed = true }, logger: logger));
        Assert.Empty(logger.Lines);
    }

    [Fact]
    public void Report_ShouldNotThrow_WhenPopupFails()
    {
        var logger = new ListLogger();

        new ScriptStopNotice(logger, x => x, (_, _) => throw new InvalidOperationException("没有界面"), () => { }).Report("买东西", Stopped(ChoiceStop), false);

        Assert.Equal(2, logger.Lines.Count);
        Assert.Contains(Problem, logger.Lines[0].Text);
    }

    /// <summary>弹窗上的每一句都有英文译文，占位符也没有丢</summary>
    [Fact]
    public void Texts_ShouldBeTranslated()
    {
        var path = Path.Combine(Path.GetDirectoryName(GetSourcePath())!, "../../../../BetterGenshinImpact/User/I18n/mcp/en.json");
        var translations = JObject.Parse(File.ReadAllText(path));
        // 弹窗出错时会被接住，在 Translate 里断言等于没查，所以先记下来，最后再看
        List<string> problems = [];
        var count = 0;
        string[] kinds = [GameActionKinds.Path, GameActionKinds.Climb, GameActionKinds.Talk, GameActionKinds.Wait];
        string[] reasons = [ActionStopReasons.Failed, ActionStopReasons.FocusLost, ActionStopReasons.GameUnavailable, ActionStopReasons.Timeout,
            ActionStopReasons.WaitTimeout, ActionStopReasons.SceneChanged, ActionStopReasons.GuideLost];
        AiScriptStop[] stops =
        [
            ChoiceStop, new("1", GameActionKinds.ClickUi, ActionStopReasons.StepRejected, "needs_user"), new("1", GameActionKinds.ClickUi, ActionStopReasons.StepRejected, "covered"),
            new("1", GameActionKinds.Path, ActionStopReasons.Failed, TaskActions.RouteLost), new("1", GameActionKinds.Teleport, ActionStopReasons.Failed, TaskActions.MapClosed),
            .. kinds.SelectMany(kind => reasons.Select(reason => new AiScriptStop("1", kind, reason)))
        ];

        foreach (var stop in stops)
        {
            Report(Stopped(stop), true, translate: Translate);
            Report(Stopped(stop), false, translate: Translate);
        }

        Assert.True(count > 0);
        Assert.Empty(problems);

        string Translate(string text)
        {
            count++;
            var translated = (string?)translations[text];
            if (string.IsNullOrWhiteSpace(translated))
            {
                problems.Add($"没有译文：{text}");
                return text;
            }

            if (new[] { "{0}", "{1}", "{2}" }.Any(x => text.Contains(x) != translated.Contains(x)))
            {
                problems.Add($"占位符不一致：{text}");
            }

            return translated;
        }
    }

    private static string GetSourcePath([CallerFilePath] string path = "") => path;

    private sealed class ListLogger : ILogger
    {
        internal List<(LogLevel Level, string Text)> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add((logLevel, formatter(state, exception)));
    }
}
