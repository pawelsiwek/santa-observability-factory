#requires -Version 7.2
<#
.SYNOPSIS
  Fault injection for the Santa Observable Factory (HANDOFF §8).

.DESCRIPTION
  F1  AI quota too small for the peak   gpt-image-1 capacity → 1; elf-writer BURST=christmas-eve, REAL_IMAGE_RATIO=0.2
  F2  Bad revision → OOM kills           new workshop revision (multiple-revision mode) ELF_COUNT=50, WS_IMAGE_BUFFER_MB=64, 100 % traffic
  F3  Config drift: storage firewall     storage network default action → Deny, no rule for Container Apps
  F4  Flaky elf-reader model (reserve)   elf-reader ER_LATENCY_MS=4000, ER_FAIL_RATE=0.3
  F5  Daily image budget exhausted       workshop IMAGE_DAILY_CAP=10
  F6  Fix that breaks (epilogue)         workshop pinned to 10 replicas × pool 10 > Postgres max_connections 50

  Every action appends "<UTC time> <scenario> <action>" to chaos.log (repo root) for the video clock overlay.
  What revert needs is kept in tools/.chaos-state.json; without it revert falls back to the healthy defaults.
  One fault at a time, >= 20 min apart (F6 may follow F1 while F1 is still active).

.EXAMPLE
  pwsh tools/chaos.ps1 -Scenario F1 -Action inject
  pwsh tools/chaos.ps1 -Scenario F5 -Action revert -Note "cap raised to 150, approved by finance"
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('F1', 'F2', 'F3', 'F4', 'F5', 'F6')]
    [string]$Scenario,

    [Parameter(Mandatory)][ValidateSet('inject', 'revert')]
    [string]$Action,

    [string]$FactoryResourceGroup = 'rg-santa-factory',

    # Free text appended to the chaos.log line (e.g. the "comment from finance" for F5).
    [string]$Note,

    # Skip the one-fault-at-a-time / 20-minute guards.
    [switch]$Force,

    # F2: leave the previous workshop revision active (default: deactivate it so throughput really drops to 0).
    [switch]$KeepPreviousActive
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$RepoRoot = Split-Path -Parent $PSScriptRoot
$LogFile = Join-Path $RepoRoot 'chaos.log'
$StateFile = Join-Path $PSScriptRoot '.chaos-state.json'
$Rg = $FactoryResourceGroup
$StartedUtc = (Get-Date).ToUniversalTime()

# Healthy defaults (HANDOFF §3 / infra/apps.bicep) used when no saved state exists.
$Healthy = @{
    imageCapacity = 2
    elfWriter     = @{ BURST = 'off'; REAL_IMAGE_RATIO = '0.01' }
    elfReader     = @{ ER_LATENCY_MS = '0'; ER_FAIL_RATE = '0' }
    workshopCap   = @{ IMAGE_DAILY_CAP = '150' }
    workshopScale = @{ min = 1; max = 8 }
    storageAction = 'Allow'
}

function Write-Step([string]$Message) { Write-Host "==> $Message" -ForegroundColor Cyan }

function Invoke-Az {
    $out = & az @args
    if ($LASTEXITCODE -ne 0) { throw "az $($args -join ' ') failed with exit code $LASTEXITCODE" }
    return $out
}

# ---------- state ----------
function Read-State {
    if (Test-Path $StateFile) { return (Get-Content $StateFile -Raw | ConvertFrom-Json -AsHashtable) }
    return @{}
}
function Save-State([hashtable]$State) {
    $State | ConvertTo-Json -Depth 8 | Set-Content -Path $StateFile -Encoding utf8NoBOM
}
function Write-ChaosLog {
    $line = '{0:yyyy-MM-ddTHH:mm:ssZ} {1} {2}' -f $StartedUtc, $Scenario, $Action
    if ($Note) { $line += " # $Note" }
    Add-Content -Path $LogFile -Value $line -Encoding utf8NoBOM
    Write-Host "chaos.log: $line" -ForegroundColor Yellow
}

# ---------- container app helpers ----------
function Get-AppEnv([string]$App) {
    $envList = Invoke-Az containerapp show -g $Rg -n $App --query 'properties.template.containers[0].env' -o json | ConvertFrom-Json
    $map = @{}
    foreach ($e in $envList) { if ($e.PSObject.Properties['value']) { $map[$e.name] = [string]$e.value } }
    return $map
}
function Set-AppEnv([string]$App, [hashtable]$Vars) {
    $pairs = @($Vars.GetEnumerator() | ForEach-Object { "$($_.Key)=$($_.Value)" })
    Write-Host "  $App <- $($pairs -join ' ')"
    Invoke-Az containerapp update -g $Rg -n $App --set-env-vars @pairs --only-show-errors -o none | Out-Null
}
function Save-AppEnv([string]$App, [string[]]$Names) {
    $current = Get-AppEnv $App
    $saved = @{}
    foreach ($n in $Names) { if ($current.ContainsKey($n)) { $saved[$n] = $current[$n] } }
    return $saved
}

function Get-AiAccount {
    $name = Invoke-Az cognitiveservices account list -g $Rg --query "[?kind=='AIServices'].name | [0]" -o tsv
    if (-not $name) { throw "No AIServices account in $Rg" }
    return $name
}
function Get-StorageAccount {
    $name = Invoke-Az storage account list -g $Rg --query "[?starts_with(name, 'stsanta')].name | [0]" -o tsv
    if (-not $name) { throw "No stsanta* storage account in $Rg" }
    return $name
}
function Set-ImageCapacity([string]$Ai, [int]$Capacity) {
    $d = Invoke-Az cognitiveservices account deployment show -g $Rg -n $Ai --deployment-name gpt-image-1 -o json | ConvertFrom-Json
    Write-Host "  gpt-image-1 capacity $($d.sku.capacity) -> $Capacity"
    # `deployment create` on an existing deployment updates it in place.
    Invoke-Az cognitiveservices account deployment create -g $Rg -n $Ai --deployment-name gpt-image-1 `
        --model-name $d.properties.model.name --model-version $d.properties.model.version --model-format $d.properties.model.format `
        --sku-name $d.sku.name --sku-capacity $Capacity --only-show-errors -o none | Out-Null
    return [int]$d.sku.capacity
}

# ---------- guards ----------
$state = Read-State
if ($Action -eq 'inject' -and -not $Force) {
    $active = @($state.Keys | Where-Object { $_ -ne $Scenario -and $state[$_].active })
    $allowed = ($Scenario -eq 'F6' -and $active.Count -eq 1 -and $active[0] -eq 'F1')
    if ($active.Count -gt 0 -and -not $allowed) {
        throw "Scenario(s) $($active -join ', ') still active — revert first (one fault at a time) or use -Force."
    }
    if ($state.ContainsKey($Scenario) -and $state[$Scenario].active) {
        throw "$Scenario is already injected — revert it first or use -Force."
    }
    $lastInject = @($state.Values | Where-Object { $_.injectedAt } | ForEach-Object { ([datetime]$_.injectedAt).ToUniversalTime() } | Sort-Object -Descending | Select-Object -First 1)
    if ($lastInject.Count -gt 0 -and ($StartedUtc - $lastInject[0]).TotalMinutes -lt 20) {
        Write-Warning ("Last inject was {0:N0} min ago — HANDOFF §8 asks for >= 20 min between faults." -f ($StartedUtc - $lastInject[0]).TotalMinutes)
    }
}
$s = if ($state.ContainsKey($Scenario)) { $state[$Scenario] } else { @{} }

Write-Step "$Scenario $Action ($Rg)"

switch ("$Scenario-$Action") {

    # ---------------- F1: AI quota ----------------
    'F1-inject' {
        $ai = Get-AiAccount
        $s.elfWriter = Save-AppEnv 'elf-writer' @('BURST', 'REAL_IMAGE_RATIO')
        $s.imageCapacity = Set-ImageCapacity -Ai $ai -Capacity 1
        Set-AppEnv 'elf-writer' @{ BURST = 'christmas-eve'; REAL_IMAGE_RATIO = '0.2' }
    }
    'F1-revert' {
        $ai = Get-AiAccount
        $cap = if ($s.imageCapacity) { [int]$s.imageCapacity } else { $Healthy.imageCapacity }
        [void](Set-ImageCapacity -Ai $ai -Capacity ([Math]::Max($cap, $Healthy.imageCapacity)))
        $vars = if ($s.elfWriter -and $s.elfWriter.Count) { $s.elfWriter } else { $Healthy.elfWriter }
        Set-AppEnv 'elf-writer' $vars
    }

    # ---------------- F2: bad revision → OOM ----------------
    'F2-inject' {
        $app = Invoke-Az containerapp show -g $Rg -n workshop -o json | ConvertFrom-Json
        $s.previousRevision = $app.properties.latestReadyRevisionName
        $s.previousMode = $app.properties.configuration.activeRevisionsMode
        if (-not $s.previousRevision) { throw 'workshop has no ready revision.' }

        Write-Host "  previous revision: $($s.previousRevision)"
        Invoke-Az containerapp revision set-mode -g $Rg -n workshop --mode multiple --only-show-errors -o none | Out-Null

        $suffix = 'bad-' + $StartedUtc.ToString('MMddHHmm')
        $s.badRevision = "workshop--$suffix"
        # TODO(decision): HANDOFF says memory 0.25 Gi, but Container Apps consumption only allows 0.25 vCPU / 0.5 Gi
        # as the smallest pair. 0.5 Gi with ELF_COUNT=50 × WS_IMAGE_BUFFER_MB=64 (= 3.2 GB) still OOMs.
        Invoke-Az containerapp update -g $Rg -n workshop --revision-suffix $suffix `
            --set-env-vars ELF_COUNT=50 WS_IMAGE_BUFFER_MB=64 --cpu 0.25 --memory 0.5Gi --only-show-errors -o none | Out-Null
        Invoke-Az containerapp ingress traffic set -g $Rg -n workshop `
            --revision-weight "$($s.badRevision)=100" "$($s.previousRevision)=0" --only-show-errors -o none | Out-Null
        # Workers pull from the queue regardless of HTTP traffic weight: an active old revision would keep
        # painting and hide the fault. TODO(decision): deactivating it makes throughput drop to 0 as the
        # script in §8 expects; the agent's fix must then re-activate it (revert below does).
        if (-not $KeepPreviousActive) {
            Invoke-Az containerapp revision deactivate -g $Rg -n workshop --revision $s.previousRevision --only-show-errors -o none | Out-Null
        }
        Write-Host "  bad revision: $($s.badRevision) (100 % traffic)"
    }
    'F2-revert' {
        $prev = $s.previousRevision
        $bad = $s.badRevision
        if (-not $prev -or -not $bad) {
            $revs = Invoke-Az containerapp revision list -g $Rg -n workshop --all --query "sort_by([], &properties.createdTime)[].name" -o json | ConvertFrom-Json
            $bads = @($revs | Where-Object { $_ -like 'workshop--bad-*' })
            $goods = @($revs | Where-Object { $_ -notlike 'workshop--bad-*' })
            if (-not $bad -and $bads.Count -gt 0) { $bad = $bads[-1] }
            if (-not $prev -and $goods.Count -gt 0) { $prev = $goods[-1] }
        }
        if (-not $prev) { throw 'Cannot find the previous workshop revision.' }
        Write-Host "  routing back to $prev, deactivating $bad"
        Invoke-Az containerapp revision activate -g $Rg -n workshop --revision $prev --only-show-errors -o none | Out-Null
        $weights = @("$prev=100")
        if ($bad) { $weights += "$bad=0" }
        Invoke-Az containerapp ingress traffic set -g $Rg -n workshop --revision-weight @weights --only-show-errors -o none | Out-Null
        if ($bad) { Invoke-Az containerapp revision deactivate -g $Rg -n workshop --revision $bad --only-show-errors -o none | Out-Null }
        # Stays in multiple-revision mode (switching to single would re-activate the latest = bad revision).
        # The next `deploy.ps1 -Stage apps` puts it back to single mode with a fresh revision.
    }

    # ---------------- F3: storage firewall drift ----------------
    'F3-inject' {
        $st = Get-StorageAccount
        $rules = Invoke-Az storage account show -g $Rg -n $st --query networkRuleSet -o json | ConvertFrom-Json
        $s.storageAccount = $st
        $s.defaultAction = $rules.defaultAction
        $s.bypass = $rules.bypass
        # Deny with no IP / VNet rule for Container Apps: workshop gets 403 on upload; Storage itself stays healthy.
        Invoke-Az storage account update -g $Rg -n $st --default-action Deny --bypass AzureServices --only-show-errors -o none | Out-Null
        Write-Host "  $st network default action $($rules.defaultAction) -> Deny"
    }
    'F3-revert' {
        $st = if ($s.storageAccount) { $s.storageAccount } else { Get-StorageAccount }
        $action = if ($s.defaultAction) { $s.defaultAction } else { $Healthy.storageAction }
        $bypass = if ($s.bypass) { $s.bypass } else { 'AzureServices' }
        Invoke-Az storage account update -g $Rg -n $st --default-action $action --bypass $bypass --only-show-errors -o none | Out-Null
        Write-Host "  $st network default action -> $action"
    }

    # ---------------- F4: flaky elf-reader ----------------
    'F4-inject' {
        $s.elfReader = Save-AppEnv 'elf-reader' @('ER_LATENCY_MS', 'ER_FAIL_RATE')
        Set-AppEnv 'elf-reader' @{ ER_LATENCY_MS = '4000'; ER_FAIL_RATE = '0.3' }
    }
    'F4-revert' {
        $vars = if ($s.elfReader -and $s.elfReader.Count) { $s.elfReader } else { $Healthy.elfReader }
        Set-AppEnv 'elf-reader' $vars
    }

    # ---------------- F5: image budget ----------------
    'F5-inject' {
        $s.workshopCap = Save-AppEnv 'workshop' @('IMAGE_DAILY_CAP')
        Set-AppEnv 'workshop' @{ IMAGE_DAILY_CAP = '10' }
    }
    'F5-revert' {
        $vars = if ($s.workshopCap -and $s.workshopCap.Count) { $s.workshopCap } else { $Healthy.workshopCap }
        Set-AppEnv 'workshop' $vars
    }

    # ---------------- F6: scale-out exhausts Postgres connections ----------------
    'F6-inject' {
        $scale = Invoke-Az containerapp show -g $Rg -n workshop --query 'properties.template.scale' -o json | ConvertFrom-Json
        $pool = Save-AppEnv 'workshop' @('POSTGRES_MAX_POOL_SIZE')
        $s.workshopScale = @{ min = [int]$scale.minReplicas; max = [int]$scale.maxReplicas }
        $s.workshopPool = $pool
        # 10 replicas × Maximum Pool Size 10 = 100 > max_connections 50 on B1ms.
        Invoke-Az containerapp update -g $Rg -n workshop --min-replicas 10 --max-replicas 10 `
            --set-env-vars POSTGRES_MAX_POOL_SIZE=10 --only-show-errors -o none | Out-Null
        Write-Host "  workshop replicas $($scale.minReplicas)-$($scale.maxReplicas) -> 10-10, pool 10"
    }
    'F6-revert' {
        $sc = if ($s.workshopScale) { $s.workshopScale } else { $Healthy.workshopScale }
        $pool = if ($s.workshopPool -and $s.workshopPool.Count) { $s.workshopPool['POSTGRES_MAX_POOL_SIZE'] } else { '10' }
        Invoke-Az containerapp update -g $Rg -n workshop --min-replicas $sc.min --max-replicas $sc.max `
            --set-env-vars "POSTGRES_MAX_POOL_SIZE=$pool" --only-show-errors -o none | Out-Null
        Write-Host "  workshop replicas -> $($sc.min)-$($sc.max), pool $pool"
    }
}

if ($Action -eq 'inject') {
    $s.active = $true
    $s.injectedAt = $StartedUtc.ToString('o')
    $state[$Scenario] = $s
}
else {
    $s.active = $false
    $s.revertedAt = $StartedUtc.ToString('o')
    $state[$Scenario] = $s
}
Save-State $state
Write-ChaosLog
