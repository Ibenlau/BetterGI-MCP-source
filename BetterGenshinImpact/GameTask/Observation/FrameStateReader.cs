using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.Core.Recognition;
using BetterGenshinImpact.Core.Recognition.OCR;
using BetterGenshinImpact.GameTask.AutoPick.Assets;
using BetterGenshinImpact.GameTask.Common.BgiVision;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using BetterGenshinImpact.GameTask.Common.Map.MiniMap;
using BetterGenshinImpact.GameTask.Model.Area;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.Observation;

/// <summary>
/// 用 BetterGI 现有的画面识别读取状态
/// </summary>
internal sealed class FrameStateReader : IDisposable
{
    /// <summary>小地图朝向的最低置信度，与 CameraOrientation 判定为不可靠的界限一致</summary>
    private const double MinYawConfidence = 0.2;

    /// <summary>1080P 下相邻两个角色编号的纵向间距，实测值</summary>
    private const int SlotDistance = 91;

    /// <summary>小图标的识别对象，按图片和画面尺寸缓存</summary>
    private static readonly ConcurrentDictionary<(string File, Size Size), RecognitionObject> IconCache = new();

    /// <summary>最多缓存这么多。窗口每变一次大小就要另做一份，拖着边框改大小时会一路做下去</summary>
    private const int MaxCachedIcons = 16;

    private readonly object _yawLock = new();
    private bool _isDisposed;

    /// <summary>自带一份而不用 CameraOrientation 的共享实例：它有内部缓冲，不能与正在跑的任务同时使用</summary>
    private readonly Lazy<MiniMapPreprocessor> _miniMap = new();

    /// <summary>读取一帧的全部状态。里面有几处用官方的识字模型，用户正好在换模型时重读一遍</summary>
    /// <param name="region">1080P 以内的整张游戏画面</param>
    internal FrameState Read(ImageRegion region) => ScreenTextOcr.Retry(() => ReadOnce(region));

    private FrameState ReadOnce(ImageRegion region)
    {
        var scene = ReadScene(region, out var isBlank);
        var isPlaying = scene is FrameScenes.World or FrameScenes.Domain;
        var (prompt, promptY) = isPlaying ? ReadInteractPrompt(region) : scene == FrameScenes.Dialog ? ReadDialogOption(region) : default;
        return new FrameState
        {
            Scene = scene,
            Blank = isBlank,
            YawDeg = isPlaying ? ReadYaw(region.SrcMat) : null,
            InteractPrompt = prompt,
            InteractPromptY = promptY,
            ActiveCharacter = isPlaying ? ReadActiveCharacter(region) : null,
            Motion = isPlaying ? ReadMotion(region) : null,
            LowHealth = isPlaying && ReviveModalHelper.IsLowHealth(region.SrcMat) ? true : null
        };
    }

    /// <summary>看右下角的按键提示：攀爬时有空格和 X，滑翔时只有空格</summary>
    private static string? ReadMotion(ImageRegion region) => Bv.GetMotionStatus(region) switch
    {
        MotionStatus.Climb => FrameMotions.Climb,
        MotionStatus.Fly => FrameMotions.Glide,
        _ => null
    };

    /// <summary>只认在哪个界面，朝向、交互提示这些都不读</summary>
    /// <param name="region">1080P 以内的整张游戏画面</param>
    /// <param name="isBlank">画面是不是几乎是纯色</param>
    internal static string ReadScene(ImageRegion region, out bool isBlank)
    {
        isBlank = false;
        switch (Bv.WhichGameUi(region))
        {
            case GameUiCategory.Talk:
                return FrameScenes.Dialog;
            case GameUiCategory.BigMap:
                return FrameScenes.Map;
            case GameUiCategory.Main:
                // 死亡界面上派蒙图标还在，官方 0.68.1 起会把它认成主界面。这里排除掉，AI 看到的才是“倒下了”而不是“在大世界”
                return ReviveModalHelper.IsInReviveModal(region) ? FrameScenes.Defeated : FrameScenes.World;
        }

        // 认出界面之后才看是不是纯色，漆黑的洞穴里也有界面元素，不会误判
        if (IsSolidBackground(region.SrcMat, out var hasEmblem))
        {
            isBlank = !hasEmblem;
            return hasEmblem ? FrameScenes.Loading : FrameScenes.Unknown;
        }

        // 商店里卖的食物写着“复苏选中的角色”，会被当成复苏提示；复苏提示没有右上角的关闭按钮
        if ((Bv.IsInRevivePrompt(region) && !Bv.IsInAnyClosableUi(region)) || ReviveModalHelper.IsInReviveModal(region))
        {
            return FrameScenes.Defeated;
        }

        if (IsInDomain(region))
        {
            return FrameScenes.Domain;
        }

        if (Bv.IsInAnyClosableUi(region) || Bv.IsInPromptDialog(region) || HasReturnButton(region))
        {
            return FrameScenes.Menu;
        }

        // 画面半透明、只能看不能选的剧情没有“隐藏界面”按钮，上面认不出，改看左上角的对话记录图标
        if (HasReviewButton(region))
        {
            return FrameScenes.Dialog;
        }

        return HasConfirmAndCancel(region) ? FrameScenes.Menu : FrameScenes.Unknown;
    }

    /// <summary>
    /// 是不是在秘境里。官方拿带绿底的模板整块去比，退出图标后面的画面一亮就认不出，所以认不出时自己再比一次，只比圆圈里面。
    /// 真实的秘境截图 0.94，合成的各种亮度 99% 在 0.85 以上；375 张大世界、菜单、对话的截图最高 0.34
    /// </summary>
    private static bool IsInDomain(ImageRegion region)
    {
        if (Bv.IsInDomain(region))
        {
            return true;
        }

        using var icon = FindIcon(region, @"Common\Element", "in_domain.png", new Rect(12, 5, 90, 85), 0.7, true);
        // 官方的两道限制照样要过：图标那里一片纯白的不算，停在复苏提示里的不算
        return icon.IsExist() && !IsAllWhite(region.SrcMat, icon.ToRect()) && !Bv.IsInRevivePrompt(region);
    }

    /// <summary>正中和四角往里四分之一处是不是都是纯白，取点和官方一样</summary>
    private static bool IsAllWhite(Mat frame, Rect rect)
    {
        return new[] { (2, 2), (1, 1), (3, 1), (1, 3), (3, 3) }.All(at =>
            frame.At<Vec3b>(rect.Y + rect.Height * at.Item2 / 4, rect.X + rect.Width * at.Item1 / 4) is { Item0: >= 240, Item1: >= 240, Item2: >= 240 });
    }

    /// <summary>左上角是否有圆形返回按钮，派蒙菜单和聊天界面用它代替右上角的关闭按钮</summary>
    /// <remarks>与 ElementRecognition.GetChatBackButton 是同一个模板，但那个方法每次都重新读文件</remarks>
    internal static bool HasReturnButton(ImageRegion region) =>
        HasIcon(region, "UseRedeemCode", "esc_return_button.png", new Rect(0, 0, 160, 160), 0.72);

    /// <summary>有没有退出秘境的红色门，和官方“返回主界面”认的是同一个</summary>
    internal static bool HasExitDoor(ImageRegion region)
    {
        using var door = region.Find(ElementRecognition.Get("BtnExitDoor", region));
        return door.IsExist();
    }

    /// <summary>
    /// 左上角是否有对话记录图标。图标前的文字长短随语言变，横向留宽；纵向固定，只留几像素。
    /// 866 张实机截图里，剧情都在 0.87 以上，其余画面在这个范围内不到 0.8
    /// </summary>
    private static bool HasReviewButton(ImageRegion region) =>
        HasIcon(region, "AutoSkip", "chat_review.png", new Rect(130, 33, 300, 30), 0.85);

    /// <summary>是否同时有白色的确认和取消按钮，提交道具的界面只有这两个，没有关闭按钮</summary>
    private static bool HasConfirmAndCancel(ImageRegion region)
    {
        using var cancel = region.Find(ElementRecognition.Get("BtnWhiteCancel", region));
        if (!cancel.IsExist())
        {
            return false;
        }

        using var confirm = region.Find(ElementRecognition.Get("BtnWhiteConfirm", region));
        return confirm.IsExist() && IsButtonPair(cancel.ToRect(), confirm.ToRect(), new Size(region.Width, region.Height));
    }

    /// <summary>取消在左、确认在右，并排放着。两个模板长得像，会在同一个按钮上都命中，所以要隔开一段</summary>
    internal static bool IsButtonPair(Rect cancel, Rect confirm, Size frame) =>
        confirm.X - cancel.X > frame.Width / 10 && Math.Abs(confirm.Y - cancel.Y) < frame.Height / 50;

    private static bool HasIcon(ImageRegion region, string feature, string file, Rect area, double threshold)
    {
        using var icon = FindIcon(region, feature, file, area, threshold);
        return icon.IsExist();
    }

    /// <param name="region">整张游戏画面</param>
    /// <param name="feature">图片所在的功能目录</param>
    /// <param name="file">图片文件名</param>
    /// <param name="area">查找范围，按 1080P 写</param>
    /// <param name="threshold">相似度下限</param>
    /// <param name="isRound">图标是圆的，只比圆圈里面，四角透出来的画面不管</param>
    private static Region FindIcon(ImageRegion region, string feature, string file, Rect area, double threshold, bool isRound = false)
    {
        var recognitionObject = IconCache.GetOrAdd((file, new Size(region.Width, region.Height)), key =>
        {
            if (IconCache.Count >= MaxCachedIcons)
            {
                // 别的线程可能正拿着用，只丢开、不释放，图像内存等没人用了由系统回收
                IconCache.Clear();
            }

            var scale = GetScale(key.Size.Width);
            var image = GameTaskManager.LoadAssetImage(feature, file, key.Size.Width, key.Size.Height);
            return new RecognitionObject
            {
                Name = file,
                RecognitionType = RecognitionTypes.TemplateMatch,
                TemplateImageMat = image,
                MaskMat = isRound ? CreateRoundMask(image.Size()) : null,
                RegionOfInterest = new Rect((int)(area.X * scale), (int)(area.Y * scale), (int)(area.Width * scale), (int)(area.Height * scale))
                                   & new Rect(default, key.Size),
                Threshold = threshold
            }.InitTemplate();
        });
        // 范围为空时，Find 会去找整张画面
        if (IsEmpty(recognitionObject.RegionOfInterest))
        {
            return new Region();
        }

        return region.Find(recognitionObject);
    }

    /// <summary>图标大小的掩码，只留正中的圆，边上留一像素多不比</summary>
    private static Mat CreateRoundMask(Size size)
    {
        var mask = new Mat(size, MatType.CV_8UC1, Scalar.Black);
        Cv2.Circle(mask, new Point(size.Width / 2, size.Height / 2), size.Width * 25 / 55, Scalar.White, -1);
        return mask;
    }

    /// <summary>
    /// 背景是否几乎是同一种颜色。加载画面是纯色背景，正中有地区徽记；转场时只有纯色，最多在角落有 UID
    /// </summary>
    internal static bool IsSolidBackground(Mat frame, out bool hasEmblem)
    {
        using var small = new Mat();
        using var gray = new Mat();
        Cv2.Resize(frame, small, new Size(192, 108), 0, 0, InterpolationFlags.Area);
        Cv2.CvtColor(small, gray, ColorConversionCodes.BGR2GRAY);

        // 背景占绝大多数时，中位数就是背景亮度
        gray.GetArray(out byte[] pixels);
        Array.Sort(pixels);
        var background = pixels[pixels.Length / 2];
        using var foreground = new Mat();
        Cv2.Absdiff(gray, new Scalar(background), foreground);
        Cv2.Threshold(foreground, foreground, 8, 255, ThresholdTypes.Binary);

        using var center = new Mat(foreground, new Rect(87, 38, 18, 20));
        hasEmblem = Cv2.CountNonZero(center) > center.Width * center.Height / 8;
        return Cv2.CountNonZero(foreground) < pixels.Length / 10;
    }

    private static (string? Text, int? Y) ReadInteractPrompt(ImageRegion region)
    {
        using var key = region.Find(AutoPickAssets.Get(region, TaskContext.Instance().Config.AutoPickConfig.PickKey).PickRo);
        return key.IsExist()
            ? (ReadPromptText(Bv.FindFKeyText(region), region.SrcMat, key.ToRect(), ScreenTextOcr.Read), key.Y * 1000 / region.Height)
            : (null, null);
    }

    /// <summary>交互键旁边的字。官方量出白字的边界后只认不找，边界量错了会认成空的，这时自己裁同一块再认一次</summary>
    /// <param name="official">官方认出来的</param>
    /// <param name="frame">整张画面</param>
    /// <param name="key">交互键的位置</param>
    /// <param name="read">识字</param>
    internal static string ReadPromptText(string official, Mat frame, Rect key, Func<Mat, OcrResult> read)
    {
        var scale = GetScale(frame.Width);
        return official.Trim() is { Length: > 0 } text
            ? text
            : ReadLine(frame, new Rect(key.X + (int)(115 * scale), key.Y, (int)(285 * scale), key.Height), read);
    }

    /// <summary>认一行字，分成几段的从左到右接起来</summary>
    private static string ReadLine(Mat frame, Rect area, Func<Mat, OcrResult> read)
    {
        area &= new Rect(0, 0, frame.Width, frame.Height);
        if (IsEmpty(area))
        {
            return string.Empty;
        }

        using var part = new Mat(frame, area);
        return string.Concat(read(part).Regions.OrderBy(x => x.Rect.Center.X).Select(x => x.Text)).Trim();
    }

    /// <summary>对话里高亮的选项。交互键的位置和大世界里不同</summary>
    private static (string? Text, int? Y) ReadDialogOption(ImageRegion region)
    {
        using var key = region.Find(AutoPickAssets.Get(region, TaskContext.Instance().Config.AutoPickConfig.PickKey).ChatPickRo);
        if (!key.IsExist())
        {
            return (null, null);
        }

        var scale = GetScale(region.Width);
        var area = new Rect(key.X + (int)(110 * scale), key.Y - (int)(6 * scale), (int)(560 * scale), key.Height + (int)(12 * scale));
        return (ReadLine(region.SrcMat, area, ScreenTextOcr.Read), key.Y * 1000 / region.Height);
    }

    /// <summary>相对 1080P 的比例，和识别图缩放的比例一致</summary>
    private static double GetScale(int width) => Math.Min(width / 1920d, 1);

    private static bool IsEmpty(Rect rect) => rect.Width <= 0 || rect.Height <= 0;

    /// <summary>从小地图读取朝向，看不清时返回 null</summary>
    internal double? ReadYaw(Mat frame)
    {
        var rect = MapAssets.Get(frame.Width, frame.Height).MimiMapRect;
        // 窗口小于约 1413×795 时小地图太小，算法认不了；窗口正在变大小时，画面里可能放不下整张小地图
        if (rect.Width < MiniMapPreprocessorUtils.Size || (rect & new Rect(0, 0, frame.Width, frame.Height)) != rect)
        {
            return null;
        }

        using var miniMap = new Mat(frame, rect);
        lock (_yawLock)
        {
            if (_isDisposed)
            {
                return null;
            }

            var (angle, confidence) = _miniMap.Value.PredictRotationWithConfidence(miniMap);
            return confidence < MinYawConfidence ? null : ToCompass(angle);
        }
    }

    /// <summary>放掉认朝向用的缓冲，正在认的等它认完。之后再来读的，朝向都当作看不清，别的照常</summary>
    public void Dispose()
    {
        lock (_yawLock)
        {
            _isDisposed = true;
            if (_miniMap.IsValueCreated)
            {
                _miniMap.Value.Dispose();
            }
        }
    }

    /// <summary>
    /// BetterGI 的角度以正东为 0、顺时针增加，换算成以正北为 0 的方位角
    /// </summary>
    internal static double ToCompass(double angle) => Math.Round(((angle + 90) % 360 + 360) % 360, 1) % 360;

    private static int? ReadActiveCharacter(ImageRegion region)
    {
        var slots = new List<Rect>();
        foreach (var recognitionObject in ElementRecognition.GetIndexList(region))
        {
            using var slot = region.Find(recognitionObject);
            slots.Add(slot.IsExist() ? slot.ToRect() : default);
        }

        var scale = GetScale(region.Width);
        using var arrow = region.Find(ElementRecognition.Get("CurrentAvatarThreshold", region));
        var active = arrow.IsExist() ? FindActiveSlot(arrow.ToRect(), slots, scale) : null;
        // 背景偏亮时认不出出战标识，改看编号块的颜色
        return active ?? FindActiveSlotByColor(region.CacheGreyMat, slots, scale);
    }

    /// <summary>
    /// 待命角色的编号块有大片纯白，出战角色的是半透明的，没有纯白。恰好只有一个编号块没有纯白时，它就是出战角色
    /// </summary>
    /// <param name="gray">整张画面的灰度图</param>
    /// <param name="slots">依次为 1–4 号的编号块，没找到的为 default</param>
    /// <param name="scale">相对 1080P 的比例</param>
    /// <returns>编号，无法确定时为 null。队伍不满四人时空位也没有纯白，同样返回 null</returns>
    internal static int? FindActiveSlotByColor(Mat gray, IReadOnlyList<Rect> slots, double scale)
    {
        // 没找到的编号块由找到的推算位置，间距按实际位置算，不依赖界面布局
        var found = Enumerable.Range(0, slots.Count).Where(i => slots[i] != default).ToList();
        if (found.Count < 2)
        {
            return null;
        }

        var first = found[0];
        var distance = (slots[found[^1]].Y - slots[first].Y) / (double)(found[^1] - first);
        if (Math.Abs(distance / (SlotDistance * scale) - 1) > 0.1)
        {
            return null;
        }

        int? active = null;
        for (var i = 0; i < slots.Count; i++)
        {
            var rect = slots[first] with { Y = slots[first].Y + (int)Math.Round((i - first) * distance) };
            if (rect.Top < 0 || rect.Bottom > gray.Height || rect.Right > gray.Width)
            {
                return null;
            }

            using var block = new Mat(gray, rect);
            using var white = new Mat();
            Cv2.Threshold(block, white, 240, 255, ThresholdTypes.Binary);
            var ratio = Cv2.CountNonZero(white) / (double)(rect.Width * rect.Height);
            if (ratio > 0.2)
            {
                continue;
            }

            // 介于两者之间说明背景太亮或界面在变化；超过一个说明有空位
            if (ratio > 0.05 || active is not null)
            {
                return null;
            }

            active = i + 1;
        }

        return active;
    }

    /// <summary>
    /// 出战标识与哪个编号在同一行，哪个就是出战角色。出战角色自己的编号常常认不出，由其他编号的位置推算
    /// </summary>
    /// <param name="arrow">出战标识</param>
    /// <param name="slots">依次为 1–4 号的编号块，没找到的为 default</param>
    /// <param name="scale">相对 1080P 的比例</param>
    /// <returns>编号，无法确定时为 null</returns>
    internal static int? FindActiveSlot(Rect arrow, IReadOnlyList<Rect> slots, double scale)
    {
        int? active = null;
        var arrowCenter = arrow.Y + arrow.Height / 2d;
        for (var i = 0; i < slots.Count; i++)
        {
            if (slots[i] == default)
            {
                continue;
            }

            var offset = (arrowCenter - slots[i].Y - slots[i].Height / 2d) / (SlotDistance * scale);
            var candidate = i + 1 + (int)Math.Round(offset);
            // 偏离整行太多，或者各个编号推出的结果互相矛盾，说明识别有误
            if (Math.Abs(offset - Math.Round(offset)) > 0.25
                || candidate < 1 || candidate > slots.Count
                || (active is not null && active != candidate))
            {
                return null;
            }

            active = candidate;
        }

        return active;
    }
}
