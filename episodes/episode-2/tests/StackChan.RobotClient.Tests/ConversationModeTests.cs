// Goal: Verify continuous voice turns and keyboard controls without cloud or robot access.
// Responsibilities: Cover fresh gestures, half-duplex, cancellation settlement, STOP and no replay.
// How it works: Stateful synthetic HTTP handlers and one injected key queue drive the real controller.
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using StackChan.RobotClient;
using Xunit;

namespace StackChan.RobotClient.Tests;

public sealed class ConversationModeTests
{
    [Fact]
    public async Task TwoTurnsNeedTwoNewGesturesAndDoNotReprocessCompletedCaptures()
    {
        using var rig = new Rig();
        int waits = 0;
        rig.OnOutput = text =>
        {
            if (text == "Ready for another conversation.")
            {
                if (++waits <= 2) rig.LongPress();
                else rig.Keys.Enqueue(ConsoleKey.Escape);
            }
        };
        await rig.RunAsync();
        Assert.Equal(2, rig.BackendCalls);
        Assert.Equal(2, rig.Downloads);
        Assert.Equal(2, rig.Uploads);
        Assert.Equal(2, rig.VisualStarts);
        Assert.Equal(2, rig.VisualEnds);
        Assert.Equal(new uint[] { 1, 2 }, rig.DownloadedIds);
        Assert.Equal(0, rig.StopPosts);
        Assert.Contains(rig.Output, text => text.StartsWith("Playback completed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CompletedCaptureAtEntryIsNotReprocessedWithoutNewLongPress()
    {
        using var rig = new Rig();
        rig.Current = Rig.Capture(9, "completed");
        rig.OnOutput = text => { if (text == "Waiting for Long Press...") rig.Keys.Enqueue(ConsoleKey.Escape); };
        await rig.RunAsync();
        Assert.Equal(0, rig.Downloads);
        Assert.Equal(0, rig.BackendCalls);
    }

    [Fact]
    public async Task NoSpeechAndBackendFailureAllowAnotherIndependentSuccessfulTurn()
    {
        using var rig = new Rig { FailFirstBackend = true };
        int waits = 0;
        rig.OnOutput = text =>
        {
            if (text != "Waiting for Long Press...") return;
            if (++waits == 1) rig.LongPress("no_speech");
            else if (waits <= 3) rig.LongPress();
            else rig.Keys.Enqueue(ConsoleKey.Escape);
        };
        await rig.RunAsync();
        Assert.Equal(2, rig.Downloads);
        Assert.Equal(2, rig.BackendCalls);
        Assert.Equal(1, rig.Uploads);
        Assert.Equal(2, rig.VisualStarts);
        Assert.Equal(2, rig.VisualEnds);
        Assert.Contains(rig.Output, text => text.Contains("no_speech", StringComparison.Ordinal));
        Assert.Contains(rig.Output, text => text.Contains("empty_agent_response", StringComparison.Ordinal));
        Assert.Contains(rig.Output, text => text.StartsWith("Playback completed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task FailedCaptureReportsFirmwareReasonAndAllowsNextTurn()
    {
        using var rig = new Rig();
        int waits = 0;
        rig.OnOutput = text =>
        {
            if (text != "Waiting for Long Press...") return;
            if (++waits == 1) rig.LongPress("failed");
            else if (waits == 2) rig.LongPress();
            else rig.Keys.Enqueue(ConsoleKey.Escape);
        };
        await rig.RunAsync();
        Assert.Contains(rig.Output, text => text.Contains("microphone_timeout", StringComparison.Ordinal));
        Assert.Equal(1, rig.Uploads);
    }

    [Fact]
    public async Task VisualFailureDoesNotPreventIdentityBoundSpeech()
    {
        using var rig = new Rig { RejectVisual = true, UploadVisualWarning = "interaction_visual_expired" };
        int waits = 0;
        rig.OnOutput = text =>
        {
            if (text != "Waiting for Long Press...") return;
            if (++waits == 1) rig.LongPress();
            else rig.Keys.Enqueue(ConsoleKey.Escape);
        };
        await rig.RunAsync();
        Assert.Equal(1, rig.Uploads);
        Assert.Contains(rig.Output, text => text.Contains("interaction_visual_expired", StringComparison.Ordinal));
        Assert.Contains(rig.Output, text => text.StartsWith("Playback completed", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(ConsoleKey.C)]
    [InlineData(ConsoleKey.Escape)]
    public async Task MicrophoneControlsCancelByIdentityAndObserveSettlement(ConsoleKey key)
    {
        using var rig = new Rig { AutoCompleteCapture = false };
        int waits = 0;
        rig.OnOutput = text =>
        {
            if (text == "Waiting for Long Press...")
            {
                if (++waits == 1) rig.LongPress();
                else rig.Keys.Enqueue(ConsoleKey.Escape);
            }
            if (text == "Listening...") rig.Keys.Enqueue(key);
        };
        await rig.RunAsync();
        Assert.Equal(1, rig.MicrophoneCancelPosts);
        Assert.True(rig.MicrophoneCancelReads >= 2);
        Assert.Equal(0, rig.BackendCalls);
        Assert.Equal(0, rig.StopPosts);
        Assert.Contains(rig.Output, text => text.Contains("Microphone cancellation settled: canceled", StringComparison.Ordinal));
        Assert.Equal(key == ConsoleKey.C ? 2 : 1, waits);
    }

    [Theory]
    [InlineData(ConsoleKey.C)]
    [InlineData(ConsoleKey.Escape)]
    public async Task PlaybackControlsWaitBeyond202AndCAllowsAnotherConversation(ConsoleKey key)
    {
        using var rig = new Rig { HoldFirstPlayback = true };
        int waits = 0;
        rig.OnFirstPlayback = () => rig.Keys.Enqueue(key);
        rig.OnOutput = text =>
        {
            if (text != "Waiting for Long Press...") return;
            if (++waits <= (key == ConsoleKey.C ? 2 : 1)) rig.LongPress();
            else rig.Keys.Enqueue(ConsoleKey.Escape);
        };
        await rig.RunAsync();
        Assert.Equal(1, rig.AudioCancelPosts);
        Assert.True(rig.AudioCancelReads >= 2);
        Assert.False(rig.AudioActive);
        Assert.Equal(key == ConsoleKey.C ? 2 : 1, rig.Uploads);
        Assert.Equal(0, rig.StopPosts);
    }

    [Theory]
    [InlineData(ConsoleKey.C)]
    [InlineData(ConsoleKey.Escape)]
    [InlineData(ConsoleKey.S)]
    public async Task BackendControlsPreventSubsequentSpeechUploadWithoutClaimingRemoteCancellation(ConsoleKey key)
    {
        using var rig = new Rig { HoldBackend = true };
        rig.OnBackend = () => rig.Keys.Enqueue(key);
        int waits = 0;
        rig.OnOutput = text =>
        {
            if (text != "Waiting for Long Press...") return;
            if (++waits == 1) rig.LongPress();
            else rig.Keys.Enqueue(ConsoleKey.Escape);
        };
        await rig.RunAsync();
        Assert.Equal(1, rig.BackendCalls);
        Assert.True(rig.BackendCanceled);
        Assert.Equal(0, rig.Uploads);
        Assert.Equal(key == ConsoleKey.S ? 1 : 0, rig.StopPosts);
        if (key == ConsoleKey.C)
            Assert.Contains(rig.Output, text => text.Contains("billing cancellation is not confirmed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GlobalStopDuringPlaybackExitsWithoutOrdinaryCancelOrRecovery()
    {
        using var rig = new Rig { HoldFirstPlayback = true };
        rig.OnFirstPlayback = () => rig.Keys.Enqueue(ConsoleKey.S);
        rig.OnOutput = text => { if (text == "Waiting for Long Press...") rig.LongPress(); };
        await rig.RunAsync();
        Assert.Equal(1, rig.StopPosts);
        Assert.Equal(0, rig.AudioCancelPosts);
        Assert.Equal(1, rig.Uploads);
        Assert.Contains(rig.Output, text => text.Contains("Global STOP: confirmed (HTTP 200)", StringComparison.Ordinal));
        Assert.Contains(rig.Output, text => text.Contains("STOP was not cleared", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GlobalStopIsAlsoAvailableWhileWaitingOrRecording(bool recording)
    {
        using var rig = new Rig { AutoCompleteCapture = false };
        rig.OnOutput = text =>
        {
            if (text == "Waiting for Long Press...")
            {
                if (recording) rig.LongPress();
                else rig.Keys.Enqueue(ConsoleKey.S);
            }
            if (text == "Listening...") rig.Keys.Enqueue(ConsoleKey.S);
        };
        await rig.RunAsync();
        Assert.Equal(1, rig.StopPosts);
        Assert.Equal(0, rig.MicrophoneCancelPosts);
        Assert.Equal(0, rig.BackendCalls);
        Assert.Equal(0, rig.Uploads);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UncertainPlaybackOrCaptureCancellationStopsModeWithoutReplay(bool playback)
    {
        using var rig = new Rig
        {
            HoldFirstPlayback = playback,
            AutoCompleteCapture = playback,
            RejectCancellation = true
        };
        rig.OnFirstPlayback = () => rig.Keys.Enqueue(ConsoleKey.C);
        int waits = 0;
        rig.OnOutput = text =>
        {
            if (text == "Waiting for Long Press...") { waits++; rig.LongPress(); }
            if (!playback && text == "Listening...") rig.Keys.Enqueue(ConsoleKey.C);
        };
        await rig.RunAsync();
        Assert.Equal(1, waits);
        Assert.Contains(rig.Output, text => text.Contains("unconfirmed", StringComparison.Ordinal) ||
            text.Contains("not safely resolved", StringComparison.Ordinal));
        Assert.Equal(playback ? 1 : 0, rig.Uploads);
        Assert.Equal(0, rig.StopPosts);
    }

    [Fact]
    public async Task SpeechFailureDisplaysOriginalTextAndAllowsNextTurnWithoutUploadingInvalidAudio()
    {
        using var rig = new Rig { FailFirstSpeech = true };
        int waits = 0;
        rig.OnOutput = text =>
        {
            if (text != "Waiting for Long Press...") return;
            if (++waits <= 2) rig.LongPress();
            else rig.Keys.Enqueue(ConsoleKey.Escape);
        };
        await rig.RunAsync();
        Assert.Equal(2, rig.BackendCalls);
        Assert.Equal(1, rig.Uploads);
        Assert.Contains(rig.Output, text => text.Contains("synthetic response", StringComparison.Ordinal));
        Assert.Contains(rig.Output, text => text.Contains("speech_audio_too_large", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AcceptedAudioCancelWithMismatchedTerminalIdentityDoesNotAllowAnotherTurn()
    {
        using var rig = new Rig { HoldFirstPlayback = true, MismatchAfterAudioCancel = true };
        int waits = 0;
        rig.OnOutput = text => { if (text == "Waiting for Long Press...") { waits++; rig.LongPress(); } };
        rig.OnFirstPlayback = () => rig.Keys.Enqueue(ConsoleKey.C);
        await rig.RunAsync();
        Assert.Equal(1, rig.AudioCancelPosts);
        Assert.Equal(1, rig.Uploads);
        Assert.Equal(1, waits);
        Assert.Contains(rig.Output, text => text.Contains("not safely resolved", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PhysicalStopReportExitsWithoutUploadReplayOrAutomaticRecovery(bool duringPlayback)
    {
        using var rig = new Rig { PhysicalStopDuringPlayback = duringPlayback };
        if (!duringPlayback) rig.OnBackend = () => rig.PhysicalStopped = true;
        int waits = 0;
        rig.OnOutput = text => { if (text == "Waiting for Long Press...") { waits++; rig.LongPress(); } };
        await rig.RunAsync();
        Assert.Equal(duringPlayback ? 1 : 0, rig.Uploads);
        Assert.Equal(0, rig.StopPosts);
        Assert.Equal(0, rig.AudioCancelPosts);
        Assert.Equal(1, waits);
        Assert.Contains(rig.Output, text => text.Contains("global STOP", StringComparison.Ordinal));
    }

    private sealed class Rig : IDisposable
    {
        internal readonly ConcurrentQueue<ConsoleKey> Keys = new();
        internal readonly ConcurrentQueue<string> Output = new();
        internal readonly List<uint> DownloadedIds = [];
        internal MicrophoneCaptureReceipt Current = Capture(0, "idle");
        internal Action<string>? OnOutput;
        internal Action? OnFirstPlayback, OnBackend;
        internal bool AutoCompleteCapture = true, HoldFirstPlayback, HoldBackend, FailFirstBackend, FailFirstSpeech,
            RejectCancellation, BackendCanceled, AudioActive, MismatchAfterAudioCancel,
            PhysicalStopDuringPlayback, PhysicalStopped, RejectVisual;
        internal string? UploadVisualWarning;
        internal int BackendCalls, Downloads, Uploads, StopPosts, AudioCancelPosts, AudioCancelReads,
            MicrophoneCancelPosts, MicrophoneCancelReads, VisualStarts, VisualEnds;
        private int audioPending, microphonePending;
        private bool firstPlaybackNotified;
        private string audioState = "completed";
        private uint audioId;
        private readonly HttpClient robotHttp, backend;

        internal Rig()
        {
            robotHttp = new(new Handler(RobotAsync));
            backend = new(new Handler(BackendAsync)) { BaseAddress = new("http://localhost/") };
        }

        internal void LongPress(string? state = null) => Current = Capture(Current.RequestId + 1, state ?? "listening");

        internal async Task RunAsync()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var mode = new ConversationMode(new(robotHttp, "http://10.0.0.1"), backend,
                text => { Output.Enqueue(text); OnOutput?.Invoke(text); },
                () => Keys.TryDequeue(out var key) ? key : null, TimeSpan.FromMilliseconds(1));
            await mode.RunAsync(timeout.Token);
            Assert.False(timeout.IsCancellationRequested, "Synthetic conversation did not exit as expected.");
        }

        private Task<HttpResponseMessage> RobotAsync(HttpRequestMessage request, CancellationToken token)
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path == "/api/status") return Task.FromResult(Status(PhysicalStopped));
            if (path == "/api/conversation/visual")
            {
                using var body = JsonDocument.Parse(request.Content!.ReadAsStream(token));
                Assert.Equal(7u, body.RootElement.GetProperty("bootId").GetUInt32());
                Assert.Equal(Current.RequestId, body.RootElement.GetProperty("captureId").GetUInt32());
                if (body.RootElement.GetProperty("state").GetString() == "thinking") {
                    VisualStarts++;
                    if (RejectVisual) return Task.FromResult(Json(new { error = "interaction_unavailable" }, HttpStatusCode.Conflict));
                }
                else VisualEnds++;
                return Task.FromResult(Json(new { accepted = true }));
            }
            if (path == "/api/stop")
            {
                StopPosts++;
                AudioActive = false;
                audioState = "canceled";
                return Task.FromResult(Status(stopped: true));
            }
            if (path == "/api/microphone/capture")
            {
                if (Current.State == "canceling")
                {
                    MicrophoneCancelReads++;
                    if (--microphonePending == 0) Current = Capture(Current.RequestId, "canceled");
                }
                var response = Json(Current);
                if (Current.State == "listening" && AutoCompleteCapture)
                    Current = Capture(Current.RequestId, "completed");
                return Task.FromResult(response);
            }
            if (path == "/api/microphone/capture/cancel")
            {
                using var body = JsonDocument.Parse(request.Content!.ReadAsStream(token));
                Assert.Equal(7u, body.RootElement.GetProperty("bootId").GetUInt32());
                Assert.Equal(Current.RequestId, body.RootElement.GetProperty("requestId").GetUInt32());
                MicrophoneCancelPosts++;
                if (RejectCancellation) throw new HttpRequestException("synthetic uncertain cancel");
                microphonePending = 2;
                Current = Capture(Current.RequestId, "canceling");
                return Task.FromResult(Json(Current, HttpStatusCode.Accepted));
            }
            if (path == "/api/microphone/capture/download")
            {
                Downloads++;
                DownloadedIds.Add(Current.RequestId);
                Assert.False(AudioActive);
                var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[32]) };
                response.Headers.Add("X-Microphone-Sample-Rate", "16000");
                response.Headers.Add("X-Microphone-Channels", "1");
                response.Headers.Add("X-Microphone-Bits-Per-Sample", "16");
                response.Headers.Add("X-Microphone-Boot-Id", "7");
                response.Headers.Add("X-Microphone-Request-Id", Current.RequestId.ToString());
                return Task.FromResult(response);
            }
            if (path == "/api/audio/play")
            {
                Assert.Equal(Current.RequestId.ToString(),
                    request.Headers.GetValues("X-StackChan-Capture-Id").Single());
                Assert.False(AudioActive, "Audio operations overlapped.");
                Assert.DoesNotContain(Current.State, new[] { "listening", "recording", "canceling" });
                Assert.Equal(0, StopPosts);
                Uploads++;
                audioId++;
                AudioActive = true;
                audioState = "playing";
                return Task.FromResult(Json(new AudioRequest(true, "queued", 7, audioId, UploadVisualWarning), HttpStatusCode.Accepted));
            }
            if (path == "/api/audio/cancel")
            {
                using var body = JsonDocument.Parse(request.Content!.ReadAsStream(token));
                Assert.Equal(7u, body.RootElement.GetProperty("bootId").GetUInt32());
                Assert.Equal(audioId, body.RootElement.GetProperty("requestId").GetUInt32());
                AudioCancelPosts++;
                if (RejectCancellation) throw new HttpRequestException("synthetic uncertain cancel");
                audioPending = 2;
                audioState = "canceling";
                return Task.FromResult(Json(new { accepted = true }, HttpStatusCode.Accepted));
            }
            if (path == "/api/debug/audio-test")
            {
                if (PhysicalStopDuringPlayback)
                {
                    PhysicalStopped = true;
                    AudioActive = false;
                    audioState = "canceled";
                }
                if (AudioCancelPosts > 0 && MismatchAfterAudioCancel)
                    return Task.FromResult(Json(new AudioState(8, audioId, "canceled", null)));
                if (audioState == "canceling")
                {
                    AudioCancelReads++;
                    if (--audioPending == 0) { audioState = "canceled"; AudioActive = false; }
                }
                else if (audioState == "playing")
                {
                    if (HoldFirstPlayback && Uploads == 1)
                    {
                        if (!firstPlaybackNotified) { firstPlaybackNotified = true; OnFirstPlayback?.Invoke(); }
                    }
                    else { audioState = "completed"; AudioActive = false; }
                }
                return Task.FromResult(Json(new AudioState(7, audioId, audioState, null)));
            }
            throw new InvalidOperationException($"Unexpected synthetic robot request: {path}");
        }

        private async Task<HttpResponseMessage> BackendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Equal("/api/conversation", request.RequestUri!.AbsolutePath);
            BackendCalls++;
            OnBackend?.Invoke();
            if (HoldBackend)
            {
                try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
                catch (OperationCanceledException) { BackendCanceled = true; throw; }
            }
            if (FailFirstBackend && BackendCalls == 1)
                return Json(new { error = "empty_agent_response", stage = "agent" }, HttpStatusCode.BadGateway);
            var audio = new SpeechAudio(SpeechWav.Encode(new byte[48]));
            bool failed = FailFirstSpeech && BackendCalls == 1;
            return Json(new VoiceTurnResponse($"turn-{BackendCalls}", "Microsoft Foundry", true,
                "synthetic transcript", "synthetic response", Audio: failed ? null : audio,
                SpeechStatus: failed ? "failed" : "generated",
                SpeechError: failed ? new("speech_audio_too_large", "synthesis", 502, VoiceErrors.Explain("speech_audio_too_large")) : null));
        }

        internal static MicrophoneCaptureReceipt Capture(uint id, string state) =>
            new(1, 7, id, 15000, 16000, 1, 16, state, state == "completed" ? 32 : 0,
                state == "failed" ? "microphone_timeout" : null, state == "completed",
                state == "completed" ? 1 : 0, "smart", "local", state == "completed");
        private static HttpResponseMessage Status(bool stopped = false) => Json(new
        {
            version = 1,
            bootId = 7,
            firmwareVersion = "0.7.3",
            capabilities = new[] { "sound" },
            command = (object?)null,
            quiet = false,
            stopReceipt = stopped ? new { bootId = 7, stopId = 1, outcome = "confirmed" } : null
        });
        private static HttpResponseMessage Json(object value, HttpStatusCode status = HttpStatusCode.OK) =>
            new(status) { Content = JsonContent.Create(value) };
        public void Dispose() { robotHttp.Dispose(); backend.Dispose(); }
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => send(request, token);
    }
}
