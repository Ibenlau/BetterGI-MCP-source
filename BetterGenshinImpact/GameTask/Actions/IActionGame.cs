using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Simulator.Extensions;
using BetterGenshinImpact.GameTask.Observation;
using OpenCvSharp;
using Vanara.PInvoke;

namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>
/// 动作要用到的游戏输入和画面。与执行逻辑分开，便于不启动主程序就能测试
/// </summary>
internal interface IActionGame
{
    /// <summary>鼠标转动镜头时，1 度大约对应多少像素的初始估计</summary>
    double InitialCountsPerDegree { get; }

    /// <summary>
    /// 现在能否继续操作。会在看护线程上每 20 毫秒调用一次，不能阻塞
    /// </summary>
    /// <returns>停止原因，见 <see cref="ActionStopReasons"/>；可以继续时为 null</returns>
    string? GetStopReason();

    /// <summary>用户给 AI 选了哪一档权限，决定哪些点击要拦</summary>
    AiAccessLevel Access { get; }

    /// <summary>游戏动作对应的按键，由用户的键位决定。没有绑定按键时返回 null</summary>
    User32.VK? GetKey(GIActions action);

    /// <summary>按下按键，含鼠标键</summary>
    void KeyDown(User32.VK key);

    /// <summary>抬起按键，含鼠标键。会在看护线程上调用，不抛异常；一时抬不起来的由实现接着试</summary>
    void KeyUp(User32.VK key);

    /// <summary>转动镜头，单位为鼠标移动量，向右、向下为正</summary>
    void MoveCamera(int dx, int dy);

    /// <summary>把光标移到画面上的一点（0–1000，可以是小数）</summary>
    /// <returns>光标是否确实落在游戏窗口上</returns>
    bool MoveCursor(double x, double y);

    /// <summary>光标现在指着画面上的哪一点（0–1000）。下面不是游戏窗口时返回 null</summary>
    (int X, int Y)? GetCursor();

    /// <summary>光标有没有显示出来。操控角色时游戏会把它藏起来，打开界面、弹出窗口时才显示</summary>
    bool IsCursorVisible();

    /// <summary>是否有人值守。没有时 AI 拿不准也不问用户，自己查清楚再定</summary>
    bool IsAttended { get; }

    /// <summary>在光标所在处滚动滚轮，单位为格，向上为正</summary>
    void Scroll(int clicks);

    /// <summary>截一帧并读取状态</summary>
    FrameState ReadState();

    /// <summary>截一帧并只读取朝向，看不清时返回 null</summary>
    double? ReadYaw();

    /// <summary>按小地图认出自己在哪，认不出时为 null。只在没有路线在跑时用</summary>
    /// <param name="map">地图名称</param>
    MapPoint? ReadPosition(string map);

    /// <summary>识别画面上的文字</summary>
    /// <param name="area">只认这一块，比认整张快得多；不给就认整张。坐标都是在整张画面里的位置</param>
    IReadOnlyList<ScreenText> ReadTexts(FrameArea? area = null);

    /// <summary>在画面的一块区域里找识别图</summary>
    ImageMatch FindImage(Mat image, FrameArea area);

    /// <summary>右上角有没有时钟页那种白色关闭按钮</summary>
    bool HasCloseButton();

    /// <summary>左上角有没有圆形返回按钮。从大世界按 Esc 打开的界面里，只有派蒙菜单有它</summary>
    bool HasReturnButton();

    /// <summary>画面上有没有退出秘境的红色门。官方“返回主界面”在秘境里按 Esc 弹出它，马上就点</summary>
    bool HasExitDoor();

    /// <summary>取一份很小的灰度缩略图，用来比较画面有没有变化</summary>
    byte[] ReadThumbnail();

    /// <summary>取一份细一些的灰度图，大小见 <see cref="ActionTools.DetailWidth"/>，用来看细线、小图标这类小变化</summary>
    byte[] ReadDetailThumbnail();

    /// <summary>取一帧灰度画面，大小为 <see cref="TargetTracker.FrameSize"/>，由调用方释放</summary>
    Mat ReadGrayFrame();

    /// <summary>截一帧，找按 V 之后地上的导航星光</summary>
    /// <param name="fromAbove">镜头是不是压到底往下看的</param>
    GuideTrail ReadGuideTrail(bool fromAbove = false);

    /// <summary>从头顶往下看时截一帧，圈出认到的星光，角上附放大的小地图。不画网格：镜头随后会回正，图上的坐标用不了</summary>
    Task<GameObservation> ObserveGuideAsync(GuideTrail trail, CancellationToken cancellationToken);

    /// <summary>左上角任务栏的文字，按从上到下排，含“高处 30m”这样的距离行</summary>
    IReadOnlyList<string> ReadQuestLines();

    /// <summary>截一帧，附网格和状态，供客户端查看</summary>
    /// <param name="imageCount">这次动作一共要附几张图，用来分配大小</param>
    /// <param name="cancellationToken">取消令牌</param>
    Task<GameObservation> ObserveAsync(int imageCount, CancellationToken cancellationToken);

    /// <summary>截一帧，缩成环顾拼图里的一格，由调用方释放。不画网格：看完要先转过去，格子里的坐标用不了</summary>
    Mat ReadAroundTile();

    /// <summary>截一帧读取状态，但附的图换成拼好的环顾图</summary>
    /// <param name="tiles">每个方向一格</param>
    /// <param name="captions">每格上方的字</param>
    /// <param name="cancellationToken">取消令牌</param>
    Task<GameObservation> ObserveAroundAsync(IReadOnlyList<Mat> tiles, IReadOnlyList<string> captions, CancellationToken cancellationToken);

    /// <summary>自动战斗，打完或到时间就停</summary>
    Task FightAsync(TimeSpan duration, CancellationToken cancellationToken);

    /// <summary>传送到符合说法的传送点中最近的一个</summary>
    /// <param name="to">去哪里，见 <see cref="TeleportTargets.Find"/></param>
    /// <param name="chosen">选定传送点、还没动身时调用：落地就进剧情的，等不到它做完</param>
    /// <param name="cancellationToken">取消令牌</param>
    Task TeleportAsync(string to, Action<TeleportResult> chosen, CancellationToken cancellationToken);

    /// <summary>跑一条路线，没走完时抛出异常</summary>
    /// <param name="file">路线文件的完整路径</param>
    /// <param name="cancellationToken">取消令牌</param>
    Task FollowPathAsync(string file, CancellationToken cancellationToken);

    /// <summary>某一帧当时的界面，太旧或不存在时返回 null</summary>
    string? GetFrameScene(long frameId);
}

/// <summary>
/// 画面上的一段文字，坐标为 0–1000
/// </summary>
/// <param name="Text">文字</param>
/// <param name="Left">左边界</param>
/// <param name="Top">上边界</param>
/// <param name="Right">右边界</param>
/// <param name="Bottom">下边界</param>
internal readonly record struct ScreenText(string Text, int Left, int Top, int Right, int Bottom);
