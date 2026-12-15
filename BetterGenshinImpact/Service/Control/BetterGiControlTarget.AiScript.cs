using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.Runtime;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.Service.Control;

/// <summary>
/// AI 脚本的保存、运行和取截图
/// </summary>
internal sealed partial class BetterGiControlTarget
{
    private readonly AiScriptStore _aiScripts = new(Global.Absolute(@"User\McpScripts"));

    public ControlAiScriptSaved SaveAiScript(ControlAiScript script, IReadOnlyList<string> notes)
    {
        try
        {
            return _aiScripts.Save(script, notes);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new ControlException("save_failed", $"AI 脚本没能保存：{exception.Message}");
        }
    }

    public ControlFrame GetAiScriptSnap(int index)
    {
        var image = _scriptRunner.GetAiScriptSnap(index)
                    ?? throw new ControlException("snap_not_found", "最近一次 AI 脚本运行没有这张截图。编号从 0 开始，见运行结果的 snaps。");
        return ToFrame(image.Observation);
    }

    /// <summary>
    /// 运行 AI 脚本。和动作一样占用任务锁、用同一个执行器，所以急停、取消、失焦都能停下它；
    /// 和脚本一样启动后立即返回，结果从状态里查。别的脚本停着等交接时不能运行
    /// </summary>
    private async Task<ControlRun> RunAiScriptAsync(string name, CancellationToken cancellationToken)
    {
        var (script, notes) = _aiScripts.Load(name);
        var runtime = TaskContext.Instance().Runtime
                      ?? throw new ControlException("game_not_attached", "BetterGI 还没有连接游戏，请在 BetterGI 首页点“启动”。");
        if (runtime.Kind != GameRuntimeKind.Win32Window)
        {
            throw new ControlException("unsupported_game", "AI 脚本只支持本机运行的原神窗口，不支持云原神网页版。");
        }

        ControlRun? run = null;
        // 检查和占用任务锁在 UI 线程的同一次调用里完成，与启动配置组互斥
        await InvokeOnUiAsync(() =>
        {
            EnsureCanStart();
            if (!TaskControl.TaskSemaphore.Wait(0))
            {
                throw new ControlException("busy", "BetterGI 正在执行任务或另一个动作，AI 脚本没有运行。");
            }

            _actionOwnsTaskLock = true;
            try
            {
                var (game, executor) = GetActions(runtime);
                EnsureCanAct(game, runtime);
                _permission.MarkUsed();
                _runningExecutor = executor;
                run = _scriptRunner.RunAiScript(script.Name!, notes, async progress =>
                {
                    try
                    {
                        await executor.RunScriptAsync(script.Steps!, progress).ConfigureAwait(false);
                    }
                    finally
                    {
                        ReleaseActionLock();
                    }
                });
            }
            catch
            {
                ReleaseActionLock();
                throw;
            }
        }, cancellationToken).ConfigureAwait(false);

        logger.LogInformation("控制口：运行 AI 脚本 {Name}，共 {Steps} 步", script.Name, script.Steps!.Count);
        return run!;
    }

    private void ReleaseActionLock()
    {
        _runningExecutor = null;
        _actionOwnsTaskLock = false;
        TaskControl.TaskSemaphore.Release();
    }

    /// <summary>AI 脚本不走 BetterGI 的暂停，要停下请取消</summary>
    private void EnsureNotAiScript()
    {
        if (_scriptRunner.Current is { Running: true, Kind: ControlScriptRunner.AiScriptKind })
        {
            throw new ControlException("not_paused", "正在运行的是 AI 脚本，不能暂停交接。要停下请取消任务，按下的键会全部抬起。");
        }
    }
}
