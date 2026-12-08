# Episode 03: Give Your Bot an Agentic Brain

December 8, 2026 | [Microsoft Reactor event](https://developer.microsoft.com/en-us/reactor/events/27763/) | [Resources](LINKS.md)

These independently written educational examples use fictional data. They do
not connect to a real robot, mailbox, Work IQ tenant, or the Episode 02 app.
They are not the application shown in a live demonstration.

## Six concepts and actual sample status

1. **Copilot SDK v2:** [CopilotV2](CopilotV2/Program.cs) selects a spawned
   runtime and contains an opt-in session/prompt. The project compiles and its
   default offline path runs; the runtime, sign-in and live response have **not**
   been tested. Package: `Microsoft.Copilot.SDK` 2.0.4. SDK v2 and runtime
   protocol versions must match; an arbitrary installed CLI may not work.
2. **Agent Framework:** [FictionalAgent](FictionalAgent/Program.cs) runs an
   `AIAgent.RunAsync` with instructions and a fictional function tool against a
   scripted in-memory chat client. Package: `Microsoft.Agents.AI` 1.28.0.
   It makes no model call. The official `Microsoft.Agents.AI.GitHub.Copilot`
   1.28.0 adapter depends on `GitHub.Copilot.SDK` 1.0.14; it is **not** a v2
   adapter. Foundry is another possible provider, not exercised here. A v2
   bridge is only a proposal; no such library or package is published here.
3. **MCP server:** [RobotTools](RobotTools/Program.cs) provides stdio tools
   `get_robot_status`, `get_firmware_version`, and
   `get_available_robot_expressions`, plus `get_fictional_events`. Package:
   `ModelContextProtocol` 2.4.0; hosting: `Microsoft.Extensions.Hosting` 10.0.0.
4. **Proactive decisions:** `ProactiveNotificationDecision` and
   `NotificationEvaluator` in [RobotTools](RobotTools/Program.cs) validate
   events, decide on fictional important email and overdue meetings, ignore
   routine events, and suppress duplicate IDs for this process only. The
   bounded 100-ID cache is neither durable nor distributed. The sample never
   delivers a notification, drives a device, or calls a model.
5. **Direct MCP client:** RobotTools starts its own simulated server, discovers
   and calls its tools and evaluates fictional events with deterministic
   case-insensitive sender and subject checks. It is not a Work IQ client or
   a real email monitor; no LLM participates.
6. **Aspire and observability:** no Episode 03 AppHost, discovery, health check,
   or OpenTelemetry agent/tool trace example is included in this release.
   See the independently runnable [Episode 02 Aspire sample](../episode-2/README.md)
   and [Aspire documentation](https://aspire.dev/). It must not be interpreted
   as an Episode 03 seven-resource topology or as evidence of these examples.

## Run the offline examples

Install [.NET SDK 11.0.100](https://dotnet.microsoft.com/download/dotnet/11.0)
and run from `episodes/episode-3`:

```powershell
dotnet run --project RobotTools -- --self-test
dotnet run --project FictionalAgent
dotnet run --project CopilotV2
```

The first command launches a local stdio MCP child process and checks discovery,
tool calls, validation, case-insensitive filters, and duplicate handling. The
second checks the scripted agent/tool round trip. The last **does not start a
runtime**. Restore requires access to NuGet unless dependencies are cached.
The recorded checks used cached packages; a clean online restore was not
verified because the NuGet API TLS connection failed in the test environment.

## Optional Copilot v2 live example — untested

Running with `--live` may use an existing authenticated Copilot account and
send the fictional prompt to a provider. It requires an authorized account,
a compatible v2 runtime executable and its supporting assets; see the
[SDK setup](https://github.com/microsoft/copilot-sdk/blob/main/dotnet/README.md)
and [v2 migration notes](https://github.com/microsoft/copilot-sdk/blob/main/docs/v2-breaking-changes.md).
The project intentionally skips automatic runtime download. To opt in on
PowerShell, set the path locally and do not commit it:

```powershell
$env:COPILOT_EXAMPLE_RUNTIME = '<absolute path to compatible copilot-runtime executable>'
dotnet run --project CopilotV2 -- --live
```

The example supplies an empty tool allowlist and rejects permission requests,
but these restrictions and live behavior are **not verified** against a runtime.
Do not treat them as a security boundary or use real data. Failures are not
retried. Never publish credentials, local configuration or telemetry.

## Presentation and licensing

Presentation distribution is unavailable pending owner and classification-label
clarification. No presentation file is included.

Original source and documentation are covered by the [MIT license](../../LICENSE);
see [third-party notices](../../THIRD-PARTY-NOTICES.md) for dependencies and assets.
