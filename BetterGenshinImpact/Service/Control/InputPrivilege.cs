using System;
using System.Runtime.InteropServices;
using BetterGenshinImpact.Helpers;
using Vanara.PInvoke;

namespace BetterGenshinImpact.Service.Control;

/// <summary>
/// 按键、鼠标送不送得进另一个程序。Windows 只让输入送到完整性级别不高于自己的程序，
/// 送不进去时 SendInput 照样返回成功，所以只能事先比较两边的级别
/// </summary>
internal static class InputPrivilege
{
    /// <summary>一个进程的完整性级别。读不到时为 null</summary>
    /// <param name="Level">0x2000 为普通权限，0x3000 为管理员</param>
    /// <param name="IsTokenDenied">进程打得开，但它的令牌拒绝访问</param>
    internal readonly record struct Reading(int? Level, bool IsTokenDenied = false);

    /// <summary>确定送不进去时才为 true，拿不准为 false</summary>
    internal static bool IsBlocked(int processId)
    {
        return !RuntimeHelper.IsElevated && IsBlocked(Read(Environment.ProcessId), Read(processId));
    }

    /// <remarks>
    /// 同一用户的管理员进程，有的读得到级别，有的在打开令牌时拒绝访问；普通权限的进程不会这样，所以也算级别更高。
    /// 连进程都打不开时不算：可能是属于别的用户，或刚好退出，说明不了级别高低
    /// </remarks>
    internal static bool IsBlocked(Reading self, Reading target)
    {
        return self.Level is { } level && (target.IsTokenDenied || target.Level > level);
    }

    internal static Reading Read(int processId)
    {
        using var process = Kernel32.OpenProcess(new ACCESS_MASK(Kernel32.ProcessAccess.PROCESS_QUERY_LIMITED_INFORMATION), false, (uint)processId);
        if (process.IsInvalid)
        {
            return default;
        }

        if (!AdvApi32.OpenProcessToken(process, AdvApi32.TokenAccess.TOKEN_QUERY, out var token))
        {
            return new Reading(null, Marshal.GetLastWin32Error() == Win32Error.ERROR_ACCESS_DENIED);
        }

        using (token)
        {
            // 标签里的 SID 指向同一块内存，读完才能释放
            const int size = 256;
            var label = Marshal.AllocHGlobal(size);
            try
            {
                if (!AdvApi32.GetTokenInformation(token, AdvApi32.TOKEN_INFORMATION_CLASS.TokenIntegrityLevel, label, size, out _))
                {
                    return default;
                }

                PSID sid = Marshal.ReadIntPtr(label);
                return new Reading((int)AdvApi32.GetSidSubAuthority(sid, (uint)AdvApi32.GetSidSubAuthorityCount(sid) - 1));
            }
            finally
            {
                Marshal.FreeHGlobal(label);
            }
        }
    }
}
