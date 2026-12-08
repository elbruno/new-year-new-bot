# Live application source walkthrough

This folder contains selected, authorized source from the current project-owned
StackChan application for the Episode 03 code walkthrough. Except for
`ConversationSelection.cs` and `RobotMcpTools.cs`, the C# files are byte-for-byte
source snapshots. The selection file isolates the conversation-mode mapping;
the RobotMcp file contains only the three robot-read tools and omits the
synthetic work-context tools.

These files are source references, not a standalone runnable project. They rely
on the application's RobotClient, configuration, and service registrations.
Do not run them as a second robot client during the presentation. The imported
Work IQ source and code dependent on that import are intentionally absent.
Slides about Work IQ use the independent fictional examples documented in the
[Episode 03 code map](../DEMO-CODE-MAP.md).
