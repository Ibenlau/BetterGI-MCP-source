using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Vanara.PInvoke;

namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>
/// 按下和抬起按键，保证按下的键最后一定会抬起。
/// 锁屏或弹出管理员确认框时，Windows 不让程序发按键，抬键会失败；没抬起的键记在这里反复再试，直到成功。
/// 动作结束后也要接着试，所以全程序共用一份，不跟着某个动作
/// </summary>
/// <param name="down">按下</param>
/// <param name="up">抬起</param>
/// <param name="getLogger">取日志</param>
internal sealed class KeyReleaser(Action<User32.VK> down, Action<User32.VK> up, Func<ILogger> getLogger)
{
    private static readonly TimeSpan RetryInterval = TimeSpan.FromMilliseconds(100);

    private readonly object _lock = new();
    private readonly HashSet<User32.VK> _stuck = [];
    private bool _isRetrying;

    /// <summary>按下。发不出去时抛出异常</summary>
    internal void Press(User32.VK key)
    {
        lock (_lock)
        {
            // 又要按住它了，不能再替上一次抬起
            _stuck.Remove(key);
            down(key);
        }
    }

    /// <summary>抬起。不抛异常，抬不起来就在后台再试</summary>
    internal void Release(User32.VK key)
    {
        lock (_lock)
        {
            if (TryRelease(key, out var problem) || _isRetrying)
            {
                return;
            }

            _isRetrying = true;
            _ = Task.Run(RetryAsync);
            Log(x => x.LogWarning("按键 {Key} 没能抬起，会一直再试：{Problem}", key, problem));
        }
    }

    /// <summary>程序退出时可能已经取不到日志。写不了就算了，不能让按键一直按着</summary>
    private void Log(Action<ILogger> write)
    {
        try
        {
            write(getLogger());
        }
        catch (Exception)
        {
            // 抬键比日志要紧
        }
    }

    private bool TryRelease(User32.VK key, out string? problem)
    {
        try
        {
            up(key);
            _stuck.Remove(key);
            problem = null;
            return true;
        }
        catch (Exception exception)
        {
            _stuck.Add(key);
            problem = exception.Message;
            return false;
        }
    }

    private async Task RetryAsync()
    {
        while (true)
        {
            await Task.Delay(RetryInterval).ConfigureAwait(false);
            lock (_lock)
            {
                foreach (var key in _stuck.ToList())
                {
                    TryRelease(key, out _);
                }

                if (_stuck.Count == 0)
                {
                    _isRetrying = false;
                    Log(x => x.LogInformation("没抬起的按键都已抬起"));
                    return;
                }
            }
        }
    }
}
