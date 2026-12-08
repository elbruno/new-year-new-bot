# Aspire and observability

This independent fictional example orchestrates two .NET services. `demo-client`
resolves `demo-api` using Aspire service discovery. The API provides readiness
at `/health`, liveness at `/alive`, and a scripted Agent Framework agent and
function tool at `/scenario`. It records parent `agent.run` and child
`tool.get_fictional_status` activities, without model, prompt or tool content
in custom spans. This is not the seven-resource live demonstration.

## Prerequisites and packages

- .NET SDK 11.0.100 and the [Aspire CLI](https://aspire.dev/).
- AppHost: `Aspire.Hosting.AppHost` 17.0.0 and `Aspire.Hosting.Dotnet` 17.0.0.
- API: `Microsoft.Agents.AI` 1.28.0 (via FictionalAgent),
  `OpenTelemetry.Extensions.Hosting` 1.21.0,
  `OpenTelemetry.Exporter.OpenTelemetryProtocol` 1.21.0, and
  `OpenTelemetry.Instrumentation.AspNetCore` 1.21.0.
- Client: `Microsoft.Extensions.ServiceDiscovery` 11.0.0, the OpenTelemetry
  hosting, OTLP and ASP.NET Core packages above, and
  `OpenTelemetry.Instrumentation.Http` 1.21.0.

No cloud authentication, physical robot, mailbox or external model is needed.
The agent, tool and their data are simulated. Package restore requires access
to the packages or an existing local cache.

## Build and run

From `episodes/episode-3`:

```powershell
dotnet build AspireDemo/AppHost
dotnet build AspireDemo/DemoApi
dotnet build AspireDemo/DemoClient
dotnet run --project AspireDemo/DemoApi -- --self-test
aspire run --apphost AspireDemo/AppHost
```

Use the dashboard link printed by Aspire on your own machine. Open the
`demo-client` HTTP endpoint and then inspect traces for the HTTP request,
`agent.run` and its `tool.get_fictional_status` child. Health and readiness
appear for the API resource. The services export OTLP traces when Aspire sets
`OTEL_EXPORTER_OTLP_ENDPOINT`; do not share dashboard login URLs or raw traces.
No private endpoint or credential configuration is needed.

## Validation and limitations

All three projects were built using cached packages. The agent/tool parent-child
span self-test, API liveness/readiness and client discovery were checked using
isolated services. The complete AppHost startup and dashboard export were not
run during this release, so dashboard rendering is not verified. The API uses a
scripted client, not live inference; traces are illustrative, not production
monitoring or hardware acceptance. A clean offline restore passed using the
existing cache; an online restore was not attempted.
