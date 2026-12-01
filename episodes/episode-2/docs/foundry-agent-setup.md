# Tutorial: set up a Foundry Prompt Agent

This walkthrough configures an existing Microsoft Foundry project and a
versioned Prompt Agent for the Episode 02 sample. Names and values below are
placeholders. Use the Azure identity and resources authorized for your own
development environment.

## Prepare Foundry

1. Create a Foundry project or select a project you can access.
2. Add a model deployment supported by the selected project and agent
   configuration.
3. Create a Prompt Agent in that project. Do not create a second agent if an
   existing one is intended for this sample.
4. Add the documented [Dotty Connected prompt snapshot](agents/dotty-connected/system-prompt-v04.md)
   or your own instructions. The snapshot is reference documentation; the
   remote agent definition remains authoritative.
5. If the scenario needs current facts, add the Foundry Web Search tool to
   the agent's toolbox. Keep tool configuration in Foundry. The sample does
   not implement a duplicate web-search client.
6. Test the agent in the Foundry Playground. For current-information
   questions, inspect the tool execution details or traces and confirm the
   Web Search call succeeded. A plausible answer alone is not proof of tool
   execution.

See Microsoft's current documentation for
[Foundry agents](https://learn.microsoft.com/en-us/azure/foundry/agents/overview)
and the [Web Search tool](https://learn.microsoft.com/en-us/azure/foundry/agents/how-to/tools/web-search).

## Configure the sample locally

From `episodes/episode-2`, configure the project and speech services in AppHost
User Secrets as shown in the [README](../README.md#configure-local-development).
Set the existing agent name and either `0` for latest or a positive integer
for an exact version:

```powershell
.\scripts\Set-Episode2Agent.ps1 `
  -FoundryAgentName "<foundry-agent-name>" `
  -FoundryAgentVersion "0"
```

The script preserves current values when an interactive prompt is left blank
and updates only the two agent settings. It does not print unrelated User
Secrets.

Sign in with an authorized Azure identity and run the sample:

```powershell
az login
aspire start
```

Select **Dotty Connected** in ConsoleDemo. The RobotHub process references
the configured agent through Microsoft Agent Framework. Version `0` omits
the version from `AgentReference`; a positive value selects that exact
version. A missing explicit version is an error, not a reason to retry with
latest. Stop the application with `aspire stop`.

Microsoft's integration reference:
[Foundry agents with Microsoft Agent Framework](https://learn.microsoft.com/en-us/agent-framework/integrations/by-component/agent-services/foundry).
