# Dotty and Microsoft Agent Framework

Episode 02 demonstrates two agent construction paths in one voice pipeline.
Both receive the transcript produced by Foundry speech-to-text. Both return
text to the same optional Foundry text-to-speech client.

```mermaid
flowchart TD
    Transcript[Recognized transcript] --> Select{Requested mode}
    Select --> Classic[Dotty Classic]
    Select --> Connected[Dotty Connected]
    Classic --> Local[Local AIAgent with model and prompt]
    Local --> ClassicResult[Agent response]
    Connected --> Reference[Configured AgentReference]
    Reference --> Remote[Existing Foundry Prompt Agent]
    Remote --> ConnectedResult[Agent response]
    ClassicResult --> Shared[Shared response and optional TTS]
    ConnectedResult --> Shared
```

The sample targets the pinned Microsoft Agent Framework packages in the
Episode 02 project. The source and synthetic tests are the runnable examples.
See the focused [Dotty Classic tutorial](dotty-classic.md),
[Dotty Connected tutorial](dotty-connected.md), and
[Foundry Agent setup](foundry-agent-setup.md).

## Dotty Classic

Classic constructs an in-process `AIAgent` using the Foundry project client,
the configured chat deployment, and the sample's documented instructions.
It does not use a remote Prompt Agent or remote toolbox.

```csharp
IChatClient chat = client.GetProjectResponsesClient()
    .AsIChatClientWithStoredOutputDisabled(chatDeployment);
AIAgent agent = chat.AsAIAgent(name: "Dotty", instructions: Instructions);
var response = await agent.RunAsync(transcript, cancellationToken: cancellationToken);
```

The implementation is in
[FoundryVoiceClients.cs](../src/RobotHub/StackChan.RobotHub/FoundryVoiceClients.cs).
The approved prompt snapshot is
[system-prompt-v01.md](agents/dotty-classic/system-prompt-v01.md).

## Dotty Connected

Connected references an existing Foundry Prompt Agent. Its model,
instructions, and configured tools remain managed in the Foundry project.
The sample does not recreate the agent, duplicate its Web Search tool, or
fall back to Classic or Mock if configuration or invocation fails.

```csharp
var reference = version == 0
    ? new AgentReference(agentName)
    : new AgentReference(agentName, version.ToString(CultureInfo.InvariantCulture));
var agent = projectClient.AsAIAgent(reference);
var response = await agent.RunAsync(transcript, cancellationToken);
```

The version is read from Aspire configuration, validated as a non-negative
integer, and preserved as a string for the SDK reference. Version `0` omits
the version argument so Foundry resolves latest. A positive integer requests
that exact version. An unavailable explicit version is an error, never a
latest-version fallback.

The current SDK response contract does not expose the resolved version when
latest is requested. Telemetry records the requested value and resolution
strategy, and records the actual resolved version only when the service
provides it. The sample does not infer a resolved version.

See the implementation in
[FoundryVoiceClients.cs](../src/RobotHub/StackChan.RobotHub/FoundryVoiceClients.cs)
and the versioned prompt snapshot at
[system-prompt-v04.md](agents/dotty-connected/system-prompt-v04.md).

## Shared voice pipeline

`VoiceConversation` accepts the selected mode and a WAV request from
RobotClient. `FoundryVoiceConversationProvider` performs transcription,
invokes the selected agent, optionally synthesizes the response, and returns
the same response shape for both modes. The ConsoleDemo applies a 30-second
Classic or 45-second Connected deadline, with a client timeout margin.
Cancellation stops local waiting and is propagated through the request; it
does not guarantee provider-side work has stopped.

```mermaid
flowchart TD
    Robot[StackChan microphone] --> PCM[PCM download]
    PCM --> Encode[RobotClient WAV encoding]
    Encode --> Endpoint[RobotHub voice endpoint]
    Endpoint --> STT[Foundry speech-to-text]
    STT --> Agent[Classic or Connected agent]
    Agent --> TTS[Optional shared text-to-speech]
    TTS --> Upload[HTTP audio upload]
    Upload --> Speaker[StackChan speaker]
```

## Mock mode

Mock is selected by default and is distinct from real Foundry execution. Its
synthetic transcript and response are visibly identified and make no provider
calls. Connected mode cannot silently return Mock output. Mock can validate
the request path without an Azure sign-in, model deployment, or Foundry agent.

## Source map

- [Foundry client construction and agent invocation](../src/RobotHub/StackChan.RobotHub/FoundryVoiceClients.cs)
- [Provider selection, deadlines, and telemetry](../src/RobotHub/StackChan.RobotHub/FoundryVoiceConversationProvider.cs)
- [Conversation endpoint](../src/RobotHub/StackChan.RobotHub/VoiceConversation.cs)
- [Agent and mode tests](../tests/StackChan.RobotClient.Tests/FoundryVoiceConversationTests.cs)
- [Configuration and Aspire parameters](../src/StackChan.AppHost/AppHost.cs)
