// Goal: Give Dotty Classic a small, bounded robot tool surface.
// Responsibilities: Read robot facts through RobotApi and record one deferred expression request.
// How it works: Typed HTTP reads use Aspire discovery; expression tools only return a request for ConsoleDemo.
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Net.Http.Json;
using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Extensions.AI;
using StackChan.RobotClient;

namespace StackChan.RobotHub;

internal sealed record RobotStatusToolResult(bool Available, string Outcome, bool? Quiet, string? Message);
internal sealed record RobotVersionToolResult(bool Available, string Outcome, string? FirmwareVersion,
    int? ProtocolVersion, string? Message);
internal sealed record RobotExpressionsToolResult(bool Available, string Outcome, string[] Expressions,
    string? Message);
internal sealed record RobotExpressionRequestToolResult(string Outcome, string? Expression, string Message);

internal interface IVoiceRobotToolReader
{
    bool IsConfiguredForLiveRobot { get; }
    Task<RobotStatusToolResult> GetStatusAsync(CancellationToken cancellationToken);
    Task<RobotVersionToolResult> GetVersionAsync(CancellationToken cancellationToken);
    Task<RobotExpressionsToolResult> GetExpressionsAsync(CancellationToken cancellationToken);
}

internal sealed class VoiceRobotApiToolReader(HttpClient http, IConfiguration configuration) : IVoiceRobotToolReader
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(3);

    public bool IsConfiguredForLiveRobot =>
        configuration["WifiAvatar:Transport"]?.Equals("Simulated", StringComparison.OrdinalIgnoreCase) != true &&
        IsPrivateIpv4(configuration["WifiAvatar:DefaultAddress"]);

    public async Task<RobotStatusToolResult> GetStatusAsync(CancellationToken cancellationToken)
    {
        var (status, outcome) = await ReadAsync<RobotStatus>(
            "/api/robot/status", cancellationToken);
        return outcome == "success"
            ? new(true, outcome, status!.Quiet, null)
            : new(false, outcome, null, UnavailableMessage(outcome));
    }

    public async Task<RobotVersionToolResult> GetVersionAsync(CancellationToken cancellationToken)
    {
        var (version, outcome) = await ReadAsync<RobotVersion>(
            "/api/robot/version", cancellationToken);
        if (outcome == "success" && version is { FirmwareVersion.Length: > 0, ProtocolVersion: > 0 })
            return new(true, outcome, version.FirmwareVersion, version.ProtocolVersion, null);
        if (outcome == "success") outcome = "invalid_response";
        return new(false, outcome, null, null, UnavailableMessage(outcome));
    }

    public async Task<RobotExpressionsToolResult> GetExpressionsAsync(CancellationToken cancellationToken)
    {
        var (capabilities, outcome) = await ReadAsync<RobotExpressionCapabilities>(
            "/api/robot/expressions", cancellationToken);
        if (outcome != "success" || capabilities is null ||
            capabilities.DeviceAvailableExpressions is null ||
            capabilities.ManagedSupportedExpressions is null)
        {
            outcome = outcome == "success" ? "invalid_response" : outcome;
            return new(false, outcome, [], UnavailableMessage(outcome));
        }

        string[] expressions = RobotExpressionCatalog.AssistantExpressionIds
            .Where(id =>
                capabilities.DeviceAvailableExpressions.Contains(id, StringComparer.Ordinal) &&
                capabilities.ManagedSupportedExpressions.Contains(id, StringComparer.Ordinal))
            .ToArray();
        return new(true, outcome, expressions, null);
    }

    private async Task<(T? Value, string Outcome)> ReadAsync<T>(string path, CancellationToken cancellationToken)
        where T : class
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(RequestTimeout);
        try
        {
            using var response = await http.GetAsync(path, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            if (!response.IsSuccessStatusCode)
                return (null, await ErrorOutcomeAsync(response, deadline.Token));

            var value = await response.Content.ReadFromJsonAsync<T>(cancellationToken: deadline.Token);
            return value is null ? (null, "invalid_response") : (value, "success");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return (null, "timeout");
        }
        catch (HttpRequestException)
        {
            return (null, "unavailable");
        }
        catch (JsonException)
        {
            return (null, "invalid_response");
        }
    }

    private static async Task<string> ErrorOutcomeAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.StatusCode == HttpStatusCode.GatewayTimeout)
            return "timeout";
        if (response.StatusCode == HttpStatusCode.BadGateway)
            return "invalid_response";
        try
        {
            using var problem = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
            if (problem.RootElement.TryGetProperty("code", out var code) &&
                code.ValueKind == JsonValueKind.String &&
                code.GetString() is "simulated" or "not_configured" or "unavailable" or "timeout" or "invalid_response")
                return code.GetString()!;
        }
        catch (JsonException)
        {
        }
        return "unavailable";
    }

    private static bool IsPrivateIpv4(string? value)
    {
        if (value is null || !IPAddress.TryParse(value, out var address) ||
            address.AddressFamily != AddressFamily.InterNetwork || address.ToString() != value)
            return false;
        byte[] bytes = address.GetAddressBytes();
        return bytes[0] == 10 ||
            (bytes[0] == 172 && bytes[1] is >= 16 and <= 31) ||
            (bytes[0] == 192 && bytes[1] == 168);
    }

    private static string UnavailableMessage(string outcome) => outcome switch
    {
        "simulated" => "RobotClient tools do not access a physical robot in simulated mode.",
        "not_configured" => "RobotHub has no valid robot connection configured. No live state is available.",
        "timeout" => "The robot read timed out. No live state is available.",
        "invalid_response" => "The robot returned an invalid response. No live state is available.",
        _ => "The robot is unreachable. No live state is available."
    };

}

internal sealed class VoiceAgentToolSession(IVoiceRobotToolReader reader, bool allowExpressionRequest)
{
    private const int MaximumToolInvocations = 5;
    private int toolInvocations;
    private string? requestedExpressionId;

    internal string? RequestedExpressionId => Volatile.Read(ref requestedExpressionId);
    internal bool ExpressionRequestAvailable => allowExpressionRequest && reader.IsConfiguredForLiveRobot;

    internal IList<AITool> CreateTools()
    {
        List<AITool> tools =
        [
            AIFunctionFactory.Create((Func<CancellationToken, Task<RobotStatusToolResult>>)get_robot_status),
            AIFunctionFactory.Create((Func<CancellationToken, Task<RobotVersionToolResult>>)get_firmware_version),
            AIFunctionFactory.Create((Func<CancellationToken, Task<RobotExpressionsToolResult>>)get_available_robot_expressions)
        ];
        if (ExpressionRequestAvailable)
            tools.Add(AIFunctionFactory.Create(
                (Func<string, CancellationToken, Task<RobotExpressionRequestToolResult>>)request_robot_expression));
        return tools;
    }

    internal string Instructions => ExpressionRequestAvailable
        ? "Use the available robot tools for current status, firmware version, and expression availability. " +
          "Use request_robot_expression only after a clear user request for one listed expression. " +
          "That tool records a deferred request and does not send a robot command. The application may execute it only " +
          "after speech playback completes and safety checks pass. Never claim the expression completed."
        : "Use the available read-only robot tools for current facts. No robot expression action tool is available. " +
          "Do not claim to control the robot or infer unavailable state.";

    [Description("Read the current robot status. Returns only live connectivity and quiet state, not device identity or raw payloads.")]
    public async Task<RobotStatusToolResult> get_robot_status(CancellationToken cancellationToken)
    {
        if (!TryBegin("get_robot_status")) return StatusLimitResult();
        try
        {
            var result = await reader.GetStatusAsync(cancellationToken);
            SetOutcome(result.Outcome);
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            SetOutcome("cancelled");
            throw;
        }
    }

    [Description("Read the current robot firmware and protocol versions.")]
    public async Task<RobotVersionToolResult> get_firmware_version(CancellationToken cancellationToken)
    {
        if (!TryBegin("get_firmware_version")) return VersionLimitResult();
        try
        {
            var result = await reader.GetVersionAsync(cancellationToken);
            SetOutcome(result.Outcome);
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            SetOutcome("cancelled");
            throw;
        }
    }

    [Description("List only the supported allow-listed robot expression identifiers.")]
    public async Task<RobotExpressionsToolResult> get_available_robot_expressions(CancellationToken cancellationToken)
    {
        if (!TryBegin("get_available_robot_expressions")) return ExpressionsLimitResult();
        try
        {
            var result = await reader.GetExpressionsAsync(cancellationToken);
            SetOutcome(result.Outcome);
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            SetOutcome("cancelled");
            throw;
        }
    }

    [Description("Record one request for a listed robot expression. It will not be sent until the spoken reply has completed.")]
    public Task<RobotExpressionRequestToolResult> request_robot_expression(
        [Description("One exact identifier from get_available_robot_expressions.")] string expression,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryBegin("request_robot_expression"))
            return Task.FromResult(new RobotExpressionRequestToolResult(
                "limit_reached", null, "The per-turn tool limit was reached; no request was recorded."));
        if (!ExpressionRequestAvailable)
        {
            SetOutcome("unavailable");
            return Task.FromResult(new RobotExpressionRequestToolResult(
                "unavailable", null, "The deferred expression tool is unavailable; no request was recorded."));
        }
        if (!RobotExpressionCatalog.TryParseAssistantExpressionId(expression, out RobotExpression parsed))
        {
            SetOutcome("rejected");
            return Task.FromResult(new RobotExpressionRequestToolResult(
                "rejected", null, "Unsupported expression. Choose one exact identifier from the available list."));
        }

        string id = StackChanClient.ExpressionId(parsed);
        if (Interlocked.CompareExchange(ref requestedExpressionId, id, null) is not null)
        {
            SetOutcome("limit_reached");
            return Task.FromResult(new RobotExpressionRequestToolResult(
                "limit_reached", null, "Only one expression may be requested per conversation turn."));
        }

        Activity.Current?.SetTag("voice.expression.requested", id);
        SetOutcome("requested");
        return Task.FromResult(new RobotExpressionRequestToolResult(
            "requested", id, "Recorded for possible execution after speech playback. The robot has not received a command."));
    }

    private bool TryBegin(string name)
    {
        Activity.Current?.SetTag("voice.tool.name", name);
        bool allowed = Interlocked.Increment(ref toolInvocations) <= MaximumToolInvocations;
        if (!allowed) SetOutcome("limit_reached");
        return allowed;
    }

    private static void SetOutcome(string outcome) => Activity.Current?.SetTag("voice.tool.outcome", outcome);

    private static RobotStatusToolResult StatusLimitResult() =>
        new(false, "limit_reached", null, "The per-turn tool limit was reached.");
    private static RobotVersionToolResult VersionLimitResult() =>
        new(false, "limit_reached", null, null, "The per-turn tool limit was reached.");
    private static RobotExpressionsToolResult ExpressionsLimitResult() =>
        new(false, "limit_reached", [], "The per-turn tool limit was reached.");
}
