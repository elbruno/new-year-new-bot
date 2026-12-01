// Goal: Provide a bounded voice conversation endpoint with backward-compatible agent selection.
// Responsibilities: Validate WAV input and mode, enforce mode-specific deadlines and size limits, and invoke one provider.
// How it works: Missing mode means Classic; each in-memory turn returns a typed response without storing audio.
using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Configuration;
using StackChan.RobotClient;

namespace StackChan.RobotHub;

public sealed record VoiceTurnResponse(string TurnId, string Provider, bool AudioReceived,
    string Transcript, string Response, double? TranscriptionMs = null, double? AgentMs = null,
    double? TotalMs = null, SpeechAudio? Audio = null, double? SynthesisMs = null,
    string SpeechStatus = "not_configured", SpeechFailure? SpeechError = null);

public interface IVoiceConversationProvider
{
    Task<VoiceTurnResponse> RespondAsync(ReadOnlyMemory<byte> wav, string turnId,
        CancellationToken cancellationToken, VoiceAgentMode agentMode = VoiceAgentMode.Classic);
}

public sealed class MockVoiceConversationProvider : IVoiceConversationProvider
{
    public Task<VoiceTurnResponse> RespondAsync(ReadOnlyMemory<byte> wav, string turnId,
        CancellationToken cancellationToken, VoiceAgentMode agentMode = VoiceAgentMode.Classic)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (agentMode == VoiceAgentMode.Connected)
            throw new VoiceProviderException("connected_agent_requires_foundry", StatusCodes.Status503ServiceUnavailable);
        return Task.FromResult(new VoiceTurnResponse(turnId, "Mock (simulated)", true,
            "simulated transcript", "simulated robot response"));
    }
}

public static class VoiceConversation
{
    public const int MaximumWavBytes = 480044;
    public const string ActivitySourceName = "StackChan.Voice";
    internal const int ClassicTimeoutSeconds = 30;
    internal const int DefaultConnectedTimeoutSeconds = 45;
    internal const int MaximumConnectedTimeoutSeconds = 45;
    internal static readonly ActivitySource Activities = new(ActivitySourceName);

    internal static int ReadConnectedTimeoutSeconds(IConfiguration configuration)
    {
        string? value = configuration["Voice:ConnectedTimeoutSeconds"];
        if (value is null) return DefaultConnectedTimeoutSeconds;
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int seconds) &&
            seconds is >= 1 and <= MaximumConnectedTimeoutSeconds)
            return seconds;
        throw new InvalidOperationException(
            $"Voice:ConnectedTimeoutSeconds must be an integer from 1 to {MaximumConnectedTimeoutSeconds}.");
    }

    internal static TimeSpan RequestTimeout(VoiceAgentMode agentMode, IConfiguration configuration) =>
        TimeSpan.FromSeconds(agentMode == VoiceAgentMode.Connected
            ? ReadConnectedTimeoutSeconds(configuration)
            : ClassicTimeoutSeconds);

    public static void MapVoiceConversation(this WebApplication app)
    {
        app.MapPost("/api/conversation", HandleAsync);
    }

    private static async Task<IResult> HandleAsync(HttpContext context, IVoiceConversationProvider provider,
        IConfiguration configuration)
    {
        context.Response.Headers.CacheControl = "no-store";
        using var activity = Activities.StartActivity("voice.turn");
        var timer = Stopwatch.StartNew();
        VoiceAgentMode agentMode = VoiceAgentMode.Classic;
        var agentModeHeaders = context.Request.Headers["X-StackChan-Agent-Mode"];
        bool invalidAgentMode = agentModeHeaders.Count > 1 ||
            (agentModeHeaders.Count == 1 &&
             (!Enum.TryParse(agentModeHeaders.ToString(), ignoreCase: true, out agentMode) ||
              !Enum.IsDefined(agentMode)));
        if (invalidAgentMode) agentMode = VoiceAgentMode.Classic;

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        deadline.CancelAfter(RequestTimeout(agentMode, configuration));
        try
        {
            if (!string.Equals(context.Request.ContentType, "audio/wav", StringComparison.OrdinalIgnoreCase))
                return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
            if (context.Request.ContentLength > MaximumWavBytes)
                return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);

            byte[] data = new byte[MaximumWavBytes + 1];
            int length = 0;
            while (length < data.Length)
            {
                int read = await context.Request.Body.ReadAsync(data.AsMemory(length), deadline.Token);
                if (read == 0) break;
                length += read;
            }
            if (length > MaximumWavBytes)
                return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            if (!IsValidWav(data.AsSpan(0, length)))
                return Results.BadRequest(new { error = "invalid_audio" });
            if (invalidAgentMode)
                return Results.BadRequest(new { error = "invalid_agent_mode" });

            string turnId = Guid.NewGuid().ToString("N");
            activity?.SetTag("voice.turn_id", turnId);
            activity?.SetTag("voice.agent.mode", agentMode == VoiceAgentMode.Connected ? "connected" : "classic");
            activity?.SetTag("voice.audio_bytes", length);
            activity?.SetTag("voice.audio_duration_ms", (length - 44) / 32.0);
            activity?.SetTag("voice.input_audio.bytes", length);
            activity?.SetTag("voice.input_audio.duration_ms", (length - 44) / 32.0);
            VoiceTurnResponse response = await provider.RespondAsync(
                    data.AsMemory(0, length), turnId, deadline.Token, agentMode)
                .WaitAsync(deadline.Token);
            activity?.SetTag("voice.provider", response.Provider);
            activity?.SetTag("voice.speech_status", response.SpeechStatus);
            activity?.SetTag("voice.outcome", response.SpeechError?.Code ?? "completed");
            if (response.SpeechStatus == "failed") activity?.SetStatus(ActivityStatusCode.Error);
            activity?.SetTag("voice.total_ms", timer.Elapsed.TotalMilliseconds);
            return Results.Ok(response with { TotalMs = timer.Elapsed.TotalMilliseconds });
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            activity?.SetTag("voice.outcome", context.RequestAborted.IsCancellationRequested ? "cancelled" : "timeout");
            return Results.Json(new
            {
                error = "provider_timeout",
                stage = "unknown",
                message = VoiceErrors.Explain("provider_timeout")
            },
                statusCode: context.RequestAborted.IsCancellationRequested ? 499 : StatusCodes.Status504GatewayTimeout);
        }
        catch (VoiceProviderException error)
        {
            activity?.SetStatus(ActivityStatusCode.Error);
            activity?.SetTag("voice.outcome", error.Code);
            return Results.Json(new
            {
                error = error.Code,
                stage = error.Stage,
                transcript = error.Transcript,
                message = VoiceErrors.Explain(error.Code)
            }, statusCode: error.StatusCode);
        }
        catch (Exception)
        {
            activity?.SetStatus(ActivityStatusCode.Error);
            activity?.SetTag("voice.outcome", "provider_error");
            return Results.Json(new
            {
                error = "provider_error",
                stage = "unknown",
                message = VoiceErrors.Explain("provider_error")
            }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    private static bool IsValidWav(ReadOnlySpan<byte> wav)
    {
        if (wav.Length < 46 || (wav.Length & 1) != 0) return false;
        return wav[..4].SequenceEqual("RIFF"u8) &&
            BinaryPrimitives.ReadUInt32LittleEndian(wav[4..]) == wav.Length - 8 &&
            wav.Slice(8, 8).SequenceEqual("WAVEfmt "u8) &&
            BinaryPrimitives.ReadUInt32LittleEndian(wav[16..]) == 16 &&
            BinaryPrimitives.ReadUInt16LittleEndian(wav[20..]) == 1 &&
            BinaryPrimitives.ReadUInt16LittleEndian(wav[22..]) == 1 &&
            BinaryPrimitives.ReadUInt32LittleEndian(wav[24..]) == 16000 &&
            BinaryPrimitives.ReadUInt32LittleEndian(wav[28..]) == 32000 &&
            BinaryPrimitives.ReadUInt16LittleEndian(wav[32..]) == 2 &&
            BinaryPrimitives.ReadUInt16LittleEndian(wav[34..]) == 16 &&
            wav.Slice(36, 4).SequenceEqual("data"u8) &&
            BinaryPrimitives.ReadUInt32LittleEndian(wav[40..]) == wav.Length - 44;
    }
}
