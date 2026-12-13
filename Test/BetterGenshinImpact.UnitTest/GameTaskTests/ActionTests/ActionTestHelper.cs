using System.Diagnostics;
using BetterGenshinImpact.Core.Simulator.Extensions;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Observation;
using OpenCvSharp;
using Vanara.PInvoke;
using static BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests.ActionTestHelper;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests;

/// <summary>动作测试共用的小工具</summary>
internal static class ActionTestHelper
{
    internal static Task<GameActionOutcome> Run(FakeActionGame game, GameAction action)
    {
        return new GameActionExecutor(game).RunAsync(action, CancellationToken.None);
    }

    internal static async Task WaitUntil(Func<bool> condition)
    {
        var stopwatch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(3), "等待超时");
            await Task.Delay(5);
        }
    }

    internal static GameAction Sequence(params GameAction[] steps) => new() { Kind = "sequence", Steps = steps };

    internal static List<Dictionary<string, object?>> Steps(GameActionOutcome outcome) =>
        (List<Dictionary<string, object?>>)outcome.Details["steps"]!;

    internal static IReadOnlyList<string> Warnings(GameActionOutcome outcome) =>
        (IReadOnlyList<string>?)outcome.Details.GetValueOrDefault("warnings") ?? [];
}
