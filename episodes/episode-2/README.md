# Episode 02: Build Its AI Brain with .NET and Aspire

December 1, 2026 | [Microsoft Reactor event and recording](https://developer.microsoft.com/en-us/reactor/events/27762/) | [Resource hub](LINKS.md)

This educational sample shows one sequential voice turn between a StackChan
CoreS3 and a .NET application. The robot captures microphone audio and plays
returned speech. RobotClient downloads PCM and creates an in-memory WAV.
RobotHub runs speech-to-text, the selected Dotty agent, and optional
text-to-speech. Aspire starts RobotHub and the interactive ConsoleDemo.

```mermaid
flowchart TD
    Press[Long Press on StackChan] --> Capture[Smart Capture]
    Capture --> PCM[Bounded PCM16 16 kHz mono]
    PCM --> Download[HTTP PCM download]
    Download --> Client[RobotClient and ConsoleDemo]
    Client --> WAV[In-memory WAV encoding]
    WAV --> Hub[RobotHub conversation endpoint]
    Hub --> STT[Foundry speech to text]
    STT --> Mode{Agent mode}
    Mode --> Classic[Dotty Classic: local .NET AIAgent]
    Mode --> Connected[Dotty Connected: versioned Foundry Prompt Agent]
    Classic --> TTS[Optional shared Foundry text to speech]
    Connected --> TTS
    TTS --> Upload[RobotClient HTTP audio upload]
    Upload --> Playback[StackChan speaker playback]
```

This is sequential file-based audio, not real-time speech-to-speech. The
robot never calls Foundry directly. Each Long Press creates a separate turn.
Connected delegates its model, instructions, and configured tools to the
existing server-side Foundry agent.

## Requirements

- M5Stack StackChan with CoreS3, microphone, speaker, compatible Wi-Fi
  firmware, and a trusted isolated LAN. The robot API is unauthenticated.
- [.NET SDK 11.0.100](https://dotnet.microsoft.com/download), pinned by
  `global.json`.
- [Aspire CLI 17.0.0](https://aspire.dev/get-started/install-cli/).
- [Azure CLI](https://learn.microsoft.com/cli/azure/install-azure-cli) and
  an authorized Azure sign-in for real Foundry mode.
- A Microsoft Foundry project with speech-to-text and chat deployments.
  Add a text-to-speech deployment if spoken AI responses are wanted.
- For Connected mode, an existing Foundry Prompt Agent with its model,
  instructions, and optional toolbox configured in Foundry.

The public firmware folder contains an educational source subset checked
against the private stable 0.8.5 implementation. It is not a complete private
application, firmware package, or installation record. Redistribution rights
for project artwork and audio binaries are not verified, so those assets are
omitted. See [firmware limitations](firmware/README.md) and
[audio and avatar assets](docs/audio-assets.md). The root [MIT License](../../LICENSE)
covers eligible project-owned source and documentation only. See
[third-party notices](../../THIRD-PARTY-NOTICES.md) for dependency, font,
trademark, and asset exceptions.

## Configure local development

From the repository root:

```powershell
Set-Location .\episodes\episode-2
$app = ".\src\StackChan.AppHost\StackChan.AppHost.csproj"
```

Mock is the default and needs no Foundry settings. For real Foundry mode,
replace placeholders locally. Do not commit User Secrets or paste
authentication-bearing Dashboard URLs into shared output.

```powershell
dotnet user-secrets set "Parameters:voice-provider" "Foundry" --project $app
dotnet user-secrets set "Parameters:foundry-project-endpoint" "<https-project-endpoint>" --project $app
dotnet user-secrets set "Parameters:foundry-chat-deployment" "<chat-deployment>" --project $app
dotnet user-secrets set "Parameters:foundry-audio-endpoint" "<https-audio-endpoint>" --project $app
dotnet user-secrets set "Parameters:foundry-transcription-deployment" "<transcription-deployment>" --project $app
dotnet user-secrets set "Parameters:foundry-tts-deployment" "<speech-deployment>" --project $app
dotnet user-secrets set "Parameters:foundry-tts-voice" "<speech-voice>" --project $app
dotnet user-secrets set "Parameters:robot-ip" "<robot-private-ip>" --project $app
```

Text-to-speech is optional. Configure a Connected agent name and version with
the focused script:

```powershell
.\scripts\Set-Episode2Agent.ps1 `
  -FoundryAgentName "<foundry-agent-name>" `
  -FoundryAgentVersion "0"
```

Version `0` omits the version from `AgentReference`, allowing Foundry to
resolve its latest version. A positive integer selects that exact version.
Invalid values produce a configuration error. A missing explicit version
never falls back to latest. The model, system prompt, and Web Search toolbox
belong to the Foundry agent definition, not ConsoleDemo.
The optional agent name and version are visible in the Aspire Dashboard
parameter list; their values are treated as secrets.

For Dotty Classic in real Foundry mode, configure the local chat deployment.
Classic uses the sample's local instructions. For Dotty Connected, configure
the existing agent reference. Both modes share speech recognition, optional
speech synthesis, and robot playback.

## Start Aspire and talk to the robot

Sign in to Azure only for Foundry mode. Then start the application from the
Episode 02 directory:

```powershell
az login
aspire start
```

In the `consoledemo` terminal, choose **Talk to StackChan**, select
**Dotty Classic** or **Dotty Connected**, then Long Press the robot's ordinary
face area and speak. Each turn requires a new Long Press. Press **C** to cancel
the current operation, **Escape** to exit conversation mode, or **S** to
request global STOP. A STOP receipt is not physical torque-off verification.

Stop the same Aspire application with:

```powershell
aspire stop
```

## Mock mode and real AI mode

Mock is the default. It returns clearly labeled simulated transcript and
response text, makes no Foundry call, and does not synthesize or play speech.
It does not fake microphone capture or physical playback. Connected mode
requires Foundry and a configured agent; it never substitutes Mock output.

Foundry mode uses the configured project for speech-to-text. Dotty Classic
creates a local Microsoft Agent Framework `AIAgent` using the selected chat
deployment and the documented [Classic prompt](docs/agents/dotty-classic/system-prompt-v01.md).
Dotty Connected invokes the configured versioned Prompt Agent through
Microsoft Agent Framework. The remote agent owns its model, instructions,
and Web Search toolbox. Read the
[agent tutorials](docs/agent-framework.md) and
[Foundry setup guide](docs/foundry-agent-setup.md).

## Telemetry privacy

GenAI message-content capture is disabled by default. To explicitly inspect
your own prompt and response content in the local Aspire Dashboard:

```powershell
dotnet user-secrets set "Voice:Telemetry:EnableSensitiveData" "true" --project $app
```

Restart Aspire after changing configuration. Turn the opt-in off when done:

```powershell
dotnet user-secrets set "Voice:Telemetry:EnableSensitiveData" "false" --project $app
```

Only local development content should be used with this opt-in. The Dashboard
login URL may contain an authentication token and must remain private. See
[observability](docs/observability.md) for the filtered span attributes.

## Build and test the public sample

These commands build and run synthetic tests only. They do not contact
Foundry, flash firmware, or move a robot.

```powershell
dotnet build .\src\StackChan.AppHost\StackChan.AppHost.csproj
dotnet test .\tests\StackChan.RobotClient.Tests\StackChan.RobotClient.Tests.csproj
```

## Repository structure

- `firmware/usb-avatar/`: selected educational C++ firmware source.
- `src/RobotClient/StackChan.RobotClient/`: typed HTTP client and response
  validation.
- `src/RobotClient/StackChan.ConsoleDemo/`: menus, WAV encoding, and the
  shared voice turn.
- `src/RobotHub/StackChan.RobotHub/`: conversation endpoint, Foundry speech
  clients, Classic and Connected agents, and telemetry.
- `src/StackChan.AppHost/`: small Aspire composition with RobotHub and
  ConsoleDemo only.
- `tests/StackChan.RobotClient.Tests/`: synthetic client, provider, agent
  version, telemetry, and cancellation tests.
- `docs/`: focused audio, agent, Aspire, API, and observability guides.
- `scripts/Set-Episode2Agent.ps1`: local User Secrets helper for the agent
  name and version.

## Known limitations

- The public sample has not been physically validated as part of this
  publication. Private operator validation is separate evidence.
- The unauthenticated robot API must stay on a trusted isolated LAN.
- Audio is bounded and transient. Capture and playback are half-duplex.
- Local agent runs have no persistent conversation history.
- Unverified audio and avatar binaries are excluded. The educational firmware
  sources alone cannot reproduce a full firmware build without rights-cleared
  source assets and generated outputs.
- Canceling a local request does not prove that provider processing or billing
  stopped. Uncertain audio operations are not automatically replayed.

## Source tour

- [Microphone capture and Smart Capture](firmware/usb-avatar/include/MicrophoneCapture.h)
- [Firmware HTTP audio and personality routes](firmware/usb-avatar/include/LabPlatform.h)
- [RobotClient](src/RobotClient/StackChan.RobotClient/StackChanClient.cs)
- [WAV encoder](src/RobotClient/StackChan.ConsoleDemo/MicrophoneWav.cs)
- [Conversation mode](src/RobotClient/StackChan.ConsoleDemo/ConversationMode.cs)
- [Voice turn](src/RobotClient/StackChan.ConsoleDemo/VoiceTurn.cs)
- [RobotHub conversation endpoint](src/RobotHub/StackChan.RobotHub/VoiceConversation.cs)
- [Foundry clients and agents](src/RobotHub/StackChan.RobotHub/FoundryVoiceClients.cs)
- [Aspire AppHost](src/StackChan.AppHost/AppHost.cs)
- [Demo Code Map](docs/demo-code-map.md)
- [Episode 02 resources](LINKS.md)
- [Episode 03, coming soon](../episode-3/README.md)
