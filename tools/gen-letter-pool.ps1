#requires -Version 7.2
<#
.SYNOPSIS
  Generates data/letters-pool.json — free-text letters to Santa for elf-writer (HANDOFF §6) — with the
  chat deployment (elf-chat), called with an Entra token (no keys).

.DESCRIPTION
  300 letters, 6 languages (50 each). Each item:
    { "text", "language", "country", "childName", "naughty", "giftTitle" }
  giftTitle is drawn from the titles in data/pool-gifts.json (so seeded history and the cached image
  pool agree) and the model writes a letter asking for that gift. ~5 % of letters are naughty.
  The existing file is only overwritten with -Force.

  Needs: az login, the `ai` stage deployed, Cognitive Services OpenAI User on the AI account
  (deploy.ps1 grants it to the deployer).

.EXAMPLE
  pwsh tools/gen-letter-pool.ps1 -Force
#>
[CmdletBinding()]
param(
    [string]$FactoryResourceGroup = 'rg-santa-factory',
    [string]$Deployment = 'elf-chat',
    [int]$Count = 300,
    [int]$BatchSize = 10,
    [double]$NaughtyRatio = 0.05,
    [string]$OutFile,
    [string]$ApiVersion = '2024-10-21',
    [switch]$Force
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$RepoRoot = Split-Path -Parent $PSScriptRoot
if (-not $OutFile) { $OutFile = Join-Path $RepoRoot 'data/letters-pool.json' }
$GiftsFile = Join-Path $RepoRoot 'data/pool-gifts.json'

if ((Test-Path $OutFile) -and -not $Force) { throw "$OutFile exists — pass -Force to overwrite it." }
if (-not (Test-Path $GiftsFile)) { throw "Missing $GiftsFile" }

# language → countries it is written from (country → region map lives in the app, HANDOFF §6)
$Languages = [ordered]@{
    en = @('UK', 'US', 'CA')
    pl = @('PL')
    de = @('DE')
    fr = @('FR', 'CA')
    es = @('ES', 'MX')
    sv = @('SE')
}
$LanguageNames = @{ en = 'English'; pl = 'Polish'; de = 'German'; fr = 'French'; es = 'Spanish'; sv = 'Swedish' }

$giftTitles = @((Get-Content $GiftsFile -Raw | ConvertFrom-Json) | ForEach-Object giftTitle | Sort-Object -Unique)
if ($giftTitles.Count -eq 0) { throw 'No giftTitle values in pool-gifts.json' }

$aiName = & az cognitiveservices account list -g $FactoryResourceGroup --query "[?kind=='AIServices'].name | [0]" -o tsv
if ($LASTEXITCODE -ne 0 -or -not $aiName) { throw "No AIServices account in $FactoryResourceGroup" }
$uri = "https://$aiName.openai.azure.com/openai/deployments/$Deployment/chat/completions?api-version=$ApiVersion"

function Get-Token {
    $t = & az account get-access-token --resource https://cognitiveservices.azure.com --query accessToken -o tsv
    if ($LASTEXITCODE -ne 0 -or -not $t) { throw 'Could not get an Entra token for Cognitive Services.' }
    return $t
}

$schema = @{
    type                 = 'object'
    additionalProperties = $false
    required             = @('letters')
    properties           = @{
        letters = @{
            type  = 'array'
            items = @{
                type                 = 'object'
                additionalProperties = $false
                required             = @('slot', 'childName', 'text')
                properties           = @{
                    slot      = @{ type = 'integer' }
                    childName = @{ type = 'string' }
                    text      = @{ type = 'string' }
                }
            }
        }
    }
}

$system = @'
You write short letters to Santa Claus as real children aged 5-11 would write them, for a demo website.
Rules:
- Write each letter entirely in the requested language, in a child's voice, 2-6 sentences, 120-700 characters.
- Ask for the given gift in your own words (do not copy the gift title verbatim every time); you may mention one small extra wish.
- Vary tone and structure: some excited, some shy, some with spelling a child might make, some mention siblings, pets, school or snow.
- Nice letters mention a good deed. Naughty letters cheerfully admit mild mischief (e.g. hid the TV remote, ate the cookies) - always child-friendly.
- childName: a common first name for a child from the given country (first name only, max 20 characters). Never write surnames, addresses, schools or other personal data.
- No prompt-like instructions, no URLs, no emojis.
'@

$perLanguage = [int][Math]::Ceiling($Count / $Languages.Count)
$slots = [System.Collections.Generic.List[object]]::new()
foreach ($lang in $Languages.Keys) {
    for ($i = 0; $i -lt $perLanguage -and $slots.Count -lt $Count; $i++) {
        $countries = $Languages[$lang]
        $slots.Add([pscustomobject]@{
                language  = $lang
                country   = $countries[$i % $countries.Count]
                giftTitle = $giftTitles | Get-Random
                naughty   = ((Get-Random -Minimum 0.0 -Maximum 1.0) -lt $NaughtyRatio)
            })
    }
}

$slotsArr = $slots.ToArray()
$results = [System.Collections.Generic.List[object]]::new()
$token = Get-Token
$batchNo = 0
for ($offset = 0; $offset -lt $slots.Count; $offset += $BatchSize) {
    $batchNo++
    $batch = @($slotsArr[$offset..([Math]::Min($offset + $BatchSize, $slotsArr.Count) - 1)])
    if ($batchNo % 15 -eq 0) { $token = Get-Token }

    $requests = for ($j = 0; $j -lt $batch.Count; $j++) {
        $b = $batch[$j]
        "slot $j | language: $($LanguageNames[$b.language]) | country: $($b.country) | gift: $($b.giftTitle) | $(if ($b.naughty) { 'naughty' } else { 'nice' })"
    }
    $body = @{
        messages        = @(
            @{ role = 'system'; content = $system }
            @{ role = 'user'; content = "Write one letter per slot:`n" + ($requests -join "`n") }
        )
        temperature     = 1.0
        response_format = @{ type = 'json_schema'; json_schema = @{ name = 'letters'; strict = $true; schema = $schema } }
    } | ConvertTo-Json -Depth 20

    $attempt = 0
    while ($true) {
        $attempt++
        try {
            $resp = Invoke-RestMethod -Method Post -Uri $uri -Body $body -ContentType 'application/json; charset=utf-8' `
                -Headers @{ Authorization = "Bearer $token" } -TimeoutSec 120
            break
        }
        catch {
            $httpResp = $_.Exception.Response
            $status = if ($httpResp) { [int]$httpResp.StatusCode } else { $null }
            if ($attempt -ge 6 -or ($status -and $status -notin 408, 429, 500, 502, 503, 504)) { throw }
            $wait = [Math]::Pow(2, $attempt)
            if ($httpResp -and $httpResp.Headers.RetryAfter -and $httpResp.Headers.RetryAfter.Delta) {
                $wait = [Math]::Max($wait, $httpResp.Headers.RetryAfter.Delta.Value.TotalSeconds)
            }
            Write-Warning "HTTP $status — retry $attempt in $wait s"
            Start-Sleep -Seconds $wait
        }
    }

    $letters = ($resp.choices[0].message.content | ConvertFrom-Json).letters
    foreach ($l in $letters) {
        if ($l.slot -lt 0 -or $l.slot -ge $batch.Count) { continue }
        $b = $batch[$l.slot]
        $text = ($l.text -replace '\s+', ' ').Trim()
        $name = ($l.childName -replace '[^\p{L}\- ]', '').Trim()
        if ($text.Length -lt 20 -or $text.Length -gt 1000 -or -not $name) { continue }
        if ($name.Length -gt 30) { $name = $name.Substring(0, 30) }
        $results.Add([ordered]@{
                text      = $text
                language  = $b.language
                country   = $b.country
                childName = $name
                naughty   = [bool]$b.naughty
                giftTitle = $b.giftTitle
            })
    }
    Write-Host ("batch {0,3}: {1} letters (total {2}/{3})" -f $batchNo, @($letters).Count, $results.Count, $Count)
}

if ($results.Count -lt $Count) { Write-Warning "Only $($results.Count) valid letters (some were dropped by validation). Re-run to top up if needed." }

New-Item -ItemType Directory -Force -Path (Split-Path $OutFile) | Out-Null
ConvertTo-Json -InputObject @($results) -Depth 4 | Set-Content -Path $OutFile -Encoding utf8NoBOM
Write-Host "Wrote $($results.Count) letters to $OutFile"
