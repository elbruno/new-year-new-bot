# Episode 02: Build Its AI Brain with .NET and Aspire

December 1, 2026 | [Series](https://elbruno.github.io/new-year-new-bot/) |
[Register](https://aka.ms/newyearnewbot) | [Resource hub](LINKS.md)

Learn how a physical robot and a .NET application exchange audio, how
Microsoft Foundry transcribes and synthesizes speech, how Microsoft Agent
Framework generates a response, and how Aspire and OpenTelemetry expose the
flow. The sample reuses the voice implementation demonstrated on the robot.

```mermaid
flowchart TD
    Press[Physical Long Press] --> Capture[Microphone Capture]
    Capture --> Client[RobotClient]
    Client --> Hub[RobotHub]
    Hub --> STT[Foundry Speech to Text]
    STT --> Agent[Microsoft Agent Framework]
    Agent --> TTS[Foundry Text to Speech]
    TTS --> Client
    Client --> Speaker[Physical Speaker]
```

Aspire starts RobotHub and the ConsoleDemo interactive terminal. ConsoleDemo
uses RobotClient to communicate directly with the robot on its local network
and sends the captured WAV to RobotHub. RobotHub calls Foundry using the Azure
CLI identity. Trace context correlates the console and backend turn; the Aspire
Dashboard shows timing and content-free GenAI spans. Prompt, response and audio
content are not exported as telemetry.

The robot shows blue **Listening** during local capture, purple **Thinking**
while the conversation is processed, and green **Speaking** during playback.
The firmware restores its prior avatar and RGB state when the interaction
settles. A new physical Long Press is required for every turn.

## Prerequisites

- M5Stack StackChan with CoreS3, microphone, speaker, network access, and
  compatible 0.7.5 Wi-Fi firmware. The [firmware source and build
  instructions](firmware/README.md) are included; do not assume the source
  matches the image installed on your device.
- A trusted, isolated LAN. The robot HTTP API has no authentication and must
  not be exposed to the internet.
- [.NET SDK 11.0.100](https://dotnet.microsoft.com/download),
  [Aspire CLI 17.0.0](https://aspire.dev/get-started/install-cli/), and
  [Azure CLI](https://learn.microsoft.com/cli/azure/install-azure-cli).
- For real voice: access to a Microsoft Foundry project and a Responses-compatible
  chat deployment, plus an Azure OpenAI audio resource with transcription and
  text-to-speech deployments. Deployment availability and permissions vary.

## Quickstart

1. Clone the repository and enter the example. While this change is a draft,
   switch to its review branch before entering the directory; after it is
   merged, use the default branch instead.

   ```powershell
   git clone https://github.com/elbruno/new-year-new-bot.git
   Set-Location new-year-new-bot
   git switch feature/episode-02-voice-aspire  # Draft review only
   Set-Location episodes\episode-2
   ```

2. Store your robot's private IPv4 address and Foundry settings in the
   AppHost's .NET User Secrets. Replace every placeholder:

   ```powershell
   $app = ".\src\StackChan.AppHost\StackChan.AppHost.csproj"
   dotnet user-secrets set "Parameters:robot-ip" "<your-robot-private-ip>" --project $app
   dotnet user-secrets set "Parameters:voice-provider" "Foundry" --project $app
   dotnet user-secrets set "Parameters:foundry-project-endpoint" "<https-foundry-project-endpoint>" --project $app
   dotnet user-secrets set "Parameters:foundry-chat-deployment" "<chat-deployment>" --project $app
   dotnet user-secrets set "Parameters:foundry-audio-endpoint" "<https-azure-openai-resource-endpoint>" --project $app
   dotnet user-secrets set "Parameters:foundry-transcription-deployment" "<transcription-deployment>" --project $app
   dotnet user-secrets set "Parameters:foundry-tts-deployment" "<tts-deployment>" --project $app
   dotnet user-secrets set "Parameters:foundry-tts-voice" "<tts-voice>" --project $app
   ```

   `coral` is the default voice when the voice setting is omitted. User Secrets
   are local development storage, not an encrypted production vault. Do not
   commit or share the values.

3. Sign in with an identity authorized to invoke the configured deployments:

   ```powershell
   az login --tenant <your-tenant-id>
   ```

4. Run `aspire start`. Open the complete Dashboard URL printed by the CLI.
   Never share the URL's authentication token.
5. In the Dashboard, open **consoledemo > Actions > Terminal**, then select
   **Talk to StackChan**.
6. Long Press the robot display and speak. Observe the response and correlated
   conversation and GenAI traces in the Dashboard. Press `C` to cancel the
   current audio operation, `Esc` to exit conversation mode, or `S` to request
   STOP and exit.
7. When finished, run `aspire stop` from this directory.

The example's `Directory.Build.rsp` disables MSBuild node reuse with
`-nodeReuse:false`. It is a local workaround for
[dotnet/msbuild#15213](https://github.com/dotnet/msbuild/issues/15213), not an
upstream MSBuild fix.

## Mock mode and tests

Set `Parameters:voice-provider` to `Mock` and restart Aspire to get a simulated
transcript and response without a Foundry call. Mock does not synthesize or
play speech. ConsoleDemo still needs a compatible physical robot for its normal
Long Press capture flow; Mock alone does not simulate the robot.

The synthetic tests use fake devices and providers and do not contact a robot
or Foundry:

```powershell
dotnet test .\tests\StackChan.RobotClient.Tests\StackChan.RobotClient.Tests.csproj
```

## Audio, safety, and limitations

- Capture is PCM16 mono at 16 kHz, up to 15 seconds. ConsoleDemo wraps the
  transient PCM in an in-memory WAV. Capture and playback are half-duplex.
- Speech playback accepts PCM16 mono at 24 kHz, up to 30 seconds. If synthesized
  speech is oversized or invalid, the original text is retained and invalid
  audio is not uploaded to the robot.
- No always-on listening or conversation history is provided. Canceled,
  no-speech, stale, or uncertain captures are not replayed. A canceled local
  request does not prove that remote inference or billing was canceled.
- STOP is a request with an explicit receipt, not proof of physical torque-off.
  STOP API recovery and confirmation are not fully resolved; the example does
  not clear STOP or replay an uncertain write.
- The public AppHost runs only `robothub` and `consoledemo`. Unlike the
  integrated private AppHost, it does not start WorkAgent, the product catalog,
  semantic search, or the Companion interface. Its RobotHub hosts only the
  voice endpoint and health checks. The voice pipeline and client are reused,
  while configuration and host composition are simplified for this example.
- Foundry failure does not silently fall back to Mock. Audio is held in memory;
  verify the privacy and retention policies of any cloud provider you use.

## Source tour

- [RobotClient](src/RobotClient/StackChan.RobotClient/StackChanClient.cs)
  handles device HTTP requests and boot/request identities.
- [MicrophoneWav](src/RobotClient/StackChan.ConsoleDemo/MicrophoneWav.cs)
  builds the input WAV; [ConversationMode](src/RobotClient/StackChan.ConsoleDemo/ConversationMode.cs)
  coordinates physical turns and cancellation.
- [VoiceTurn](src/RobotClient/StackChan.ConsoleDemo/VoiceTurn.cs) sends audio to
  the backend and plays a validated response.
- [VoiceConversation](src/RobotHub/StackChan.RobotHub/VoiceConversation.cs)
  validates incoming audio. [FoundryVoiceClients](src/RobotHub/StackChan.RobotHub/FoundryVoiceClients.cs)
  contains STT, agent, and TTS clients.
- [AppHost](src/StackChan.AppHost/AppHost.cs) wires the resources and native
  terminal; [VoiceGenAiTelemetry](src/RobotHub/StackChan.RobotHub/VoiceGenAiTelemetry.cs)
  projects content-free GenAI spans.
