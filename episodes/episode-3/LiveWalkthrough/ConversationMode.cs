// Goal: Keep independent, physically activated Dotty voice turns in one console mode.
// Responsibilities: Separate operator wait from processing and defer one requested expression until voice ownership is released.
// How it works: Refresh identity, await a new local gesture, observe capture, run one voice turn, then observe any expression lifecycle.
using System.Diagnostics;
using StackChan.RobotClient;

internal sealed class ConversationMode(StackChanClient robot, HttpClient backend, Action<string> write,
    Func<ConsoleKey?>? readKey = null, TimeSpan? pollingInterval = null,
    VoiceAgentMode agentMode = VoiceAgentMode.Classic,
    int connectedTimeoutSeconds = VoiceTurn.DefaultConnectedServerTimeoutSeconds,
    int classicTimeoutSeconds = VoiceTurn.DefaultClassicServerTimeoutSeconds)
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
                conversation?.SetTag("voice.agent.mode", VoiceTurn.AgentModeName(agentMode));
                conversation?.SetTag("voice.duration.semantics", "includes_operator_wait");
                string phase = "waiting";
                double operatorWaitMs = 0;
                MicrophoneCaptureReceipt? visualCapture = null;
                Activity? processing = null;
                Stopwatch? processingTimer = null;
                string processingOutcome = "failed";
                string? pendingExpressionId = null;
                string? pendingTurnId = null;
                uint pendingExpressionBootId = 0;
                uint pendingExpressionStopId = 0;
                bool voiceOwnershipReleased = true;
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
                        await ObserveCaptureAsync(latest, cancellation.Token, "preexisting");
                        activeCapture = null;
                        continue;
                    }
                    EnsureSettled(latest);
                    write("Ready for another conversation.");
                    write("Waiting for Long Press...");
                    MicrophoneCaptureReceipt capture;
                    using (var operatorWait = VoiceTurn.Activities.StartActivity("voice.operator_wait"))
                    {
                        operatorWait?.SetTag("voice.agent.mode", VoiceTurn.AgentModeName(agentMode));
                        var waitTimer = Stopwatch.StartNew();
                        string waitOutcome = "failed";
                        try
                        {
                            capture = await WaitForNewCaptureAsync(boot.Value, baseline, cancellation.Token);
                            waitOutcome = "success";
                        }
                        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                        {
                            waitOutcome = "cancelled";
                            throw;
                        }
                        finally
                        {
                            operatorWaitMs = waitTimer.Elapsed.TotalMilliseconds;
                            if (waitOutcome == "failed")
                                operatorWait?.SetStatus(ActivityStatusCode.Error);
                            operatorWait?.SetTag("voice.duration_ms", operatorWaitMs);
                            operatorWait?.SetTag("voice.measurement.outcome", waitOutcome);
                            conversation?.SetTag("voice.operator_wait.duration_ms", operatorWaitMs);
                            conversation?.SetTag("voice.operator_wait.outcome", waitOutcome);
                            VoiceTurn.RecordOperatorWait(operatorWaitMs, agentMode, waitOutcome);
                        }
                    }
                    phase = "microphone";
                    processing = VoiceTurn.Activities.StartActivity("voice.processing");
                    processing?.SetTag("voice.agent.mode", VoiceTurn.AgentModeName(agentMode));
                    processingTimer = Stopwatch.StartNew();
                    activeCapture = capture;
                    if (Active(capture.State)) capture = await ObserveCaptureAsync(capture, cancellation.Token, "fresh");
                    processing?.SetTag("voice.capture.state", capture.State);
                    processing?.SetTag("voice.capture.mode", capture.Mode);
                    if (capture.ActualDurationMs is int actualDurationMs)
                    {
                        processing?.SetTag("voice.capture.device_duration_ms", actualDurationMs);
                        processing?.SetTag("voice.capture.duration.source", "device_reported");
                    }
                    EnsureSettled(capture);
                    baseline = Math.Max(baseline, capture.RequestId);
                    activeCapture = null;
                    if (capture.State != "completed" || capture.SpeechDetected == false || capture.DownloadAvailable == false)
                    {
                        string detail = capture.State == "failed" && capture.Error is { Length: > 0 }
                            ? $" ({SafeDeviceCode(capture.Error)})" : "";
                        write($"Microphone: {capture.State}{detail}. No audio uploaded.");
                        conversation?.SetTag("voice.outcome", capture.State);
                        processing?.SetTag("voice.outcome", capture.State);
                        processingOutcome = "failed";
                        continue;
                    }

                    write("Thinking...");
                    phase = "backend";
                    visualCapture = capture;
                    voiceOwnershipReleased = false;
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
                        connectedTimeoutSeconds, classicTimeoutSeconds);
                    if (result is not { } response)
                    {
                        conversation?.SetTag("voice.outcome", "capture_unavailable");
                        processing?.SetTag("voice.outcome", "capture_unavailable");
                        processingOutcome = "failed";
                        continue;
                    }
                    CheckControl(cancellation.Token);
                    processing?.SetTag("voice.speech.status", response.SpeechStatus);
                    write($"You: {response.Transcript}\nDotty: {response.Response}");
                    write($"Provider: {response.Provider}; turn {response.TurnId}");
                    if (response.TranscriptionMs is double stt) write($"Speech to Text: {stt:F0} ms");
                    if (response.AgentMs is double agent) write($"Agent: {agent:F0} ms");
                    if (response.SynthesisMs is double tts) write($"Text to Speech: {tts:F0} ms");
                    if (response.TotalMs is double total) write($"Backend processing: {total:F0} ms");
                    RobotExpression? requestedExpression = null;
                    if (response.RequestedExpression is { } requestedId)
                    {
                        if (agentMode != VoiceAgentMode.Classic)
                        {
                            conversation?.SetTag("voice.expression.outcome", "rejected_mode");
                            write("Expression requests are not enabled for this agent mode. No robot command was sent.");
                        }
                        else if (RobotExpressionCatalog.TryParseAssistantExpressionId(requestedId, out RobotExpression parsed))
                        {
                            requestedExpression = parsed;
                            string id = StackChanClient.ExpressionId(parsed);
                            conversation?.SetTag("voice.expression.requested", id);
                            write($"Expression requested: {id}. It has not been sent to the robot.");
                            write("Expression deferred until speech completion and ownership release.");
                        }
                        else
                        {
                            conversation?.SetTag("voice.expression.outcome", "rejected");
                            write("The backend returned an unsupported expression request. No robot command was sent.");
                        }
                    }
                    if (response.SpeechError is { } failure)
                    {
                        write($"Text to Speech failed. Backend HTTP 200 retained the text.\nError: {failure.Code}.\n{failure.Message}");
                        if (requestedExpression.HasValue)
                        {
                            conversation?.SetTag("voice.expression.outcome", "not_executed_speech_failed");
                            write("The expression was not sent because speech playback did not complete.");
                        }
                    }
                    else if (response.Audio is not null)
                    {
                        CheckControl(cancellation.Token);
                        write("Speaking...");
                        phase = "speech";
                        var measured = await VoiceTurn.PlayAsync(robot, response.Audio, response.TurnId,
                            cancellation.Token, () => Requested == Control.Stop, capture.BootId, stopId,
                            capture.RequestId, warning => write($"Interaction visual feedback unavailable ({warning}); audio continues."),
                            agentMode);
                        write("Playback completed according to firmware (not acoustic verification).");
                        write($"Audio transfer: {measured.TransferMs:F0} ms; playback observation: {measured.PlaybackMs:F0} ms");
                    }
                    else
                    {
                        write("Speech is not configured. No simulated speech was played.");
                        if (requestedExpression.HasValue)
                        {
                            conversation?.SetTag("voice.expression.outcome", "not_executed_no_speech");
                            write("The expression was not sent because no spoken response completed.");
                        }
                    }
                    processingOutcome = response.SpeechStatus == "failed" ? "failed" : "success";
                    conversation?.SetTag("voice.outcome", processingOutcome);
                    processing?.SetTag("voice.outcome", processingOutcome);
                    if (processingOutcome == "failed")
                    {
                        conversation?.SetStatus(ActivityStatusCode.Error);
                        processing?.SetStatus(ActivityStatusCode.Error);
                    }
                    write($"Operator wait: {operatorWaitMs:F0} ms (host-observed).");
                    write($"Conversation processing: {processingTimer.Elapsed.TotalMilliseconds:F0} ms " +
                        "(host-measured, excludes operator wait and firmware capture duration).");
                    if (requestedExpression is RobotExpression expression && response.Audio is not null &&
                        response.SpeechError is null)
                    {
                        CheckControl(cancellation.Token);
                        pendingExpressionId = StackChanClient.ExpressionId(expression);
                        pendingTurnId = response.TurnId;
                        pendingExpressionBootId = capture.BootId;
                        pendingExpressionStopId = stopId!.Value;
                        conversation?.SetTag("voice.expression.outcome", "deferred");
                    }
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                {
                    processingOutcome = "cancelled";
                    conversation?.SetTag("voice.outcome", Requested == Control.Stop ? "stop" : "cancelled");
                    processing?.SetTag("voice.outcome", Requested == Control.Stop ? "stop" : "cancelled");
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
                        processingOutcome = "cancelled";
                        conversation?.SetTag("voice.outcome", "stop");
                        processing?.SetTag("voice.outcome", "stop");
                        write("Robot reported a new global STOP. Conversation Mode exited; no speech upload or STOP recovery was attempted.");
                        return;
                    }
                    processingOutcome = "failed";
                    conversation?.SetStatus(ActivityStatusCode.Error);
                    conversation?.SetTag("voice.outcome", "device_uncertain");
                    processing?.SetStatus(ActivityStatusCode.Error);
                    processing?.SetTag("voice.outcome", "device_uncertain");
                    write($"Device/audio operation failed ({error.Code}). Audio ownership is not safely resolved. " +
                        "Conversation Mode stopped; do not retry uncertain requests.");
                    return;
                }
                catch (SpeechPlaybackException error)
                {
                    processingOutcome = "failed";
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
                        processingOutcome = "cancelled";
                        conversation?.SetTag("voice.outcome", "stop");
                        processing?.SetTag("voice.outcome", "stop");
                        write($"Robot global STOP: {status.StopReceipt?.Outcome ?? "unconfirmed"}. " +
                            "Conversation Mode exited; STOP was not cleared. Physical stop is not verified by this receipt.");
                        return;
                    }
                    conversation?.SetStatus(ActivityStatusCode.Error);
                    conversation?.SetTag("voice.outcome", "playback_failed");
                    processing?.SetStatus(ActivityStatusCode.Error);
                    processing?.SetTag("voice.outcome", "playback_failed");
                    write(error.Message);
                }
                catch (VoiceBackendException error)
                {
                    processingOutcome = "failed";
                    conversation?.SetStatus(ActivityStatusCode.Error);
                    conversation?.SetTag("voice.outcome", "backend_failed");
                    processing?.SetStatus(ActivityStatusCode.Error);
                    processing?.SetTag("voice.outcome", "backend_failed");
                    if (!string.IsNullOrWhiteSpace(error.Transcript)) write($"You: {error.Transcript}");
                    write(error.Message);
                }
                catch (InvalidOperationException error)
                {
                    processingOutcome = "failed";
                    conversation?.SetStatus(ActivityStatusCode.Error);
                    conversation?.SetTag("voice.outcome", "turn_failed");
                    processing?.SetStatus(ActivityStatusCode.Error);
                    processing?.SetTag("voice.outcome", "turn_failed");
                    write(error.Message);
                    if (Requested is Control.Exit or Control.Stop) return;
                    write("A new Long Press will be required; no retry was made.");
                }
                catch (HttpRequestException)
                {
                    processingOutcome = "failed";
                    conversation?.SetStatus(ActivityStatusCode.Error);
                    conversation?.SetTag("voice.outcome", "backend_unavailable");
                    processing?.SetStatus(ActivityStatusCode.Error);
                    processing?.SetTag("voice.outcome", "backend_unavailable");
                    write("Voice backend unavailable. Audio was not retried.");
                }
                catch (OperationCanceledException)
                {
                    processingOutcome = "failed";
                    conversation?.SetStatus(ActivityStatusCode.Error);
                    conversation?.SetTag("voice.outcome", "backend_timeout");
                    processing?.SetStatus(ActivityStatusCode.Error);
                    processing?.SetTag("voice.outcome", "backend_timeout");
                    write("Voice backend timed out. Audio was not retried.");
                }
                finally
                {
                    if (processingTimer is not null)
                    {
                        double elapsedMs = processingTimer.Elapsed.TotalMilliseconds;
                        processing?.SetTag("voice.duration_ms", elapsedMs);
                        processing?.SetTag("voice.measurement.outcome", processingOutcome);
                        conversation?.SetTag("voice.processing.duration_ms", elapsedMs);
                        VoiceTurn.RecordProcessing(elapsedMs, agentMode, processingOutcome);
                        processing?.Dispose();
                    }
                    if (visualCapture is { } visual)
                    {
                        using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                        try
                        {
                            await robot.SetConversationVisualAsync(visual.BootId, visual.RequestId,
                                stopId ?? 0, false, cleanup.Token);
                            voiceOwnershipReleased = true;
                        }
                        catch (Exception error) when (error is RobotException or OperationCanceledException)
                        {
                            voiceOwnershipReleased = false;
                            write("Interaction visual cleanup was not confirmed; the firmware lease expires automatically.");
                        }
                    }
                    operation = null;
                }

                if (pendingExpressionId is not null && pendingTurnId is not null)
                {
                    if (!voiceOwnershipReleased)
                    {
                        conversation?.SetTag("voice.expression.outcome", "not_executed_ownership_unconfirmed");
                        write("The expression was not sent because conversation visual ownership was not confirmed released. Conversation Mode stopped.");
                        return;
                    }
                    using var actionCancellation = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
                    operation = actionCancellation;
                    if (Requested != Control.None) actionCancellation.Cancel();
                    try
                    {
                        VoiceExpressionExecutionResult expressionResult =
                            await VoiceTurn.ExecuteDeferredExpressionAsync(robot, pendingExpressionId,
                                pendingTurnId, pendingExpressionBootId, pendingExpressionStopId,
                                actionCancellation.Token, () => Requested == Control.Stop, agentMode, write);
                        conversation?.SetTag("voice.expression.outcome", expressionResult.Outcome);
                        conversation?.SetTag("voice.expression.state", expressionResult.State);
                        if (expressionResult.Accepted)
                            write($"Firmware accepted the expression. Observed state: {expressionResult.State}.");
                        else
                            write($"Expression was not admitted. Outcome: {expressionResult.Outcome}; state: {expressionResult.State}.");
                        if (expressionResult.Outcome == "completed")
                            write("Expression completed according to firmware. This is not independent physical or acoustic verification.");
                        else if (expressionResult.Outcome == "stopped")
                            write("Global STOP changed or interrupted the expression lifecycle. No recovery or replay was attempted.");
                        else if (expressionResult.Outcome is "unknown" or "timeout")
                            write("Expression outcome is not confirmed. No retry was made; Conversation Mode stopped.");
                        else if (expressionResult.State is "busy" or "prior_settlement_unconfirmed")
                            write("Previous expression ownership is not settled. Conversation Mode stopped.");
                        if (expressionResult.Reason is { } reason)
                            write($"Expression reason: {SafeDeviceCode(reason)}.");

                        if (Requested == Control.Cancel)
                        {
                            Interlocked.CompareExchange(ref requestedControl, (int)Control.None, (int)Control.Cancel);
                            write(expressionResult.Outcome == "unknown"
                                ? "Expression cancellation or restoration is unconfirmed."
                                : "Expression cancellation settled.");
                        }
                        if (Requested is Control.Exit or Control.Stop || shutdown.IsCancellationRequested)
                            return;
                        if (expressionResult.Outcome == "unknown" || expressionResult.State is
                            "unknown" or "busy" or "prior_settlement_unconfirmed")
                            return;
                    }
                    finally
                    {
                        operation = null;
                    }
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

    private async Task<MicrophoneCaptureReceipt> ObserveCaptureAsync(MicrophoneCaptureReceipt receipt,
        CancellationToken token, string source)
    {
        write("Listening...");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        using var observation = VoiceTurn.Activities.StartActivity("voice.capture_observation");
        observation?.SetTag("voice.agent.mode", VoiceTurn.AgentModeName(agentMode));
        observation?.SetTag("voice.capture.source", source);
        var timer = Stopwatch.StartNew();
        string outcome = "failed";
        try
        {
            while (true)
            {
                CheckControl(token);
                var state = await ReadCaptureAsync(receipt, deadline.Token);
                activeCapture = state;
                if (!Active(state.State))
                {
                    EnsureSettled(state);
                    outcome = state.State == "completed" ? "success" :
                        state.State == "canceled" ? "cancelled" : "failed";
                    observation?.SetTag("voice.capture.state", state.State);
                    if (state.ActualDurationMs is int actualDurationMs)
                    {
                        observation?.SetTag("voice.capture.device_duration_ms", actualDurationMs);
                        observation?.SetTag("voice.capture.duration.source", "device_reported");
                    }
                    return state;
                }
                await Task.Delay(interval, deadline.Token);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw Uncertain("Microphone capture did not settle within its bounded duration."); }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            outcome = "cancelled";
            throw;
        }
        finally
        {
            double elapsedMs = timer.Elapsed.TotalMilliseconds;
            if (outcome == "failed")
                observation?.SetStatus(ActivityStatusCode.Error);
            observation?.SetTag("voice.duration_ms", elapsedMs);
            observation?.SetTag("voice.measurement.outcome", outcome);
            if (source == "fresh")
                VoiceTurn.RecordCaptureObservation(elapsedMs, agentMode, outcome);
        }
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
