// Goal: Bridge one operator-initiated robot capture to the selected voice agent.
// Responsibilities: Emit bounded stage telemetry, submit mode-specific requests, and settle speaker cancellation.
// How it works: Host-timed spans and low-cardinality metrics wrap audio stages; one deferred expression runs after speech and lease cleanup.
using System.Net.Http.Json;
using System.Text.Json;
using StackChan.RobotClient;
using System.Diagnostics;
using System.Diagnostics.Metrics;

internal sealed record VoiceTurnResponse(string TurnId, string Provider, bool AudioReceived,
    string Transcript, string Response, double? TranscriptionMs = null, double? AgentMs = null,
    double? TotalMs = null, SpeechAudio? Audio = null, double? SynthesisMs = null,
    string SpeechStatus = "not_configured", SpeechFailure? SpeechError = null)
{
    public string? RequestedExpression { get; init; }
}

internal sealed record VoiceExpressionExecutionResult(string Outcome, string State, bool Accepted,
    string? Reason = null);

internal sealed class VoiceBackendException(int status, string? code, string? stage, string? transcript = null) : InvalidOperationException(
    $"{VoiceErrors.StageLabel(stage)} failed (HTTP {status}).\nError: {VoiceErrors.SafeCode(code)}.\n" +
    $"{VoiceErrors.Explain(VoiceErrors.SafeCode(code))} Audio was not retried.")
{
    public string? Transcript { get; } = transcript;
}

internal sealed class SpeechPlaybackException(string state) : InvalidOperationException(
    $"Speech playback {state}; it did not complete and was not retried.");

internal static class VoiceTurn
{
    internal const string ActivitySourceName = "StackChan.Console";
    internal const int DefaultClassicServerTimeoutSeconds = 30;
    internal const int DefaultConnectedServerTimeoutSeconds = 45;
    internal const int MaximumConversationServerTimeoutSeconds = 300;
    internal const int BackendGraceSeconds = 5;
    internal static readonly ActivitySource Activities = new(ActivitySourceName);
    private static readonly Meter Telemetry = new("StackChan.Console");
    private static readonly Histogram<double> OperatorWaitDuration =
        Telemetry.CreateHistogram<double>("voice.operator.wait.duration", "ms");
    private static readonly Histogram<double> CaptureObservationDuration =
        Telemetry.CreateHistogram<double>("voice.capture.observation.duration", "ms");
    private static readonly Histogram<double> AudioDownloadDuration =
        Telemetry.CreateHistogram<double>("voice.audio.download.duration", "ms");
    private static readonly Histogram<double> WavEncodingDuration =
        Telemetry.CreateHistogram<double>("voice.wav.encode.duration", "ms");
    private static readonly Histogram<double> BackendDuration =
        Telemetry.CreateHistogram<double>("voice.backend.request.duration", "ms");
    private static readonly Histogram<double> AudioUploadDuration =
        Telemetry.CreateHistogram<double>("voice.audio.upload.duration", "ms");
    private static readonly Histogram<double> PlaybackObservationDuration =
        Telemetry.CreateHistogram<double>("voice.playback.observation.duration", "ms");
    private static readonly Histogram<double> ProcessingDuration =
        Telemetry.CreateHistogram<double>("voice.conversation.processing.duration", "ms");
    private static readonly Counter<long> ConversationTurns =
        Telemetry.CreateCounter<long>("voice.conversation.turns", "{turn}");

    internal static string AgentModeName(VoiceAgentMode mode) => mode switch
    {
        VoiceAgentMode.Classic => "classic",
        VoiceAgentMode.Connected => "connected",
        VoiceAgentMode.Mcp => "mcp",
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    internal static void RecordOperatorWait(double durationMs, VoiceAgentMode mode, string outcome) =>
        OperatorWaitDuration.Record(durationMs, MetricTags(mode, outcome));

    internal static void RecordCaptureObservation(double durationMs, VoiceAgentMode mode, string outcome) =>
        CaptureObservationDuration.Record(durationMs, MetricTags(mode, outcome));

    internal static void RecordProcessing(double durationMs, VoiceAgentMode mode, string outcome)
    {
        var tags = MetricTags(mode, outcome);
        ProcessingDuration.Record(durationMs, tags);
        ConversationTurns.Add(1, tags);
    }

    private static void RecordAudioDownload(double durationMs, VoiceAgentMode mode, string outcome) =>
        AudioDownloadDuration.Record(durationMs, MetricTags(mode, outcome));

    private static void RecordWavEncoding(double durationMs, VoiceAgentMode mode, string outcome) =>
        WavEncodingDuration.Record(durationMs, MetricTags(mode, outcome));

    private static void RecordBackend(double durationMs, VoiceAgentMode mode, string outcome) =>
        BackendDuration.Record(durationMs, MetricTags(mode, outcome));

    private static void RecordAudioUpload(double durationMs, VoiceAgentMode mode, string outcome) =>
        AudioUploadDuration.Record(durationMs, MetricTags(mode, outcome));

    private static void RecordPlaybackObservation(double durationMs, VoiceAgentMode mode, string outcome) =>
        PlaybackObservationDuration.Record(durationMs, MetricTags(mode, outcome));

    private static KeyValuePair<string, object?>[] MetricTags(VoiceAgentMode mode, string outcome) =>
    [
        new("voice.agent.mode", AgentModeName(mode)),
        new("voice.outcome", outcome)
    ];

    internal static TimeSpan BackendTimeout(VoiceAgentMode agentMode, int connectedTimeoutSeconds,
        int classicTimeoutSeconds = DefaultClassicServerTimeoutSeconds)
    {
        int timeout = agentMode switch
        {
            VoiceAgentMode.Classic => classicTimeoutSeconds,
            VoiceAgentMode.Connected or VoiceAgentMode.Mcp => connectedTimeoutSeconds,
            _ => throw new ArgumentOutOfRangeException(nameof(agentMode))
        };
        if (timeout is < 1 or > MaximumConversationServerTimeoutSeconds)
            throw new ArgumentOutOfRangeException(nameof(timeout));
        return TimeSpan.FromSeconds(timeout + BackendGraceSeconds);
    }

    internal static async Task<VoiceTurnResponse?> RunAsync(
        Func<CancellationToken, Task<MicrophoneCaptureReceipt>> waitForCapture,
        Func<MicrophoneCaptureReceipt, CancellationToken, Task<MicrophonePcm>> download,
        HttpClient backend, CancellationToken token, VoiceAgentMode agentMode = VoiceAgentMode.Classic,
        int connectedTimeoutSeconds = DefaultConnectedServerTimeoutSeconds,
        int classicTimeoutSeconds = DefaultClassicServerTimeoutSeconds)
    {
        MicrophoneCaptureReceipt capture = await waitForCapture(token);
        if (capture.State != "completed" || capture.SpeechDetected == false || capture.DownloadAvailable == false)
            return null;

        token.ThrowIfCancellationRequested();
        MicrophonePcm pcm;
        using (var downloadActivity = Activities.StartActivity("voice.audio_download"))
        {
            downloadActivity?.SetTag("voice.agent.mode", AgentModeName(agentMode));
            var downloadTimer = Stopwatch.StartNew();
            string downloadOutcome = "failed";
            try
            {
                pcm = await download(capture, token);
                downloadOutcome = "success";
                downloadActivity?.SetTag("voice.audio.bytes", pcm.Data.Length);
                downloadActivity?.SetTag("voice.audio.sample_rate", pcm.SampleRate);
                downloadActivity?.SetTag("voice.audio.channels", pcm.Channels);
                downloadActivity?.SetTag("voice.audio.bits_per_sample", pcm.BitsPerSample);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                downloadOutcome = "cancelled";
                throw;
            }
            finally
            {
                double elapsedMs = downloadTimer.Elapsed.TotalMilliseconds;
                if (downloadOutcome == "failed")
                    downloadActivity?.SetStatus(ActivityStatusCode.Error);
                downloadActivity?.SetTag("voice.duration_ms", elapsedMs);
                downloadActivity?.SetTag("voice.measurement.outcome", downloadOutcome);
                RecordAudioDownload(elapsedMs, agentMode, downloadOutcome);
            }
        }
        token.ThrowIfCancellationRequested();
        using var turn = Activities.StartActivity("voice.backend");
        turn?.SetTag("voice.agent.mode", AgentModeName(agentMode));
        using var requestDeadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        requestDeadline.CancelAfter(BackendTimeout(agentMode, connectedTimeoutSeconds, classicTimeoutSeconds));
        var backendTimer = Stopwatch.StartNew();
        string backendMetricOutcome = "failed";
        try
        {
            byte[] wav;
            using (var encodeActivity = Activities.StartActivity("voice.wav_encode"))
            {
                encodeActivity?.SetTag("voice.agent.mode", AgentModeName(agentMode));
                encodeActivity?.SetTag("voice.audio.pcm_bytes", pcm.Data.Length);
                var encodeTimer = Stopwatch.StartNew();
                string encodeOutcome = "failed";
                try
                {
                    wav = MicrophoneWav.Encode(pcm.Data);
                    encodeOutcome = "success";
                    encodeActivity?.SetTag("voice.audio.wav_bytes", wav.Length);
                }
                finally
                {
                    double elapsedMs = encodeTimer.Elapsed.TotalMilliseconds;
                    if (encodeOutcome == "failed")
                        encodeActivity?.SetStatus(ActivityStatusCode.Error);
                    encodeActivity?.SetTag("voice.duration_ms", elapsedMs);
                    encodeActivity?.SetTag("voice.measurement.outcome", encodeOutcome);
                    RecordWavEncoding(elapsedMs, agentMode, encodeOutcome);
                }
            }
            using var content = new ByteArrayContent(wav);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("audio/wav");
            using var request = new HttpRequestMessage(HttpMethod.Post, "api/conversation") { Content = content };
            request.Headers.TryAddWithoutValidation("X-StackChan-Agent-Mode", agentMode.ToString());
            using HttpResponseMessage response = await backend.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, requestDeadline.Token);
            if (!response.IsSuccessStatusCode)
            {
                string? code = response.StatusCode switch
                {
                    System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden => "authentication_failed",
                    System.Net.HttpStatusCode.TooManyRequests => "rate_limited",
                    System.Net.HttpStatusCode.GatewayTimeout => "provider_timeout",
                    System.Net.HttpStatusCode.UnprocessableEntity => "empty_transcription",
                    _ => "provider_error"
                };
                string? stage = "unknown";
                string? transcript = null;
                try
                {
                    byte[] errorBody = await ReadBoundedAsync(response.Content, 8192, requestDeadline.Token);
                    using var error = JsonDocument.Parse(errorBody);
                    if (error.RootElement.ValueKind == JsonValueKind.Object &&
                        error.RootElement.TryGetProperty("error", out var applicationCode) &&
                        applicationCode.ValueKind == JsonValueKind.String) code = applicationCode.GetString();
                    if (error.RootElement.ValueKind == JsonValueKind.Object &&
                        error.RootElement.TryGetProperty("stage", out var failedStage) &&
                        failedStage.ValueKind == JsonValueKind.String) stage = failedStage.GetString();
                    if (error.RootElement.ValueKind == JsonValueKind.Object &&
                        error.RootElement.TryGetProperty("transcript", out var recognized) &&
                        recognized.ValueKind == JsonValueKind.String) transcript = recognized.GetString();
                }
                catch (JsonException) { }
                turn?.SetStatus(ActivityStatusCode.Error);
                turn?.SetTag("voice.outcome", VoiceErrors.SafeCode(code));
                throw new VoiceBackendException((int)response.StatusCode, code, stage, transcript);
            }

            VoiceTurnResponse? result;
            try
            {
                result = JsonSerializer.Deserialize<VoiceTurnResponse>(
                    await ReadBoundedAsync(response.Content, 2_000_000, requestDeadline.Token),
                    new JsonSerializerOptions(JsonSerializerDefaults.Web));
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException)
            {
                throw new InvalidOperationException("Voice backend returned an invalid response.");
            }
            if (result is null || string.IsNullOrWhiteSpace(result.TurnId) || string.IsNullOrWhiteSpace(result.Provider) ||
                result.Transcript is null || result.Response is null || !result.AudioReceived)
                throw new InvalidOperationException("Voice backend returned an invalid response.");
            token.ThrowIfCancellationRequested();
            using (var validationActivity = Activities.StartActivity("voice.speech_validation"))
            {
                validationActivity?.SetTag("voice.agent.mode", AgentModeName(agentMode));
                string validationOutcome = "not_configured";
                if (result.Audio is not null)
                {
                    validationOutcome = "valid";
                    if (result.SpeechStatus != "generated" || !SpeechWav.IsValid(result.Audio) ||
                        result.Provider != "Microsoft Foundry")
                    {
                        string code = SpeechWav.ValidationError(result.Audio) ?? "invalid_speech_audio";
                        result = result with
                        {
                            Audio = null,
                            SpeechStatus = "failed",
                            SpeechError = new(code, "synthesis", 502, VoiceErrors.Explain(code))
                        };
                        validationOutcome = "rejected";
                    }
                }
                else if (result.SpeechStatus == "failed")
                {
                    validationOutcome = "provider_failed";
                }
                if (validationOutcome is "rejected" or "provider_failed")
                    validationActivity?.SetStatus(ActivityStatusCode.Error);
                validationActivity?.SetTag("voice.speech.validation", validationOutcome);
            }
            if (result.SpeechStatus == "generated" && result.Audio is null)
                throw new InvalidOperationException("Voice backend omitted generated speech audio.");
            if (result.SpeechStatus == "failed")
            {
                string code = VoiceErrors.SafeCode(result.SpeechError?.Code);
                result = result with
                {
                    Audio = null,
                    SpeechError = new(code, "synthesis", result.SpeechError?.HttpStatus ?? 502, VoiceErrors.Explain(code))
                };
            }
            if (result.SpeechStatus is not ("failed" or "generated" or "not_configured"))
                throw new InvalidOperationException("Voice backend returned an invalid speech status.");
            turn?.SetTag("voice.turn_id", result.TurnId);
            turn?.SetTag("voice.outcome", result.SpeechError?.Code ?? "completed");
            if (result.TotalMs is double serverDurationMs)
                turn?.SetTag("voice.server.duration_ms", serverDurationMs);
            if (result.SpeechStatus == "failed") turn?.SetStatus(ActivityStatusCode.Error);
            backendMetricOutcome = "success";
            return result;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            turn?.SetTag("voice.outcome", "cancelled");
            backendMetricOutcome = "cancelled";
            throw;
        }
        catch (OperationCanceledException) when (requestDeadline.IsCancellationRequested)
        {
            turn?.SetStatus(ActivityStatusCode.Error);
            turn?.SetTag("voice.outcome", "provider_timeout");
            backendMetricOutcome = "failed";
            throw new VoiceBackendException(504, "provider_timeout", "unknown");
        }
        catch (OperationCanceledException)
        {
            turn?.SetTag("voice.outcome", "cancelled");
            backendMetricOutcome = "cancelled";
            throw;
        }
        finally
        {
            double elapsedMs = backendTimer.Elapsed.TotalMilliseconds;
            if (backendMetricOutcome == "failed")
                turn?.SetStatus(ActivityStatusCode.Error);
            turn?.SetTag("voice.duration_ms", elapsedMs);
            turn?.SetTag("voice.measurement.outcome", backendMetricOutcome);
            RecordBackend(elapsedMs, agentMode, backendMetricOutcome);
        }
    }

    internal static async Task<(double TransferMs, double PlaybackMs)> PlayAsync(
        StackChanClient robot, SpeechAudio audio, string turnId, CancellationToken token,
        Func<bool>? stopRequested = null, uint? expectedBootId = null, uint? expectedStopId = null,
        uint? captureId = null, Action<string>? visualWarning = null,
        VoiceAgentMode agentMode = VoiceAgentMode.Classic)
    {
        AudioRequest accepted;
        double transferMs;
        using (var transfer = Activities.StartActivity("voice.audio_transfer"))
        {
            transfer?.SetTag("voice.agent.mode", AgentModeName(agentMode));
            transfer?.SetTag("voice.turn_id", turnId);
            transfer?.SetTag("voice.audio_bytes", audio.Wav.Length);
            var timer = Stopwatch.StartNew();
            string transferOutcome = "failed";
            try
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    accepted = (await robot.UploadSpeechAsync(audio, token, expectedBootId, expectedStopId, captureId)).Value;
                    transferOutcome = "success";
                }
                catch (RobotException error) when (!error.OutcomeUncertain && error.Code is not ("audio_uncertain" or "stop_detected"))
                {
                    transfer?.SetStatus(ActivityStatusCode.Error);
                    transfer?.SetTag("voice.outcome", "upload_rejected");
                    throw new InvalidOperationException($"Audio upload failed (HTTP {(int?)error.StatusCode}, error {error.Code}). Audio was not retried.");
                }
                transfer?.SetTag("voice.outcome", "accepted");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                transferOutcome = "cancelled";
                throw;
            }
            finally
            {
                transferMs = timer.Elapsed.TotalMilliseconds;
                if (transferOutcome == "failed")
                    transfer?.SetStatus(ActivityStatusCode.Error);
                transfer?.SetTag("voice.duration_ms", transferMs);
                transfer?.SetTag("voice.measurement.outcome", transferOutcome);
                RecordAudioUpload(transferMs, agentMode, transferOutcome);
            }
        }

        return await ObservePlaybackAsync(robot, accepted, transferMs, turnId, token,
            stopRequested, visualWarning, agentMode);
    }

    internal static async Task<VoiceExpressionExecutionResult> ExecuteDeferredExpressionAsync(
        StackChanClient robot, string requestedExpression, string turnId, uint expectedBootId,
        uint expectedStopId, CancellationToken token, Func<bool>? stopRequested = null,
        VoiceAgentMode agentMode = VoiceAgentMode.Classic, Action<string>? write = null)
    {
        using var activity = Activities.StartActivity("voice.expression");
        activity?.SetTag("voice.agent.mode", AgentModeName(agentMode));
        activity?.SetTag("voice.turn_id", turnId);
        activity?.SetTag("voice.expression.observation.source", "firmware_state");
        var timer = Stopwatch.StartNew();
        string finalState = "unknown";
        ExpressionState? accepted = null;
        ExpressionState? lastObserved = null;
        bool writeAccepted = false;
        bool waitingForPriorRestoration = false;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(35));

        try
        {
            if (!RobotExpressionCatalog.TryParseAssistantExpressionId(requestedExpression, out RobotExpression expression))
                return FinishExpression(activity, "rejected", "unsupported", requestedExpression, timer);
            string expressionId = StackChanClient.ExpressionId(expression);
            activity?.SetTag("voice.expression.requested", expressionId);
            CheckExpressionControl(token, stopRequested);

            RobotStatus status = await robot.GetStatusAsync(deadline.Token);
            if (status.BootId != expectedBootId)
                return FinishExpression(activity, "rejected", "boot_changed", expressionId, timer);
            if ((status.StopReceipt?.StopId ?? 0) != expectedStopId)
                return FinishExpression(activity, "stopped", "stop_changed", expressionId, timer);

            ExpressionState current = await robot.GetExpressionAsync(cancellationToken: deadline.Token);
            ObserveExpressionState(activity, current.State, ref finalState);
            activity?.SetTag("voice.expression.restoration_pending", current.RestorationPending);
            if (current.BootId != expectedBootId)
                return FinishExpression(activity, "rejected", "boot_changed", expressionId, timer);
            if (current.State is "queued" or "active" or "canceling")
                return FinishExpression(activity, "rejected", "busy", expressionId, timer);
            if (current.RestorationPending)
            {
                if (current.State == "idle" || current.RequestId == 0)
                    return FinishExpression(activity, "unknown", "restoration_pending", expressionId, timer);
                waitingForPriorRestoration = true;
                current = await WaitForExpressionAsync(robot, current, deadline.Token, activity);
                waitingForPriorRestoration = false;
            }
            if (current.MotionSettlement is "unverified" or "global_stop_active" ||
                current.Cancellation is "escalated_to_stop" or "global_stop_active")
                return FinishExpression(activity, "rejected", "prior_settlement_unconfirmed", expressionId, timer);
            if (!current.Available.Contains(expressionId, StringComparer.Ordinal))
                return FinishExpression(activity, "rejected", "unsupported", expressionId, timer);

            CheckExpressionControl(token, stopRequested);
            write?.Invoke($"Expression starting: {expressionId}.");
            accepted = await robot.ExpressAsync(expression, deadline.Token, expectedBootId, expectedStopId);
            writeAccepted = true;
            lastObserved = accepted;
            write?.Invoke("Expression accepted by firmware.");
            ObserveExpressionState(activity, accepted.State, ref finalState);
            activity?.SetTag("voice.expression.acceptance", "accepted");

            ExpressionState terminal = await WaitForExpressionAsync(robot, accepted, deadline.Token, activity,
                state => lastObserved = state);
            RobotStatus finalStatus = await robot.GetStatusAsync(deadline.Token);
            if (finalStatus.BootId != expectedBootId)
                return FinishExpression(activity, "unknown", "boot_changed", expressionId, timer, writeAccepted);
            if ((finalStatus.StopReceipt?.StopId ?? 0) != expectedStopId)
                return FinishExpression(activity, "stopped", "stop_changed", expressionId, timer, writeAccepted);

            string outcome = terminal.State switch
            {
                "completed" => "completed",
                "canceled" => "cancelled",
                "failed" => "failed",
                _ => "unknown"
            };
            finalState = terminal.State;
            return FinishExpression(activity, outcome, finalState, expressionId, timer, writeAccepted,
                terminal.Error ?? terminal.MotionError);
        }
        catch (OperationCanceledException) when (stopRequested?.Invoke() == true)
        {
            finalState = accepted?.State ?? "not_started";
            return FinishExpression(activity, "stopped", finalState, requestedExpression, timer, writeAccepted);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (waitingForPriorRestoration || lastObserved is { RestorationPending: true, State: "completed" or "canceled" or "failed" })
                return FinishExpression(activity, "unknown", "restoration_pending", requestedExpression, timer, writeAccepted);
            if (accepted is not null)
            {
                finalState = await CancelAndObserveExpressionAsync(robot, accepted, activity) ?? "unknown";
                string outcome = finalState switch
                {
                    "completed" => "completed",
                    "failed" => "failed",
                    "canceled" => "cancelled",
                    _ => "unknown"
                };
                return FinishExpression(activity, outcome, finalState, requestedExpression, timer, writeAccepted);
            }
            return FinishExpression(activity, "cancelled", "not_started", requestedExpression, timer);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            if (waitingForPriorRestoration || lastObserved is { RestorationPending: true, State: "completed" or "canceled" or "failed" })
                return FinishExpression(activity, "unknown", "restoration_pending", requestedExpression, timer, writeAccepted);
            if (accepted is not null)
            {
                finalState = await CancelAndObserveExpressionAsync(robot, accepted, activity) ?? "unknown";
                if (finalState == "completed")
                    return FinishExpression(activity, "completed", finalState, requestedExpression, timer, writeAccepted);
                if (finalState == "failed")
                    return FinishExpression(activity, "failed", finalState, requestedExpression, timer, writeAccepted);
                if (finalState == "unknown")
                    return FinishExpression(activity, "unknown", finalState, requestedExpression, timer, writeAccepted);
            }
            return FinishExpression(activity, "timeout", finalState, requestedExpression, timer, writeAccepted);
        }
        catch (OperationCanceledException)
        {
            if (waitingForPriorRestoration || lastObserved is { RestorationPending: true, State: "completed" or "canceled" or "failed" })
                return FinishExpression(activity, "unknown", "restoration_pending", requestedExpression, timer, writeAccepted);
            if (accepted is not null)
            {
                finalState = await CancelAndObserveExpressionAsync(robot, accepted, activity) ?? "unknown";
                if (finalState == "completed")
                    return FinishExpression(activity, "completed", finalState, requestedExpression, timer, writeAccepted);
                if (finalState == "failed")
                    return FinishExpression(activity, "failed", finalState, requestedExpression, timer, writeAccepted);
            }
            return FinishExpression(activity, "timeout", finalState, requestedExpression, timer, writeAccepted);
        }
        catch (RobotException error) when (waitingForPriorRestoration ||
            lastObserved is { RestorationPending: true, State: "completed" or "canceled" or "failed" })
        {
            return FinishExpression(activity, "unknown", "restoration_pending", requestedExpression, timer,
                writeAccepted, error.Code);
        }
        catch (RobotException error) when (error.Code == "timeout" && accepted is not null)
        {
            finalState = await CancelAndObserveExpressionAsync(robot, accepted, activity) ?? "unknown";
            if (finalState == "completed")
                return FinishExpression(activity, "completed", finalState, requestedExpression, timer, writeAccepted);
            if (finalState == "failed")
                return FinishExpression(activity, "failed", finalState, requestedExpression, timer, writeAccepted);
            return FinishExpression(activity, "timeout", finalState, requestedExpression, timer, writeAccepted);
        }
        catch (RobotException error)
        {
            string outcome = error.Code switch
            {
                "stop_detected" => "stopped",
                _ when accepted is not null || error.OutcomeUncertain => "unknown",
                _ when accepted is null => "rejected",
                _ => "unknown"
            };
            finalState = error.Code switch
            {
                "stop_detected" => "stop_changed",
                "boot_changed" => "boot_changed",
                "expression_uncertain" => "identity_changed",
                _ => accepted?.State ?? "rejected"
            };
            return FinishExpression(activity, outcome, finalState, requestedExpression, timer, writeAccepted, error.Code);
        }
        catch (HttpRequestException)
        {
            if (waitingForPriorRestoration || lastObserved is { RestorationPending: true, State: "completed" or "canceled" or "failed" })
                return FinishExpression(activity, "unknown", "restoration_pending", requestedExpression, timer, writeAccepted);
            string outcome = accepted is null ? "failed" : "unknown";
            finalState = accepted?.State ?? "unavailable";
            return FinishExpression(activity, outcome, finalState, requestedExpression, timer, writeAccepted);
        }
        finally
        {
            if (activity?.GetTagItem("voice.expression.outcome") is null)
            {
                activity?.SetStatus(ActivityStatusCode.Error);
                activity?.SetTag("voice.expression.outcome", "failed");
            }
            activity?.SetTag("voice.duration_ms", timer.Elapsed.TotalMilliseconds);
        }
    }

    private static async Task<ExpressionState> WaitForExpressionAsync(StackChanClient robot,
        ExpressionState accepted, CancellationToken token, Activity? activity,
        Action<ExpressionState>? observed = null)
    {
        string lastState = accepted.State;
        while (true)
        {
            ExpressionState current = await robot.GetExpressionAsync(accepted, token);
            observed?.Invoke(current);
            activity?.SetTag("voice.expression.restoration_pending", current.RestorationPending);
            if (current.State != lastState)
            {
                activity?.AddEvent(new ActivityEvent("voice.expression.lifecycle",
                    tags: new ActivityTagsCollection { { "voice.expression.state", current.State } }));
                lastState = current.State;
            }
            activity?.SetTag("voice.expression.state", current.State);
            if (current.State is "completed" or "canceled" or "failed" && !current.RestorationPending)
                return current;
            await Task.Delay(TimeSpan.FromMilliseconds(100), token);
        }
    }

    private static async Task<string?> CancelAndObserveExpressionAsync(StackChanClient robot,
        ExpressionState accepted, Activity? activity)
    {
        using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await robot.CancelExpressionAsync(accepted, cleanup.Token);
            ExpressionState terminal = await WaitForExpressionAsync(robot, accepted, cleanup.Token, activity);
            activity?.SetTag("voice.expression.cancellation", "settled");
            return terminal.State;
        }
        catch (Exception error) when (error is RobotException or HttpRequestException or OperationCanceledException)
        {
            activity?.SetTag("voice.expression.cancellation", "unconfirmed");
            return null;
        }
    }

    private static void CheckExpressionControl(CancellationToken token, Func<bool>? stopRequested)
    {
        if (stopRequested?.Invoke() == true)
            throw new OperationCanceledException(token);
        token.ThrowIfCancellationRequested();
    }

    private static void ObserveExpressionState(Activity? activity, string state, ref string lastState)
    {
        if (state == lastState) return;
        activity?.AddEvent(new ActivityEvent("voice.expression.lifecycle",
            tags: new ActivityTagsCollection { { "voice.expression.state", state } }));
        lastState = state;
        activity?.SetTag("voice.expression.state", state);
    }

    private static VoiceExpressionExecutionResult FinishExpression(Activity? activity, string outcome,
        string state, string? expressionId, Stopwatch timer, bool accepted = false, string? reason = null)
    {
        if (expressionId is not null &&
            RobotExpressionCatalog.TryParseAssistantExpressionId(expressionId, out RobotExpression expression))
            activity?.SetTag("voice.expression.requested", StackChanClient.ExpressionId(expression));
        activity?.SetTag("voice.expression.outcome", outcome);
        activity?.SetTag("voice.expression.state", state);
        if (outcome is "failed" or "unknown" or "timeout")
            activity?.SetStatus(ActivityStatusCode.Error);
        activity?.SetTag("voice.measurement.outcome", outcome);
        return new VoiceExpressionExecutionResult(outcome, state, accepted, reason);
    }

    private static async Task<(double TransferMs, double PlaybackMs)> ObservePlaybackAsync(
        StackChanClient robot, AudioRequest accepted, double transferMs, string turnId,
        CancellationToken token, Func<bool>? stopRequested, Action<string>? visualWarning,
        VoiceAgentMode agentMode)
    {
        if (accepted.InteractionWarning is "interaction_visual_expired" or "interaction_visual_unavailable")
            visualWarning?.Invoke(accepted.InteractionWarning);
        using var playback = Activities.StartActivity("voice.playback");
        playback?.SetTag("voice.agent.mode", AgentModeName(agentMode));
        playback?.SetTag("voice.turn_id", turnId);
        var playbackTimer = Stopwatch.StartNew();
        bool settled = false;
        bool settlementUncertain = false;
        string playbackMetricOutcome = "failed";
        try
        {
            var final = await robot.WaitForAudioAsync(accepted, TimeSpan.FromSeconds(35), cancellationToken: token);
            settled = true;
            playback?.SetTag("voice.outcome", final.State);
            playback?.SetTag("voice.observation.source", "firmware_state");
            playbackMetricOutcome = final.State switch
            {
                "completed" => "success",
                "canceled" => "cancelled",
                _ => "failed"
            };
            if (final.State != "completed")
            {
                playback?.SetStatus(ActivityStatusCode.Error);
                throw new SpeechPlaybackException(final.State);
            }
            playbackMetricOutcome = "success";
            return (transferMs, playbackTimer.Elapsed.TotalMilliseconds);
        }
        finally
        {
            try
            {
                if (!settled)
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    try
                    {
                        if (stopRequested?.Invoke() != true)
                            await robot.CancelSpeechAsync(accepted, cleanup.Token);
                        var final = await robot.WaitForAudioAsync(accepted, TimeSpan.FromSeconds(5), cancellationToken: cleanup.Token);
                        playback?.SetTag("voice.outcome", final.State);
                        playback?.SetTag("voice.cancellation_settled", true);
                        playbackMetricOutcome = final.State switch
                        {
                            "completed" => "success",
                            "canceled" => "cancelled",
                            _ => "failed"
                        };
                    }
                    catch (Exception)
                    {
                        settlementUncertain = true;
                        playback?.SetStatus(ActivityStatusCode.Error);
                        playback?.SetTag("voice.outcome", "cancellation_uncertain");
                        throw new RobotException("Audio cancellation/STOP settlement is unconfirmed; no new audio operation is safe.",
                            code: "audio_uncertain", outcomeUncertain: true);
                    }
                }
            }
            finally
            {
                if (!settled && token.IsCancellationRequested && !settlementUncertain)
                    playbackMetricOutcome = "cancelled";
                double elapsedMs = playbackTimer.Elapsed.TotalMilliseconds;
                playback?.SetTag("voice.duration_ms", elapsedMs);
                playback?.SetTag("voice.measurement.outcome", playbackMetricOutcome);
                RecordPlaybackObservation(elapsedMs, agentMode, playbackMetricOutcome);
            }
        }
    }

    private static async Task<byte[]> ReadBoundedAsync(HttpContent content, int maximum, CancellationToken token)
    {
        await using var stream = await content.ReadAsStreamAsync(token);
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[8192];
        int count;
        while ((count = await stream.ReadAsync(chunk, token)) != 0)
        {
            if (buffer.Length + count > maximum) throw new JsonException("Voice response is too large.");
            buffer.Write(chunk, 0, count);
        }
        return buffer.ToArray();
    }
}
