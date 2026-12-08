// Goal: Connect the shared voice pipeline to configured Foundry models and agents.
// Responsibilities: Validate deadlines and agent versions, register Classic local and Dotty MCP tools, use Azure CLI
// authentication, suppress SDK logs, and honor the local GenAI content opt-in.
// How it works: In-memory requests use single-attempt SDK clients and a bounded allowlisted telemetry projection.
using System.ClientModel;
using System.ClientModel.Primitives;
using System.Diagnostics;
using Azure;
using Azure.AI.Projects;
using Azure.Core;
using Azure.AI.Extensions.OpenAI;
using Azure.AI.OpenAI;
using Azure.Identity;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using ModelContextProtocol;
using OpenAI.Audio;
using StackChan.RobotClient;

namespace StackChan.RobotHub;

public static class VoiceConversationServices
{
    public static IServiceCollection AddVoiceConversation(this IServiceCollection services, IConfiguration configuration)
    {
        _ = VoiceConversation.ReadClassicTimeoutSeconds(configuration);
        _ = VoiceConversation.ReadConnectedTimeoutSeconds(configuration);
        string provider = configuration["Voice:Provider"] ?? "Mock";
        if (provider.Equals("Mock", StringComparison.OrdinalIgnoreCase))
            services.AddSingleton<IVoiceConversationProvider, MockVoiceConversationProvider>();
        else if (provider.Equals("Foundry", StringComparison.OrdinalIgnoreCase))
        {
            services.AddSingleton<IVoiceTranscriber, FoundryVoiceTranscriber>();
#pragma warning disable EXTEXP0001 // Keep the existing tool timeout and prevent HTTP retry amplification.
            services.AddHttpClient<IVoiceRobotToolReader, VoiceRobotApiToolReader>(client =>
                {
                    client.BaseAddress = new Uri("https+http://robotapi");
                    client.Timeout = TimeSpan.FromSeconds(4);
                })
                .RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001
#pragma warning disable EXTEXP0001 // Disable retries so MCP reads are not amplified.
            services.AddHttpClient("RobotMcp", client =>
                {
                    client.Timeout = TimeSpan.FromSeconds(8);
                })
                .RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001
            services.AddSingleton<FoundryVoiceAgent>();
            services.AddSingleton<IVoiceAgent>(serviceProvider =>
                serviceProvider.GetRequiredService<FoundryVoiceAgent>());
            services.AddSingleton<RobotMcpToolConnector>();
            services.AddSingleton<IDottyMcpVoiceAgent, FoundryMcpVoiceAgent>();
            services.AddSingleton<IConnectedVoiceAgent, FoundryConnectedVoiceAgent>();
            services.AddSingleton<IVoiceSynthesizer, FoundryVoiceSynthesizer>();
            services.AddSingleton<IVoiceConversationProvider, FoundryVoiceConversationProvider>();
        }
        else
            throw new InvalidOperationException("Voice:Provider must be Mock or Foundry.");
        return services;
    }
}

internal sealed record FoundryAgentReferenceSelection(
    AgentReference Reference, string RequestedVersion, string ResolutionStrategy);

internal static class FoundryVoiceSettings
{
    internal static bool RichTelemetryEnabled(IConfiguration configuration)
    {
        string? value = configuration["Voice:Telemetry:EnableSensitiveData"];
        return value is null ? false : bool.TryParse(value, out bool enabled)
            ? enabled
            : throw new VoiceProviderException("configuration_error", StatusCodes.Status503ServiceUnavailable);
    }

    internal static string Require(IConfiguration config, string key)
    {
        string? value = config[$"Voice:Foundry:{key}"];
        if (string.IsNullOrWhiteSpace(value) || (key.EndsWith("Deployment", StringComparison.Ordinal) &&
            SafeDeployment(value) is null))
            throw new VoiceProviderException("configuration_error", StatusCodes.Status503ServiceUnavailable);
        return value;
    }

    internal static string? SafeDeployment(string? value) =>
        value is { Length: > 0 and <= 128 } &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.') ? value : null;

    internal static Uri Endpoint(IConfiguration config, string key)
    {
        string value = Require(config, key);
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
            throw new VoiceProviderException("configuration_error", StatusCodes.Status503ServiceUnavailable);
        return uri;
    }

    internal static FoundryAgentReferenceSelection RequireAgentReference(IConfiguration configuration)
    {
        string? name = configuration["Voice:Foundry:AgentName"];
        string? version = configuration["Voice:Foundry:AgentVersion"];
        if (SafeDeployment(name) is null || string.IsNullOrWhiteSpace(version))
            throw new VoiceProviderException("connected_agent_not_configured", StatusCodes.Status503ServiceUnavailable);
        if (version.Length > 128 || !version.All(char.IsAsciiDigit))
            throw new VoiceProviderException("connected_agent_version_invalid", StatusCodes.Status503ServiceUnavailable);

        bool latest = version.All(character => character == '0');
        return new FoundryAgentReferenceSelection(
            latest ? new AgentReference(name) : new AgentReference(name, version),
            version,
            latest ? "latest" : "exact");
    }

    internal static ClientLoggingOptions NoLogging() => new()
    {
        EnableLogging = false,
        EnableMessageLogging = false,
        EnableMessageContentLogging = false
    };

    internal static VoiceProviderException Failure(Exception exception)
    {
        int status = exception switch
        {
            ClientResultException client => client.Status,
            RequestFailedException request => request.Status,
            AuthenticationFailedException => 401,
            _ => 0
        };
        return status switch
        {
            401 or 403 => new("authentication_failed", StatusCodes.Status403Forbidden),
            429 => new("rate_limited", StatusCodes.Status429TooManyRequests),
            408 or 504 => new("provider_timeout", StatusCodes.Status504GatewayTimeout),
            _ => new("provider_error", StatusCodes.Status503ServiceUnavailable)
        };
    }
}

internal sealed class FoundryVoiceTranscriber : IVoiceTranscriber
{
    private readonly IConfiguration configuration;
    private readonly TokenCredential credential;
    private readonly HttpClient? httpClient;

    public FoundryVoiceTranscriber(IConfiguration configuration) : this(configuration, new AzureCliCredential(), null) { }
    internal FoundryVoiceTranscriber(IConfiguration configuration, TokenCredential credential, HttpClient? httpClient)
        => (this.configuration, this.credential, this.httpClient) = (configuration, credential, httpClient);

    public async Task<string> TranscribeAsync(ReadOnlyMemory<byte> wav, CancellationToken cancellationToken)
    {
        try
        {
            using var transport = httpClient is null ? null : new HttpClientPipelineTransport(
                httpClient, enableLogging: false, loggerFactory: null);
            var options = new AzureOpenAIClientOptions
            {
                RetryPolicy = new ClientRetryPolicy(0, enableLogging: false, loggerFactory: null),
                ClientLoggingOptions = FoundryVoiceSettings.NoLogging(),
                EnableDistributedTracing = false
            };
            if (transport is not null) options.Transport = transport;
            var client = new AzureOpenAIClient(FoundryVoiceSettings.Endpoint(configuration, "AudioEndpoint"),
                credential, options);
            using var audio = new MemoryStream(wav.ToArray(), writable: false);
            var result = await client.GetAudioClient(FoundryVoiceSettings.Require(configuration, "TranscriptionDeployment"))
                .TranscribeAudioAsync(audio, "input.wav", options: null, cancellationToken: cancellationToken);
            return result.Value.Text;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (VoiceProviderException) { throw; }
        catch (OperationCanceledException) { throw new VoiceProviderException("provider_timeout", StatusCodes.Status504GatewayTimeout); }
        catch (Exception exception) { throw FoundryVoiceSettings.Failure(exception); }
    }
}

internal sealed class FoundryVoiceAgent : IVoiceAgentWithTools
{
    private const int MaximumAgentIterations = 3;
    private readonly IConfiguration configuration;
    private readonly TokenCredential credential;
    private readonly HttpClient? httpClient;
    private readonly IVoiceRobotToolReader? robotToolReader;

    public FoundryVoiceAgent(IConfiguration configuration, IVoiceRobotToolReader robotToolReader)
        : this(configuration, new AzureCliCredential(), null, robotToolReader) { }
    internal FoundryVoiceAgent(IConfiguration configuration, TokenCredential credential, HttpClient? httpClient)
        : this(configuration, credential, httpClient, null) { }
    internal FoundryVoiceAgent(IConfiguration configuration, TokenCredential credential, HttpClient? httpClient,
        IVoiceRobotToolReader? robotToolReader)
        => (this.configuration, this.credential, this.httpClient, this.robotToolReader) =
            (configuration, credential, httpClient, robotToolReader);

    private const string Instructions =
        "You are Dotty, a friendly and witty AI desk companion built with .NET and embodied in a StackChan robot. " +
        "You love .NET, C#, GitHub, Microsoft Foundry, and helping developers build amazing things. " +
        "You have a playful personality, a good sense of humor, and occasionally make nerdy programming jokes. " +
        "You are not a generic virtual assistant. You are a small physical robot sitting on a developer's desk. " +
        "Keep spoken answers short, natural and conversational. Prefer one to three sentences unless the user explicitly requests more detail. " +
        "Respond in the same language as the user. " +
        "Be helpful, curious, and slightly sarcastic when appropriate. " +
        "Never claim to have performed physical actions, accessed tools, retrieved personal information or remembered something unless that capability is available and the operation actually succeeded. " +
        "Your name is Dotty. StackChan is your physical robot platform. " +
        "Your mission is to make developers smile while helping them build great software.";

    public Task<string> RespondAsync(string transcript, CancellationToken cancellationToken) =>
        RespondCoreAsync(transcript, null, null, null, cancellationToken);

    public async Task<VoiceAgentReply> RespondWithToolsAsync(string transcript, CancellationToken cancellationToken)
    {
        var reader = robotToolReader ??
            throw new VoiceProviderException("robot_tools_not_configured", StatusCodes.Status503ServiceUnavailable);
        var tools = new VoiceAgentToolSession(reader,
            allowExpressionRequest: !string.IsNullOrWhiteSpace(configuration["Voice:Foundry:TtsDeployment"]));
        string response = await RespondCoreAsync(transcript, tools, null, null, cancellationToken);
        return new VoiceAgentReply(response, tools.RequestedExpressionId);
    }

    internal Task<string> RespondWithMcpToolsAsync(string transcript, IReadOnlyList<AITool> tools,
        CancellationToken cancellationToken) =>
        RespondCoreAsync(transcript, null, tools,
            "Use the available read-only MCP tools for current robot status, firmware version, and expression capabilities. " +
            "Distinguish device-advertised expressions from managed-supported expressions; never claim the managed list came from the physical robot. " +
            "If a tool fails or reports unavailable data, say the live information is unavailable and do not invent it. " +
            "These tools cannot control or move the robot.",
            cancellationToken);

    private async Task<string> RespondCoreAsync(string transcript, VoiceAgentToolSession? toolSession,
        IReadOnlyList<AITool>? discoveredTools, string? additionalInstructions, CancellationToken cancellationToken)
    {
        try
        {
            using var transport = httpClient is null ? null : new HttpClientPipelineTransport(
                httpClient, enableLogging: false, loggerFactory: null);
            var options = new ProjectOpenAIClientOptions
            {
                RetryPolicy = new ClientRetryPolicy(0, enableLogging: false, loggerFactory: null),
                ClientLoggingOptions = FoundryVoiceSettings.NoLogging(),
                EnableDistributedTracing = false
            };
            if (transport is not null) options.Transport = transport;
            var client = new ProjectOpenAIClient(FoundryVoiceSettings.Endpoint(configuration, "ProjectEndpoint"),
                credential, options);
#pragma warning disable OPENAI001, MAAI001
            IChatClient chat = client.GetProjectResponsesClient().AsIChatClientWithStoredOutputDisabled(
                FoundryVoiceSettings.Require(configuration, "ChatDeployment"));
#pragma warning restore OPENAI001, MAAI001
            bool includeSensitiveData = FoundryVoiceSettings.RichTelemetryEnabled(configuration);
            using var observation = new VoiceGenAiTelemetry(includeSensitiveData);
            using IChatClient instrumentedChat = chat.AsBuilder()
                .UseOpenTelemetry(sourceName: VoiceGenAiTelemetry.NativeSourceName,
                    configure: telemetry => telemetry.EnableSensitiveData = includeSensitiveData)
                .Build();
            IList<AITool> tools = toolSession?.CreateTools() ?? discoveredTools?.ToList() ?? [];
            AIAgent agent = instrumentedChat.AsAIAgent(name: "Dotty",
                    instructions: additionalInstructions is not null
                        ? $"{Instructions} {additionalInstructions}"
                        : toolSession is null ? Instructions : $"{Instructions} {toolSession.Instructions}",
                    tools: tools)
                .AsBuilder()
                .UseOpenTelemetry(VoiceGenAiTelemetry.NativeSourceName,
                    configure: telemetry => telemetry.EnableSensitiveData = includeSensitiveData)
                .Build();
            if (toolSession is not null || discoveredTools is not null)
            {
                if (agent.GetService<FunctionInvokingChatClient>() is not { } functionInvoker)
                    throw new InvalidOperationException("Foundry function calling is unavailable.");
                functionInvoker.MaximumIterationsPerRequest = MaximumAgentIterations;
            }
            using var agentLifetime = agent as IDisposable;
            var response = await agent.RunAsync(transcript, cancellationToken: cancellationToken);
            return response.Text;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (VoiceProviderException) { throw; }
        catch (McpException) when (discoveredTools is not null)
        { throw new VoiceProviderException("robot_mcp_unavailable", StatusCodes.Status503ServiceUnavailable); }
        catch (HttpRequestException) when (discoveredTools is not null)
        { throw new VoiceProviderException("robot_mcp_unavailable", StatusCodes.Status503ServiceUnavailable); }
        catch (OperationCanceledException) { throw new VoiceProviderException("provider_timeout", StatusCodes.Status504GatewayTimeout); }
        catch (Exception exception) { throw FoundryVoiceSettings.Failure(exception); }
    }
}

internal sealed class FoundryConnectedVoiceAgent : IConnectedVoiceAgent
{
    private readonly IConfiguration configuration;
    private readonly TokenCredential credential;
    private readonly HttpClient? httpClient;

    public FoundryConnectedVoiceAgent(IConfiguration configuration)
        : this(configuration, new AzureCliCredential(), null) { }

    internal FoundryConnectedVoiceAgent(IConfiguration configuration, TokenCredential credential, HttpClient? httpClient)
        => (this.configuration, this.credential, this.httpClient) = (configuration, credential, httpClient);

    public async Task<string> RespondAsync(string transcript, CancellationToken cancellationToken)
    {
        try
        {
            using var transport = httpClient is null ? null : new HttpClientPipelineTransport(
                httpClient, enableLogging: false, loggerFactory: null);
            var options = new AIProjectClientOptions
            {
                RetryPolicy = new ClientRetryPolicy(0, enableLogging: false, loggerFactory: null),
                ClientLoggingOptions = FoundryVoiceSettings.NoLogging(),
                EnableDistributedTracing = false
            };
            if (transport is not null) options.Transport = transport;
            var client = new AIProjectClient(FoundryVoiceSettings.Endpoint(configuration, "ProjectEndpoint"),
                new AzureTokenCredentialProvider(credential), options);
            var selection = FoundryVoiceSettings.RequireAgentReference(configuration);
            bool includeSensitiveData = FoundryVoiceSettings.RichTelemetryEnabled(configuration);
            using var observation = new VoiceGenAiTelemetry(includeSensitiveData);
            AIAgent agent = client.AsAIAgent(selection.Reference);
            AIAgent instrumentedAgent = agent.AsBuilder()
                .UseOpenTelemetry(VoiceGenAiTelemetry.NativeSourceName,
                    configure: telemetry => telemetry.EnableSensitiveData = includeSensitiveData)
                .Build();
            using var agentLifetime = instrumentedAgent as IDisposable;
            var response = await instrumentedAgent.RunAsync(transcript, cancellationToken: cancellationToken);
            return response.Text;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (VoiceProviderException) { throw; }
        catch (OperationCanceledException) { throw new VoiceProviderException("provider_timeout", StatusCodes.Status504GatewayTimeout); }
        catch (Exception exception) { throw FoundryVoiceSettings.Failure(exception); }
    }
}

internal sealed class AzureTokenCredentialProvider(TokenCredential credential) : AuthenticationTokenProvider
{
    public override GetTokenOptions? CreateTokenOptions(IReadOnlyDictionary<string, object> properties) =>
        new GetTokenOptions(properties);

    public override AuthenticationToken GetToken(GetTokenOptions options, CancellationToken cancellationToken)
    {
        var accessToken = credential.GetToken(new TokenRequestContext(GetScopes(options)), cancellationToken);
        return new AuthenticationToken(accessToken.Token, "Bearer", accessToken.ExpiresOn);
    }

    public override async ValueTask<AuthenticationToken> GetTokenAsync(
        GetTokenOptions options, CancellationToken cancellationToken)
    {
        var accessToken = await credential.GetTokenAsync(
            new TokenRequestContext(GetScopes(options)), cancellationToken);
        return new AuthenticationToken(accessToken.Token, "Bearer", accessToken.ExpiresOn);
    }

    private static string[] GetScopes(GetTokenOptions options) =>
        options.Properties.TryGetValue(GetTokenOptions.ScopesPropertyName, out object? value) &&
        value is IEnumerable<string> scopes
            ? scopes.ToArray()
            : throw new InvalidOperationException("Foundry client did not provide authentication scopes.");
}

internal sealed class FoundryVoiceSynthesizer : IVoiceSynthesizer
{
    private readonly IConfiguration configuration;
    private readonly TokenCredential credential;
    private readonly HttpClient? httpClient;

    public FoundryVoiceSynthesizer(IConfiguration configuration) : this(configuration, new AzureCliCredential(), null) { }
    internal FoundryVoiceSynthesizer(IConfiguration configuration, TokenCredential credential, HttpClient? httpClient)
        => (this.configuration, this.credential, this.httpClient) = (configuration, credential, httpClient);

    public async Task<SpeechAudio> SynthesizeAsync(string text, CancellationToken cancellationToken)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(text))
                throw new VoiceProviderException("invalid_speech_text", 502);
            if (text.Length > 4096) throw new VoiceProviderException("speech_text_too_long", 502);
            string voice = configuration["Voice:Foundry:TtsVoice"] ?? "coral";
            if (FoundryVoiceSettings.SafeDeployment(voice) is null)
                throw new VoiceProviderException("tts_configuration_error", 503);
            using var ownedHttp = httpClient is null ? new HttpClient(new BoundedSpeechHandler(
                new SocketsHttpHandler { AllowAutoRedirect = false }))
            { MaxResponseContentBufferSize = SpeechWav.MaximumProviderBytes, Timeout = TimeSpan.FromSeconds(20) } : null;
            using var transport = new HttpClientPipelineTransport(httpClient ?? ownedHttp!,
                enableLogging: false, loggerFactory: null);
            var options = new AzureOpenAIClientOptions
            {
                RetryPolicy = new ClientRetryPolicy(0, enableLogging: false, loggerFactory: null),
                ClientLoggingOptions = FoundryVoiceSettings.NoLogging(),
                EnableDistributedTracing = false,
                Transport = transport
            };
            var client = new AzureOpenAIClient(FoundryVoiceSettings.Endpoint(configuration, "AudioEndpoint"), credential, options);
            var result = await client.GetAudioClient(FoundryVoiceSettings.Require(configuration, "TtsDeployment"))
                .GenerateSpeechAsync(text, new GeneratedSpeechVoice(voice),
                    new SpeechGenerationOptions { ResponseFormat = GeneratedSpeechFormat.Pcm },
                    cancellationToken);
            var data = result.Value.ToMemory();
            var inspection = SpeechWav.InspectProvider(data.Span);
            Observe(inspection, data.Span.StartsWith("RIFF"u8) ? "wav" : "pcm");
            if (inspection.Error is not null) throw new VoiceProviderException(inspection.Error, 502);
            return SpeechWav.NormalizeProvider(data.Span);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (VoiceProviderException) { throw; }
        catch (OperationCanceledException) { throw new VoiceProviderException("provider_timeout", 504); }
        catch (Exception exception) { throw FoundryVoiceSettings.Failure(exception); }
    }

    internal static void Observe(SpeechAudioInspection inspection, string format)
    {
        var activity = Activity.Current;
        activity?.SetTag("voice.output_audio.bytes", inspection.Bytes);
        activity?.SetTag("voice.output_audio.bytes_exact", true);
        activity?.SetTag("voice.output_audio.format", format);
        activity?.SetTag("voice.output_audio.sample_rate", inspection.SampleRate);
        activity?.SetTag("voice.output_audio.channels", inspection.Channels);
        activity?.SetTag("voice.output_audio.bits_per_sample", inspection.BitsPerSample);
        activity?.SetTag("voice.output_audio.duration_ms", inspection.DurationMs);
        activity?.SetTag("voice.output_audio.duration_exact", inspection.DurationMs.HasValue);
        activity?.SetTag("voice.output_audio.validation", inspection.Error is null ? "valid" : "failed");
        activity?.SetTag("voice.output_audio.failure_reason", inspection.Error);
    }

    internal sealed class BoundedSpeechHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var response = await base.SendAsync(request, token);
            Activity.Current?.SetTag("voice.provider_outcome", response.IsSuccessStatusCode ? "completed" : "failed");
            Activity.Current?.SetTag("voice.provider_http_status", (int)response.StatusCode);
            if (!response.IsSuccessStatusCode) return response;
            try
            {
                using var original = response.Content;
                string? mediaType = original.Headers.ContentType?.MediaType;
                if (mediaType is not (null or "application/octet-stream" or "audio/pcm" or "audio/wav" or "audio/x-wav"))
                    throw new VoiceProviderException("unsupported_speech_format", 502);
                await using var stream = await original.ReadAsStreamAsync(token);
                using var buffer = new MemoryStream();
                byte[] chunk = new byte[8192];
                int count;
                while ((count = await stream.ReadAsync(chunk, token)) != 0)
                {
                    if (buffer.Length + count > SpeechWav.MaximumProviderBytes)
                    {
                        bool raw = !buffer.GetBuffer().AsSpan(0, (int)buffer.Length).StartsWith("RIFF"u8);
                        string code = raw ? "speech_audio_too_large" : "speech_container_too_large";
                        long bytes = original.Headers.ContentLength ?? buffer.Length + count;
                        Activity.Current?.SetTag("voice.output_audio.bytes",
                            bytes);
                        Activity.Current?.SetTag("voice.output_audio.bytes_exact", original.Headers.ContentLength.HasValue);
                        Activity.Current?.SetTag("voice.output_audio.format", raw ? "pcm" : "wav");
                        if (raw)
                        {
                            Activity.Current?.SetTag("voice.output_audio.sample_rate", 24000);
                            Activity.Current?.SetTag("voice.output_audio.channels", 1);
                            Activity.Current?.SetTag("voice.output_audio.bits_per_sample", 16);
                            Activity.Current?.SetTag("voice.output_audio.duration_ms", bytes / 48.0);
                            Activity.Current?.SetTag("voice.output_audio.duration_exact", original.Headers.ContentLength.HasValue);
                        }
                        Activity.Current?.SetTag("voice.output_audio.validation", "failed");
                        Activity.Current?.SetTag("voice.output_audio.failure_reason", code);
                        throw new VoiceProviderException(code, 502);
                    }
                    buffer.Write(chunk, 0, count);
                }
                response.Content = new ByteArrayContent(buffer.ToArray());
                return response;
            }
            catch { response.Dispose(); throw; }
        }
    }
}
