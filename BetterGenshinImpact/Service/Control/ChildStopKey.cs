using System;
using System.Threading;
using BetterGenshinImpact.Core.Simulator;
using Microsoft.Extensions.Logging;
using Vanara.PInvoke;

namespace BetterGenshinImpact.Service.Control;

/// <summary>
/// 在主桌面按 Ctrl+Alt+F12，停下分身里的 AI。
/// “停止当前脚本/独立任务”的快捷键默认没设，而且“键盘监听”那种只在游戏处于最前面时有效，游戏在分身里时主桌面按了没有反应。
/// 只轮询，不注册全局热键，不影响别的程序；用组合键是因为单按 F12 在浏览器里很常用
/// </summary>
/// <param name="isKeyDown">某个键现在有没有按下</param>
/// <param name="isChosen">用户是不是让 AI 在分身里操作</param>
/// <param name="stop">停下分身里的 AI</param>
internal sealed class ChildStopKey(Func<User32.VK, bool> isKeyDown, Func<bool> isChosen, Action stop, ILogger logger)
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(30);

    private bool _wasDown;

    internal static ChildStopKey Create(Func<bool> isChosen, Action stop, ILogger logger) => new(key => Simulation.IsKeyDown(key), isChosen, stop, logger);

    internal void Start(CancellationToken cancellationToken)
    {
        new Thread(() => Watch(cancellationToken)) { IsBackground = true, Name = "McpChildStopKey" }.Start();
    }

    private void Watch(CancellationToken cancellationToken)
    {
        var hasFailed = false;
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                Check();
                hasFailed = false;
            }
            catch (Exception exception)
            {
                // 漏出这个线程，整个 BetterGI 会退出。接着看，连着出错只记第一次
                if (!hasFailed)
                {
                    hasFailed = true;
                    logger.LogError(exception, "看急停键 Ctrl+Alt+F12 时出错，会接着看");
                }
            }

            Thread.Sleep(PollInterval);
        }
    }

    /// <summary>看一次。一直按着只算一次</summary>
    internal void Check()
    {
        var isDown = isChosen() && isKeyDown(User32.VK.VK_F12) && isKeyDown(User32.VK.VK_CONTROL) && isKeyDown(User32.VK.VK_MENU);
        if (isDown && !_wasDown)
        {
            logger.LogWarning("按了 Ctrl+Alt+F12，停下桌面分身里的 AI");
            stop();
        }

        _wasDown = isDown;
    }
}
