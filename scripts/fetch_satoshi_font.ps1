#Requires -Version 5.1
<#
.SYNOPSIS
    Downloads the Satoshi interface font from Fontshare for embedding in the app.

.DESCRIPTION
    Satoshi is licensed by Indian Type Foundry under the ITF Free Font License
    (FFL), not an open-source licence. The FFL allows embedding the font in a
    desktop application, but it does not allow publishing the font files in a
    public repository. For that reason the font is never committed: each build
    fetches it from the official Fontshare service into dist/fonts/Satoshi
    (git-ignored), and the WPF projects compile the static OTF files into the
    application assembly as resources.

    When the font is unavailable (offline build, -SkipFont), the UI falls back
    to Segoe UI through the AppFontFamily fallback chain, so builds never fail
    because of this step.

    https://www.fontshare.com/fonts/satoshi
    https://www.fontshare.com/licenses/itf-ffl
#>
[CmdletBinding()]
param(
    [string]$Destination = (Join-Path $PSScriptRoot '..\dist\fonts\Satoshi'),
    [string]$DownloadUrl = 'https://api.fontshare.com/v2/fonts/download/satoshi',
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# Static instances render reliably in WPF; the variable font is not used.
$requiredFaces = @(
    'Satoshi-Light.otf', 'Satoshi-Regular.otf', 'Satoshi-Medium.otf',
    'Satoshi-Bold.otf', 'Satoshi-Black.otf'
)

$Destination = [System.IO.Path]::GetFullPath($Destination)
$present = $requiredFaces | Where-Object { Test-Path -LiteralPath (Join-Path $Destination $_) }
if (-not $Force -and @($present).Count -eq $requiredFaces.Count) {
    Write-Host "Satoshi font already present in $Destination"
    return
}

$work = Join-Path ([System.IO.Path]::GetTempPath()) ("satoshi-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $work | Out-Null
try {
    $zip = Join-Path $work 'satoshi.zip'
    Write-Host "Downloading Satoshi from $DownloadUrl"
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    Invoke-WebRequest -Uri $DownloadUrl -OutFile $zip -UseBasicParsing -TimeoutSec 120

    $extract = Join-Path $work 'x'
    Expand-Archive -LiteralPath $zip -DestinationPath $extract -Force

    New-Item -ItemType Directory -Force -Path $Destination | Out-Null
    foreach ($face in $requiredFaces) {
        $source = Get-ChildItem -LiteralPath $extract -Recurse -File -Filter $face |
            Select-Object -First 1
        if (-not $source) { throw "The Fontshare archive did not contain $face." }
        Copy-Item -LiteralPath $source.FullName -Destination (Join-Path $Destination $face) -Force
    }
    $license = Get-ChildItem -LiteralPath $extract -Recurse -File |
        Where-Object { $_.Name -match '(?i)licen[cs]e' } | Select-Object -First 1
    if ($license) {
        Copy-Item -LiteralPath $license.FullName `
            -Destination (Join-Path $Destination ("FFL" + $license.Extension)) -Force
    }

    $hashes = foreach ($face in $requiredFaces) {
        $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path $Destination $face)).Hash
        "$($hash.ToLowerInvariant())  $face"
    }
    Set-Content -LiteralPath (Join-Path $Destination 'SHA256SUMS.txt') -Value $hashes -Encoding ascii
    Write-Host "Satoshi font ready in $Destination"
} finally {
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}
