using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Script.Utils;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Observation;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.Service.I18n;
using BetterGenshinImpact.Service.Instance;
using BetterGenshinImpact.View.Windows;
using BetterGenshinImpact.ViewModel.Pages;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace BetterGenshinImpact.Service.Control;

/// <summary>
/// AI 脚本的保存、运行和取截图
/// </summary>
internal sealed partial class BetterGiControlTarget
{
    /// <summary>
    /// 核对用的拼图最多多少字节。同一个答复里还有每一步的调整说明和三份名单，最多有两三百 KB，所以只用一半；
    /// 装不下时整个答复都发不出去
    /// </summary>
    internal const int MaxPreviewBytes = InstanceIpcProtocol.MaxPayloadLength / 2 / 4 * 3;

    private readonly AiScriptStore _aiScripts = new(Global.Absolute(@"User\McpScripts"));

    /// <summary>都只是排到 UI 线程，马上返回：不能让脚本的结果等弹窗</summary>
    private readonly ScriptStopNotice _stopNotice = new(logger, I18nService.Instance.Translate,
        (message, nextStep) => PostToUi(() => AiNoticeWindow.Open(message, nextStep), logger),
        () => PostToUi(AiNoticeWindow.CloseCurrent, logger));

    public async Task<ControlAiScriptSaved> SaveAiScriptAsync(ControlAiScript script, ControlAiScriptParts parts, CancellationToken cancellationToken)
    {
        try
        {
            if (parts.IsEmpty)
            {
                return _aiScripts.Save(script);
            }

            var (images, preview) = await CropImagesAsync(parts.Images ?? [], cancellationToken).ConfigureAwait(false);
            var root = MapPathingViewModel.PathJsonPath;
            var files = new AiScriptFiles
            {
                Commands = parts.Commands ?? [],
                Paths = (parts.Paths ?? []).ToDictionary(x => x.Key, x =>
                {
                    var (folder, file) = ControlRunInput.ResolveRoute(root, x.Value);
                    // 用户给这个文件夹写过的覆盖设置一并带上，和直接跑这条路线时一样
                    return JsonMerger.getMergePathingJson(Path.Combine(root, folder, file));
                }),
                Images = images
            };
            return _aiScripts.Save(script, files) with { Preview = preview };
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new ControlException("save_failed", $"AI 脚本没能保存：{exception.Message}");
        }
    }

    /// <summary>从当前画面上裁识别图。顺便拼成一张带回去，模型看得到有没有裁准</summary>
    private async Task<(Dictionary<string, byte[]> Images, string? Preview)> CropImagesAsync(IReadOnlyDictionary<string, int[]> regions, CancellationToken cancellationToken)
    {
        if (regions.Count == 0)
        {
            return ([], null);
        }

        var runtime = await GetRuntimeAsync(cancellationToken).ConfigureAwait(false);
        IReadOnlyList<Mat> crops;
        try
        {
            crops = await Task.Run(() => _frameObserver.CropImages(runtime, regions.Values.Select(x => new FrameArea(x[0], x[1], x[2], x[3]))), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (InvalidOperationException exception)
        {
            throw new ControlException("capture_failed", $"截图失败：{exception.Message}没有保存。");
        }

        try
        {
            using var sheet = new Mat(crops.Sum(x => x.Height + 6), crops.Max(x => x.Width), crops[0].Type(), Scalar.Magenta);
            var top = 0;
            foreach (var crop in crops)
            {
                using var place = new Mat(sheet, new Rect(0, top, crop.Width, crop.Height));
                crop.CopyTo(place);
                top += crop.Height + 6;
            }

            return (regions.Keys.Zip(crops).ToDictionary(x => x.First, x => x.Second.ToBytes()),
                Convert.ToBase64String(FrameRenderer.EncodeJpeg(sheet, MaxPreviewBytes, out _)));
        }
        finally
        {
            foreach (var crop in crops)
            {
                crop.Dispose();
            }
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
    /// <param name="name">脚本名称</param>
    /// <param name="fromStep">从第几步开始，1 为从头</param>
    /// <param name="cancellationToken">取消令牌</param>
    private async Task<ControlRun> RunAiScriptAsync(string name, int fromStep, CancellationToken cancellationToken)
    {
        var (script, notes, assets) = _aiScripts.Load(name);
        var isStarted = false;
        try
        {
            var run = await StartAiScriptAsync(script, notes, assets, fromStep, cancellationToken).ConfigureAwait(false);
            isStarted = true;
            return run;
        }
        finally
        {
            // 运行起来以后由它自己释放
            if (!isStarted)
            {
                assets.Dispose();
            }
        }
    }

    private async Task<ControlRun> StartAiScriptAsync(ControlAiScript script, IReadOnlyList<string> notes, AiScriptAssets assets, int fromStep,
        CancellationToken cancellationToken)
    {
        if (fromStep > script.Steps!.Count)
        {
            throw new ControlException("invalid_request", $"脚本只有 {script.Steps.Count} 步，不能从第 {fromStep} 步开始。");
        }

        var runtime = await GetRuntimeAsync(cancellationToken).ConfigureAwait(false);
        if (runtime.Kind != GameRuntimeKind.Win32Window)
        {
            throw new ControlException("unsupported_game", "AI 脚本只支持本机运行的原神窗口，不支持云原神网页版。");
        }

        await BringGameToFrontAsync(runtime, cancellationToken).ConfigureAwait(false);

        ControlRun? run = null;
        // 检查和占用任务锁在 UI 线程的同一次调用里完成，与启动配置组互斥
        await InvokeOnUiAsync(() =>
        {
            EnsureCanStart();
            if (!BgiHost.TryTakeTaskLock())
            {
                throw new ControlException("busy", "BetterGI 正在执行任务或另一个动作，AI 脚本没有运行。");
            }

            _actionOwnsTaskLock = true;
            PartyRecord.Forget(RunnerContext.Instance);
            try
            {
                var (game, executor) = GetActions(runtime);
                EnsureCanAct(game, runtime);
                game.SmallImages = false; // 脚本的截图事后才看，留清楚的
                _permission.MarkUsed();
                _stopNotice.Close();
                _runningExecutor = executor;
                run = _scriptRunner.RunAiScript(script.Name!, notes, async progress =>
                {
                    try
                    {
                        await executor.RunScriptAsync(script.Steps, progress, assets, fromStep).ConfigureAwait(false);
                    }
                    finally
                    {
                        ReleaseActionLock();
                        assets.Dispose();
                        // 出错结束的也要提醒，所以放在这里
                        _stopNotice.Report(script.Name!, progress, AiAttendance.Instance.IsAttended);
                    }
                });
            }
            catch
            {
                ReleaseActionLock();
                throw;
            }
        }, cancellationToken).ConfigureAwait(false);

        logger.LogInformation("控制口：运行 AI 脚本 {Name}，共 {Steps} 步，从第 {From} 步开始", script.Name, script.Steps.Count, fromStep);
        return run!;
    }

    private void ReleaseActionLock()
    {
        _runningExecutor = null;
        PartyRecord.Forget(RunnerContext.Instance);
        _actionOwnsTaskLock = false;
        BgiHost.ReleaseTaskLock();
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
