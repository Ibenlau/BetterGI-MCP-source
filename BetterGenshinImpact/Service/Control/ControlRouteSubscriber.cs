using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using BetterGenshinImpact.Core.Script;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.ViewModel.Pages;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;

namespace BetterGenshinImpact.Service.Control;

/// <summary>
/// 替用户订阅采集路线。更新仓库和导入都用脚本仓库原有的方法，与用户在界面上订阅结果一致。
/// 只下载文件，不操控角色，所以不占用任务锁，也不看急停
/// </summary>
internal sealed class ControlRouteSubscriber(ILogger logger)
{
    /// <summary>采材料用到的分类，是脚本仓库“地图追踪”下的文件夹名</summary>
    private static readonly string[] Categories = ["地方特产", "矿物", "食材与炼金"];

    private readonly object _lock = new();
    private volatile ControlSubscription? _current;
    private CancellationTokenSource? _cancellation;

    /// <summary>正在进行的，或最近一次的结果</summary>
    internal ControlSubscription? Current => _current;

    /// <summary>还没有路线的分类。导入会先清空原文件夹，所以已有路线的分类一律不动</summary>
    internal static IReadOnlyList<string> GetMissing(string pathingRoot)
    {
        return Categories.Where(x =>
        {
            var folder = Path.Combine(pathingRoot, x);
            return !Directory.Exists(folder) || !Directory.EnumerateFiles(folder, "*.json", SearchOption.AllDirectories).Any();
        }).ToList();
    }

    /// <summary>开始订阅，立即返回，结果从 <see cref="Current"/> 看</summary>
    internal ControlSubscription Start()
    {
        var repoUrl = ScriptRepoUpdater.ResolveRepoUrl(TaskContext.Instance().Config.ScriptConfig)
                      ?? throw new ControlException("repo_not_set", "用户在脚本仓库里选了“自定义”渠道，但没有填地址。请用户在 BetterGI 的脚本仓库里选好渠道。");
        lock (_lock)
        {
            if (_current is { Running: true })
            {
                throw new ControlException("busy", "正在下载采集路线，还没有完成。");
            }

            var missing = GetMissing(MapPathingViewModel.PathJsonPath);
            var started = new ControlSubscription { Id = (_current?.Id ?? 0) + 1, Running = missing.Count > 0 };
            _current = started;
            if (started.Running)
            {
                _cancellation = new CancellationTokenSource();
                _ = RunAsync(started, repoUrl, missing, _cancellation.Token);
            }

            return started;
        }
    }

    /// <summary>不再等待下载，也不导入。下载本身停不下来，会在后台下完，留给下次用</summary>
    /// <returns>取消时是否正在进行</returns>
    internal bool Cancel()
    {
        lock (_lock)
        {
            if (_current is not { Running: true })
            {
                return false;
            }

            _cancellation?.Cancel();
            return true;
        }
    }

    private async Task RunAsync(ControlSubscription started, string repoUrl, IReadOnlyList<string> missing, CancellationToken cancellationToken)
    {
        var finished = started with { Running = false };
        try
        {
            logger.LogInformation("控制口：开始下载脚本仓库，准备订阅 {Names}", string.Join("、", missing));
            await Task.Run(() => ScriptRepoUpdater.Instance.UpdateCenterRepoByGit(repoUrl, (text, _, _) =>
            {
                lock (_lock)
                {
                    // 取消后下载还在继续，不能把已经结束的状态改回去
                    if (!cancellationToken.IsCancellationRequested)
                    {
                        _current = started with { Progress = text };
                    }
                }
            }), CancellationToken.None).WaitAsync(cancellationToken).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();
            _current = started with { Progress = "正在导入路线" };
            // 一次导入几类时，每导完一类都会把还没导入的从订阅记录里清掉，所以一类一类来
            foreach (var path in missing.Select(x => JsonConvert.SerializeObject(new[] { $"pathing/{x}" })))
            {
                // 导入时会弹出界面提示，要在 UI 线程调用
                await Application.Current.Dispatcher.InvokeAsync(() => ScriptRepoUpdater.Instance.ImportScriptFromPathJson(path)).Task.Unwrap().ConfigureAwait(false);
            }

            var left = GetMissing(MapPathingViewModel.PathJsonPath);
            finished = finished with
            {
                Added = missing.Except(left).ToList(),
                Problem = left.Count > 0 ? $"脚本仓库里没有找到：{string.Join("、", left)}" : null
            };
            logger.LogInformation("控制口：已订阅 {Names}", string.Join("、", finished.Added));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            finished = finished with { Cancelled = true };
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "控制口：订阅采集路线失败");
            finished = finished with { Problem = $"{exception.Message}（可能是网络问题，可以稍后再试，或请用户在 BetterGI 的脚本仓库里换个渠道）" };
        }

        _current = finished;
    }
}
