# Audio playback

Firmware has two playback paths: prerecorded WAV files on microSD, and
transient speech uploaded by the .NET application.

## Prerecorded microSD sounds

The firmware reads files from `/audio/<filename>` on the card. The accepted
file format is PCM16, 44.1 kHz, stereo WAV with a standard 44-byte header and
nonempty audio data. Files are limited to 1.5 MiB. The filename is validated
before loading. The audio-file list is bounded and does not imply that every
listed file is a personality behavior.

The firmware loads a file into memory, validates it, and sends it to the
speaker. Playback state is available through `GET /api/debug/audio-test`;
`completed` means the firmware playback operation settled, not that anyone
independently verified the acoustic output.

## Transient generated speech

When TTS is configured, Foundry returns audio that the .NET provider normalizes
and validates as PCM16, 24 kHz, mono WAV. The limit is 30 seconds, or 1,440,044
bytes including the WAV header. RobotClient posts it to
`POST /api/audio/play` as `audio/wav`, with boot identity and, for conversation
speech, the capture identity. Firmware validates the same format and places
the upload in temporary memory before playback.

Generated speech does not create a new microSD file. Audio remains transient
in the application and firmware buffers.

```csharp
if (result.Audio is not null)
{
    await VoiceTurn.PlayAsync(robot, result.Audio, result.TurnId, token,
        expectedBootId: capture.BootId, captureId: capture.RequestId);
}
```

The actual method also waits for the correlated firmware receipt. The receipt
reports firmware state only; it is not independent acoustic verification.

Sources: [WAV validation and encoding](../src/RobotClient/StackChan.RobotClient/SpeechAudio.cs),
[upload and playback lifecycle](../src/RobotClient/StackChan.ConsoleDemo/VoiceTurn.cs),
[firmware format checks](../firmware/usb-avatar/include/LabAudioTest.h),
and [microSD speaker backend](../firmware/usb-avatar/include/AudioTestHardware.h).

## Half-duplex, cancellation, and ownership

The microphone suspends the idle speaker while recording, and microphone
cleanup resumes it. A capture cannot begin while other audio owns the shared
audio resource. Speech playback starts only after capture is complete and its
PCM has been downloaded.

`POST /api/audio/cancel` is scoped to a boot and playback request. A caller
waits for the matching playback state before another operation. Cancellation,
failed transfer, or an uncertain receipt is not automatically replayed. A
local cancellation of Foundry work does not prove that provider processing or
billing stopped.
