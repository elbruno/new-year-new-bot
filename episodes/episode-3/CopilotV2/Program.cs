// Goal: Show an opt-in Copilot SDK v2 session with an explicitly selected runtime.
// Responsibilities: Refuse implicit live calls and reject permission requests.
// How it works: A configured compatible runtime receives one fictional prompt over stdio.
using Microsoft.Copilot;
using Microsoft.Copilot.Rpc;

if (!args.Contains("--live"))
{
    Console.WriteLine("No runtime started. See the README before opting into --live.");
    return;
}
string? runtime = Environment.GetEnvironmentVariable("COPILOT_EXAMPLE_RUNTIME");
if (string.IsNullOrWhiteSpace(runtime) || !Path.IsPathFullyQualified(runtime) || !File.Exists(runtime))
    throw new InvalidOperationException("Set COPILOT_EXAMPLE_RUNTIME to a compatible, absolute runtime path.");

await using var client = new CopilotClient(new CopilotClientOptions
{
    Mode = CopilotClientMode.CodingAgent,
    Runtime = RuntimeConnection.ForSpawnedStdio(path: runtime)
});
await client.StartAsync();
await using var session = await client.CreateSessionAsync(new CreateSessionOptions
{
    EnableConfigDiscovery = false,
    Tools = new SessionToolOptions { AvailableTools = [] },
#pragma warning disable MCPSDK001 // The SDK marks permission decisions experimental.
    Permissions = new SessionPermissionOptions { OnRequest = (_, _) => Task.FromResult(PermissionDecision.Reject("Not available in this example")) }
#pragma warning restore MCPSDK001
});
var reply = await session.SendAndWaitAsync(new MessageOptions { Prompt = "Give a one-sentence greeting from a fictional desk robot." }, TimeSpan.FromSeconds(60));
Console.WriteLine(reply?.Data.Content ?? "No response received.");
