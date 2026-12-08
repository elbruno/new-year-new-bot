// Goal: Orchestrate the fictional Episode 03 observability sample.
// Responsibilities: Publish two services and their discovery and readiness relationship.
// How it works: Aspire passes the API endpoint to the client and waits for API health.
using Aspire.Hosting;

var builder = DistributedApplication.CreateBuilder(args);
var api = builder.AddDotnetProject("demo-api", "../DemoApi/DemoApi.csproj")
    .WithHttpEndpoint()
    .WithHttpHealthCheck("/health");
builder.AddDotnetProject("demo-client", "../DemoClient/DemoClient.csproj")
    .WithHttpEndpoint()
    .WithReference(api)
    .WaitFor(api);
builder.Build().Run();
