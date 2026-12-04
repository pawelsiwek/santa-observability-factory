#requires -Version 7.2
<#
.SYNOPSIS
  Deletes the Santa Observable Factory: both resource groups, the budget, the Service Group,
  the SRE agent's subscription role assignment, and purges the soft-deleted AI account.

.DESCRIPTION
  IRREVERSIBLE. Asks for confirmation unless -Force. Run after 31 Dec (HANDOFF D5).

.EXAMPLE
  pwsh tools/destroy.ps1
  pwsh tools/destroy.ps1 -Force
#>
[CmdletBinding()]
param(
    [string]$FactoryResourceGroup = 'rg-santa-factory',
    [string]$ObservabilityResourceGroup = 'rg-santa-observability',
    [string]$ServiceGroupName = 'santa-factory',
    [string]$BudgetName = 'budget-santa-factory',
    [switch]$Force
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Write-Step([string]$Message) { Write-Host "`n==> $Message" -ForegroundColor Cyan }

$subscription = (& az account show -o json | ConvertFrom-Json)
if ($LASTEXITCODE -ne 0) { throw 'az login first.' }

Write-Host "Subscription : $($subscription.name) ($($subscription.id))"
Write-Host "Will delete  : $FactoryResourceGroup, $ObservabilityResourceGroup, budget $BudgetName, service group $ServiceGroupName"
if (-not $Force) {
    $answer = Read-Host "Type the subscription id to confirm"
    if ($answer -ne $subscription.id) { Write-Host 'Aborted.'; exit 1 }
}

# Remember what must be cleaned up outside the resource groups.
$aiAccounts = @()
$aiJson = & az cognitiveservices account list -g $FactoryResourceGroup --query "[].{name:name, location:location}" -o json 2>$null
if ($LASTEXITCODE -eq 0 -and $aiJson) { $aiAccounts = @($aiJson | ConvertFrom-Json) }

$agentPrincipal = & az identity show -g $ObservabilityResourceGroup -n id-santa-sre-agent --query principalId -o tsv 2>$null
if ($LASTEXITCODE -eq 0 -and $agentPrincipal) {
    Write-Step 'Removing SRE agent role assignments at subscription scope'
    & az role assignment delete --assignee $agentPrincipal --scope "/subscriptions/$($subscription.id)" --only-show-errors 2>$null
}

foreach ($rg in @($ObservabilityResourceGroup, $FactoryResourceGroup)) {
    $exists = & az group exists -n $rg
    if ($exists -eq 'true') {
        Write-Step "Deleting resource group $rg (this takes a while)"
        & az group delete -n $rg --yes --only-show-errors
        if ($LASTEXITCODE -ne 0) { throw "Failed to delete $rg" }
    }
    else { Write-Host "$rg does not exist." }
}

Write-Step "Deleting budget $BudgetName"
& az consumption budget delete --budget-name $BudgetName --only-show-errors 2>$null
if ($LASTEXITCODE -ne 0) { Write-Host 'Budget not found or already gone.' }

Write-Step "Deleting service group $ServiceGroupName"
& az rest --method delete --url "https://management.azure.com/providers/Microsoft.Management/serviceGroups/$($ServiceGroupName)?api-version=2024-02-01-preview" --only-show-errors 2>$null
if ($LASTEXITCODE -ne 0) { Write-Host 'Service group not found, already gone, or no permission at tenant scope.' }

foreach ($a in $aiAccounts) {
    Write-Step "Purging soft-deleted AI account $($a.name)"
    & az cognitiveservices account purge --name $a.name --resource-group $FactoryResourceGroup --location $a.location --only-show-errors 2>$null
    if ($LASTEXITCODE -ne 0) { Write-Host "Purge of $($a.name) failed — run: az cognitiveservices account list-deleted" }
}

$chaosState = Join-Path $PSScriptRoot '.chaos-state.json'
if (Test-Path $chaosState) { Remove-Item $chaosState -Force }

Write-Step 'Done.'
