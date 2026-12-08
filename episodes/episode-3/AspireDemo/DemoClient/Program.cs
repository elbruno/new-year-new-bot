// Goal: Invoke the fictional agent API through Aspire service discovery.
// Responsibilities: Expose a simple HTTP entry point and client/server tracing.
// How it works: The logical demo-api address is resolved from AppHost configuration.
using OpenTelemetry.Trace;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddServiceDiscovery();
builder.Services.ConfigureHttpClientDefaults(http => http.AddServiceDiscovery());
builder.Services.AddHttpClient("api", client => client.BaseAddress = new Uri("http://demo-api"));
builder.Services.AddOpenTelemetry().WithTracing(tracing =>
{
    tracing.AddAspNetCoreInstrumentation().AddHttpClientInstrumentation();
    if (!string.IsNullOrEmpty(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
        tracing.AddOtlpExporter();
});
var app = builder.Build();
app.MapGet("/", async (IHttpClientFactory factory, CancellationToken cancellationToken) =>
    await factory.CreateClient("api").GetStringAsync("/scenario", cancellationToken));
app.Run();
