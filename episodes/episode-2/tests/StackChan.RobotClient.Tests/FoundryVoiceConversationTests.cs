// Goal: Verify the Foundry voice pipeline without cloud credentials or robot hardware.
// Responsibilities: Cover sequencing, empty transcripts, failures and cancellation.
// How it works: Deterministic fake clients capture each request in memory.
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System.Diagnostics;
using StackChan.RobotHub;
using StackChan.RobotClient;
using Xunit;
using Microsoft.Extensions.Logging;

namespace StackChan.RobotClient.Tests;

public sealed class FoundryVoiceConversationTests
{
    [Theory]
    [InlineData(null, typeof(MockVoiceConversationProvider))]
    [InlineData("Mock", typeof(MockVoiceConversationProvider))]
    [InlineData("Foundry", typeof(FoundryVoiceConversationProvider))]
    public void ConfigurationSelectsExplicitProvider(string? selection, Type expected)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Voice:Provider"] = selection }).Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.AddVoiceConversation(config);
        using var container = services.BuildServiceProvider();
        Assert.IsType(expected, container.GetRequiredService<IVoiceConversationProvider>());
    }

    [Fact]
    public void UnknownProviderDoesNotFallBack()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Voice:Provider"] = "unexpected" }).Build();
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddVoiceConversation(config));
    }

    [Fact]
    public async Task OneTranscriptProducesOneAgentResponse()
    {
        var clients = new FakeClients { Transcript = "How are you?", Response = "Ready to debug!" };
        var result = await Provider(clients).RespondAsync(new byte[] { 1, 2 }, "turn", CancellationToken.None);
        Assert.Equal("Microsoft Foundry", result.Provider);
        Assert.Equal("How are you?", result.Transcript);
        Assert.Equal("Ready to debug!", result.Response);
        Assert.Equal(1, clients.Transcriptions);
        Assert.Equal(1, clients.AgentCalls);
        Assert.True(result.TranscriptionMs >= 0);
        Assert.True(result.AgentMs >= 0);
    }

    [Theory]
    [InlineData("4", "exact")]
    [InlineData("0", "latest")]
    public async Task ConnectedAgentUsesConfiguredVersionResolutionAndSharedSpeechPipeline(
        string requestedVersion, string resolutionStrategy)
    {
        var spans = new List<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == VoiceConversation.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = spans.Add
        };
        ActivitySource.AddActivityListener(listener);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Voice:Foundry:AgentName"] = "sample-agent",
            ["Voice:Foundry:AgentVersion"] = requestedVersion,
            ["Voice:Foundry:TtsDeployment"] = "tts-demo"
        }).Build();
        var clients = new FakeClients { Transcript = "current weather question" };
        var connected = new FakeConnectedAgent();
        var speech = new FakeSpeechSynthesizer();
        var provider = new FoundryVoiceConversationProvider(clients, clients, config, speech,
            connectedAgent: connected);

        var result = await provider.RespondAsync(new byte[] { 1 }, "turn", CancellationToken.None,
            VoiceAgentMode.Connected);

        Assert.Equal("connected answer", result.Response);
        Assert.Equal(1, clients.Transcriptions);
        Assert.Equal(0, clients.AgentCalls);
        Assert.Equal("current weather question", connected.Transcript);
        Assert.Equal("connected answer", speech.Text);
        Assert.Equal("generated", result.SpeechStatus);
        Assert.True(SpeechWav.IsValid(result.Audio!));
        var agentSpan = Assert.Single(spans, span => span.OperationName == "voice.agent");
        Assert.Equal("connected", agentSpan.GetTagItem("voice.agent.mode"));
        Assert.Equal("sample-agent", agentSpan.GetTagItem("voice.agent.name"));
        Assert.Equal(requestedVersion, agentSpan.GetTagItem("voice.agent.version"));
        Assert.Equal(requestedVersion, agentSpan.GetTagItem("voice.agent.requested_version"));
        Assert.Equal(resolutionStrategy, agentSpan.GetTagItem("voice.agent.version_resolution"));
        Assert.Equal(resolutionStrategy == "exact" ? requestedVersion : null,
            agentSpan.GetTagItem("voice.agent.resolved_version"));
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("latest")]
    [InlineData("4.1")]
    public async Task ConnectedAgentRejectsInvalidVersionBeforeTranscription(string version)
    {
        var clients = new FakeClients();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Voice:Foundry:AgentName"] = "sample-agent",
            ["Voice:Foundry:AgentVersion"] = version
        }).Build();
        var provider = new FoundryVoiceConversationProvider(clients, clients, configuration,
            connectedAgent: new FakeConnectedAgent());

        var error = await Assert.ThrowsAsync<VoiceProviderException>(() =>
            provider.RespondAsync(new byte[] { 1 }, "turn", CancellationToken.None, VoiceAgentMode.Connected));

        Assert.Equal("connected_agent_version_invalid", error.Code);
        Assert.Equal(0, clients.Transcriptions);
        Assert.Equal(0, clients.AgentCalls);
    }

    [Fact]
    public async Task ConnectedAgentMissingConfigurationFailsBeforeTranscriptionWithoutClassicFallback()
    {
        var clients = new FakeClients();
        var provider = new FoundryVoiceConversationProvider(clients, clients,
            new ConfigurationBuilder().Build(), connectedAgent: new FakeConnectedAgent());
        var error = await Assert.ThrowsAsync<VoiceProviderException>(() =>
            provider.RespondAsync(new byte[] { 1 }, "turn", CancellationToken.None,
                VoiceAgentMode.Connected));
        Assert.Equal("connected_agent_not_configured", error.Code);
        Assert.Equal(0, clients.Transcriptions);
        Assert.Equal(0, clients.AgentCalls);
    }

    [Fact]
    public async Task StageTelemetryDoesNotContainConversationContent()
    {
        var spans = new List<(string Name, string Tags)>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == VoiceConversation.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity => spans.Add((activity.OperationName,
                string.Join(",", activity.TagObjects.Select(tag => $"{tag.Key}={tag.Value}"))))
        };
        ActivitySource.AddActivityListener(listener);
        var clients = new FakeClients { Transcript = "private-transcript-marker", Response = "private-response-marker" };
        await Provider(clients).RespondAsync(new byte[] { 1 }, "turn", CancellationToken.None);
        Assert.Contains(spans, span => span.Name == "voice.transcription");
        Assert.Contains(spans, span => span.Name == "voice.agent");
        Assert.DoesNotContain(spans, span => span.Tags.Contains("private-", StringComparison.Ordinal));
    }

    [Fact]
    public async Task EmptyTranscriptDoesNotReachAgent()
    {
        var clients = new FakeClients { Transcript = " " };
        var error = await Assert.ThrowsAsync<VoiceProviderException>(() =>
            Provider(clients).RespondAsync(new byte[] { 1 }, "turn", CancellationToken.None));
        Assert.Equal("empty_transcription", error.Code);
        Assert.Equal(0, clients.AgentCalls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProviderFailureDoesNotFallBack(bool failTranscription)
    {
        var clients = new FakeClients { FailTranscription = failTranscription, FailAgent = !failTranscription };
        await Assert.ThrowsAsync<VoiceProviderException>(() =>
            Provider(clients).RespondAsync(new byte[] { 1 }, "turn", CancellationToken.None));
        Assert.Equal(failTranscription ? 0 : 1, clients.AgentCalls);
    }

    [Fact]
    public async Task AgentFailureRetainsTranscriptWithoutPuttingItInExceptionDiagnostics()
    {
        var clients = new FakeClients { Transcript = "private-transcript-marker", FailAgent = true };
        var error = await Assert.ThrowsAsync<VoiceProviderException>(() =>
            Provider(clients).RespondAsync(new byte[] { 1 }, "turn", CancellationToken.None));
        Assert.Equal(clients.Transcript, error.Transcript);
        Assert.Equal("agent", error.Stage);
        Assert.DoesNotContain("private-", error.ToString());
    }
    [Fact]
    public async Task CancellationIsPropagated()
    {
        var clients = new FakeClients();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Provider(clients).RespondAsync(new byte[] { 1 }, "turn", cancellation.Token));
        Assert.Equal(0, clients.AgentCalls);
    }

    private static FoundryVoiceConversationProvider Provider(FakeClients clients) =>
        new(clients, clients, new ConfigurationBuilder().Build());

    [Fact]
    public async Task ConfiguredSpeechIsSequencedAndInstrumentedWithoutContent()
    {
        var spans = new List<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == VoiceConversation.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = spans.Add
        };
        ActivitySource.AddActivityListener(listener);
        var config = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Voice:Foundry:TtsDeployment"] = "tts-demo" }).Build();
        var clients = new FakeClients { Response = "private-response-marker" };
        var provider = new FoundryVoiceConversationProvider(clients, clients, config, clients);
        var result = await provider.RespondAsync(new byte[] { 1 }, "turn", CancellationToken.None);
        Assert.Equal("generated", result.SpeechStatus);
        Assert.True(SpeechWav.IsValid(result.Audio!));
        Assert.True(result.SynthesisMs >= 0);
        var speech = Assert.Single(spans, a => a.OperationName == "voice.synthesis");
        Assert.Equal("text_to_speech", speech.GetTagItem("voice.operation"));
        Assert.DoesNotContain("private-response-marker", string.Join(",", speech.TagObjects));
        Assert.Empty(speech.Events);
    }

    [Fact]
    public async Task SpeechFailurePreservesTextWithoutClaimingSuccessfulSpeech()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Voice:Foundry:TtsDeployment"] = "tts-demo" }).Build();
        var clients = new FakeClients { FailSpeech = true };
        var provider = new FoundryVoiceConversationProvider(clients, clients, config, clients);
        var result = await provider.RespondAsync(new byte[] { 1 }, "turn", CancellationToken.None);
        Assert.Equal("failed", result.SpeechStatus);
        Assert.Null(result.Audio);
        Assert.Equal(clients.Transcript, result.Transcript);
        Assert.Equal(clients.Response, result.Response);
        Assert.Equal("provider_error", result.SpeechError!.Code);
        Assert.Equal("synthesis", result.SpeechError.Stage);
        Assert.Equal(1, clients.AgentCalls);
    }

    [Theory]
    [InlineData("speech_audio_too_large", "failed")]
    [InlineData("unsupported_speech_format", "failed")]
    [InlineData("authentication_failed", "not_run")]
    [InlineData("provider_timeout", "not_run")]
    public async Task SpeechFailuresRetainTextAndRecordSafeStageAndLog(string code, string validation)
    {
        var spans = new List<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == VoiceConversation.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = spans.Add
        };
        ActivitySource.AddActivityListener(listener);
        var config = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Voice:Foundry:TtsDeployment"] = "tts-demo" }).Build();
        var clients = new FakeClients
        {
            Transcript = "private-transcript-marker",
            Response = "private-response-marker",
            FailSpeech = true,
            SpeechErrorCode = code
        };
        var logger = new SafeLogger();
        var result = await new FoundryVoiceConversationProvider(clients, clients, config, clients, logger)
            .RespondAsync(new byte[] { 1 }, "synthetic-turn", CancellationToken.None);
        Assert.Equal(clients.Response, result.Response);
        Assert.Equal(clients.Transcript, result.Transcript);
        Assert.Equal(code, result.SpeechError!.Code);
        Assert.Equal("failed", result.SpeechStatus);
        Assert.Null(result.Audio);
        Assert.Equal(1, clients.Transcriptions);
        Assert.Equal(1, clients.AgentCalls);
        var synthesis = Assert.Single(spans, a => a.OperationName == "voice.synthesis");
        Assert.Equal(ActivityStatusCode.Error, synthesis.Status);
        Assert.Equal(code, synthesis.GetTagItem("voice.failure_reason"));
        Assert.Equal(validation, synthesis.GetTagItem("voice.output_audio.validation"));
        Assert.DoesNotContain("private-", string.Join(",", synthesis.TagObjects));
        Assert.Single(logger.Messages);
        Assert.DoesNotContain("private-", logger.Messages[0]);
    }

    private sealed class SafeLogger : ILogger<FoundryVoiceConversationProvider>
    {
        internal readonly List<string> Messages = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<TState>(LogLevel level, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Assert.Null(exception);
            Messages.Add(formatter(state, exception));
        }
    }

    private sealed class FakeConnectedAgent : IConnectedVoiceAgent
    {
        internal string? Transcript { get; private set; }

        public Task<string> RespondAsync(string transcript, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Transcript = transcript;
            return Task.FromResult("connected answer");
        }
    }

    private sealed class FakeSpeechSynthesizer : IVoiceSynthesizer
    {
        internal string? Text { get; private set; }

        public Task<SpeechAudio> SynthesizeAsync(string text, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Text = text;
            return Task.FromResult(new SpeechAudio(SpeechWav.Encode([0, 0])));
        }
    }

    private sealed class FakeClients : IVoiceTranscriber, IVoiceAgent, IVoiceSynthesizer
    {
        public string Transcript { get; init; } = "hello";
        public string Response { get; init; } = "hello";
        public bool FailTranscription { get; init; }
        public bool FailAgent { get; init; }
        public bool FailSpeech { get; init; }
        public string SpeechErrorCode { get; init; } = "provider_error";
        public int Transcriptions { get; private set; }
        public int AgentCalls { get; private set; }
        public Task<SpeechAudio> SynthesizeAsync(string text, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (FailSpeech) throw new VoiceProviderException(SpeechErrorCode, 503);
            Assert.Equal(1, AgentCalls);
            return Task.FromResult(new SpeechAudio(SpeechWav.Encode(new byte[] { 0, 0 })));
        }

        public Task<string> TranscribeAsync(ReadOnlyMemory<byte> wav, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Transcriptions++;
            if (FailTranscription) throw new VoiceProviderException("provider_error", 503);
            return Task.FromResult(Transcript);
        }

        public Task<string> RespondAsync(string transcript, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            AgentCalls++;
            if (FailAgent) throw new VoiceProviderException("provider_error", 503);
            return Task.FromResult(Response);
        }
    }
}
