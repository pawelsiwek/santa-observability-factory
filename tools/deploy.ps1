#requires -Version 7.2
<#
.SYNOPSIS
  Deploys the Santa Observable Factory (HANDOFF §10) stage by stage.

.DESCRIPTION
  Stages: core → messaging → data → ai → apps → observability → agent.
  Each stage is one `az deployment sub create` of infra/main.bicep with -p stage=<stage>
  (main.bicep creates both resource groups and scopes the stage module into them).

  Extra steps the template cannot do:
    * after `data`: creates the Postgres Entra role for id-santa-factory (pgaadauth_create_principal)
      with the deployer's Entra token and grants it rights on database `factory`.
    * before `apps`: builds and pushes the six images with `az acr build` (repo root as context).

  `-Stage all` runs core..apps. Observability needs ~24 h of traffic first (dynamic thresholds),
  so it and the agent only run with -IncludeObservability (or as their own stage).

  Secrets never live in files: ELF_WRITER_KEY / TURNSTILE_SECRET come from the environment, else the
  values already on the letters-api Container App are reused, else ELF_WRITER_KEY is generated.
  They are passed to az via a temporary parameters file that is deleted afterwards.

.EXAMPLE
  pwsh tools/deploy.ps1 -Stage all
  pwsh tools/deploy.ps1 -Stage apps -ImageTag 3f2a1bc
  pwsh tools/deploy.ps1 -Stage observability
#>
[CmdletBinding()]
param(
    [ValidateSet('core', 'messaging', 'data', 'ai', 'apps', 'observability', 'alerts', 'oagent', 'agent', 'all')]
    [string]$Stage = 'all',

    [string]$Location = 'swedencentral',

    [string]$FactoryResourceGroup = 'rg-santa-factory',
    [string]$ObservabilityResourceGroup = 'rg-santa-observability',

    # Image tag for the apps stage. Default: git short sha + UTC timestamp (always a new revision).
    [string]$ImageTag,

    # apps stage: do not build; deploy -ImageTag (or 'latest') as is.
    [switch]$SkipBuild,

    # -Stage all: also deploy observability and agent (normally run them after 24 h of traffic).
    [switch]$IncludeObservability,

    # Build images one at a time (readable logs) instead of in parallel.
    [switch]$SequentialBuild
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$RepoRoot = Split-Path -Parent $PSScriptRoot
$MainBicep = Join-Path $RepoRoot 'infra/main.bicep'
$MainParams = Join-Path $RepoRoot 'infra/main.parameters.json'
$IdentityName = 'id-santa-factory'
$PostgresDb = 'factory'

# service name (= Container App = image) → project folder under src/
$Services = [ordered]@{
    'letters-web' = 'LettersWeb'
    'letters-api' = 'LettersApi'
    'elf-reader'  = 'ElfReader'
    'workshop'    = 'Workshop'
    'logistics'   = 'Logistics'
    'elf-writer'  = 'ElfWriter'
}

function Write-Step([string]$Message) { Write-Host "`n==> $Message" -ForegroundColor Cyan }

# Runs az, throws on failure. Never echoes the arguments (they may carry secrets).
function Invoke-Az {
    $out = & az @args
    if ($LASTEXITCODE -ne 0) { throw "az $($args[0]) $($args[1]) failed with exit code $LASTEXITCODE" }
    return $out
}

function Get-Deployer {
    $account = Invoke-Az account show -o json | ConvertFrom-Json
    if ($account.user.type -eq 'user') {
        $me = Invoke-Az ad signed-in-user show -o json | ConvertFrom-Json
        return [pscustomobject]@{ ObjectId = $me.id; Name = $me.userPrincipalName; Type = 'User'; Subscription = $account.id }
    }
    $sp = Invoke-Az ad sp show --id $account.user.name -o json | ConvertFrom-Json
    return [pscustomobject]@{ ObjectId = $sp.id; Name = $sp.displayName; Type = 'ServicePrincipal'; Subscription = $account.id }
}

function Register-Providers {
    $namespaces = 'Microsoft.App', 'Microsoft.OperationalInsights', 'Microsoft.Insights', 'Microsoft.ContainerRegistry',
    'Microsoft.ManagedIdentity', 'Microsoft.ServiceBus', 'Microsoft.DBforPostgreSQL', 'Microsoft.Storage',
    'Microsoft.CognitiveServices', 'Microsoft.Consumption', 'Microsoft.CloudHealth', 'Microsoft.Management',
    'Microsoft.Relationships', 'Microsoft.Monitor', 'Microsoft.AlertsManagement'
    foreach ($ns in $namespaces) {
        $state = & az provider show --namespace $ns --query registrationState -o tsv 2>$null
        if ($state -ne 'Registered') {
            Write-Host "Registering resource provider $ns"
            Invoke-Az provider register --namespace $ns --wait -o none | Out-Null
        }
    }
}

function Get-ExistingSecret([string]$App, [string]$SecretName) {
    $value = & az containerapp secret show -g $FactoryResourceGroup -n $App --secret-name $SecretName --query value -o tsv 2>$null
    if ($LASTEXITCODE -eq 0 -and $value) { return $value }
    return $null
}

function New-RandomKey([int]$Length = 32) {
    $alphabet = 'ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789'
    $bytes = [System.Security.Cryptography.RandomNumberGenerator]::GetBytes($Length)
    -join ($bytes | ForEach-Object { $alphabet[$_ % $alphabet.Length] })
}

function Get-AppSecrets {
    $elfKey = $env:ELF_WRITER_KEY
    if (-not $elfKey) { $elfKey = Get-ExistingSecret 'letters-api' 'elf-writer-key' }
    if (-not $elfKey) {
        Write-Host 'ELF_WRITER_KEY not set and none deployed yet — generating a new one.'
        $elfKey = New-RandomKey 32
    }
    $turnstile = $env:TURNSTILE_SECRET
    if (-not $turnstile) { $turnstile = Get-ExistingSecret 'letters-api' 'turnstile-secret' }
    if (-not $turnstile) { Write-Warning 'TURNSTILE_SECRET not set — letters-api runs without TURNSTILE_SECRET.' }
    return @{ ElfWriterKey = $elfKey; TurnstileSecret = $turnstile }
}

function Get-DefaultImageTag {
    $sha = & git -C $RepoRoot rev-parse --short HEAD 2>$null
    $stamp = (Get-Date).ToUniversalTime().ToString('yyyyMMddHHmmss')
    if ($LASTEXITCODE -eq 0 -and $sha) { return "$sha-$stamp" }
    return $stamp
}

function Get-AcrName {
    $name = Invoke-Az acr list -g $FactoryResourceGroup --query "[?starts_with(name, 'acrsanta')].name | [0]" -o tsv
    if (-not $name) { throw "No ACR in $FactoryResourceGroup — deploy the core stage first." }
    return $name
}

function Build-Images([string]$Tag) {
    $acr = Get-AcrName
    Write-Step "Building $($Services.Count) images in $acr with tag $Tag"
    foreach ($dir in $Services.Values) {
        $dockerfile = Join-Path $RepoRoot "src/$dir/Dockerfile"
        if (-not (Test-Path $dockerfile)) { throw "Missing $dockerfile" }
    }
    if ($SequentialBuild) {
        foreach ($svc in $Services.Keys) {
            Write-Host "-- $svc"
            Invoke-Az acr build --registry $acr --image "${svc}:$Tag" --image "${svc}:latest" `
                --file (Join-Path $RepoRoot "src/$($Services[$svc])/Dockerfile") $RepoRoot --only-show-errors | Out-Host
        }
        return
    }
    $results = $Services.GetEnumerator() | ForEach-Object -ThrottleLimit 6 -Parallel {
        $svc = $_.Key; $dir = $_.Value
        $log = & az acr build --registry $using:acr --image "${svc}:$($using:Tag)" --image "${svc}:latest" `
            --file (Join-Path $using:RepoRoot "src/$dir/Dockerfile") $using:RepoRoot --no-logs --only-show-errors 2>&1
        [pscustomobject]@{ Service = $svc; ExitCode = $LASTEXITCODE; Log = ($log | Out-String) }
    }
    $failed = @($results | Where-Object ExitCode -ne 0)
    foreach ($r in $results) { Write-Host ("{0,-12} {1}" -f $r.Service, ($(if ($r.ExitCode -eq 0) { 'ok' } else { 'FAILED' }))) }
    if ($failed.Count -gt 0) {
        $failed | ForEach-Object { Write-Host "---- $($_.Service)`n$($_.Log)" }
        throw "Image build failed for: $($failed.Service -join ', ') (re-run with -SequentialBuild for full logs)"
    }
}

function Invoke-Stage([string]$StageName, $Deployer, [hashtable]$Secrets, [string]$Tag) {
    Write-Step "Deploying stage '$StageName' (subscription $($Deployer.Subscription), $Location)"
    $parameters = [ordered]@{
        stage                          = $StageName
        location                       = $Location
        factoryResourceGroupName       = $FactoryResourceGroup
        observabilityResourceGroupName = $ObservabilityResourceGroup
        deployerObjectId               = $Deployer.ObjectId
        deployerPrincipalName          = $Deployer.Name
        deployerPrincipalType          = $Deployer.Type
        imageTag                       = $Tag
    }
    if ($env:TURNSTILE_SITE_KEY) { $parameters.turnstileSiteKey = $env:TURNSTILE_SITE_KEY }
    if ($Secrets) {
        $parameters.elfWriterKey = $Secrets.ElfWriterKey
        if ($Secrets.TurnstileSecret) { $parameters.turnstileSecret = $Secrets.TurnstileSecret }
    }
    $doc = [ordered]@{
        '$schema'      = 'https://schema.management.azure.com/schemas/2019-04-01/deploymentParameters.json#'
        contentVersion = '1.0.0.0'
        parameters     = [ordered]@{}
    }
    foreach ($k in $parameters.Keys) { $doc.parameters[$k] = @{ value = $parameters[$k] } }

    $tmp = Join-Path ([System.IO.Path]::GetTempPath()) ("santa-params-{0}.json" -f [guid]::NewGuid())
    try {
        $doc | ConvertTo-Json -Depth 5 | Set-Content -Path $tmp -Encoding utf8NoBOM
        if (-not $IsWindows) { & chmod 600 $tmp }
        $name = "santa-$StageName-$((Get-Date).ToUniversalTime().ToString('yyyyMMddHHmmss'))"
        Invoke-Az deployment sub create --name $name --location $Location `
            --template-file $MainBicep --parameters $MainParams --parameters "@$tmp" `
            --only-show-errors -o none | Out-Null
    }
    finally {
        Remove-Item -Path $tmp -Force -ErrorAction SilentlyContinue
    }
}

function Initialize-PostgresPrincipal($Deployer) {
    Write-Step "Creating Postgres Entra role '$IdentityName' and grants on database '$PostgresDb'"
    if (-not (Get-Command psql -ErrorAction SilentlyContinue)) {
        throw 'psql not found. Install the PostgreSQL client (e.g. apt-get install postgresql-client) or run from Azure Cloud Shell, then re-run -Stage data.'
    }
    $pg = Invoke-Az postgres flexible-server list -g $FactoryResourceGroup --query "[0].{name:name, fqdn:fullyQualifiedDomainName}" -o json | ConvertFrom-Json
    if (-not $pg) { throw "No Postgres server in $FactoryResourceGroup." }

    $ip = (Invoke-RestMethod -Uri 'https://api.ipify.org' -TimeoutSec 15).ToString().Trim()
    $rule = 'deploy-' + ($ip -replace '[^0-9]', '-')
    Write-Host "Temporary firewall rule $rule for $ip"
    Invoke-Az postgres flexible-server firewall-rule create -g $FactoryResourceGroup --name $pg.name `
        --rule-name $rule --start-ip-address $ip --end-ip-address $ip --only-show-errors -o none | Out-Null
    try {
        $env:PGPASSWORD = Invoke-Az account get-access-token --resource-type oss-rdbms --query accessToken -o tsv
        $env:PGSSLMODE = 'require'

        # pgaadauth_create_principal only works in the `postgres` database.
        $createRole = @'
DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = '__ROLE__') THEN
    PERFORM pgaadauth_create_principal('__ROLE__', false, false);
  END IF;
END
$$;
GRANT CONNECT, CREATE, TEMPORARY ON DATABASE __DB__ TO "__ROLE__";
'@ -replace '__ROLE__', $IdentityName -replace '__DB__', $PostgresDb

        # Migrations (Factory.Shared.Db.Migrator) run as the identity and create schema `factory` themselves.
        $grantSchema = @'
GRANT USAGE, CREATE ON SCHEMA public TO "__ROLE__";
DO $$
BEGIN
  IF EXISTS (SELECT 1 FROM pg_namespace WHERE nspname = 'factory') THEN
    EXECUTE 'GRANT ALL ON SCHEMA factory TO "__ROLE__"';
    EXECUTE 'GRANT ALL ON ALL TABLES IN SCHEMA factory TO "__ROLE__"';
    EXECUTE 'GRANT ALL ON ALL SEQUENCES IN SCHEMA factory TO "__ROLE__"';
  END IF;
END
$$;
'@ -replace '__ROLE__', $IdentityName

        # Entra token can take a moment to be accepted right after the admin is created.
        $attempt = 0
        while ($true) {
            $attempt++
            $createRole | & psql "host=$($pg.fqdn) port=5432 dbname=postgres user=$($Deployer.Name) sslmode=require" -v ON_ERROR_STOP=1 -q
            if ($LASTEXITCODE -eq 0) { break }
            if ($attempt -ge 5) { throw 'psql failed creating the Entra principal.' }
            Write-Warning "psql failed (attempt $attempt), retrying in 20 s..."
            Start-Sleep -Seconds 20
        }
        $grantSchema | & psql "host=$($pg.fqdn) port=5432 dbname=$PostgresDb user=$($Deployer.Name) sslmode=require" -v ON_ERROR_STOP=1 -q
        if ($LASTEXITCODE -ne 0) { throw 'psql failed granting schema rights.' }
        Write-Host "Role $IdentityName ready."
    }
    finally {
        Remove-Item Env:PGPASSWORD -ErrorAction SilentlyContinue
        & az postgres flexible-server firewall-rule delete -g $FactoryResourceGroup --name $pg.name --rule-name $rule --yes --only-show-errors -o none 2>$null
    }
}

function Show-Endpoints {
    $web = & az containerapp show -g $FactoryResourceGroup -n letters-web --query properties.configuration.ingress.fqdn -o tsv 2>$null
    $api = & az containerapp show -g $FactoryResourceGroup -n letters-api --query properties.configuration.ingress.fqdn -o tsv 2>$null
    if ($web) { Write-Host "letters-web : https://$web" -ForegroundColor Green }
    if ($api) { Write-Host "letters-api : https://$api" -ForegroundColor Green }
}

# ---------------- main ----------------
if (-not (Get-Command az -ErrorAction SilentlyContinue)) { throw 'Azure CLI (az) not found.' }

$deployer = Get-Deployer
Write-Host "Deployer: $($deployer.Name) ($($deployer.Type)) — subscription $($deployer.Subscription)"

$stages = if ($Stage -eq 'all') {
    $s = @('core', 'messaging', 'data', 'ai', 'apps')
    if ($IncludeObservability) { $s += 'observability', 'agent' }
    $s
}
else { @($Stage) }

if ($stages -contains 'core') { Register-Providers }

if (-not $ImageTag) { $ImageTag = if ($SkipBuild) { 'latest' } else { Get-DefaultImageTag } }

$started = Get-Date
foreach ($s in $stages) {
    $secrets = $null
    switch ($s) {
        'apps' {
            if (-not $SkipBuild) { Build-Images -Tag $ImageTag }
            $secrets = Get-AppSecrets
        }
        'observability' {
            Write-Warning 'Health model dynamic thresholds need ~24 h of traffic history (HANDOFF §10). Deploying anyway.'
        }
    }
    Invoke-Stage -StageName $s -Deployer $deployer -Secrets $secrets -Tag $ImageTag
    if ($s -eq 'data') { Initialize-PostgresPrincipal -Deployer $deployer }
    if ($s -eq 'apps') { Show-Endpoints }
}

Write-Step ("Done in {0:mm\:ss} (stages: {1})" -f ((Get-Date) - $started), ($stages -join ', '))
if ($Stage -eq 'all' -and -not $IncludeObservability) {
    Write-Host 'Next: after ~24 h of traffic run  pwsh tools/deploy.ps1 -Stage observability  and  -Stage agent'
}
