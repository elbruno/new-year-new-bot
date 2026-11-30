// Goal: Verify ConsoleDemo rendering and interactive console behavior.
// Responsibilities: Cover displayed robot data, menus, and safe console interaction.
// How it works: Synthetic data is rendered through a captured Spectre.Console instance.
using Spectre.Console;
using StackChan.RobotClient;
using System.Net;
using System.Text;
using System.Text.Json;
using Xunit;

namespace StackChan.RobotClient.Tests;

public sealed class ConsoleVisualTests
{
    private const string ConnectionStatus = """
        {"version":1,"bootId":42,"firmwareVersion":"0.7.3","capabilities":["sound"],
         "quiet":false,"command":null}
        """;
    private sealed class RobotHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            send(request, token);
    }
    private static HttpResponseMessage RobotReply(string json, HttpStatusCode code = HttpStatusCode.OK) =>
        new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task InitialConnectionRetriesOnlyReadsAndRefreshesFirmware()
    {
        int calls = 0, delays = 0;
        using var http = new HttpClient(new RobotHandler((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("/api/status", request.RequestUri!.AbsolutePath);
            if (++calls == 1) throw new HttpRequestException("synthetic first connection failure");
            return Task.FromResult(RobotReply(ConnectionStatus));
        }));
        var progress = new List<int>();
        var result = await Demo.RefreshAsync(new(http, "http://192.168.10.1"), 3, onAttempt: progress.Add,
            delay: (duration, _) => { Assert.Equal(TimeSpan.FromMilliseconds(500), duration); delays++; return Task.CompletedTask; });
        Assert.Equal(("0.7.3", "Connected"), result);
        Assert.Equal(new[] { 1, 2 }, progress);
        Assert.Equal(2, calls);
        Assert.Equal(1, delays);
    }

    [Fact]
    public async Task InitialConnectionRetriesAnExpiredRequestDeadline()
    {
        int calls = 0;
        using var http = new HttpClient(new RobotHandler(async (_, token) =>
        {
            if (++calls == 1) await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return RobotReply(ConnectionStatus);
        }));
        var result = await Demo.RefreshAsync(new(http, "http://192.168.10.1"), 3,
            delay: (_, _) => Task.CompletedTask);
        Assert.Equal(("0.7.3", "Connected"), result);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task InitialConnectionStopsAfterThreeFailuresAndShowsAddressReasonAndReconnect()
    {
        int calls = 0, delays = 0;
        using var http = new HttpClient(new RobotHandler((_, _) =>
        {
            calls++;
            return Task.FromResult(RobotReply("""{"error":"device_busy"}""", HttpStatusCode.ServiceUnavailable));
        }));
        var result = await Demo.RefreshAsync(new(http, "http://192.168.10.1"), 3,
            delay: (_, _) => { delays++; return Task.CompletedTask; });
        Assert.Equal(3, calls);
        Assert.Equal(2, delays);
        Assert.Equal("Unknown", result.Firmware);
        using var output = new StringWriter();
        CreateConsole(output).Write(Demo.BuildHeader(result.Firmware, result.Connection, "192.168.10.1"));
        Assert.Contains("192.168.10.1", output.ToString());
        Assert.Contains("device_busy", output.ToString());
        Assert.Contains("Reconnect", output.ToString());
    }

    [Fact]
    public async Task InitialConnectionUsesVersionFallbackAndDoesNotRetryInvalidStatus()
    {
        int calls = 0;
        using var http = new HttpClient(new RobotHandler((request, _) =>
        {
            calls++;
            return Task.FromResult(RobotReply(request.RequestUri!.AbsolutePath == "/api/version" ?
                """{"firmwareVersion":"0.7.3","protocolVersion":1}""" :
                """{"version":1,"bootId":42,"capabilities":[]}"""));
        }));
        Assert.Equal(("0.7.3", "Connected"), await Demo.RefreshAsync(new(http, "http://192.168.10.1"), 3));
        Assert.Equal(2, calls);
        int invalidCalls = 0;
        using var invalid = new HttpClient(new RobotHandler((_, _) =>
        {
            invalidCalls++;
            return Task.FromResult(RobotReply("""{"version":1,"bootId":0,"capabilities":[]}"""));
        }));
        var result = await Demo.RefreshAsync(new(invalid, "http://192.168.10.1"), 3);
        Assert.Equal(1, invalidCalls);
        Assert.Contains("invalid_response", result.Connection);
    }

    [Fact]
    public async Task InitialConnectionCancellationDoesNotScheduleAnotherAttempt()
    {
        using var cancellation = new CancellationTokenSource();
        int calls = 0;
        using var http = new HttpClient(new RobotHandler((_, token) =>
        {
            calls++;
            cancellation.Cancel();
            token.ThrowIfCancellationRequested();
            throw new InvalidOperationException();
        }));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Demo.RefreshAsync(new(http, "http://192.168.10.1"), 3, cancellation.Token));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task VolumeMenuAppliesPresetsAndCustomValuesWithoutAutomaticTestSound()
    {
        int volume = 160;
        var writes = new List<int>();
        using var http = new HttpClient(new RobotHandler(async (request, token) =>
        {
            Assert.Equal("/api/audio/volume", request.RequestUri!.AbsolutePath);
            if (request.Method == HttpMethod.Post)
            {
                using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                volume = json.RootElement.GetProperty("volume").GetInt32();
                writes.Add(volume);
            }
            return RobotReply($"{{\"volume\":{volume}}}");
        }));
        var choices = new Queue<string>(["Mute (0)", "Low (40)", "Medium (100)", "High (160)", "Maximum (255)", "Custom", "Back"]);
        var reports = new List<string>();
        await Demo.SpeakerVolumeAsync(new(http, "http://192.168.10.1"), (title, offered) =>
        {
            Assert.Contains($"{volume} / 255", title);
            Assert.Contains("Play built-in sound", offered);
            return choices.Dequeue();
        }, () => 73, reports.Add, CancellationToken.None);
        Assert.Equal(new[] { 0, 40, 100, 160, 255, 73 }, writes);
        Assert.All(reports, text => Assert.Contains("No test sound was played", text));
    }

    [Fact]
    public async Task VolumeMenuPlaysBuiltInSoundOnlyWhenExplicitlySelected()
    {
        int sounds = 0;
        using var http = new HttpClient(new RobotHandler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/audio/volume")
                return Task.FromResult(RobotReply("""{"volume":160}"""));
            if (request.RequestUri.AbsolutePath == "/api/status")
                return Task.FromResult(RobotReply(ConnectionStatus));
            Assert.Equal("/api/actions", request.RequestUri.AbsolutePath);
            Assert.Equal(HttpMethod.Post, request.Method);
            sounds++;
            return Task.FromResult(RobotReply("""
                {"version":1,"bootId":42,"capabilities":["sound"],
                 "command":{"commandId":1,"action":"sound","durationMs":1000,"state":"completed","configRevision":null}}
                """, HttpStatusCode.Accepted));
        }));
        var robot = new StackChanClient(http, "http://192.168.10.1");
        await Demo.SpeakerVolumeAsync(robot, (_, _) => "Back", () => throw new InvalidOperationException(),
            _ => { }, CancellationToken.None);
        Assert.Equal(0, sounds);
        var choices = new Queue<string>(["Play built-in sound", "Back"]);
        await Demo.SpeakerVolumeAsync(robot, (_, _) => choices.Dequeue(), () => throw new InvalidOperationException(),
            _ => { }, CancellationToken.None);
        Assert.Equal(1, sounds);
    }

    [Theory]
    [InlineData(BspMotionAction.Left)]
    [InlineData(BspMotionAction.Right)]
    [InlineData(BspMotionAction.Up)]
    [InlineData(BspMotionAction.Down)]
    public void DirectionInputSupportsDefaultCustomInvalidAndEscape(BspMotionAction action)
    {
        static ConsoleKeyInfo Key(ConsoleKey key, char value = '\0') => new(value, key, false, false, false);
        int? Read(params ConsoleKeyInfo[] keys)
        {
            var input = new Queue<ConsoleKeyInfo>(keys);
            return Demo.ReadDirectionAmount(action, input.Dequeue, _ => { });
        }
        var prompt = new System.Text.StringBuilder();
        Assert.Equal(100, Demo.ReadDirectionAmount(action, () => Key(ConsoleKey.Enter), text => prompt.Append(text)));
        Assert.Contains("default 100", prompt.ToString());
        Assert.Equal(75, Read(Key(ConsoleKey.D7, '7'), Key(ConsoleKey.D5, '5'), Key(ConsoleKey.Enter)));
        Assert.Null(Read(Key(ConsoleKey.Escape)));
        Assert.Null(Read(Key(ConsoleKey.D0, '0'), Key(ConsoleKey.Enter), Key(ConsoleKey.Escape)));
    }

    [Fact]
    public void MotionMenuExposesExplicitGesturesAndIndependentStop()
    {
        Assert.Equal(BspMotionAction.NodYes, Demo.BspMotionSelection("Nod Yes"));
        Assert.Equal(BspMotionAction.ShakeNo, Demo.BspMotionSelection("Shake No"));
        Assert.Equal(BspMotionAction.Dance, Demo.BspMotionSelection("Dance"));
        Assert.Equal(BspMotionAction.GrumpyShake, Demo.BspMotionSelection("Grumpy Shake"));
        Assert.Contains("STOP", Demo.BspMotionChoices);
        Assert.Contains("Back", Demo.BspMotionChoices);
        Assert.Null(Demo.BspMotionSelection("STOP"));
    }

    [Fact]
    public void MainMenuUsesDistinctStableIdentitiesAndLabels()
    {
        var choices = Enum.GetValues<Demo.MainMenu>();
        Assert.Equal(15, choices.Length);
        Assert.Equal(15, choices.Select(Demo.MainMenuLabel).Distinct().Count());
        Assert.Equal("🎙️ Talk to StackChan", Demo.MainMenuLabel(Demo.MainMenu.Talk));
        Assert.Equal("🔎 Sensors & Petting Diagnostics", Demo.MainMenuLabel(Demo.MainMenu.Sensors));
        Assert.Equal("🎙️ Microphone Capture (max 15 s)", Demo.MainMenuLabel(Demo.MainMenu.Microphone));
        Assert.Equal("🛑 STOP", Demo.MainMenuLabel(Demo.MainMenu.Stop));
        Assert.Equal("🖼️ Images from microSD", Demo.MainMenuLabel(Demo.MainMenu.Images));
    }

    [Fact]
    public void SensorDisplayDistinguishesUnavailableAndChangedValues()
    {
        var old = new SensorDiagnostics(new(true, true, null, true, true, 80, 0, 0, 0),
            new(false, false, "light_unavailable", false, false, null, null, null, null),
            new(false, null, null), new(true, true, false, true, null, true, true, 0, 2, false, 0, "not_requested"));
        var current = old with { Top = old.Top with { Front = 1 } };
        using var output = new StringWriter();
        CreateConsole(output).Write(Demo.BuildSensorsView(current, old, 1));
        var text = output.ToString();
        Assert.Contains("1 / 0 / 0 *", text);
        Assert.Contains("Not sampled", text);
        Assert.Contains("light_unavailable", text);
        Assert.Contains("not_requested", text);
        Assert.Contains("older firmware", text);
    }

    [Fact]
    public void SensorDisplayShowsImuValuesAndUnits()
    {
        var sensors = new SensorDiagnostics(new(true, true, null, false, false, null, null, null, null),
            new(false, false, "unavailable", false, false, null, null, null, null),
            new(false, null, null), new(true, true, false, true, null, true, true, 0, 0, false, 0, "not_requested"))
        {
            Imu = new(true, null, new(true, true, 50, 0, -0.5, 1),
                new(false, false, null, null, null, null))
        };
        using var output = new StringWriter();
        CreateConsole(output).Write(Demo.BuildSensorsView(sensors, null, 0));
        Assert.Contains("Acceleration X / Y / Z (g)", output.ToString());
        Assert.Contains("Gyroscope X / Y / Z (deg/s)", output.ToString());
        Assert.Contains("Unavailable", output.ToString());
    }

    [Fact]
    public void LiveInteractionViewsShowSemanticGesturesAndSampledTopTransitions()
    {
        var gesture = new OperationalEventEntry(8, 1200, "gesture", "observed", "none", "none",
            0, 0, 0, "screen", "long_press", 840, null, null, null);
        using var gestureOutput = new StringWriter();
        CreateConsole(gestureOutput).Write(Demo.BuildScreenGestureView([gesture]));
        Assert.Contains("long_press", gestureOutput.ToString());
        Assert.Contains("840 ms", gestureOutput.ToString());
        Assert.Contains("No action assigned", gestureOutput.ToString());

        var old = new SensorDiagnostics(new(true, true, null, true, true, 80, 0, 1, 0),
            new(false, false, "light_unavailable", false, false, null, null, null, null),
            new(false, null, null), new(true, true, false, true, null, true, true, 0, 2, false, 0, "not_requested"));
        var sensors = old with
        {
            Top = old.Top with { TouchActive = true, TouchDurationMs = 230, SampleIntervalMs = 100 }
        };
        var transition = new OperationalEventEntry(9, 1300, "top_touch", "observed", "none", "none",
            0, 0, 0, "top_touch", "touch_started", 0, 2, [0, 1, 0], true);
        using var topOutput = new StringWriter();
        CreateConsole(topOutput).Write(Demo.BuildTopTouchMonitorView(sensors, [transition]));
        Assert.Contains("Front / Middle / Back", topOutput.ToString());
        Assert.Contains("Active", topOutput.ToString());
        Assert.Contains("230 ms", topOutput.ToString());
        Assert.Contains("touch_started", topOutput.ToString());
        Assert.Contains("[0, 1, 0]", topOutput.ToString());
    }

    [Fact]
    public void LiveInteractionViewsRenderDynamicBracketsLiterally()
    {
        var sensors = new SensorDiagnostics(new(true, true, "sensor [detail]", true, true, 80, 0, 0, 0),
            new(false, false, null, false, false, null, null, null, null),
            new(false, null, null), new(true, true, false, true, null, true, true, 0, 0, false, 0, "not_requested"));
        int[][] channels = [[0, 0, 0], [1, 0, 0], [0, 2, 0], [0, 0, 3], [1, 2, 3]];
        var transitions = channels.Select((values, i) =>
            new OperationalEventEntry((uint)i + 1, 100, "top_touch", "observed", "none", "none",
                0, 0, 0, "top_touch", "touch [changed]", 0, 1, values, true)).ToArray();
        using var topOutput = new StringWriter();
        var topConsole = CreateConsole(topOutput);
        topConsole.Profile.Width = 160;
        topConsole.Write(Demo.BuildTopTouchMonitorView(sensors, transitions, "note [retry]"));
        foreach (var values in channels)
            Assert.Contains($"[{string.Join(", ", values)}]", topOutput.ToString());
        Assert.Contains("sensor [detail]", topOutput.ToString());
        Assert.Contains("note [retry]", topOutput.ToString());
        Assert.Contains("touch [changed]", topOutput.ToString());

        var gesture = new OperationalEventEntry(1, 200, "gesture", "status [ok]", "action [test]", "none",
            0, 0, 0, "source [screen]", "tap [test]", 30, null, null, null);
        using var gestureOutput = new StringWriter();
        var gestureConsole = CreateConsole(gestureOutput);
        gestureConsole.Profile.Width = 160;
        gestureConsole.Write(Demo.BuildScreenGestureView([gesture]));
        Assert.Contains("tap [test]", gestureOutput.ToString());
        Assert.Contains("source [screen]", gestureOutput.ToString());
        Assert.Contains("action [test] / status [ok]", gestureOutput.ToString());
    }

    [Theory]
    [InlineData("Connected")]
    [InlineData("Disconnected")]
    [InlineData("Connecting [now]")]
    public void HeaderFitsA48ColumnConsole(string status)
    {
        using var output = new StringWriter();
        var console = CreateConsole(output);
        console.Profile.Width = 48;
        console.Write(Demo.BuildHeader("1.2.3", status));
        string rendered = output.ToString();
        Assert.Contains("STACKCHAN CONTROL", rendered);
        Assert.Contains("Firmware: 1.2.3", rendered);
        Assert.Contains(status, rendered);
        Assert.Contains("New Year New Bot", rendered);
        string[] lines = rendered.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(6, lines.Length);
        string[] face = ["╭──╮", "│●●│", "│ᴗ │", "╰──╯"];
        string[] labels = ["🤖 STACKCHAN CONTROL", "🔃 Firmware: 1.2.3", $"🛜 {status}", "🥳 New Year New Bot"];
        for (int i = 0; i < face.Length; i++)
        {
            Assert.Equal(4, face[i].GetCellWidth());
            Assert.Contains(face[i], lines[i + 1]);
            Assert.Contains(labels[i], lines[i + 1]);
        }
        Assert.All(lines, line => Assert.True(line.GetCellWidth() <= 48));
        Assert.StartsWith("╭", lines[0]);
        Assert.EndsWith("╮", lines[0]);
        Assert.StartsWith("╰", lines[^1]);
        Assert.EndsWith("╯", lines[^1]);
    }

    [Fact]
    public void HeaderWrapsWithinNarrowConsole()
    {
        using var output = new StringWriter();
        var console = CreateConsole(output);
        console.Profile.Width = 25;
        console.Write(Demo.BuildHeader("1.2.3", "Connected"));
        string[] lines = output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.All(lines, line => Assert.True(line.GetCellWidth() <= 25));
        Assert.All(lines[1..^1], line =>
        {
            Assert.StartsWith("│", line);
            Assert.EndsWith("│", line);
        });
        Assert.StartsWith("╭", lines[0]);
        Assert.EndsWith("╮", lines[0]);
        Assert.StartsWith("╰", lines[^1]);
        Assert.EndsWith("╯", lines[^1]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ImageStatusIsUsedOnlyForRealLoadsAndRefresh(bool interactive)
    {
        using var output = new StringWriter();
        var console = CreateConsole(output, interactive);
        var cache = new Demo.ImageListCache();
        int requests = 0;
        Task<ImageFileList> Load() => Demo.LoadImagesWithStatusAsync(console, async token =>
        {
            requests++;
            await Task.Delay(200, token);
            return new ImageFileList(["hello.jpg"], false);
        }, () => false, _ => throw new InvalidOperationException(), CancellationToken.None);

        await cache.GetAsync(Load);
        string firstOutput = output.ToString();
        Assert.Contains("Reading images from microSD", firstOutput);
        await cache.GetAsync(Load);
        Assert.Equal(firstOutput, output.ToString());
        Assert.Equal(1, requests);
        await cache.GetAsync(Load, refresh: true);
        Assert.Equal(2, requests);
        Assert.True(output.ToString().Split("Reading images from microSD").Length - 1 >= 2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StopIsSentWhileImageListingIsPending(bool interactive)
    {
        using var output = new StringWriter();
        var console = CreateConsole(output, interactive);
        var listing = new TaskCompletionSource<ImageFileList>(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopCalled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool pressed = false;
        var loading = Demo.LoadImagesWithStatusAsync(console, _ => listing.Task, () =>
        {
            if (pressed) return false;
            pressed = true;
            return true;
        }, _ =>
        {
            stopCalled.SetResult();
            return Task.FromResult("STOP: pending (physical stopping unverified).");
        }, CancellationToken.None);

        await stopCalled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        listing.SetResult(new(["hello.jpg"], false));
        Assert.Equal("hello.jpg", Assert.Single((await loading).Files));
        Assert.Contains("STOP: pending", output.ToString());
        console.MarkupLine("Console usable");
        Assert.Contains("Console usable", output.ToString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationAndErrorsCancelListingAndLeaveConsoleWritable(bool interactive)
    {
        using var output = new StringWriter();
        var console = CreateConsole(output, interactive);
        using var shutdown = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken listingToken = default;
        async Task<ImageFileList> WaitForCancellation(CancellationToken token)
        {
            listingToken = token;
            started.SetResult();
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException();
        }

        var loading = Demo.LoadImagesWithStatusAsync(console, WaitForCancellation,
            () => false, _ => throw new InvalidOperationException(), shutdown.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        shutdown.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => loading);
        Assert.True(listingToken.IsCancellationRequested);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Demo.LoadImagesWithStatusAsync(console,
            _ => Task.FromException<ImageFileList>(new InvalidOperationException("listing failed")),
            () => false, _ => throw new InvalidOperationException(), CancellationToken.None));
        console.MarkupLine("Console usable");
        Assert.Contains("Console usable", output.ToString());
    }

    private static IAnsiConsole CreateConsole(TextWriter output, bool interactive = false) => AnsiConsole.Create(new AnsiConsoleSettings
    {
        Ansi = interactive ? AnsiSupport.Yes : AnsiSupport.No,
        Interactive = interactive ? InteractionSupport.Yes : InteractionSupport.No,
        ColorSystem = interactive ? ColorSystemSupport.Standard : ColorSystemSupport.NoColors,
        Out = new AnsiConsoleOutput(output)
    });
}
