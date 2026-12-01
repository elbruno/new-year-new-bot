// Goal: Verify actual Foundry SDK request behavior without accessing a cloud service.
// Responsibilities: Check in-memory audio, stateless agent requests, retry and error handling.
// How it works: A synthetic credential and HTTP handler intercept the pinned SDK clients.
using System.Net;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Azure.Core;
using Microsoft.Extensions.Configuration;
using StackChan.RobotHub;
using Xunit;
using OpenTelemetry;
using OpenTelemetry.Trace;
using OpenTelemetry.Metrics;
using StackChan.RobotClient;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace StackChan.RobotClient.Tests;

public sealed class FoundryVoiceSdkTests
{
    [Theory]
    [InlineData("canonical", null)]
    [InlineData("metadata", null)]
    [InlineData("extended_fmt", null)]
    [InlineData("riff_length", "malformed_speech_wav")]
    [InlineData("data_length", "malformed_speech_wav")]
    [InlineData("rate", "unsupported_speech_format")]
    [InlineData("channels", "unsupported_speech_format")]
    [InlineData("bits", "unsupported_speech_format")]
    [InlineData("oversized", "speech_audio_too_large")]
    public async Task ProviderWavIsValidatedAndNormalizedWithoutTruncatingAudio(string variant, string? code)
    {
        byte[] wav = SpeechWav.Encode(new byte[48]);
        if (variant is "metadata" or "extended_fmt")
        {
            int offset = variant == "metadata" ? 12 : 36;
            byte[] extra = variant == "metadata" ? [.. "JUNK"u8, 1, 0, 0, 0, 7, 0] : [0, 0];
            wav = [.. wav.AsSpan(0, offset), .. extra, .. wav.AsSpan(offset)];
            BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(4), wav.Length - 8);
            if (variant == "extended_fmt") BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(16), 18);
            Assert.False(SpeechWav.IsValid(wav));
        }
        if (variant == "riff_length") wav[4]++;
        if (variant == "data_length") wav[40]++;
        if (variant == "rate") BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(24), 16000);
        if (variant == "channels") BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(22), 2);
        if (variant == "bits") BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(34), 8);
        if (variant == "oversized")
        {
            Array.Resize(ref wav, SpeechWav.MaximumWavBytes + 2);
            BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(4), wav.Length - 8);
            BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(40), wav.Length - 44);
        }
        var handler = new Handler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        { Content = new ByteArrayContent(wav) }));
        using var http = new HttpClient(handler);
        var config = Config();
        config["Voice:Foundry:TtsDeployment"] = "tts-demo";
        var synth = new FoundryVoiceSynthesizer(config, new FakeCredential(), http);
        if (code is null)
        {
            SpeechAudio audio = await synth.SynthesizeAsync("Synthetic text.", CancellationToken.None);
            Assert.Equal(SpeechWav.Encode(new byte[48]), audio.Wav);
            Assert.True(SpeechWav.IsValid(audio));
        }
        else
        {
            var error = await Assert.ThrowsAsync<VoiceProviderException>(() => synth.SynthesizeAsync("Synthetic text.", CancellationToken.None));
            Assert.Equal(code, error.Code);
        }
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task ProductionSpeechTransportRejectsOversizeAndRecordsOutputNotInput()
    {
        using var span = new Activity("voice.synthesis").Start();
        span.SetTag("voice.input_audio.bytes", 165164);
        int size = SpeechWav.MaximumProviderBytes + 2000;
        var handler = new Handler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        { Content = new ByteArrayContent(new byte[size]) }));
        using var http = new HttpClient(new FoundryVoiceSynthesizer.BoundedSpeechHandler(handler));
        var error = await Assert.ThrowsAsync<VoiceProviderException>(() => http.GetAsync("https://synthetic.example/audio"));
        Assert.Equal("speech_audio_too_large", error.Code);
        Assert.Equal((long)size, span.GetTagItem("voice.output_audio.bytes"));
        Assert.Equal(true, span.GetTagItem("voice.output_audio.bytes_exact"));
        Assert.Equal(size / 48.0, span.GetTagItem("voice.output_audio.duration_ms"));
        Assert.Equal("speech_audio_too_large", span.GetTagItem("voice.output_audio.failure_reason"));
        Assert.Equal(165164, span.GetTagItem("voice.input_audio.bytes"));
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task ProductionSpeechTransportRejectsCompressedContentWithoutWrappingItAsPcm()
    {
        var handler = new Handler(_ =>
        {
            var content = new ByteArrayContent([1, 2]);
            content.Headers.ContentType = new("audio/mpeg");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        });
        using var http = new HttpClient(new FoundryVoiceSynthesizer.BoundedSpeechHandler(handler));
        var error = await Assert.ThrowsAsync<VoiceProviderException>(() => http.GetAsync("https://synthetic.example/audio"));
        Assert.Equal("unsupported_speech_format", error.Code);
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(4, true)]
    [InlineData(1440000, true)]
    [InlineData(1440002, false)]
    public async Task SpeechUsesPcmWithBoundedAudioAndNoRetries(int bytes, bool valid)
    {
        var handler = new Handler(async request =>
        {
            Assert.EndsWith("/audio/speech", request.RequestUri!.AbsolutePath);
            using var payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
            Assert.Equal("pcm", payload.RootElement.GetProperty("response_format").GetString());
            Assert.Equal("coral", payload.RootElement.GetProperty("voice").GetString());
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[bytes]) };
        });
        using var http = new HttpClient(handler);
        var config = Config();
        config["Voice:Foundry:TtsDeployment"] = "tts-demo";
        var synthesizer = new FoundryVoiceSynthesizer(config, new FakeCredential(), http);
        if (valid)
        {
            SpeechAudio audio = await synthesizer.SynthesizeAsync("Synthetic speech test.", CancellationToken.None);
            Assert.True(SpeechWav.IsValid(audio));
            Assert.Equal(bytes + 44, audio.Wav.Length);
        }
        else
        {
            var error = await Assert.ThrowsAsync<VoiceProviderException>(() =>
                synthesizer.SynthesizeAsync("Synthetic speech test.", CancellationToken.None));
            Assert.Equal(bytes == 0 ? "empty_speech_audio" : bytes > SpeechWav.MaximumPcmBytes ?
                "speech_audio_too_large" : "incomplete_speech_audio", error.Code);
        }
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData(401, "authentication_failed")]
    [InlineData(429, "rate_limited")]
    [InlineData(500, "provider_error")]
    public async Task SpeechFailuresRemainVisibleAndContentFree(int status, string code)
    {
        var handler = new Handler(_ => Task.FromResult(new HttpResponseMessage((HttpStatusCode)status)
        { Content = new StringContent("{\"error\":{\"message\":\"private-marker\"}}", Encoding.UTF8, "application/json") }));
        using var http = new HttpClient(handler);
        var config = Config();
        config["Voice:Foundry:TtsDeployment"] = "tts-demo";
        var synthesizer = new FoundryVoiceSynthesizer(config, new FakeCredential(), http);
        var error = await Assert.ThrowsAsync<VoiceProviderException>(() =>
            synthesizer.SynthesizeAsync("private-response", CancellationToken.None));
        Assert.Equal(code, error.Code);
        Assert.DoesNotContain("private", error.ToString());
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SpeechDistinguishesProviderTimeoutFromCallerCancellation(bool callerCanceled)
    {
        var handler = new Handler(_ => throw new OperationCanceledException());
        using var http = new HttpClient(handler);
        var config = Config();
        config["Voice:Foundry:TtsDeployment"] = "tts-demo";
        var synthesizer = new FoundryVoiceSynthesizer(config, new FakeCredential(), http);
        using var cancellation = new CancellationTokenSource();
        if (callerCanceled)
        {
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                synthesizer.SynthesizeAsync("Synthetic test.", cancellation.Token));
        }
        else
        {
            var error = await Assert.ThrowsAsync<VoiceProviderException>(() =>
                synthesizer.SynthesizeAsync("Synthetic test.", CancellationToken.None));
            Assert.Equal("provider_timeout", error.Code);
            Assert.Equal(504, error.StatusCode);
            Assert.Equal(1, handler.Calls);
        }
    }

    [Fact]
    public async Task TranscriptionUsesOneInMemoryAudioRequest()
    {
        var handler = new Handler(async request =>
        {
            Assert.EndsWith("/audio/transcriptions", request.RequestUri!.AbsolutePath);
            Assert.Contains("multipart/form-data", request.Content!.Headers.ContentType!.ToString());
            byte[] body = await request.Content.ReadAsByteArrayAsync();
            Assert.Contains("input.wav", Encoding.UTF8.GetString(body));
            Assert.Contains("synthetic-wav", Encoding.UTF8.GetString(body));
            return JsonResponse("{\"text\":\"synthetic transcript\"}");
        });
        using var http = new HttpClient(handler);
        var client = new FoundryVoiceTranscriber(Config(), new FakeCredential(), http);
        Assert.Equal("synthetic transcript", await client.TranscribeAsync(
            Encoding.UTF8.GetBytes("synthetic-wav"), CancellationToken.None));
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AgentUsesStatelessResponseWithConfiguredTelemetryContent(bool includeSensitiveData)
    {
        var exported = new List<Activity>();
        var metrics = new List<(string Name, string[] Tags)>();
        var builder = Host.CreateApplicationBuilder();
        builder.ConfigureOpenTelemetry(enableOtlpExporter: false);
        builder.Services.AddOpenTelemetry().WithTracing(tracing =>
            tracing.AddProcessor(new SimpleActivityExportProcessor(new SpanExporter(exported))));
        builder.Services.AddOpenTelemetry().WithMetrics(telemetry =>
            telemetry.AddReader(new PeriodicExportingMetricReader(new MetricExporter(metrics),
                exportIntervalMilliseconds: 60000)));
        using var host = builder.Build();
        var tracer = host.Services.GetRequiredService<TracerProvider>();
        var meter = host.Services.GetRequiredService<MeterProvider>();
        var handler = new Handler(async request =>
        {
            Assert.EndsWith("/openai/v1/responses", request.RequestUri!.AbsolutePath);
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
            Assert.False(json.RootElement.GetProperty("store").GetBoolean());
            Assert.False(json.RootElement.TryGetProperty("previous_response_id", out _));
            Assert.False(json.RootElement.TryGetProperty("tools", out _));
            return JsonResponse("""
                {"id":"resp_fake","object":"response","created_at":1798000000,"status":"completed",
                 "model":"fake","store":false,"usage":{"input_tokens":12,"output_tokens":5,"total_tokens":17},
                 "output":[{"type":"message","id":"msg_fake",
                 "role":"assistant","status":"completed","content":[{"type":"output_text",
                 "text":"Ready to debug!","annotations":[]}]}]}
                """);
        });
        using var http = new HttpClient(handler);
        var config = Config();
        config["Voice:Telemetry:EnableSensitiveData"] = includeSensitiveData.ToString();
        var client = new FoundryVoiceAgent(config, new FakeCredential(), http);
        Assert.Equal("Ready to debug!", await client.RespondAsync("synthetic transcript", CancellationToken.None));
        Assert.Equal(1, handler.Calls);
        var genAi = exported.Where(activity => activity.Source.Name == VoiceGenAiTelemetry.SourceName).ToArray();
        Assert.Equal(2, genAi.Length);
        var chat = Assert.Single(genAi, span => span.GetTagItem("gen_ai.operation.name") as string == "chat");
        var agent = Assert.Single(genAi, span => span.GetTagItem("gen_ai.operation.name") as string == "invoke_agent");
        Assert.Equal(agent.SpanId, chat.ParentSpanId);
        Assert.Equal("fake", chat.GetTagItem("gen_ai.response.model"));
        Assert.Equal(12L, chat.GetTagItem("gen_ai.usage.input_tokens"));
        Assert.Equal(5L, chat.GetTagItem("gen_ai.usage.output_tokens"));
        if (includeSensitiveData)
        {
            Assert.Contains("synthetic transcript", Assert.IsType<string>(chat.GetTagItem("gen_ai.input.messages")));
            Assert.Contains("Ready to debug", Assert.IsType<string>(chat.GetTagItem("gen_ai.output.messages")));
            Assert.Contains("You are Dotty", Assert.IsType<string>(chat.GetTagItem("gen_ai.system_instructions")));
        }
        else
        {
            Assert.Null(chat.GetTagItem("gen_ai.input.messages"));
            Assert.Null(chat.GetTagItem("gen_ai.output.messages"));
            Assert.Null(chat.GetTagItem("gen_ai.system_instructions"));
        }
        Assert.All(genAi, span =>
        {
            Assert.Empty(span.Events);
            Assert.True(span.Duration >= TimeSpan.Zero);
            if (!includeSensitiveData)
            {
                Assert.DoesNotContain("synthetic transcript", string.Join(",", span.TagObjects));
                Assert.DoesNotContain("Ready to debug", string.Join(",", span.TagObjects));
            }
        });
        Assert.True(meter.ForceFlush());
        Assert.Contains(metrics, metric => metric.Name == "gen_ai.client.operation.duration");
        Assert.Contains(metrics, metric => metric.Name == "gen_ai.client.token.usage");
        Assert.All(metrics.Where(metric => metric.Name.StartsWith("gen_ai.", StringComparison.Ordinal)),
            metric => Assert.All(metric.Tags,
                tag => Assert.Contains(tag, new[] { "gen_ai.operation.name", "gen_ai.token.type" })));
    }

    [Theory]
    [InlineData(false, "4")]
    [InlineData(true, "4")]
    [InlineData(false, "0")]
    [InlineData(true, "0")]
    public async Task ConnectedAgentUsesTheConfiguredReferenceAndRemoteDefinition(
        bool includeSensitiveData, string requestedVersion)
    {
        string? requestBody = null;
        var exported = new List<Activity>();
        using var tracer = Sdk.CreateTracerProviderBuilder()
            .AddSource(VoiceGenAiTelemetry.SourceName)
            .AddProcessor(new SimpleActivityExportProcessor(new SpanExporter(exported))).Build();
        var handler = new Handler(async request =>
        {
            Assert.EndsWith("/openai/v1/responses", request.RequestUri!.AbsolutePath);
            requestBody = await request.Content!.ReadAsStringAsync();
            return JsonResponse("""
                {"id":"resp_connected","object":"response","created_at":1798000000,"status":"completed",
                 "model":"test-model","usage":{"input_tokens":8,"output_tokens":4,"total_tokens":12},
                 "output":[{"type":"message","id":"msg_connected",
                 "role":"assistant","status":"completed","content":[{"type":"output_text",
                 "text":"A synthetic connected response.","annotations":[]}]}]}
                """);
        });
        using var http = new HttpClient(handler);
        var config = Config();
        config["Voice:Foundry:AgentName"] = "sample-agent";
        config["Voice:Foundry:AgentVersion"] = requestedVersion;
        config["Voice:Telemetry:EnableSensitiveData"] = includeSensitiveData.ToString();
        var credential = new FakeCredential();
        var agent = new FoundryConnectedVoiceAgent(config, credential, http);

        Assert.Equal("A synthetic connected response.",
            await agent.RespondAsync("synthetic current-weather question", CancellationToken.None));

        using var request = JsonDocument.Parse(requestBody!);
        Assert.Contains("sample-agent", request.RootElement.GetRawText());
        if (requestedVersion == "0")
            Assert.DoesNotContain("\"version\"", request.RootElement.GetRawText());
        else
            Assert.Contains($"\"version\":\"{requestedVersion}\"", request.RootElement.GetRawText());
        Assert.DoesNotContain("instructions", request.RootElement.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.False(request.RootElement.TryGetProperty("tools", out _));
        Assert.Equal(1, handler.Calls);
        Assert.NotEmpty(credential.RequestedScopes);
        Assert.Contains(exported, span => span.GetTagItem("gen_ai.usage.input_tokens") is long count && count == 8);
        Assert.Contains(exported, span => span.GetTagItem("gen_ai.usage.output_tokens") is long count && count == 4);
        if (includeSensitiveData)
        {
            Assert.Contains(exported, span =>
                (span.GetTagItem("gen_ai.input.messages") as string)?.Contains("synthetic current-weather", StringComparison.Ordinal) == true);
            Assert.Contains(exported, span =>
                (span.GetTagItem("gen_ai.output.messages") as string)?.Contains("A synthetic connected response", StringComparison.Ordinal) == true);
            Assert.All(exported, span => Assert.Null(span.GetTagItem("gen_ai.system_instructions")));
        }
        else
            Assert.All(exported, span =>
            {
                Assert.Null(span.GetTagItem("gen_ai.input.messages"));
                Assert.Null(span.GetTagItem("gen_ai.output.messages"));
                Assert.Null(span.GetTagItem("gen_ai.system_instructions"));
            });
    }

    [Fact]
    public async Task ExplicitAgentVersionFailureDoesNotRetryOrResolveLatest()
    {
        string? requestBody = null;
        var handler = new Handler(async request =>
        {
            requestBody = await request.Content!.ReadAsStringAsync();
            return new HttpResponseMessage(HttpStatusCode.NotFound)
            {
                Content = new StringContent("{\"error\":{\"message\":\"missing version\"}}", Encoding.UTF8, "application/json")
            };
        });
        using var http = new HttpClient(handler);
        var config = Config();
        config["Voice:Foundry:AgentName"] = "sample-agent";
        config["Voice:Foundry:AgentVersion"] = "4";
        var agent = new FoundryConnectedVoiceAgent(config, new FakeCredential(), http);

        await Assert.ThrowsAsync<VoiceProviderException>(() =>
            agent.RespondAsync("synthetic explicit-version test", CancellationToken.None));

        Assert.Equal(1, handler.Calls);
        Assert.Contains("\"version\":\"4\"", requestBody);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("latest")]
    [InlineData("4.1")]
    public async Task ConnectedAgentRejectsInvalidVersionsBeforeCallingFoundry(string version)
    {
        var handler = new Handler(_ => Task.FromResult(JsonResponse("{}")));
        using var http = new HttpClient(handler);
        var config = Config();
        config["Voice:Foundry:AgentName"] = "sample-agent";
        config["Voice:Foundry:AgentVersion"] = version;
        var agent = new FoundryConnectedVoiceAgent(config, new FakeCredential(), http);

        var error = await Assert.ThrowsAsync<VoiceProviderException>(() =>
            agent.RespondAsync("synthetic invalid-version test", CancellationToken.None));

        Assert.Equal("connected_agent_version_invalid", error.Code);
        Assert.Equal(0, handler.Calls);
    }

    [Theory]
    [InlineData(401, "authentication_failed", 403)]
    [InlineData(429, "rate_limited", 429)]
    [InlineData(500, "provider_error", 503)]
    public async Task SdkFailuresAreSanitizedAndNotRetried(int status, string code, int expectedStatus)
    {
        var handler = new Handler(_ => Task.FromResult(new HttpResponseMessage((HttpStatusCode)status)
        {
            Content = new StringContent("{\"error\":{\"message\":\"private-marker\"}}", Encoding.UTF8, "application/json")
        }));
        using var http = new HttpClient(handler);
        var client = new FoundryVoiceTranscriber(Config(), new FakeCredential(), http);
        var error = await Assert.ThrowsAsync<VoiceProviderException>(() =>
            client.TranscribeAsync(new byte[] { 1 }, CancellationToken.None));
        Assert.Equal(code, error.Code);
        Assert.Equal(expectedStatus, error.StatusCode);
        Assert.DoesNotContain("private-marker", error.ToString());
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task AgentFailureIsNotRetriedOrExposed()
    {
        var exported = new List<Activity>();
        using var tracer = Sdk.CreateTracerProviderBuilder()
            .AddSource(VoiceGenAiTelemetry.SourceName)
            .AddProcessor(new SimpleActivityExportProcessor(new SpanExporter(exported))).Build();
        var handler = new Handler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests)
        {
            Content = new StringContent("{\"error\":{\"message\":\"private-marker\"}}", Encoding.UTF8, "application/json")
        }));
        using var http = new HttpClient(handler);
        var agent = new FoundryVoiceAgent(Config(), new FakeCredential(), http);
        var error = await Assert.ThrowsAsync<VoiceProviderException>(() =>
            agent.RespondAsync("private-transcript", CancellationToken.None));
        Assert.Equal("rate_limited", error.Code);
        Assert.DoesNotContain("private", error.ToString());
        Assert.Equal(1, handler.Calls);
        Assert.Equal(2, exported.Count);
        Assert.All(exported, span =>
        {
            Assert.Empty(span.Events);
            Assert.Null(span.StatusDescription);
            Assert.Equal(ActivityStatusCode.Error, span.Status);
            Assert.DoesNotContain("private", string.Join(",", span.TagObjects));
        });
    }

    private static IConfiguration Config() => new ConfigurationBuilder().AddInMemoryCollection(
        new Dictionary<string, string?>
        {
            ["Voice:Foundry:AudioEndpoint"] = "https://audio.example.invalid/",
            ["Voice:Foundry:TranscriptionDeployment"] = "fake-transcription",
            ["Voice:Foundry:ProjectEndpoint"] = "https://project.example.invalid/api/projects/example",
            ["Voice:Foundry:ChatDeployment"] = "fake-chat"
        }).Build();

    private static HttpResponseMessage JsonResponse(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    private sealed class FakeCredential : TokenCredential
    {
        internal List<string[]> RequestedScopes { get; } = [];

        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            Record(requestContext);
        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            ValueTask.FromResult(Record(requestContext));
        private AccessToken Record(TokenRequestContext requestContext)
        {
            RequestedScopes.Add(requestContext.Scopes.ToArray());
            return new("synthetic-token", DateTimeOffset.UtcNow.AddHours(1));
        }
    }

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return send(request);
        }
    }

    private sealed class SpanExporter(List<Activity> spans) : BaseExporter<Activity>
    {
        public override ExportResult Export(in Batch<Activity> batch)
        {
            foreach (var activity in batch) spans.Add(activity);
            return ExportResult.Success;
        }

    }

    private sealed class MetricExporter(List<(string Name, string[] Tags)> metrics) : BaseExporter<Metric>
    {
        public override ExportResult Export(in Batch<Metric> batch)
        {
            foreach (var metric in batch)
                foreach (ref readonly var point in metric.GetMetricPoints())
                {
                    var tags = new List<string>();
                    foreach (var tag in point.Tags) tags.Add(tag.Key);
                    metrics.Add((metric.Name, tags.ToArray()));
                }
            return ExportResult.Success;
        }
    }
}
