# Aspire architecture

The public sample uses a deliberately small Aspire application:

```mermaid
flowchart TD
    AppHost[AppHost]
    AppHost --> Hub[robothub]
    AppHost --> Console[consoledemo native terminal]
    Console -->|WithReference and backend URL| Hub
    Console -->|local network HTTP| Robot[StackChan]
    Hub -->|STT, selected agent, optional TTS| Foundry[Microsoft Foundry]
    AppHost --> Dashboard[Aspire Dashboard]
    Hub -. telemetry .-> Dashboard
    Console -. telemetry .-> Dashboard
```

`AppHost.cs` registers `robothub` with an HTTP endpoint and a health check.
It registers the interactive `consoledemo` project with
`.WithReference(robotHub)`, passes `robotHub.GetEndpoint("http")` as
`STACKCHAN_BACKEND_URL`, and uses `.WaitFor(robotHub)` before opening the
native terminal with `.WithTerminal()`.

The AppHost has no private WorkAgent, Products API, Companion UI, or
semantic-search services. It is intentionally not the complete private
application.

## Configuration

The AppHost reads local User Secrets, environment variables, and command-line
configuration. `voice-provider` defaults to `Mock`; `Foundry` requires a
project endpoint, chat deployment, audio endpoint, and transcription
deployment. TTS is optional. It exposes the optional
`foundry-agent-name` and `foundry-agent-version` parameters to RobotHub.
ConsoleDemo selects only the mode; RobotHub owns Foundry calls. The connected
timeout is 45 seconds and Classic uses 30 seconds. The robot address is a
local secret passed to ConsoleDemo as `ROBOT_IP`. The backend endpoint is
passed through Aspire resource discovery rather than a hard-coded URL.

The agent version is a string. `0` omits the version from the Foundry
`AgentReference` and asks Foundry to resolve latest. A positive integer
selects that exact version. Invalid values return an actionable diagnostic.
An unavailable explicit version does not fall back to latest.

GenAI message-content capture is disabled by default. Local developers may
explicitly opt in with `Voice:Telemetry:EnableSensitiveData=true` in AppHost
User Secrets to inspect their own prompt and response content in the local
Dashboard. Disable the setting after inspection. Never commit User Secrets or
share a token-bearing Dashboard URL.

Use User Secrets for local values. Do not commit credentials, private
addresses, actual deployment endpoints, or a token-bearing Dashboard URL.

## Start, inspect, and stop

From `episodes/episode-2`, start and stop with the native Aspire CLI:

```powershell
aspire start
aspire stop
```

The Aspire Dashboard presents resource status, logs, traces and metrics for
the local application. Keep the complete Dashboard login URL private because
it may include an authentication token. See
[observability](observability.md) for the sample's telemetry boundaries.

Official references: [Aspire CLI installation](https://aspire.dev/get-started/install-cli/)
and [Aspire documentation](https://aspire.dev/).
