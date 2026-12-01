# Episode 02 Demo Code Map

This map follows slides 07-20 of the Episode 02 V05 presentation. Every source
link is an immutable permalink to public commit
`681e979c01240a2616f07f166c48bd9fe5398787`; the displayed line ranges refer to
that commit. The source is an educational snapshot, not evidence that firmware
was built, installed, or physically accepted.

For each reference, open the public repository in VS Code, press **Ctrl+P**,
enter the listed repository path, then press **Ctrl+G** and enter the start
line. Each linked path below is the full GitHub source URL with an exact line
range.

## Slide 07: Microphone capture

| Topic | Public source, symbol, and exact lines | Highlight | VS Code navigation |
| --- | --- | --- | --- |
| Capture constants | [`firmware/usb-avatar/include/MicrophoneCapture.h`, PCM and Smart Capture constants, 18-35](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/firmware/usb-avatar/include/MicrophoneCapture.h#L18-L35) | 16 kHz, 20 ms blocks, 15-second maximum, silence thresholds, and the 3-of-10 voiced-block start rule. | Ctrl+P `episodes/episode-2/firmware/usb-avatar/include/MicrophoneCapture.h`, Ctrl+G `18` |
| Smart Capture request | [`firmware/usb-avatar/include/MicrophoneCapture.h`, `startSmart`, 102-107](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/firmware/usb-avatar/include/MicrophoneCapture.h#L102-L107) | The remote Smart Capture request is bounded by the maximum duration. | Ctrl+P `episodes/episode-2/firmware/usb-avatar/include/MicrophoneCapture.h`, Ctrl+G `102` |
| Bounded PCM buffer allocation | [`firmware/usb-avatar/include/MicrophoneCapture.h`, `startLocked`, 277-280](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/firmware/usb-avatar/include/MicrophoneCapture.h#L277-L280) | Allocate a request-sized `int16_t` buffer only after duration and ownership checks. | Ctrl+P `episodes/episode-2/firmware/usb-avatar/include/MicrophoneCapture.h`, Ctrl+G `277` |
| PCM buffer and silence detection | [`firmware/usb-avatar/include/MicrophoneCapture.h`, `recorded`, 370-426](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/firmware/usb-avatar/include/MicrophoneCapture.h#L370-L426) | The callback validates sequential buffer ownership, measures each block, applies start/continuation thresholds, and stops on initial or trailing silence. | Ctrl+P `episodes/episode-2/firmware/usb-avatar/include/MicrophoneCapture.h`, Ctrl+G `370` |
| Microphone initialization | [`firmware/usb-avatar/include/MicrophoneCaptureHardware.h`, `begin`, 33-73](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/firmware/usb-avatar/include/MicrophoneCaptureHardware.h#L33-L73) | The CoreS3 path checks the supported board, pins, sample rate, and shared speaker state before recording. | Ctrl+P `episodes/episode-2/firmware/usb-avatar/include/MicrophoneCaptureHardware.h`, Ctrl+G `33` |
| Audio callback and capture chunks | [`firmware/usb-avatar/include/MicrophoneCaptureHardware.h`, `bufferReleased`, 113-137](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/firmware/usb-avatar/include/MicrophoneCaptureHardware.h#L113-L137) | The callback appends validated chunks to the caller-owned PCM buffer and schedules the next finite read. | Ctrl+P `episodes/episode-2/firmware/usb-avatar/include/MicrophoneCaptureHardware.h`, Ctrl+G `113` |
| HTTP download route | [`firmware/usb-avatar/include/LabPlatform.h`, capture route registration, 310-311](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/firmware/usb-avatar/include/LabPlatform.h#L310-L311) | The firmware registers capture start, cancel, and download routes in the Wi-Fi Lab profile. | Ctrl+P `episodes/episode-2/firmware/usb-avatar/include/LabPlatform.h`, Ctrl+G `310` |
| Raw PCM response | [`firmware/usb-avatar/include/LabPlatform.h`, `microphoneDownload` and worker, 738-794](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/firmware/usb-avatar/include/LabPlatform.h#L738-L794) | The download is identity-bound raw PCM with explicit format headers, not a WAV file. | Ctrl+P `episodes/episode-2/firmware/usb-avatar/include/LabPlatform.h`, Ctrl+G `738` |

## Slide 08: Audio and personality

| Topic | Public source, symbol, and exact lines | Highlight | VS Code navigation |
| --- | --- | --- | --- |
| Behavior and filename catalog | [`firmware/usb-avatar/include/ExpressiveBehavior.h`, `behaviorDefinition`, 13-34](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/firmware/usb-avatar/include/ExpressiveBehavior.h#L13-L34) | Connect the behavior IDs to their expected WAV filenames, colors, minimum durations, and expression style. | Ctrl+P `episodes/episode-2/firmware/usb-avatar/include/ExpressiveBehavior.h`, Ctrl+G `13` |
| Audio, motion, and RGB ownership | [`firmware/usb-avatar/include/ExpressiveBehavior.h`, `request`, `tick`, and `updateRgb`, 88-109 and 121-304](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/firmware/usb-avatar/include/ExpressiveBehavior.h#L88-L304) | A finite behavior coordinates audio preparation, motion ownership, cancellation, completion, and RGB. | Ctrl+P `episodes/episode-2/firmware/usb-avatar/include/ExpressiveBehavior.h`, Ctrl+G `88` |
| WAV format checks | [`firmware/usb-avatar/include/LabAudioTest.h`, `audioTestWav` and `speechWav`, 61-82](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/firmware/usb-avatar/include/LabAudioTest.h#L61-L82) | Local SD files and uploaded speech have different PCM formats and validation rules. | Ctrl+P `episodes/episode-2/firmware/usb-avatar/include/LabAudioTest.h`, Ctrl+G `61` |
| microSD loading and speaker | [`firmware/usb-avatar/include/AudioTestHardware.h`, `play` and `loadTask`, 53-58 and 134-174](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/firmware/usb-avatar/include/AudioTestHardware.h#L53-L174) | The backend reads `/audio/<filename>` into temporary memory and sends the validated bytes to the speaker. | Ctrl+P `episodes/episode-2/firmware/usb-avatar/include/AudioTestHardware.h`, Ctrl+G `53` |
| Compiled avatar export | [`firmware/scripts/avatar/export_device_assets.py`, `main`, 339-495](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/firmware/scripts/avatar/export_device_assets.py#L339-L495) | The exporter creates RGB565 arrays and writes the generated `src/firmware/usb-avatar/include/avatar_assets.h`; source artwork is intentionally omitted from the public sample. | Ctrl+P `episodes/episode-2/firmware/scripts/avatar/export_device_assets.py`, Ctrl+G `339` |
| Compiled personality references | [`firmware/usb-avatar/src/wifi_main.cpp`, `personalityBasePixels` and `drawPersonalityMouth`, 761-782](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/firmware/usb-avatar/src/wifi_main.cpp#L761-L782) | The display selects compiled base and mouth-frame symbols; they are not files loaded from microSD. | Ctrl+P `episodes/episode-2/firmware/usb-avatar/src/wifi_main.cpp`, Ctrl+G `761` |
| On-screen expression and motion | [`firmware/usb-avatar/src/wifi_main.cpp`, personality render branch, 1002-1030](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/firmware/usb-avatar/src/wifi_main.cpp#L1002-L1030) | Dinosaur and Dance select their frames while the behavior owns the visual; Dance also draws its notes. | Ctrl+P `episodes/episode-2/firmware/usb-avatar/src/wifi_main.cpp`, Ctrl+G `1002` |

## Slide 11: Smart Capture

| Topic | Public source, symbol, and exact lines | Highlight | VS Code navigation |
| --- | --- | --- | --- |
| Long Press recognition | [`firmware/usb-avatar/include/ScreenGestureDetector.h`, `kLongPressMs` and `update`, 49-85](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/firmware/usb-avatar/include/ScreenGestureDetector.h#L49-L85) | Long Press is classified after 800 ms and is tied to the current touch and screen state. | Ctrl+P `episodes/episode-2/firmware/usb-avatar/include/ScreenGestureDetector.h`, Ctrl+G `49` |
| Local capture lifecycle | [`firmware/usb-avatar/src/wifi_main.cpp`, `InteractiveListening::begin` and `update`, 2120-2201](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/firmware/usb-avatar/src/wifi_main.cpp#L2120-L2201) | A permitted physical Long Press prepares local Smart Capture, gives visible/listening feedback, and settles capture when conditions change. | Ctrl+P `episodes/episode-2/firmware/usb-avatar/src/wifi_main.cpp`, Ctrl+G `2120` |
| Gesture dispatch | [`firmware/usb-avatar/src/wifi_main.cpp`, `processUiAndGestures`, Long Press handling, 2210-2285](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/firmware/usb-avatar/src/wifi_main.cpp#L2210-L2285) | The gesture is accepted only from the ordinary face and is passed into the local listening lifecycle. | Ctrl+P `episodes/episode-2/firmware/usb-avatar/src/wifi_main.cpp`, Ctrl+G `2210` |
| Capture admission | [`firmware/usb-avatar/include/MicrophoneCapture.h`, `startLocalSmart` and `prepareLocalSmart`, 109-128](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/firmware/usb-avatar/include/MicrophoneCapture.h#L109-L128) | Local requests receive the next request identity and reserve a bounded Smart Capture buffer. | Ctrl+P `episodes/episode-2/firmware/usb-avatar/include/MicrophoneCapture.h`, Ctrl+G `109` |
| Console conversation loop | [`src/RobotClient/StackChan.ConsoleDemo/ConversationMode.cs`, `RunAsync`, 18-110](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/src/RobotClient/StackChan.ConsoleDemo/ConversationMode.cs#L18-L110) | ConsoleDemo waits for a new local capture and avoids processing an already-active or uncertain capture. | Ctrl+P `episodes/episode-2/src/RobotClient/StackChan.ConsoleDemo/ConversationMode.cs`, Ctrl+G `18` |

## Slide 12: From C++ to C#

| Topic | Public source, symbol, and exact lines | Highlight | VS Code navigation |
| --- | --- | --- | --- |
| RobotClient PCM download | [`src/RobotClient/StackChan.RobotClient/StackChanClient.cs`, `DownloadMicrophonePcmAsync`, 557-610](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/src/RobotClient/StackChan.RobotClient/StackChanClient.cs#L557-L610) | Validate HTTP status, length, audio-format headers, boot identity, request identity, and bounded PCM content. | Ctrl+P `episodes/episode-2/src/RobotClient/StackChan.RobotClient/StackChanClient.cs`, Ctrl+G `557` |
| In-memory WAV header | [`src/RobotClient/StackChan.ConsoleDemo/MicrophoneWav.cs`, `Encode`, 11-31](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/src/RobotClient/StackChan.ConsoleDemo/MicrophoneWav.cs#L11-L31) | Convert bounded PCM16 mono 16 kHz data into a WAV byte array without writing a file. | Ctrl+P `episodes/episode-2/src/RobotClient/StackChan.ConsoleDemo/MicrophoneWav.cs`, Ctrl+G `11` |
| Voice request | [`src/RobotClient/StackChan.ConsoleDemo/VoiceTurn.cs`, `RunAsync`, 28-126](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/src/RobotClient/StackChan.ConsoleDemo/VoiceTurn.cs#L28-L126) | Wait for capture, download PCM, encode WAV, send one HTTP conversation request, validate response, and preserve explicit failures. | Ctrl+P `episodes/episode-2/src/RobotClient/StackChan.ConsoleDemo/VoiceTurn.cs`, Ctrl+G `28` |

## Slide 13: AI voice pipeline

| Topic | Public source, symbol, and exact lines | Highlight | VS Code navigation |
| --- | --- | --- | --- |
| RobotHub endpoint | [`src/RobotHub/StackChan.RobotHub/VoiceConversation.cs`, `MapVoiceConversation` and `HandleAsync`, 36-117](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/src/RobotHub/StackChan.RobotHub/VoiceConversation.cs#L36-L117) | The endpoint bounds WAV size and request time, validates the container, then invokes one configured provider. | Ctrl+P `episodes/episode-2/src/RobotHub/StackChan.RobotHub/VoiceConversation.cs`, Ctrl+G `36` |
| Sequential STT, agent, and TTS | [`src/RobotHub/StackChan.RobotHub/FoundryVoiceConversationProvider.cs`, `RespondAsync`, 37-167](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/src/RobotHub/StackChan.RobotHub/FoundryVoiceConversationProvider.cs#L37-L167) | The provider transcribes, invokes the agent, and optionally synthesizes speech in sequence; synthesis failure preserves text but reports speech failure. | Ctrl+P `episodes/episode-2/src/RobotHub/StackChan.RobotHub/FoundryVoiceConversationProvider.cs`, Ctrl+G `37` |
| Foundry transcription | [`src/RobotHub/StackChan.RobotHub/FoundryVoiceClients.cs`, `FoundryVoiceTranscriber.TranscribeAsync`, 99-123](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/src/RobotHub/StackChan.RobotHub/FoundryVoiceClients.cs#L99-L123) | Submit in-memory WAV to the configured transcription deployment with SDK logging and retries disabled. | Ctrl+P `episodes/episode-2/src/RobotHub/StackChan.RobotHub/FoundryVoiceClients.cs`, Ctrl+G `99` |
| Foundry agent call | [`src/RobotHub/StackChan.RobotHub/FoundryVoiceClients.cs`, `FoundryVoiceAgent.RespondAsync`, 144-181](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/src/RobotHub/StackChan.RobotHub/FoundryVoiceClients.cs#L144-L181) | Construct the configured Responses client and invoke one agent turn for the transcript. | Ctrl+P `episodes/episode-2/src/RobotHub/StackChan.RobotHub/FoundryVoiceClients.cs`, Ctrl+G `144` |
| Foundry speech synthesis | [`src/RobotHub/StackChan.RobotHub/FoundryVoiceClients.cs`, `FoundryVoiceSynthesizer.SynthesizeAsync`, 194-231](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/src/RobotHub/StackChan.RobotHub/FoundryVoiceClients.cs#L194-L231) | Request provider PCM, inspect it, and normalize it to the supported speech WAV format. | Ctrl+P `episodes/episode-2/src/RobotHub/StackChan.RobotHub/FoundryVoiceClients.cs`, Ctrl+G `194` |

## Slide 14: Microsoft Agent Framework

| Topic | Public source, symbol, and exact lines | Highlight | VS Code navigation |
| --- | --- | --- | --- |
| Agent instructions | [`src/RobotHub/StackChan.RobotHub/FoundryVoiceClients.cs`, `FoundryVoiceAgent.Instructions`, 126-142](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/src/RobotHub/StackChan.RobotHub/FoundryVoiceClients.cs#L126-L142) | The current prompt still uses the historical `"StackChan"` identity; the approved assistant name Dotty is documented but not implemented here. | Ctrl+P `episodes/episode-2/src/RobotHub/StackChan.RobotHub/FoundryVoiceClients.cs`, Ctrl+G `126` |
| Chat client to AIAgent | [`src/RobotHub/StackChan.RobotHub/FoundryVoiceClients.cs`, `FoundryVoiceAgent.RespondAsync`, 144-175](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/src/RobotHub/StackChan.RobotHub/FoundryVoiceClients.cs#L144-L175) | `IChatClient` becomes an instrumented `AIAgent`, then `RunAsync` executes one independent turn without shared session history. | Ctrl+P `episodes/episode-2/src/RobotHub/StackChan.RobotHub/FoundryVoiceClients.cs`, Ctrl+G `144` |

## Slide 15: Dynamic speech

| Topic | Public source, symbol, and exact lines | Highlight | VS Code navigation |
| --- | --- | --- | --- |
| Validate and upload speech | [`src/RobotClient/StackChan.RobotClient/SpeechAudio.cs`, `SpeechWav.IsValid`, 162-179](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/src/RobotClient/StackChan.RobotClient/SpeechAudio.cs#L162-L179) | Require PCM16, 24 kHz, mono WAV with consistent RIFF and data lengths. | Ctrl+P `episodes/episode-2/src/RobotClient/StackChan.RobotClient/SpeechAudio.cs`, Ctrl+G `162` |
| HTTP upload | [`src/RobotClient/StackChan.RobotClient/StackChanClient.cs`, `UploadSpeechAsync`, 381-418](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/src/RobotClient/StackChan.RobotClient/StackChanClient.cs#L381-L418) | Send audio to the robot with boot, capture, and Stop identity checks; uncertain writes are not replayed. | Ctrl+P `episodes/episode-2/src/RobotClient/StackChan.RobotClient/StackChanClient.cs`, Ctrl+G `381` |
| Playback and cancellation | [`src/RobotClient/StackChan.ConsoleDemo/VoiceTurn.cs`, `PlayAsync`, 128-191](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/src/RobotClient/StackChan.ConsoleDemo/VoiceTurn.cs#L128-L191) | Wait for the correlated firmware receipt and settle cancellation without replaying an uncertain upload. | Ctrl+P `episodes/episode-2/src/RobotClient/StackChan.ConsoleDemo/VoiceTurn.cs`, Ctrl+G `128` |
| Firmware upload validation | [`firmware/usb-avatar/include/LabPlatform.h`, `speechUpload`, 1026-1127](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/firmware/usb-avatar/include/LabPlatform.h#L1026-L1127) | Validate headers, identities, request size, and upload lifecycle before storing speech in temporary memory. | Ctrl+P `episodes/episode-2/firmware/usb-avatar/include/LabPlatform.h`, Ctrl+G `1026` |
| Firmware WAV and speaker | [`firmware/usb-avatar/include/LabAudioTest.h`, `speechWav`, `finishUpload`, and `tick`, 74-82, 190-196, 219-263](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/firmware/usb-avatar/include/LabAudioTest.h#L74-L263) | Validate the uploaded format, transfer temporary buffer ownership, play, then expose a firmware completion state. | Ctrl+P `episodes/episode-2/firmware/usb-avatar/include/LabAudioTest.h`, Ctrl+G `74` |
| Physical speaker backend | [`firmware/usb-avatar/include/AudioTestHardware.h`, `play`, 53-58](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/firmware/usb-avatar/include/AudioTestHardware.h#L53-L58) | The device backend starts WAV playback through the speaker. A receipt is not independent acoustic verification. | Ctrl+P `episodes/episode-2/firmware/usb-avatar/include/AudioTestHardware.h`, Ctrl+G `53` |

## Slide 16: Conversation lifecycle

| Topic | Public source, symbol, and exact lines | Highlight | VS Code navigation |
| --- | --- | --- | --- |
| Console orchestration | [`src/RobotClient/StackChan.ConsoleDemo/ConversationMode.cs`, `RunAsync`, 18-234](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/src/RobotClient/StackChan.ConsoleDemo/ConversationMode.cs#L18-L234) | Maintain boot and capture identity; handle operator cancel/STOP; run capture, backend, and playback sequentially. | Ctrl+P `episodes/episode-2/src/RobotClient/StackChan.ConsoleDemo/ConversationMode.cs`, Ctrl+G `18` |
| New capture observation | [`src/RobotClient/StackChan.ConsoleDemo/ConversationMode.cs`, `WaitForNewCaptureAsync`, 301-316](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/src/RobotClient/StackChan.ConsoleDemo/ConversationMode.cs#L301-L316) | Poll for the next local capture and stop on changed or uncertain identity. | Ctrl+P `episodes/episode-2/src/RobotClient/StackChan.ConsoleDemo/ConversationMode.cs`, Ctrl+G `301` |
| Backend and speech handoff | [`src/RobotClient/StackChan.ConsoleDemo/VoiceTurn.cs`, `RunAsync` and `PlayAsync`, 28-191](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/src/RobotClient/StackChan.ConsoleDemo/VoiceTurn.cs#L28-L191) | Keep capture download, backend processing, optional TTS playback, and cancellation in one ordered turn. | Ctrl+P `episodes/episode-2/src/RobotClient/StackChan.ConsoleDemo/VoiceTurn.cs`, Ctrl+G `28` |

## Slide 17: Making AI visible

| Topic | Public source, symbol, and exact lines | Highlight | VS Code navigation |
| --- | --- | --- | --- |
| Conversation state machine | [`firmware/usb-avatar/include/ConversationInteraction.h`, `begin`, `tick`, and state, 10-85](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/firmware/usb-avatar/include/ConversationInteraction.h#L10-L85) | Thinking is capture-bound and expires after 55 seconds; Speaking requires the matching playback to begin. | Ctrl+P `episodes/episode-2/firmware/usb-avatar/include/ConversationInteraction.h`, Ctrl+G `10` |
| Visual feedback endpoint | [`firmware/usb-avatar/include/LabPlatform.h`, `conversationVisual`, 620-659](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/firmware/usb-avatar/include/LabPlatform.h#L620-L659) | Accept only the current boot, completed local Smart Capture, and matching STOP state. | Ctrl+P `episodes/episode-2/firmware/usb-avatar/include/LabPlatform.h`, Ctrl+G `620` |
| Listening waveform and visual states | [`firmware/usb-avatar/src/wifi_main.cpp`, conversation display branch, 936-1001](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/firmware/usb-avatar/src/wifi_main.cpp#L936-L1001) | Listening draws a waveform; Thinking and Speaking select distinct compiled interaction art. | Ctrl+P `episodes/episode-2/firmware/usb-avatar/src/wifi_main.cpp`, Ctrl+G `936` |
| Waveform scaling | [`firmware/usb-avatar/include/ListeningWaveform.h`, waveform constants and scaling, 11-27](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/firmware/usb-avatar/include/ListeningWaveform.h#L11-L27) | Convert bounded block energy to a small, silence-aware display waveform. | Ctrl+P `episodes/episode-2/firmware/usb-avatar/include/ListeningWaveform.h`, Ctrl+G `11` |

## Slide 18: Aspire

| Topic | Public source, symbol, and exact lines | Highlight | VS Code navigation |
| --- | --- | --- | --- |
| Resource composition | [`src/StackChan.AppHost/AppHost.cs`, `robothub` and `consoledemo` registrations, 7-45](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/src/StackChan.AppHost/AppHost.cs#L7-L45) | AppHost configures local secrets, registers RobotHub, passes its discovered endpoint with `WithReference`, waits for readiness, and opens ConsoleDemo with `WithTerminal`. | Ctrl+P `episodes/episode-2/src/StackChan.AppHost/AppHost.cs`, Ctrl+G `7` |

## Slide 20: Observability

| Topic | Public source, symbol, and exact lines | Highlight | VS Code navigation |
| --- | --- | --- | --- |
| GenAI telemetry projection | [`src/RobotHub/StackChan.RobotHub/VoiceGenAiTelemetry.cs`, `VoiceGenAiTelemetry`, 8-84](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/src/RobotHub/StackChan.RobotHub/VoiceGenAiTelemetry.cs#L8-L84) | Project only safe operation, provider/model, agent, token, timing, and status values into bounded spans. | Ctrl+P `episodes/episode-2/src/RobotHub/StackChan.RobotHub/VoiceGenAiTelemetry.cs`, Ctrl+G `8` |
| Provider stage spans | [`src/RobotHub/StackChan.RobotHub/FoundryVoiceConversationProvider.cs`, transcription, agent, and synthesis spans, 43-117](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/src/RobotHub/StackChan.RobotHub/FoundryVoiceConversationProvider.cs#L43-L117) | Record stage names, bounded outcomes and durations without exporting transcript or response content. | Ctrl+P `episodes/episode-2/src/RobotHub/StackChan.RobotHub/FoundryVoiceConversationProvider.cs`, Ctrl+G `43` |
| Console backend span | [`src/RobotClient/StackChan.ConsoleDemo/VoiceTurn.cs`, `ActivitySource` and `voice.backend`, 26-40](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/src/RobotClient/StackChan.ConsoleDemo/VoiceTurn.cs#L26-L40) | Create the console activity source and a bounded backend-stage span. | Ctrl+P `episodes/episode-2/src/RobotClient/StackChan.ConsoleDemo/VoiceTurn.cs`, Ctrl+G `26` |
| Transfer and playback spans | [`src/RobotClient/StackChan.ConsoleDemo/VoiceTurn.cs`, `PlayAsync`, 128-160](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/src/RobotClient/StackChan.ConsoleDemo/VoiceTurn.cs#L128-L160) | Correlate upload and playback observations with the turn ID and bounded operation outcomes. | Ctrl+P `episodes/episode-2/src/RobotClient/StackChan.ConsoleDemo/VoiceTurn.cs`, Ctrl+G `128` |
| Dashboard content filter | [`src/StackChan.AppHost/AppHost.cs`, `OTEL_INSTRUMENTATION_GENAI_CAPTURE_MESSAGE_CONTENT`, 19-19](https://github.com/elbruno/new-year-new-bot/blob/681e979c01240a2616f07f166c48bd9fe5398787/episodes/episode-2/src/StackChan.AppHost/AppHost.cs#L19) | The AppHost disables GenAI message-content capture for RobotHub. | Ctrl+P `episodes/episode-2/src/StackChan.AppHost/AppHost.cs`, Ctrl+G `19` |

## Recommended VS Code tab layout

**Window 1: C++ firmware**

- `firmware/usb-avatar/include/MicrophoneCapture.h`
- `firmware/usb-avatar/include/MicrophoneCaptureHardware.h`
- `firmware/usb-avatar/include/ScreenGestureDetector.h`
- `firmware/usb-avatar/include/ConversationInteraction.h`
- `firmware/usb-avatar/include/LabPlatform.h`
- `firmware/usb-avatar/include/LabAudioTest.h`
- `firmware/usb-avatar/include/AudioTestHardware.h`
- `firmware/usb-avatar/include/ExpressiveBehavior.h`
- `firmware/usb-avatar/src/wifi_main.cpp`
- `firmware/scripts/avatar/export_device_assets.py`

**Window 2: C# and Aspire**

- `src/RobotClient/StackChan.RobotClient/StackChanClient.cs`
- `src/RobotClient/StackChan.RobotClient/SpeechAudio.cs`
- `src/RobotClient/StackChan.ConsoleDemo/MicrophoneWav.cs`
- `src/RobotClient/StackChan.ConsoleDemo/VoiceTurn.cs`
- `src/RobotClient/StackChan.ConsoleDemo/ConversationMode.cs`
- `src/RobotHub/StackChan.RobotHub/VoiceConversation.cs`
- `src/RobotHub/StackChan.RobotHub/FoundryVoiceConversationProvider.cs`
- `src/RobotHub/StackChan.RobotHub/FoundryVoiceClients.cs`
- `src/RobotHub/StackChan.RobotHub/VoiceGenAiTelemetry.cs`
- `src/StackChan.AppHost/AppHost.cs`

Use the public checkout for screen sharing. The generated `avatar_assets.h`
and its artwork inputs are not included because redistribution rights have not
been verified.
