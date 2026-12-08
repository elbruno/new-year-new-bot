# Episode 03 presentation code map

Line ranges and links refer to the public repository's `main` branch. Open these
files in VS Code alongside the private V08 runbook; the runbook and slides are
not included here. `LiveWalkthrough` is selected source from the current
project-owned application, not a second runnable client. The six existing
educational samples remain intact.

## Publication boundary

The repository's MIT license covers original project-owned source and docs.
This task authorizes the project-owned robot, voice, MCP, Aspire, notification,
and public-web-search source referenced below. The private issue records that
authorization to transfer imported Work IQ projects is undocumented. Their
source and dependent integration code are therefore not copied. Work IQ slides
link only to clearly labeled, independent fictional examples. The V08 deck and
runbook are not published or changed.

## Slide 03 — From Reactive to Proactive AI

**What to explain:** Console selection is mapped to a typed mode. The operator
initiates microphone capture; the local Foundry-backed Agent Framework agent
gets bounded robot tools, discovers the expression intersection, and records
one validated request. ConsoleDemo owns execution after speech playback and
voice ownership release. This is the actual project-owned Dotty Classic path,
not an educational simulation.

- `LiveWalkthrough/ConversationSelection.cs`, `ConversationSelection.ToAgentMode`, lines 6–26. The file isolates the current ConsoleDemo mode mapping without its unrelated Work IQ menu. [Open lines 6–26](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/LiveWalkthrough/ConversationSelection.cs#L6-L26).
- `LiveWalkthrough/ConversationMode.cs`, `ConversationMode.RunAsync`, lines 21–29 and 72–85. Shows the selected mode and waits for a new operator long press. [Open lines 21–29](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/LiveWalkthrough/ConversationMode.cs#L21-L29) · [capture wait](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/LiveWalkthrough/ConversationMode.cs#L72-L85).
- `LiveWalkthrough/ConversationMode.cs`, `ConversationMode.RunAsync`, lines 142–145, 162–190, and 198–205. Shows microphone audio handoff, Classic-only expression validation, and speech playback before deferral. [Open handoff](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/LiveWalkthrough/ConversationMode.cs#L142-L145) · [validate request](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/LiveWalkthrough/ConversationMode.cs#L162-L190) · [play speech](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/LiveWalkthrough/ConversationMode.cs#L198-L205).
- `LiveWalkthrough/VoiceAgentTools.cs`, `VoiceRobotApiToolReader.GetExpressionsAsync` and `VoiceAgentToolSession.CreateTools`, lines 57–76 and 152–181. Shows available expressions as the intersection of device-advertised and managed-supported IDs, plus local tool registration. [Expressions](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/LiveWalkthrough/VoiceAgentTools.cs#L57-L76) · [tool registration](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/LiveWalkthrough/VoiceAgentTools.cs#L152-L181).
- `LiveWalkthrough/VoiceAgentTools.cs`, `VoiceAgentToolSession.request_robot_expression`, lines 234–266. Shows exact-ID validation, a one-request limit, and that this tool records a request rather than sending a robot command. [Open request validation](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/LiveWalkthrough/VoiceAgentTools.cs#L234-L266).
- `LiveWalkthrough/FoundryVoiceClients.cs`, `FoundryVoiceAgent.RespondCoreAsync`, lines 229–273. Shows the local `AsAIAgent` construction, bounded function invocations, and `RunAsync`. [Open local agent](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/LiveWalkthrough/FoundryVoiceClients.cs#L229-L273).
- `LiveWalkthrough/FoundryVoiceConversationProvider.cs`, `FoundryVoiceConversationProvider.RespondAsync`, lines 49–68, 120–128, and 160–180. Shows transcription, local-agent invocation, and bounded speech synthesis. [Mode and transcription](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/LiveWalkthrough/FoundryVoiceConversationProvider.cs#L49-L68) · [agent](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/LiveWalkthrough/FoundryVoiceConversationProvider.cs#L120-L128) · [speech generation](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/LiveWalkthrough/FoundryVoiceConversationProvider.cs#L160-L180).
- `LiveWalkthrough/VoiceTurn.cs`, `VoiceTurn.RunAsync`, `PlayAsync`, and `ExecuteDeferredExpressionAsync`, lines 115–160, 321–370, and 372–412. Shows capture/audio processing, playback, and the separately validated deferred expression lifecycle. [Process turn](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/LiveWalkthrough/VoiceTurn.cs#L115-L160) · [playback](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/LiveWalkthrough/VoiceTurn.cs#L321-L370) · [deferred action](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/LiveWalkthrough/VoiceTurn.cs#L372-L412).

## Slide 07 — Bringing Copilot into Our .NET Applications

**What to explain:** The existing public SDK v2 example selects a configured
spawned runtime, starts the client, and creates a session. It uses
`ForSpawnedStdio`, not the slide's `ForStdio` spelling; do not conflate this
sample with the SDK v1 adapter.

- `CopilotV2/Program.cs`, `CopilotClient` setup and `CreateSessionAsync`, lines 15–29; package pin in `CopilotV2/CopilotV2.csproj`, line 11. **Educational equivalent**, not the live application's SDK v1 integration. [Client/session](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/CopilotV2/Program.cs#L15-L29) · [package pin](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/CopilotV2/CopilotV2.csproj#L11).

## Slide 08 — One Agent Abstraction, Different Runtimes

**What to explain:** The runbook's `FoundryAgentRunner` and
`CopilotAgentRunner` are backend implementations in the WorkAgent path that
uses Work IQ-dependent tool integration. That combined path is not copied while
transfer authorization is undocumented. Use this isolated example to explain
the Agent Framework boundary only: it uses a scripted in-memory chat client,
makes no model call, and does not demonstrate provider interchange.

- `FictionalAgent/Program.cs`, `ChatClientAgent` creation and `AIAgent.RunAsync`, lines 8–15. **Educational equivalent**, not either live backend. [Open agent example](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/FictionalAgent/Program.cs#L8-L15).

## Slide 09 — Copilot SDK + MAF: The Compatibility Challenge

**What to explain:** The public Episode 03 page records the live project's
validated SDK v1 pair and explicitly says it is not a v2 adapter. The separate
public SDK v2 sample pins 2.0.4. These examples do not establish that the pairs
are interchangeable or announce a v2 bridge.

- `README.md`, Agent Framework package pairing and compatibility note, lines 25–33. **Project documentation** of the validated pair and boundary. [Open compatibility note](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/README.md#L25-L33).
- `CopilotV2/CopilotV2.csproj`, `Microsoft.Copilot.SDK` 2.0.4, line 11. **Educational sample package pin**. [Open package reference](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/CopilotV2/CopilotV2.csproj#L11).

## Slide 10 — From Copilot to an AIAgent

**What to explain:** The runbook's `CopilotAgentRunner` is the Copilot SDK v1
adapter for the WorkAgent path and is not copied with that Work IQ-dependent
integration. The current Dotty Classic path independently creates a
Foundry-backed Agent Framework `AIAgent` and calls `RunAsync`; this is actual
project-owned Classic code, not the Copilot adapter. `FictionalAgent` is a safe
scripted alternative, not a live adapter demonstration.

- `LiveWalkthrough/FoundryVoiceClients.cs`, `FoundryVoiceAgent.RespondCoreAsync`, lines 255–273. **Actual project-owned Dotty Classic implementation**. [Open `AsAIAgent` and `RunAsync`](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/LiveWalkthrough/FoundryVoiceClients.cs#L255-L273).
- `FictionalAgent/Program.cs`, `ChatClientAgent` and `RunAsync`, lines 8–15. **Educational equivalent**, scripted and model-free. [Open sample](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/FictionalAgent/Program.cs#L8-L15).

## Slides 12–13 — Our Work IQ Agent Architecture / Building a Work IQ Agent with .NET

**What to explain:** The runbook references `WorkIqAgentService` and the Work
IQ Blazor `Home.razor` page. No imported Work IQ source, dependent integration,
tenant data, or Blazor implementation is published. The examples below are
independently authored, fictional Agent Framework and stdio MCP samples. They
do not connect to Work IQ, Foundry, a mailbox, Blazor, or a real tenant.

- `FictionalAgent/Program.cs`, `ChatClientAgent`, `AIAgent.RunAsync`, and `ScriptedChatClient`, lines 8–15 and 19–32. **Educational equivalent** for agent/tool flow only. [Agent](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/FictionalAgent/Program.cs#L8-L15) · [scripted client](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/FictionalAgent/Program.cs#L19-L32).
- `RobotTools/Program.cs`, local MCP stdio setup and fictional tools, lines 11–25 and 73–91. **Educational equivalent** for MCP discovery and calls; all robot results are simulated. [MCP client/server](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/RobotTools/Program.cs#L11-L25) · [fictional tools](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/RobotTools/Program.cs#L73-L91).

## Slide 14 — Two Ways to Retrieve Work Context

**What to explain:** The runbook's `WorkIqEmailMonitor` uses the Work IQ
integration and is not copied. The public deterministic evaluator below is
fictional and demonstrates only rule-based decision-making; it does not fetch
email metadata, poll a mailbox, or replace that monitor.

- `RobotTools/Program.cs`, `NotificationEvaluator.Evaluate`, lines 103–131. **Educational equivalent** for deterministic filtering only. [Open evaluator](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/RobotTools/Program.cs#L103-L131).
- `README.md`, sample limitations, lines 38–47. **Project documentation** confirming synthetic-only, no mailbox, no Work IQ. [Open limits](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/README.md#L38-L47).

## Slide 15 — The Complete Application Architecture

**What to explain:** The runbook's `AppHost` and `AgenticNotificationDemo`
describe a seven-resource topology and notification path that includes
WorkAgent/Work IQ-dependent integration. That composite is not reproduced.
The public Aspire example shows only a two-service discovery/readiness
relationship; use it to explain Aspire concepts, not the live topology or
notification ownership.

- `AspireDemo/AppHost/Program.cs`, two `AddDotnetProject` resources and their relationship, lines 6–13. **Educational equivalent**, not the live architecture. [Open AppHost](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/AspireDemo/AppHost/Program.cs#L6-L13).
- `AspireDemo/DemoClient/Program.cs`, service discovery configuration, lines 6–10. **Educational equivalent**. [Open client discovery](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/AspireDemo/DemoClient/Program.cs#L6-L10).

## Slide 16 — One AppHost, Multiple Intelligent Services

**What to explain:** This source shows AppHost resource wiring, health readiness,
and service discovery. The runbook's `scripts/AspireStart.ps1` is the
private-checkout startup helper; the public sample documents its own
`aspire run` command and does not replace that local startup procedure or the
seven-resource dashboard. Do not launch an AppHost during this source walkthrough.

- `AspireDemo/AppHost/Program.cs`, `demo-api` health check and `demo-client` reference, lines 6–13. **Educational equivalent**, two resources only. [Open AppHost](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/AspireDemo/AppHost/Program.cs#L6-L13).
- `AspireDemo/DemoApi/Program.cs`, health/liveness endpoints and fictional agent route, lines 39–43 and 51–58. **Educational equivalent**. [Health and route](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/AspireDemo/DemoApi/Program.cs#L39-L58).

## Slide 17 — Giving Our Agent the Right Tools

**What to explain:** The focused actual RobotMcp source contains only the
project-owned read-only robot status, firmware, and expression-capability
tools. It omits the server's fictional work-context tools. The independent
`RobotTools` example is also available, but its results are simulated.

- `LiveWalkthrough/RobotMcpTools.cs`, `RobotMcpTools.GetRobotStatus`, `GetFirmwareVersion`, and `GetAvailableRobotExpressions`, lines 1–27. **Actual project-owned MCP tool excerpt**, no Work IQ source. [Open robot MCP tools](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/LiveWalkthrough/RobotMcpTools.cs#L1-L27).
- `RobotTools/Program.cs`, `RobotTools` fictional tool methods, lines 73–91. **Educational equivalent**, not connected to RobotApi or a robot. [Open fictional tools](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/RobotTools/Program.cs#L73-L91).

## Slide 18 — When Should an Agent Interrupt You?

**What to explain:** The runbook's `ProactiveNotifications` service evaluates
fictional work context through a WorkAgent runner and a Work IQ-dependent tool
session, so that integration is not copied. The public example has its own
fictional cases and bounded in-process duplicate suppression; it does not use a
model, Work IQ, or notification delivery.

- `RobotTools/Program.cs`, `NotificationEvaluator.Evaluate`, lines 103–131. **Educational equivalent** for fictional important email, overdue meeting, routine suppression, and duplicate cases. [Open evaluator](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/RobotTools/Program.cs#L103-L131).
- `README.md`, proactive decision sample boundaries, lines 38–47. **Project documentation**; it states that the sample never delivers a notification or calls a model. [Open sample boundary](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/README.md#L38-L47).

## Slide 19 — From Agent Decision to Controlled Action

**What to explain:** The published evaluator is a deterministic fictional
example. It validates event fields, structured decision consistency, and
per-process duplicate IDs; it is not the WorkAgent's `ProactiveNotificationService`
or validator and never delivers a robot notification. That service's synthetic
work-context runner/tool-session integration is not the independent public
example.

- `RobotTools/Program.cs`, `ProactiveNotificationDecision` and `NotificationEvaluator.Evaluate` / `IsValidDecision`, lines 93–131. **Educational equivalent**, no model or physical action. [Open decision contract and validator](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/RobotTools/Program.cs#L93-L131).

## Slide 20 — The Automatic Notification Lifecycle

**What to explain:** The runbook references `WorkIqEmailMonitor`, its
`WorkAgentApi` control/status endpoints, and `AgenticNotificationDemo`. The
monitor and dependent Work IQ integration are not included. The public
evaluator consumes only synthetic events; it does not poll mail, arm a
background service, queue or deliver notifications, or access an inbox.

- `RobotTools/Program.cs`, `NotificationEvaluator.Evaluate`, lines 103–131. **Educational equivalent** for deterministic decision and duplicate handling only. [Open evaluator](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/RobotTools/Program.cs#L103-L131).
- `README.md`, explicit sample boundary, lines 38–47. **Project documentation** distinguishing the sample from a real monitor. [Open limits](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/README.md#L38-L47).

## Slide 21 — Getting Your Attention

**What to explain:** Actual application-owned output code checks firmware/boot
identity and STOP state, applies the existing Important expression and optional
RGB cue, and returns to Neutral. The speech is generated by the conversation
provider and played by ConsoleDemo. The separate optional head-gesture method
is not part of the demonstrated sequence; head motion remains deferred.

- `LiveWalkthrough/PhysicalNotificationOutput.cs`, `InitializeAsync`, `AlertAsync`, and `BeginAttentionLightsAsync`, lines 14–47 and 66–88. **Actual project-owned output code**. [Identity and expression](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/LiveWalkthrough/PhysicalNotificationOutput.cs#L14-L47) · [RGB cue](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/LiveWalkthrough/PhysicalNotificationOutput.cs#L66-L88).
- `LiveWalkthrough/PhysicalNotificationOutput.cs`, `ReturnToIdleAsync`, lines 174–186. **Actual project-owned Neutral return**. [Open Neutral return](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/LiveWalkthrough/PhysicalNotificationOutput.cs#L174-L186).
- `LiveWalkthrough/FoundryVoiceConversationProvider.cs`, bounded TTS generation, lines 160–180; `LiveWalkthrough/VoiceTurn.cs`, `PlayAsync`, lines 321–370. **Actual project-owned voice output**. [Speech generation](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/LiveWalkthrough/FoundryVoiceConversationProvider.cs#L160-L180) · [playback](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/LiveWalkthrough/VoiceTurn.cs#L321-L370).

## Slide 22 — How Aspire Helped Us Debug an AI Agent

**What to explain:** Server-side Classic and Connected/MCP deadlines are
configurable and bounded; server activities and histograms record durations.
The console separately records capture, backend, playback, and processing
durations. These are code paths, not a claim that the private Aspire dashboard
or trace data is available in this repository.

- `LiveWalkthrough/VoiceConversation.cs`, `BackendProcessingDuration` and `RequestTimeout`, lines 52–59 and 80–94. **Actual project-owned server timeout and telemetry source**. [Metrics](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/LiveWalkthrough/VoiceConversation.cs#L52-L59) · [timeout selection](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/LiveWalkthrough/VoiceConversation.cs#L80-L94).
- `LiveWalkthrough/VoiceConversation.cs`, `HandleAsync`, deadline and timing, lines 183–204 and 270–290. **Actual project-owned backend turn telemetry**. [Deadline](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/LiveWalkthrough/VoiceConversation.cs#L183-L204) · [timing](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/LiveWalkthrough/VoiceConversation.cs#L270-L290).
- `LiveWalkthrough/VoiceTurn.cs`, metric definitions, mode tags, and timeout selection, lines 30–112. **Actual project-owned console telemetry**. [Open voice telemetry](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/LiveWalkthrough/VoiceTurn.cs#L30-L112).
- `AspireDemo/DemoApi/Program.cs` and `AspireDemo/DemoClient/Program.cs`, OpenTelemetry source and ASP.NET/HTTP client instrumentation, lines 29–37 and 9–16. **Educational equivalent** for trace/export configuration, not the private AppHost trace or device spans. [API tracing](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/AspireDemo/DemoApi/Program.cs#L29-L37) · [client tracing](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/AspireDemo/DemoClient/Program.cs#L9-L16).

## Slide 23 — One Robot. One Application. Multiple Capabilities.

**What to explain:** The Connected voice implementation selects a configured
Foundry Agent Framework agent and calls it with the transcript. The slide's
web-search capability is configured in that Foundry agent, not implemented as
a Work IQ tool in the console. The separate public-web client below is another
project-owned implementation and accepts explicit public-information queries;
it is not the Connected voice call path.

- `LiveWalkthrough/FoundryVoiceConversationProvider.cs`, Connected mode selection, lines 49–71; `LiveWalkthrough/FoundryVoiceClients.cs`, `FoundryConnectedVoiceAgent.RespondAsync`, lines 286–326. **Actual project-owned Connected path**. [Mode selection](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/LiveWalkthrough/FoundryVoiceConversationProvider.cs#L49-L71) · [Connected agent](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/LiveWalkthrough/FoundryVoiceClients.cs#L286-L326).
- `LiveWalkthrough/FoundryWebSearchAgentClient.cs`, `FoundryWebSearchAgentClient.search_web`, lines 43–110. **Actual project-owned, separate public-web search implementation**, not the live Connected call path. [Open public-web search](https://github.com/elbruno/new-year-new-bot/blob/main/episodes/episode-3/LiveWalkthrough/FoundryWebSearchAgentClient.cs#L43-L110).

## Slides without a public project-source walkthrough

Slides 01–02, 04–06, 11, and 24–26 use framing, external product
documentation, or conclusions rather than project-owned source. Their
references remain in the private runbook; no private presentation material is
included here.

## VS Code navigation

Run these commands from PowerShell. `code --goto` opens only source files and
does not launch Aspire, ConsoleDemo, or a robot client.

```powershell
code --goto "D:\ghcpapp\new-year-new-bot\episodes\episode-3\LiveWalkthrough\ConversationSelection.cs:6"
code --goto "D:\ghcpapp\new-year-new-bot\episodes\episode-3\LiveWalkthrough\ConversationMode.cs:21"
code --goto "D:\ghcpapp\new-year-new-bot\episodes\episode-3\LiveWalkthrough\VoiceAgentTools.cs:152"
code --goto "D:\ghcpapp\new-year-new-bot\episodes\episode-3\LiveWalkthrough\FoundryVoiceClients.cs:229"
code --goto "D:\ghcpapp\new-year-new-bot\episodes\episode-3\LiveWalkthrough\VoiceTurn.cs:321"
code --goto "D:\ghcpapp\new-year-new-bot\episodes\episode-3\LiveWalkthrough\RobotMcpTools.cs:1"
code --goto "D:\ghcpapp\new-year-new-bot\episodes\episode-3\LiveWalkthrough\PhysicalNotificationOutput.cs:28"
code --goto "D:\ghcpapp\new-year-new-bot\episodes\episode-3\LiveWalkthrough\VoiceConversation.cs:80"
code --goto "D:\ghcpapp\new-year-new-bot\episodes\episode-3\LiveWalkthrough\FoundryWebSearchAgentClient.cs:43"
code --goto "D:\ghcpapp\new-year-new-bot\episodes\episode-3\CopilotV2\Program.cs:15"
code --goto "D:\ghcpapp\new-year-new-bot\episodes\episode-3\FictionalAgent\Program.cs:8"
code --goto "D:\ghcpapp\new-year-new-bot\episodes\episode-3\RobotTools\Program.cs:73"
code --goto "D:\ghcpapp\new-year-new-bot\episodes\episode-3\RobotTools\Program.cs:103"
code --goto "D:\ghcpapp\new-year-new-bot\episodes\episode-3\AspireDemo\AppHost\Program.cs:6"
code --goto "D:\ghcpapp\new-year-new-bot\episodes\episode-3\AspireDemo\DemoApi\Program.cs:29"
code --goto "D:\ghcpapp\new-year-new-bot\episodes\episode-3\AspireDemo\DemoClient\Program.cs:7"
code --goto "D:\ghcpapp\new-year-new-bot\episodes\episode-3\README.md:25"
```
