using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Script;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.Runtime;

namespace BetterGenshinImpact.Service.Control;

// 迁到上游 .NET 10（refactor/20260930）时，控制口、动作和“MCP”页对下面这几个全局单例的依赖，只在这个文件里改。
// 上游在那边删掉了 TaskContext 和 CancellationContext，对照关系如下（按 2026-12-24 的 11829050da 核对，迁移前再看一遍）：
//
// - Runtime、IsAttached：TaskContext.Instance().Runtime 换成 GameRuntimeService.Current（从容器取这个单例）。
//   上游的任务改成由 TaskRunner 显式传入 GameRuntime；我们的动作本来就拿着自己的 runtime，这里只用来比对“现在连的还是不是它”。
// - Config：换成 ConfigService.Config，没加载时照旧抛异常。
// - CancelTask：换成 TaskStopService.StopAll(TaskStopReason.UserRequested)。
//   它自己接住回调的异常并记日志，不再抛 AggregateException。
// - IsCancellationRequested、IsManualStop：上游没有全局的取消状态了，每轮任务各有各的令牌。
//   要用 TaskStopService.Register 登记回调，自己记下这一轮收没收到停止、原因是不是 UserRequested，下一轮开始时清掉。
// - 任务锁：TaskControl.TaskSemaphore 那边还在，不用改。
//
// GameTask/Observation、GameTask/Recording、TaskHandoff.cs、AiNoticeWindow.xaml.cs 还直接用着这两个单例，迁移时要另外改。

/// <summary>
/// 控制口、动作和“MCP”页读写 BetterGI 全局状态的唯一入口。只转发，不缓存，也不加判断
/// </summary>
internal static class BgiHost
{
    /// <summary>当前运行环境。还没连上游戏时为 null</summary>
    internal static GameRuntime? Runtime => TaskContext.Instance().Runtime;

    /// <summary>是否连着游戏</summary>
    internal static bool IsAttached => TaskContext.Instance().IsInitialized;

    /// <summary>用户的配置</summary>
    internal static AllConfig Config => TaskContext.Instance().Config;

    /// <summary>这一轮任务已被取消，不管是谁取消的。任务结束清理后变回 false</summary>
    internal static bool IsCancellationRequested => CancellationContext.Instance.IsCancellationRequested;

    /// <summary>最近一轮任务是被主动停止的，例如用户点了停止、AI 取消了任务</summary>
    internal static bool IsManualStop => CancellationContext.Instance.IsManualStop;

    /// <summary>任务锁被占着，占用的可能是任务，也可能是动作</summary>
    internal static bool IsTaskLockHeld => TaskControl.TaskSemaphore.CurrentCount == 0;

    /// <summary>主动停止正在运行的任务，与用户点停止相同。取消时的回调出错会抛出 AggregateException，令牌仍然已经取消</summary>
    internal static void CancelTask() => CancellationContext.Instance.ManualCancel();

    /// <summary>占用任务锁，不等待。返回是否占到，占到后要用 <see cref="ReleaseTaskLock"/> 放开</summary>
    internal static bool TryTakeTaskLock() => TaskControl.TaskSemaphore.Wait(0);

    /// <inheritdoc cref="TryTakeTaskLock"/>
    internal static Task<bool> TryTakeTaskLockAsync(CancellationToken cancellationToken) => TaskControl.TaskSemaphore.WaitAsync(0, cancellationToken);

    /// <summary>放开任务锁</summary>
    internal static void ReleaseTaskLock() => TaskControl.TaskSemaphore.Release();
}
