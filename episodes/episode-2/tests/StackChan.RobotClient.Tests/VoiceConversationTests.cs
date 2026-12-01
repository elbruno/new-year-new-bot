// Goal: Verify bounded simulated voice turns without robot hardware.
// Responsibilities: Exercise HTTP validation, provider failure, cancellation, and console bridging.
// How it works: Synthetic WAV data and in-process loopback services replace real devices.
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StackChan.RobotClient;
using StackChan.RobotHub;
using Xunit;

namespace StackChan.RobotClient.Tests;

public sealed class VoiceConversationTests
{
    [Fact]
    public async Task ValidWavReturnsSimulatedResponseAndTrace()
    {
        var spans = new List<string>();
        var modes = new List<string?>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == VoiceConversation.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity =>
            {
                spans.Add(activity.OperationName);
                if (activity.OperationName == "voice.turn")
                    modes.Add(activity.GetTagItem("voice.agent.mode") as string);
            }
        };
        ActivitySource.AddActivityListener(listener);
        await using var server = await StartAsync(new MockVoiceConversationProvider());
        using var response = await PostAsync(server.Client, MicrophoneWav.Encode(new byte[480000]));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<StackChan.RobotHub.VoiceTurnResponse>();
        Assert.NotNull(body);
        Assert.Equal("Mock (simulated)", body.Provider);
        Assert.True(body.AudioReceived);
        Assert.Equal("simulated transcript", body.Transcript);
        Assert.Equal("simulated robot response", body.Response);
        Assert.Equal("classic", Assert.Single(modes));
        Assert.True(Guid.TryParseExact(body.TurnId, "N", out _));
        Assert.Contains("voice.turn", spans);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task RejectsInvalidAndOversizedAudio()
    {
        await using var server = await StartAsync(new MockVoiceConversationProvider());
        byte[] wav = MicrophoneWav.Encode([0, 0]);
        wav[24] = 0;
        using var invalid = await PostAsync(server.Client, wav);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var oversized = await PostAsync(server.Client, new byte[480045]);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, oversized.StatusCode);
        using var streaming = new StreamingContent(new byte[480045]);
        using var streamed = await server.Client.PostAsync("/api/conversation", streaming);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, streamed.StatusCode);
        using var wrongType = await server.Client.PostAsync("/api/conversation", new ByteArrayContent(wav));
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, wrongType.StatusCode);
    }

    [Fact]
    public async Task ConnectedModeDoesNotFallBackToMockAndInvalidModeIsRejected()
    {
        await using var server = await StartAsync(new MockVoiceConversationProvider());
        using var connected = await PostAsync(server.Client, MicrophoneWav.Encode([0, 0]),
            agentMode: "Connected");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, connected.StatusCode);
        string body = await connected.Content.ReadAsStringAsync();
        Assert.Contains("connected_agent_requires_foundry", body);
        Assert.DoesNotContain("simulated robot response", body);

        using var invalid = await PostAsync(server.Client, MicrophoneWav.Encode([0, 0]),
            agentMode: "latest");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Contains("invalid_agent_mode", await invalid.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ProviderErrorsAreSanitized()
    {
        await using var server = await StartAsync(new FailingProvider());
        using var response = await PostAsync(server.Client, MicrophoneWav.Encode([0, 0]));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.DoesNotContain("private", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task SpeechFailureReturnsSuccessfulTextWithExplicitFailedSpeechAndErrorTrace()
    {
        var spans = new List<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == VoiceConversation.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = spans.Add
        };
        ActivitySource.AddActivityListener(listener);
        await using var server = await StartAsync(new PartialSpeechProvider());
        using var response = await PostAsync(server.Client, MicrophoneWav.Encode(new byte[32]));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<StackChan.RobotHub.VoiceTurnResponse>();
        Assert.Equal("synthetic response", body!.Response);
        Assert.Equal("synthetic transcript", body.Transcript);
        Assert.Equal("failed", body.SpeechStatus);
        Assert.Null(body.Audio);
        Assert.Equal("speech_audio_too_large", body.SpeechError!.Code);
        var turn = Assert.Single(spans, a => a.OperationName == "voice.turn");
        Assert.Equal(ActivityStatusCode.Error, turn.Status);
        Assert.Equal(76, turn.GetTagItem("voice.input_audio.bytes"));
        Assert.Equal(1.0, turn.GetTagItem("voice.input_audio.duration_ms"));
        Assert.Equal("speech_audio_too_large", turn.GetTagItem("voice.outcome"));
        Assert.DoesNotContain("synthetic transcript", string.Join(",", turn.TagObjects));
    }

    [Fact]
    public async Task ClientCancellationReachesProvider()
    {
        var provider = new WaitingProvider();
        await using var server = await StartAsync(provider);
        using var cancellation = new CancellationTokenSource();
        Task<HttpResponseMessage> request = PostAsync(server.Client, MicrophoneWav.Encode([0, 0]), cancellation.Token);
        await provider.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
        await provider.Canceled.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task DeadlineReturnsTimeoutAndCancelsProvider()
    {
        var provider = new WaitingProvider();
        await using var server = await StartAsync(provider);
        using var response = await PostAsync(server.Client, MicrophoneWav.Encode([0, 0]));
        Assert.Equal(HttpStatusCode.GatewayTimeout, response.StatusCode);
        await provider.Canceled.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task ConnectedDeadlineUsesConfiguredBudgetAndCancelsProvider()
    {
        var provider = new WaitingProvider();
        await using var server = await StartAsync(provider,
            new Dictionary<string, string?> { ["Voice:ConnectedTimeoutSeconds"] = "1" });
        using var response = await PostAsync(server.Client, MicrophoneWav.Encode([0, 0]),
            agentMode: "Connected");
        Assert.Equal(HttpStatusCode.GatewayTimeout, response.StatusCode);
        await provider.Canceled.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void ConnectedTimeoutIsLongerThanClassicAndBounded()
    {
        var configuration = new ConfigurationBuilder().Build();
        Assert.Equal(TimeSpan.FromSeconds(30),
            VoiceConversation.RequestTimeout(VoiceAgentMode.Classic, configuration));
        Assert.Equal(TimeSpan.FromSeconds(45),
            VoiceConversation.RequestTimeout(VoiceAgentMode.Connected, configuration));

        var invalid = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Voice:ConnectedTimeoutSeconds"] = "46"
            }).Build();
        Assert.Throws<InvalidOperationException>(() =>
            VoiceConversation.RequestTimeout(VoiceAgentMode.Connected, invalid));
    }

    [Theory]
    [InlineData("canceled", true, true)]
    [InlineData("no_speech", false, true)]
    [InlineData("completed", false, true)]
    [InlineData("completed", true, false)]
    public async Task ConsoleNeverUploadsUnusableCapture(string state, bool speech, bool available)
    {
        bool downloaded = false;
        using var http = new HttpClient(new Handler((_, _) => throw new Exception("Unexpected upload")))
        { BaseAddress = new Uri("http://localhost/") };
        var result = await VoiceTurn.RunAsync(_ => Task.FromResult(Capture(state, speech, available)),
            (_, _) => { downloaded = true; throw new Exception("Unexpected download"); }, http, CancellationToken.None);
        Assert.Null(result);
        Assert.False(downloaded);
    }

    [Fact]
    public async Task ConsoleDownloadsAndUploadsExactlyOneCompletedCapture()
    {
        int requests = 0;
        using var http = new HttpClient(new Handler(async (request, token) =>
        {
            requests++;
            Assert.Equal("/api/conversation", request.RequestUri!.AbsolutePath);
            Assert.Equal("Classic", Assert.Single(request.Headers.GetValues("X-StackChan-Agent-Mode")));
            Assert.Equal("audio/wav", request.Content!.Headers.ContentType!.MediaType);
            Assert.Equal(MicrophoneWav.Encode([0, 0]), await request.Content.ReadAsByteArrayAsync(token));
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new VoiceTurnResponse("turn", "Mock (simulated)", true, "simulated transcript", "simulated response"))
            };
        })) { BaseAddress = new Uri("http://localhost/") };
        var result = await VoiceTurn.RunAsync(_ => Task.FromResult(Capture("completed", true, true)),
            (capture, _) => Task.FromResult(new MicrophonePcm(capture.BootId, capture.RequestId, 16000, 1, 16, [0, 0])),
            http, CancellationToken.None);
        Assert.Equal("Mock (simulated)", result!.Provider);
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task ConsolePassesConnectedModeWithoutChangingTheAudioContract()
    {
        int requests = 0;
        using var http = new HttpClient(new Handler((request, _) =>
        {
            requests++;
            Assert.Equal("Connected", Assert.Single(request.Headers.GetValues("X-StackChan-Agent-Mode")));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new VoiceTurnResponse(
                    "turn", "Microsoft Foundry", true, "synthetic transcript", "synthetic response"))
            });
        })) { BaseAddress = new Uri("http://localhost/") };
        var result = await VoiceTurn.RunAsync(_ => Task.FromResult(Capture("completed", true, true)),
            (capture, _) => Task.FromResult(new MicrophonePcm(capture.BootId, capture.RequestId, 16000, 1, 16, [0, 0])),
            http, CancellationToken.None, VoiceAgentMode.Connected);
        Assert.Equal("synthetic response", result!.Response);
        Assert.Equal(1, requests);
    }

    [Fact]
    public void ConsoleBackendTimeoutKeepsClassicUnchangedAndLeavesConnectedResponseGrace()
    {
        Assert.Equal(TimeSpan.FromSeconds(35),
            VoiceTurn.BackendTimeout(VoiceAgentMode.Classic, 45));
        Assert.Equal(TimeSpan.FromSeconds(50),
            VoiceTurn.BackendTimeout(VoiceAgentMode.Connected, 45));
    }

    [Fact]
    public async Task ConnectedConsoleDeadlineReturnsTimeoutWithoutRetry()
    {
        int requests = 0;
        using var http = new HttpClient(new Handler(async (_, token) =>
        {
            requests++;
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            throw new InvalidOperationException();
        }))
        {
            BaseAddress = new Uri("http://localhost/"),
            Timeout = Timeout.InfiniteTimeSpan
        };
        var error = await Assert.ThrowsAsync<VoiceBackendException>(() => VoiceTurn.RunAsync(
            _ => Task.FromResult(Capture("completed", true, true)),
            (capture, _) => Task.FromResult(new MicrophonePcm(capture.BootId, capture.RequestId, 16000, 1, 16, [0, 0])),
            http, CancellationToken.None, VoiceAgentMode.Connected, connectedTimeoutSeconds: 1));
        Assert.Contains("HTTP 504", error.Message);
        Assert.Contains("provider_timeout", error.Message);
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task ConsoleReportsBackendFailureWithoutRetry()
    {
        int requests = 0;
        using var http = new HttpClient(new Handler((_, _) =>
        {
            requests++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        })) { BaseAddress = new Uri("http://localhost/") };
        var error = await Assert.ThrowsAsync<VoiceBackendException>(() => VoiceTurn.RunAsync(
            _ => Task.FromResult(Capture("completed", true, true)),
            (capture, _) => Task.FromResult(new MicrophonePcm(capture.BootId, capture.RequestId, 16000, 1, 16, [0, 0])),
            http, CancellationToken.None));
        Assert.Contains("503", error.Message);
        Assert.Equal(1, requests);
    }

    [Theory]
    [InlineData("empty_agent_response", "agent", "Agent", "empty_agent_response")]
    [InlineData("invalid_speech_audio", "synthesis", "Text to Speech", "invalid_speech_audio")]
    [InlineData("private-token-marker", "private-stage-marker", "Voice backend", "unknown_error")]
    public async Task ConsoleParsesBoundedStructuredErrorsWithoutExposingProviderPayload(
        string code, string stage, string label, string safeCode)
    {
        int requests = 0;
        using var http = new HttpClient(new Handler((_, _) =>
        {
            requests++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway)
            { Content = JsonContent.Create(new { error = code, stage, message = "private-provider-marker" }) });
        }))
        { BaseAddress = new("http://localhost/") };
        var error = await Assert.ThrowsAsync<VoiceBackendException>(() => VoiceTurn.RunAsync(
            _ => Task.FromResult(Capture("completed", true, true)),
            (capture, _) => Task.FromResult(new MicrophonePcm(capture.BootId, capture.RequestId, 16000, 1, 16, [0, 0])),
            http, CancellationToken.None));
        Assert.Contains("HTTP 502", error.Message);
        Assert.Contains(label, error.Message);
        Assert.Contains(safeCode, error.Message);
        Assert.DoesNotContain("private-", error.ToString());
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task ConsoleRejectsOversizedErrorBodyWithoutRetry()
    {
        int requests = 0;
        using var http = new HttpClient(new Handler((_, _) =>
        {
            requests++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway)
            { Content = new StringContent(new string('x', 8193)) });
        }))
        { BaseAddress = new("http://localhost/") };
        await Assert.ThrowsAsync<VoiceBackendException>(() => VoiceTurn.RunAsync(
            _ => Task.FromResult(Capture("completed", true, true)),
            (capture, _) => Task.FromResult(new MicrophonePcm(capture.BootId, capture.RequestId, 16000, 1, 16, [0, 0])),
            http, CancellationToken.None));
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task ConsoleRetainsAvailableErrorTranscriptOutsideExceptionDiagnostics()
    {
        using var http = new HttpClient(new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway)
        {
            Content = JsonContent.Create(new { error = "empty_agent_response", stage = "agent", transcript = "private-transcript-marker" })
        })))
        { BaseAddress = new("http://localhost/") };
        var error = await Assert.ThrowsAsync<VoiceBackendException>(() => VoiceTurn.RunAsync(
            _ => Task.FromResult(Capture("completed", true, true)),
            (capture, _) => Task.FromResult(new MicrophonePcm(capture.BootId, capture.RequestId, 16000, 1, 16, [0, 0])),
            http, CancellationToken.None));
        Assert.Equal("private-transcript-marker", error.Transcript);
        Assert.DoesNotContain("private-", error.ToString());
    }

    [Fact]
    public async Task ConsoleKeepsTextButRejectsMalformedSpeechBeforeUpload()
    {
        using var http = new HttpClient(new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new VoiceTurnResponse("turn", "Microsoft Foundry", true, "synthetic transcript",
            "synthetic response", Audio: new SpeechAudio([1, 2]), SpeechStatus: "generated"))
        })))
        { BaseAddress = new("http://localhost/") };
        var result = await VoiceTurn.RunAsync(_ => Task.FromResult(Capture("completed", true, true)),
            (capture, _) => Task.FromResult(new MicrophonePcm(capture.BootId, capture.RequestId, 16000, 1, 16, [0, 0])),
            http, CancellationToken.None);
        Assert.Equal("failed", result!.SpeechStatus);
        Assert.Equal("malformed_speech_wav", result.SpeechError!.Code);
        Assert.Equal("synthetic response", result.Response);
        Assert.Null(result.Audio);
    }

    [Fact]
    public async Task ConsolePropagatesCancellationWithoutDownloading()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        using var http = new HttpClient(new Handler((_, _) => throw new Exception("Unexpected upload")))
        { BaseAddress = new Uri("http://localhost/") };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => VoiceTurn.RunAsync(
            token => Task.FromCanceled<MicrophoneCaptureReceipt>(token),
            (_, _) => throw new Exception("Unexpected download"), http, cancellation.Token));
    }

    private static MicrophoneCaptureReceipt Capture(string state, bool speech, bool available) =>
        new(1, 42, 7, 15000, 16000, 1, 16, state, 2, null, available, 1, "smart", "local", speech);

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, byte[] wav,
        CancellationToken token = default, string? agentMode = null)
    {
        using var content = new ByteArrayContent(wav);
        content.Headers.ContentType = new("audio/wav");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/conversation") { Content = content };
        if (agentMode is not null) request.Headers.Add("X-StackChan-Agent-Mode", agentMode);
        return await client.SendAsync(request, token);
    }

    private static async Task<TestServer> StartAsync(IVoiceConversationProvider provider,
        Dictionary<string, string?>? configuration = null)
    {
        var builder = WebApplication.CreateSlimBuilder();
        if (configuration is not null)
            builder.Configuration.AddInMemoryCollection(configuration);
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddSingleton(provider);
        var app = builder.Build();
        app.MapVoiceConversation();
        await app.StartAsync();
        string address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        return new TestServer(app, new HttpClient { BaseAddress = new Uri(address) });
    }

    private sealed record TestServer(WebApplication App, HttpClient Client) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await App.DisposeAsync();
        }
    }

    private sealed class FailingProvider : IVoiceConversationProvider
    {
        public Task<StackChan.RobotHub.VoiceTurnResponse> RespondAsync(ReadOnlyMemory<byte> wav, string turnId,
            CancellationToken token, VoiceAgentMode agentMode = VoiceAgentMode.Classic) =>
            throw new InvalidOperationException("private content");
    }

    private sealed class PartialSpeechProvider : IVoiceConversationProvider
    {
        public Task<StackChan.RobotHub.VoiceTurnResponse> RespondAsync(ReadOnlyMemory<byte> wav, string turnId,
            CancellationToken token, VoiceAgentMode agentMode = VoiceAgentMode.Classic) =>
            Task.FromResult(new StackChan.RobotHub.VoiceTurnResponse(turnId, "Microsoft Foundry", true,
                "synthetic transcript", "synthetic response", SpeechStatus: "failed",
                SpeechError: new("speech_audio_too_large", "synthesis", 502, VoiceErrors.Explain("speech_audio_too_large"))));
    }
    private sealed class WaitingProvider : IVoiceConversationProvider
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Canceled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<StackChan.RobotHub.VoiceTurnResponse> RespondAsync(ReadOnlyMemory<byte> wav, string turnId,
            CancellationToken token, VoiceAgentMode agentMode = VoiceAgentMode.Classic)
        {
            Started.SetResult();
            try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
            finally { Canceled.TrySetResult(); }
            throw new InvalidOperationException();
        }
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => send(request, token);
    }

    private sealed class StreamingContent : HttpContent
    {
        private readonly byte[] data;
        public StreamingContent(byte[] data)
        {
            this.data = data;
            Headers.ContentType = new("audio/wav");
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            stream.WriteAsync(data).AsTask();

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
