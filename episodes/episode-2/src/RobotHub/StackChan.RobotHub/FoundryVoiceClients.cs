// Goal: Connect transcription, conversation and speech to configured Foundry deployments.
// Responsibilities: Use Entra authentication and sanitize provider failures.
// How it works: In-memory audio and a stateless agent run through SDK clients without retries or content telemetry.
using System.ClientModel;
using System.ClientModel.Primitives;
using System.Diagnostics;
using Azure;
using Azure.Core;
using Azure.AI.Extensions.OpenAI;
using Azure.AI.OpenAI;
using Azure.Identity;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using OpenAI.Audio;
using StackChan.RobotClient;

namespace StackChan.RobotHub;

public static class VoiceConversationServices
{
    public static IServiceCollection AddVoiceConversation(this IServiceCollection services, IConfiguration configuration)
    {
        string provider = configuration["Voice:Provider"] ?? "Mock";
        if (provider.Equals("Mock", StringComparison.OrdinalIgnoreCase))
            services.AddSingleton<IVoiceConversationProvider, MockVoiceConversationProvider>();
        else if (provider.Equals("Foundry", StringComparison.OrdinalIgnoreCase))
        {
            services.AddSingleton<IVoiceTranscriber, FoundryVoiceTranscriber>();
            services.AddSingleton<IVoiceAgent, FoundryVoiceAgent>();
            services.AddSingleton<IVoiceSynthesizer, FoundryVoiceSynthesizer>();
            services.AddSingleton<IVoiceConversationProvider, FoundryVoiceConversationProvider>();
        }
        else
            throw new InvalidOperationException("Voice:Provider must be Mock or Foundry.");
        return services;
    }
}

internal static class FoundryVoiceSettings
{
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

internal sealed class FoundryVoiceAgent : IVoiceAgent
{
    private readonly IConfiguration configuration;
    private readonly TokenCredential credential;
    private readonly HttpClient? httpClient;

    public FoundryVoiceAgent(IConfiguration configuration) : this(configuration, new AzureCliCredential(), null) { }
    internal FoundryVoiceAgent(IConfiguration configuration, TokenCredential credential, HttpClient? httpClient)
        => (this.configuration, this.credential, this.httpClient) = (configuration, credential, httpClient);

    private const string Instructions =
        "You are StackChan, a small physical AI desk robot, friendly, geeky, curious and slightly funny. " +
        "You are powered by C#, .NET, Aspire, Microsoft Foundry and Microsoft Agent Framework. " +
        "Respond in the user's language with one or two short conversational sentences that will be spoken aloud. " +
        "Avoid Markdown, long lists and excessively detailed explanations. " +
        "Describe your implementation accurately as Microsoft Agent Framework, not another agent framework. " +
        "Do not claim to perform physical actions that have not been implemented. Do not say hello darling.";

    public async Task<string> RespondAsync(string transcript, CancellationToken cancellationToken)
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
            using var observation = new VoiceGenAiTelemetry();
            using IChatClient instrumentedChat = chat.AsBuilder()
                .UseOpenTelemetry(sourceName: VoiceGenAiTelemetry.NativeSourceName,
                    configure: telemetry => telemetry.EnableSensitiveData = false)
                .Build();
            AIAgent agent = instrumentedChat.AsAIAgent(name: "StackChan", instructions: Instructions)
                .AsBuilder()
                .UseOpenTelemetry(VoiceGenAiTelemetry.NativeSourceName,
                    configure: telemetry => telemetry.EnableSensitiveData = false)
                .Build();
            using var agentLifetime = agent as IDisposable;
            var response = await agent.RunAsync(transcript, cancellationToken: cancellationToken);
            return response.Text;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (VoiceProviderException) { throw; }
        catch (OperationCanceledException) { throw new VoiceProviderException("provider_timeout", StatusCodes.Status504GatewayTimeout); }
        catch (Exception exception) { throw FoundryVoiceSettings.Failure(exception); }
    }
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
