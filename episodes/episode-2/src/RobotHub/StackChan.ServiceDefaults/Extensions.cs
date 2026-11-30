// Goal: Configure common health, service discovery, and telemetry defaults.
// Responsibilities: Register shared instrumentation and filter sensitive traffic.
// How it works: Host builders opt into the defaults and map development health endpoints.
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Microsoft.AspNetCore.Http;

namespace Microsoft.Extensions.Hosting;

public static class Extensions
{
    private const string HealthEndpointPath = "/health";
    private const string AlivenessEndpointPath = "/alive";

    public static TBuilder AddServiceDefaults<TBuilder>(this TBuilder builder,
        bool enableOtlpExporter = true)
        where TBuilder : IHostApplicationBuilder
    {
        builder.ConfigureOpenTelemetry(enableOtlpExporter);
        builder.AddDefaultHealthChecks();
        builder.Services.AddServiceDiscovery();
        builder.Services.ConfigureHttpClientDefaults(http =>
        {
            http.AddStandardResilienceHandler();
            http.AddServiceDiscovery();
        });
        return builder;
    }

    public static TBuilder ConfigureOpenTelemetry<TBuilder>(this TBuilder builder,
        bool enableOtlpExporter = true)
        where TBuilder : IHostApplicationBuilder
    {
        builder.Logging.AddOpenTelemetry(logging =>
        {
            logging.IncludeFormattedMessage = true;
            logging.IncludeScopes = false;
        });
        builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.None);
        builder.Logging.AddFilter("System.Net.Http.HttpClient", LogLevel.None);
        builder.Logging.AddFilter<OpenTelemetryLoggerProvider>(
            "Microsoft.AspNetCore", LogLevel.None);
        builder.Logging.AddFilter<OpenTelemetryLoggerProvider>(
            "System.Net.Http.HttpClient", LogLevel.None);
        builder.Logging.AddFilter<OpenTelemetryLoggerProvider>((category, _) =>
            category is "Robot.DeviceEvents" or "Robot.Companion" or
                "StackChan.WorkAgent.WorkAgentOrchestrator");

        builder.Services.AddOpenTelemetry()
            .WithMetrics(metrics => metrics
                .AddMeter("StackChan.Companion.Metadata", "StackChan.WorkAgent.Metadata")
                .AddMeter("Microsoft.AspNetCore.Hosting")
                .AddMeter("StackChan.Voice.GenAI.Private")
                .AddHttpClientInstrumentation()
                .AddRuntimeInstrumentation()
                .AddView(instrument => instrument.Meter.Name == "StackChan.Voice.GenAI.Private"
                    ? new MetricStreamConfiguration
                    {
                        TagKeys = ["gen_ai.operation.name", "gen_ai.token.type"]
                    }
                    : instrument.Name.StartsWith("http.", StringComparison.Ordinal)
                    ? new MetricStreamConfiguration
                    {
                        TagKeys = ["http.request.method", "http.response.status_code"]
                    }
                    : null))
            .WithTracing(tracing => tracing
                .AddSource(builder.Environment.ApplicationName)
                .AddSource("StackChan.Companion.Metadata", "StackChan.WorkAgent.Metadata", "StackChan.Voice",
                    "StackChan.Voice.GenAI", "StackChan.Console")
                .AddAspNetCoreInstrumentation(options =>
                {
                    options.Filter = IsTelemetrySafeRequest;
                })
                .AddHttpClientInstrumentation(options =>
                {
                    options.FilterHttpRequestMessage = IsTelemetrySafeHttpRequest;
                }));

        if (enableOtlpExporter &&
            !string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
        {
            builder.Services.AddOpenTelemetry().UseOtlpExporter();
        }

        return builder;
    }

    private static bool IsTelemetrySafeRequest(HttpContext context) =>
        !context.Request.QueryString.HasValue &&
        !context.Request.Path.StartsWithSegments(HealthEndpointPath) &&
        !context.Request.Path.StartsWithSegments(AlivenessEndpointPath) &&
        !context.Request.Path.StartsWithSegments("/api/wifi-avatar") &&
        !context.Request.Path.StartsWithSegments("/api/display") &&
        !context.Request.Path.StartsWithSegments("/_blazor") &&
        !context.Request.Path.StartsWithSegments("/api/wifi-avatar/events") &&
        !context.Request.Path.StartsWithSegments("/api/wifi-avatar/synthetic") &&
        !context.Request.Path.StartsWithSegments("/internal/work-agent") &&
        !context.Request.Path.StartsWithSegments("/agent") &&
        !context.Request.Query.ContainsKey("address");

    private static bool IsTelemetrySafeHttpRequest(HttpRequestMessage request)
    {
        Uri? uri = request.RequestUri;
        if (uri is null || uri.Query.Length != 0 ||
            !(uri.AbsolutePath.Equals(HealthEndpointPath, StringComparison.Ordinal) ||
                uri.AbsolutePath.Equals(AlivenessEndpointPath, StringComparison.Ordinal) ||
                uri.AbsolutePath.Equals("/api/conversation", StringComparison.Ordinal)))
            return false;
        return uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            uri.Host.Equals("robothub", StringComparison.OrdinalIgnoreCase) ||
            (IPAddress.TryParse(uri.Host, out var address) && IPAddress.IsLoopback(address));
    }

    public static TBuilder AddDefaultHealthChecks<TBuilder>(this TBuilder builder)
        where TBuilder : IHostApplicationBuilder
    {
        builder.Services.AddHealthChecks()
            .AddCheck("self", () => HealthCheckResult.Healthy(), ["live"]);
        return builder;
    }

    public static WebApplication MapDefaultEndpoints(this WebApplication app)
    {
        if (app.Environment.IsDevelopment())
        {
            app.MapHealthChecks(HealthEndpointPath);
            app.MapHealthChecks(AlivenessEndpointPath, new HealthCheckOptions
            {
                Predicate = check => check.Tags.Contains("live")
            });
        }

        return app;
    }
}
