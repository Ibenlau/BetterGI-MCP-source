using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Observation;
using BetterGenshinImpact.Service.Control;
using BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests;
using Vanara.PInvoke;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Control;

/// <summary>
/// 控制口测试用的替身，只记下收到的请求，不碰 BetterGI 和游戏
/// </summary>
internal sealed class FakeControlTarget : IControlTarget
{
    public List<string> StartedGroups { get; } = [];

    public ControlCancelResult CancelResult { get; set; } = new(WasRunning: false, Stopped: true);

    public int CancelCount { get; private set; }

    public Exception? StartFailure { get; set; }

    public Exception? ShutdownFailure { get; set; }

    public ControlFrame? Frame { get; set; }

    public ControlFrameRequest? FrameRequest { get; private set; }

    /// <summary>设置后截图一直不返回，中止时完成</summary>
    public TaskCompletionSource? FrameAborted { get; set; }

    public TaskCompletionSource ShutdownCalled { get; } = new();

    public ControlStatus GetStatus() => new() { Version = "0.68.0", ProcessId = 4321, TaskRunning = true, Group = "每日" };

    public Task<ControlCancelResult> CancelTaskAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        CancelCount++;
        return Task.FromResult(CancelResult);
    }

    public List<string> Handoffs { get; } = [];

    public Task<ControlPauseResult> PauseTaskAsync(CancellationToken cancellationToken)
    {
        Handoffs.Add("pause");
        return Task.FromResult(new ControlPauseResult(true));
    }

    public Task<ControlPauseResult> ResumeTaskAsync(User32.VK? key, CancellationToken cancellationToken)
    {
        Handoffs.Add($"resume {key}");
        return Task.FromResult(new ControlPauseResult(false, ["界面没关"]));
    }

    public Task<ControlRun> StartGroupAsync(string name, CancellationToken cancellationToken)
    {
        if (StartFailure is not null)
        {
            return Task.FromException<ControlRun>(StartFailure);
        }

        StartedGroups.Add(name);
        return Task.FromResult(new ControlRun { Id = 1, Kind = ControlScriptRunner.GroupKind, Group = name, Running = true });
    }

    public ControlProjectRunRequest? RunRequest { get; private set; }

    public IReadOnlyList<string>? CountedNames { get; private set; }

    public Task<ControlRun> RunProjectAsync(ControlProjectRunRequest request, CancellationToken cancellationToken)
    {
        RunRequest = request;
        return Task.FromResult(new ControlRun { Id = 1, Kind = "pathing", Running = true });
    }

    public Task<ControlRun> CountItemsAsync(IReadOnlyList<string> names, CancellationToken cancellationToken)
    {
        CountedNames = names;
        return Task.FromResult(new ControlRun { Id = 1, Kind = "inventory", Running = true });
    }

    public ControlAiScript? SavedScript { get; private set; }

    public Task<ControlAiScriptSaved> SaveAiScriptAsync(ControlAiScript script, ControlAiScriptParts parts, CancellationToken cancellationToken)
    {
        var (checkedScript, notes) = ControlInput.CheckAiScript(script, new AiScriptAssets());
        SavedScript = checkedScript;
        return Task.FromResult(new ControlAiScriptSaved(checkedScript.Name!, false, checkedScript.Steps!.Count, notes.Count > 0 ? notes : null));
    }

    public ControlFrame GetAiScriptSnap(int index) => Frame ?? throw new ControlException("snap_not_found", "没有这张截图。");

    public List<string> Records { get; } = [];

    public Task<ControlRecording> StartRecordingAsync(string? name, CancellationToken cancellationToken)
    {
        Records.Add($"start {name}");
        return Task.FromResult(new ControlRecording { Enabled = true, Active = true });
    }

    public ControlRecording MarkRecording(string? message)
    {
        Records.Add($"mark {message}");
        return new ControlRecording { Enabled = true, Active = true };
    }

    public Task<ControlRecordStopped> StopRecordingAsync() => Task.FromException<ControlRecordStopped>(new ControlException("not_recording", "现在没有在录。"));

    public ControlRecordStopped RebuildRecording(string? session)
    {
        Records.Add($"rebuild {session}");
        return new ControlRecordStopped(session ?? "最近", 0, null);
    }

    public ControlSubscription SubscribeRoutes() => new() { Id = 1, Running = true };

    /// <summary>为 null 时连不上：游戏没有打开</summary>
    public ControlAttachResult? AttachResult { get; set; }

    public Task<ControlAttachResult> AttachGameAsync(CancellationToken cancellationToken)
    {
        return AttachResult is { } result
            ? Task.FromResult(result)
            : Task.FromException<ControlAttachResult>(new ControlException("game_not_running", "游戏没有打开。"));
    }

    public async Task<ControlFrame> GetFrameAsync(ControlFrameRequest request, CancellationToken cancellationToken)
    {
        FrameRequest = request;
        if (FrameAborted is not null)
        {
            await using var registration = cancellationToken.Register(() => FrameAborted.TrySetResult());
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        return Frame ?? throw new ControlException("game_not_attached", "还没有连接游戏。");
    }

    /// <summary>设置后用真正的执行器执行动作</summary>
    public FakeActionGame? Game
    {
        set => _executor = new GameActionExecutor(value!);
    }

    public GameAction? Action { get; private set; }

    private GameActionExecutor? _executor;

    public async Task<ControlActResult> ActAsync(GameAction action, int? clientProcessId, CancellationToken disconnected)
    {
        Action = action;
        if (_executor is null)
        {
            return new ControlActResult { Completed = true, Details = new Dictionary<string, object?> { ["yawAfter"] = null } };
        }

        var outcome = await _executor.RunAsync(action, disconnected);
        return new ControlActResult { Completed = outcome.Completed, StopReason = outcome.StopReason, Details = outcome.Details };
    }

    public ControlReleaseResult Release() => new(_executor?.Stop(ActionStopReasons.Released) == true, []);

    public int StopCount { get; private set; }

    public void StopByUser() => StopCount++;

    public Task EnsureCanShutdownAsync(CancellationToken cancellationToken)
    {
        return ShutdownFailure is null ? Task.CompletedTask : Task.FromException(ShutdownFailure);
    }

    public void Shutdown() => ShutdownCalled.TrySetResult();
}
