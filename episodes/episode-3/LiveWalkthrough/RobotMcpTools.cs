// Goal: Show the current RobotMcp read-only robot tool surface.
// Responsibilities: Expose status, firmware version, and advertised expression capabilities.
// How it works: Each MCP tool delegates to the typed RobotApi client; work-context tools are omitted.
using System.ComponentModel;
using ModelContextProtocol.Server;
using StackChan.RobotClient;

namespace StackChan.RobotMcp;

[McpServerToolType]
internal sealed class RobotMcpTools(RobotApiClient robotApi)
{
    [McpServerTool(Name = "get_robot_status")]
    [Description("Read the current robot status. Returns live status from the internal RobotApi service.")]
    public Task<RobotStatus> GetRobotStatus(CancellationToken cancellationToken) =>
        robotApi.GetStatusAsync(cancellationToken);

    [McpServerTool(Name = "get_firmware_version")]
    [Description("Read the current robot firmware and protocol versions.")]
    public Task<RobotVersion> GetFirmwareVersion(CancellationToken cancellationToken) =>
        robotApi.GetVersionAsync(cancellationToken);

    [McpServerTool(Name = "get_available_robot_expressions")]
    [Description("List device-advertised and managed-supported robot expressions as separate capabilities.")]
    public Task<RobotExpressionCapabilities> GetAvailableRobotExpressions(CancellationToken cancellationToken) =>
        robotApi.GetExpressionCapabilitiesAsync(cancellationToken);
}
