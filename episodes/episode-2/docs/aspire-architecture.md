# Aspire architecture

The public sample uses a deliberately small Aspire application:

```mermaid
flowchart TD
    AppHost[AppHost]
    AppHost --> Hub[robothub]
    AppHost --> Console[consoledemo native terminal]
    Console -->|WithReference and backend URL| Hub
    Console -->|local network HTTP| Robot[StackChan]
    Hub -->|configured provider only| Foundry[Microsoft Foundry]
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
configuration. `voice-provider` defaults to `Mock`; `Foundry` requires
project, chat, audio and transcription settings. TTS is optional. The robot
address is a local secret passed to ConsoleDemo as `ROBOT_IP`. The backend
endpoint is passed through Aspire resource discovery rather than a hard-coded
URL.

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
