# Episode 02: Build Its AI Brain with .NET and Aspire

December 1, 2026 | [New Year, New Bot series](https://developer.microsoft.com/en-us/reactor/series/s-1734/) |
[Episode event](https://developer.microsoft.com/en-us/reactor/events/27762/) |
[Resource hub](LINKS.md)

This educational sample shows one complete, sequential voice turn between a
StackChan CoreS3 robot and a .NET application. The robot captures microphone
audio and plays a returned WAV. `RobotClient` transfers data, `RobotHub`
coordinates speech recognition, Microsoft Agent Framework inference and
optional speech synthesis, and Aspire starts the backend and interactive
console.

```mermaid
flowchart TD
    Press[Long Press on robot] --> Smart[Smart Capture]
    Smart --> PCM[16 kHz mono PCM16 buffer]
    PCM --> Download[HTTP PCM download]
    Download --> Client[RobotClient and ConsoleDemo]
    Client --> WAV[In-memory input WAV]
    WAV --> Hub[RobotHub conversation endpoint]
    Hub --> STT[Foundry speech to text]
    STT --> Agent[Microsoft Agent Framework]
    Agent --> TTS[Optional Foundry text to speech]
    TTS --> Output[24 kHz mono PCM16 WAV]
    Output --> Upload[RobotClient HTTP upload]
    Upload --> Speaker[StackChan speaker]
```

The flow is not real-time speech-to-speech. Each Long Press creates a separate
turn. The robot never calls Microsoft Foundry directly, and the sample does
not add conversation memory, tools, MCP, or multi-agent orchestration.

## Requirements

- M5Stack StackChan with CoreS3, working microphone and speaker, compatible
  Wi-Fi firmware, and a trusted isolated LAN. The robot API is unauthenticated.
- [.NET SDK 11.0.100](https://dotnet.microsoft.com/download), pinned by
  `global.json`.
- [Aspire CLI](https://aspire.dev/get-started/install-cli/) 17.0.0.
- [Azure CLI](https://learn.microsoft.com/cli/azure/install-azure-cli) for
  real Foundry mode.
- A Microsoft Foundry project with a chat deployment and an Azure OpenAI audio
  resource with transcription and, optionally, speech generation deployments
  for real voice mode.

The public firmware source is an educational 0.8.5 source snapshot, not an
installer or proof of the exact image on any device. Avatar artwork and audio
files whose redistribution rights are not verified are intentionally omitted.
See [firmware limitations](firmware/README.md) and
[audio assets](docs/audio-assets.md).

## Start the sample

From the repository root, enter the Episode 02 directory:

```powershell
Set-Location .\episodes\episode-2
```

For a real robot, configure its private address and Foundry values in AppHost
User Secrets. Replace placeholders locally and never commit these values:

```powershell
$app = ".\src\StackChan.AppHost\StackChan.AppHost.csproj"
dotnet user-secrets set "Parameters:robot-ip" "<robot-private-ip>" --project $app
dotnet user-secrets set "Parameters:voice-provider" "Foundry" --project $app
dotnet user-secrets set "Parameters:foundry-project-endpoint" "<https-project-endpoint>" --project $app
dotnet user-secrets set "Parameters:foundry-chat-deployment" "<chat-deployment>" --project $app
dotnet user-secrets set "Parameters:foundry-audio-endpoint" "<https-audio-resource-endpoint>" --project $app
dotnet user-secrets set "Parameters:foundry-transcription-deployment" "<transcription-deployment>" --project $app
dotnet user-secrets set "Parameters:foundry-tts-deployment" "<speech-deployment>" --project $app
dotnet user-secrets set "Parameters:foundry-tts-voice" "coral" --project $app
```

Omit the TTS deployment if speech output is not configured. Sign in with an
authorized Azure CLI identity, then start Aspire:

```powershell
az login
aspire start
```

Aspire starts `robothub` and the `consoledemo` terminal. In the native
`consoledemo` terminal, choose **Talk to StackChan**, then Long Press the
robot's ordinary face area and speak. Use **C** to cancel the current
operation, **Escape** to exit conversation mode, or **S** to request global
STOP. A STOP receipt is not physical torque-off verification.

Stop the Aspire application from the same directory:

```powershell
aspire stop
```

Keep the complete Dashboard login URL private. Do not expose its authentication
token in a recording, screenshot, terminal transcript, or shared message.

## Mock and Foundry modes

Mock is the default provider. To select it explicitly:

```powershell
dotnet user-secrets set "Parameters:voice-provider" "Mock" --project $app
```

Mock returns clearly labeled simulated transcript and response text. It makes
no Foundry call and does not synthesize or play speech. ConsoleDemo still uses
the physical robot's Long Press capture and playback path; Mock does not fake
robot audio or device behavior.

Foundry mode runs speech-to-text, a fresh agent invocation and optional
text-to-speech. Provider failures are reported, not converted into simulated
results. The Azure CLI identity is used by RobotHub. The physical robot never
receives Foundry credentials or endpoints.

## What is and is not included

The public sample intentionally contains only the Episode 02 voice-focused
RobotClient, ConsoleDemo, RobotHub and Aspire resources. It does not copy the
complete private application, its Companion UI, WorkAgent, Products API,
semantic-search services, private configuration, production assets or
deployment workflow. The public AppHost is a teaching composition, not the
private canonical AppHost.

Capture is PCM16 mono at 16 kHz, with Smart Capture ending on silence or at
15 seconds. ConsoleDemo creates the input WAV in memory. Returned speech is
validated PCM16 mono at 24 kHz, up to 30 seconds. Audio is transient, not
stored as a new microSD file. Capture and playback are half-duplex.

The firmware uses bounded, identity-correlated requests and does not replay
uncertain writes. Canceling a local operation does not prove that a remote
provider stopped processing or billing. There is no always-on listening or
persistent conversation history. The public sample has not been validated on
every hardware revision or network.

## Source tour

- [Firmware microphone and HTTP implementation](firmware/usb-avatar/)
- [RobotClient](src/RobotClient/StackChan.RobotClient/StackChanClient.cs)
- [WAV encoder](src/RobotClient/StackChan.ConsoleDemo/MicrophoneWav.cs)
- [Conversation mode](src/RobotClient/StackChan.ConsoleDemo/ConversationMode.cs)
- [Voice turn](src/RobotClient/StackChan.ConsoleDemo/VoiceTurn.cs)
- [RobotHub endpoint](src/RobotHub/StackChan.RobotHub/VoiceConversation.cs)
- [Foundry clients and agent](src/RobotHub/StackChan.RobotHub/FoundryVoiceClients.cs)
- [Aspire AppHost](src/StackChan.AppHost/AppHost.cs)
- [Demo Code Map](docs/demo-code-map.md)
- [Resource hub](LINKS.md)
