# Tutorial: Dotty Classic

Dotty Classic creates a local Microsoft Agent Framework `AIAgent` backed by
the configured Foundry chat deployment. The prompt is part of the sample;
the model deployment is supplied through local AppHost configuration. Classic
does not require a remote Prompt Agent or toolbox.

## Configure and run

Configure `voice-provider` as `Foundry`, the project endpoint, and the chat
deployment in AppHost User Secrets. Configure the speech-to-text endpoint and
deployment for microphone conversations. Use the copy-ready commands in the
[Episode 02 README](../README.md#configure-local-development), then run:

```powershell
az login
aspire start
```

Choose **Dotty Classic** from ConsoleDemo and begin a turn with a Long Press.
Stop the application with `aspire stop`.

## Agent construction

The implementation creates the Foundry Responses chat client with stored
output disabled, adds the sample prompt, and invokes one independent run:

```csharp
IChatClient chat = client.GetProjectResponsesClient()
    .AsIChatClientWithStoredOutputDisabled(settings.ChatDeployment);
AIAgent agent = chat.AsAIAgent(name: "Dotty", instructions: Instructions);
var response = await agent.RunAsync(transcript, cancellationToken: cancellationToken);
```

See the actual implementation in
[`FoundryVoiceClients.cs`](../src/RobotHub/StackChan.RobotHub/FoundryVoiceClients.cs)
and the exact [Classic prompt snapshot](agents/dotty-classic/system-prompt-v01.md).
Runs are stateless in this sample. Conversation history is not persisted.
