using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Observation;
using BetterGenshinImpact.Service.Control;
using BetterGenshinImpact.Service.Instance;
using BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json.Linq;
using Vanara.PInvoke;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Control;

/// <summary>
/// 控制口：通过真实的命名管道收发原始字节，不依赖主程序，也不会启动 BetterGI
/// </summary>
public sealed class ControlPipeTests : IAsyncDisposable
{
    private readonly string _pipeName = $"BetterGI.UnitTest.{Guid.NewGuid():N}.control";
    private readonly CancellationTokenSource _cancellation = new();
    private readonly FakeControlTarget _target = new();
    private readonly WarningLogger _logger = new();
    private readonly Task _serverTask;

    public ControlPipeTests()
    {
        var handler = new ControlRequestHandler(_target, NullLogger.Instance);
        _serverTask = new ControlPipeServer(_pipeName, handler.HandleAsync, _logger)
            .RunAsync(_cancellation.Token);
    }

    public async ValueTask DisposeAsync()
    {
        await _cancellation.CancelAsync();
        await _serverTask.WaitAsync(TimeSpan.FromSeconds(5));
        _cancellation.Dispose();
    }

    [Fact]
    public async Task Handle_ShouldCountOnlyWhatAiDoes()
    {
        var activity = new ControlActivity();
        var handler = new ControlRequestHandler(_target, NullLogger.Instance, activity);

        await handler.HandleAsync(InstanceIpcEnvelope.Request(ControlOperations.Status), null, default, default);
        Assert.Null(activity.LastUsedAt);

        await handler.HandleAsync(InstanceIpcEnvelope.Request(ControlOperations.Release), null, default, default);
        Assert.NotNull(activity.LastUsedAt);
    }

    [Fact]
    public async Task Status_ShouldReturnCamelCaseJsonWithRequestId()
    {
        await using var client = await ConnectAsync();
        var response = await SendAsync(client, """{"version":2,"requestId":"11111111-2222-3333-4444-555555555555","operation":"status"}""");

        Assert.Equal("11111111-2222-3333-4444-555555555555", (string?)response["requestId"]);
        Assert.Equal("response", (string?)response["operation"]);
        Assert.True((bool)response["success"]!);
        Assert.Equal(1, (int)response["data"]!["controlVersion"]!);
        Assert.Equal(4321, (int)response["data"]!["processId"]!);
        Assert.True((bool)response["data"]!["taskRunning"]!);
        Assert.Equal("每日", (string?)response["data"]!["group"]);
    }

    [Fact]
    public async Task Connection_ShouldServeSeveralRequestsAndClients()
    {
        await using var first = await ConnectAsync();
        await using var second = await ConnectAsync();
        for (var index = 0; index < 3; index++)
        {
            Assert.True((bool)(await SendAsync(first, Request("status")))["success"]!);
            Assert.True((bool)(await SendAsync(second, Request("status")))["success"]!);
        }
    }

    [Fact]
    public async Task TaskCancel_ShouldReportActualResult()
    {
        _target.CancelResult = new ControlCancelResult(WasRunning: true, Stopped: false);
        await using var client = await ConnectAsync();
        var response = await SendAsync(client, Request("task.cancel"));

        Assert.True((bool)response["data"]!["wasRunning"]!);
        Assert.False((bool)response["data"]!["stopped"]!);
    }

    [Fact]
    public async Task GroupRun_ShouldPassNameAndReportBusinessFailure()
    {
        await using var client = await ConnectAsync();
        var started = await SendAsync(client, Request("group.run", """{"name":"每日"}"""));
        Assert.True((bool)started["success"]!);
        Assert.Equal("group", (string?)started["data"]!["kind"]);
        Assert.Equal("每日", (string?)started["data"]!["group"]);
        Assert.Equal(["每日"], _target.StartedGroups);

        _target.StartFailure = new ControlException("busy", "BetterGI 正在执行任务。");
        var failed = await SendAsync(client, Request("group.run", """{"name":"每日"}"""));
        Assert.False((bool)failed["success"]!);
        Assert.Equal("busy", (string?)failed["errorCode"]);
    }

    [Fact]
    public async Task ProjectRun_ShouldPassRequestAndReturnRun()
    {
        await using var client = await ConnectAsync();
        var routes = await SendAsync(client, Request("project.run", """{"routes":["地方特产\\a.json"],"party":"采集队","skipHistory":true}"""));
        Assert.Equal(1, (int)routes["data"]!["id"]!);
        Assert.True((bool)routes["data"]!["running"]!);
        Assert.Equal(["地方特产\\a.json"], _target.RunRequest!.Routes);
        Assert.Equal("采集队", _target.RunRequest.Party);
        Assert.True(_target.RunRequest.SkipHistory);

        await SendAsync(client, Request("project.run", """{"script":"自动采集","settings":{"数量":5}}"""));
        Assert.Equal("自动采集", _target.RunRequest.Script);
        Assert.Equal(5, (int)_target.RunRequest.Settings!["数量"]!);
    }

    [Fact]
    public async Task PauseAndResume_ShouldPassWhitelistedKey()
    {
        await using var client = await ConnectAsync();
        Assert.True((bool)(await SendAsync(client, Request("task.pause")))["data"]!["paused"]!);
        var resumed = await SendAsync(client, Request("task.resume", """{"key":"f10"}"""));
        Assert.False((bool)resumed["data"]!["paused"]!);
        Assert.Equal("界面没关", (string?)resumed["data"]!["warnings"]![0]);
        await SendAsync(client, Request("task.resume"));

        // F12 是急停，字母会变成游戏操作，都不能代按
        foreach (var key in new[] { "F12", "F", "Enter" })
        {
            var refused = await SendAsync(client, Request("task.resume", "{\"key\":\"" + key + "\"}"));
            Assert.Equal("invalid_request", (string?)refused["errorCode"]);
        }

        Assert.Equal(["pause", "resume VK_F10", "resume "], _target.Handoffs);
    }

    [Fact]
    public async Task InventoryCount_ShouldPassNames()
    {
        await using var client = await ConnectAsync();
        Assert.True((bool)(await SendAsync(client, Request("inventory.count", """{"names":["风车菊","薄荷"]}""")))["success"]!);
        Assert.Equal(["风车菊", "薄荷"], _target.CountedNames);
    }

    [Fact]
    public async Task RoutesSubscribe_ShouldReturnImmediately()
    {
        await using var client = await ConnectAsync();
        var response = await SendAsync(client, Request("routes.subscribe"));
        Assert.True((bool)response["success"]!);
        Assert.True((bool)response["data"]!["running"]!);
    }

    [Fact]
    public void RoutesSubscribe_ShouldSkipCategoriesThatAlreadyHaveRoutes()
    {
        var root = Directory.CreateTempSubdirectory("bgi-routes-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "矿物"));
            var mine = Directory.CreateDirectory(Path.Combine(root, "地方特产", "自己录的")).FullName;
            File.WriteAllText(Path.Combine(mine, "1.json"), "{}");
            // 导入会清空原文件夹，用户已有的路线不能动
            Assert.Equal(["矿物", "食材与炼金"], ControlRouteSubscriber.GetMissing(root));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Theory]
    [InlineData("project.run", null, "invalid_request")]
    [InlineData("project.run", """{"routes":[]}""", "invalid_request")]
    [InlineData("project.run", """{"routes":["a.json"],"script":"b"}""", "invalid_request")]
    [InlineData("project.run", """{"script":"b","settings":[1]}""", "invalid_request")]
    [InlineData("project.run", """{"script":"b","aiScript":"c"}""", "invalid_request")]
    [InlineData("aiscript.save", """{"name":"a","steps":[{"kind":"look_around"}]}""", "invalid_request")]
    [InlineData("project.run", """{"script":"b","fromStep":2}""", "invalid_request")]
    [InlineData("act", """{"kind":"press","key":"a"}""", "invalid_request")]
    [InlineData("act", """{"kind":"path","file":"a"}""", "invalid_request")]
    [InlineData("aiscript.snap", """{"index":-1}""", "invalid_request")]
    [InlineData("record.start", """{"name":"../a"}""", "invalid_request")]
    [InlineData("record.stop", null, "not_recording")]
    [InlineData("inventory.count", """{"names":[]}""", "invalid_request")]
    [InlineData("group.run", null, "invalid_request")]
    [InlineData("group.run", """{"name":" "}""", "invalid_request")]
    [InlineData("group.run", """{"name":{"a":1}}""", "invalid_request")]
    [InlineData("process.start", """{"path":"cmd.exe"}""", "unknown_operation")]
    public async Task InvalidRequest_ShouldBeRejectedWithoutSideEffects(string operation, string? data, string errorCode)
    {
        await using var client = await ConnectAsync();
        var response = await SendAsync(client, Request(operation, data));

        Assert.False((bool)response["success"]!);
        Assert.Equal(errorCode, (string?)response["errorCode"]);
        Assert.Empty(_target.StartedGroups);
        Assert.Null(_target.RunRequest);
        Assert.Null(_target.CountedNames);
        Assert.Empty(_target.Records);
        // 业务失败不断开连接
        Assert.True((bool)(await SendAsync(client, Request("status")))["success"]!);
    }

    [Fact]
    public async Task Frame_ShouldReturnImageAndKeepUnreadableStateAsNull()
    {
        _target.Frame = new ControlFrame
        {
            FrameId = 7,
            Foreground = true,
            State = new FrameState { Scene = FrameScenes.World, ActiveCharacter = 2 },
            Image = new string('A', 1_000_000)
        };
        await using var client = await ConnectAsync();
        var response = await SendAsync(client, Request("frame", """{"region":[100,200,300,400],"grid":false}"""));

        var data = (JObject)response["data"]!;
        Assert.Equal(7, (int)data["frameId"]!);
        Assert.Equal(1_000_000, ((string)data["image"]!).Length);
        var state = (JObject)data["state"]!;
        Assert.Equal("world", (string?)state["scene"]);
        Assert.Equal(2, (int)state["activeCharacter"]!);
        // 读不出的状态要明确写成 null，不能省略
        Assert.Equal(JTokenType.Null, state["yawDeg"]!.Type);
        Assert.Equal(JTokenType.Null, state["interactPrompt"]!.Type);

        Assert.Equal([100, 200, 300, 400], _target.FrameRequest!.Region);
        Assert.False(_target.FrameRequest.Grid);
        Assert.Equal((1536, 1), (_target.FrameRequest.MaxWidth, _target.FrameRequest.Frames));
    }

    [Fact]
    public async Task GameAttach_ShouldReportResultOrReason()
    {
        await using var client = await ConnectAsync();
        Assert.Equal("game_not_running", (string?)(await SendAsync(client, Request("game.attach")))["errorCode"]);

        _target.AttachResult = new ControlAttachResult(AlreadyAttached: false);
        var response = await SendAsync(client, Request("game.attach"));
        Assert.True((bool)response["success"]!);
        Assert.False((bool)response["data"]!["alreadyAttached"]!);
    }

    [Fact]
    public async Task Frame_ShouldReportWhyItIsUnavailable()
    {
        await using var client = await ConnectAsync();
        var response = await SendAsync(client, Request("frame"));
        Assert.Equal("game_not_attached", (string?)response["errorCode"]);
        Assert.Null(_target.FrameRequest!.Region);
    }

    /// <summary>数值越界时截断并说明，看不懂的才拒绝</summary>
    [Fact]
    public async Task Frame_ShouldClampNumbersAndRejectBadRegion()
    {
        await using var client = await ConnectAsync();
        await SendAsync(client, Request("frame", """{"region":[-5,0,1001,500],"maxWidth":99999,"frames":20,"seconds":60}"""));
        Assert.Equal([0, 0, 1000, 500], _target.FrameRequest!.Region);
        Assert.Equal((1920, 9, 10.0), (_target.FrameRequest.MaxWidth, _target.FrameRequest.Frames, _target.FrameRequest.Seconds));
        Assert.Equal(5, _target.FrameRequest.Notes.Count);

        foreach (var data in new[] { """{"region":[0,0,100]}""", """{"region":[0,0,10,500]}""", """{"region":"all"}""" })
        {
            Assert.Equal("invalid_request", (string?)(await SendAsync(client, Request("frame", data)))["errorCode"]);
        }
    }

    [Fact]
    public async Task Act_ShouldPassArgumentsAndKeepNullDetails()
    {
        await using var client = await ConnectAsync();
        var response = await SendAsync(client, Request("act", """{"kind":"look","turnDeg":-30.5,"frameId":9}"""));

        Assert.True((bool)response["success"]!);
        Assert.Equal((-30.5, 9L), (_target.Action!.TurnDeg, _target.Action.FrameId));
        Assert.True((bool)response["data"]!["completed"]!);
        Assert.Equal(JTokenType.Null, response["data"]!["details"]!["yawAfter"]!.Type);
    }

    /// <summary>不在白名单里的动作和名称、猜不出本意的参数，一律拒绝</summary>
    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{"kind":"press_key","key":"F4"}""")]
    [InlineData("""{"kind":"look"}""")]
    [InlineData("""{"kind":"look","turnDeg":"NaN"}""")]
    [InlineData("""{"kind":"move","direction":"up"}""")]
    [InlineData("""{"kind":"click_ui","x":1500,"y":800}""")]
    [InlineData("""{"kind":"aim_shot","x":500}""")]
    [InlineData("""{"kind":"open","menu":"shop"}""")]
    [InlineData("""{"kind":"teleport","to":" "}""")]
    [InlineData("""{"kind":"sequence","steps":[null]}""")]
    [InlineData("""{"kind":"sequence","steps":[{"kind":"attack"},{"kind":"click_ui","x":1,"y":1}]}""")]
    [InlineData("""{"kind":"hold","key":"forward","seconds":1}""")]
    [InlineData("""{"kind":"sequence","steps":[{"kind":"hold","key":"forward","seconds":1}]}""")]
    public async Task Act_ShouldRejectWhatIsNotAllowed(string data)
    {
        await using var client = await ConnectAsync();
        var response = await SendAsync(client, Request("act", data));
        Assert.Equal("invalid_request", (string?)response["errorCode"]);
        Assert.Null(_target.Action);
    }

    [Fact]
    public async Task Act_ShouldClampNumbersAndExplain()
    {
        await using var client = await ConnectAsync();
        await SendAsync(client, Request("act", """{"kind":"look","turnDeg":270,"pitchDeg":-120}"""));
        Assert.Equal((-90.0, -90.0), (_target.Action!.TurnDeg, _target.Action.PitchDeg));
        Assert.Equal(2, _target.Action.Notes.Count);

        // 说明随结果回到客户端；连着做时，多出来的步骤不做
        var game = new FakeActionGame();
        _target.Game = game;
        var steps = string.Join(',', Enumerable.Repeat("""{"kind":"wait","seconds":0.01}""", 13));
        var details = (await SendAsync(client, Request("act", $$"""{"kind":"sequence","steps":[{{steps}}]}""")))["data"]!["details"]!;
        Assert.Equal(12, details["steps"]!.Count());
        Assert.Contains("最多 12 步", (string?)details["warnings"]![0]);
        Assert.Contains("0.01", (string?)details["steps"]![0]!["warnings"]![0]);
    }

    [Fact]
    public async Task Act_ShouldRunSequenceAndReportEachStep()
    {
        var game = new FakeActionGame();
        _target.Game = game;
        await using var client = await ConnectAsync();
        var response = await SendAsync(client, Request("act",
            """{"kind":"sequence","steps":[{"kind":"cast","skill":"skill"},{"kind":"wait","seconds":0.1},{"kind":"attack"}]}"""));

        Assert.True((bool)response["data"]!["completed"]!);
        Assert.Equal([User32.VK.VK_E, User32.VK.VK_LBUTTON], game.Pressed);
        Assert.Equal("attack", (string?)response["data"]!["details"]!["steps"]![2]!["kind"]);
    }

    /// <summary>验收标准：客户端消失后 500 毫秒内抬起所有按键</summary>
    [Fact]
    public async Task Frame_ShouldStopAfterClientDisappears()
    {
        _target.FrameAborted = new TaskCompletionSource();
        await using (var client = await ConnectAsync())
        {
            await client.WriteAsync(Frame(Request("frame", """{"frames":6,"seconds":5}""")));
            await WaitUntilAsync(() => _target.FrameRequest is not null);
            Assert.False(_target.FrameAborted.Task.IsCompleted);
        }

        await _target.FrameAborted.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await using var next = await ConnectAsync();
        Assert.True((bool)(await SendAsync(next, Request("status")))["success"]!);
    }

    [Fact]
    public async Task Act_ShouldReleaseKeysSoonAfterClientDisappears()
    {
        var game = new FakeActionGame();
        _target.Game = game;
        var client = await ConnectAsync();
        await client.WriteAsync(Frame(Request("act", """{"kind":"move","direction":"forward","seconds":5}""")));
        await WaitUntilAsync(() => game.Held.Count > 0);

        var closedAt = Stopwatch.GetTimestamp();
        await client.DisposeAsync();
        await WaitUntilAsync(() => game.Held.Count == 0);
        Assert.InRange(Stopwatch.GetElapsedTime(closedAt, game.ReleasedAt(User32.VK.VK_W)!.Value).TotalMilliseconds, 0, 500);

        await using var next = await ConnectAsync();
        Assert.True((bool)(await SendAsync(next, Request("status")))["success"]!);
    }

    [Fact]
    public async Task Release_ShouldWorkWhileAnotherConnectionIsActing()
    {
        var game = new FakeActionGame();
        _target.Game = game;
        await using var acting = await ConnectAsync();
        var running = SendAsync(acting, Request("act", """{"kind":"move","direction":"forward","seconds":4}"""));
        await WaitUntilAsync(() => game.Held.Count > 0);

        await using var other = await ConnectAsync();
        var released = await SendAsync(other, Request("release"));
        Assert.True((bool)released["data"]!["wasActing"]!);
        Assert.Equal("released", (string?)(await running)["data"]!["stopReason"]);
        Assert.Empty(game.Held);
    }

    [Fact]
    public async Task UnexpectedError_ShouldNotLeakDetails()
    {
        _target.StartFailure = new InvalidOperationException("SECRET");
        await using var client = await ConnectAsync();
        var response = await SendAsync(client, Request("group.run", """{"name":"每日"}"""));

        Assert.Equal("internal_error", (string?)response["errorCode"]);
        Assert.DoesNotContain("SECRET", response.ToString());
    }

    [Fact]
    public async Task MalformedData_ShouldOnlyCloseThatConnection()
    {
        byte[][] malformed =
        [
            Frame("not json"),
            [0xFF, 0xFF, 0xFF, 0x7F, 1], // 声称长度超过上限
            [0, 0, 0, 0, 99], // 未知载荷类型
            Frame("null")
        ];
        foreach (var bytes in malformed)
        {
            await using var bad = await ConnectAsync();
            await bad.WriteAsync(bytes);
            Assert.Equal(0, await bad.ReadAsync(new byte[1]).AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
        }

        await using var good = await ConnectAsync();
        Assert.True((bool)(await SendAsync(good, Request("status")))["success"]!);
    }

    [Fact]
    public async Task Shutdown_ShouldCancelReplyThenExit()
    {
        await using var client = await ConnectAsync();
        var response = await SendAsync(client, Request("shutdown"));

        Assert.True((bool)response["success"]!);
        await _target.ShutdownCalled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, _target.CancelCount);
        // 答应退出后不能再启动任务
        var rejected = await SendAsync(client, Request("group.run", """{"name":"每日"}"""));
        Assert.Equal("shutting_down", (string?)rejected["errorCode"]);
        Assert.Empty(_target.StartedGroups);
    }

    [Fact]
    public async Task Shutdown_ShouldDoNothingWhenNotAllowed()
    {
        _target.ShutdownFailure = new ControlException("child_session_active", "桌面分身仍在运行。");
        await using var client = await ConnectAsync();
        var response = await SendAsync(client, Request("shutdown"));

        Assert.Equal("child_session_active", (string?)response["errorCode"]);
        Assert.Equal(0, _target.CancelCount);
        Assert.False(_target.ShutdownCalled.Task.IsCompleted);
        Assert.True((bool)(await SendAsync(client, Request("group.run", """{"name":"每日"}""")))["success"]!);
    }

    [Fact]
    public async Task SlowRequest_ShouldStillGetReply()
    {
        // 处理时间比读写超时长，答复仍要送到，连接也要能继续用
        var pipeName = $"BetterGI.UnitTest.{Guid.NewGuid():N}.control";
        var handler = new ControlRequestHandler(_target, NullLogger.Instance);
        var server = new ControlPipeServer(
            pipeName,
            async (request, processId, disconnected, stopping) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(1.5), CancellationToken.None);
                return await handler.HandleAsync(request, processId, disconnected, stopping);
            },
            NullLogger.Instance,
            TimeSpan.FromSeconds(0.5)).RunAsync(_cancellation.Token);

        await using (var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous))
        {
            await client.ConnectAsync(5000);
            Assert.Equal("response", (string?)(await SendAsync(client, Request("status")))["operation"]);
            Assert.Equal("response", (string?)(await SendAsync(client, Request("status")))["operation"]);
        }

        await _cancellation.CancelAsync();
        await server.WaitAsync(TimeSpan.FromSeconds(5));
    }

    /// <summary>答复太大发不出去时，对方只看得到连接断开，日志里要写明是哪个请求</summary>
    [Fact]
    public async Task OversizedReply_ShouldBeLogged_AndOnlyCloseThatConnection()
    {
        _target.Frame = new ControlFrame { FrameId = 7, Image = new string('A', InstanceIpcProtocol.MaxPayloadLength) };
        await using var client = await ConnectAsync();
        await client.WriteAsync(Frame(Request("frame")));

        Assert.Equal(0, await client.ReadAsync(new byte[1]).AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Contains("frame", Assert.Single(_logger.Warnings));
        await using var next = await ConnectAsync();
        Assert.True((bool)(await SendAsync(next, Request("status")))["success"]!);
    }

    /// <summary>核对图、每一步的调整说明和三份名单都到最多时，一个答复也要装得下</summary>
    [Fact]
    public async Task AiScriptSaved_ShouldFitInOneReply()
    {
        // 展开后一共 500 步，指令里的每一步都有三条说明
        var look = JObject.Parse("""{"kind":"look","turnDeg":1,"yawDeg":-12345.678901234567,"pitchDeg":-12345.678901234567}""");
        using var assets = new AiScriptAssets();
        assets.Commands["转"] = new AiScriptCommand { Steps = new JArray(Enumerable.Repeat(look, 49)) };
        var steps = Enumerable.Repeat(new GameAction { Kind = GameActionKinds.Call, Command = "转" }, 10).ToList();
        var (_, notes) = ControlInput.CheckAiScript(new ControlAiScript { Name = "转圈", Steps = steps }, assets);
        Assert.Equal(49 * 10 * 3, notes.Count);

        var names = Enumerable.Repeat(new string('名', 40), 50).ToList();
        var saved = new ControlAiScriptSaved("转圈", false, steps.Count, notes)
        {
            Commands = names,
            Paths = names,
            Images = names,
            Preview = Convert.ToBase64String(new byte[BetterGiControlTarget.MaxPreviewBytes])
        };
        var request = InstanceIpcEnvelope.Request(ControlOperations.AiScriptSave);
        await InstanceIpcProtocol.WriteJsonAsync(Stream.Null, InstanceIpcEnvelope.Response(request, saved), default);
    }

    /// <summary>停下时要等正在处理的请求收尾，例如抬起按键</summary>
    [Fact]
    public async Task Stop_ShouldWaitForRunningRequest()
    {
        var isCleanedUp = false;
        await StopWhileHandlingAsync(async () =>
        {
            await Task.Delay(300);
            isCleanedUp = true;
        });

        Assert.True(isCleanedUp);
        Assert.Empty(_logger.Warnings);
    }

    /// <summary>一直不收尾的不能拖住 BetterGI 退出</summary>
    [Fact]
    public async Task Stop_ShouldNotWaitForeverForStuckRequest()
    {
        var stuck = new TaskCompletionSource();
        await StopWhileHandlingAsync(() => stuck.Task);

        Assert.Contains("还有 1 个连接", Assert.Single(_logger.Warnings));
        stuck.SetResult();
    }

    /// <summary>另开一个控制口，正在处理请求时停下它，等它停好才返回</summary>
    /// <param name="cleanUp">处理方知道要停以后，还要做的收尾</param>
    private async Task StopWhileHandlingAsync(Func<Task> cleanUp)
    {
        var pipeName = $"BetterGI.UnitTest.{Guid.NewGuid():N}.control";
        var started = new TaskCompletionSource();
        using var stop = new CancellationTokenSource();
        var server = new ControlPipeServer(pipeName, async (request, _, disconnected, _) =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, disconnected).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await cleanUp();
            return new ControlReply(InstanceIpcEnvelope.Response(request));
        }, _logger).RunAsync(stop.Token);

        await using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(5000);
        await client.WriteAsync(Frame(Request("status")));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await stop.CancelAsync();
        await server.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task NameTakenByAnotherServer_ShouldGiveUpInsteadOfSharing()
    {
        await using (await ConnectAsync())
        {
            var handler = new ControlRequestHandler(_target, NullLogger.Instance);
            await new ControlPipeServer(_pipeName, handler.HandleAsync, NullLogger.Instance)
                .RunAsync(CancellationToken.None)
                .WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var stopwatch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(3), "等待超时");
            await Task.Delay(5);
        }
    }

    private async Task<NamedPipeClientStream> ConnectAsync()
    {
        var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(5000);
        return client;
    }

    private static string Request(string operation, string? data = null)
    {
        var dataPart = data is null ? string.Empty : $",\"data\":{data}";
        return $"{{\"version\":2,\"requestId\":\"{Guid.NewGuid()}\",\"operation\":\"{operation}\"{dataPart}}}";
    }

    /// <summary>
    /// 4 字节小端长度 + 1 字节类型（1 为 JSON）+ 内容
    /// </summary>
    private static byte[] Frame(string json)
    {
        var payload = Encoding.UTF8.GetBytes(json);
        var frame = new byte[5 + payload.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, payload.Length);
        frame[4] = 1;
        payload.CopyTo(frame, 5);
        return frame;
    }

    private static async Task<JObject> SendAsync(Stream stream, string json)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await stream.WriteAsync(Frame(json), timeout.Token);
        var header = new byte[5];
        await stream.ReadExactlyAsync(header, timeout.Token);
        Assert.Equal(1, header[4]);
        var payload = new byte[BinaryPrimitives.ReadInt32LittleEndian(header)];
        await stream.ReadExactlyAsync(payload, timeout.Token);
        return JObject.Parse(Encoding.UTF8.GetString(payload));
    }

    /// <summary>只记下警告和错误</summary>
    private sealed class WarningLogger : ILogger
    {
        private readonly ConcurrentQueue<string> _warnings = new();

        internal IReadOnlyList<string> Warnings => _warnings.ToArray();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                _warnings.Enqueue(formatter(state, exception));
            }
        }
    }
}
