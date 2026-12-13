using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.Core.Recognition;
using BetterGenshinImpact.GameTask.Common.BgiVision;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using BetterGenshinImpact.GameTask.Common.Map.MiniMap;
using BetterGenshinImpact.GameTask.Model.Area;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.Observation;

/// <summary>
/// 用 BetterGI 现有的画面识别读取状态
/// </summary>
internal sealed class FrameStateReader
{
    /// <summary>小地图朝向的最低置信度，与 CameraOrientation 判定为不可靠的界限一致</summary>
    private const double MinYawConfidence = 0.2;

    /// <summary>1080P 下相邻两个角色编号的纵向间距，实测值</summary>
    private const int SlotDistance = 91;

    /// <summary>返回按钮的识别对象，按画面尺寸缓存</summary>
    private static readonly ConcurrentDictionary<Size, RecognitionObject> ReturnButtonCache = new();

    private readonly object _yawLock = new();

    /// <summary>自带一份而不用 CameraOrientation 的共享实例：它有内部缓冲，不能与正在跑的任务同时使用</summary>
    private readonly Lazy<MiniMapPreprocessor> _miniMap = new();

    /// <summary>读取一帧的全部状态</summary>
    /// <param name="region">1080P 以内的整张游戏画面</param>
    internal FrameState Read(ImageRegion region)
    {
        var scene = ReadScene(region, out var isBlank);
        var isPlaying = scene is FrameScenes.World or FrameScenes.Domain;
        return new FrameState
        {
            Scene = scene,
            Blank = isBlank,
            YawDeg = isPlaying ? ReadYaw(region.SrcMat) : null,
            InteractPrompt = isPlaying || scene == FrameScenes.Dialog ? ReadInteractPrompt(region) : null,
            ActiveCharacter = isPlaying ? ReadActiveCharacter(region) : null,
            Motion = isPlaying ? ReadMotion(region) : null
        };
    }

    /// <summary>看右下角的按键提示：攀爬时有空格和 X，滑翔时只有空格</summary>
    private static string? ReadMotion(ImageRegion region) => Bv.GetMotionStatus(region) switch
    {
        MotionStatus.Climb => FrameMotions.Climb,
        MotionStatus.Fly => FrameMotions.Glide,
        _ => null
    };

    private static string ReadScene(ImageRegion region, out bool isBlank)
    {
        isBlank = false;
        switch (Bv.WhichGameUi(region))
        {
            case GameUiCategory.Talk:
                return FrameScenes.Dialog;
            case GameUiCategory.BigMap:
                return FrameScenes.Map;
            case GameUiCategory.Main:
                return FrameScenes.World;
        }

        // 认出界面之后才看是不是纯色，漆黑的洞穴里也有界面元素，不会误判
        if (IsSolidBackground(region.SrcMat, out var hasEmblem))
        {
            isBlank = !hasEmblem;
            return hasEmblem ? FrameScenes.Loading : FrameScenes.Unknown;
        }

        if (Bv.IsInRevivePrompt(region) || Bv.IsInReviveModal(region))
        {
            return FrameScenes.Defeated;
        }

        if (Bv.IsInDomain(region))
        {
            return FrameScenes.Domain;
        }

        return Bv.IsInAnyClosableUi(region) || Bv.IsInPromptDialog(region) || HasReturnButton(region) ? FrameScenes.Menu : FrameScenes.Unknown;
    }

    /// <summary>左上角是否有圆形返回按钮，派蒙菜单和聊天界面用它代替右上角的关闭按钮</summary>
    private static bool HasReturnButton(ImageRegion region)
    {
        // 与 ElementRecognition.GetChatBackButton 是同一个模板，但那个方法每次都重新读文件
        var recognitionObject = ReturnButtonCache.GetOrAdd(new Size(region.Width, region.Height), static size =>
        {
            var scale = Math.Min(size.Width / 1920d, 1);
            return new RecognitionObject
            {
                Name = "ReturnButton",
                RecognitionType = RecognitionTypes.TemplateMatch,
                TemplateImageMat = GameTaskManager.LoadAssetImage("UseRedeemCode", "esc_return_button.png", size.Width, size.Height),
                RegionOfInterest = new Rect(0, 0, (int)(160 * scale), (int)(160 * scale)),
                Threshold = 0.72
            }.InitTemplate();
        });
        using var button = region.Find(recognitionObject);
        return button.IsExist();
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

    private static string? ReadInteractPrompt(ImageRegion region)
    {
        return Bv.FindF(region) ? Bv.FindFKeyText(region).Trim() : null;
    }

    /// <summary>从小地图读取朝向，看不清时返回 null</summary>
    internal double? ReadYaw(Mat frame)
    {
        using var miniMap = new Mat(frame, MapAssets.Get(frame.Width, frame.Height).MimiMapRect);
        lock (_yawLock)
        {
            var (angle, confidence) = _miniMap.Value.PredictRotationWithConfidence(miniMap);
            return confidence < MinYawConfidence ? null : ToCompass(angle);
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

        var scale = Math.Min(region.Width / 1920d, 1);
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
