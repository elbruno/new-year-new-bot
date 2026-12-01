# Tutorial: Dotty Connected

Dotty Connected invokes an existing Microsoft Foundry Prompt Agent through
Microsoft Agent Framework. The project endpoint and agent name/version are
configured locally. The remote agent controls its model, instructions, and
toolbox. See the [Foundry Agent setup tutorial](foundry-agent-setup.md) for
remote setup guidance.

## Choose latest or an exact version

`foundry-agent-version` is a string configuration value containing
non-negative decimal digits:

- `0` constructs `AgentReference` without a version, allowing Foundry to
  resolve latest.
- A positive integer is passed as the exact requested version.
- Empty, negative, or non-numeric values are rejected with an actionable
  configuration error.
- An unavailable exact version does not trigger a retry or latest fallback.

```csharp
FoundryAgentReferenceSelection selection =
    FoundryVoiceSettings.RequireAgentReference(configuration);
AIAgent agent = projectClient.AsAIAgent(selection.Reference);
var response = await agent.RunAsync(transcript, cancellationToken: cancellationToken);
```

The SDK response contract used by this sample does not expose the actual
version selected for a latest reference. The telemetry records requested
version and resolution strategy, and does not invent a resolved latest value.

## Run the sample

Configure the Foundry project and speech deployments, then set the agent
reference using the [local configuration script](agents/dotty-connected/configuration.md#aspire-parameters).
Run `az login`, then `aspire start` from the Episode 02 directory. Select
**Dotty Connected** in ConsoleDemo and initiate a conversation with a Long
Press. Use `aspire stop` to finish.

The sample's [FoundryVoiceClients.cs](../src/RobotHub/StackChan.RobotHub/FoundryVoiceClients.cs)
and [FoundryVoiceConversationProvider.cs](../src/RobotHub/StackChan.RobotHub/FoundryVoiceConversationProvider.cs)
contain the runnable integration. The [v04 prompt file](agents/dotty-connected/system-prompt-v04.md)
is a documentation snapshot only; it does not change the remote agent.
