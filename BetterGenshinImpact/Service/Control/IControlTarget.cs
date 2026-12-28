using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.GameTask.Actions;
using Vanara.PInvoke;

namespace BetterGenshinImpact.Service.Control;

/// <summary>
/// 控制口实际操作的对象。与传输和协议分开，便于测试和以后更换传输方式。
/// </summary>
internal interface IControlTarget
{
    /// <summary>读取当前状态</summary>
    ControlStatus GetStatus();

    /// <summary>取消当前任务，最多等待 <paramref name="timeout"/></summary>
    Task<ControlCancelResult> CancelTaskAsync(TimeSpan timeout, CancellationToken cancellationToken);

    /// <summary>让正在运行的任务停在原地，之后可以操控角色。停不住时抛出 <see cref="ControlException"/></summary>
    Task<ControlPauseResult> PauseTaskAsync(CancellationToken cancellationToken);

    /// <summary>让停着的任务继续</summary>
    /// <param name="key">继续之前先按一下的键，不需要时为 null</param>
    /// <param name="cancellationToken">控制口关闭时触发</param>
    Task<ControlPauseResult> ResumeTaskAsync(User32.VK? key, CancellationToken cancellationToken);

    /// <summary>启动配置组，启动后立即返回，不等待执行完成</summary>
    Task<ControlRun> StartGroupAsync(string name, CancellationToken cancellationToken);

    /// <summary>临时运行路线或脚本，参数的格式已经过校验。启动后立即返回</summary>
    Task<ControlRun> RunProjectAsync(ControlProjectRunRequest request, CancellationToken cancellationToken);

    /// <summary>打开背包数物品，启动后立即返回</summary>
    Task<ControlRun> CountItemsAsync(IReadOnlyList<string> names, CancellationToken cancellationToken);

    /// <summary>检查并保存 AI 脚本，有附带内容时存成脚本包</summary>
    Task<ControlAiScriptSaved> SaveAiScriptAsync(ControlAiScript script, ControlAiScriptParts parts, CancellationToken cancellationToken);

    /// <summary>取最近一次 AI 脚本运行时截下的图。没有时抛出 <see cref="ControlException"/></summary>
    ControlFrame GetAiScriptSnap(int index);

    /// <summary>开始自动录制。没打开开关、已经在录时抛出 <see cref="ControlException"/></summary>
    Task<ControlRecording> StartRecordingAsync(string? name, CancellationToken cancellationToken);

    /// <summary>在录制中做标记</summary>
    ControlRecording MarkRecording(string? message);

    /// <summary>停止录制，马上返回，脚本包在后台整理</summary>
    Task<ControlRecordStopped> StopRecordingAsync();

    /// <summary>重新整理以前的记录，不给名称时为最近一次。马上返回，在后台整理</summary>
    ControlRecordStopped RebuildRecording(string? session);

    /// <summary>下载并订阅采集路线，启动后立即返回</summary>
    ControlSubscription SubscribeRoutes();

    /// <summary>连上已经打开的游戏。游戏没打开、用户急停或主动停止过时抛出 <see cref="ControlException"/></summary>
    Task<ControlAttachResult> AttachGameAsync(CancellationToken cancellationToken);

    /// <summary>截取游戏画面并读取状态，参数已经过校验。现在不能截图时抛出 <see cref="ControlException"/></summary>
    Task<ControlFrame> GetFrameAsync(ControlFrameRequest request, CancellationToken cancellationToken);

    /// <summary>做一个动作，参数已经过校验。现在不能做时抛出 <see cref="ControlException"/></summary>
    /// <param name="action">动作</param>
    /// <param name="clientProcessId">客户端进程，用来保证同一时间只有一个客户端在操控</param>
    /// <param name="disconnected">客户端断开时触发</param>
    Task<ControlActResult> ActAsync(GameAction action, int? clientProcessId, CancellationToken disconnected);

    /// <summary>停止正在做的动作并抬起所有按键</summary>
    ControlReleaseResult Release();

    /// <summary>用户急停：停下动作和任务，不再允许操控。不等任务停完就返回</summary>
    void StopByUser();

    /// <summary>检查现在能否退出，不能时抛出 <see cref="ControlException"/></summary>
    Task EnsureCanShutdownAsync(CancellationToken cancellationToken);

    /// <summary>抬起按键、保存配置并正常退出</summary>
    void Shutdown();
}
