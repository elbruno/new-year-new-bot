// Goal: Demonstrate MCP and a fictional, deterministic notification decision.
// Responsibilities: Host read-only synthetic tools and run a local MCP client.
// How it works: The client starts this executable in stdio server mode; no robot or mailbox is used.
using System.ComponentModel;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

if (args.Contains("--server"))
{
    var builder = Host.CreateApplicationBuilder();
    builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);
    builder.Services.AddMcpServer().WithStdioServerTransport().WithToolsFromAssembly();
    await builder.Build().RunAsync();
    return;
}

var transport = new StdioClientTransport(new StdioClientTransportOptions
{
    Name = "fictional-robot",
    Command = "dotnet",
    Arguments = [typeof(RobotTools).Assembly.Location, "--server"]
});
await using var client = await McpClient.CreateAsync(transport);
var tools = await client.ListToolsAsync();
string[] expected = ["get_robot_status", "get_firmware_version", "get_available_robot_expressions", "get_fictional_events"];
if (expected.Any(name => !tools.Any(tool => tool.Name == name)))
    throw new InvalidOperationException("The simulated server did not advertise all expected tools.");

async Task<string> CallAsync(string name)
{
    var result = await client.CallToolAsync(name, new Dictionary<string, object?>());
    if (result.IsError == true) throw new InvalidOperationException($"Tool failed: {name}");
    return string.Join("", result.Content.OfType<TextContentBlock>().Select(block => block.Text));
}

foreach (string name in expected[..3])
    Console.WriteLine($"{name}: {await CallAsync(name)}");
var events = JsonSerializer.Deserialize<FictionalEvent[]>(await CallAsync("get_fictional_events"))
    ?? throw new InvalidOperationException("No fictional events were returned.");
var evaluator = new NotificationEvaluator();
foreach (var item in events.Concat(events.Take(1)))
{
    var decision = evaluator.Evaluate(item);
    Console.WriteLine($"{item.Id}: {decision.Disposition} - {decision.Reason}");
}

if (args.Contains("--self-test"))
{
    var checks = new NotificationEvaluator();
    if (events.Length != 3 || checks.Evaluate(events[0]).Disposition != "notify"
        || checks.Evaluate(events[0]).Disposition != "duplicate"
        || checks.Evaluate(events[1]).Disposition != "notify"
        || checks.Evaluate(events[2]).Disposition != "ignore"
        || checks.Evaluate(new("bad", "email", "unknown@example.invalid", "IMPORTANT", false)).Disposition != "ignore"
        || checks.Evaluate(new("case", "email", "TEAM@EXAMPLE.INVALID", "important update", false)).Disposition != "notify"
        || checks.Evaluate(new("other", "email", "team@example.invalid", "Routine", false)).Disposition != "ignore"
        || checks.Evaluate(new("unknown", "other", "", "", false)).Disposition != "invalid"
        || checks.Evaluate(new("", "email", "team@example.invalid", "IMPORTANT", false)).Disposition != "invalid")
        throw new InvalidOperationException("Synthetic notification checks failed.");
    Console.WriteLine("PASS: MCP discovery/calls and synthetic notification checks");
}

[McpServerToolType]
public static class RobotTools
{
    [McpServerTool(Name = "get_robot_status"), Description("Return fictional robot status, not a device reading.")]
    public static string Status() => "simulated: idle";

    [McpServerTool(Name = "get_firmware_version"), Description("Return a fictional firmware version.")]
    public static string Firmware() => "simulated: 0.0.0";

    [McpServerTool(Name = "get_available_robot_expressions"), Description("Return fictional expression names.")]
    public static string Expressions() => "neutral, attentive";

    [McpServerTool(Name = "get_fictional_events"), Description("Return fictional email, meeting and routine events.")]
    public static string Events() => JsonSerializer.Serialize(new FictionalEvent[]
    {
        new("email-1", "email", "team@example.invalid", "IMPORTANT: rehearsal", false),
        new("meeting-1", "meeting", "", "Rehearsal", true),
        new("routine-1", "email", "team@example.invalid", "Daily update", false)
    });
}

public sealed record FictionalEvent(string Id, string Kind, string Sender, string Subject, bool Overdue);
public sealed record ProactiveNotificationDecision(string EventId, string Disposition, string Reason);

public sealed class NotificationEvaluator
{
    // Per-process, bounded teaching example; not durable or safe across multiple instances.
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    public ProactiveNotificationDecision Evaluate(FictionalEvent item)
    {
        if (string.IsNullOrWhiteSpace(item.Id) || item.Id.Length > 80 || item.Subject is null || item.Subject.Length > 200
            || item.Sender is null || item.Sender.Length > 200 || item.Kind is not ("email" or "meeting"))
            return new(item.Id ?? "", "invalid", "Invalid event fields");
        if (_seen.Contains(item.Id)) return new(item.Id, "duplicate", "Already evaluated");
        if (_seen.Count >= 100) return new(item.Id, "invalid", "Session capacity reached");
        _seen.Add(item.Id);
        bool important = item.Kind == "email"
            && string.Equals(item.Sender, "team@example.invalid", StringComparison.OrdinalIgnoreCase)
            && item.Subject.Contains("IMPORTANT", StringComparison.OrdinalIgnoreCase);
        bool overdue = item.Kind == "meeting" && item.Overdue;
        return important || overdue
            ? new(item.Id, "notify", important ? "Important fictional email" : "Overdue fictional meeting")
            : new(item.Id, "ignore", "Routine or unrecognized event");
    }
}
