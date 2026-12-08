// Goal: Keep the live console's conversation choices aligned with backend modes.
// Responsibilities: Label and translate Classic, Connected, and MCP choices only.
// How it works: This focused excerpt mirrors the current ConsoleDemo selection logic.
using StackChan.RobotClient;

internal enum ConversationMenuChoice { DottyClassic, DottyConnected, DottyMcp, Back }

internal static class ConversationSelection
{
    internal static string ConversationMenuLabel(ConversationMenuChoice item) => item switch
    {
        ConversationMenuChoice.DottyClassic => "Dotty Classic",
        ConversationMenuChoice.DottyConnected => "Dotty Connected",
        ConversationMenuChoice.DottyMcp => "Dotty MCP",
        ConversationMenuChoice.Back => "Back",
        _ => throw new ArgumentOutOfRangeException(nameof(item))
    };

    internal static VoiceAgentMode ToAgentMode(ConversationMenuChoice choice) => choice switch
    {
        ConversationMenuChoice.DottyClassic => VoiceAgentMode.Classic,
        ConversationMenuChoice.DottyConnected => VoiceAgentMode.Connected,
        ConversationMenuChoice.DottyMcp => VoiceAgentMode.Mcp,
        _ => throw new ArgumentOutOfRangeException(nameof(choice))
    };
}
