// Goal: Provide bounded voice conversation and text-to-speech endpoints.
// Responsibilities: Validate audio and text requests, enforce deadlines, and measure speech processing.
// How it works: Conversation turns retain Classic defaults; notification speech reuses the configured synthesizer without playback.
using System.Buffers.Binary;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Configuration;
using StackChan.RobotClient;

namespace StackChan.RobotHub;

public sealed record VoiceTurnResponse(string TurnId, string Provider, bool AudioReceived,
    string Transcript, string Response, double? TranscriptionMs = null, double? AgentMs = null,
    double? TotalMs = null, SpeechAudio? Audio = null, double? SynthesisMs = null,
    string SpeechStatus = "not_configured", SpeechFailure? SpeechError = null)
{
    public string? RequestedExpression { get; init; }
}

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
        if (agentMode == VoiceAgentMode.Mcp)
            throw new VoiceProviderException("mcp_agent_requires_foundry", StatusCodes.Status503ServiceUnavailable);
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
    internal const int MaximumConversationTimeoutSeconds = 300;
    internal static readonly ActivitySource Activities = new(ActivitySourceName);
    private static readonly Meter Telemetry = new(ActivitySourceName);
    private static readonly Histogram<double> BackendProcessingDuration =
        Telemetry.CreateHistogram<double>("voice.backend.processing.duration", "ms");
    private static readonly JsonSerializerOptions SpeechRequestJson = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        PropertyNameCaseInsensitive = false,
        MaxDepth = 3
    };

    private sealed record SpeechSynthesisRequest([property: JsonRequired] string? Text);

    private static bool IsLoopbackHost(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
        (IPAddress.TryParse(host, out IPAddress? address) && IPAddress.IsLoopback(address));

    private static int ReadTimeoutSeconds(IConfiguration configuration, string key, int defaultSeconds)
    {
        string? value = configuration[key];
        if (value is null) return defaultSeconds;
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int seconds) &&
            seconds is >= 1 and <= MaximumConversationTimeoutSeconds)
            return seconds;
        throw new InvalidOperationException(
            $"{key} must be an integer from 1 to {MaximumConversationTimeoutSeconds}.");
    }

    internal static int ReadClassicTimeoutSeconds(IConfiguration configuration) =>
        ReadTimeoutSeconds(configuration, "Voice:ClassicTimeoutSeconds", ClassicTimeoutSeconds);

    internal static int ReadConnectedTimeoutSeconds(IConfiguration configuration) =>
        ReadTimeoutSeconds(configuration, "Voice:ConnectedTimeoutSeconds", DefaultConnectedTimeoutSeconds);

    internal static TimeSpan RequestTimeout(VoiceAgentMode agentMode, IConfiguration configuration) =>
        agentMode switch
        {
            VoiceAgentMode.Classic => TimeSpan.FromSeconds(ReadClassicTimeoutSeconds(configuration)),
            VoiceAgentMode.Connected or VoiceAgentMode.Mcp =>
                TimeSpan.FromSeconds(ReadConnectedTimeoutSeconds(configuration)),
            _ => throw new ArgumentOutOfRangeException(nameof(agentMode))
        };

    public static void MapVoiceConversation(this WebApplication app)
    {
        app.MapPost("/api/conversation", HandleAsync);
        app.MapPost("/api/speech/synthesize", SynthesizeSpeechAsync);
    }

    private static async Task<IResult> SynthesizeSpeechAsync(HttpContext context,
        IServiceProvider services)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!IsLoopbackHost(context.Request.Host.Host) ||
            context.Connection.RemoteIpAddress is not { } remote || !IPAddress.IsLoopback(remote) ||
            context.Request.Headers["X-StackChan-Speech-Control"] != "1")
            return Results.Problem(statusCode: StatusCodes.Status403Forbidden,
                title: "local_speech_request_only");
        if (!context.Request.HasJsonContentType() ||
            context.Request.ContentLength is <= 0 or > 1024)
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest,
                title: "invalid_speech_request");

        byte[] body = new byte[1025];
        int bodyLength = 0;
        while (bodyLength < body.Length)
        {
            int read = await context.Request.Body.ReadAsync(
                body.AsMemory(bodyLength, body.Length - bodyLength), context.RequestAborted);
            if (read == 0) break;
            bodyLength += read;
        }
        if (bodyLength is 0 or > 1024)
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest,
                title: "invalid_speech_request");

        SpeechSynthesisRequest? request;
        try
        {
            request = JsonSerializer.Deserialize<SpeechSynthesisRequest>(
                body.AsSpan(0, bodyLength), SpeechRequestJson);
        }
        catch (JsonException)
        {
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest,
                title: "invalid_speech_request");
        }
        if (request?.Text is not { Length: > 0 and <= 240 } text ||
            text.Any(character => char.IsControl(character) && character is not ('\r' or '\n' or '\t')))
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest,
                title: "invalid_speech_text");
        if (services.GetService<IVoiceSynthesizer>() is not { } synthesizer)
            return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "speech_synthesis_unavailable");

        using var activity = Activities.StartActivity("voice.notification.synthesis");
        activity?.SetTag("voice.operation", "text_to_speech");
        activity?.SetTag("voice.input_text.length", text.Length);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            SpeechAudio audio = await synthesizer.SynthesizeAsync(text, deadline.Token)
                .WaitAsync(deadline.Token);
            string? validation = SpeechWav.ValidationError(audio);
            if (validation is not null)
            {
                activity?.SetTag("voice.outcome", validation);
                return Results.Problem(statusCode: StatusCodes.Status502BadGateway,
                    title: "invalid_speech_audio");
            }
            activity?.SetTag("voice.speech_status", "generated");
            activity?.SetTag("voice.output_audio.bytes", audio.Wav.Length);
            return Results.File(audio.Wav, "audio/wav");
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            bool requestCancelled = context.RequestAborted.IsCancellationRequested;
            activity?.SetTag("voice.outcome", requestCancelled ? "cancelled" : "timeout");
            return Results.Problem(
                statusCode: requestCancelled ? 499 : StatusCodes.Status504GatewayTimeout,
                title: requestCancelled ? "speech_synthesis_cancelled" : "speech_synthesis_timeout");
        }
        catch (VoiceProviderException exception)
        {
            activity?.SetTag("voice.outcome", exception.Code);
            return Results.Problem(statusCode: exception.StatusCode, title: exception.Code);
        }
    }

    private static async Task<IResult> HandleAsync(HttpContext context, IVoiceConversationProvider provider,
        IConfiguration configuration)
    {
        context.Response.Headers.CacheControl = "no-store";
        using var activity = Activities.StartActivity("voice.turn");
        var timer = Stopwatch.StartNew();
        VoiceAgentMode agentMode = VoiceAgentMode.Classic;
        string measurementOutcome = "failed";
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
            activity?.SetTag("voice.agent.mode", AgentModeName(agentMode));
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
            measurementOutcome = response.SpeechStatus == "failed" ? "failed" : "success";
            activity?.SetTag("voice.total_ms", timer.Elapsed.TotalMilliseconds);
            return Results.Ok(response with { TotalMs = timer.Elapsed.TotalMilliseconds });
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            measurementOutcome = context.RequestAborted.IsCancellationRequested ? "cancelled" : "failed";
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
            measurementOutcome = "failed";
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
            measurementOutcome = "failed";
            activity?.SetStatus(ActivityStatusCode.Error);
            activity?.SetTag("voice.outcome", "provider_error");
            return Results.Json(new
            {
                error = "provider_error",
                stage = "unknown",
                message = VoiceErrors.Explain("provider_error")
            }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }
        finally
        {
            double elapsedMs = timer.Elapsed.TotalMilliseconds;
            activity?.SetTag("voice.duration_ms", elapsedMs);
            activity?.SetTag("voice.measurement.outcome", measurementOutcome);
            BackendProcessingDuration.Record(elapsedMs,
            [
                new("voice.agent.mode", AgentModeName(agentMode)),
                new("voice.outcome", measurementOutcome)
            ]);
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

    private static string AgentModeName(VoiceAgentMode mode) => mode switch
    {
        VoiceAgentMode.Classic => "classic",
        VoiceAgentMode.Connected => "connected",
        VoiceAgentMode.Mcp => "mcp",
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };
}
