# Observability

The sample uses OpenTelemetry through Aspire and the Aspire Dashboard. The
conversation pipeline creates spans for the console conversation and backend
turn, transcription, agent invocation, speech synthesis, audio transfer and
playback. Names defined in source include:

- `StackChan.Console`: `voice.conversation`, `voice.backend`,
  `voice.audio_transfer`, and `voice.playback`.
- `StackChan.Voice`: `voice.turn`, `voice.transcription`,
  `voice.agent`, and `voice.synthesis`.
- `StackChan.Voice.GenAI`: sanitized `gen_ai` spans projected from the
  framework's native instrumentation.

Audio transfer observations include byte counts and format metadata where
known. Playback observations include the firmware outcome and whether
cancellation settled. GenAI token counts may appear when the provider supplies
them. The sample does not promise a measurement for every operation or infer
timings that were not recorded.

## Inspect a trace

1. Start the sample with `aspire start` from the Episode 02 directory.
2. Open the private Dashboard login URL locally. Never paste or screen-share
   its authentication token.
3. Use a single test conversation and find the correlated
   `voice.conversation` / `voice.turn` trace.
4. Expand the transcription, agent, synthesis, transfer and playback spans
   that were actually emitted. Compare recorded durations and outcomes only.

## Telemetry privacy

The AppHost sets
`OTEL_INSTRUMENTATION_GENAI_CAPTURE_MESSAGE_CONTENT=false`. SDK message and
content logging is disabled. `VoiceGenAiTelemetry` copies only an allowlist of
safe GenAI names and model labels plus token counts when present; it does not
copy prompts, transcripts, responses, raw tool data, audio, credentials or
exception messages. The framework's native spans are projected into a
request-local bounded set of `gen_ai` spans.

Connected agent spans carry `voice.agent.name` and these version attributes:

- `voice.agent.requested_version`: configured version string, including `0`.
- `voice.agent.version_resolution`: `latest` for `0`, otherwise `exact`.
- `voice.agent.resolved_version`: the explicitly selected version after a
  successful exact-version invocation. It is absent for latest resolution.

The pinned Agent Framework response contract does not expose which version
Foundry selected when the reference omits its version. The sample does not
infer or populate `voice.agent.resolved_version` for latest. This metadata
describes the request and exposed SDK result; it is not a fabricated remote
tool-execution span.

To explicitly inspect your own prompt and response content in the local
Dashboard, set `Voice:Telemetry:EnableSensitiveData` to `true` in AppHost
User Secrets, restart Aspire, and set it back to `false` when finished.
Content capture is disabled by default. Use synthetic content for recordings
and never share token-bearing Dashboard URLs or traces containing personal
conversation content.

ConsoleDemo may display the transcript and response in its local terminal.
That is application output, not Dashboard telemetry. Use synthetic spoken
content during a public recording, avoid showing secrets or endpoint values,
and verify the Dashboard view before sharing a screen. Provider-side data
handling is governed by the configured service and its policies; local
telemetry filtering does not change those policies.

See [`VoiceGenAiTelemetry.cs`](../src/RobotHub/StackChan.RobotHub/VoiceGenAiTelemetry.cs),
[`VoiceTurn.cs`](../src/RobotClient/StackChan.ConsoleDemo/VoiceTurn.cs),
[`FoundryVoiceConversationProvider.cs`](../src/RobotHub/StackChan.RobotHub/FoundryVoiceConversationProvider.cs),
and [OpenTelemetry documentation](https://opentelemetry.io/docs/).
