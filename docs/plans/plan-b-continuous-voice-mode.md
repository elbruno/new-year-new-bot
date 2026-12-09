# Plan B: Continuous, realtime-style voice conversation with the robot microphone

Goal: talk to the robot like you talk to an agent or a `gpt-realtime`-class model: no button per turn, natural
back-and-forth, low latency, interruptible, with memory across turns. The plan is split into stages because the current
robot hardware/firmware contract is half-duplex and non-streaming, so true realtime needs firmware work that is not in this repo.

## 1. What exists today (verified in the repo)

### Current turn flow (Episode 2, `docs/voice-pipeline.md`, `ConversationMode.cs`, `VoiceTurn.cs`)
1. User Long Presses the face (800 ms). Firmware starts a local Smart Capture.
2. Smart Capture (`MicrophoneCapture.h`): PCM16, 16 kHz, mono, 20 ms blocks. Constants:
   - trailing silence to stop: 1500 ms (`kMicrophoneSmartSilenceDurationMs`)
   - no-speech timeout: 5000 ms (`kMicrophoneSmartInitialSilenceTimeoutMs`)
   - speech start RMS 400 (3 of 10 blocks), continuation RMS 250
   - maximum 15 s / 480,000 bytes in PSRAM
3. Client polls `GET /api/microphone/capture` every 75 ms, then downloads the whole PCM with
   `GET /api/microphone/capture/download` only after the capture completes.
4. Client wraps it as WAV and `POST api/conversation` to RobotHub (max 480,044 bytes, header `X-StackChan-Agent-Mode: Classic|Connected`).
5. RobotHub: Foundry STT -> agent (Classic = local Agent Framework agent with tools; Connected = versioned Foundry prompt agent) -> Foundry TTS.
6. TTS result is a PCM16 24 kHz mono WAV, at most 30 s (`kSpeechWavLimit = 24000*2*30+44`). Client uploads it with
   `POST /api/audio/play` (`audio/wav`, `X-StackChan-Boot-Id`, optional `X-StackChan-Capture-Id`) and polls `GET /api/debug/audio-test`.
7. `ConversationMode` waits for the next local Long Press. Each turn is independent (stateless agents).

### Facts that shape the design
- **Remote smart capture already exists.** `POST /api/microphone/capture {bootId, requestId, durationMs:15000, mode:"smart"}`
  starts the same Smart Capture without a Long Press (activation = `remote`). So hands-free turn-taking needs no firmware change.
- **Mic request IDs must be exactly `lastRequestId + 1`** (`MicrophoneCapture.h` `startLocked`: `microphone_request_out_of_order` / `microphone_request_used`).
  The client must track the next ID and resync from `GET /api/microphone/capture` after uncertainty.
- **Smart Capture parameters are fixed in firmware.** The request accepts only `durationMs == 15000` for smart mode; the 1.5 s silence window,
  thresholds and 5 s no-speech timeout are not request-configurable. Shorter end-of-speech detection needs a firmware change.
- **Half-duplex.** A capture suspends the speaker (`MicrophoneCaptureHardware.h`), and playback/audio-test/camera/image/text busy states block capture and vice versa (`audio_busy`).
  No barge-in or listening while speaking exists today.
- **No streaming.** Capture is downloaded as one buffer after completion. Playback is one complete WAV upload held in temporary memory. There is no chunked/WebSocket audio endpoint.
- **"Thinking" visual lease only works for local captures.** `POST /api/conversation/visual` (`LabPlatform.h` ~621-659) returns `interaction_unavailable`
  unless the latest capture is `completed`, `smart`, `activation == "local"` and `speechDetected`. A remote-started continuous capture therefore cannot
  use the built-in thinking/listening visuals; use expressions/RGB/text as a fallback or extend the firmware.
- **Quiet mode and STOP.** Capture is rejected with `quiet`, and STOP epoch changes must end any loop. Existing `ConversationMode` already handles boot change, STOP and uncertain outcomes; keep that behavior.
- **RobotHub is stateless and small.** Episode 2 RobotHub maps only `POST /api/conversation`. Providers: `IVoiceConversationProvider`, `FoundryVoiceConversationProvider`, `FoundryVoiceClients`.
- Episode 3 has the richer tool surface (`VoiceAgentTools.cs`: status/version/expressions plus a deferred expression request, 5 tool calls per turn) and the MCP mode (`ConversationSelection.cs`).
- The API is unauthenticated HTTP on a private LAN. Audio is private data.

## 2. Target experience and honest expectations

| Stage | Experience | Firmware change | Realistic feel |
|---|---|---|---|
| 1 | Hands-free continuous turn-taking with memory | None | "Walkie-talkie that listens again by itself" |
| 2 | Faster turns: streaming/pipelined STT-LLM-TTS and sentence-chunked playback | None | Noticeably snappier, still turn-based |
| 3 | Realtime model (gpt-realtime) in the loop per utterance, native voice | None | Better latency and voice quality, still utterance-level |
| 4 | True full-duplex streaming with barge-in | **Yes (private firmware)** | Real "realtime" feel |

Stages 1-3 are doable in this repo (C#/Aspire). Stage 4 requires private firmware work and is described as a proposal.

## 3. Architecture

```mermaid
flowchart LR
  R[Robot mic 16 kHz PCM16] -->|smart capture + download| C[ConsoleDemo ContinuousConversationMode]
  C -->|WAV + session id| H[RobotHub /api/conversation]
  H --> S[STT]
  S --> A[Agent with session memory + tools]
  A --> T[Streaming TTS 24 kHz]
  T --> H
  H -->|sentence-sized WAV chunks| C
  C -->|POST /api/audio/play| R2[Robot speaker]
  H -. Stage 3 .-> RT[(Realtime model session)]
```

Loop state machine for the client (Stage 1):

```mermaid
stateDiagram-v2
  [*] --> Arming
  Arming --> Listening: POST mic smart capture (requestId = last+1)
  Listening --> Idle: no_speech (count, back off)
  Listening --> Transferring: completed + speechDetected
  Transferring --> Thinking: PCM downloaded
  Thinking --> Speaking: first WAV chunk ready
  Speaking --> Arming: playback completed
  Speaking --> Arming: touch/gesture interrupt (audio cancel)
  Idle --> Arming: idle timeout not reached
  Idle --> [*]: idle timeout / exit phrase / STOP / boot_changed
```

## 4. Phases

### Phase 0: Spike and measurements (1-2 days)
- Instrument the existing Episode 2 flow with the existing `voice.*` Activities and record per-stage timings on a real robot: end of speech -> capture complete (about 1.5 s of silence by design), download, STT, agent, TTS, upload, playback start.
- Confirm that a back-to-back remote Smart Capture right after `completed` playback works, and measure the speaker-resume time after capture (`speaker_resume_unknown` is the failure to watch).
- Check echo: does the mic pick up the robot's own tail audio if capture starts immediately after playback ends? Decide a guard delay (start at 300-500 ms).
- Output: a short latency table that decides whether Stage 2 is worth doing before Stage 3.

### Phase 1: Hands-free continuous mode, client only (no firmware, no backend change)
Files: new `ContinuousConversationMode.cs` next to `ConversationMode.cs`; reuse `VoiceTurn.cs`; menu entry in `Program.cs`
(for example `ConversationMenuChoice.Continuous` or a "Hands-free" toggle under Talk).
- Reuse the existing control state machine (C = cancel, Esc = exit, S = STOP) and telemetry (`voice.conversation`, `voice.backend`, `voice.audio_transfer`, `voice.playback`).
- Replace "wait for new local Long Press" with:
  1. `RefreshIdentity` (bootId, `lastRequestId` from `GET /api/microphone/capture`).
  2. `POST /api/microphone/capture` smart with `requestId = last + 1`.
  3. Poll to `completed|no_speech|canceled|failed|uncertain`.
  4. On `completed` and `speechDetected`: download, run `VoiceTurn`, play the reply.
  5. On `no_speech`: count it, show a prompt, re-arm until `MaxConsecutiveNoSpeech` or idle timeout (for example 60 s) then exit hands-free.
- Guard rails:
  - one active turn at a time; never overlap listening and speaking; wait for `completed|canceled|failed` playback before arming;
  - exit on STOP epoch change, boot change, `quiet`, `audio_busy` (retry with a short back-off, then ask the operator), `microphone_cleanup_unknown` (stop and require operator);
  - uncertain outcome of a POST = do not replay, re-read the receipt (same rule as the rest of the client);
  - exit phrase ("stop listening", "goodbye") handled in RobotHub via the agent response flag, or a Touch/top-touch event via `/api/events`;
  - privacy banner: "microphone is listening" printed every re-arm, and a hard cap on continuous duration.
- Visual feedback fallback for remote captures (thinking lease is local-only): use RGB light or a temporary text/expression through the existing checked APIs, only when the robot is not capturing/speaking (they are mutually exclusive).
- Tests (existing fake-handler style): re-arm uses `requestId = last+1`; `no_speech` back-off and exit; STOP/boot change ends the loop; `audio_busy` back-off; cancel during Listening/Speaking; idle timeout; no overlap of capture and playback.

### Phase 2: Conversation memory and lower latency in RobotHub
Files: `VoiceConversation.cs`, `FoundryVoiceConversationProvider.cs`, `FoundryVoiceClients.cs` (Episode 2 RobotHub), Episode 3 equivalents.
- **Session memory.** Add `X-StackChan-Conversation-Id` (random GUID per hands-free session, generated by the client). RobotHub keeps a bounded in-memory history (last N turns, sliding window, TTL 15 min) keyed by that ID and feeds it to the agent (Agent Framework `AgentSession`/thread for Classic; the Foundry conversation/response chaining for Connected). Without the header, behavior stays stateless (backward compatible).
- **Shorter replies for voice.** Add a voice system prompt: short sentences, no markdown, at most about 20 s of audio.
- **Streaming agent -> TTS.** Stream agent tokens, cut at sentence boundaries, and synthesize each sentence as soon as it is ready. Return multiple short WAVs to the client (new endpoint shape, for example NDJSON/multipart stream, or a second call `GET /api/conversation/{turnId}/audio/{n}`), keeping the old single-WAV response for compatibility.
- **Pipelined playback.** Client uploads chunk 1 while chunk 2 is being synthesized, then plays chunks back to back. Each chunk is a canonical PCM16 24 kHz mono WAV (`SpeechWav` rules), well under 30 s. Gaps depend on upload+start time per chunk; measure in Phase 0. If gaps are audible, merge the first two sentences.
- **Deadlines and cancel.** Keep existing 30 s/45 s deadlines, add per-chunk deadlines; cancel flows through `POST /api/audio/cancel` and CancellationToken to the providers.
- Tests: provider tests with fake STT/agent/TTS for memory window, chunking order, cancellation mid-stream, TTS failure keeping the text (matches current "preserve successful text when synthesis fails").

### Phase 3: gpt-realtime-style model through a RobotHub bridge (utterance-level)
Idea: replace the STT -> agent -> TTS chain with one realtime model session for lower latency, native speech, and server-side conversation state, while the robot still sends and receives whole utterances.
- New `IRealtimeVoiceProvider` in RobotHub with an Azure OpenAI/Foundry `gpt-realtime` implementation (WebSocket session; verify the current API shape and endpoints in the official docs at implementation time, do not hard-code from memory).
- Audio conversion:
  - the robot capture is PCM16 **16 kHz**; the realtime API expects PCM16 **24 kHz** input, so add a small, tested linear/polyphase resampler 16 -> 24 kHz (new `PcmResampler.cs`);
  - the realtime output is PCM16 24 kHz, which already matches the robot's playback format. Stream deltas into the sentence/phrase chunker from Phase 2 and wrap each chunk in a canonical WAV.
- Turn detection: the robot's Smart Capture already decides end-of-speech, so use the realtime session with manual commit (`input_audio_buffer.commit` + `response.create`) first. Server VAD adds little while capture is bounded.
- Tools: register the same function tools (status/version/expressions, camera from Plan A) as realtime function calls; keep the 5-calls-per-turn cap and the "deferred expression" rule (never claim an expression completed).
- Cost and privacy: realtime audio is billed per audio token, so enforce per-session duration/turn limits, idle auto-close, and a visible "hands-free on" state. Do not log audio or transcripts by default (reuse the existing content-free telemetry and `GenAI` opt-in flag).
- Feature flag in config (for example `Voice:Provider=FoundryRealtime`), default off, with the existing Classic/Connected paths unchanged.
- Tests: fake realtime server (in-process WebSocket) for event order, cancellation, partial audio, error mapping; resampler golden tests (sample count, no clipping).

### Phase 4 (proposal, needs private firmware repo): true streaming and barge-in
Required firmware/API additions (must update `docs/api/firmware-http-api.md`, protocol/capability versions and the C# client together):
- `GET /api/microphone/stream` (chunked PCM16, 16 kHz, 20-100 ms frames) or a WebSocket, with the same boot/request identity rules, a stop/cancel path and bounded buffering.
- `POST /api/audio/stream` or `/ws/audio` for chunked playback into a ring buffer (24 kHz PCM16), with underrun/overrun reporting.
- Full-duplex management: echo cancellation or at least a half-duplex ducking policy using the codec's echo reference (verify what the CoreS3 audio codec supports before promising barge-in), speaker/mic ownership rules to replace `audio_busy`, and local VAD for interrupt.
- Device-side "thinking/listening/speaking" visuals decoupled from `activation == local`.
- With these, RobotHub runs a bidirectional bridge: robot mic frames -> resample -> realtime session -> 24 kHz frames -> robot, with server VAD and real barge-in (`response.cancel` + flush the playback buffer).
- Until then, a cheaper "pseudo-barge-in" is possible: while the robot speaks, watch `/api/events` for a top touch/gesture and call `POST /api/audio/cancel`, then re-arm listening.

## 5. Interaction with Plan A (camera)
Camera and audio are mutually exclusive on the robot. For "what do you see?":
1. Finish the capture/STT turn, 2. take the photo before queuing any speech, 3. release the camera, 4. upload and play the answer, 5. then re-arm the microphone.
The continuous loop must treat `audio_busy`/`image_busy` as "not now", never fight for the resource.

## 6. Risks and mitigations
| Risk | Mitigation |
|---|---|
| Self-hearing/echo after playback | Guard delay before re-arming; start with Smart Capture thresholds; measure in Phase 0; true AEC only in Phase 4 |
| End-of-speech delay (fixed 1.5 s trailing silence) | Accept in Stages 1-3; firmware change in Phase 4 or a request parameter proposal |
| Gaps between chunked playback | Pipelined upload; merge first sentences; measure |
| Runaway listening and cost | Max session length, idle timeout, max consecutive `no_speech`, per-turn limits, visible state, STOP always wins |
| Privacy (always-on mic, unauthenticated LAN) | Explicit opt-in, banner, no audio/transcript logging, in-memory history with TTL, private IPv4 guard |
| Stale/uncertain request IDs | Track `last+1`, resync from receipt, never replay uncertain POSTs |
| Provider cancellation does not prove billing stopped | Document it, keep deadlines, close sessions explicitly |
| Public firmware is a subset | Phase 4 stays a proposal; validate only on a real robot |

## 7. Validation and delivery
- `dotnet test` for the client tests and new RobotHub tests (fakes for robot transport, Foundry STT/agent/TTS, realtime server).
- Simulated transport run for the console loop without hardware, then one real-robot soak test (30 min, mixed silence/speech/STOP).
- Record the latency table before/after each phase in the docs (`episodes/episode-2/docs/voice-pipeline.md` update, plus a new `continuous-conversation.md`).
- Repo rules: file headers (Goal/Responsibilities/How it works), update `docs/api/firmware-http-api.md` only when the firmware API changes, commits with the `Co-authored-by: Copilot App <223556219+Copilot@users.noreply.github.com>` trailer, no new package feeds without booth staff approval.

## 8. Suggested order
Phase 0 -> Phase 1 (ship) -> Phase 2 (memory first, then streaming) -> Plan A Phase 1-3 in parallel -> Phase 3 behind a flag -> Phase 4 only if the private firmware is available.
