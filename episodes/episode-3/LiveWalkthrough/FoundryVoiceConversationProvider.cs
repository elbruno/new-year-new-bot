// Goal: Turn one bounded audio recording into a selected Foundry-backed conversation.
// Responsibilities: Select Classic, Connected, or MCP before STT, carry one deferred Classic expression,
// record version resolution, then share agent and TTS diagnostics.
// How it works: Stateless injected clients preserve cancellation and successful text when synthesis fails.
using System.Diagnostics;
using StackChan.RobotClient;

namespace StackChan.RobotHub;

public interface IVoiceTranscriber
{
    Task<string> TranscribeAsync(ReadOnlyMemory<byte> wav, CancellationToken cancellationToken);
}

public interface IVoiceAgent
{
    Task<string> RespondAsync(string transcript, CancellationToken cancellationToken);
}

internal sealed record VoiceAgentReply(string Text, string? RequestedExpressionId);

internal interface IVoiceAgentWithTools : IVoiceAgent
{
    Task<VoiceAgentReply> RespondWithToolsAsync(string transcript, CancellationToken cancellationToken);
}

public interface IConnectedVoiceAgent : IVoiceAgent { }
public interface IDottyMcpVoiceAgent : IVoiceAgent { }

public interface IVoiceSynthesizer
{
    Task<SpeechAudio> SynthesizeAsync(string text, CancellationToken cancellationToken);
}

public sealed class VoiceProviderException(string code, int statusCode, string stage = "unknown",
    string? transcript = null) : Exception(VoiceErrors.SafeCode(code))
{
    public string Code { get; } = VoiceErrors.SafeCode(code);
    public int StatusCode { get; } = statusCode;
    public string Stage { get; } = stage;
    public string? Transcript { get; } = transcript;
}

public sealed class FoundryVoiceConversationProvider(
    IVoiceTranscriber transcriber, IVoiceAgent agent, IConfiguration configuration,
    IVoiceSynthesizer? synthesizer = null, ILogger<FoundryVoiceConversationProvider>? logger = null,
    IConnectedVoiceAgent? connectedAgent = null, IDottyMcpVoiceAgent? mcpAgent = null) : IVoiceConversationProvider
{
    public async Task<VoiceTurnResponse> RespondAsync(ReadOnlyMemory<byte> wav, string turnId,
        CancellationToken cancellationToken, VoiceAgentMode agentMode = VoiceAgentMode.Classic)
    {
        Activity.Current?.SetTag("voice.provider", "foundry");
        IVoiceAgent selectedAgent = agent;
        FoundryAgentReferenceSelection? agentSelection = null;
        if (agentMode == VoiceAgentMode.Connected)
        {
            if (connectedAgent is null)
                throw new VoiceProviderException("connected_agent_not_configured", StatusCodes.Status503ServiceUnavailable);
            agentSelection = FoundryVoiceSettings.RequireAgentReference(configuration);
            selectedAgent = connectedAgent;
        }
        else if (agentMode == VoiceAgentMode.Mcp)
        {
            if (mcpAgent is null)
                throw new VoiceProviderException("mcp_agent_not_configured", StatusCodes.Status503ServiceUnavailable);
            selectedAgent = mcpAgent;
        }
        Activity.Current?.SetTag("voice.agent.mode", AgentModeName(agentMode));
        Activity.Current?.SetTag("voice.agent.name", agentMode == VoiceAgentMode.Connected
            ? configuration["Voice:Foundry:AgentName"] : "Dotty");
        SetAgentVersionTelemetry(Activity.Current, agentSelection);
        string transcript;
        double transcriptionMs;
        using (var activity = VoiceConversation.Activities.StartActivity("voice.transcription"))
        {
            activity?.SetTag("voice.deployment", FoundryVoiceSettings.SafeDeployment(
                configuration["Voice:Foundry:TranscriptionDeployment"]));
            var timer = Stopwatch.StartNew();
            try
            {
                transcript = await transcriber.TranscribeAsync(wav, cancellationToken);
                transcriptionMs = timer.Elapsed.TotalMilliseconds;
                activity?.SetTag("voice.duration_ms", transcriptionMs);
                if (string.IsNullOrWhiteSpace(transcript))
                    throw new VoiceProviderException("empty_transcription", StatusCodes.Status422UnprocessableEntity);
                activity?.SetTag("voice.outcome", "completed");
            }
            catch (VoiceProviderException error)
            {
                activity?.SetStatus(ActivityStatusCode.Error);
                activity?.SetTag("voice.outcome", error.Code);
                throw new VoiceProviderException(error.Code, error.StatusCode, "transcription");
            }
            catch (OperationCanceledException)
            {
                activity?.SetTag("voice.outcome", "cancelled");
                activity?.SetStatus(ActivityStatusCode.Error);
                throw;
            }
            catch
            {
                activity?.SetTag("voice.outcome", "provider_error");
                activity?.SetStatus(ActivityStatusCode.Error);
                throw new VoiceProviderException("provider_error", 503, "transcription");
            }
        }

        string response;
        string? requestedExpression = null;
        double agentMs;
        using (var activity = VoiceConversation.Activities.StartActivity("voice.agent"))
        {
            activity?.SetTag("voice.agent.mode", AgentModeName(agentMode));
            activity?.SetTag("voice.agent.name", agentMode == VoiceAgentMode.Connected
                ? configuration["Voice:Foundry:AgentName"] : "Dotty");
            SetAgentVersionTelemetry(activity, agentSelection);
            activity?.SetTag("voice.deployment", FoundryVoiceSettings.SafeDeployment(
                agentMode == VoiceAgentMode.Connected ? null : configuration["Voice:Foundry:ChatDeployment"]));
            var timer = Stopwatch.StartNew();
            try
            {
                if (agentMode == VoiceAgentMode.Classic && selectedAgent is IVoiceAgentWithTools toolAgent)
                {
                    VoiceAgentReply reply = await toolAgent.RespondWithToolsAsync(transcript, cancellationToken);
                    response = reply.Text;
                    requestedExpression = reply.RequestedExpressionId;
                    if (requestedExpression is not null)
                        activity?.SetTag("voice.expression.requested", requestedExpression);
                }
                else
                {
                    response = await selectedAgent.RespondAsync(transcript, cancellationToken);
                }
                agentMs = timer.Elapsed.TotalMilliseconds;
                activity?.SetTag("voice.duration_ms", agentMs);
                if (string.IsNullOrWhiteSpace(response))
                    throw new VoiceProviderException("empty_agent_response", StatusCodes.Status502BadGateway);
                activity?.SetTag("voice.outcome", "completed");
                if (agentSelection?.ResolutionStrategy == "exact")
                    activity?.SetTag("voice.agent.resolved_version", agentSelection.RequestedVersion);
            }
            catch (VoiceProviderException error)
            {
                activity?.SetStatus(ActivityStatusCode.Error);
                activity?.SetTag("voice.outcome", error.Code);
                throw new VoiceProviderException(error.Code, error.StatusCode, "agent", transcript);
            }
            catch (OperationCanceledException)
            {
                activity?.SetTag("voice.outcome", "cancelled");
                activity?.SetStatus(ActivityStatusCode.Error);
                throw;
            }
            catch
            {
                activity?.SetTag("voice.outcome", "provider_error");
                activity?.SetStatus(ActivityStatusCode.Error);
                throw new VoiceProviderException("provider_error", 503, "agent", transcript);
            }
        }
        var result = new VoiceTurnResponse(turnId, "Microsoft Foundry", true, transcript, response,
            transcriptionMs, agentMs) { RequestedExpression = requestedExpression };
        if (string.IsNullOrWhiteSpace(configuration["Voice:Foundry:TtsDeployment"])) return result;
        using var synthesis = VoiceConversation.Activities.StartActivity("voice.synthesis");
        synthesis?.SetTag("voice.operation", "text_to_speech");
        synthesis?.SetTag("gen_ai.provider.name", "azure.ai.openai");
        synthesis?.SetTag("gen_ai.request.model", FoundryVoiceSettings.SafeDeployment(configuration["Voice:Foundry:TtsDeployment"]));
        var synthesisTimer = Stopwatch.StartNew();
        try
        {
            if (synthesizer is null) throw new VoiceProviderException("tts_configuration_error", 503);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(20));
            SpeechAudio audio;
            try { audio = await synthesizer.SynthesizeAsync(response, deadline.Token).WaitAsync(deadline.Token); }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            { throw new VoiceProviderException("provider_timeout", 504, "synthesis"); }
            cancellationToken.ThrowIfCancellationRequested();
            string? validation = SpeechWav.ValidationError(audio);
            // The SDK path records original provider bytes before normalization; fakes still get metadata.
            if (synthesis?.GetTagItem("voice.output_audio.bytes") is null)
                FoundryVoiceSynthesizer.Observe(SpeechWav.InspectWav(audio.Wav), "wav");
            if (validation is not null) throw new VoiceProviderException(validation, 502);
            synthesis?.SetTag("voice.output_audio.validation", "valid");
            synthesis?.SetTag("voice.duration_ms", synthesisTimer.Elapsed.TotalMilliseconds);
            synthesis?.SetTag("voice.outcome", "completed");
            return result with { Audio = audio, SynthesisMs = synthesisTimer.Elapsed.TotalMilliseconds, SpeechStatus = "generated" };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            synthesis?.SetTag("voice.outcome", "cancelled");
            synthesis?.SetStatus(ActivityStatusCode.Error);
            throw;
        }
        catch (Exception exception)
        {
            var error = exception as VoiceProviderException ?? FoundryVoiceSettings.Failure(exception);
            bool invalidAudio = error.Code is "speech_audio_too_large" or "speech_container_too_large" or
                "empty_speech_audio" or "incomplete_speech_audio" or "malformed_speech_wav" or
                "unsupported_speech_format" or "invalid_speech_audio";
            synthesis?.SetTag("voice.duration_ms", synthesisTimer.Elapsed.TotalMilliseconds);
            synthesis?.SetTag("voice.outcome", error.Code);
            synthesis?.SetTag("voice.output_audio.validation", invalidAudio ? "failed" : "not_run");
            synthesis?.SetTag("voice.failure_reason", error.Code);
            if (invalidAudio) synthesis?.SetTag("voice.output_audio.failure_reason", error.Code);
            if (synthesis?.GetTagItem("voice.provider_outcome") is null)
                synthesis?.SetTag("voice.provider_outcome", "failed");
            synthesis?.SetStatus(ActivityStatusCode.Error);
            logger?.LogWarning("Voice stage {Stage} failed: {Code}", "synthesis", error.Code);
            return result with
            {
                SpeechStatus = "failed",
                SynthesisMs = synthesisTimer.Elapsed.TotalMilliseconds,
                SpeechError = new(error.Code, "synthesis", error.StatusCode, VoiceErrors.Explain(error.Code))
            };
        }
    }

    private static void SetAgentVersionTelemetry(Activity? activity, FoundryAgentReferenceSelection? selection)
    {
        if (selection is null) return;
        activity?.SetTag("voice.agent.version", selection.RequestedVersion);
        activity?.SetTag("voice.agent.requested_version", selection.RequestedVersion);
        activity?.SetTag("voice.agent.version_resolution", selection.ResolutionStrategy);
    }

    private static string AgentModeName(VoiceAgentMode mode) => mode switch
    {
        VoiceAgentMode.Classic => "classic",
        VoiceAgentMode.Connected => "connected",
        VoiceAgentMode.Mcp => "mcp",
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };
}
