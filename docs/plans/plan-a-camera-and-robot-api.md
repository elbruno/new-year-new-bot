# Plan A: Camera view and robot use through its APIs

Scope: add camera support to the C# stack (RobotClient -> ConsoleDemo -> RobotHub/Aspire -> agent tools) on top of the
firmware routes that already exist. No firmware change is needed for Phase 1-4. Firmware ideas are isolated in Phase 5.

## 1. What exists today (verified in the repo)

### Firmware (Episode 2 subset, `episodes/episode-2/firmware/usb-avatar/include/`)
| Route | Purpose |
|---|---|
| `POST /api/camera/capture` `{bootId, requestId}` | Start a still capture, 202 + receipt |
| `GET /api/camera?bootId&requestId&captureId&saveRequestId` | Read the receipt (exactly those 4 query params) |
| `GET /api/camera/image?bootId&captureId` | `image/jpeg`, headers `X-Camera-Boot-Id`, `X-Camera-Capture-Id` |
| `POST /api/camera/save` `{bootId, captureId, saveRequestId}` | Save to SD as `/sdcard/netbot-<boot>-<capture>.jpg` |

- Receipt: `version, bootId, requestId, captureId, state (accepted|captured|failed), byteLength, saveRequestId, saveState, error, saveError`.
- Hardware limits (`CameraProducer.h`, `CameraHardware.h`, `CameraEncoding.h`): GC0308 sensor, RGB565 QVGA 320x240, JPEG at
  quality 80 (`frame2jpg`), JPEG capacity 131072 bytes (>= capacity is rejected), one image held at a time.
- Each capture does `esp_camera_init -> fb_get -> esp_camera_deinit` in a short-lived task. Live view is therefore a slow
  refresh (about 1 frame per second at best, must be measured), not a stream. There is no MJPEG/WebSocket endpoint.
- Request IDs are monotonic per boot; reuse returns `camera_request_used`. Boot changes return `boot_changed`.
- The camera is mutually exclusive with audio: capture returns 409 `audio_busy`/`image_busy` when the mic, speaker or image
  display owns the shared resource, and while the camera is busy the firmware rejects mic capture, `/api/audio/play`,
  audio-test, behaviors/expressions and temporary text (`LabPlatform.h` ~486, 698, 915, 986, 1078).
- The API is unauthenticated plain HTTP on a private LAN. Images are private data.

### C# (Episode 2)
- `StackChanClient.cs` (842 lines) has no camera method, model, test or doc mention. Camera is firmware-only today.
- Patterns to reuse: private-IPv4 guard in the constructor, `commandGate` serialization, `SendAsync<T>`, `PerformAsync`,
  `RobotException.OutcomeUncertain` ("never auto-replay"), `DownloadMicrophonePcmAsync` (bounded read + required headers +
  identity check), `ValidateMicrophoneReceipt`, `WaitForAudioAsync` (poll loop).
- `Models.cs` uses `[property: JsonRequired]` records; add camera records in the same style.
- ConsoleDemo menu is `enum MainMenu` in `Program.cs` (line ~40) with one `case` per item.
- RobotHub (`episodes/episode-2/src/RobotHub`) only maps `POST /api/conversation` today.
- Episode 3 agent tools: `LiveWalkthrough/VoiceAgentTools.cs` (`IVoiceRobotToolReader`, `VoiceAgentToolSession`, at most 5
  tool calls per turn, `AIFunctionFactory.Create`) and `RobotMcpTools.cs` (`[McpServerTool]` read-only tools).

## 2. Target outcome
1. Typed, tested camera client (capture, receipt, download, save).
2. Console "Camera" menu: capture once, save JPEG to disk, "live view" refresh loop.
3. Web live view served by RobotHub (an `<img>` that refreshes), visible from the Aspire dashboard resource link.
4. Agent/MCP tools: `capture_robot_photo` and an optional vision turn ("what do you see?") using a vision-capable Foundry model.
5. Docs and file headers updated.

## 3. Phases

### Phase 1: RobotClient camera API (no UI)
Files: `Models.cs`, `StackChanClient.cs`, new tests in `episodes/episode-2/tests/StackChan.RobotClient.Tests`.

Models (add to `Models.cs`):
- `CameraReceipt(Version, BootId, RequestId, CaptureId, State, ByteLength, SaveRequestId, SaveState, Error, SaveError)`.
- `CameraImage(BootId, CaptureId, byte[] Jpeg)`.

Client methods:
- `Task<CameraReceipt> StartCameraCaptureAsync(uint bootId, uint requestId, CancellationToken)` -> `POST /api/camera/capture`.
- `Task<CameraReceipt> GetCameraReceiptAsync(bootId, requestId, captureId, saveRequestId, ct)` -> `GET /api/camera?...`
  (always send all four params; the firmware rejects partial queries).
- `Task<CameraImage> DownloadCameraImageAsync(bootId, captureId, ct)`:
  - bounded read, hard limit 131072 bytes;
  - require `image/jpeg`, `X-Camera-Boot-Id`, `X-Camera-Capture-Id` and match them to the request;
  - validate JPEG SOI (`FF D8`) and EOI (`FF D9`);
  - never retry on an uncertain outcome (mark `OutcomeUncertain` like the microphone download).
- `Task<CameraReceipt> SaveCameraAsync(bootId, captureId, saveRequestId, ct)` -> `POST /api/camera/save`.
- `Task<CameraImage> CaptureCameraImageAsync(ct)` convenience: refresh status for `bootId`, pick the next `requestId`,
  start, poll the receipt (75 ms like the mic poll, with a deadline of about 5 s), download, return. Poll until
  `captured|failed`, map `failed` to `RobotException` with the firmware code.
- Request ID source: keep a per-boot counter in the client; on `camera_request_used` read the receipt for the
  current identity and continue from there. Reset on boot change (`boot_changed`).
- Map camera error codes to `RobotException.Code` and add friendly text (`camera_busy`, `audio_busy`, `image_busy`,
  `camera_unavailable`, `jpeg_capacity`, `capture_failed`, `sd_missing`, `sd_full`, `sd_write_failed`,
  `camera_cleanup_unknown`, `camera_stopping`).

Tests (follow the existing `HttpMessageHandler` fakes):
- Happy path: capture -> accepted -> captured -> valid JPEG bytes.
- Header mismatch, missing headers, wrong content type, oversize (>131072), invalid JPEG markers.
- `audio_busy`/`camera_busy` 409 are surfaced as typed errors and are not retried.
- Timeout/disconnect during download is `OutcomeUncertain` and is not replayed.
- Boot change mid-capture.

Exit criteria: `dotnet test` for `StackChan.RobotClient.Tests` passes; no behavior change to existing methods.

### Phase 2: ConsoleDemo "Camera" menu
Files: `Program.cs` (add `MainMenu.Camera`, label "📷 Camera", `CameraAsync(robot)`), new `CameraDemo.cs`.
- Actions: "Take photo", "Take photo and save to PC" (writes `camera-<boot>-<capture>.jpg` to a chosen folder), "Save to SD on robot",
  "Live view (refresh)", "Back".
- Live view loop: sequential capture -> download -> show. Options: terminal image (Spectre.Console `CanvasImage` is optional),
  or write `latest.jpg` and open it in the default viewer. Loop details:
  - min interval between captures (start at 1 s, adjustable), cancel on any key, STOP menu item honored;
  - stop the loop and show the code on `camera_busy`, `audio_busy`, `boot_changed`;
  - never auto-replay an uncertain POST; require an explicit operator choice.
- Keep Conversation mode and Camera mutually exclusive in the menu (camera while a voice capture is active returns `audio_busy`).

### Phase 3: Shared camera service in RobotHub + web live view
Why: browsers and agents should not talk to the robot directly (unauthenticated device API).
Files: new `CameraEndpoints.cs` in `RobotHub/StackChan.RobotHub`, wire in `Program.cs`, config in `AppHost.cs`.
- Reuse `StackChanClient` in RobotHub as a singleton behind a semaphore (the firmware allows one capture at a time; the client already serializes commands).
- Endpoints (all private, no CORS):
  - `POST /api/camera/capture` -> returns metadata JSON and caches the latest JPEG in memory (1 frame, TTL 30 s).
  - `GET /api/camera/latest.jpg` -> last frame (`Cache-Control: no-store`).
  - `GET /live` -> tiny HTML page: `<img>` refreshing from `latest.jpg` (default 1 s, uses a single background capture loop so multiple viewers do not each hit the robot).
  - `POST /api/camera/live/start|stop` with an idle auto-stop (for example 60 s) and a hard max FPS.
- Aspire: add the endpoint to the resource URLs in `AppHost.cs` (`WithUrl`), keep the robot address in configuration (`WifiAvatar:DefaultAddress`, as the tool reader already does), and honor `WifiAvatar:Transport=Simulated` by returning a placeholder/test JPEG so demos work without hardware.
- Telemetry: `camera.capture` activity with `camera.capture_id`, `camera.bytes`, `camera.outcome`; no pixels in logs or traces (same content-free policy as voice).
- Privacy: no persistence by default, bound to localhost/private interface, no file writes unless the user chooses "save".

### Phase 4: Agent and MCP integration (Episode 3)
- `IVoiceRobotToolReader` / `VoiceAgentToolSession` (`VoiceAgentTools.cs`): add `capture_robot_photo` returning a compact result
  (`Available, Outcome, CaptureId, Width=320, Height=240, Bytes`) and keep the 5-call per-turn cap.
- Vision: two supported shapes.
  1. Tool returns the image to a vision model via `DataContent` (JPEG bytes, `image/jpeg`) in an `Microsoft.Extensions.AI` chat message; only works when the configured Foundry deployment supports image input.
  2. A separate "describe image" call (vision model) returns text to the voice agent, so the voice agent model does not need vision.
  Start with option 2 (works with the current STT -> agent -> TTS flow; smallest blast radius).
- `RobotMcpTools.cs`: add `[McpServerTool(Name = "capture_robot_photo")]` (read-only; return an MCP image content block or a short-lived URL from RobotHub `latest.jpg`). Label it clearly as privacy-sensitive in the description.
- Voice flow interaction (important): camera capture and audio are mutually exclusive on the robot. A "what do you see" voice turn must
  (a) finish the speech-to-text step, (b) capture the photo before any playback is queued, (c) release the camera, then (d) upload speech.
  Do not try to capture while the robot is speaking or listening.
- Require an explicit user request or a physical trigger for camera use; no ambient/background captures by agents.

### Phase 5 (optional, needs the private firmware repo): faster "live" view
The public repo contains only a subset of the firmware, so these are proposals, not tasks for this repo:
- Keep the camera initialized between captures (skip init/deinit) while a lease is held, to approach 3-5 fps at QVGA.
- Add `GET /api/camera/stream` (multipart MJPEG) or WebSocket frames, still using one frame buffer.
- Optional smaller JPEG quality / resolution query for lower latency.
- Each of these changes must update `docs/api/firmware-http-api.md`, the protocol/capability version and the C# client together.

## 4. Documentation and conventions (repo rules)
- Every new first-party source file starts with a short English header: Goal, Responsibilities, How it works.
- Update `docs/api/firmware-http-api.md` "Using the API from C#" and add `episodes/episode-2/docs/camera.md` describing the client/hub behavior, limits and privacy notes. The firmware camera section already exists (~lines 460-480).
- Package restrictions on the booth machine: use only already-approved packages. `System.Net.Http`, `Spectre.Console` and `Microsoft.Extensions.AI` are already used; do not add new feeds. Ask booth staff before any new install.
- Commits include `Co-authored-by: Copilot App <223556219+Copilot@users.noreply.github.com>`.

## 5. Risks and mitigations
| Risk | Mitigation |
|---|---|
| Low frame rate, per-capture init cost | Set expectations (about 1 fps), configurable interval, optional firmware streaming later |
| Camera/audio mutual exclusion | Single "robot resource" scheduler in the app; voice loop pauses for photo requests |
| Privacy (unauthenticated LAN API, images) | Private IPv4 guard, RobotHub is the only consumer, no persistence/logging of pixels, explicit user trigger |
| Uncertain POST outcome (timeout after request sent) | Do not replay; re-read the receipt for the same identity, otherwise ask the operator |
| Boot change / STOP during capture | Treat as terminal, drop cached frame, require a fresh status before the next capture |
| Oversized/invalid JPEG | Hard 131072-byte limit and SOI/EOI validation |
| Public firmware is a subset | Keep firmware work as proposals; verify hardware behavior on a real robot only |

## 6. Validation plan
1. Unit tests for client/hub (fake handler), run `dotnet test` in `episodes/episode-2/tests/StackChan.RobotClient.Tests`.
2. Simulated transport run (no hardware) for the web live view and agent tool.
3. One real robot smoke test on the lab LAN: capture, download, save, live view 60 s, camera while mic active (expect `audio_busy`), STOP during capture.
4. Measure real capture latency and record it in the docs.
