# Audio capture: robot to .NET

The CoreS3 microphone is captured by the C++ Wi-Fi firmware. The sample uses
PCM16, 16 kHz, mono. Samples are held in a bounded PSRAM buffer, transferred as
raw PCM over HTTP, and wrapped in a WAV container in .NET memory.

## Smart Capture

A Long Press is recognized after 800 ms on the ordinary face. Firmware prepares
the microphone and a short listening cue, waits for the speaker output to
drain, then records in 20 ms blocks. Smart Capture stops at the 15 second
maximum, after 1.5 seconds of trailing silence, or after 5 seconds without
detected speech. Speech detection requires at least three voiced blocks in a
rolling ten-block window. The start and continuation RMS thresholds are 400
and 250 respectively.

The capture is bounded to 240,000 samples, or 480,000 PCM bytes. It is not
stored on the microSD card. The display shows a capture state and a waveform
based on recent block energy. If there is no speech, the client does not
download or upload the capture.

The capture engine also supports explicitly requested fixed-duration capture.
Its default duration is 3 seconds, but the physical Long Press conversation
uses Smart Capture.

```cpp
constexpr uint32_t kMicrophoneSampleRate = 16000;
constexpr uint32_t kMicrophoneMaximumDurationMs = 15000;
constexpr uint32_t kMicrophoneSmartSilenceDurationMs = 1500;
constexpr uint32_t kMicrophoneSmartInitialSilenceTimeoutMs = 5000;
constexpr uint32_t kMicrophoneSmartSpeechStartRmsThreshold = 400;
constexpr uint32_t kMicrophoneSmartSpeechContinuationRmsThreshold = 250;
```

See [`MicrophoneCapture.h`](../firmware/usb-avatar/include/MicrophoneCapture.h),
[`MicrophoneCaptureHardware.h`](../firmware/usb-avatar/include/MicrophoneCaptureHardware.h),
and [`wifi_main.cpp`](../firmware/usb-avatar/src/wifi_main.cpp).

## HTTP transfer and WAV encoding

After capture completes, RobotClient requests
`GET /api/microphone/capture/download?bootId=...&requestId=...`. The response
body is raw PCM with `application/octet-stream` and headers identifying the
sample rate, channels, bit depth, boot, and capture request. The client checks
the declared length, all format and identity headers, and then reads the
bounded body.

`MicrophoneWav.Encode` validates nonempty, even-length PCM within 480,000
bytes and adds the 44-byte PCM WAV header:

```csharp
byte[] wav = MicrophoneWav.Encode(pcm.Data);
```

This creates an in-memory WAV with PCM16, 16 kHz, mono audio. The maximum
captured payload is therefore 480,044 bytes after WAV encoding.

Sources: [RobotClient download](../src/RobotClient/StackChan.RobotClient/StackChanClient.cs),
[MicrophoneWav.Encode](../src/RobotClient/StackChan.ConsoleDemo/MicrophoneWav.cs),
and [VoiceTurn.RunAsync](../src/RobotClient/StackChan.ConsoleDemo/VoiceTurn.cs).

## Historical 0.6.1 milestone

The original milestone captured a fixed three seconds at 16 kHz, mono, 16-bit
PCM:

- 96,000 bytes of PCM.
- 96,044 bytes after adding a 44-byte WAV header.

That fixed-size milestone is historical. The current conversation starts a
local Smart Capture on Long Press, adapts the actual length to speech and
silence, and can capture up to 15 seconds. The 3-second fixed mode remains
available to explicit fixed-capture callers.
