// Goal: Verify the robot client's HTTP and command handling without a device.
// Responsibilities: Exercise typed responses, action receipts, and failure cases.
// How it works:
// 1. Tests supply synthetic HTTP responses through a fake handler.
// 2. The client performs requests against those responses.
// 3. Assertions check requests, parsed data, and error outcomes.
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using StackChan.RobotClient;
using Xunit;

namespace StackChan.RobotClient.Tests;

public sealed class RobotClientTests
{
    private const string Status = """
        {"version":1,"bootId":42,"firmwareVersion":"0.3.4","capabilities":["smile","nod"],
        "command":{"commandId":7,"action":"smile","durationMs":1000,"state":"completed","error":null,"configRevision":null},
        "motion":{"state":"ready","position":null,"error":null,"mode":"normal","configRevision":3,"positionUnits":"scs_raw"},
        "quiet":false,"stopReceipt":null,"routines":[]}
        """;
    private static HttpResponseMessage Reply(HttpStatusCode code, string json) =>
        new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    [Theory]
    [InlineData(0)]
    [InlineData(40)]
    [InlineData(100)]
    [InlineData(160)]
    [InlineData(255)]
    public async Task SpeakerVolumeUsesBoundedGetAndPostWithoutPlayingAudio(int volume)
    {
        var fake = new Fake(async (request, token) =>
        {
            Assert.Equal("/api/audio/volume", request.RequestUri!.AbsolutePath);
            if (request.Method == HttpMethod.Post)
                Assert.Equal($"{{\"volume\":{volume}}}", await request.Content!.ReadAsStringAsync(token));
            return Reply(HttpStatusCode.OK, $"{{\"volume\":{volume}}}");
        });
        var client = Create(fake);
        Assert.Equal(volume, (await client.GetVolumeAsync()).Volume);
        Assert.Equal(volume, (await client.SetVolumeAsync(volume)).Value.Volume);
        Assert.Equal(2, fake.Methods.Count);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.SetVolumeAsync(-1));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.SetVolumeAsync(256));
        Assert.Equal(2, fake.Methods.Count);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"volume\":-1}")]
    [InlineData("{\"volume\":256}")]
    [InlineData("{\"volume\":1.5}")]
    [InlineData("{\"volume\":\"160\"}")]
    public async Task SpeakerVolumeRejectsInvalidRobotResponses(string json)
    {
        var client = Create(new Fake((_, _) => Task.FromResult(Reply(HttpStatusCode.OK, json))));
        Assert.Equal("invalid_response", (await Assert.ThrowsAsync<RobotException>(() => client.GetVolumeAsync())).Code);
    }

    [Fact]
    public async Task VolumePostFailureIsNeverReplayed()
    {
        var fake = new Fake((_, _) => throw new HttpRequestException("synthetic failure"));
        var result = await Assert.ThrowsAsync<RobotException>(() => Create(fake).SetVolumeAsync(160));
        Assert.True(result.OutcomeUncertain);
        Assert.Single(fake.Methods);
    }

    [Fact]
    public async Task SpeechUploadIsBoundedBootScopedAndCompletionIsObservedSeparately()
    {
        var audio = new SpeechAudio(SpeechWav.Encode(new byte[480]));
        var fake = new Fake(async (request, token) =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/status") return Reply(HttpStatusCode.OK, Status);
            if (request.RequestUri.AbsolutePath == "/api/audio/play")
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal("42", Assert.Single(request.Headers.GetValues("X-StackChan-Boot-Id")));
                Assert.Equal("audio/wav", request.Content!.Headers.ContentType!.MediaType);
                Assert.Equal(audio.Wav, await request.Content.ReadAsByteArrayAsync(token));
                return Reply(HttpStatusCode.Accepted, """{"accepted":true,"bootId":42,"requestId":8,"state":"queued"}""");
            }
            Assert.Equal("/api/debug/audio-test", request.RequestUri.AbsolutePath);
            return Reply(HttpStatusCode.OK, """{"bootId":42,"requestId":8,"state":"completed","error":null}""");
        });
        var client = Create(fake);
        var receipt = await client.UploadSpeechAsync(audio);
        Assert.Equal("queued", receipt.Value.State);
        Assert.Equal("completed", (await client.WaitForAudioAsync(receipt.Value, TimeSpan.FromSeconds(1))).State);
        Assert.Equal(3, fake.Methods.Count);
        await Assert.ThrowsAsync<ArgumentException>(() => client.UploadSpeechAsync(audio with { Channels = 2 }));
        Assert.Equal(3, fake.Methods.Count);
    }

    [Fact]
    public async Task VoiceSpeechIsNeverUploadedToANewBoot()
    {
        var fake = new Fake((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            return Task.FromResult(Reply(HttpStatusCode.OK, Status));
        });
        var error = await Assert.ThrowsAsync<RobotException>(() => Create(fake).UploadSpeechAsync(
            new SpeechAudio(SpeechWav.Encode(new byte[48])), expectedBootId: 41));
        Assert.Equal("audio_uncertain", error.Code);
        Assert.Single(fake.Methods);
    }

    [Fact]
    public async Task SpeechUploadCanceledInFlightIsUncertainAndIsNotReplayed()
    {
        using var cancellation = new CancellationTokenSource();
        int posts = 0;
        var fake = new Fake(async (request, token) =>
        {
            if (request.Method == HttpMethod.Get) return Reply(HttpStatusCode.OK, Status);
            posts++;
            cancellation.Cancel();
            await Task.Delay(1, token);
            return Reply(HttpStatusCode.Accepted, "{}");
        });
        var error = await Assert.ThrowsAsync<RobotException>(() => Create(fake).UploadSpeechAsync(
            new SpeechAudio(SpeechWav.Encode(new byte[48])), cancellation.Token));
        Assert.Equal("audio_uncertain", error.Code);
        Assert.True(error.OutcomeUncertain);
        Assert.Equal(1, posts);
    }

    private const string Sensors = """
        {"top":{"initialized":true,"available":true,"error":null,"hasSample":true,"fresh":true,
        "ageMs":50,"front":0,"middle":1,"back":2},
        "light":{"initialized":true,"available":false,"error":"light_i2c_failed","hasSample":false,
        "fresh":false,"ageMs":null,"proximity":null,"als0":null,"als1":null},
        "rgb":{"active":false,"durationMs":null,"error":null},
        "petting":{"enabled":true,"soundEnabled":true,"quiet":false,"eligible":true,"ineligibleReason":null,
        "settled":true,"released":true,"touchCount":0,"releaseCount":2,"active":false,"stage":0,"soundState":"not_requested"}}
        """;

    [Fact]
    public async Task ReadsSensorsWithoutConflatingZeroAndUnavailable()
    {
        var fake = new Fake((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("/api/sensors", request.RequestUri!.AbsolutePath);
            return Task.FromResult(Reply(HttpStatusCode.OK, Sensors));
        });
        var sensors = await Create(fake).GetSensorsAsync();
        Assert.Equal(0, sensors.Top.Front);
        Assert.True(sensors.Top.Fresh);
        Assert.Null(sensors.Light.Proximity);
        Assert.Equal("light_i2c_failed", sensors.Light.Error);
        Assert.True(sensors.Petting.Eligible);
        Assert.Null(sensors.Imu);
        Assert.Single(fake.Methods);
    }

    [Fact]
    public async Task ReadsTopTouchChannelsAndObservedTimingWhenAvailable()
    {
        string payload = Sensors.Replace("\"back\":2", "\"back\":2,\"touchActive\":true," +
            "\"touchDurationMs\":230,\"sampleIntervalMs\":100", StringComparison.Ordinal);
        var client = Create(new Fake((_, _) => Task.FromResult(Reply(HttpStatusCode.OK, payload))));
        var sensors = await client.GetSensorsAsync();
        Assert.True(sensors.Top.TouchActive);
        Assert.Equal(230u, sensors.Top.TouchDurationMs);
        Assert.Equal(100u, sensors.Top.SampleIntervalMs);
    }

    [Fact]
    public async Task ReadsSchemaThreeScreenGestureDiagnosticsWithBoundedCursor()
    {
        const string page = """
            {"schemaVersion":3,"snapshotKind":"operational","bootId":42,"capacity":32,
            "oldestSeq":1,"latestSeq":6,"nextAfter":6,"hasMore":false,"overwritten":0,"dropped":0,
            "entries":[{"seq":6,"atMs":1200,"event":"gesture","status":"observed","action":"none",
            "error":"none","correlationId":0,"relatedId":0,"revision":0,
            "interactionOrigin":"physical","brightnessRequested":null,"brightnessBefore":null,"brightnessAfter":null,
            "inputSource":"screen","interaction":"double_tap","durationMs":240,
            "changedChannelMask":null,"topChannels":null,"topActive":null}]}
            """;
        var fake = new Fake((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("/api/events", request.RequestUri!.AbsolutePath);
            Assert.Contains("bootId=42", request.RequestUri.Query);
            Assert.Contains("after=5", request.RequestUri.Query);
            Assert.Contains("event=gesture", request.RequestUri.Query);
            Assert.True(request.Headers.TryGetValues("X-NetBot-Events-Schema", out var schema));
            Assert.Equal("3", Assert.Single(schema));
            return Task.FromResult(Reply(HttpStatusCode.OK, page));
        });
        var result = await Create(fake).GetOperationalEventsAsync(42, 5, eventFilter: "gesture");
        var entry = Assert.Single(result.Entries);
        Assert.Equal("double_tap", entry.Interaction);
        Assert.Equal("screen", entry.InputSource);
        Assert.Equal(240u, entry.DurationMs);
    }

    [Fact]
    public async Task RejectsMalformedTopTouchDiagnosticEvent()
    {
        const string page = """
            {"schemaVersion":3,"snapshotKind":"operational","bootId":42,"capacity":32,
            "oldestSeq":1,"latestSeq":1,"nextAfter":1,"hasMore":false,"overwritten":0,"dropped":0,
            "entries":[{"seq":1,"atMs":20,"event":"top_touch","status":"observed","action":"none",
            "error":"none","correlationId":0,"relatedId":0,"revision":0,
            "inputSource":"top_touch","interaction":"touch_started","durationMs":0,
            "changedChannelMask":2,"topChannels":[0,4,0],"topActive":true}]}
            """;
        var client = Create(new Fake((_, _) => Task.FromResult(Reply(HttpStatusCode.OK, page))));
        var error = await Assert.ThrowsAsync<RobotException>(() =>
            client.GetOperationalEventsAsync(eventFilter: "top_touch"));
        Assert.Equal("invalid_response", error.Code);
    }

    [Fact]
    public async Task ReadsImuMeasurementsAndRejectsInconsistentFreshness()
    {
        const string imu = """
            ,"imu":{"available":true,"error":null,
            "accelerationG":{"hasSample":true,"fresh":true,"ageMs":50,"x":0,"y":-0.5,"z":1},
            "gyroscopeDps":{"hasSample":false,"fresh":false,"ageMs":null,"x":null,"y":null,"z":null}}
            """;
        string payload = Sensors.TrimEnd()[..^1] + imu + "}";
        var client = Create(new Fake((_, _) => Task.FromResult(Reply(HttpStatusCode.OK, payload))));
        var sensors = await client.GetSensorsAsync();
        Assert.Equal(-0.5, sensors.Imu!.AccelerationG.Y);
        Assert.Null(sensors.Imu.GyroscopeDps.X);
        payload = payload.Replace("\"imu\":{\"available\":true", "\"imu\":{\"available\":false");
        var error = await Assert.ThrowsAsync<RobotException>(() => client.GetSensorsAsync());
        Assert.Equal("invalid_response", error.Code);
    }

    [Fact]
    public async Task IntroductionWaitsForTextThenRgbAndNeverMoves()
    {
        var calls = new List<string>();
        var fake = new Fake((request, _) =>
        {
            string key = $"{request.Method} {request.RequestUri!.AbsolutePath}";
            calls.Add(key);
            return Task.FromResult(key switch
            {
                "POST /api/display/text" => Reply(HttpStatusCode.Accepted, """{"accepted":true,"state":"queued","bootId":42,"requestId":1}"""),
                "GET /api/display/text" => Reply(HttpStatusCode.OK, """{"bootId":42,"requestId":1,"state":"completed","error":null}"""),
                "POST /api/display/rgb" => Reply(HttpStatusCode.Accepted, """{"accepted":true,"state":"queued","bootId":42,"requestId":2}"""),
                "GET /api/display/rgb" => Reply(HttpStatusCode.OK, """{"bootId":42,"requestId":2,"state":"completed","error":null}"""),
                _ => throw new InvalidOperationException(key)
            });
        });
        await SequenceDemos.IntroductionAsync(Create(fake), _ => { }, _ => Task.FromResult(false), CancellationToken.None);
        Assert.Equal(["POST /api/display/text", "GET /api/display/text", "POST /api/display/rgb", "GET /api/display/rgb"], calls);
    }

    [Fact]
    public async Task IntroductionStopsOnFailureOrOperatorStopWithoutFollowingCommands()
    {
        var calls = new List<string>();
        var fake = new Fake((request, _) =>
        {
            calls.Add(request.Method + " " + request.RequestUri!.AbsolutePath);
            return Task.FromResult(request.Method == HttpMethod.Post
                ? Reply(HttpStatusCode.Accepted, """{"accepted":true,"state":"queued","bootId":42,"requestId":1}""")
                : Reply(HttpStatusCode.OK, """{"bootId":42,"requestId":1,"state":"failed","error":"display_failed"}"""));
        });
        var error = await Assert.ThrowsAsync<RobotException>(() =>
            SequenceDemos.IntroductionAsync(Create(fake), _ => { }, _ => Task.FromResult(false), CancellationToken.None));
        Assert.Equal("demo_operation_stopped", error.Code);
        Assert.Equal(2, calls.Count);
        calls.Clear();
        await Assert.ThrowsAsync<RobotException>(() =>
            SequenceDemos.IntroductionAsync(Create(fake), _ => { }, _ => Task.FromResult(true), CancellationToken.None));
        Assert.Empty(calls);
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            SequenceDemos.IntroductionAsync(Create(fake), _ => { }, _ => Task.FromResult(false), canceled.Token));
        Assert.Empty(calls);
    }

    [Fact]
    public async Task ExpressionDemoWaitsForEachCorrelatedAction()
    {
        var actions = new List<string>();
        uint id = 0;
        string action = "";
        var fake = new Fake(async (request, token) =>
        {
            if (request.Method == HttpMethod.Post)
            {
                using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                action = json.RootElement.GetProperty("action").GetString()!;
                id = json.RootElement.GetProperty("commandId").GetUInt32();
                actions.Add(action);
            }
            string command = id == 0 ? "null" :
                $$"""{"commandId":{{id}},"action":"{{action}}","durationMs":1000,"state":"completed","error":null,"configRevision":null}""";
            return Reply(request.Method == HttpMethod.Post ? HttpStatusCode.Accepted : HttpStatusCode.OK,
                $$"""{"version":1,"bootId":42,"capabilities":["smile","sound","wink","neutral"],"command":{{command}},"quiet":false}""");
        });
        await SequenceDemos.ExpressionsAsync(Create(fake), _ => { }, _ => Task.FromResult(false), CancellationToken.None);
        Assert.Equal(["smile", "sound", "wink", "neutral"], actions);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"top":null,"light":null,"rgb":null,"petting":null}""")]
    public async Task RejectsInvalidSensorResponses(string json)
    {
        var fake = new Fake((_, _) => Task.FromResult(Reply(HttpStatusCode.OK, json)));
        var ex = await Assert.ThrowsAsync<RobotException>(() => Create(fake).GetSensorsAsync());
        Assert.Equal("invalid_response", ex.Code);
    }

    [Fact]
    public async Task ReadsTypedVersionStatusAndNetwork()
    {
        var fake = new Fake((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath switch
        {
            "/api/status" => Reply(HttpStatusCode.OK, Status),
            "/api/version" => Reply(HttpStatusCode.OK, """{"firmwareVersion":"0.3.4","protocolVersion":1}"""),
            "/api/network" => Reply(HttpStatusCode.OK, """{"state":"connected","setup":false,"error":null}"""),
            _ => throw new InvalidOperationException()
        }));
        var client = Create(fake);
        Assert.Equal("0.3.4", (await client.GetVersionAsync()).FirmwareVersion);
        Assert.Equal(42u, (await client.GetStatusAsync()).BootId);
        Assert.Equal("connected", (await client.GetNetworkAsync()).State);
        Assert.All(fake.Methods, method => Assert.Equal(HttpMethod.Get, method));
    }

    [Fact]
    public async Task SendsBootScopedMotionWithNextIdAndRevision()
    {
        var fake = new Fake(async (request, token) =>
        {
            if (request.Method == HttpMethod.Get) return Reply(HttpStatusCode.OK, Status);
            Assert.Equal("/api/motion", request.RequestUri!.AbsolutePath);
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Assert.Equal(42u, body.RootElement.GetProperty("bootId").GetUInt32());
            Assert.Equal(8u, body.RootElement.GetProperty("commandId").GetUInt32());
            Assert.Equal(3u, body.RootElement.GetProperty("configRevision").GetUInt32());
            Assert.Equal("nod", body.RootElement.GetProperty("action").GetString());
            return Reply(HttpStatusCode.Accepted, Status.Replace(
                "\"commandId\":7,\"action\":\"smile\",\"durationMs\":1000,\"state\":\"completed\",\"error\":null,\"configRevision\":null",
                "\"commandId\":8,\"action\":\"nod\",\"durationMs\":1000,\"state\":\"accepted\",\"error\":null,\"configRevision\":3"));
        });
        var result = await Create(fake).PerformAsync(RobotAction.Nod);
        Assert.Equal(HttpStatusCode.Accepted, result.StatusCode);
        Assert.Equal("accepted", result.Value.Command!.State);
    }

    [Theory]
    [InlineData(BspMotionAction.NodYes, "nod_yes")]
    [InlineData(BspMotionAction.ShakeNo, "shake_no")]
    [InlineData(BspMotionAction.Dance, "dance")]
    [InlineData(BspMotionAction.GrumpyShake, "grumpy_shake")]
    public async Task SendsExplicitBspGestureWithoutCheckedMotionRouting(BspMotionAction action, string expected)
    {
        var fake = new Fake(async (request, token) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/api/debug/motion-test", request.RequestUri!.AbsolutePath);
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Assert.Equal(expected, body.RootElement.GetProperty("action").GetString());
            return Reply(HttpStatusCode.Accepted,
                $$"""{"accepted":true,"bootId":42,"requestId":1,"action":"{{expected}}","state":"queued","physicalResult":"unverified"}""");
        });
        var receipt = await Create(fake).StartBspMotionAsync(action);
        Assert.Equal(1u, receipt.Value.RequestId);
        Assert.Single(fake.Methods);
    }

    [Fact]
    public async Task BspMotionReportsRejectionAndValidatesParametersWithoutSending()
    {
        var fake = new Fake((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            return Task.FromResult(Reply(HttpStatusCode.OK, """
                {"bootId":42,"requestId":2,"admissionReady":true,"action":"nod_yes",
                "state":"rejected","error":"stored_home_required","gestureSubmitted":false,"physicalResult":"unverified"}
                """));
        });
        var client = Create(fake);
        var state = await client.GetBspMotionAsync();
        Assert.Equal("stored_home_required", state.Error);
        Assert.Equal("rejected", state.State);
        await Assert.ThrowsAsync<ArgumentException>(() => client.StartBspMotionAsync(BspMotionAction.MoveXY, x: 0, y: 901));
        Assert.Single(fake.Methods);
    }

    [Theory]
    [InlineData(BspMotionAction.Left, "head_left", 75)]
    [InlineData(BspMotionAction.Right, "head_right", 2560)]
    [InlineData(BspMotionAction.Up, "head_up", 900)]
    [InlineData(BspMotionAction.Down, "head_down", 20)]
    public async Task SendsExplicitDirectionalAmount(BspMotionAction action, string expected, int amount)
    {
        var fake = new Fake(async (request, token) =>
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Assert.Equal(expected, body.RootElement.GetProperty("action").GetString());
            Assert.Equal(amount, body.RootElement.GetProperty("value").GetInt32());
            return Reply(HttpStatusCode.Accepted,
                $$"""{"accepted":true,"bootId":42,"requestId":1,"action":"{{expected}}","state":"queued","physicalResult":"unverified"}""");
        });
        var client = Create(fake);
        await client.StartBspMotionAsync(action, amount);
        await Assert.ThrowsAsync<ArgumentException>(() => client.StartBspMotionAsync(action, 0));
        await Assert.ThrowsAsync<ArgumentException>(() => client.StartBspMotionAsync(action,
            action is BspMotionAction.Left or BspMotionAction.Right ? 2561 : 901));
        Assert.Single(fake.Methods);
    }

    [Fact]
    public async Task BspDirectionalReadinessDistinguishesLegacyFirmware()
    {
        var fake = new Fake((_, _) => Task.FromResult(Reply(HttpStatusCode.OK, """
            {"bootId":42,"requestId":1,"admissionReady":true,"directionReferenceReady":true,
             "action":"home_go","state":"complete","error":null,"gestureSubmitted":false,"physicalResult":"unverified"}
            """)));
        Assert.True((await Create(fake).GetBspMotionAsync()).DirectionReferenceReady);
    }

    [Theory]
    [InlineData("complete", null, true)]
    [InlineData("rejected", "stored_references_unavailable", false)]
    [InlineData("uncertain", "motion_busy_or_unreadable", false)]
    public async Task ObserveHomeReportsActualTerminalState(string terminal, string? error, bool ready)
    {
        var fake = new Fake((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            return Task.FromResult(Reply(HttpStatusCode.OK,
                $$"""{"bootId":42,"requestId":1,"admissionReady":true,"directionReferenceReady":{{ready.ToString().ToLowerInvariant()}},"action":"home_go","state":"{{terminal}}","error":{{(error is null ? "null" : $"\"{error}\"")}},"gestureSubmitted":false,"physicalResult":"unverified"}"""));
        });
        var receipt = new BspMotionRequest(true, 42, 1, "home_go", "queued", "unverified");
        var reports = new List<string>();
        var state = await Demo.ObserveBspMotionAsync(Create(fake), receipt, _ => Task.FromResult(false),
            value => reports.Add(value.State), CancellationToken.None);
        Assert.Equal(terminal, state!.State);
        Assert.Equal(error, state.Error);
        Assert.Equal(ready, state.DirectionReferenceReady);
        Assert.Equal(new[] { terminal }, reports);
        Assert.Single(fake.Methods);
    }

    [Fact]
    public async Task ObserveHomeStopDoesNotContinueOrPoll()
    {
        var fake = new Fake((_, _) => Task.FromResult(Reply(HttpStatusCode.OK, """
            {"bootId":42,"requestId":1,"admissionReady":false,"directionReferenceReady":false,
             "action":"home_go","state":"running","error":null,"gestureSubmitted":false,"physicalResult":"unverified"}
            """)));
        var receipt = new BspMotionRequest(true, 42, 1, "home_go", "queued", "unverified");
        int checks = 0;
        Assert.Null(await Demo.ObserveBspMotionAsync(Create(fake), receipt, _ => Task.FromResult(++checks == 2),
            state => Assert.Equal("running", state.State), CancellationToken.None));
        Assert.Single(fake.Methods);
    }

    [Fact]
    public async Task BspMotionUncorrelatedReceiptIsUncertainAndNotRetried()
    {
        var fake = new Fake((_, _) => Task.FromResult(Reply(HttpStatusCode.Accepted,
            """{"accepted":true,"bootId":42,"requestId":0,"action":"nod_yes","state":"queued","physicalResult":"unverified"}""")));
        var ex = await Assert.ThrowsAsync<RobotException>(() => Create(fake).StartBspMotionAsync(BspMotionAction.NodYes));
        Assert.True(ex.OutcomeUncertain);
        Assert.Single(fake.Methods);
    }

    [Fact]
    public async Task BspMotionObservationRejectsAnotherRequestIdentity()
    {
        var fake = new Fake((_, _) => Task.FromResult(Reply(HttpStatusCode.OK, """
            {"bootId":42,"requestId":3,"admissionReady":false,"action":"nod_yes",
            "state":"running","error":null,"gestureSubmitted":true,"physicalResult":"unverified"}
            """)));
        var request = new BspMotionRequest(true, 42, 2, "nod_yes", "queued", "unverified");
        var ex = await Assert.ThrowsAsync<RobotException>(() => Create(fake).GetBspMotionAsync(request));
        Assert.True(ex.OutcomeUncertain);
        Assert.Single(fake.Methods);
    }

    [Fact]
    public async Task UnavailableCapabilityDoesNotPost()
    {
        var fake = new Fake((_, _) => Task.FromResult(Reply(HttpStatusCode.OK, Status)));
        var ex = await Assert.ThrowsAsync<RobotException>(() => Create(fake).PerformAsync(RobotAction.Home));
        Assert.Equal("unsupported_action", ex.Code);
        Assert.Single(fake.Methods);
    }

    [Fact]
    public async Task StopUsesFreshBootAndPreservesPendingReceipt()
    {
        var fake = new Fake(async (request, token) =>
        {
            if (request.Method == HttpMethod.Get) return Reply(HttpStatusCode.OK, Status);
            Assert.Equal("/api/stop", request.RequestUri!.AbsolutePath);
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Assert.Single(body.RootElement.EnumerateObject());
            Assert.Equal(42u, body.RootElement.GetProperty("bootId").GetUInt32());
            return Reply(HttpStatusCode.Accepted, Status.Replace("\"stopReceipt\":null",
                "\"stopReceipt\":{\"bootId\":42,\"stopId\":3,\"outcome\":\"pending\"}"));
        });
        var result = await Create(fake).StopAsync();
        Assert.Equal("pending", result.Value.Receipt.Outcome);
        Assert.Equal(3u, result.Value.Receipt.StopId);
    }

    [Fact]
    public async Task StopRejectsWrongBootReceipt()
    {
        var fake = new Fake((request, _) => Task.FromResult(request.Method == HttpMethod.Get
            ? Reply(HttpStatusCode.OK, Status)
            : Reply(HttpStatusCode.Accepted, Status.Replace("\"stopReceipt\":null",
                "\"stopReceipt\":{\"bootId\":99,\"stopId\":3,\"outcome\":\"pending\"}"))));
        var ex = await Assert.ThrowsAsync<RobotException>(() => Create(fake).StopAsync());
        Assert.True(ex.OutcomeUncertain);
    }

    [Fact]
    public async Task DiagnosticStopPreservesUnconfirmedPhysicalState()
    {
        var fake = new Fake((request, _) => Task.FromResult(request.Method == HttpMethod.Get
            ? Reply(HttpStatusCode.OK, Status)
            : Reply(HttpStatusCode.Accepted,
                """{"stopReceipt":{"bootId":42,"stopId":3,"outcome":"pending"},"rail":{"state":"pending"},"torque":"pending","physicalStop":"unverified"}""")));
        var result = await Create(fake).StopAsync();
        Assert.Equal("unverified", result.Value.Diagnostic!.PhysicalStop);
        Assert.Equal("pending", result.Value.Receipt.Outcome);
    }

    [Fact]
    public async Task WavIsAcceptedNotCompletedAndCanBeObserved()
    {
        int reads = 0;
        var fake = new Fake(async (request, token) =>
        {
            Assert.Equal("/api/debug/audio-test", request.RequestUri!.AbsolutePath);
            if (request.Method == HttpMethod.Post)
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                Assert.Equal("pet-grumpy.wav", body.RootElement.GetProperty("file").GetString());
                return Reply(HttpStatusCode.Accepted, """{"accepted":true,"state":"queued","bootId":42,"requestId":5}""");
            }
            reads++;
            return Reply(HttpStatusCode.OK, $$"""{"bootId":42,"requestId":5,"state":"{{(reads == 1 ? "playing" : "completed")}}","error":null}""");
        });
        var client = Create(fake);
        var request = await client.PlayWavAsync("pet-grumpy.wav");
        Assert.Equal(HttpStatusCode.Accepted, request.StatusCode);
        Assert.Equal("queued", request.Value.State);
        Assert.Equal("completed", (await client.WaitForAudioAsync(request.Value, TimeSpan.FromSeconds(2))).State);
    }

    [Fact]
    public async Task AudioFilesAreReadFromRobot()
    {
        var fake = new Fake((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("/api/debug/audio-files", request.RequestUri!.AbsolutePath);
            return Task.FromResult(Reply(HttpStatusCode.OK, """{"files":["pet-grumpy.wav","demo.wav"],"truncated":true}"""));
        });
        var files = await Create(fake).GetAudioFilesAsync();
        Assert.Equal(new[] { "pet-grumpy.wav", "demo.wav" }, files.Files);
        Assert.True(files.Truncated);
    }

    [Fact]
    public async Task EmptyAudioListIsValid()
    {
        var fake = new Fake((_, _) => Task.FromResult(Reply(HttpStatusCode.OK, """{"files":[],"truncated":false}""")));
        Assert.Empty((await Create(fake).GetAudioFilesAsync()).Files);
    }

    [Theory]
    [InlineData("""{"files":["../bad.wav"],"truncated":false}""")]
    [InlineData("""{"files":["song.mp3"],"truncated":false}""")]
    [InlineData("""{"truncated":false}""")]
    public async Task RejectsInvalidAudioLists(string json)
    {
        var fake = new Fake((_, _) => Task.FromResult(Reply(HttpStatusCode.OK, json)));
        var ex = await Assert.ThrowsAsync<RobotException>(() => Create(fake).GetAudioFilesAsync());
        Assert.Equal("invalid_response", ex.Code);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "endpoint_unavailable")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "sd_unavailable")]
    public async Task AudioListErrorsAreNotHidden(HttpStatusCode status, string code)
    {
        var fake = new Fake((_, _) => Task.FromResult(Reply(status, $$"""{"error":"{{code}}"}""")));
        var ex = await Assert.ThrowsAsync<RobotException>(() => Create(fake).GetAudioFilesAsync());
        Assert.Equal(status, ex.StatusCode);
        Assert.Equal(code, ex.Code);
        Assert.Single(fake.Methods);
    }

    [Theory]
    [InlineData("failed", "wav_unsupported")]
    [InlineData("canceled", null)]
    public async Task WavFailureIsReturnedAsActualState(string state, string? error)
    {
        var fake = new Fake((_, _) => Task.FromResult(Reply(HttpStatusCode.OK,
            JsonSerializer.Serialize(new { bootId = 42, requestId = 5, state, error }))));
        var actual = await Create(fake).WaitForAudioAsync(new(true, "queued", 42, 5), TimeSpan.FromSeconds(1));
        Assert.Equal(state, actual.State);
        Assert.Equal(error, actual.Error);
    }

    [Fact]
    public async Task WavIdentityChangeIsNotReportedAsCompletion()
    {
        var fake = new Fake((_, _) => Task.FromResult(Reply(HttpStatusCode.OK,
            """{"bootId":43,"requestId":5,"state":"completed","error":null}""")));
        var ex = await Assert.ThrowsAsync<RobotException>(() =>
            Create(fake).GetAudioStateAsync(new(true, "queued", 42, 5)));
        Assert.Equal("audio_uncertain", ex.Code);
    }

    [Fact]
    public async Task ListsImagesAndCorrelatesQueuedDisplayWithCompletion()
    {
        var fake = new Fake(async (request, token) =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/display/images")
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                return Reply(HttpStatusCode.OK, """{"files":["hello-dotnet.jpg"],"truncated":false}""");
            }
            Assert.Equal("/api/display/image", request.RequestUri.AbsolutePath);
            if (request.Method == HttpMethod.Post)
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                Assert.Equal("hello-dotnet.jpg", body.RootElement.GetProperty("file").GetString());
                return Reply(HttpStatusCode.Accepted, """{"accepted":true,"state":"queued","bootId":42,"requestId":7}""");
            }
            return Reply(HttpStatusCode.OK, """{"bootId":42,"requestId":7,"state":"completed","error":null}""");
        });
        var client = Create(fake);
        Assert.Equal("hello-dotnet.jpg", Assert.Single((await client.GetImagesAsync()).Files));
        var request = await client.ShowImageAsync("hello-dotnet.jpg");
        Assert.Equal("queued", request.Value.State);
        Assert.Equal(HttpStatusCode.Accepted, request.StatusCode);
        Assert.Equal("completed", (await client.GetImageStateAsync(request.Value)).State);
    }

    [Fact]
    public async Task ConsoleImageCacheRefreshReconnectAndPlayback()
    {
        int lists = 0, posts = 0;
        var fake = new Fake(async (request, token) =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/display/images")
            {
                lists++;
                if (lists == 3) return Reply(HttpStatusCode.ServiceUnavailable, """{"error":"sd_unavailable"}""");
                return Reply(HttpStatusCode.OK, lists == 1
                    ? """{"files":["first.jpg"],"truncated":false}"""
                    : """{"files":["second.jpg"],"truncated":false}""");
            }
            Assert.Equal("/api/display/image", request.RequestUri.AbsolutePath);
            Assert.Equal(HttpMethod.Post, request.Method);
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Assert.Equal("second.jpg", body.RootElement.GetProperty("file").GetString());
            posts++;
            return Reply(HttpStatusCode.Accepted, """{"accepted":true,"state":"queued","bootId":42,"requestId":1}""");
        });
        var client = Create(fake);
        var cache = new Demo.ImageListCache();
        cache.ObserveBoot(42);
        Task<ImageFileList> Load() => client.GetImagesAsync();

        Assert.Equal("first.jpg", Assert.Single((await cache.GetAsync(Load)).Files));
        Assert.Equal("first.jpg", Assert.Single((await cache.GetAsync(Load)).Files));
        Assert.Equal(1, lists);
        Assert.Equal("second.jpg", Assert.Single((await cache.GetAsync(Load, refresh: true)).Files));
        await Assert.ThrowsAsync<RobotException>(() => cache.GetAsync(Load, refresh: true));
        Assert.Equal("second.jpg", Assert.Single((await cache.GetAsync(Load)).Files));
        Assert.Equal(3, lists);
        await client.ShowImageAsync("second.jpg");
        Assert.Equal(1, posts);

        cache.Invalidate();
        Assert.Equal("second.jpg", Assert.Single((await cache.GetAsync(Load)).Files));
        Assert.Equal(4, lists);
        cache.ObserveBoot(43);
        await cache.GetAsync(Load);
        Assert.Equal(5, lists);
        await client.GetImagesAsync();
        Assert.Equal(6, lists);
    }

    [Fact]
    public async Task ConsoleImageCacheRejectsListingIfBootChangesDuringLoad()
    {
        var cache = new Demo.ImageListCache();
        cache.ObserveBoot(42);
        var pending = new TaskCompletionSource<ImageFileList>(TaskCreationOptions.RunContinuationsAsynchronously);
        var load = cache.GetAsync(() => pending.Task);
        cache.ObserveBoot(43);
        pending.SetResult(new(["old.jpg"], false));
        var error = await Assert.ThrowsAsync<RobotException>(() => load);
        Assert.Equal("image_list_uncertain", error.Code);
        Assert.Null(cache.Current);
    }

    [Fact]
    public async Task ConsoleImageCacheRetainsEmptyListUntilRefresh()
    {
        int calls = 0;
        var fake = new Fake((_, _) =>
        {
            calls++;
            return Task.FromResult(Reply(HttpStatusCode.OK, """{"files":[],"truncated":false}"""));
        });
        var client = Create(fake);
        var cache = new Demo.ImageListCache();
        Task<ImageFileList> Load() => client.GetImagesAsync();
        Assert.Empty((await cache.GetAsync(Load)).Files);
        Assert.Empty((await cache.GetAsync(Load)).Files);
        Assert.Equal(1, calls);
        Assert.Empty((await cache.GetAsync(Load, refresh: true)).Files);
        Assert.Equal(2, calls);
    }

    [Theory]
    [InlineData("""{"files":["../bad.jpg"],"truncated":false}""")]
    [InlineData("""{"files":["image.png"],"truncated":false}""")]
    [InlineData("""{"truncated":false}""")]
    public async Task RejectsInvalidImageListings(string json)
    {
        var fake = new Fake((_, _) => Task.FromResult(Reply(HttpStatusCode.OK, json)));
        var ex = await Assert.ThrowsAsync<RobotException>(() => Create(fake).GetImagesAsync());
        Assert.Equal("invalid_response", ex.Code);
    }

    [Fact]
    public async Task ImageEndpointUnavailableIsReported()
    {
        var fake = new Fake((_, _) => Task.FromResult(Reply(HttpStatusCode.NotFound, "not found")));
        var ex = await Assert.ThrowsAsync<RobotException>(() => Create(fake).GetImagesAsync());
        Assert.Equal(HttpStatusCode.NotFound, ex.StatusCode);
        Assert.Single(fake.Methods);
    }

    [Fact]
    public async Task PollsOnlyPendingImageListUntilReady()
    {
        int reads = 0;
        var fake = new Fake((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("/api/display/images", request.RequestUri!.AbsolutePath);
            return Task.FromResult(++reads == 1
                ? Reply(HttpStatusCode.ServiceUnavailable, """{"error":"image_list_pending"}""")
                : Reply(HttpStatusCode.OK, """{"files":[],"truncated":false}"""));
        });
        Assert.Empty((await Create(fake).GetImagesAsync()).Files);
        Assert.Equal(2, reads);
    }

    [Fact]
    public async Task ImageResponseMustBeQueuedAndCorrelated()
    {
        var badReceipt = new Fake((_, _) => Task.FromResult(Reply(HttpStatusCode.Accepted,
            """{"accepted":true,"state":"completed","bootId":42,"requestId":7}""")));
        var error = await Assert.ThrowsAsync<RobotException>(() => Create(badReceipt).ShowImageAsync("ok.jpg"));
        Assert.True(error.OutcomeUncertain);
        var changed = new Fake((_, _) => Task.FromResult(Reply(HttpStatusCode.OK,
            """{"bootId":42,"requestId":8,"state":"completed","error":null}""")));
        error = await Assert.ThrowsAsync<RobotException>(() =>
            Create(changed).GetImageStateAsync(new(true, "queued", 42, 7)));
        Assert.Equal("image_uncertain", error.Code);
    }

    [Theory]
    [InlineData("failed", "image_not_found")]
    [InlineData("canceled", null)]
    public async Task ImageTerminalStatesPreserveActualOutcome(string state, string? error)
    {
        var fake = new Fake((_, _) => Task.FromResult(Reply(HttpStatusCode.OK,
            JsonSerializer.Serialize(new { bootId = 42, requestId = 7, state, error }))));
        var result = await Create(fake).GetImageStateAsync(new(true, "queued", 42, 7));
        Assert.Equal(state, result.State);
        Assert.Equal(error, result.Error);
    }

    [Fact]
    public async Task ImagePostTransportFailureIsUncertainAndNotRetried()
    {
        var fake = new Fake((_, _) => throw new HttpRequestException("connection lost"));
        var error = await Assert.ThrowsAsync<RobotException>(() => Create(fake).ShowImageAsync("ok.jpg"));
        Assert.True(error.OutcomeUncertain);
        Assert.Single(fake.Methods, method => method == HttpMethod.Post);
    }

    [Fact]
    public async Task ImageRejectionAndCancellationAreNotRetried()
    {
        var fake = new Fake((_, _) => Task.FromResult(Reply(HttpStatusCode.Conflict, """{"error":"image_busy"}""")));
        var client = Create(fake);
        var error = await Assert.ThrowsAsync<RobotException>(() => client.ShowImageAsync("ok.jpg"));
        Assert.Equal("image_busy", error.Code);
        Assert.Single(fake.Methods);
        await Assert.ThrowsAsync<ArgumentException>(() => client.ShowImageAsync("../unsafe.jpg"));
        Assert.Single(fake.Methods);
        var blocked = new Fake(async (_, token) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return Reply(HttpStatusCode.OK, "{}");
        });
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Create(blocked).GetImagesAsync(cts.Token));
    }

    [Fact]
    public async Task RejectionPreservesStatusAndError()
    {
        var fake = new Fake((_, _) => Task.FromResult(Reply(HttpStatusCode.Conflict, """{"error":"audio_busy"}""")));
        var ex = await Assert.ThrowsAsync<RobotException>(() => Create(fake).PlayWavAsync("test.wav"));
        Assert.Equal(HttpStatusCode.Conflict, ex.StatusCode);
        Assert.Equal("audio_busy", ex.Code);
        Assert.False(ex.OutcomeUncertain);
    }

    [Fact]
    public async Task UncertainCommandIsNotRetried()
    {
        var fake = new Fake((request, _) => request.Method == HttpMethod.Get
            ? Task.FromResult(Reply(HttpStatusCode.OK, Status))
            : throw new HttpRequestException("connection lost"));
        var ex = await Assert.ThrowsAsync<RobotException>(() => Create(fake).PerformAsync(RobotAction.Smile));
        Assert.True(ex.OutcomeUncertain);
        Assert.Equal(2, fake.Methods.Count);
        Assert.Single(fake.Methods, m => m == HttpMethod.Post);
    }

    [Fact]
    public async Task UiAndBrightnessUseFirmwareBodies()
    {
        var fake = new Fake(async (request, token) =>
        {
            if (request.Method == HttpMethod.Get)
                return request.RequestUri!.AbsolutePath switch
                {
                    "/api/ui/screens" => Reply(HttpStatusCode.OK, """{"current":"menu","screens":[{"id":"menu","title":"Menu"}]}"""),
                    "/api/ui/screen" => Reply(HttpStatusCode.OK, """{"id":"menu","title":"Menu","elements":[{"id":"btn-settings","label":"Settings","type":"navigate","enabled":true,"motion":false}]}"""),
                    _ => throw new InvalidOperationException()
                };
            Assert.NotNull(request.Content!.Headers.ContentLength);
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            return request.RequestUri!.AbsolutePath switch
            {
                "/api/ui/screen" when body.RootElement.GetProperty("id").GetString() == "menu" =>
                    Reply(HttpStatusCode.Accepted, """{"accepted":true}"""),
                "/api/ui/touch" when body.RootElement.GetProperty("screen").GetString() == "menu" &&
                    body.RootElement.GetProperty("element").GetString() == "btn-settings" =>
                    Reply(HttpStatusCode.Accepted, """{"accepted":true}"""),
                "/api/display/brightness" when body.RootElement.GetProperty("brightness").GetInt32() == 64 =>
                    Reply(HttpStatusCode.Accepted, """{"brightness":32,"minimum":32,"maximum":192,"default":32,"pending":true,"requestedBrightness":64,"persistent":false,"error":null}"""),
                _ => throw new InvalidOperationException()
            };
        });
        var client = Create(fake);
        Assert.True((await client.NavigateScreenAsync("menu")).Value.Accepted);
        Assert.True((await client.TouchAsync("menu", "btn-settings")).Value.Accepted);
        Assert.True((await client.SetBrightnessAsync(64)).Value.Pending);
        Assert.Equal(3, fake.Methods.Count(method => method == HttpMethod.Post));
    }

    [Fact]
    public async Task ProtectedAndMotionControlsAreNotPosted()
    {
        var fake = new Fake((_, _) => Task.FromResult(Reply(HttpStatusCode.OK,
            """{"id":"menu","title":"Menu","elements":[{"id":"btn-home","label":"Home","type":"action","enabled":true,"motion":false},{"id":"btn-test","label":"Test","type":"action","enabled":true,"motion":true}]}""")));
        var client = Create(fake);
        await Assert.ThrowsAsync<RobotException>(() => client.TouchAsync("menu", "btn-home"));
        await Assert.ThrowsAsync<RobotException>(() => client.TouchAsync("menu", "btn-test"));
        await Assert.ThrowsAsync<RobotException>(() => client.NavigateScreenAsync("shutdown"));
        Assert.All(fake.Methods, method => Assert.Equal(HttpMethod.Get, method));
    }

    [Fact]
    public async Task TemporaryTextSubmitsAndObservesCompletion()
    {
        var fake = new Fake(async (request, token) =>
        {
            Assert.Equal("/api/display/text", request.RequestUri!.AbsolutePath);
            if (request.Method == HttpMethod.Post)
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                Assert.Equal("Hello StackChan", body.RootElement.GetProperty("text").GetString());
                return Reply(HttpStatusCode.Accepted,
                    """{"accepted":true,"state":"queued","bootId":42,"requestId":9}""");
            }
            return Reply(HttpStatusCode.OK,
                """{"bootId":42,"requestId":9,"state":"completed","error":null}""");
        });
        var client = Create(fake);
        var request = await client.ShowTextAsync("Hello StackChan");
        Assert.Equal(HttpStatusCode.Accepted, request.StatusCode);
        Assert.Equal("completed", (await client.GetTextStateAsync(request.Value)).State);
    }

    [Theory]
    [InlineData("")]
    [InlineData("line\nbreak")]
    public async Task TemporaryTextRejectsInvalidInput(string text)
    {
        var fake = new Fake((_, _) => Task.FromResult(Reply(HttpStatusCode.OK, "{}")));
        await Assert.ThrowsAsync<ArgumentException>(() => Create(fake).ShowTextAsync(text));
        Assert.Empty(fake.Methods);
    }

    [Fact]
    public async Task OversizedTextIsRejectedWithoutHttp()
    {
        var fake = new Fake((_, _) => Task.FromResult(Reply(HttpStatusCode.OK, "{}")));
        await Assert.ThrowsAsync<ArgumentException>(() => Create(fake).ShowTextAsync(new string('x', 65)));
        Assert.Empty(fake.Methods);
    }

    [Fact]
    public async Task TextBusyAndUncertainReceiptsArePreserved()
    {
        var busy = new Fake((_, _) => Task.FromResult(
            Reply(HttpStatusCode.Conflict, """{"error":"text_busy"}""")));
        var ex = await Assert.ThrowsAsync<RobotException>(() => Create(busy).ShowTextAsync("Hello"));
        Assert.Equal("text_busy", ex.Code);

        var badReceipt = new Fake((_, _) => Task.FromResult(Reply(HttpStatusCode.Accepted,
            """{"accepted":true,"state":"completed","bootId":42,"requestId":9}""")));
        ex = await Assert.ThrowsAsync<RobotException>(() => Create(badReceipt).ShowTextAsync("Hello"));
        Assert.True(ex.OutcomeUncertain);
    }

    [Fact]
    public async Task TextIdentityAndTerminalStateAreValidated()
    {
        var changed = new Fake((_, _) => Task.FromResult(Reply(HttpStatusCode.OK,
            """{"bootId":43,"requestId":9,"state":"completed","error":null}""")));
        var ex = await Assert.ThrowsAsync<RobotException>(() =>
            Create(changed).GetTextStateAsync(new(true, "queued", 42, 9)));
        Assert.Equal("text_uncertain", ex.Code);

        var completed = new Fake((_, _) => Task.FromResult(Reply(HttpStatusCode.OK,
            """{"bootId":42,"requestId":9,"state":"completed","error":null}""")));
        Assert.Equal("completed",
            (await Create(completed).GetTextStateAsync(new(true, "queued", 42, 9))).State);
    }

    [Fact]
    public async Task RemoteRgbSubmitsAndObservesCompletion()
    {
        var fake = new Fake(async (request, token) =>
        {
            Assert.Equal("/api/display/rgb", request.RequestUri!.AbsolutePath);
            if (request.Method == HttpMethod.Post)
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                Assert.Equal("#800080", body.RootElement.GetProperty("color").GetString());
                Assert.Equal(500, body.RootElement.GetProperty("durationMs").GetInt32());
                return Reply(HttpStatusCode.Accepted,
                    """{"accepted":true,"state":"queued","bootId":42,"requestId":10}""");
            }
            return Reply(HttpStatusCode.OK,
                """{"bootId":42,"requestId":10,"state":"completed","error":null}""");
        });
        var client = Create(fake);
        var request = await client.SetRgbAsync("#800080", 500);
        Assert.Equal("completed", (await client.GetRgbStateAsync(request.Value)).State);
    }

    [Theory]
    [InlineData("red")]
    [InlineData("#12345")]
    [InlineData("#GG00FF")]
    public async Task RemoteRgbRejectsInvalidColors(string color)
    {
        var fake = new Fake((_, _) => Task.FromResult(Reply(HttpStatusCode.OK, "{}")));
        await Assert.ThrowsAsync<ArgumentException>(() => Create(fake).SetRgbAsync(color, 500));
        Assert.Empty(fake.Methods);
    }

    [Theory]
    [InlineData(99)]
    [InlineData(30001)]
    public async Task RemoteRgbRejectsInvalidDurations(int durationMs)
    {
        var fake = new Fake((_, _) => Task.FromResult(Reply(HttpStatusCode.OK, "{}")));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            Create(fake).SetRgbAsync("#00FFFF", durationMs));
        Assert.Empty(fake.Methods);
    }

    [Fact]
    public async Task RgbBusyAndIdentityChangesAreReported()
    {
        var busy = new Fake((_, _) => Task.FromResult(
            Reply(HttpStatusCode.Conflict, """{"error":"rgb_busy"}""")));
        var ex = await Assert.ThrowsAsync<RobotException>(() =>
            Create(busy).SetRgbAsync("#00FF00", 1000));
        Assert.Equal("rgb_busy", ex.Code);

        var changed = new Fake((_, _) => Task.FromResult(Reply(HttpStatusCode.OK,
            """{"bootId":43,"requestId":10,"state":"completed","error":null}""")));
        ex = await Assert.ThrowsAsync<RobotException>(() =>
            Create(changed).GetRgbStateAsync(new(true, "queued", 42, 10)));
        Assert.Equal("rgb_uncertain", ex.Code);
    }

    [Fact]
    public async Task UnavailableDiagnosticEndpointPreservesHttpStatus()
    {
        var fake = new Fake((_, _) => Task.FromResult(Reply(HttpStatusCode.NotFound, "not found")));
        var ex = await Assert.ThrowsAsync<RobotException>(() => Create(fake).PlayWavAsync("test.wav"));
        Assert.Equal(HttpStatusCode.NotFound, ex.StatusCode);
        Assert.Equal("endpoint_unavailable", ex.Code);
    }

    [Fact]
    public async Task FailedStopPreservesErrorAndReceipt()
    {
        var fake = new Fake((request, _) => Task.FromResult(request.Method == HttpMethod.Get
            ? Reply(HttpStatusCode.OK, Status)
            : Reply(HttpStatusCode.ServiceUnavailable,
                """{"error":"stop_unconfirmed","stopReceipt":{"bootId":42,"stopId":3,"outcome":"failed"}}""")));
        var ex = await Assert.ThrowsAsync<RobotException>(() => Create(fake).StopAsync());
        Assert.Equal("stop_unconfirmed", ex.Code);
        Assert.Equal(3u, ex.Response!.Value.GetProperty("stopReceipt").GetProperty("stopId").GetUInt32());
        Assert.True(ex.OutcomeUncertain);
    }

    [Theory]
    [InlineData("https://192.168.1.1")]
    [InlineData("http://example.com")]
    [InlineData("http://192.168.1.1/path")]
    [InlineData("http://8.8.8.8")]
    public void RejectsInvalidEndpoints(string address) =>
        Assert.Throws<ArgumentException>(() => new StackChanClient(new HttpClient(), address));

    [Fact]
    public async Task HonorsCancellation()
    {
        var fake = new Fake(async (_, token) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return Reply(HttpStatusCode.OK, Status);
        });
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Create(fake).GetStatusAsync(cts.Token));
    }

    [Fact]
    public async Task MicrophoneCaptureKeepsIdentityBoundStatusAndExplicitPcmDownload()
    {
        int calls = 0;
        var fake = new Fake(async (request, token) =>
        {
            calls++;
            if (request.Method == HttpMethod.Post)
            {
                Assert.Equal("/api/microphone/capture", request.RequestUri!.AbsolutePath);
                Assert.Equal("""{"bootId":42,"requestId":1,"durationMs":1000}""",
                    await request.Content!.ReadAsStringAsync(token));
                return Reply(HttpStatusCode.Accepted,
                    """{"version":1,"bootId":42,"requestId":1,"durationMs":1000,"sampleRate":16000,"channels":1,"bitsPerSample":16,"state":"queued","byteLength":0,"error":null}""");
            }

            Assert.Equal(HttpMethod.Get, request.Method);
            if (request.RequestUri!.AbsolutePath.EndsWith("/download", StringComparison.Ordinal))
            {
                var response = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent([0, 128, 255, 127])
                };
                response.Headers.Add("X-Microphone-Sample-Rate", "16000");
                response.Headers.Add("X-Microphone-Channels", "1");
                response.Headers.Add("X-Microphone-Bits-Per-Sample", "16");
                response.Headers.Add("X-Microphone-Boot-Id", "42");
                response.Headers.Add("X-Microphone-Request-Id", "1");
                return response;
            }
            Assert.Equal("?bootId=42&requestId=1", request.RequestUri.Query);
            return Reply(HttpStatusCode.OK,
                """{"version":1,"bootId":42,"requestId":1,"durationMs":1000,"sampleRate":16000,"channels":1,"bitsPerSample":16,"state":"completed","byteLength":4,"error":null}""");
        });
        var client = Create(fake);
        var started = await client.StartMicrophoneCaptureAsync(42, 1, 1000);
        Assert.Equal("queued", started.Value.State);
        var state = await client.GetMicrophoneCaptureAsync(42, 1);
        Assert.Equal("completed", state.State);
        var pcm = await client.DownloadMicrophonePcmAsync(42, 1);
        Assert.Equal(new byte[] { 0, 128, 255, 127 }, pcm.Value.Data);
        Assert.Equal(3, calls);
    }

    [Fact]
    public async Task ThreeSecondMicrophoneRequestRetainsTheLegacyFixedCaptureContract()
    {
        var fake = new Fake(async (request, token) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("""{"bootId":42,"requestId":1,"durationMs":3000}""",
                await request.Content!.ReadAsStringAsync(token));
            return Reply(HttpStatusCode.Accepted,
                """{"version":1,"bootId":42,"requestId":1,"durationMs":3000,"sampleRate":16000,"channels":1,"bitsPerSample":16,"state":"queued","byteLength":0,"error":null}""");
        });

        var result = await Create(fake).StartMicrophoneCaptureAsync(42, 1, 3000);
        Assert.Equal(3000, result.Value.DurationMs);
        Assert.Equal(HttpMethod.Post, Assert.Single(fake.Methods));
    }

    [Fact]
    public async Task SmartCaptureCanBeStartedAndLocalCaptureCanBeDiscoveredByPolling()
    {
        var smartStart = new Fake(async (request, token) =>
        {
            Assert.Equal("""{"bootId":42,"requestId":1,"durationMs":15000,"mode":"smart"}""",
                await request.Content!.ReadAsStringAsync(token));
            return Reply(HttpStatusCode.Accepted,
                """{"version":1,"bootId":42,"requestId":1,"durationMs":15000,"actualDurationMs":0,"sampleRate":16000,"channels":1,"bitsPerSample":16,"state":"queued","byteLength":0,"mode":"smart","activation":"remote","speechDetected":false,"error":null}""");
        });
        var started = await Create(smartStart).StartSmartMicrophoneCaptureAsync(42, 1);
        Assert.Equal("smart", started.Value.Mode);
        Assert.Equal("remote", started.Value.Activation);

        var localCapture = new Fake((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("/api/microphone/capture", request.RequestUri!.AbsolutePath);
            Assert.Equal(string.Empty, request.RequestUri.Query);
            return Task.FromResult(Reply(HttpStatusCode.OK,
                """{"version":1,"bootId":42,"requestId":2,"durationMs":15000,"actualDurationMs":1220,"sampleRate":16000,"channels":1,"bitsPerSample":16,"state":"completed","byteLength":39040,"mode":"smart","activation":"local","speechDetected":true,"error":null,"downloadAvailable":true}"""));
        });
        var discovered = await Create(localCapture).GetMicrophoneCaptureAsync();
        Assert.Equal(2u, discovered.RequestId);
        Assert.Equal(1220, discovered.ActualDurationMs);
        Assert.Equal(39040, discovered.ByteLength);
        Assert.Equal("local", discovered.Activation);
        Assert.Equal(HttpMethod.Get, Assert.Single(localCapture.Methods));
    }

    [Fact]
    public async Task LocalPreparationAndListeningAreDiscoverableWithoutStartingAnotherCapture()
    {
        string[] states = ["preparing", "listening", "speech_detected"];
        int next = 0;
        var fake = new Fake((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal(string.Empty, request.RequestUri!.Query);
            string state = states[next++];
            return Task.FromResult(Reply(HttpStatusCode.OK,
                $$"""{"version":1,"bootId":42,"requestId":7,"durationMs":15000,"actualDurationMs":0,"sampleRate":16000,"channels":1,"bitsPerSample":16,"state":"{{state}}","byteLength":0,"mode":"smart","activation":"local","speechDetected":{{(state == "speech_detected" ? "true" : "false")}},"error":null,"downloadAvailable":false}"""));
        });
        var client = Create(fake);
        foreach (string expected in states)
        {
            var capture = await client.GetMicrophoneCaptureAsync();
            Assert.Equal(expected, capture.State);
            Assert.Equal(7u, capture.RequestId);
            Assert.Equal("local", capture.Activation);
        }
        Assert.All(fake.Methods, method => Assert.Equal(HttpMethod.Get, method));
    }

    [Fact]
    public async Task MicrophoneDownloadReadsMaximumFirmware062Payload()
    {
        byte[] expected = Enumerable.Range(0, 480000).Select(i => (byte)i).ToArray();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        Task server = Task.Run(async () =>
        {
            using var socket = await listener.AcceptSocketAsync(timeout.Token);
            await using var stream = new NetworkStream(socket);
            byte[] request = new byte[4096];
            if (await stream.ReadAsync(request, timeout.Token) == 0)
                throw new IOException("No HTTP request received.");
            byte[] headers = Encoding.ASCII.GetBytes(
                "HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nContent-Length: 480000\r\n" +
                "Cache-Control: no-store\r\nConnection: close\r\nX-Content-Type-Options: nosniff\r\n" +
                "X-Microphone-Sample-Rate: 16000\r\nX-Microphone-Channels: 1\r\n" +
                "X-Microphone-Bits-Per-Sample: 16\r\nX-Microphone-Boot-Id: 3361040507\r\n" +
                "X-Microphone-Request-Id: 1\r\n\r\n");
            await stream.WriteAsync(headers, timeout.Token);
            await stream.WriteAsync(expected, timeout.Token);
        }, timeout.Token);
        using var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            ConnectCallback = async (_, token) =>
            {
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
                await socket.ConnectAsync(listener.LocalEndpoint, token);
                return new NetworkStream(socket, ownsSocket: true);
            }
        };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
        var client = new StackChanClient(http, "http://192.168.10.1");

        var result = await client.DownloadMicrophonePcmAsync(3361040507, 1, timeout.Token);
        await server;
        Assert.Equal(expected, result.Value.Data);
        byte[] wav = MicrophoneWav.Encode(result.Value.Data);
        Assert.Equal(480044, wav.Length);
        Assert.Equal(expected, wav[44..]);
    }

    [Fact]
    public async Task MicrophoneDownloadDoesNotReadPastTheDeclaredBody()
    {
        byte[] expected = new byte[480000];
        var fake = new Fake((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new DisconnectAfterBodyStream(expected))
            };
            response.Content.Headers.ContentLength = expected.Length;
            response.Headers.Add("X-Microphone-Sample-Rate", "16000");
            response.Headers.Add("X-Microphone-Channels", "1");
            response.Headers.Add("X-Microphone-Bits-Per-Sample", "16");
            response.Headers.Add("X-Microphone-Boot-Id", "3361040507");
            response.Headers.Add("X-Microphone-Request-Id", "1");
            return Task.FromResult(response);
        });

        var result = await Create(fake).DownloadMicrophonePcmAsync(3361040507, 1);
        Assert.Equal(expected, result.Value.Data);
        Assert.Single(fake.Methods);
    }

    [Fact]
    public async Task MicrophoneDownloadReportsTruncatedBodyWithoutRetry()
    {
        var fake = new Fake((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(new byte[4])
            };
            response.Content.Headers.ContentLength = 480000;
            response.Headers.Add("X-Microphone-Sample-Rate", "16000");
            response.Headers.Add("X-Microphone-Channels", "1");
            response.Headers.Add("X-Microphone-Bits-Per-Sample", "16");
            response.Headers.Add("X-Microphone-Boot-Id", "3361040507");
            response.Headers.Add("X-Microphone-Request-Id", "1");
            return Task.FromResult(response);
        });

        var error = await Assert.ThrowsAsync<RobotException>(() =>
            Create(fake).DownloadMicrophonePcmAsync(3361040507, 1));
        Assert.Equal("microphone_uncertain", error.Code);
        Assert.True(error.OutcomeUncertain);
        Assert.Contains("4 of 480000 bytes", error.Message);
        Assert.Contains("ended before", error.Message);
        Assert.Single(fake.Methods);
    }

    [Fact]
    public async Task MicrophoneDownloadReportsTransportFailureWithoutRetry()
    {
        var fake = new Fake((_, _) => throw new HttpRequestException("synthetic disconnect"));
        var error = await Assert.ThrowsAsync<RobotException>(() =>
            Create(fake).DownloadMicrophonePcmAsync(3361040507, 1));
        Assert.True(error.OutcomeUncertain);
        Assert.Contains("before response headers", error.Message);
        Assert.Contains("HttpRequestException: synthetic disconnect", error.Message);
        Assert.Single(fake.Methods);
    }

    [Fact]
    public async Task MicrophoneDownloadIdentifiesDuplicateHeaders()
    {
        var fake = new Fake((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(new byte[4])
            };
            response.Headers.TryAddWithoutValidation("X-Microphone-Sample-Rate", ["16000", "16000"]);
            return Task.FromResult(response);
        });
        var error = await Assert.ThrowsAsync<RobotException>(() =>
            Create(fake).DownloadMicrophonePcmAsync(3361040507, 1));
        Assert.True(error.OutcomeUncertain);
        Assert.Contains("X-Microphone-Sample-Rate", error.Message);
        Assert.Single(fake.Methods);
    }

    private sealed class DisconnectAfterBodyStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Position == Length) throw new IOException("Synthetic connection reset after complete body.");
            return base.ReadAsync(buffer, cancellationToken);
        }
    }

    [Fact]
    public async Task MicrophoneAvailabilityIsTypedAndBackwardCompatible()
    {
        string payload = """{"version":1,"bootId":42,"requestId":1,"durationMs":3000,"sampleRate":16000,"channels":1,"bitsPerSample":16,"state":"completed","byteLength":96000,"error":null,"downloadAvailable":false}""";
        var client = Create(new Fake((_, _) => Task.FromResult(Reply(HttpStatusCode.OK, payload))));
        Assert.False((await client.GetMicrophoneCaptureAsync()).DownloadAvailable);
        payload = payload.Replace(",\"downloadAvailable\":false", "");
        Assert.Null((await client.GetMicrophoneCaptureAsync()).DownloadAvailable);
        payload = payload.Replace("\"state\":\"completed\",\"byteLength\":96000",
            "\"state\":\"recording\",\"byteLength\":0").Replace("\"error\":null", "\"error\":null,\"downloadAvailable\":true");
        var error = await Assert.ThrowsAsync<RobotException>(() => client.GetMicrophoneCaptureAsync());
        Assert.Equal("microphone_uncertain", error.Code);
    }

    [Fact]
    public async Task MicrophoneCancellationIsCorrelatedAndNeverRetried()
    {
        var fake = new Fake(async (request, token) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/api/microphone/capture/cancel", request.RequestUri!.AbsolutePath);
            Assert.Equal("""{"bootId":42,"requestId":7}""",
                await request.Content!.ReadAsStringAsync(token));
            return Reply(HttpStatusCode.Accepted,
                """{"version":1,"bootId":42,"requestId":7,"durationMs":3000,"sampleRate":16000,"channels":1,"bitsPerSample":16,"state":"canceling","byteLength":0,"error":null}""");
        });
        var result = await Create(fake).CancelMicrophoneCaptureAsync(42, 7);
        Assert.Equal("canceling", result.Value.State);
        Assert.Single(fake.Methods);
    }

    [Fact]
    public async Task UncertainMicrophoneStartIsNotReplayed()
    {
        var fake = new Fake((_, _) => throw new HttpRequestException("synthetic disconnect"));
        var error = await Assert.ThrowsAsync<RobotException>(() =>
            Create(fake).StartMicrophoneCaptureAsync(42, 3, 250));
        Assert.True(error.OutcomeUncertain);
        Assert.Single(fake.Methods);
    }

    private static StackChanClient Create(Fake fake) => new(new HttpClient(fake), "http://192.168.10.1");

    private sealed class Fake(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        public List<HttpMethod> Methods { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Methods.Add(request.Method);
            return send(request, cancellationToken);
        }
    }
}
