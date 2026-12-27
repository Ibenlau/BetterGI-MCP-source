using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace BetterGenshinImpact.Service.Control;

/// <summary>看命名管道的对方还在不在</summary>
internal static class PipeConnection
{
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PeekNamedPipe(
        SafePipeHandle pipe,
        nint buffer,
        uint bufferSize,
        nint bytesRead,
        nint totalBytesAvailable,
        nint bytesLeftThisMessage);

    /// <summary>
    /// 对方是否还连着。不读走数据，对方退出或被强制结束后立即返回 false
    /// </summary>
    internal static bool IsAlive(SafePipeHandle pipe)
    {
        return PeekNamedPipe(pipe, 0, 0, 0, 0, 0);
    }
}
