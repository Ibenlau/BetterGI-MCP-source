using System;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BetterGenshinImpact.Service.Control;

/// <summary>
/// 控制口能不能用、AI 最近什么时候用过，给“MCP”页显示。只存在内存里
/// </summary>
public sealed partial class ControlActivity : ObservableObject
{
    public static ControlActivity Instance { get; } = new();

    /// <summary>控制口是否开着。管道名被另一个 BetterGI 占用时开不了</summary>
    [ObservableProperty]
    private bool _isReady;

    /// <summary>AI 最近一次操作的时间，本次运行中没用过时为 null</summary>
    [ObservableProperty]
    private DateTime? _lastUsedAt;

    /// <summary>记一次请求。查状态和连游戏不算：设置窗口、切号窗口也会这样做，不代表 AI 连上了</summary>
    internal void Mark(string? operation)
    {
        if (operation is not (ControlOperations.Status or ControlOperations.GameAttach))
        {
            LastUsedAt = DateTime.Now;
        }
    }
}
