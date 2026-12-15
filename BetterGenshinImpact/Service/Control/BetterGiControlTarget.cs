using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Input;
using BetterGenshinImpact.Core.Script;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.Observation;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Service.ChildSession;
using BetterGenshinImpact.Service.Instance;
using BetterGenshinImpact.Service.Interface;
using BetterGenshinImpact.ViewModel.Pages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Vanara.PInvoke;

namespace BetterGenshinImpact.Service.Control;

/// <summary>
/// 把控制口操作接到 BetterGI 现有功能上，效果与用户在界面上操作一致
/// </summary>
internal sealed partial class BetterGiControlTarget(IServiceProvider serviceProvider, ILogger logger) : IControlTarget
{
    private static readonly TimeSpan UiTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    /// <summary>图像的最大字节数。Base64 会增大三分之一，还要给其余字段留出余量</summary>
    private const int MaxImageBytes = (InstanceIpcProtocol.MaxPayloadLength - 16 * 1024) / 4 * 3;

    /// <summary>别的客户端在这段时间内操控过，就提醒一声</summary>
    private static readonly TimeSpan ControllerIdleTime = TimeSpan.FromSeconds(30);

    /// <summary>等脚本停下的最长时间。传送、剧情动画期间停得慢</summary>
    private static readonly TimeSpan PauseTimeout = TimeSpan.FromSeconds(15);

    /// <summary>按下继续键后，留给脚本反应的时间</summary>
    private static readonly TimeSpan ContinueKeyDelay = TimeSpan.FromMilliseconds(300);

    private readonly GameFrameObserver _frameObserver = new();
    private readonly ActionPermission _permission = ActionPermission.Instance;
    private readonly TaskHandoff _handoff = TaskHandoff.Instance;
    private readonly ControlScriptRunner _scriptRunner = new(ActionPermission.Instance, logger);
    private readonly ControlRouteSubscriber _routeSubscriber = new(logger);

    /// <summary>上一个操控的客户端和它最后一次动作的时刻</summary>
    private (int? ProcessId, long Time)? _controller;

    /// <summary>执行器绑定一个运行环境，保留下来是为了沿用学到的镜头比例</summary>
    private (RuntimeActionGame Game, GameActionExecutor Executor)? _actions;

    private volatile GameActionExecutor? _runningExecutor;

    /// <summary>任务锁现在由动作占用，不是任务</summary>
    private volatile bool _actionOwnsTaskLock;

    /// <summary>
    /// 是否有任务在运行。连续执行配置组时，组与组之间不持有任务锁，所以还要看连续执行标记
    /// </summary>
    /// <remarks>动作执行期间也占用任务锁，防止任务同时启动，但它不算任务</remarks>
    private bool IsTaskRunning =>
        (!_actionOwnsTaskLock && TaskControl.TaskSemaphore.CurrentCount == 0) || RunnerContext.Instance.IsContinuousRunGroup || _scriptRunner.IsRunning;

    public ControlStatus GetStatus()
    {
        var isTaskRunning = IsTaskRunning;
        var progress = isTaskRunning ? RunnerContext.Instance.taskProgress : null;
        return new ControlStatus
        {
            Version = Global.Version,
            ProcessId = Environment.ProcessId,
            LabMode = LabMode.IsEnabled,
            TaskRunning = isTaskRunning,
            TaskPaused = _handoff.IsActive,
            Group = progress?.CurrentScriptGroupName,
            Project = _scriptRunner.IsRunning ? RunnerContext.Instance.CurrentScriptProject?.Name : progress?.CurrentScriptGroupProjectInfo?.Name,
            Run = _scriptRunner.Current,
            Subscription = _routeSubscriber.Current,
            GameAttached = TaskContext.Instance().IsInitialized,
            ActionsAllowed = _permission.IsAllowed,
            HeldKeys = ToNames(_runningExecutor?.HeldKeys)
        };
    }

    public async Task<ControlCancelResult> CancelTaskAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        var wasRunning = _routeSubscriber.Cancel() | IsTaskRunning;
        _runningExecutor?.Stop(ActionStopReasons.Released);
        // 独立任务在等待游戏启动时还没有拿到任务锁，所以无论如何都取消一次
        CancellationContext.Instance.ManualCancel();
        // 暂停中的任务不检查取消，放开后它才会结束
        RunnerContext.Instance.IsSuspend = false;

        var stopwatch = Stopwatch.StartNew();
        while (IsTaskRunning && stopwatch.Elapsed < timeout)
        {
            await Task.Delay(PollInterval, cancellationToken).ConfigureAwait(false);
            // 连续执行时，下一个配置组会换新的取消令牌，需要再次取消
            if (IsTaskRunning && !CancellationContext.Instance.IsCancellationRequested)
            {
                CancellationContext.Instance.ManualCancel();
            }
        }

        return new ControlCancelResult(wasRunning, !IsTaskRunning);
    }

    public async Task<ControlPauseResult> PauseTaskAsync(CancellationToken cancellationToken)
    {
        EnsureAllowed();
        if (!IsTaskRunning)
        {
            throw new ControlException("no_task", "现在没有脚本在运行，可以直接操控角色，不用暂停。");
        }

        EnsureNotAiScript();

        // 从现在起急停键有效
        _permission.MarkUsed();
        if (!await _handoff.BeginAsync(PauseTimeout, cancellationToken).ConfigureAwait(false))
        {
            throw new ControlException("not_paused", "脚本这会儿停不下来，或刚好结束了，已恢复原样。可能在传送、播放动画，稍后再试，或取消任务。");
        }

        if (TaskContext.Instance().Runtime is { Kind: GameRuntimeKind.Win32Window })
        {
            InputHub.ReleaseAll();
        }

        logger.LogWarning("脚本已暂停，现在由 MCP 操控。要让脚本继续，可以按“暂停当前脚本/独立任务”的快捷键");
        return new ControlPauseResult(true);
    }

    public async Task<ControlPauseResult> ResumeTaskAsync(User32.VK? key, CancellationToken cancellationToken)
    {
        EnsureAllowed();
        if (!_handoff.IsActive)
        {
            throw new ControlException("not_paused", "脚本没有停着，可能用户已经让它继续，或已经结束。");
        }

        var warnings = new List<string>();
        using (_handoff.TryBorrow() ?? throw new ControlException("busy", "还有动作没做完，脚本没有继续。"))
        {
            if (TaskContext.Instance().Runtime is { Kind: GameRuntimeKind.Win32Window } runtime)
            {
                InputHub.ReleaseAll();
                try
                {
                    if (SceneAdvice.ForResume(_frameObserver.ReadState(runtime).Scene) is { } advice)
                    {
                        warnings.Add(advice);
                    }
                }
                catch (InvalidOperationException)
                {
                    warnings.Add("没截到画面，不知道交回时停在哪个界面。");
                }

                if (key is { } continueKey)
                {
                    if (!runtime.Window.IsForeground)
                    {
                        throw new ControlException("game_not_foreground", "游戏窗口不在最前面，没有按键，脚本还停着。请让用户点一下游戏窗口。");
                    }

                    // 要在放开之前按：有人把这个键同时设成了 BetterGI 的暂停键，放开后再按会又停住
                    InputHub.Foreground.Keyboard.KeyPress(continueKey);
                    await Task.Delay(ContinueKeyDelay, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        await _handoff.EndAsync().ConfigureAwait(false);
        // 接手前用户就按了暂停，不替用户恢复
        var isPaused = RunnerContext.Instance.IsSuspend;
        if (isPaused)
        {
            warnings.Add("操控权已交回，但脚本仍停着，因为用户自己按了暂停。请告诉用户，由用户按 BetterGI 的暂停快捷键继续。");
        }

        return new ControlPauseResult(isPaused, warnings.Count > 0 ? warnings : null);
    }

    public Task StartGroupAsync(string name, CancellationToken cancellationToken)
    {
        // 检查和启动都在 UI 线程的同一次调用里完成，不会有两个请求同时通过检查
        return InvokeOnUiAsync(() =>
        {
            EnsureCanStart();
            var scheduler = serviceProvider.GetRequiredService<ScriptControlViewModel>();
            if (scheduler.ScriptGroups.Count == 0)
            {
                scheduler.ReadScriptGroup();
            }

            var group = scheduler.ScriptGroups.FirstOrDefault(x => x.Name == name)
                        ?? throw new ControlException("group_not_found", "配置组不存在。");
            if (group.Projects.All(x => x.Status != "Enabled"))
            {
                throw new ControlException("group_disabled", "配置组里没有启用的任务。");
            }

            _ = scheduler.OnStartMultiScriptGroupWithNamesAsync(name);
        }, cancellationToken);
    }

    public Task<ControlRun> RunProjectAsync(ControlProjectRunRequest request, CancellationToken cancellationToken)
    {
        if (request.AiScript is { } aiScript)
        {
            return RunAiScriptAsync(aiScript, cancellationToken);
        }

        return StartRunAsync(() =>
        {
            var service = serviceProvider.GetRequiredService<IScriptService>();
            return request.Script is { } script
                ? _scriptRunner.RunScript(service, script, request.Settings)
                : _scriptRunner.RunRoutes(service, request.Routes!, request.Party);
        }, cancellationToken);
    }

    public Task<ControlRun> CountItemsAsync(IReadOnlyList<string> names, CancellationToken cancellationToken)
    {
        return StartRunAsync(() => _scriptRunner.CountItems(names), cancellationToken);
    }

    public ControlSubscription SubscribeRoutes() => _routeSubscriber.Start();

    private async Task<ControlRun> StartRunAsync(Func<ControlRun> start, CancellationToken cancellationToken)
    {
        ControlRun? run = null;
        await InvokeOnUiAsync(() =>
        {
            EnsureCanStart();
            run = start();
        }, cancellationToken).ConfigureAwait(false);
        return run!;
    }

    private void EnsureAllowed()
    {
        if (!_permission.IsAllowed)
        {
            throw new ControlException("user_stopped", "用户已急停，没有执行。只有用户能在 BetterGI 首页重新打开“允许 MCP 操控角色”，请先问用户。");
        }
    }

    /// <summary>用户已急停，或有任务、动作在进行时，拒绝启动新的</summary>
    private void EnsureCanStart()
    {
        EnsureAllowed();

        if (IsTaskRunning)
        {
            throw new ControlException("busy", "BetterGI 正在执行任务。");
        }

        if (_runningExecutor is not null)
        {
            throw new ControlException("busy", "正在执行一个动作，请等它做完。");
        }
    }

    public async Task<ControlFrame> GetFrameAsync(ControlFrameRequest request, CancellationToken cancellationToken)
    {
        var runtime = TaskContext.Instance().Runtime
                      ?? throw new ControlException("game_not_attached", "BetterGI 还没有连接游戏，请在 BetterGI 首页点“启动”。");
        if (runtime.Window.IsMinimized)
        {
            throw new ControlException("game_minimized", "游戏窗口已最小化，截不到画面，请先还原窗口。");
        }

        var area = request.Region is { } r ? new FrameArea(r[0], r[1], r[2], r[3]) : FrameArea.Full;
        GameObservation result;
        try
        {
            // 识别和压缩较耗时，放到线程池执行，不占用管道的续体
            result = await Task.Run(
                () => _frameObserver.ObserveAsync(runtime, area, request.Grid, request.MaxWidth, MaxImageBytes, request.Frames,
                    TimeSpan.FromSeconds(request.Seconds), cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException
                                          && !ReferenceEquals(TaskContext.Instance().Runtime, runtime))
        {
            // 截图途中截图器被停止或游戏退出，运行环境已经释放
            throw new ControlException("game_not_attached", "截图途中与游戏的连接断开了。");
        }
        catch (InvalidOperationException exception)
        {
            throw new ControlException("capture_failed", $"截图失败：{exception.Message}");
        }

        return ToFrame(result, request.Notes);
    }

    private ControlFrame ToFrame(GameObservation result, IReadOnlyList<string>? warnings = null)
    {
        return new ControlFrame
        {
            FrameId = result.FrameId,
            AgeMs = (int)Stopwatch.GetElapsedTime(result.CapturedAt).TotalMilliseconds,
            Foreground = result.Foreground,
            TaskRunning = IsTaskRunning,
            GameWidth = result.GameSize.Width,
            GameHeight = result.GameSize.Height,
            State = result.State,
            Warnings = warnings is { Count: > 0 } ? warnings : null,
            FrameSeconds = result.Seconds,
            ImageWidth = result.ImageSize.Width,
            ImageHeight = result.ImageSize.Height,
            Image = Convert.ToBase64String(result.Image)
        };
    }

    public async Task<ControlActResult> ActAsync(GameAction action, int? clientProcessId, CancellationToken disconnected)
    {
        var runtime = TaskContext.Instance().Runtime
                      ?? throw new ControlException("game_not_attached", "BetterGI 还没有连接游戏，请在 BetterGI 首页点“启动”。");
        if (runtime.Kind != GameRuntimeKind.Win32Window)
        {
            throw new ControlException("unsupported_game", "动作只支持本机运行的原神窗口，不支持云原神网页版。");
        }

        // 脚本停着时任务锁仍由它占用，动作向它借用操控权
        var borrowed = _handoff.TryBorrow();
        if (borrowed is null)
        {
            if (RunnerContext.Instance.IsContinuousRunGroup || _scriptRunner.IsRunning || !await TaskControl.TaskSemaphore.WaitAsync(0, disconnected).ConfigureAwait(false))
            {
                throw new ControlException("busy", _handoff.IsActive
                    ? "另一个动作还没做完，这个动作没有执行。"
                    : "BetterGI 正在执行任务或另一个动作，这个动作没有执行。脚本停在解谜、剧情处时，先暂停它再操控。");
            }

            _actionOwnsTaskLock = true;
        }

        try
        {
            var (game, executor) = GetActions(runtime);
            EnsureCanAct(game, runtime);
            if (NoteController(clientProcessId) is { } warning)
            {
                action = action with { Notes = [.. action.Notes, warning] };
            }

            _permission.MarkUsed();
            _runningExecutor = executor;
            // 识别画面较耗时，放到线程池执行
            var outcome = await Task.Run(() => executor.RunAsync(action, disconnected), disconnected).ConfigureAwait(false);
            return new ControlActResult
            {
                Completed = outcome.Completed,
                StopReason = outcome.StopReason,
                Details = outcome.Details,
                Frames = outcome.Images.Select(x => new ControlActFrame(x.Label, ToFrame(x.Observation))).ToList()
            };
        }
        catch (GameActionRejectedException exception)
        {
            throw new ControlException(exception.Code, exception.Message);
        }
        catch (Exception exception) when (exception is not (OperationCanceledException or ControlException)
                                          && !ReferenceEquals(TaskContext.Instance().Runtime, runtime))
        {
            throw new ControlException("game_not_attached", "与游戏的连接中途断开了，按键已抬起，动作可能只做了一部分。");
        }
        catch (InvalidOperationException exception)
        {
            throw new ControlException("capture_failed", $"截图失败：{exception.Message}按键已抬起，动作可能已经执行，请重新截图确认。");
        }
        finally
        {
            _runningExecutor = null;
            if (borrowed is not null)
            {
                borrowed.Dispose();
            }
            else
            {
                _actionOwnsTaskLock = false;
                TaskControl.TaskSemaphore.Release();
            }
        }
    }

    public ControlReleaseResult Release()
    {
        var executor = _runningExecutor;
        var keys = ToNames(executor?.HeldKeys);
        var wasActing = executor?.Stop(ActionStopReasons.Released) == true;
        // 任务正在运行时不动它的按键，要停任务应当用 task.cancel
        if ((!IsTaskRunning || _handoff.IsActive) && TaskContext.Instance().Runtime is { Kind: GameRuntimeKind.Win32Window })
        {
            InputHub.ReleaseAll();
        }

        return new ControlReleaseResult(wasActing, keys);
    }

    /// <summary>取得绑定当前运行环境的执行器。调用方已持有任务锁</summary>
    private (RuntimeActionGame Game, GameActionExecutor Executor) GetActions(GameRuntime runtime)
    {
        var game = new RuntimeActionGame(runtime, _frameObserver, _permission, MaxImageBytes);
        if (_actions is { } actions && ReferenceEquals(actions.Game.Runtime, runtime) && actions.Game.HasSameViewport(game))
        {
            return actions;
        }

        _actions = (game, new GameActionExecutor(game));
        return _actions.Value;
    }

    private static void EnsureCanAct(RuntimeActionGame game, GameRuntime runtime)
    {
        switch (game.GetStopReason())
        {
            case ActionStopReasons.UserStop:
                throw new ControlException("user_stopped", "用户已急停，动作没有执行。只有用户能在 BetterGI 首页重新打开“允许 MCP 操控角色”，请先问用户。");
            case ActionStopReasons.FocusLost:
                throw new ControlException("game_not_foreground", "游戏窗口不在最前面，动作没有执行。请让用户点一下游戏窗口。");
            case ActionStopReasons.TaskResumed:
                throw new ControlException("busy", "脚本已经继续运行，动作没有执行。");
            case not null:
                throw new ControlException("game_not_attached", "与游戏的连接断开了，动作没有执行。");
        }

        // 画面坐标和按钮位置都按 16:9 计算
        var viewport = runtime.Window.Viewport;
        if (viewport.Width * 9 != viewport.Height * 16)
        {
            throw new ControlException("unsupported_resolution",
                $"游戏画面是 {viewport.Width}×{viewport.Height}，不是 16:9，动作没有执行。请让用户在游戏设置里改成 1920×1080 窗口。");
        }
    }

    /// <summary>记下是谁在操控。别的客户端刚操控过时返回提醒。调用方已持有任务锁，两个动作不会同时进行</summary>
    private string? NoteController(int? clientProcessId)
    {
        var last = _controller;
        _controller = (clientProcessId, Stopwatch.GetTimestamp());
        return last is { } other && other.ProcessId != clientProcessId && Stopwatch.GetElapsedTime(other.Time) < ControllerIdleTime
            ? "另一个 MCP 客户端刚刚也在操控角色，画面可能不是你上次看到的样子。"
            : null;
    }

    private static string[] ToNames(IReadOnlyList<User32.VK>? keys) => keys?.Select(x => x.ToString()).ToArray() ?? [];

    public Task EnsureCanShutdownAsync(CancellationToken cancellationToken)
    {
        // 与托盘菜单“退出”的限制一致
        return InvokeOnUiAsync(() =>
        {
            // 只看这份 BetterGI 自己开的分身，别的程序或另一份 BetterGI 的分身不挡退出
            if (serviceProvider.GetRequiredService<ChildSessionService>().HasActiveOwnedChildSession())
            {
                throw new ControlException("child_session_active", "桌面分身仍在运行，请先关闭桌面分身。");
            }
        }, cancellationToken);
    }

    public void Shutdown()
    {
        _ = Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            try
            {
                if (TaskContext.Instance().IsInitialized)
                {
                    InputHub.ReleaseAll();
                }

                serviceProvider.GetRequiredService<IConfigService>().Save();
            }
            finally
            {
                Application.Current.Shutdown();
            }
        });
    }

    /// <summary>
    /// 在 UI 线程执行。界面长时间没有响应时放弃，并保证放弃后不会再执行
    /// </summary>
    private static async Task InvokeOnUiAsync(Action action, CancellationToken cancellationToken)
    {
        var dispatcher = Application.Current?.Dispatcher
                         ?? throw new ControlException("not_ready", "BetterGI 还没有启动完成。");
        var operation = dispatcher.InvokeAsync(action);
        try
        {
            await operation.Task.WaitAsync(UiTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException) when (operation.Abort())
        {
            throw new ControlException("not_ready", "BetterGI 界面没有响应，操作没有执行。");
        }
        catch (TimeoutException)
        {
            // 已经开始执行，只能等它完成
            await operation.Task.ConfigureAwait(false);
        }
    }
}
