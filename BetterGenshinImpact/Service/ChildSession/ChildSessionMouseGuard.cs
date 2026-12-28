using System;
using System.Runtime.InteropServices;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.View.Controls.ChildSession;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.Service.ChildSession;

/// <summary>
/// 游戏在分身里移动鼠标时，远程桌面控件会把主桌面的鼠标也带过去（鼠标停在分身窗口上时）。
/// 用户让 AI 在分身里操作时关掉这个行为；没选时不碰，和官方一样。要在连接之前设，连上以后再改不生效
/// </summary>
internal static class ChildSessionMouseGuard
{
    private const string PropertyName = "IgnoreServerGeneratedMouseMoves";

    internal static void Attach(RdpActiveXHost host, ILogger logger)
    {
        host.ConnectionStarting += (_, _) => Apply(host, logger);
    }

    private static void Apply(RdpActiveXHost host, ILogger logger)
    {
        var isWanted = AiDesktop.Instance.IsChild;
        try
        {
            if (host.GetOcx() is not IExtendedSettings settings || (settings.get_Property(PropertyName) is true) == isWanted)
            {
                return;
            }

            object value = isWanted;
            settings.set_Property(PropertyName, ref value);
            logger.LogInformation("桌面分身：主桌面鼠标不跟着分身移动，设为 {Wanted}，读回 {Actual}", isWanted, settings.get_Property(PropertyName));
        }
        catch (Exception exception) when (exception is COMException or InvalidCastException)
        {
            logger.LogWarning(exception, "桌面分身：这台电脑的远程桌面控件不支持“鼠标不跟着移动”。AI 操作时，请不要把鼠标停在分身窗口上");
        }
    }

    /// <summary>IMsRdpExtendedSettings。上游那份声明是私有的，这里只声明用到的</summary>
    [ComImport]
    [Guid("302D8188-0052-4807-806A-362B628F9AC5")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IExtendedSettings
    {
        void set_Property([In, MarshalAs(UnmanagedType.BStr)] string propertyName, [In, MarshalAs(UnmanagedType.Struct)] ref object value);

        [return: MarshalAs(UnmanagedType.Struct)]
        object get_Property([In, MarshalAs(UnmanagedType.BStr)] string propertyName);
    }
}
