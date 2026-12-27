using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace BetterGenshinImpact.Helpers;

/// <summary>
/// 用普通权限打开别的程序和网页。BetterGI 是管理员，直接启动的程序也会是管理员。
/// 做法是借用桌面（资源管理器）的身份，和用户自己双击一样；桌面本来就是管理员时，打开的也是
/// </summary>
internal static class UserProcess
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint TokenAssignPrimary = 0x0001;
    private const uint TokenDuplicate = 0x0002;
    private const uint TokenQuery = 0x0008;
    private const uint TokenAdjustDefault = 0x0080;
    private const uint TokenAdjustSessionId = 0x0100;
    private const int SecurityImpersonation = 2;
    private const int TokenPrimary = 1;
    private const uint CreateUnicodeEnvironment = 0x0400;

    /// <summary>
    /// 启动一个程序
    /// </summary>
    /// <param name="path">完整路径</param>
    /// <param name="arguments">启动参数，不能带引号和空格</param>
    /// <returns>没有这个文件，或系统不让启动时为 false。不会改用管理员权限再试</returns>
    internal static bool TryStart(string path, params string[] arguments)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        try
        {
            if (RuntimeHelper.IsElevated)
            {
                StartAsDesktopUser(path, arguments);
            }
            else
            {
                using var process = Process.Start(path, arguments);
            }

            return true;
        }
        catch (Win32Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// 打开网页，或像双击一样打开一个文件。不能带参数
    /// </summary>
    internal static void Open(string target)
    {
        // 网址和路径里都不会有引号；有的话，引号后面的内容会变成 explorer 的另一个参数
        if (target.Contains('"'))
        {
            throw new ArgumentException("网址或路径里不能有引号", nameof(target));
        }

        // 引号要自己加。ArgumentList 只在有空格时才加，而 explorer 按逗号拆参数，装在名字带逗号的文件夹里就打不开了
        using var process = Process.Start("explorer.exe", $"\"{target}\"");
    }

    private static void StartAsDesktopUser(string path, string[] arguments)
    {
        nint process = 0, shellToken = 0, token = 0, environment = 0;
        try
        {
            // 没有桌面时进程编号是 0，下一步会失败
            _ = GetWindowThreadProcessId(GetShellWindow(), out var processId);
            process = OpenProcess(ProcessQueryLimitedInformation, false, processId);
            Check(process != 0);
            Check(OpenProcessToken(process, TokenDuplicate | TokenQuery, out shellToken));
            Check(DuplicateTokenEx(shellToken, TokenAssignPrimary | TokenDuplicate | TokenQuery | TokenAdjustDefault | TokenAdjustSessionId,
                0, SecurityImpersonation, TokenPrimary, out token));
            Check(CreateEnvironmentBlock(out environment, token, false));

            var commandLine = new StringBuilder($"\"{path}\"");
            foreach (var argument in arguments)
            {
                commandLine.Append(' ').Append(argument);
            }

            var startupInfo = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>() };
            Check(CreateProcessWithTokenW(token, 0, path, commandLine, CreateUnicodeEnvironment, environment,
                Path.GetDirectoryName(path), ref startupInfo, out var started));
            CloseHandle(started.Thread);
            CloseHandle(started.Process);
        }
        finally
        {
            if (environment != 0)
            {
                DestroyEnvironmentBlock(environment);
            }

            foreach (var handle in new[] { token, shellToken, process })
            {
                if (handle != 0)
                {
                    CloseHandle(handle);
                }
            }
        }
    }

    private static void Check(bool isOk)
    {
        if (!isOk)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Size;
        public string? Reserved;
        public string? Desktop;
        public string? Title;
        public int X, Y, Width, Height, WidthInChars, HeightInChars, FillAttribute, Flags;
        public short ShowWindow;
        public short Reserved2Size;
        public nint Reserved2, StandardInput, StandardOutput, StandardError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public nint Process, Thread;
        public int ProcessId, ThreadId;
    }

    [DllImport("user32.dll")]
    private static extern nint GetShellWindow();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(nint process, uint access, out nint token);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DuplicateTokenEx(nint token, uint access, nint attributes, int impersonationLevel, int tokenType, out nint newToken);

    [DllImport("userenv.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateEnvironmentBlock(out nint environment, nint token, [MarshalAs(UnmanagedType.Bool)] bool inherit);

    [DllImport("userenv.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyEnvironmentBlock(nint environment);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessWithTokenW(nint token, uint logonFlags, string application, StringBuilder commandLine, uint creationFlags,
        nint environment, string? directory, ref StartupInfo startupInfo, out ProcessInformation processInformation);
}
