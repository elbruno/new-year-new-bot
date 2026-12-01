// Goal: Keep independent, physically activated Dotty voice turns in one console mode.
// Responsibilities: Preserve the selected agent mode, serialize audio, and settle cancellation without replay.
// How it works: Refresh each boot/request baseline, await a new local gesture, then run one shared voice turn.
using System.Diagnostics;
using StackChan.RobotClient;

internal sealed class ConversationMode(StackChanClient robot, HttpClient backend, Action<string> write,
    Func<ConsoleKey?>? readKey = null, TimeSpan? pollingInterval = null,
    VoiceAgentMode agentMode = VoiceAgentMode.Classic,
    int connectedTimeoutSeconds = VoiceTurn.MaximumConnectedServerTimeoutSeconds)
{
    private enum Control { None, Cancel, Exit, Stop }
    private int requestedControl;
    private CancellationTokenSource? operation;
    private Task<string>? stopResult;
    private MicrophoneCaptureReceipt? activeCapture;
    private readonly TimeSpan interval = pollingInterval ?? TimeSpan.FromMilliseconds(75);
    private Control Requested => (Control)Volatile.Read(ref requestedControl);

    internal async Task RunAsync(CancellationToken shutdown)
    {
        write($"Conversation Mode: Dotty {agentMode} | C - Cancel current operation | Escape - Main menu | S - Global STOP");
        using var inputLifetime = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
        Task input = PollKeysAsync(inputLifetime.Token);
        uint? boot = null;
        uint? stopId = null;
        uint baseline = 0;
        try
        {
            while (!shutdown.IsCancellationRequested)
            {
                using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
                operation = cancellation;
                using var conversation = VoiceTurn.Activities.StartActivity("voice.conversation");
                var timer = Stopwatch.StartNew();
                string phase = "waiting";
                MicrophoneCaptureReceipt? visualCapture = null;
                try
                {
                    CheckControl(cancellation.Token);
                    var latest = await ReadCaptureAsync(null, cancellation.Token);
                    boot ??= latest.BootId;
                    if (latest.BootId != boot)
                        throw Uncertain("Robot boot changed. Conversation Mode stopped without replay.");
                    if (stopId is null)
                    {
                        var status = await ReadStatusAsync(cancellation.Token);
                        if (status.BootId != boot) throw Uncertain("Robot boot changed while checking STOP identity.");
                        stopId = status.StopReceipt?.StopId ?? 0;
                    }
                    baseline = Math.Max(baseline, latest.RequestId);
                    if (Active(latest.State))
                    {
                        activeCapture = latest;
                        write("An existing capture is active. Waiting for it to settle; it will not be reprocessed.");
                        await ObserveCaptureAsync(latest, cancellation.Token);
                        activeCapture = null;
                        continue;
                    }
                    EnsureSettled(latest);
                    write("Ready for another conversation.");
                    write("Waiting for Long Press...");
                    var capture = await WaitForNewCaptureAsync(boot.Value, baseline, cancellation.Token);
                    phase = "microphone";
                    activeCapture = capture;
                    if (Active(capture.State)) capture = await ObserveCaptureAsync(capture, cancellation.Token);
                    EnsureSettled(capture);
                    baseline = Math.Max(baseline, capture.RequestId);
                    activeCapture = null;
                    if (capture.State != "completed" || capture.SpeechDetected == false || capture.DownloadAvailable == false)
                    {
                        string detail = capture.State == "failed" && capture.Error is { Length: > 0 }
                            ? $" ({SafeDeviceCode(capture.Error)})" : "";
                        write($"Microphone: {capture.State}{detail}. No audio uploaded.");
                        conversation?.SetTag("voice.outcome", capture.State);
                        continue;
                    }

                    write("Thinking...");
                    phase = "backend";
                    visualCapture = capture;
                    try
                    {
                        await robot.SetConversationVisualAsync(capture.BootId, capture.RequestId,
                            stopId!.Value, true, cancellation.Token);
                    }
                    catch (RobotException error)
                    {
                        write($"Interaction visual feedback unavailable ({SafeDeviceCode(error.Code)}); voice processing continues.");
                    }
                    VoiceTurnResponse? result = await VoiceTurn.RunAsync(
                        _ => Task.FromResult(capture),
                        async (receipt, token) => (await robot.DownloadMicrophonePcmAsync(
                            receipt.BootId, receipt.RequestId, token)).Value, backend, cancellation.Token, agentMode,
                        connectedTimeoutSeconds);
                    CheckControl(cancellation.Token);
                    if (result is not null)
                    {
                        write($"You: {result.Transcript}\nDotty: {result.Response}");
                        write($"Provider: {result.Provider}; turn {result.TurnId}");
                        if (result.TranscriptionMs is double stt) write($"Speech to Text: {stt:F0} ms");
                        if (result.AgentMs is double agent) write($"Agent: {agent:F0} ms");
                        if (result.SynthesisMs is double tts) write($"Text to Speech: {tts:F0} ms");
                        if (result.TotalMs is double total) write($"Backend processing: {total:F0} ms");
                        if (result.SpeechError is { } failure)
                            write($"Text to Speech failed. Backend HTTP 200 retained the text.\nError: {failure.Code}.\n{failure.Message}");
                        else if (result.Audio is not null)
                        {
                            CheckControl(cancellation.Token);
                            write("Speaking...");
                            phase = "speech";
                            var measured = await VoiceTurn.PlayAsync(robot, result.Audio, result.TurnId,
                                cancellation.Token, () => Requested == Control.Stop, capture.BootId, stopId,
                                capture.RequestId, warning => write($"Interaction visual feedback unavailable ({warning}); audio continues."));
                            write("Playback completed according to firmware (not acoustic verification).");
                            write($"Audio transfer: {measured.TransferMs:F0} ms; playback observation: {measured.PlaybackMs:F0} ms");
                        }
                        else write("Speech is not configured. No simulated speech was played.");
                    }
                    conversation?.SetTag("voice.outcome", result?.SpeechStatus == "failed" ? "speech_failed" : "completed");
                    if (result?.SpeechStatus == "failed") conversation?.SetStatus(ActivityStatusCode.Error);
                    write($"Complete turn including operator wait: {timer.Elapsed.TotalMilliseconds:F0} ms");
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                {
                    conversation?.SetTag("voice.outcome", Requested == Control.Stop ? "stop" : "cancelled");
                    if (activeCapture is { } capture && Requested != Control.Stop)
                    {
                        try { await SettleCaptureAsync(capture); }
                        catch (RobotException)
                        {
                            conversation?.SetStatus(ActivityStatusCode.Error);
                            conversation?.SetTag("voice.outcome", "cancellation_uncertain");
                            write("Microphone cancellation is unconfirmed. Conversation Mode stopped; do not retry.");
                            return;
                        }
                    }
                    activeCapture = null;
                    if (Requested is Control.Exit or Control.Stop || shutdown.IsCancellationRequested) return;
                    write(phase == "backend"
                        ? "Operation canceled locally; remote inference/billing cancellation is not confirmed."
                        : $"Operation canceled ({phase}).");
                    Interlocked.CompareExchange(ref requestedControl, (int)Control.None, (int)Control.Cancel);
                    write("Cancellation settled.");
                }
                catch (RobotException error)
                {
                    if (error.Code == "stop_detected")
                    {
                        conversation?.SetTag("voice.outcome", "stop");
                        write("Robot reported a new global STOP. Conversation Mode exited; no speech upload or STOP recovery was attempted.");
                        return;
                    }
                    conversation?.SetStatus(ActivityStatusCode.Error);
                    conversation?.SetTag("voice.outcome", "device_uncertain");
                    write($"Device/audio operation failed ({error.Code}). Audio ownership is not safely resolved. " +
                        "Conversation Mode stopped; do not retry uncertain requests.");
                    return;
                }
                catch (SpeechPlaybackException error)
                {
                    RobotStatus status;
                    try { status = await ReadStatusAsync(shutdown); }
                    catch (Exception)
                    {
                        write("Device/STOP state could not be confirmed after playback. Conversation Mode stopped without replay.");
                        return;
                    }
                    if (status.BootId != boot)
                    {
                        write("Robot boot changed during playback. Conversation Mode stopped without replay.");
                        return;
                    }
                    if ((status.StopReceipt?.StopId ?? 0) != stopId)
                    {
                        conversation?.SetTag("voice.outcome", "stop");
                        write($"Robot global STOP: {status.StopReceipt?.Outcome ?? "unconfirmed"}. " +
                            "Conversation Mode exited; STOP was not cleared. Physical stop is not verified by this receipt.");
                        return;
                    }
                    conversation?.SetStatus(ActivityStatusCode.Error);
                    conversation?.SetTag("voice.outcome", "playback_failed");
                    write(error.Message);
                }
                catch (VoiceBackendException error)
                {
                    conversation?.SetStatus(ActivityStatusCode.Error);
                    conversation?.SetTag("voice.outcome", "backend_failed");
                    if (!string.IsNullOrWhiteSpace(error.Transcript)) write($"You: {error.Transcript}");
                    write(error.Message);
                }
                catch (InvalidOperationException error)
                {
                    conversation?.SetStatus(ActivityStatusCode.Error);
                    conversation?.SetTag("voice.outcome", "turn_failed");
                    write(error.Message);
                    if (Requested is Control.Exit or Control.Stop) return;
                    write("A new Long Press will be required; no retry was made.");
                }
                catch (HttpRequestException)
                {
                    conversation?.SetStatus(ActivityStatusCode.Error);
                    conversation?.SetTag("voice.outcome", "backend_unavailable");
                    write("Voice backend unavailable. Audio was not retried.");
                }
                catch (OperationCanceledException)
                {
                    conversation?.SetStatus(ActivityStatusCode.Error);
                    conversation?.SetTag("voice.outcome", "backend_timeout");
                    write("Voice backend timed out. Audio was not retried.");
                }
                finally
                {
                    if (visualCapture is { } visual)
                    {
                        using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                        try
                        {
                            await robot.SetConversationVisualAsync(visual.BootId, visual.RequestId,
                                stopId ?? 0, false, cleanup.Token);
                        }
                        catch (Exception error) when (error is RobotException or OperationCanceledException)
                        {
                            write("Interaction visual cleanup was not confirmed; the firmware lease expires automatically.");
                        }
                    }
                    operation = null;
                }
            }
        }
        finally
        {
            inputLifetime.Cancel();
            try { await input; } catch (OperationCanceledException) when (inputLifetime.IsCancellationRequested) { }
            if (stopResult is not null) write(await stopResult);
        }
    }

    private async Task PollKeysAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            ConsoleKey? key;
            try { key = readKey is null ? (Console.KeyAvailable ? Console.ReadKey(true).Key : null) : readKey(); }
            catch (Exception error) when (error is InvalidOperationException or IOException)
            {
                write("Keyboard controls unavailable. Open the native Aspire terminal or a standalone interactive console.");
                Interlocked.Exchange(ref requestedControl, (int)Control.Exit);
                CancelOperation();
                return;
            }
            if (key == ConsoleKey.S)
            {
                Interlocked.Exchange(ref requestedControl, (int)Control.Stop);
                stopResult = StopAsync();
                CancelOperation();
                return;
            }
            if (key == ConsoleKey.Escape)
            {
                Interlocked.Exchange(ref requestedControl, (int)Control.Exit);
                CancelOperation();
            }
            else if (key == ConsoleKey.C && Requested == Control.None)
            {
                Interlocked.CompareExchange(ref requestedControl, (int)Control.Cancel, (int)Control.None);
                CancelOperation();
            }
            await Task.Delay(interval, token);
        }
    }

    private void CancelOperation()
    {
        try { Volatile.Read(ref operation)?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private void CheckControl(CancellationToken token)
    {
        if (Requested != Control.None)
        {
            CancelOperation();
            throw new OperationCanceledException(token);
        }
        token.ThrowIfCancellationRequested();
    }

    private async Task<string> StopAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            var result = await robot.StopAsync(timeout.Token);
            return $"Global STOP: {result.Value.Receipt.Outcome} (HTTP {(int)result.StatusCode}). " +
                "Controller receipt is not physical stop verification. Conversation Mode exited; STOP was not cleared.";
        }
        catch (Exception)
        {
            return "Global STOP outcome is unconfirmed. Conversation Mode exited. Do not automatically retry or recover.";
        }
    }

    private async Task<MicrophoneCaptureReceipt> WaitForNewCaptureAsync(uint boot, uint baseline, CancellationToken token)
    {
        while (true)
        {
            CheckControl(token);
            var capture = await ReadCaptureAsync(null, token);
            if (capture.BootId != boot) throw Uncertain("Robot boot changed while waiting for activation.");
            if (capture.RequestId > baseline)
            {
                baseline = capture.RequestId;
                if (capture.Mode == "smart" && capture.Activation == "local") return capture;
                if (Active(capture.State)) throw Uncertain("Another microphone owner is active.");
            }
            await Task.Delay(interval, token);
        }
    }

    private async Task<MicrophoneCaptureReceipt> ReadCaptureAsync(MicrophoneCaptureReceipt? identity, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            return await robot.GetMicrophoneCaptureAsync(identity?.BootId, identity?.RequestId, deadline.Token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw Uncertain("Microphone state observation timed out."); }
    }

    private async Task<RobotStatus> ReadStatusAsync(CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        try { return await robot.GetStatusAsync(deadline.Token); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw Uncertain("Robot status observation timed out."); }
    }

    private async Task<MicrophoneCaptureReceipt> ObserveCaptureAsync(MicrophoneCaptureReceipt receipt, CancellationToken token)
    {
        write("Listening...");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            while (true)
            {
                CheckControl(token);
                var state = await ReadCaptureAsync(receipt, deadline.Token);
                activeCapture = state;
                if (!Active(state.State)) { EnsureSettled(state); return state; }
                await Task.Delay(interval, deadline.Token);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw Uncertain("Microphone capture did not settle within its bounded duration."); }
    }

    private async Task SettleCaptureAsync(MicrophoneCaptureReceipt receipt)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            var state = await ReadCaptureAsync(receipt, timeout.Token);
            if (Active(state.State))
                await robot.CancelMicrophoneCaptureAsync(receipt.BootId, receipt.RequestId, timeout.Token);
            while (Active(state.State))
            {
                state = await ReadCaptureAsync(receipt, timeout.Token);
                if (Active(state.State)) await Task.Delay(interval, timeout.Token);
            }
            EnsureSettled(state);
            write($"Microphone cancellation settled: {state.State}.");
        }
        catch (Exception) { throw Uncertain("Microphone cancellation outcome is unconfirmed; no new audio operation is safe."); }
    }

    private static bool Active(string state) => state is
        "preparing" or "queued" or "starting" or "recording" or "listening" or "speech_detected" or "canceling" or "stopping";

    private static string SafeDeviceCode(string? code) =>
        code is { Length: > 0 and <= 64 } && code.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '_')
            ? code : "unknown";

    private static void EnsureSettled(MicrophoneCaptureReceipt receipt)
    {
        if (receipt.State is not ("idle" or "completed" or "no_speech" or "canceled" or "failed"))
            throw Uncertain("Microphone state is uncertain.");
    }

    private static RobotException Uncertain(string message) => new(message, code: "microphone_uncertain", outcomeUncertain: true);
}
