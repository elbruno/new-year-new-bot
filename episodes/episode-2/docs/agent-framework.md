# Microsoft Agent Framework

The Foundry voice path builds an `IChatClient` for the configured Responses
deployment, adapts it to an `AIAgent`, and invokes one independent run for the
current transcript. The agent implementation is in
[`FoundryVoiceClients.cs`](../src/RobotHub/StackChan.RobotHub/FoundryVoiceClients.cs).

```csharp
IChatClient chat = client.GetProjectResponsesClient()
    .AsIChatClientWithStoredOutputDisabled(chatDeployment);

AIAgent agent = chat.AsAIAgent(
    name: "StackChan",
    instructions: Instructions);

var response = await agent.RunAsync(
    transcript,
    cancellationToken: cancellationToken);
```

The actual code also applies OpenTelemetry middleware with sensitive-data
capture disabled and disposes request-local clients and the agent.

## Instructions and identity

The current prompt asks for short, spoken responses in the user's language,
accurate descriptions of the implementation, and no claims about physical
actions that have not been implemented. It is a prompt, not an authorization
boundary.

The approved assistant name is **Dotty - Your .NET AI Desk Companion**.
StackChan is the physical robot platform. This public sample's agent code
still uses the historical display/name value `"StackChan"` and historical
instructions, so this documentation does not imply that the implementation
has been renamed or that it already uses Dotty branding. Dotty Connected is a
planned next evolution, not implemented here.

## Configuration and turn scope

The public AppHost passes the Foundry project endpoint and chat deployment to
RobotHub. `FoundryVoiceAgent` uses `AzureCliCredential`, disables SDK message
logging and SDK retries, disables provider distributed tracing, and requests
stored output disabled. The endpoint and deployment are configuration, not
hard-coded source values.

The provider constructs a new agent for each `RespondAsync` call and invokes
`RunAsync` without a shared `AgentSession`. Each physical Long Press is a
separate turn; this sample has no persistent memory, conversation history,
tools, MCP integration, or multi-agent orchestration.

`Microsoft.Extensions.AI` is used for `IChatClient` and its OpenTelemetry
middleware. `VoiceGenAiTelemetry` projects a bounded set of safe framework
observations into the sample's public telemetry source.

See [Aspire configuration](aspire-architecture.md) and
[observability](observability.md).
