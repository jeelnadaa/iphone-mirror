#Requires -Version 5.1
<#
.SYNOPSIS
    Downloads the pinned scrcpy server used for Android mirroring.

.DESCRIPTION
    Android mirroring pushes the scrcpy server (Genymobile, Apache-2.0) to the
    phone over ADB and runs it there. The client side is iPhoneMirror's own
    code, which speaks the server's socket protocol, so the server version is
    pinned exactly (ScrcpyServerSession.ServerVersion). The download is
    verified against the SHA-256 published with the official release; a
    mismatch fails the build rather than bundling an unknown file.
#>
[CmdletBinding()]
param(
    [string]$Destination = (Join-Path $PSScriptRoot '..\dist\android')
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$version = '5.0.1'
$sha256 = '764eb6f79811d5211fe9df341120882ba9994c7a61b897d7bf3fb662e53bc536'
$url = "https://github.com/Genymobile/scrcpy/releases/download/v$version/scrcpy-server-v$version"

$Destination = [System.IO.Path]::GetFullPath($Destination)
$target = Join-Path $Destination 'scrcpy-server.jar'
if ((Test-Path -LiteralPath $target) -and
    (Get-FileHash -Algorithm SHA256 -LiteralPath $target).Hash -ieq $sha256) {
    Write-Host "scrcpy server v$version already present"
    return
}

New-Item -ItemType Directory -Force -Path $Destination | Out-Null
$partial = "$target.partial"
Write-Host "Downloading scrcpy server v$version"
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
Invoke-WebRequest -Uri $url -OutFile $partial -UseBasicParsing -TimeoutSec 120
$actual = (Get-FileHash -Algorithm SHA256 -LiteralPath $partial).Hash
if ($actual -ine $sha256) {
    Remove-Item -LiteralPath $partial -Force
    throw "scrcpy server SHA-256 mismatch: expected $sha256, got $actual."
}
Move-Item -LiteralPath $partial -Destination $target -Force
Set-Content -LiteralPath (Join-Path $Destination 'VERSION.txt') -Value "$version $sha256" -Encoding ascii
Write-Host "scrcpy server v$version ready in $Destination"
