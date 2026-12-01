# Dotty Connected configuration

Connected mode references an existing Foundry Prompt Agent. The agent's
model, instructions, and toolbox stay in the Foundry project. This sample
does not create or update a remote agent.

## Configuration fields

| Setting | Value |
| --- | --- |
| Agent name | `<foundry-agent-name>` |
| Agent version | `0` for latest, or a positive integer for an exact version |
| Model deployment | Configured on the remote agent; use your own deployment |
| Toolbox | Configured on the remote agent |
| Web Search | Add and test the Foundry Web Search tool in the remote toolbox if your scenario needs current information |
| Prompt snapshot | [Dotty Connected system prompt v04](system-prompt-v04.md) |

These are placeholders, not public sample defaults. The snapshot version does
not select or change the version deployed in your Foundry project.

## Aspire parameters

AppHost exposes these optional parameters and passes them to RobotHub:

```text
Parameters:foundry-agent-name
Parameters:foundry-agent-version
```

Set them locally with the script from `episodes/episode-2`:

```powershell
.\scripts\Set-Episode2Agent.ps1 `
  -FoundryAgentName "<foundry-agent-name>" `
  -FoundryAgentVersion "0"
```

The script updates only these two values in AppHost User Secrets. In
interactive mode, pressing Enter preserves the current value. The version is
stored as a string and must contain only non-negative decimal digits.

To select an exact version, supply a positive integer:

```powershell
.\scripts\Set-Episode2Agent.ps1 -FoundryAgentVersion "4"
```

To select latest, set it to `0`:

```powershell
.\scripts\Set-Episode2Agent.ps1 -FoundryAgentVersion "0"
```

Latest omits the version argument from `AgentReference`. A positive value
passes the exact version string. Invalid values return an actionable error,
and an unavailable exact version never falls back to latest.

## Test Connected mode

1. Configure Foundry project, speech-to-text, and optional text-to-speech
   settings as described in the [Episode 02 README](../../../README.md).
2. Set an existing agent name and version with the script above.
3. Sign in with an Azure identity that can access the configured project.
4. Run `aspire start` from `episodes/episode-2`.
5. Select **Dotty Connected** in ConsoleDemo and speak after the robot's
   Long Press.
6. Inspect the local trace for mode, requested version, and resolution
   strategy. `voice.agent.resolved_version` is absent for latest because the
   pinned SDK response does not expose the selected latest version.

For an agent configured with Web Search, ask for current information and
confirm tool execution in Foundry's available execution details or traces.
Do not treat answer wording alone as proof that the tool ran. The public
sample does not fabricate a Web Search span.
