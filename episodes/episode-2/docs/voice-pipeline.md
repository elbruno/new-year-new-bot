# The voice pipeline

This is the main technical reference for the Episode 02 presentation. One
operator-initiated Long Press starts local capture. RobotClient transfers the
audio to .NET, RobotHub orchestrates a sequential Foundry speech-to-text,
agent, and optional text-to-speech turn, then RobotClient uploads the WAV for
firmware playback.

```mermaid
flowchart TD
    LongPress[StackChan Long Press] --> Capture[Smart Capture]
    Capture --> Buffer[PCM16 16 kHz mono buffer]
    Buffer --> Download[HTTP raw PCM download]
    Download --> Client[RobotClient]
    Client --> Encode[MicrophoneWav.Encode in .NET memory]
    Encode --> Console[ConsoleDemo VoiceTurn]
    Console --> Endpoint[RobotHub POST api/conversation]
    Endpoint -->     STT[Foundry speech to text]
    STT --> Mode{Requested agent mode}
    Mode --> Classic[Dotty Classic local AIAgent]
    Mode --> Connected[Dotty Connected existing Foundry Prompt Agent]
    Classic --> TTS[Optional shared Foundry text to speech]
    Connected --> TTS
    TTS --> Response[PCM16 24 kHz mono WAV]
    Response --> Upload[RobotClient HTTP upload]
    Upload --> Firmware[StackChan speaker playback]
```

This is sequential file-based audio processing, not a single real-time
speech-to-speech model. The robot never calls Microsoft Foundry directly.
RobotHub owns the provider configuration and calls.

## Responsibilities and formats

| Stage | Responsibility | Format and boundary |
| --- | --- | --- |
| Firmware capture | Recognize Long Press, run Smart Capture, own a bounded buffer | PCM16, 16 kHz, mono, up to 15 seconds |
| Microphone download | Return bytes only for the matching boot and capture | Raw PCM over `application/octet-stream`, identity and format headers |
| RobotClient and ConsoleDemo | Validate transfer, add WAV header, submit one turn | Input WAV: PCM16, 16 kHz, mono, in memory |
| RobotHub endpoint | Validate content type, size, WAV format, selected agent, and deadline | `POST /api/conversation`, at most 480,044 bytes; 30 seconds Classic or 45 seconds Connected |
| Foundry transcriber | Convert uploaded WAV to transcript | One bounded speech-to-text request |
| Dotty Classic | Generate a short response from the transcript | Local Microsoft Agent Framework `AIAgent`, configured chat deployment and sample prompt |
| Dotty Connected | Invoke the selected Foundry Prompt Agent | Existing versioned Microsoft Agent Framework reference; remote agent owns its instructions and tools |
| Foundry synthesizer | Optionally generate speech from the response | Normalized PCM16, 24 kHz, mono WAV, at most 30 seconds |
| RobotClient upload | Send validated audio with boot and capture identity | `POST /api/audio/play`, `audio/wav` |
| Firmware speaker | Validate, queue, play, and return correlated state | Temporary memory; no new microSD file |

The capture length is shorter than either mode's endpoint limit. The input
limit also bounds other valid callers. The endpoint validates canonical PCM
WAV fields, not just the filename or media type. Audio is not persisted by the
conversation endpoint. ConsoleDemo allows 35 seconds for Classic and 50
seconds for Connected, retaining a five-second Connected client margin.

## Conversation contract

The client sends the WAV bytes directly to `POST /api/conversation` with
`Content-Type: audio/wav` and an `X-StackChan-Agent-Mode` header. The response contains a turn ID, provider label,
transcript, response text, timing fields, and optional validated speech audio.
Mock mode returns explicitly simulated text and no speech audio. It does not
support Connected mode. Foundry failures remain failures; they do not fall
back to Mock or another agent mode.

`VoiceTurn.RunAsync` first waits for a new completed local Smart Capture,
downloads its identity-bound PCM, encodes the WAV in memory, and sends one
backend request. `VoiceTurn.PlayAsync` validates and uploads generated audio,
then waits for its boot/request-correlated playback receipt.

```csharp
VoiceTurnResponse? result = await VoiceTurn.RunAsync(
    _ => Task.FromResult(capture),
    async (receipt, token) => (await robot.DownloadMicrophonePcmAsync(
        receipt.BootId, receipt.RequestId, token)).Value,
    backend, cancellationToken);
```
See
[`VoiceTurn.cs`](../src/RobotClient/StackChan.ConsoleDemo/VoiceTurn.cs) for
the complete implementation.

## Visible lifecycle

- **Listening:** firmware enters this local state during microphone capture
  and draws a live waveform from recent microphone block energy.
- **Thinking:** after capture, RobotClient requests capture-scoped visual
  feedback while RobotHub processes transcription and agent inference.
- **Speaking:** firmware advances the visual state only after the matching
  uploaded audio begins playback.

Listening is local to firmware. Thinking and Speaking are correlated to the
capture, robot boot, audio request and Stop epoch. The Thinking visual lease
expires after 55 seconds. When the operation settles, firmware restores the
ordinary display and RGB state.

## Errors and cancellation

Firmware and RobotClient correlate capture and playback with boot and request
IDs. Invalid, stale or uncertain identities are surfaced. Audio transfer and
playback are not retried automatically. The client attempts bounded
cancellation and settlement; if ownership remains uncertain, it stops the
conversation rather than replaying audio.

Console **C** cancels the current local operation, **Escape** exits conversation
mode, and **S** requests global STOP. Cancellation does not prove that remote
inference or billing has stopped. A playback receipt reports firmware state,
not independent acoustic verification.

See [Audio capture](audio-capture.md), [Audio playback](audio-playback.md),
[Dotty Classic](dotty-classic.md), [Dotty Connected](dotty-connected.md),
[firmware HTTP endpoints](firmware-http-api.md), and the
[Demo Code Map](demo-code-map.md).
