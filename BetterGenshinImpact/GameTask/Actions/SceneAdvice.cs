using System;
using System.Collections.Generic;
using BetterGenshinImpact.GameTask.Observation;

namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>
/// 按认出的界面提醒可能的问题。识别会出错，所以只提醒，由看得到画面的模型判断
/// </summary>
internal static class SceneAdvice
{
    /// <summary>把操控权还给脚本时的提醒。脚本多半从主界面继续，界面没关会按错</summary>
    internal static string? ForResume(string scene)
    {
        return scene.IsPlaying() || scene == FrameScenes.Unknown
            ? null
            : $"交回时界面像是 {scene}，不在游戏主界面，脚本接下来可能按错，请留意它是否正常继续。";
    }

    internal static IEnumerable<string> Get(GameAction action, FrameState state)
    {
        if (action.Kind is GameActionKinds.Wait or GameActionKinds.Sequence or GameActionKinds.Talk)
        {
            yield break;
        }

        if (state.Blank || state.Scene == FrameScenes.Loading)
        {
            yield return "画面像是在加载或转场，动作可能没有生效。";
            yield break;
        }

        var isPlaying = state.Scene.IsPlaying();
        switch (action.Kind)
        {
            case GameActionKinds.ClickUi when isPlaying:
                yield return "看起来是在操控角色，点击可能变成了攻击。";
                break;

            case GameActionKinds.Scroll when isPlaying && state.InteractPrompt is null:
                yield return "看起来是在操控角色，又没有看到交互提示，滚轮可能没有作用。";
                break;

            case GameActionKinds.Back when isPlaying:
                yield return "看起来已经在游戏主界面，这时按 Esc 会打开派蒙菜单。";
                break;

            case GameActionKinds.ClickUi or GameActionKinds.Scroll or GameActionKinds.Back:
                break;

            case GameActionKinds.Interact when isPlaying && state.InteractPrompt is null:
                yield return "没有看到交互提示，可能离目标还不够近。";
                break;

            case GameActionKinds.Interact when !string.IsNullOrEmpty(action.Prompt)
                                               && state.InteractPrompt?.Contains(action.Prompt, StringComparison.Ordinal) != true:
                yield return $"交互提示认出来是“{state.InteractPrompt}”，不是“{action.Prompt}”。";
                break;

            case GameActionKinds.Interact when state.Scene == FrameScenes.Dialog:
                break;

            case GameActionKinds.Drop when isPlaying && state.Motion != FrameMotions.Climb:
                yield return "看起来没有在攀爬，松手可能没有作用。";
                break;

            // 小游戏的界面里常用
            case GameActionKinds.Press:
                break;

            // 传送会自己回到主界面再打开地图，路线多半也从传送开始
            case GameActionKinds.Teleport or GameActionKinds.Path when state.Scene is FrameScenes.Map or FrameScenes.Menu:
                break;

            // 开打前自己会关掉菜单和复苏提示
            case GameActionKinds.Fight when state.Scene is FrameScenes.Menu or FrameScenes.Defeated:
                break;

            case GameActionKinds.SetTime when state.Scene != FrameScenes.World:
                yield return $"当前界面像是 {state.Scene}，游戏可能不允许在这里调时间。";
                break;

            // unknown 常是特殊玩法或过场动画，只对明确认出的其他界面提醒
            default:
                if (!isPlaying && state.Scene != FrameScenes.Unknown)
                {
                    yield return $"当前界面像是 {state.Scene}，不是在操控角色，这个动作可能没有效果。";
                }

                break;
        }
    }
}
