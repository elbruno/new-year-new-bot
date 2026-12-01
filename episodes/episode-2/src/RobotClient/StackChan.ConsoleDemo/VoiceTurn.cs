// Goal: Bridge one operator-initiated robot capture to the selected voice agent.
// Responsibilities: Submit captures with mode-specific deadlines, parse safe failures, and settle speaker cancellation.
// How it works: A mode header preserves the audio contract while bounded requests prevent invalid uploads and replay.
using System.Net.Http.Json;
using System.Text.Json;
using StackChan.RobotClient;
using System.Diagnostics;

internal sealed record VoiceTurnResponse(string TurnId, string Provider, bool AudioReceived,
    string Transcript, string Response, double? TranscriptionMs = null, double? AgentMs = null,
    double? TotalMs = null, SpeechAudio? Audio = null, double? SynthesisMs = null,
    string SpeechStatus = "not_configured", SpeechFailure? SpeechError = null);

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
    internal const int ClassicBackendTimeoutSeconds = 35;
    internal const int ConnectedBackendGraceSeconds = 5;
    internal const int MaximumConnectedServerTimeoutSeconds = 45;
    internal static readonly ActivitySource Activities = new(ActivitySourceName);

    internal static TimeSpan BackendTimeout(VoiceAgentMode agentMode, int connectedTimeoutSeconds)
    {
        if (agentMode == VoiceAgentMode.Classic)
            return TimeSpan.FromSeconds(ClassicBackendTimeoutSeconds);
        if (agentMode != VoiceAgentMode.Connected ||
            connectedTimeoutSeconds is < 1 or > MaximumConnectedServerTimeoutSeconds)
            throw new ArgumentOutOfRangeException(nameof(connectedTimeoutSeconds),
                $"Connected server timeout must be from 1 to {MaximumConnectedServerTimeoutSeconds} seconds.");
        return TimeSpan.FromSeconds(connectedTimeoutSeconds + ConnectedBackendGraceSeconds);
    }

    internal static async Task<VoiceTurnResponse?> RunAsync(
        Func<CancellationToken, Task<MicrophoneCaptureReceipt>> waitForCapture,
        Func<MicrophoneCaptureReceipt, CancellationToken, Task<MicrophonePcm>> download,
        HttpClient backend, CancellationToken token, VoiceAgentMode agentMode = VoiceAgentMode.Classic,
        int connectedTimeoutSeconds = MaximumConnectedServerTimeoutSeconds)
    {
        MicrophoneCaptureReceipt capture = await waitForCapture(token);
        if (capture.State != "completed" || capture.SpeechDetected == false || capture.DownloadAvailable == false)
            return null;

        token.ThrowIfCancellationRequested();
        MicrophonePcm pcm = await download(capture, token);
        token.ThrowIfCancellationRequested();
        using var turn = Activities.StartActivity("voice.backend");
        byte[] wav = MicrophoneWav.Encode(pcm.Data);
        using var content = new ByteArrayContent(wav);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("audio/wav");
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/conversation") { Content = content };
        request.Headers.TryAddWithoutValidation("X-StackChan-Agent-Mode", agentMode.ToString());
        using var requestDeadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        requestDeadline.CancelAfter(BackendTimeout(agentMode, connectedTimeoutSeconds));
        try
        {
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
            if (result.Audio is not null && (result.SpeechStatus != "generated" || !SpeechWav.IsValid(result.Audio) ||
                result.Provider != "Microsoft Foundry"))
            {
                string code = SpeechWav.ValidationError(result.Audio) ?? "invalid_speech_audio";
                result = result with
                {
                    Audio = null,
                    SpeechStatus = "failed",
                    SpeechError = new(code, "synthesis", 502, VoiceErrors.Explain(code))
                };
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
            if (result.SpeechStatus == "failed") turn?.SetStatus(ActivityStatusCode.Error);
            return result;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            turn?.SetTag("voice.outcome", "cancelled");
            throw;
        }
        catch (OperationCanceledException) when (requestDeadline.IsCancellationRequested)
        {
            turn?.SetStatus(ActivityStatusCode.Error);
            turn?.SetTag("voice.outcome", "provider_timeout");
            throw new VoiceBackendException(504, "provider_timeout", "unknown");
        }
        catch (OperationCanceledException)
        {
            turn?.SetTag("voice.outcome", "cancelled");
            throw;
        }
    }

    internal static async Task<(double TransferMs, double PlaybackMs)> PlayAsync(
        StackChanClient robot, SpeechAudio audio, string turnId, CancellationToken token,
        Func<bool>? stopRequested = null, uint? expectedBootId = null, uint? expectedStopId = null,
        uint? captureId = null, Action<string>? visualWarning = null)
    {
        AudioRequest accepted;
        double transferMs;
        using (var transfer = Activities.StartActivity("voice.audio_transfer"))
        {
            transfer?.SetTag("voice.turn_id", turnId);
            transfer?.SetTag("voice.audio_bytes", audio.Wav.Length);
            var timer = Stopwatch.StartNew();
            token.ThrowIfCancellationRequested();
            try { accepted = (await robot.UploadSpeechAsync(audio, token, expectedBootId, expectedStopId, captureId)).Value; }
            catch (RobotException error) when (!error.OutcomeUncertain && error.Code is not ("audio_uncertain" or "stop_detected"))
            {
                transfer?.SetStatus(ActivityStatusCode.Error);
                transfer?.SetTag("voice.outcome", "upload_rejected");
                throw new InvalidOperationException($"Audio upload failed (HTTP {(int?)error.StatusCode}, error {error.Code}). Audio was not retried.");
            }
            transferMs = timer.Elapsed.TotalMilliseconds;
            transfer?.SetTag("voice.outcome", "accepted");
        }
        if (accepted.InteractionWarning is "interaction_visual_expired" or "interaction_visual_unavailable")
            visualWarning?.Invoke(accepted.InteractionWarning);
        using var playback = Activities.StartActivity("voice.playback");
        playback?.SetTag("voice.turn_id", turnId);
        var playbackTimer = Stopwatch.StartNew();
        bool settled = false;
        try
        {
            var final = await robot.WaitForAudioAsync(accepted, TimeSpan.FromSeconds(35), cancellationToken: token);
            settled = true;
            playback?.SetTag("voice.outcome", final.State);
            if (final.State != "completed")
            {
                playback?.SetStatus(ActivityStatusCode.Error);
                throw new SpeechPlaybackException(final.State);
            }
            return (transferMs, playbackTimer.Elapsed.TotalMilliseconds);
        }
        finally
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
                }
                catch (Exception)
                {
                    playback?.SetStatus(ActivityStatusCode.Error);
                    playback?.SetTag("voice.outcome", "cancellation_uncertain");
                    throw new RobotException("Audio cancellation/STOP settlement is unconfirmed; no new audio operation is safe.",
                        code: "audio_uncertain", outcomeUncertain: true);
                }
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
