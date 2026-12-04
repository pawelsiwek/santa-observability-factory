#requires -Version 7.2
<#
.SYNOPSIS
  Builds the cached gift image pool (HANDOFF §6) with gpt-image-1 (1024x1024, quality low), called
  with an Entra token, and uploads every image twice:
    letters-synthetic/{i}.png   (private master copy)
    gifts/pool/{i}.png          (public — what the gallery shows for synthetic letters)

.DESCRIPTION
  Reads data/pool-gifts.json (200 × { giftTitle, imagePrompt }; index i ↔ gift i % 40) and the prompt
  template in prompts/workshop-image.md ({GIFT} ← imagePrompt). Indices whose artwork already exists in
  design/assets are seeded from there instead of being generated (-NoSeed to generate them too).
  Existing blobs are skipped unless -Force, so the script can be re-run after a 429 storm or a crash.
  ≈ 2–4 EUR for 200 images.

  Needs: az login, `data` + `ai` stages, Storage Blob Data Contributor + Cognitive Services OpenAI User
  for the caller (deploy.ps1 grants both to the deployer). Storage firewall must be open (not during F3).

.EXAMPLE
  pwsh tools/gen-image-pool.ps1
  pwsh tools/gen-image-pool.ps1 -Start 40 -Count 20 -Force
#>
[CmdletBinding()]
param(
    [string]$FactoryResourceGroup = 'rg-santa-factory',
    [string]$Deployment = 'gpt-image-1',
    [int]$Start = 0,
    [int]$Count = -1,
    [string]$ApiVersion = '2025-04-01-preview',
    # Pause between generations (gpt-image-1 capacity is tiny).
    [int]$DelaySeconds = 3,
    [switch]$NoSeed,
    [switch]$Force
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$RepoRoot = Split-Path -Parent $PSScriptRoot
$GiftsFile = Join-Path $RepoRoot 'data/pool-gifts.json'
$TemplateFile = Join-Path $RepoRoot 'prompts/workshop-image.md'

# pool index → existing artwork in design/assets
$Seeds = @{
    0  = 'gift-bicycle.png'
    1  = 'gift-robot-dino.png'
    2  = 'gift-dragon-books.png'
    3  = 'gift-skates.png'
    4  = 'gift-headphones.png'
    5  = 'gift-raccoon.png'
    30 = 'gift-ps5.png'
}

$gifts = @(Get-Content $GiftsFile -Raw | ConvertFrom-Json)
if ($Count -lt 0) { $Count = $gifts.Count - $Start }
$end = [Math]::Min($Start + $Count, $gifts.Count) - 1

# First fenced block of the template file is the prompt.
$md = Get-Content $TemplateFile -Raw
$m = [regex]::Match($md, '```[^\n]*\n(?<p>.*?)\n```', 'Singleline')
if (-not $m.Success -or $m.Groups['p'].Value -notmatch '\{GIFT\}') { throw "No prompt template with {GIFT} in $TemplateFile" }
$template = ($m.Groups['p'].Value -replace '\r', '').Trim()

$aiName = & az cognitiveservices account list -g $FactoryResourceGroup --query "[?kind=='AIServices'].name | [0]" -o tsv
if ($LASTEXITCODE -ne 0 -or -not $aiName) { throw "No AIServices account in $FactoryResourceGroup" }
$storage = & az storage account list -g $FactoryResourceGroup --query "[?starts_with(name, 'stsanta')].name | [0]" -o tsv
if ($LASTEXITCODE -ne 0 -or -not $storage) { throw "No stsanta* storage account in $FactoryResourceGroup" }
$uri = "https://$aiName.openai.azure.com/openai/deployments/$Deployment/images/generations?api-version=$ApiVersion"

function Get-Token {
    $t = & az account get-access-token --resource https://cognitiveservices.azure.com --query accessToken -o tsv
    if ($LASTEXITCODE -ne 0 -or -not $t) { throw 'Could not get an Entra token for Cognitive Services.' }
    return $t
}

function Test-Blob([string]$Container, [string]$Name) {
    $r = & az storage blob exists --auth-mode login --account-name $storage --container-name $Container --name $Name --query exists -o tsv 2>$null
    return ($LASTEXITCODE -eq 0 -and $r -eq 'true')
}

function Send-Blob([string]$Container, [string]$Name, [string]$File) {
    & az storage blob upload --auth-mode login --account-name $storage --container-name $Container --name $Name `
        --file $File --content-type image/png --overwrite --only-show-errors -o none
    if ($LASTEXITCODE -ne 0) { throw "Upload of $Container/$Name failed" }
}

function New-GiftImage([string]$Prompt, [string]$OutPath) {
    $body = @{ prompt = $Prompt; size = '1024x1024'; quality = 'low'; n = 1; output_format = 'png' } | ConvertTo-Json
    $attempt = 0
    while ($true) {
        $attempt++
        try {
            $resp = Invoke-RestMethod -Method Post -Uri $uri -Body $body -ContentType 'application/json' `
                -Headers @{ Authorization = "Bearer $script:token" } -TimeoutSec 300
            [System.IO.File]::WriteAllBytes($OutPath, [Convert]::FromBase64String($resp.data[0].b64_json))
            return $true
        }
        catch {
            $httpResp = $_.Exception.Response
            $status = if ($httpResp) { [int]$httpResp.StatusCode } else { $null }
            if ($status -eq 401) { $script:token = Get-Token }
            elseif ($status -eq 400) {
                Write-Warning "Rejected (400, likely content filter): $($_.ErrorDetails.Message)"
                return $false
            }
            if ($attempt -ge 7) { throw }
            # Same backoff as the workshop: 2, 4, 8, 16, 32 s (+ Retry-After when the service says so).
            $wait = [Math]::Min([Math]::Pow(2, $attempt), 60)
            if ($httpResp -and $httpResp.Headers.RetryAfter -and $httpResp.Headers.RetryAfter.Delta) {
                $wait = [Math]::Max($wait, $httpResp.Headers.RetryAfter.Delta.Value.TotalSeconds)
            }
            Write-Warning "HTTP $status — retry $attempt in $wait s"
            Start-Sleep -Seconds $wait
        }
    }
}

$script:token = Get-Token
$tmpDir = Join-Path ([System.IO.Path]::GetTempPath()) ("santa-pool-" + [guid]::NewGuid())
New-Item -ItemType Directory -Path $tmpDir | Out-Null
$made = 0; $seeded = 0; $skipped = 0; $failed = @()
try {
    for ($i = $Start; $i -le $end; $i++) {
        $name = "$i.png"
        $public = "pool/$i.png"
        if (-not $Force -and (Test-Blob 'letters-synthetic' $name) -and (Test-Blob 'gifts' $public)) {
            $skipped++; continue
        }
        $file = Join-Path $tmpDir $name
        $seedFile = if ($Seeds.ContainsKey($i)) { Join-Path $RepoRoot "design/assets/$($Seeds[$i])" } else { $null }
        if (-not $NoSeed -and $seedFile -and (Test-Path $seedFile)) {
            Copy-Item $seedFile $file
            $seeded++
            Write-Host ("{0,3} seed  {1}" -f $i, $Seeds[$i])
        }
        else {
            $prompt = $template.Replace('{GIFT}', $gifts[$i].imagePrompt)
            if (-not (New-GiftImage -Prompt $prompt -OutPath $file)) { $failed += $i; continue }
            $made++
            Write-Host ("{0,3} paint {1}" -f $i, $gifts[$i].giftTitle)
            Start-Sleep -Seconds $DelaySeconds
        }
        Send-Blob 'letters-synthetic' $name $file
        Send-Blob 'gifts' $public $file
        Remove-Item $file -Force
    }
}
finally {
    Remove-Item $tmpDir -Recurse -Force -ErrorAction SilentlyContinue
}

$failedText = if ($failed.Count -gt 0) { ' (' + ($failed -join ', ') + ')' } else { '' }
Write-Host "Done: $made generated, $seeded seeded, $skipped already there, $($failed.Count) failed$failedText."
if ($failed.Count -gt 0) { exit 1 }
