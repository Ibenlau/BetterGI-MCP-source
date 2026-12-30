using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.Observation;
using BetterGenshinImpact.Service.I18n;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.Service.Control;

/// <summary>调试时框出来的东西</summary>
internal enum AiTarget
{
    /// <summary>最近点的地方</summary>
    Click,

    /// <summary>交互提示那一行，只有纵向位置</summary>
    Prompt,

    /// <summary>地上的星光，最后一个点是要走的方向</summary>
    Trail
}

/// <summary>要框出来的一处</summary>
/// <param name="Target">是什么</param>
/// <param name="Points">画面坐标 0–1000</param>
internal sealed record AiMark(AiTarget Target, IReadOnlyList<(double X, double Y)> Points);

/// <summary>状态层现在要显示的内容</summary>
/// <param name="Doing">第一行：正在做的事</param>
/// <param name="Summary">第二行：截图数、任务、停止键</param>
/// <param name="Marks">调试时要框出来的</param>
internal sealed record AiStatusView(string Doing, string Summary, IReadOnlyList<AiMark> Marks);

/// <summary>脚本现在的情况</summary>
/// <param name="Run">AI 最近启动的一次运行，没有时为 null</param>
/// <param name="Project">调度器正在跑的路线或脚本</param>
/// <param name="IsHandedOff">脚本停着，由 AI 接手</param>
internal sealed record AiScriptState(ControlRun? Run = null, string? Project = null, bool IsHandedOff = false);

/// <summary>AI 的一次请求</summary>
internal sealed class AiWork(string operation)
{
    internal string Operation { get; } = operation;

    /// <summary>做动作时是哪个动作</summary>
    internal GameAction? Action { get; set; }

    /// <summary>运行 AI 脚本时是哪一个</summary>
    internal string? Script { get; set; }
}

/// <summary>
/// AI 正在做什么、这一轮截了几张图、任务还有多远。只存状态，画在哪由 <see cref="AiStatusHud"/> 管。
/// 控制口、动作和画面在不同的线程上读写。记状态只是为了显示：不等待，出错也不影响正在做的事
/// </summary>
/// <param name="clock">现在的时刻，从哪算起都行，只用来算隔了多久</param>
/// <param name="showsTargets">是否要记下点的和看到的地方</param>
/// <param name="failed">第一次出错时调用</param>
internal sealed class AiStatus(Func<TimeSpan> clock, Func<bool> showsTargets, Action<Exception>? failed = null)
{
    /// <summary>AI 停手这么久就收起</summary>
    private static readonly TimeSpan ShowDuration = TimeSpan.FromMinutes(2);

    /// <summary>AI 停手这么久后再来，算新的一轮</summary>
    private static readonly TimeSpan RoundGap = TimeSpan.FromMinutes(10);

    private static readonly TimeSpan MarkDuration = TimeSpan.FromSeconds(3);

    /// <summary>名字最多这么宽，一个汉字算 2</summary>
    private const int MaxNameWidth = 32;

    private readonly object _lock = new();
    private readonly List<AiWork> _working = [];
    private readonly Dictionary<AiTarget, (AiMark Mark, TimeSpan At)> _marks = [];
    private TimeSpan? _activeAt;
    private AiWork? _last;
    private string? _script;
    private int _shots;
    private string? _quest;
    private int? _distance;
    private bool _hasFailed;

    /// <summary>全程序共用：控制口和动作往里记，状态层从里面读</summary>
    internal static AiStatus Instance { get; } = new(
        () => Stopwatch.GetElapsedTime(0),
        () => AiStatusSettings.Instance is { IsShown: true, ShowsTargets: true },
        exception => TaskControl.Logger.LogWarning(exception, "没能记下 AI 的状态，只影响显示"));

    /// <summary>AI 发来一个请求。查状态、连游戏和停止不算，见 <see cref="ControlActivity.Mark"/></summary>
    /// <returns>做完时交给 <see cref="End"/>。不算的为 null</returns>
    internal AiWork? Begin(string operation)
    {
        if (operation is ControlOperations.Status or ControlOperations.GameAttach or ControlOperations.Stop)
        {
            return null;
        }

        var work = new AiWork(operation);
        Safely(() =>
        {
            var now = clock();
            if (_working.Count == 0 && _activeAt is { } last && now - last > RoundGap)
            {
                _shots = 0;
                _last = null;
                ForgetQuest();
            }

            _activeAt = now;
            _working.Add(work);
        });
        return work;
    }

    /// <summary>请求做完了</summary>
    /// <param name="work"><see cref="Begin"/> 返回的</param>
    /// <param name="result">返回给 AI 的内容，没做成时为 null</param>
    internal void End(AiWork? work, object? result)
    {
        if (work is null)
        {
            return;
        }

        Safely(() =>
        {
            _working.Remove(work);
            _activeAt = clock();
            if (result is not null)
            {
                _last = work;
                _shots += CountShots(result);
            }

            var details = (result as ControlActResult)?.Details;
            var quest = details?.GetValueOrDefault("quest") as string;
            var distance = details?.GetValueOrDefault("distanceM") as int?;
            if (quest is not null || distance is not null)
            {
                (_quest, _distance) = (quest, distance);
            }
            else if (IsMoving(work, result is not null))
            {
                // 换了位置却没读到，旧的距离已经不对了
                ForgetQuest();
            }

            if (result is ControlRun)
            {
                _script = work.Script;
            }

            // 脚本留下的截图是以前的，不看
            var frame = work.Operation == ControlOperations.Frame ? result as ControlFrame : (result as ControlActResult)?.Frames.LastOrDefault()?.Frame;
            if (frame?.State is { } state)
            {
                NotePrompt(state);
            }
        });
    }

    /// <summary>点了画面上的一点，0–1000</summary>
    internal void NoteClick(double x, double y) => Note(AiTarget.Click, () => [(x, y)]);

    /// <summary>看了一次画面，有交互提示就记下在哪一行</summary>
    internal void NotePrompt(FrameState state)
    {
        if (state.InteractPromptY is { } y)
        {
            Note(AiTarget.Prompt, () => [(0, y)]);
        }
    }

    /// <summary>看了一次地上的星光。单看一帧可能认错，动作会多看几帧才决定走不走</summary>
    internal void NoteTrail(GuideTrail trail)
    {
        if (trail.Aim is { } aim)
        {
            Note(AiTarget.Trail, () =>
            [
                .. trail.Points.Select(x => (x.X * FrameArea.Max / GuideTrail.CanvasSize.Width, x.Y * FrameArea.Max / GuideTrail.CanvasSize.Height)),
                (aim.X, aim.Y)
            ]);
        }
    }

    /// <summary>现在要显示的内容。AI 没用过，或停手一阵了，返回 null</summary>
    /// <param name="scripts">脚本现在的情况</param>
    /// <param name="stopKey">急停键，现在按了没用时为 null</param>
    /// <param name="isStopped">用户按了急停，或关掉了操控开关</param>
    internal AiStatusView? Read(AiScriptState scripts, string? stopKey, bool isStopped = false)
    {
        lock (_lock)
        {
            var now = clock();
            var isRunning = scripts.Run is { Running: true };
            if (isRunning || _working.Count > 0)
            {
                _activeAt = now;
            }

            if (_activeAt is not { } last || now - last > ShowDuration)
            {
                return null;
            }

            if (isStopped || (isRunning && !scripts.IsHandedOff))
            {
                // 脚本会带着角色走，停下后是用户自己走
                ForgetQuest();
            }

            return new AiStatusView(isStopped ? GetStopped(isRunning) : GetDoing(scripts), GetSummary(isStopped ? null : stopKey),
                showsTargets() ? _marks.Values.Where(x => now - x.At < MarkDuration).Select(x => x.Mark).ToList() : []);
        }
    }

    private static string GetStopped(bool isRunning) =>
        isRunning ? I18nText.T("正在停下 AI 跑的脚本") : I18nText.T("AI 已停下，要继续就到 BetterGI 首页重新打开");

    private string GetDoing(AiScriptState scripts)
    {
        if (scripts is { Run: { Running: true } run, IsHandedOff: false })
        {
            return GetRunning(run, scripts.Project);
        }

        if (_working.Count > 0)
        {
            return I18nText.F("AI 正在{0}", GetName(_working[^1]));
        }

        if (scripts.IsHandedOff)
        {
            return I18nText.T("AI 已接手脚本");
        }

        return _last is null ? I18nText.T("等 AI 下一步") : I18nText.F("等 AI 下一步，刚才：{0}", GetName(_last));
    }

    private string GetRunning(ControlRun run, string? project)
    {
        if (run.Kind == "inventory")
        {
            return I18nText.F("AI 正在{0}", I18nText.T("数背包"));
        }

        var name = run.Kind == ControlScriptRunner.AiScriptKind ? _script : project ?? run.Group;
        if (string.IsNullOrWhiteSpace(name))
        {
            return I18nText.T("AI 正在跑脚本");
        }

        name = Shorten(name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? name[..^5] : name);
        // 步数写成 5#2.1 这样，只留最外层的
        return run.CurrentStep?.Split('#', '.')[0] is { Length: > 0 } step
            ? I18nText.F("AI 正在跑脚本：{0}，第 {1} 步", name, step)
            : I18nText.F("AI 正在跑脚本：{0}", name);
    }

    private string GetSummary(string? stopKey)
    {
        List<string> parts = [I18nText.F("截图 {0} 张", _shots)];
        var quest = string.Join(' ', new[] { _quest is null ? null : Shorten(_quest), _distance is null ? null : I18nText.F("{0} 米", _distance) }
            .Where(x => !string.IsNullOrWhiteSpace(x)));
        if (quest.Length > 0)
        {
            parts.Add(quest);
        }

        if (stopKey is not null)
        {
            parts.Add(I18nText.F("停下按 {0}", stopKey));
        }

        parts.Add(I18nText.T("N 隐藏"));
        return string.Join(" · ", parts);
    }

    /// <summary>玩家看得懂的叫法</summary>
    private static string GetName(AiWork work) => I18nText.T(work.Operation switch
    {
        ControlOperations.Frame => "看画面",
        ControlOperations.TaskCancel => "停止任务",
        ControlOperations.TaskPause => "接手脚本",
        ControlOperations.TaskResume => "交回脚本",
        ControlOperations.GroupRun or ControlOperations.ProjectRun => "跑脚本",
        ControlOperations.InventoryCount => "数背包",
        ControlOperations.RoutesSubscribe => "下载路线",
        ControlOperations.AiScriptSave => "写脚本",
        ControlOperations.AiScriptSnap => "看脚本的截图",
        ControlOperations.RecordStart or ControlOperations.RecordMark or ControlOperations.RecordStop or ControlOperations.RecordRebuild => "录制",
        ControlOperations.Release => "松开按键",
        ControlOperations.Shutdown => "退出 BetterGI",
        _ => work.Action?.Kind switch
        {
            GameActionKinds.Look or GameActionKinds.LookAt => "转镜头",
            GameActionKinds.LookAround => "环顾四周",
            GameActionKinds.Move => "移动",
            GameActionKinds.Jump => "跳跃",
            GameActionKinds.Drop => "松手落下",
            GameActionKinds.Interact => "交互",
            GameActionKinds.ElementalSight => "开元素视野",
            GameActionKinds.SwitchCharacter => "换角色",
            GameActionKinds.Cast => "放技能",
            GameActionKinds.Attack => "攻击",
            GameActionKinds.UseSpecial => "用道具或特殊动作",
            GameActionKinds.AimShot => "瞄准射箭",
            GameActionKinds.ClickUi => "点界面",
            GameActionKinds.Scroll => "滚动",
            GameActionKinds.Open => "打开界面",
            GameActionKinds.Back => "返回",
            GameActionKinds.SetTime => "调时间",
            GameActionKinds.Fight => "战斗",
            GameActionKinds.Teleport => "传送",
            GameActionKinds.FollowGuide => "跟着任务导航走",
            GameActionKinds.Sequence => "连着做几步",
            _ => "做动作"
        }
    });

    /// <summary>给 AI 的图有几张。连拍的几帧拼在一张图里，算一张</summary>
    private static int CountShots(object result) => result switch
    {
        ControlFrame => 1,
        ControlActResult act => act.Frames.Count,
        _ => 0
    };

    /// <summary>这次请求会不会让角色换位置。动作没做成时也可能走了一半，脚本没跑起来就不会动</summary>
    private static bool IsMoving(AiWork work, bool isDone) =>
        (isDone && work.Operation is (ControlOperations.GroupRun or ControlOperations.ProjectRun or ControlOperations.TaskResume))
        || work.Action is
        {
            LookOnly: false,
            Kind: GameActionKinds.Move or GameActionKinds.Interact or GameActionKinds.Teleport or GameActionKinds.Fight
                or GameActionKinds.Sequence or GameActionKinds.FollowGuide
        };

    private void ForgetQuest() => (_quest, _distance) = (null, null);

    private void Note(AiTarget target, Func<IReadOnlyList<(double X, double Y)>> getPoints) => Safely(() =>
    {
        if (showsTargets())
        {
            _marks[target] = (new AiMark(target, getPoints()), clock());
        }
    });

    private void Safely(Action action)
    {
        try
        {
            lock (_lock)
            {
                action();
            }
        }
        catch (Exception exception)
        {
            if (_hasFailed)
            {
                return;
            }

            _hasFailed = true;
            try
            {
                failed?.Invoke(exception);
            }
            catch (Exception)
            {
                // 连日志都写不了，就算了
            }
        }
    }

    /// <summary>太长就截短，免得挡住画面</summary>
    internal static string Shorten(string text)
    {
        var width = 0;
        var kept = new StringBuilder();
        foreach (var rune in text.EnumerateRunes())
        {
            width += rune.Value < 0x1100 ? 1 : 2;
            if (width > MaxNameWidth)
            {
                return kept.ToString().TrimEnd() + "…";
            }

            kept.Append(rune);
        }

        return text;
    }
}
