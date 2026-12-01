# Goal: Configure the Episode 02 Foundry Prompt Agent reference.
# Responsibilities: Save only the agent name and version in the AppHost User Secrets store.
# How it works: Blank prompts preserve existing values; version 0 selects latest and positive integers pin a version.
[CmdletBinding()]
param(
    [string]$FoundryAgentName,
    [string]$FoundryAgentVersion
)

$ErrorActionPreference = 'Stop'
$appHost = Join-Path $PSScriptRoot '..\src\StackChan.AppHost\StackChan.AppHost.csproj'

if (-not $PSBoundParameters.ContainsKey('FoundryAgentName')) {
    $FoundryAgentName = Read-Host 'Foundry Agent Name (press Enter to keep configured value)'
}
if (-not $PSBoundParameters.ContainsKey('FoundryAgentVersion')) {
    $FoundryAgentVersion = Read-Host 'Foundry Agent Version (0 = latest; press Enter to keep configured value)'
}

if (-not [string]::IsNullOrWhiteSpace($FoundryAgentName)) {
    if ($FoundryAgentName.Length -gt 128 -or $FoundryAgentName -notmatch '^[A-Za-z0-9._-]+$') {
        throw 'Foundry Agent Name must contain at most 128 letters, digits, periods, underscores, or hyphens.'
    }

    & dotnet user-secrets set 'Parameters:foundry-agent-name' $FoundryAgentName --project $appHost
    if ($LASTEXITCODE -ne 0) {
        throw 'Could not save the Foundry Agent Name in AppHost User Secrets.'
    }
    Write-Output 'Saved the Foundry Agent Name.'
}

if (-not [string]::IsNullOrWhiteSpace($FoundryAgentVersion)) {
    if ($FoundryAgentVersion.Length -gt 128 -or $FoundryAgentVersion -notmatch '^[0-9]+$') {
        throw 'Foundry Agent Version must be a non-negative integer. Use 0 for latest or a positive integer for an exact version.'
    }

    & dotnet user-secrets set 'Parameters:foundry-agent-version' $FoundryAgentVersion --project $appHost
    if ($LASTEXITCODE -ne 0) {
        throw 'Could not save the Foundry Agent Version in AppHost User Secrets.'
    }
    Write-Output 'Saved the Foundry Agent Version.'
}
