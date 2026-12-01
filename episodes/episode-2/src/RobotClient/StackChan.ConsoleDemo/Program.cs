// Goal: Provide an interactive console for exploring the robot.
// Responsibilities: Present menus, bridge voice turns, select actions, and report results.
// How it works:
// 1. Startup resolves the address and creates the reusable robot client.
// 2. Menu choices dispatch operations through that client.
// 3. The console displays responses and warns about uncertain outcomes.
using System.Runtime.CompilerServices;
using System.Diagnostics;
using System.Globalization;
using Spectre.Console;
using StackChan.RobotClient;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

[assembly: InternalsVisibleTo("StackChan.RobotClient.Tests")]

Console.InputEncoding = System.Text.Encoding.UTF8;
Console.OutputEncoding = System.Text.Encoding.UTF8;

// The console is a presentation layer over the reusable HTTP client.
var hostBuilder = Host.CreateApplicationBuilder();
hostBuilder.Logging.ClearProviders();
hostBuilder.AddServiceDefaults();
using var telemetryHost = hostBuilder.Build();
await telemetryHost.StartAsync();
try { return await Demo.RunAsync(args); }
finally { await telemetryHost.StopAsync(); }

internal static class Demo
{
    private static readonly CancellationTokenSource Shutdown = new();
    private static string connection = "Not connected";
    private static string firmware = "Unknown";
    private static string? effectiveRobotIp;
    private static uint microphoneBootId, microphoneRequestId;
    private static readonly ImageListCache ImageCache = new();
    private const string Back = "Back";
    private const string RefreshImages = "Refresh (F)";

    internal enum MainMenu { Talk, Expressions, Sounds, Microphone, Motion, Images, Text, RGB, Screen, Status, Sensors, Demos, Reconnect, Stop, Exit }
    internal enum ConversationMenuChoice { DottyClassic, DottyConnected, Back }

    internal static string MainMenuLabel(MainMenu item) => item switch
    {
        MainMenu.Talk => "🎙️ Talk to StackChan",
        MainMenu.Expressions => "😊 Expressions & Actions",
        MainMenu.Sounds => "🔊 Sounds & WAV Playback",
        MainMenu.Microphone => "🎙️ Microphone Capture (max 15 s)",
        MainMenu.Motion => "🤖 Motion & Gestures",
        MainMenu.Images => "🖼️ Images from microSD",
        MainMenu.Text => "📝 Temporary Text",
        MainMenu.RGB => "🌈 RGB Light",
        MainMenu.Screen => "💡 Screen & Brightness",
        MainMenu.Status => "📊 Robot Status",
        MainMenu.Sensors => "🔎 Sensors & Petting Diagnostics",
        MainMenu.Demos => "🎬 Sequential C# Demos",
        MainMenu.Reconnect => "🔄 Reconnect",
        MainMenu.Stop => "🛑 STOP",
        MainMenu.Exit => "🚪 Exit",
        _ => throw new ArgumentOutOfRangeException(nameof(item))
    };

    internal static string ConversationMenuLabel(ConversationMenuChoice item) => item switch
    {
        ConversationMenuChoice.DottyClassic => "Dotty Classic",
        ConversationMenuChoice.DottyConnected => "Dotty Connected",
        ConversationMenuChoice.Back => Back,
        _ => throw new ArgumentOutOfRangeException(nameof(item))
    };

    // Resolve the robot address, create the client, then dispatch menu selections.
    public static async Task<int> RunAsync(string[] args)
    {
        string? address;
        try { address = GetAddress(args); }
        catch (ArgumentException ex) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(ex.Message)}[/]"); return 1; }
        if (address is null)
        {
            AnsiConsole.MarkupLine("[red]Set ROBOT_IP or pass --ip.[/]");
            return 1;
        }
        effectiveRobotIp = address;
        int connectedTimeoutSeconds;
        try { connectedTimeoutSeconds = GetConnectedTimeoutSeconds(); }
        catch (InvalidOperationException ex)
        {
            AnsiConsole.MarkupLine($"[red]{Markup.Escape(ex.Message)}[/]");
            return 1;
        }
        using var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            ConnectTimeout = TimeSpan.FromSeconds(3)
        };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
        using var backend = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false })
        { Timeout = Timeout.InfiniteTimeSpan };
        string? backendAddress = GetBackendAddress(args);
        if (backendAddress is not null)
        {
            if (!Uri.TryCreate(backendAddress, UriKind.Absolute, out Uri? backendUri) ||
                (backendUri.Scheme != Uri.UriSchemeHttps && !(backendUri.Scheme == Uri.UriSchemeHttp && backendUri.IsLoopback)) ||
                backendUri.UserInfo.Length != 0 || backendUri.Query.Length != 0 || backendUri.Fragment.Length != 0 ||
                backendUri.AbsolutePath != "/")
            {
                AnsiConsole.MarkupLine("[red]Backend URL must be an HTTPS origin or a loopback HTTP origin.[/]");
                return 1;
            }
            backend.BaseAddress = backendUri;
        }
        StackChanClient robot;
        try { robot = new StackChanClient(http, $"http://{address}"); }
        catch (ArgumentException ex) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(ex.Message)}[/]"); return 1; }
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; Shutdown.Cancel(); };
        try
        {
            await AnsiConsole.Status().StartAsync("Connecting to StackChan...", async context =>
                await RefreshAsync(robot, 3, Shutdown.Token,
                    attempt => context.Status($"Connecting to {Markup.Escape(address)} ({attempt}/3)...")));
            bool preserveConversationOutput = false;
            while (!Shutdown.IsCancellationRequested)
            {
                if (preserveConversationOutput) AnsiConsole.Write(BuildHeader(firmware, connection, effectiveRobotIp));
                else Header();
                preserveConversationOutput = false;
                MainMenu selection = AnsiConsole.Prompt(new SelectionPrompt<MainMenu>()
                    .Title("[purple]Choose an option[/]")
                    .UseConverter(MainMenuLabel)
                    .HighlightStyle(new Style(Color.Black, Color.Cyan, Decoration.Bold))
                    .PageSize(10).AddChoices(Enum.GetValues<MainMenu>()));
                if (selection == MainMenu.Exit) break;
                try
                {
                    switch (selection)
                    {
                        case MainMenu.Talk:
                            preserveConversationOutput = true;
                            await TalkAsync(robot, backend, connectedTimeoutSeconds);
                            break;
                        case MainMenu.Expressions: await ActionsAsync(robot); break;
                        case MainMenu.Sounds: await SoundsAsync(robot); break;
                        case MainMenu.Microphone: await MicrophoneAsync(robot); break;
                        case MainMenu.Motion: await MotionAsync(robot); break;
                        case MainMenu.Images: await ImagesAsync(robot); break;
                        case MainMenu.Text: await TextAsync(robot); break;
                        case MainMenu.RGB: await RgbAsync(robot); break;
                        case MainMenu.Screen: await ScreenAsync(robot); break;
                        case MainMenu.Status: await StatusAsync(robot); break;
                        case MainMenu.Sensors: await SensorsAsync(robot); break;
                        case MainMenu.Demos: await DemosAsync(robot); break;
                        case MainMenu.Reconnect:
                            ImageCache.Invalidate();
                            await RefreshAsync(robot, cancellationToken: Shutdown.Token);
                            Message(Markup.Escape(connection));
                            break;
                        case MainMenu.Stop:
                            var stop = await robot.StopAsync(Shutdown.Token);
                            ImageCache.ObserveBoot(stop.Value.Receipt.BootId);
                            Message($"Stop: {stop.Value.Receipt.Outcome} (HTTP {(int)stop.StatusCode}).\n" +
                                "Controller receipt is not physical stop verification.");
                            break;
                    }
                }
                // An uncertain command outcome must not trigger an automatic retry.
                catch (RobotException ex)
                {
                    if (ex.Code is "unreachable" or "timeout") connection = "Disconnected";
                    Message($"[red]{Markup.Escape(ex.Message)}[/]" +
                        (ex.OutcomeUncertain ? "\n[yellow]Outcome uncertain. Do not retry automatically.[/]" : ""));
                }
                catch (HttpRequestException) { connection = "Disconnected"; Message("[red]Connection lost.[/]"); }
                catch (ArgumentException ex) { Message($"[red]{Markup.Escape(ex.Message)}[/]"); }
                catch (InvalidOperationException ex) { Message($"[red]{Markup.Escape(ex.Message)}[/]"); }
            }
        }
        catch (OperationCanceledException) when (Shutdown.IsCancellationRequested)
        {
            AnsiConsole.MarkupLine("[yellow]Canceled. An in-flight command may have an unknown outcome.[/]");
        }
        return 0;
    }

    private static string? GetAddress(string[] args)
    {
        string? address = null;
        for (int i = 0; i < args.Length; i += 2)
        {
            if (i + 1 >= args.Length || args[i] is not ("--ip" or "--backend-url"))
                throw new ArgumentException("Usage: [--ip <private IPv4 address>] [--backend-url <backend origin>]");
            if (args[i] == "--ip") address = args[i + 1];
        }
        if (address is not null) return address;
        string? configured = Environment.GetEnvironmentVariable("ROBOT_IP");
        if (!string.IsNullOrWhiteSpace(configured)) return configured;
        return null;
    }

    private static string? GetBackendAddress(string[] args)
    {
        for (int i = 0; i + 1 < args.Length; i += 2)
            if (args[i] == "--backend-url") return args[i + 1];
        return Environment.GetEnvironmentVariable("STACKCHAN_BACKEND_URL");
    }

    internal static async Task<(string Firmware, string Connection)> RefreshAsync(StackChanClient robot,
        int attempts = 1, CancellationToken cancellationToken = default, Action<int>? onAttempt = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        if (attempts is < 1 or > 3) throw new ArgumentOutOfRangeException(nameof(attempts));
        delay ??= Task.Delay;
        for (int attempt = 1; attempt <= attempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            onAttempt?.Invoke(attempt);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            try
            {
                RobotStatus status = await robot.GetStatusAsync(timeout.Token);
                string version = status.FirmwareVersion ?? (await robot.GetVersionAsync(timeout.Token)).FirmwareVersion;
                if (string.IsNullOrWhiteSpace(version))
                    throw new RobotException("Firmware version is missing.", code: "invalid_response");
                ImageCache.ObserveBoot(status.BootId);
                firmware = version;
                connection = "Connected";
                return (firmware, connection);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                connection = "Disconnected: Robot connection timed out after 3 seconds. Use Reconnect.";
            }
            catch (RobotException ex)
            {
                connection = $"Disconnected: {ex.Message} ({ex.Code ?? "unknown_error"}). Use Reconnect.";
                if (ex.Code is not ("unreachable" or "timeout") && (int?)ex.StatusCode is not >= 500)
                    break;
            }
            if (attempt < attempts) await delay(TimeSpan.FromMilliseconds(500), cancellationToken);
        }
        firmware = "Unknown";
        return (firmware, connection);
    }

    private static void Header()
    {
        AnsiConsole.Clear();
        AnsiConsole.Write(BuildHeader(firmware, connection, effectiveRobotIp));
    }

    internal static Panel BuildHeader(string version, string connectionState, string? robotIp = null)
    {
        var face = new Markup("[purple]╭──╮[/]\n[purple]│[/][cyan]●●[/][purple]│[/]\n" +
            "[purple]│[/][cyan]ᴗ [/][purple]│[/]\n[purple]╰──╯[/]");
        string color = connectionState.StartsWith("Disconnected", StringComparison.Ordinal) ? "red" :
            connectionState == "Connected" ? "green" : "yellow";
        var text = new Markup($"[bold cyan]🤖 STACKCHAN CONTROL[/]\n🔃 Firmware: {Markup.Escape(version)}\n" +
            $"🛜 [{color}]{Markup.Escape(connectionState)}[/]\n" +
            (robotIp is null ? "" : $"Robot IP: {Markup.Escape(robotIp)}\n") + "🥳 New Year New Bot");
        var grid = new Grid().AddColumn(new GridColumn().Width(5)).AddColumn().AddRow(face, text);
        return new Panel(grid).Border(BoxBorder.Rounded).BorderColor(Color.Purple);
    }

    private static string Pick(string title, params string[] choices) =>
        AnsiConsole.Prompt(new SelectionPrompt<string>().Title($"[purple]{Markup.Escape(title)}[/]")
            .HighlightStyle(new Style(Color.Cyan)).PageSize(10).AddChoices(choices));

    private static void Message(string text)
    {
        AnsiConsole.MarkupLine(text);
        AnsiConsole.MarkupLine("[grey]Press Enter to return.[/]");
        Console.ReadLine();
    }

    internal static Table BuildSensorsView(SensorDiagnostics s, SensorDiagnostics? previous, int changes)
    {
        static string Number(int? value) => value?.ToString() ?? "Unavailable";
        static string Age(uint? value) => value is null ? "Unavailable" : $"{value} ms";
        static string Yes(bool value) => value ? "Yes" : "No";
        static string Highlight(string value, bool changed) =>
            changed ? $"[bold yellow]{Markup.Escape(value)} *[/]" : Markup.Escape(value);
        var table = new Table().Border(TableBorder.Rounded).Title("SENSORS & PETTING DIAGNOSTICS")
            .AddColumn("Reading").AddColumn("Value");
        void Row(string label, string value, bool changed = false) => table.AddRow(label, Highlight(value, changed));
        Row("Top Front / Middle / Back", $"{Number(s.Top.Front)} / {Number(s.Top.Middle)} / {Number(s.Top.Back)}",
            previous is not null && (s.Top.Front != previous.Top.Front || s.Top.Middle != previous.Top.Middle || s.Top.Back != previous.Top.Back));
        Row("Top initialized / available", $"{Yes(s.Top.Initialized)} / {Yes(s.Top.Available)}");
        Row("Top sample / age", $"{(s.Top.HasSample ? s.Top.Fresh ? "Fresh" : "Stale" : "Not sampled")} / {Age(s.Top.AgeMs)}");
        Row("Top touch active / observed duration", $"{s.Top.TouchActive switch { true => "Yes", false => "No", null => "Unavailable (older firmware)" }} / {Age(s.Top.TouchDurationMs)}");
        Row("Top sample interval", Age(s.Top.SampleIntervalMs));
        Row("Top error", s.Top.Error ?? "None");
        Row("Proximity / ALS CH0 / CH1", $"{Number(s.Light.Proximity)} / {Number(s.Light.Als0)} / {Number(s.Light.Als1)}",
            previous is not null && (s.Light.Proximity != previous.Light.Proximity || s.Light.Als0 != previous.Light.Als0 || s.Light.Als1 != previous.Light.Als1));
        Row("Light initialized / available", $"{Yes(s.Light.Initialized)} / {Yes(s.Light.Available)}");
        Row("Light sample / age", $"{(s.Light.HasSample ? s.Light.Fresh ? "Fresh" : "Stale" : "Not sampled")} / {Age(s.Light.AgeMs)}");
        Row("Light error", s.Light.Error ?? "None");
        if (s.Imu is { } imu)
        {
            static string Vector(ImuVector v) => v.HasSample
                ? $"{v.X:F3} / {v.Y:F3} / {v.Z:F3}" : "Unavailable";
            Row("IMU available / error", $"{Yes(imu.Available)} / {imu.Error ?? "None"}");
            Row("Acceleration X / Y / Z (g)", Vector(imu.AccelerationG));
            Row("Acceleration sample / age", $"{(imu.AccelerationG.HasSample ? imu.AccelerationG.Fresh ? "Fresh" : "Stale" : "Not sampled")} / {Age(imu.AccelerationG.AgeMs)}");
            Row("Gyroscope X / Y / Z (deg/s)", Vector(imu.GyroscopeDps));
            Row("Gyroscope sample / age", $"{(imu.GyroscopeDps.HasSample ? imu.GyroscopeDps.Fresh ? "Fresh" : "Stale" : "Not sampled")} / {Age(imu.GyroscopeDps.AgeMs)}");
        }
        else Row("IMU", "Unavailable (older firmware)");
        Row("Petting / sound / quiet", $"{Yes(s.Petting.Enabled)} / {Yes(s.Petting.SoundEnabled)} / {Yes(s.Petting.Quiet)}");
        Row("Eligible / reason", $"{Yes(s.Petting.Eligible)} / {s.Petting.IneligibleReason ?? "None"}",
            previous is not null && (s.Petting.Eligible != previous.Petting.Eligible || s.Petting.IneligibleReason != previous.Petting.IneligibleReason));
        Row("Settled / released", $"{Yes(s.Petting.Settled)} / {Yes(s.Petting.Released)}",
            previous is not null && (s.Petting.Settled != previous.Petting.Settled || s.Petting.Released != previous.Petting.Released));
        Row("Touch / release count", $"{s.Petting.TouchCount} / {s.Petting.ReleaseCount}",
            previous is not null && (s.Petting.TouchCount != previous.Petting.TouchCount || s.Petting.ReleaseCount != previous.Petting.ReleaseCount));
        Row("Petting state / stage", s.Petting.Active ? $"Active / {s.Petting.Stage}" : "Inactive",
            previous is not null && (s.Petting.Active != previous.Petting.Active || s.Petting.Stage != previous.Petting.Stage));
        Row("Sound reaction", s.Petting.SoundState, previous is not null && s.Petting.SoundState != previous.Petting.SoundState);
        Row("RGB active / duration", $"{Yes(s.Rgb.Active)} / {Age(s.Rgb.DurationMs)}");
        Row("RGB error", s.Rgb.Error ?? "None");
        Row("Observed top changes", changes.ToString());
        return table;
    }

    private static async Task SensorsAsync(StackChanClient robot)
    {
        var current = await robot.GetSensorsAsync(Shutdown.Token);
        AnsiConsole.Write(BuildSensorsView(current, null, 0));
        string selected = Pick("Diagnostics", "Start live sensor monitoring", "Live Interaction Monitor", Back);
        if (selected == Back) return;
        if (selected == "Live Interaction Monitor")
        {
            string monitor = Pick("Live Interaction Monitor", "Screen Gesture Monitor", "Top Touch Sensor Monitor", Back);
            if (monitor == "Screen Gesture Monitor") await ScreenGestureMonitorAsync(robot);
            else if (monitor == "Top Touch Sensor Monitor") await TopTouchMonitorAsync(robot);
            return;
        }
        if (Console.IsInputRedirected)
        {
            Message("[yellow]Live monitoring requires an interactive console.[/]");
            return;
        }
        int changes = 0;
        await AnsiConsole.Live(BuildSensorsView(current, null, changes)).StartAsync(async context =>
        {
            while (!Shutdown.IsCancellationRequested)
            {
                if (MonitorExitRequested()) return;
                await Task.Delay(150, Shutdown.Token);
                try
                {
                    var next = await robot.GetSensorsAsync(Shutdown.Token);
                    if (current.Top.HasSample && next.Top.HasSample &&
                        (current.Top.Front != next.Top.Front || current.Top.Middle != next.Top.Middle || current.Top.Back != next.Top.Back))
                        ++changes;
                    context.UpdateTarget(new Rows(BuildSensorsView(next, current, changes),
                        new Markup("[grey]* changed since last reading. Press Q or Escape to exit.[/]")));
                    current = next;
                }
                catch (RobotException ex)
                {
                    context.UpdateTarget(new Markup($"[red]Sensor read failed: {Markup.Escape(ex.Message)}[/]\n" +
                        "[grey]Retrying. Press Q or Escape to exit.[/]"));
                }
                context.Refresh();
            }
        });
    }

    internal static Table BuildScreenGestureView(IReadOnlyList<OperationalEventEntry> events)
    {
        var table = new Table().Border(TableBorder.Rounded).Title("SCREEN GESTURE MONITOR")
            .AddColumn("Device ms").AddColumn("Gesture").AddColumn("Source")
            .AddColumn("Duration").AddColumn("Action / outcome");
        foreach (var item in events.TakeLast(12))
        {
            string action = item.Action == "none" ? "No action assigned" : $"{item.Action} / {item.Status}";
            table.AddRow(item.AtMs.ToString(), Markup.Escape(item.Interaction ?? "Unknown"),
                Markup.Escape(item.InputSource ?? "Unknown"),
                item.DurationMs is uint duration ? $"{duration} ms" : "Unavailable", Markup.Escape(action));
        }
        if (events.Count == 0) table.AddRow("Waiting", "No gestures yet", "screen", "Unavailable", "No action assigned");
        return table;
    }

    internal static Table BuildTopTouchMonitorView(SensorDiagnostics sensors,
        IReadOnlyList<OperationalEventEntry> transitions, string? note = null)
    {
        static string Number(int? value) => value?.ToString() ?? "Unavailable";
        static string Age(uint? value) => value is uint age ? $"{age} ms" : "Unavailable";
        var table = new Table().Border(TableBorder.Rounded).Title("TOP TOUCH SENSOR MONITOR")
            .AddColumn("Reading").AddColumn("Value");
        table.AddRow("Front / Middle / Back (0-3)",
            $"{Number(sensors.Top.Front)} / {Number(sensors.Top.Middle)} / {Number(sensors.Top.Back)}");
        table.AddRow("Combined touch", sensors.Top.TouchActive switch
        { true => "Active", false => "Released", null => "Unavailable (older firmware)" });
        table.AddRow("Observed touch duration", Age(sensors.Top.TouchDurationMs));
        table.AddRow("Sample freshness / age",
            $"{(sensors.Top.HasSample ? sensors.Top.Fresh ? "Fresh" : "Stale" : "Not sampled")} / {Age(sensors.Top.AgeMs)}");
        table.AddRow("Sampling interval", Age(sensors.Top.SampleIntervalMs));
        table.AddRow("Sensor available / error",
            Markup.Escape($"{(sensors.Top.Available ? "Yes" : "No")} / {sensors.Top.Error ?? "None"}"));
        if (note is not null) table.AddRow("Monitor status", Markup.Escape(note));
        table.AddRow("Recent channel transitions", transitions.Count == 0 ? "None observed" : "");
        foreach (var item in transitions.TakeLast(8))
            table.AddRow($"{item.AtMs} ms", Markup.Escape($"{item.Interaction}: mask {item.ChangedChannelMask}, " +
                $"[{string.Join(", ", item.TopChannels ?? [])}], combined {item.TopActive}"));
        return table;
    }

    private static async Task ScreenGestureMonitorAsync(StackChanClient robot)
    {
        if (Console.IsInputRedirected)
        {
            Message("[yellow]Live monitoring requires an interactive console.[/]");
            return;
        }
        var initial = await robot.GetOperationalEventsAsync(eventFilter: "gesture", cancellationToken: Shutdown.Token);
        uint bootId = initial.BootId, after = initial.LatestSeq;
        var events = new List<OperationalEventEntry>();
        await AnsiConsole.Live(BuildScreenGestureView(events)).StartAsync(async context =>
        {
            while (!Shutdown.IsCancellationRequested)
            {
                if (MonitorExitRequested()) return;
                await Task.Delay(150, Shutdown.Token);
                try
                {
                    var update = await ReadNewInteractionEventsAsync(robot, bootId, after, "gesture", events);
                    bootId = update.BootId;
                    after = update.After;
                    context.UpdateTarget(new Rows(BuildScreenGestureView(events),
                        new Markup("[grey]Listening for screen gestures. Press Q or Escape to exit.[/]"),
                        update.Note is null ? new Markup("") : new Markup($"[yellow]{Markup.Escape(update.Note)}[/]")));
                }
                catch (RobotException ex)
                {
                    context.UpdateTarget(new Markup($"[red]Gesture feed failed: {Markup.Escape(ex.Message)}[/]\n" +
                        "[grey]Retrying. Press Q or Escape to exit.[/]"));
                }
                context.Refresh();
            }
        });
    }

    private static async Task TopTouchMonitorAsync(StackChanClient robot)
    {
        if (Console.IsInputRedirected)
        {
            Message("[yellow]Live monitoring requires an interactive console.[/]");
            return;
        }
        var sensors = await robot.GetSensorsAsync(Shutdown.Token);
        var initial = await robot.GetOperationalEventsAsync(eventFilter: "top_touch", cancellationToken: Shutdown.Token);
        uint bootId = initial.BootId, after = initial.LatestSeq;
        var transitions = new List<OperationalEventEntry>();
        await AnsiConsole.Live(BuildTopTouchMonitorView(sensors, transitions)).StartAsync(async context =>
        {
            string? note = null;
            while (!Shutdown.IsCancellationRequested)
            {
                if (MonitorExitRequested()) return;
                await Task.Delay(150, Shutdown.Token);
                try
                {
                    sensors = await robot.GetSensorsAsync(Shutdown.Token);
                    var update = await ReadNewInteractionEventsAsync(robot, bootId, after, "top_touch", transitions);
                    bootId = update.BootId;
                    after = update.After;
                    note = update.Note;
                    context.UpdateTarget(new Rows(BuildTopTouchMonitorView(sensors, transitions, note),
                        new Markup("[grey]Showing sampled channel levels and observed transitions. Press Q or Escape to exit.[/]")));
                }
                catch (RobotException ex)
                {
                    note = ex.Message;
                    context.UpdateTarget(BuildTopTouchMonitorView(sensors, transitions, note));
                }
                context.Refresh();
            }
        });
    }

    private static async Task<(uint BootId, uint After, string? Note)> ReadNewInteractionEventsAsync(
        StackChanClient robot, uint bootId, uint after, string eventFilter, List<OperationalEventEntry> recent)
    {
        OperationalEventPage page;
        try
        {
            page = await robot.GetOperationalEventsAsync(bootId, after, eventFilter: eventFilter,
                cancellationToken: Shutdown.Token);
        }
        catch (RobotException ex) when (ex.Code is "boot_changed" or "event_cursor_expired")
        {
            page = await robot.GetOperationalEventsAsync(eventFilter: eventFilter, cancellationToken: Shutdown.Token);
            recent.Clear();
            return (page.BootId, page.LatestSeq,
                ex.Code == "boot_changed" ? "Robot rebooted; live monitoring resumed." :
                    "Event history expired; live monitoring resumed at the latest sequence.");
        }
        do
        {
            recent.AddRange(page.Entries);
            if (recent.Count > 24) recent.RemoveRange(0, recent.Count - 24);
            after = page.NextAfter;
            if (page.HasMore)
                page = await robot.GetOperationalEventsAsync(page.BootId, after, eventFilter: eventFilter,
                    cancellationToken: Shutdown.Token);
        } while (page.HasMore);
        return (page.BootId, after, null);
    }

    private static bool MonitorExitRequested() =>
        !Console.IsInputRedirected && Console.KeyAvailable &&
        Console.ReadKey(true).Key is ConsoleKey.Q or ConsoleKey.Escape;

    private static async Task DemosAsync(StackChanClient robot)
    {
        string selected = Pick("Sequential demos", "Introduction", "Expression sequence", Back);
        if (selected == Back) return;
        AnsiConsole.MarkupLine("[yellow]Press S for STOP while waiting. Ctrl+C cancels.[/]");
        async Task<bool> Stop(CancellationToken token)
        {
            if (Console.IsInputRedirected || !StopPressed()) return false;
            AnsiConsole.MarkupLine(Markup.Escape(await RequestStopAsync(robot, token)));
            return true;
        }
        void Progress(string message) => AnsiConsole.MarkupLine(Markup.Escape(message));
        if (selected == "Introduction")
            await SequenceDemos.IntroductionAsync(robot, Progress, Stop, Shutdown.Token);
        else
            await SequenceDemos.ExpressionsAsync(robot, Progress, Stop, Shutdown.Token);
        Message("Sequence finished.");
    }

    // Translate the chosen menu label into a typed action understood by the client.
    private static async Task ActionsAsync(StackChanClient robot)
    {
        string selected = Pick("Expression", "Smile", "Wink", "Neutral", "Look Up", "Sleep", "Wake",
            "Warning", "Important", "Important Notification", Back);
        RobotAction? action = selected switch
        {
            "Smile" => RobotAction.Smile,
            "Wink" => RobotAction.Wink,
            "Neutral" => RobotAction.Neutral,
            "Look Up" => RobotAction.LookUp,
            "Sleep" => RobotAction.Sleep,
            "Wake" => RobotAction.Wake,
            "Warning" => RobotAction.Warning,
            "Important" => RobotAction.Important,
            "Important Notification" => RobotAction.ImportantNotification,
            _ => null
        };
        if (action is not null) await PerformAsync(robot, action.Value);
    }

    // The client sends the HTTP request and validates its correlated receipt.
    private static async Task PerformAsync(StackChanClient robot, RobotAction action)
    {
        var result = await robot.PerformAsync(action, cancellationToken: Shutdown.Token);
        var receipt = result.Value.Command!;
        Message($"Command: [cyan]{Markup.Escape(receipt.State)}[/] (HTTP {(int)result.StatusCode})" +
            (receipt.Error is null ? "" : $"\n[red]{Markup.Escape(receipt.Error)}[/]"));
    }

    private static async Task SoundsAsync(StackChanClient robot)
    {
        string selected = Pick("Sounds", "Built-in sound", "Play WAV from microSD", "Speaker Volume", Back);
        if (selected == "Built-in sound") await PerformAsync(robot, RobotAction.Sound);
        if (selected == "Speaker Volume")
            await SpeakerVolumeAsync(robot, (title, choices) => Pick(title, choices),
                () => AnsiConsole.Prompt(new TextPrompt<int>("Speaker volume (0-255):")
                    .Validate(value => value is >= 0 and <= 255 ? ValidationResult.Success() :
                        ValidationResult.Error("Volume must be between 0 and 255."))),
                text => AnsiConsole.MarkupLine(Markup.Escape(text)), Shutdown.Token);
        if (selected != "Play WAV from microSD") return;
        string file;
        try
        {
            AudioFiles files = await robot.GetAudioFilesAsync(Shutdown.Token);
            if (files.Files.Length == 0)
            {
                Message(files.Truncated ? "No WAV files found within the listing limit." :
                    "No WAV files found in the robot's /audio directory.");
                return;
            }
            if (files.Truncated) AnsiConsole.MarkupLine("[yellow]Listing is limited; more files may exist.[/]");
            file = Pick("microSD WAV file", files.Files.Append(Back).ToArray());
            if (file == Back) return;
        }
        catch (RobotException ex) when (ex.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.MethodNotAllowed)
        {
            AnsiConsole.MarkupLine("[yellow]File listing unavailable on this firmware.[/]");
            if (Pick("Use manual filename?", "Manual filename", Back) == Back) return;
            file = AnsiConsole.Ask<string>("microSD WAV filename:");
        }
        var request = await robot.PlayWavAsync(file, Shutdown.Token);
        AnsiConsole.MarkupLine("[cyan]Accepted: queued[/] (playback not yet complete)");
        string last = "";
        var progress = new InlineProgress<AudioState>(state =>
        {
            if (state.State != last)
            {
                AnsiConsole.MarkupLine($"Audio: [cyan]{Markup.Escape(state.State)}[/]");
                last = state.State;
            }
        });
        var final = await robot.WaitForAudioAsync(request.Value, TimeSpan.FromSeconds(35), progress, Shutdown.Token);
        Message(final.State == "completed" ? "Playback completed according to firmware." :
            $"[yellow]Audio {Markup.Escape(final.State)}: {Markup.Escape(final.Error ?? "no error code")}[/]");
    }

    internal static async Task SpeakerVolumeAsync(StackChanClient robot,
        Func<string, string[], string> select, Func<int> custom, Action<string> report,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            SpeakerVolume current = await robot.GetVolumeAsync(cancellationToken);
            string choice = select($"Speaker Volume: {current.Volume} / 255",
                ["Mute (0)", "Low (40)", "Medium (100)", "High (160)", "Maximum (255)",
                    "Custom", "Play built-in sound", Back]);
            if (choice == Back) return;
            if (choice == "Play built-in sound")
            {
                var sound = await robot.PerformAsync(RobotAction.Sound, cancellationToken: cancellationToken);
                report($"Built-in sound: {sound.Value.Command!.State} (HTTP {(int)sound.StatusCode}).");
                continue;
            }
            int volume = choice switch
            {
                "Mute (0)" => 0,
                "Low (40)" => 40,
                "Medium (100)" => 100,
                "High (160)" => 160,
                "Maximum (255)" => 255,
                "Custom" => custom(),
                _ => throw new ArgumentException("Unknown volume choice.")
            };
            var result = await robot.SetVolumeAsync(volume, cancellationToken);
            report($"Speaker volume: {result.Value.Volume} / 255. No test sound was played.");
        }
    }

    private static int GetConnectedTimeoutSeconds()
    {
        const int defaultSeconds = 45;
        const int maximumSeconds = 45;
        string? value = Environment.GetEnvironmentVariable("STACKCHAN_CONNECTED_TIMEOUT_SECONDS");
        if (value is null) return defaultSeconds;
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int seconds) &&
            seconds is >= 1 and <= maximumSeconds)
            return seconds;
        throw new InvalidOperationException(
            $"STACKCHAN_CONNECTED_TIMEOUT_SECONDS must be an integer from 1 to {maximumSeconds}.");
    }

    private static async Task TalkAsync(StackChanClient robot, HttpClient backend, int connectedTimeoutSeconds)
    {
        if (backend.BaseAddress is null)
        {
            Message("[yellow]Set STACKCHAN_BACKEND_URL or pass --backend-url before starting ConsoleDemo.[/]");
            return;
        }
        ConversationMenuChoice selection = AnsiConsole.Prompt(new SelectionPrompt<ConversationMenuChoice>()
            .Title("[purple]AI Conversation[/]")
            .UseConverter(ConversationMenuLabel)
            .HighlightStyle(new Style(Color.Black, Color.Cyan, Decoration.Bold))
            .AddChoices(Enum.GetValues<ConversationMenuChoice>()));
        if (selection == ConversationMenuChoice.Back) return;
        VoiceAgentMode agentMode = selection == ConversationMenuChoice.DottyConnected
            ? VoiceAgentMode.Connected : VoiceAgentMode.Classic;
        await new ConversationMode(robot, backend, text => AnsiConsole.MarkupLine(Markup.Escape(text)),
            agentMode: agentMode, connectedTimeoutSeconds: connectedTimeoutSeconds).RunAsync(Shutdown.Token);
    }

    private static async Task MicrophoneAsync(StackChanClient robot)
    {
        RobotStatus robotStatus = await robot.GetStatusAsync(Shutdown.Token);
        ImageCache.ObserveBoot(robotStatus.BootId);
        if (microphoneBootId != robotStatus.BootId)
        {
            microphoneBootId = robotStatus.BootId;
            microphoneRequestId = 0;
        }
        MicrophoneCaptureReceipt latest = await robot.GetMicrophoneCaptureAsync(cancellationToken: Shutdown.Token);
        if (latest.BootId != robotStatus.BootId)
            throw new RobotException("Robot boot changed while checking microphone state.", code: "microphone_uncertain");
        microphoneRequestId = Math.Max(microphoneRequestId, latest.RequestId);
        bool active = IsMicrophoneActive(latest.State);
        string[] choices =
        [
            .. (active ? Array.Empty<string>() : new[]
            {
                "Record 3 seconds", "Record 5 seconds", "Record 10 seconds", "Record 15 seconds",
                "Start Smart Capture from ConsoleDemo"
            }),
            "Wait for Smart Capture from robot long press",
            .. (active ? new[] { "Cancel current recording" } : []),
            .. (latest.State == "completed" && latest.DownloadAvailable != false
                ? new[] { "Download completed recording" } : []),
            "Refresh", Back
        ];
        string availability = latest.DownloadAvailable == false && latest.State == "completed"
            ? " (download unavailable)" : "";
        string captureSummary = latest.State == "completed"
            ? $" ({latest.ActualDurationMs ?? latest.DurationMs} ms, {latest.ByteLength} bytes)"
            : "";
        string selected = Pick($"Microphone capture — {latest.State}{captureSummary}{availability}", choices);
        if (selected == Back) return;
        if (selected == "Refresh") { Message($"Capture state: {Markup.Escape(latest.State)}"); return; }
        if (selected == "Wait for Smart Capture from robot long press")
        {
            MicrophoneCaptureReceipt capture = await WaitForLocalSmartCaptureAsync(robot, latest);
            if (capture.State == "completed") ShowMicrophoneCompletion(capture);
            else Message($"Capture {Markup.Escape(capture.State)}: {Markup.Escape(capture.Error ?? "no error code")}");
            return;
        }
        if (selected == "Download completed recording")
        {
            await DownloadMicrophoneAsync(robot, latest);
            return;
        }
        if (selected == "Cancel current recording")
        {
            var canceled = await robot.CancelMicrophoneCaptureAsync(latest.BootId, latest.RequestId, Shutdown.Token);
            Message($"Cancel accepted for capture {canceled.Value.RequestId}; the recording will be stopped asynchronously.");
            await ObserveMicrophoneAsync(robot, canceled.Value);
            return;
        }
        if (microphoneRequestId == uint.MaxValue)
            throw new RobotException("Microphone request IDs are exhausted for this boot.", code: "microphone_ids_exhausted");
        uint requestId = microphoneRequestId + 1;
        bool smart = selected == "Start Smart Capture from ConsoleDemo";
        int durationMs = selected switch
        {
            "Record 3 seconds" => 3000,
            "Record 5 seconds" => 5000,
            "Record 10 seconds" => 10000,
            "Record 15 seconds" => 15000,
            _ => 0
        };
        var started = smart
            ? await robot.StartSmartMicrophoneCaptureAsync(robotStatus.BootId, requestId, Shutdown.Token)
            : await robot.StartMicrophoneCaptureAsync(robotStatus.BootId, requestId, durationMs, Shutdown.Token);
        microphoneRequestId = requestId;
        AnsiConsole.MarkupLine(
            $"[cyan]{(smart ? "Smart capture queued" : "Capture queued")}[/] " +
            $"(boot {started.Value.BootId}, request {requestId}, max {started.Value.DurationMs} ms).");
        MicrophoneCaptureReceipt final = await ObserveMicrophoneAsync(robot, started.Value);
        if (final.State == "completed") ShowMicrophoneCompletion(final);
        else Message($"Capture {Markup.Escape(final.State)}: {Markup.Escape(final.Error ?? "no error code")}");
    }

    private static bool IsMicrophoneActive(string state) =>
        state is "preparing" or "queued" or "starting" or "recording" or "listening" or "speech_detected" or
            "canceling" or "stopping";

    private static async Task<MicrophoneCaptureReceipt> WaitForLocalSmartCaptureAsync(
        StackChanClient robot, MicrophoneCaptureReceipt latest)
    {
        uint bootId = latest.BootId;
        uint observedRequestId = latest.RequestId;
        if (latest.Mode == "smart" && latest.Activation == "local" && IsMicrophoneActive(latest.State))
        {
            AnsiConsole.MarkupLine(
                $"[cyan]Local Smart Capture discovered[/] (request {latest.RequestId}).");
            return await ObserveMicrophoneAsync(robot, latest);
        }
        AnsiConsole.MarkupLine("[yellow]Waiting for activation: long press the robot display.[/]");
        while (!Shutdown.IsCancellationRequested)
        {
            await Task.Delay(250, Shutdown.Token);
            latest = await robot.GetMicrophoneCaptureAsync(cancellationToken: Shutdown.Token);
            if (latest.BootId != bootId)
                throw new RobotException("Robot boot changed while waiting for Smart Capture.", code: "microphone_uncertain");
            if (latest.RequestId == observedRequestId) continue;
            observedRequestId = latest.RequestId;
            microphoneRequestId = Math.Max(microphoneRequestId, latest.RequestId);
            if (latest.Mode != "smart" || latest.Activation != "local") continue;
            AnsiConsole.MarkupLine(
                $"[cyan]Local Smart Capture discovered[/] (request {latest.RequestId}).");
            if (IsMicrophoneActive(latest.State))
                return await ObserveMicrophoneAsync(robot, latest);
            return latest;
        }
        throw new OperationCanceledException(Shutdown.Token);
    }

    private static void ShowMicrophoneCompletion(MicrophoneCaptureReceipt capture) =>
        Message($"Recording completed: {capture.ActualDurationMs ?? capture.DurationMs} ms, " +
            $"{capture.ByteLength} PCM bytes. Choose Download to save or open a WAV.");

    private static async Task<MicrophoneCaptureReceipt> ObserveMicrophoneAsync(
        StackChanClient robot, MicrophoneCaptureReceipt receipt)
    {
        string previous = receipt.State;
        if (previous == "preparing") AnsiConsole.MarkupLine("[cyan]Preparing to listen[/] (activation beep).");
        if (previous == "listening") AnsiConsole.MarkupLine("[cyan]Listening[/].");
        if (previous == "speech_detected") AnsiConsole.MarkupLine("[cyan]Speech detected[/].");
        bool cancelSent = receipt.State is "canceling" or "stopping";
        while (!Shutdown.IsCancellationRequested)
        {
            if (!cancelSent && Console.KeyAvailable &&
                (Console.ReadKey(true).Key is ConsoleKey.C or ConsoleKey.Escape))
            {
                var cancel = await robot.CancelMicrophoneCaptureAsync(receipt.BootId, receipt.RequestId, Shutdown.Token);
                cancelSent = true;
                AnsiConsole.MarkupLine($"[yellow]Cancellation requested[/] for capture {cancel.Value.RequestId}.");
            }
            MicrophoneCaptureReceipt state = await robot.GetMicrophoneCaptureAsync(
                receipt.BootId, receipt.RequestId, Shutdown.Token);
            if (state.State != previous)
            {
                string label = state.State switch
                {
                    "preparing" => "Preparing to listen",
                    "listening" => "Listening",
                    "speech_detected" => "Speech detected",
                    "no_speech" => "No speech detected",
                    "completed" => "Recording completed",
                    _ => state.State
                };
                AnsiConsole.MarkupLine($"Microphone: [cyan]{Markup.Escape(label)}[/]");
                previous = state.State;
            }
            if (state.State is "completed" or "no_speech" or "canceled" or "failed" or "uncertain")
                return state;
            await Task.Delay(150, Shutdown.Token);
        }
        throw new OperationCanceledException(Shutdown.Token);
    }

    private static async Task DownloadMicrophoneAsync(StackChanClient robot, MicrophoneCaptureReceipt capture)
    {
        string choice = Pick("Save captured audio locally?", "Save WAV", "Save WAV and open locally", Back);
        if (choice == Back) return;
        AnsiConsole.MarkupLine("[cyan]Downloading audio...[/]");
        MicrophonePcm pcm = (await robot.DownloadMicrophonePcmAsync(
            capture.BootId, capture.RequestId, Shutdown.Token)).Value;
        byte[] wav = MicrophoneWav.Encode(pcm.Data);
        double durationSeconds = pcm.Data.Length / (double)(MicrophoneWav.SampleRate * 2);
        string suggested = $"microphone-{capture.BootId}-{capture.RequestId}.wav";
        while (true)
        {
            string path = Path.GetFullPath(AnsiConsole.Ask($"New WAV path (not overwritten):", suggested));
            try
            {
                await SaveMicrophoneWavAsync(path, wav, () =>
                {
                    Message($"Audio saved: {durationSeconds:F2} s, {pcm.Data.Length} PCM bytes, " +
                        $"{wav.Length} WAV bytes at {Markup.Escape(path)}.");
                    if (choice == "Save WAV and open locally")
                    {
                        Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
                        Message("Opened the WAV with the local system association.");
                    }
                }, Shutdown.Token);
                return;
            }
            catch (IOException) when (File.Exists(path))
            {
                AnsiConsole.MarkupLine("[yellow]That file already exists; choose a different path.[/]");
            }
        }
    }

    internal static async Task SaveMicrophoneWavAsync(string path, byte[] wav, Action afterSave,
        CancellationToken cancellationToken)
    {
        await using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            await file.WriteAsync(wav, cancellationToken);
            await file.FlushAsync(cancellationToken);
        }
        afterSave();
    }

    internal static readonly string[] BspMotionChoices =
    [
        "Left", "Right", "Up", "Down", "Home", "Nod Yes", "Shake No", "Dance",
        "Grumpy Shake", "Move X", "Move Y", "Move X/Y", "Refresh", "STOP", Back
    ];

    internal static BspMotionAction? BspMotionSelection(string selected) => selected switch
    {
        "Left" => BspMotionAction.Left, "Right" => BspMotionAction.Right,
        "Up" => BspMotionAction.Up, "Down" => BspMotionAction.Down,
        "Home" => BspMotionAction.Home, "Nod Yes" => BspMotionAction.NodYes,
        "Shake No" => BspMotionAction.ShakeNo, "Dance" => BspMotionAction.Dance,
        "Grumpy Shake" => BspMotionAction.GrumpyShake, "Move X" => BspMotionAction.MoveX,
        "Move Y" => BspMotionAction.MoveY, "Move X/Y" => BspMotionAction.MoveXY,
        _ => null
    };

    internal static int? ReadDirectionAmount(BspMotionAction action, Func<ConsoleKeyInfo> readKey, Action<string> write)
    {
        const int defaultAmount = 100;
        int max = action is BspMotionAction.Left or BspMotionAction.Right ? 2560 : 900;
        string input = "";
        write($"Relative movement (1-{max} units, default {defaultAmount}; Esc cancels): ");
        while (true)
        {
            ConsoleKeyInfo key = readKey();
            if (key.Key == ConsoleKey.Escape) { write("\n"); return null; }
            if (key.Key == ConsoleKey.Enter)
            {
                if (input.Length == 0) { write("\n"); return defaultAmount; }
                if (int.TryParse(input, out int amount) && amount >= 1 && amount <= max)
                {
                    write("\n");
                    return amount;
                }
                input = "";
                write($"\nEnter a whole number from 1 to {max}, or Esc to cancel: ");
            }
            else if (key.Key == ConsoleKey.Backspace && input.Length > 0)
            {
                input = input[..^1];
                write("\b \b");
            }
            else if (key.KeyChar is >= '0' and <= '9' && input.Length < 4)
            {
                input += key.KeyChar;
                write(key.KeyChar.ToString());
            }
        }
    }

    internal static async Task<BspMotionState?> ObserveBspMotionAsync(StackChanClient robot, BspMotionRequest request,
        Func<CancellationToken, Task<bool>> stopRequested, Action<BspMotionState> report, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(35));
        string? last = null;
        try
        {
            while (true)
            {
                if (await stopRequested(deadline.Token)) return null;
                BspMotionState state = await robot.GetBspMotionAsync(request, deadline.Token);
                if (state.State != last) { report(state); last = state.State; }
                if (state.State is "complete" or "stopped" or "failed" or "rejected" or "uncertain")
                    return state;
                await Task.Delay(250, deadline.Token);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new RobotException("BSP observation timed out; outcome is unknown. Do not retry.",
                code: "motion_uncertain", outcomeUncertain: true);
        }
        catch (RobotException ex) when (!ex.OutcomeUncertain)
        {
            throw new RobotException($"BSP observation failed: {ex.Message} Outcome is unknown. Do not retry.",
                code: "motion_uncertain", outcomeUncertain: true, inner: ex);
        }
    }

    private static async Task<BspMotionState?> RunBspMotionAsync(StackChanClient robot, BspMotionAction action,
        int? value = null, int? x = null, int? y = null)
    {
        var request = await robot.StartBspMotionAsync(action, value, x, y, cancellationToken: Shutdown.Token);
        AnsiConsole.MarkupLine($"BSP request #{request.Value.RequestId} accepted; awaiting dispatch. Press S for STOP.");
        return await ObserveBspMotionAsync(robot, request.Value, async token =>
        {
            if (Console.IsInputRedirected || !StopPressed()) return false;
            AnsiConsole.MarkupLine(Markup.Escape(await RequestStopAsync(robot, token)));
            return true;
        }, state => AnsiConsole.MarkupLine(
            $"BSP {Markup.Escape(state.Action)}: {Markup.Escape(state.State)}" +
            (state.Error is null ? "" : $" / [red]{Markup.Escape(state.Error)}[/]") +
            " (physical result unverified)"), Shutdown.Token);
    }

    private static async Task MotionAsync(StackChanClient robot)
    {
        string? notice = null;
        while (!Shutdown.IsCancellationRequested)
        {
            var checkedMotion = await robot.GetMotionAsync(Shutdown.Token);
            var bsp = await robot.GetBspMotionAsync(Shutdown.Token);
            AnsiConsole.MarkupLine($"Checked motion: {Markup.Escape(checkedMotion.Motion?.State ?? "unknown")} " +
                $"{Markup.Escape(checkedMotion.Motion?.Error ?? "")}");
            AnsiConsole.MarkupLine($"BSP experimental admission: {(bsp.AdmissionReady ? "ready to request" : "unavailable or busy")}. " +
                "Home, UART and other checks still apply.");
            AnsiConsole.MarkupLine($"BSP #{bsp.RequestId}: {Markup.Escape(bsp.Action)} / {Markup.Escape(bsp.State)}" +
                (bsp.Error is null ? "" : $" / [red]{Markup.Escape(bsp.Error)}[/]") +
                " (physical result unverified)");
            if (notice is not null) AnsiConsole.MarkupLine(Markup.Escape(notice));
            string selected = Pick("Explicit BSP motion (STOP remains available)", BspMotionChoices);
            notice = null;
            if (selected == Back) return;
            if (selected == "Refresh") continue;
            if (selected == "STOP")
            {
                notice = await RequestStopAsync(robot, Shutdown.Token);
                continue;
            }
            BspMotionAction action = BspMotionSelection(selected) ??
                throw new InvalidOperationException("Unknown motion action.");
            if (!bsp.AdmissionReady)
            {
                notice = "BSP motion is busy or unavailable; no request was sent.";
                continue;
            }
            bool direction = action is BspMotionAction.Left or BspMotionAction.Right or BspMotionAction.Up or BspMotionAction.Down;
            int? value = null;
            if (direction)
            {
                if (bsp.DirectionReferenceReady is null)
                {
                    notice = "This firmware does not report directional readiness or support adjustable steps; update firmware before using directions.";
                    continue;
                }
                if (Console.IsInputRedirected)
                {
                    notice = "Directional input requires an interactive console.";
                    continue;
                }
                value = ReadDirectionAmount(action, () => Console.ReadKey(true), Console.Write);
                if (value is null) { notice = "Direction canceled; no request was sent."; continue; }
                if (bsp.DirectionReferenceReady == false)
                {
                    if (Pick("Home must complete before directions. Run Home?", "Run Home", "Cancel") != "Run Home")
                    {
                        notice = "Direction canceled; Home is required.";
                        continue;
                    }
                    var home = await RunBspMotionAsync(robot, BspMotionAction.Home);
                    if (home is null || home.State != "complete" || home.DirectionReferenceReady != true)
                    {
                        notice = "Home did not establish the directional reference; no direction was sent.";
                        continue;
                    }
                }
            }
            else if (action is BspMotionAction.MoveX or BspMotionAction.MoveY)
                value = AnsiConsole.Ask<int>("Offset (tenths of a degree):");
            int? x = action == BspMotionAction.MoveXY ? AnsiConsole.Ask<int>("X offset (tenths of a degree):") : null;
            int? y = action == BspMotionAction.MoveXY ? AnsiConsole.Ask<int>("Y offset (tenths of a degree):") : null;
            var result = await RunBspMotionAsync(robot, action, value, x, y);
            notice = result is null ? "STOP requested; motion outcome is not verified." :
                $"BSP {result.Action}: {result.State}" + (result.Error is null ? "" : $" / {result.Error}") +
                " (physical result unverified).";
        }
    }

    private static async Task ImagesAsync(StackChanClient robot)
    {
        bool refresh = false;
        while (true)
        {
            bool cached = ImageCache.Current is not null && !refresh;
            ImageFileList files;
            try
            {
                files = await ImageCache.GetAsync(() => LoadImagesAsync(robot), refresh);
            }
            catch (RobotException ex) when (refresh && ImageCache.Current is not null)
            {
                if (ex.Code is "unreachable" or "timeout") connection = "Disconnected";
                Message($"[red]Refresh failed: {Markup.Escape(ex.Message)}[/]\nCached list preserved.");
                refresh = false;
                continue;
            }
            catch (HttpRequestException) when (refresh && ImageCache.Current is not null)
            {
                connection = "Disconnected";
                Message("[red]Refresh failed: connection lost.[/]\nCached list preserved.");
                refresh = false;
                continue;
            }
            refresh = false;
            Header();
            if (files.Files.Length == 0)
                AnsiConsole.MarkupLine(files.Truncated ? "[yellow]No JPGs within listing limit.[/]" :
                    "[grey]No JPGs in /images/.[/]");
            if (files.Truncated) AnsiConsole.MarkupLine("[yellow]Listing limited; more files may exist.[/]");
            string title = cached ? $"Images ({files.Files.Length} cached)" : "Images from microSD";
            string file = AnsiConsole.Prompt(new SelectionPrompt<string>()
                .Title($"[purple]{Markup.Escape(title)}[/]").HighlightStyle(new Style(Color.Cyan))
                .PageSize(18).AddChoices(files.Files.Append(RefreshImages).Append(Back)));
            if (file == Back) return;
            if (file == RefreshImages) { refresh = true; continue; }
            try { await ShowImageAsync(robot, file); }
            catch (RobotException ex) when (ex.Code == "image_not_found")
            {
                Message("[yellow]Image not found. Choose Refresh (F).[/]");
            }
        }
    }

    private static Task<ImageFileList> LoadImagesAsync(StackChanClient robot) =>
        LoadImagesWithStatusAsync(AnsiConsole.Console, robot.GetImagesAsync, StopPressed,
            token => RequestStopAsync(robot, token), Shutdown.Token);

    internal static async Task<ImageFileList> LoadImagesWithStatusAsync(
        IAnsiConsole console, Func<CancellationToken, Task<ImageFileList>> load,
        Func<bool> stopPressed, Func<CancellationToken, Task<string>> stop, CancellationToken cancellationToken)
    {
        using var listing = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task<string>? pendingStop = null;
        string? stopResult = null;
        try
        {
            return await console.Status().Spinner(Spinner.Known.Dots)
                .StartAsync("Reading images from microSD... [grey](S: STOP)[/]", async context =>
            {
                var pending = load(listing.Token);
                while (!pending.IsCompleted)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (pendingStop is null && stopPressed())
                    {
                        context.Status("Reading images... [yellow]STOP requested[/]");
                        pendingStop = stop(cancellationToken);
                    }
                    if (pendingStop is { IsCompleted: true })
                    {
                        stopResult = await pendingStop;
                        pendingStop = null;
                        context.Status($"Reading images... [yellow]{Markup.Escape(stopResult)}[/]");
                    }
                    Task delay = Task.Delay(250, cancellationToken);
                    if (pendingStop is null) await Task.WhenAny(pending, delay);
                    else await Task.WhenAny(pending, pendingStop, delay);
                }
                return await pending;
            });
        }
        finally
        {
            listing.Cancel();
            if (pendingStop is not null) stopResult = await pendingStop;
            if (stopResult is not null) console.MarkupLine(Markup.Escape(stopResult));
        }
    }

    private static async Task ShowImageAsync(StackChanClient robot, string file)
    {
        var request = await robot.ShowImageAsync(file, Shutdown.Token);
        ImageCache.ObserveBoot(request.Value.BootId);
        AnsiConsole.MarkupLine("[cyan]Accepted: queued[/] (not yet displayed)");
        AnsiConsole.MarkupLine("[yellow]Press S for STOP while waiting.[/]");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Shutdown.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(35));
        string last = "queued";
        try
        {
            while (true)
            {
                await StopIfRequestedAsync(robot);
                ImageState state = await robot.GetImageStateAsync(request.Value, deadline.Token);
                if (state.State != last)
                {
                    AnsiConsole.MarkupLine($"Image: [cyan]{Markup.Escape(state.State)}[/]");
                    last = state.State;
                }
                if (state.State is "completed" or "failed" or "canceled")
                {
                    Message(state.State == "completed" ? "Image presentation completed according to firmware." :
                        $"[yellow]Image {Markup.Escape(state.State)}: {Markup.Escape(state.Error ?? "no error code")}[/]" +
                        (state.Error == "image_not_found" ? "\nChoose Refresh (F) to update the list." : ""));
                    return;
                }
                await Task.Delay(250, deadline.Token);
            }
        }
        catch (OperationCanceledException) when (!Shutdown.IsCancellationRequested)
        {
            throw new RobotException("Image observation timed out; display outcome is unknown.", code: "image_uncertain");
        }
    }

    private static bool StopPressed() => Console.KeyAvailable && Console.ReadKey(true).Key == ConsoleKey.S;

    private static async Task<string> RequestStopAsync(StackChanClient robot, CancellationToken cancellationToken)
    {
        var stop = await robot.StopAsync(cancellationToken);
        ImageCache.ObserveBoot(stop.Value.Receipt.BootId);
        return $"STOP: {stop.Value.Receipt.Outcome} (physical stopping unverified).";
    }

    private static async Task StopIfRequestedAsync(StackChanClient robot)
    {
        if (StopPressed()) AnsiConsole.MarkupLine(Markup.Escape(await RequestStopAsync(robot, Shutdown.Token)));
    }

    private static async Task RgbAsync(StackChanClient robot)
    {
        string choice = Pick("RGB color",
            "Purple", "Cyan", "Green", "Red", "Blue", "White", "Custom RGB", Back);
        if (choice == Back) return;
        string color = choice switch
        {
            "Purple" => "#800080",
            "Cyan" => "#00FFFF",
            "Green" => "#00FF00",
            "Red" => "#FF0000",
            "Blue" => "#0000FF",
            "White" => "#FFFFFF",
            _ => AnsiConsole.Prompt(new TextPrompt<string>("Custom #RRGGBB:")
                .Validate(value => StackChanClient.IsValidRgb(value)
                    ? ValidationResult.Success()
                    : ValidationResult.Error("[red]Use #RRGGBB format.[/]")))
        };
        int duration = AnsiConsole.Prompt(new TextPrompt<int>("Duration in milliseconds:")
            .DefaultValue(5000)
            .Validate(value => value is >= 100 and <= 30000
                ? ValidationResult.Success()
                : ValidationResult.Error("[red]Enter 100-30000 ms.[/]")));
        var request = await robot.SetRgbAsync(color, duration, Shutdown.Token);
        AnsiConsole.MarkupLine($"[cyan]RGB accepted[/]: {Markup.Escape(color)} for {duration} ms");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Shutdown.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(35));
        string last = "queued";
        while (true)
        {
            await StopIfRequestedAsync(robot);
            RgbState state = await robot.GetRgbStateAsync(request.Value, deadline.Token);
            if (state.State != last)
            {
                AnsiConsole.MarkupLine($"RGB: [cyan]{Markup.Escape(state.State)}[/]");
                last = state.State;
            }
            if (state.State is "completed" or "failed" or "canceled")
            {
                Message(state.State == "completed" ? "RGB effect completed according to firmware." :
                    $"[yellow]RGB {Markup.Escape(state.State)}: {Markup.Escape(state.Error ?? "no error code")}[/]");
                return;
            }
            await Task.Delay(250, deadline.Token);
        }
    }

    private static async Task TextAsync(StackChanClient robot)
    {
        string text = AnsiConsole.Prompt(new TextPrompt<string>("Temporary text:")
            .Validate(value =>
            {
                if (string.IsNullOrWhiteSpace(value) || value.Length > 64 ||
                    System.Text.Encoding.UTF8.GetByteCount(value) > 128 ||
                    value.Any(char.IsControl))
                    return ValidationResult.Error("[red]Enter 1-64 characters and at most 128 UTF-8 bytes.[/] ");
                return ValidationResult.Success();
            }));
        var request = await robot.ShowTextAsync(text, Shutdown.Token);
        AnsiConsole.MarkupLine("[cyan]Accepted: queued[/] (visible for five seconds)");
        AnsiConsole.MarkupLine("[yellow]Press S for STOP while waiting.[/]");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Shutdown.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        string last = "queued";
        try
        {
            TextState final;
            while (true)
            {
                await StopIfRequestedAsync(robot);
                final = await robot.GetTextStateAsync(request.Value, deadline.Token);
                if (final.State != last)
                {
                    AnsiConsole.MarkupLine($"Text: [cyan]{Markup.Escape(final.State)}[/]");
                    last = final.State;
                }
                if (final.State is "completed" or "failed" or "canceled") break;
                await Task.Delay(250, deadline.Token);
            }
            Message(final.State == "completed" ? "Text presentation completed; avatar restoration requested." :
                $"[yellow]Text {Markup.Escape(final.State)}: {Markup.Escape(final.Error ?? "no error code")}[/]");
        }
        catch (OperationCanceledException) when (!Shutdown.IsCancellationRequested)
        {
            throw new RobotException("Text observation timed out; display outcome is unknown.", code: "text_uncertain");
        }
    }

    private static async Task ScreenAsync(StackChanClient robot)
    {
        string selected = Pick("Screen & brightness", "Current screen", "Navigate", "Touch control",
            "Show brightness", "Set brightness", Back);
        switch (selected)
        {
            case "Current screen":
                var screen = await robot.GetScreenAsync(Shutdown.Token);
                Message($"Screen: [cyan]{Markup.Escape(screen.Title)}[/] ({Markup.Escape(screen.Id)})");
                break;
            case "Navigate":
                var screens = await robot.GetScreensAsync(Shutdown.Token);
                var ids = screens.Screens.Where(s => StackChanClient.IsSafeScreen(s.Id)).Select(s => s.Id).Append(Back).ToArray();
                string id = Pick("Screen", ids);
                if (id != Back)
                {
                    var result = await robot.NavigateScreenAsync(id, Shutdown.Token);
                    Message($"Navigation {(result.Value.Accepted ? "queued" : "not accepted")} (HTTP {(int)result.StatusCode}).");
                }
                break;
            case "Touch control":
                var current = await robot.GetScreenAsync(Shutdown.Token);
                var controls = current.Elements.Where(e => StackChanClient.IsSafeControl(current.Id, e))
                    .Select(e => e.Id).Append(Back).ToArray();
                string control = Pick("Current screen control", controls);
                if (control != Back)
                {
                    var result = await robot.TouchAsync(current.Id, control, Shutdown.Token);
                    Message($"Touch {(result.Value.Accepted ? "queued" : "not accepted")} (HTTP {(int)result.StatusCode}).");
                }
                break;
            case "Show brightness":
                var brightness = await robot.GetBrightnessAsync(Shutdown.Token);
                Message($"Brightness: {brightness.Brightness}  Pending: {brightness.Pending}" +
                    (brightness.Error is null ? "" : $"\n[red]{Markup.Escape(brightness.Error)}[/]"));
                break;
            case "Set brightness":
                var currentBrightness = await robot.GetBrightnessAsync(Shutdown.Token);
                AnsiConsole.MarkupLine($"Current: [cyan]{currentBrightness.Brightness}[/]  Default: {currentBrightness.Default}");
                AnsiConsole.MarkupLine($"Range: {currentBrightness.Minimum}-{currentBrightness.Maximum}" +
                    $"  Pending: {currentBrightness.Pending}");
                int value = AnsiConsole.Prompt(new TextPrompt<int>("New brightness:")
                    .Validate(number => number >= currentBrightness.Minimum && number <= currentBrightness.Maximum
                        ? ValidationResult.Success()
                        : ValidationResult.Error($"[red]Enter {currentBrightness.Minimum}-{currentBrightness.Maximum}.[/]")));
                var reply = await robot.SetBrightnessAsync(value, Shutdown.Token);
                Message($"Brightness: {(reply.Value.Pending ? "queued" : "not pending")}, current {reply.Value.Brightness}.");
                break;
        }
    }

    private static async Task StatusAsync(StackChanClient robot)
    {
        var status = await robot.GetStatusAsync(Shutdown.Token);
        ImageCache.ObserveBoot(status.BootId);
        var network = await robot.GetNetworkAsync(Shutdown.Token);
        Message($"Firmware: {Markup.Escape(status.FirmwareVersion ?? "unknown")}\n" +
            $"Network: {Markup.Escape(network.State)}\nMotion: {Markup.Escape(status.Motion?.State ?? "unknown")}" +
            $"\nCapabilities: {Markup.Escape(string.Join(", ", status.Capabilities))}");
    }

    internal sealed class ImageListCache
    {
        private uint? bootId;
        private int generation;
        public ImageFileList? Current { get; private set; }

        public void Invalidate()
        {
            Current = null;
            generation++;
        }

        public void ObserveBoot(uint boot)
        {
            if (bootId is not null && bootId != boot) Invalidate();
            bootId = boot;
        }

        public async Task<ImageFileList> GetAsync(Func<Task<ImageFileList>> load, bool refresh = false)
        {
            if (!refresh && Current is not null) return Current;
            int startedAt = generation;
            ImageFileList result = await load();
            if (startedAt != generation)
                throw new RobotException("Robot identity changed during image listing.", code: "image_list_uncertain");
            Current = result;
            return result;
        }
    }

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
