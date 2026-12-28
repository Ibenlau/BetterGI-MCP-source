using BetterGenshinImpact.Helpers;
using System;
using System.Diagnostics;
using System.Security.Principal;

namespace BetterGenshinImpact.Service.Instance;

public enum BetterGiInstanceType
{
    Primary,
    ChildSession,
    WebView
}

public sealed class InstanceContext
{
    internal InstanceContext(
        BetterGiInstanceType instanceType,
        string rootPipeName,
        int? rootSessionId,
        string? instanceName = null)
    {
        InstanceType = instanceType;
        InstanceName = instanceType == BetterGiInstanceType.WebView ? instanceName : null;
        RootPipeName = rootPipeName;
        RootSessionId = rootSessionId;
        ProcessId = Environment.ProcessId;
        WindowsSessionId = Process.GetCurrentProcess().SessionId;
        StartedAt = DateTimeOffset.UtcNow;
    }

    public BetterGiInstanceType InstanceType { get; }

    /// <summary>
    /// 网页版实例的实例名（已校验、已去除首尾空白），其他实例为 null
    /// </summary>
    public string? InstanceName { get; }

    public bool IsWebView => InstanceType == BetterGiInstanceType.WebView;

    public string RootPipeName { get; }

    public int? RootSessionId { get; private set; }

    public int ProcessId { get; }

    public int WindowsSessionId { get; }

    public DateTimeOffset StartedAt { get; }

    public bool IsRoot => InstanceType == BetterGiInstanceType.Primary;

    internal void SetRootSessionId(int rootSessionId)
    {
        RootSessionId = rootSessionId;
    }

    public InstanceEndpoint ToEndpoint()
    {
        return new InstanceEndpoint
        {
            InstanceType = InstanceType,
            ProcessId = ProcessId,
            WindowsSessionId = WindowsSessionId,
            StartedAt = StartedAt,
            InstanceName = InstanceName
        };
    }
}

public sealed class InstanceEndpoint
{
    public BetterGiInstanceType InstanceType { get; init; }

    public int ProcessId { get; init; }

    public int WindowsSessionId { get; init; }

    public DateTimeOffset StartedAt { get; init; }

    /// <summary>
    /// 网页版实例的实例名，其他实例为 null。只用于识别和展示，同名互斥由实例名互斥体保证
    /// </summary>
    public string? InstanceName { get; init; }
}

internal static class InstancePipeNames
{
    internal static string ForCurrentUser()
    {
        return ForUserSid(GetCurrentUserSid());
    }

    /// <summary>
    /// 供 MCP 服务端连接的控制管道
    /// </summary>
    internal static string ControlForCurrentUser()
    {
        return ControlForUserSid(GetCurrentUserSid(), LabMode.IsEnabled);
    }

    /// <summary>桌面分身里那份 BetterGI 的控制管道。同时只会有一个分身</summary>
    internal static string ChildControlForCurrentUser()
    {
        return ControlForUserSid(GetCurrentUserSid(), LabMode.IsEnabled, isChild: true);
    }

    internal static string ControlForUserSid(string userSid, bool isLabMode, bool isChild = false)
    {
        return $"{LabMode.SystemNamePrefix(isLabMode)}.v2.user-{userSid}.control{(isChild ? ".child" : string.Empty)}";
    }

    private static string GetCurrentUserSid()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var userSid = identity.User
                      ?? throw new InvalidOperationException("无法取得当前 Windows 用户 SID。");
        return userSid.Value;
    }

    internal static string ForUserSid(string userSid)
    {
        return ForUserSid(userSid, LabMode.IsEnabled);
    }

    /// <summary>
    /// 隔离模式使用单独的根管道，避免启动请求被转发给另一份 BetterGI
    /// </summary>
    internal static string ForUserSid(string userSid, bool isLabMode)
    {
        return $"{LabMode.SystemNamePrefix(isLabMode)}.v2.user-{userSid}.root";
    }
}
