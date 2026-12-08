// Goal: Expose a fictional agent interaction with content-free tracing.
// Responsibilities: Provide readiness and run the real Agent Framework with a scripted client.
// How it works: OpenTelemetry records parent agent and child function-tool activities.
using System.Diagnostics;
using Microsoft.Agents.AI;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using OpenTelemetry.Trace;

using var source = new ActivitySource("Episode03.Agent");
if (args.Contains("--self-test"))
{
    var stopped = new List<(string Name, ActivitySpanId Id, ActivitySpanId Parent)>();
    using var listener = new ActivityListener
    {
        ShouldListenTo = candidate => candidate.Name == source.Name,
        Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
        ActivityStopped = activity => stopped.Add((activity.DisplayName, activity.SpanId, activity.ParentSpanId))
    };
    ActivitySource.AddActivityListener(listener);
    var result = await RunFictionalAgent(source, CancellationToken.None);
    var agentSpan = stopped.Single(span => span.Name == "agent.run");
    var toolSpan = stopped.Single(span => span.Name == "tool.get_fictional_status");
    if (!result.Contains("simulated: idle", StringComparison.Ordinal) || toolSpan.Parent != agentSpan.Id)
        throw new InvalidOperationException("The synthetic agent/tool trace failed.");
    Console.WriteLine("PASS: fictional agent/tool spans share the expected parent");
    return;
}

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddHealthChecks().AddCheck("ready", () => HealthCheckResult.Healthy(), tags: ["ready"]);
builder.Services.AddOpenTelemetry().WithTracing(tracing =>
{
    tracing.AddSource("Episode03.Agent").AddAspNetCoreInstrumentation();
    if (!string.IsNullOrEmpty(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
        tracing.AddOtlpExporter();
});
var app = builder.Build();
app.MapHealthChecks("/health", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") });
app.MapHealthChecks("/alive", new HealthCheckOptions { Predicate = _ => false });
app.MapGet("/scenario", async (CancellationToken cancellationToken) =>
    Results.Text(await RunFictionalAgent(source, cancellationToken)));
app.Run();

static async Task<string> RunFictionalAgent(ActivitySource source, CancellationToken cancellationToken)
{
    using var activity = source.StartActivity("agent.run");
    var tool = AIFunctionFactory.Create((Func<string>)(() =>
    {
        using var toolActivity = source.StartActivity("tool.get_fictional_status");
        return "simulated: idle";
    }));
    using var chat = new ScriptedChatClient(tool.Name);
    AIAgent agent = new ChatClientAgent(chat, instructions: "Use the fictional status tool.", tools: [tool]);
    var response = await agent.RunAsync("What is the fictional robot status?", cancellationToken: cancellationToken);
    return response.ToString();
}
