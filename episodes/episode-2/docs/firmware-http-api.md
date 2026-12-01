# Episode 02 firmware HTTP API

This is the voice and personality subset used by the public Episode 02
firmware source. It is not a complete inventory of every firmware route.
These routes are compiled only in the Wi-Fi Lab profile with the required
feature guards. A registered route does not guarantee that the hardware is
ready or that the current runtime will admit a request.

The API is unauthenticated. Use it only on a trusted isolated LAN, never
expose it to the Internet, and do not treat an HTTP receipt as proof of
physical or acoustic outcome.

## Capture

| Method | Route | Purpose |
| --- | --- | --- |
| GET | `/api/microphone/capture` | Read current capture state. Optional `bootId` and `requestId` query values bind the read to one capture. |
| POST | `/api/microphone/capture` | Start fixed or Smart Capture. |
| POST | `/api/microphone/capture/cancel` | Cancel a boot/request-scoped capture. |
| GET | `/api/microphone/capture/download` | Download completed transient PCM for the matching capture. |

A Smart Capture request uses JSON such as:

```json
{"bootId": 123, "requestId": 1, "durationMs": 15000, "mode": "smart"}
```

The response is a correlated capture receipt. Smart Capture is capped at
15 seconds. The download route requires both `bootId` and `requestId` query
values. It returns raw PCM as `application/octet-stream`, with headers for
sample rate, channels, bit depth, boot ID, and request ID. The current format
is PCM16, 16 kHz, mono. Download is not a WAV file.

## Conversation visuals

| Method | Route | Purpose |
| --- | --- | --- |
| POST | `/api/conversation/visual` | Start or retire capture-scoped Thinking feedback. |

The JSON body has exactly `bootId`, `captureId`, `stopId`, and `state`.
`state` is `thinking` or `idle`. The request is accepted only for the current
boot and capture, after a completed local Smart Capture, and while runtime,
Quiet, and Stop conditions permit it. Listening is rendered locally during
capture. Speaking begins when the matching uploaded audio is playing.

## Speech playback

| Method | Route | Purpose |
| --- | --- | --- |
| POST | `/api/audio/play` | Upload and queue transient speech WAV. |
| POST | `/api/audio/cancel` | Cancel matching boot/request-scoped playback. |
| GET | `/api/debug/audio-test` | Read playback state and error. |
| POST | `/api/debug/audio-test` | Request playback of a filename from `/audio`. |
| GET | `/api/debug/audio-files` | List a bounded set of audio filenames. |
| GET / POST | `/api/audio/volume` | Read or set master speaker volume. |

`POST /api/audio/play` requires `Content-Type: audio/wav`,
`X-StackChan-Boot-Id`, and a canonical PCM16, 24 kHz, mono WAV body. A
conversation upload may also include `X-StackChan-Capture-Id`. The accepted
WAV is limited to 30 seconds. Uploads are temporary memory, not new SD files.

Example playback cancellation:

```json
{"bootId": 123, "requestId": 2}
```

The `GET /api/debug/audio-test` receipt can be polled until the matching
request is `completed`, `canceled`, or `failed`. `completed` means firmware
playback settled; it is not independent acoustic verification. Do not retry
an upload or cancellation whose outcome is uncertain.

The local SD player accepts files from `/audio/` only when they use PCM16,
44.1 kHz, stereo WAV and satisfy the firmware's header and size bounds. That
format differs from transient AI speech.

## Personality expressions

| Method | Route | Purpose |
| --- | --- | --- |
| GET | `/api/expressions` | Read current expression and available behavior IDs. |
| POST | `/api/expressions` | Request one named personality behavior. |
| POST | `/api/expressions/cancel` | Cancel a boot/request-scoped behavior. |

Request example:

```json
{"bootId": 123, "behavior": "dinosaur"}
```

Behavior IDs in this source include `angry-chihuahua`, `happy`, `dance`,
`dinosaur`, `break-time`, `reminder`, `important-notification`, and
`celebration`. The behavior implementation coordinates audio, compiled
avatar frames, motion admission and RGB. A behavior request can be rejected
if another resource or state owns the device.

## Important boundaries

- Firmware routes depend on the Wi-Fi Lab build profile and additional compile
  guards. The ordinary `cores3` profile does not expose all Episode 02 routes.
- RobotHub's `POST /api/conversation` is a .NET endpoint, not a firmware
  endpoint. Firmware does not call Microsoft Foundry.
- `202 Accepted` means queued or accepted, not completed.
- The robot API has no authentication. Keep it on a trusted isolated LAN.
- A cancellation receipt does not prove physical torque-off or acoustic
  silence. Do not replay an uncertain write.
- The public sample omits unverified audio and avatar binaries. The source
  mapping documents expected filenames only.

Implementation references:
[`LabPlatform.h`](../firmware/usb-avatar/include/LabPlatform.h),
[`LabAudioTest.h`](../firmware/usb-avatar/include/LabAudioTest.h),
[`ExpressiveBehavior.h`](../firmware/usb-avatar/include/ExpressiveBehavior.h),
and [RobotHub's conversation contract](../src/RobotHub/StackChan.RobotHub/VoiceConversation.cs).
