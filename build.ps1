[CmdletBinding()]
param(
    [ValidateSet('win-x64', 'win-arm64')]
    [string]$Runtime = 'win-x64'
)

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'PingMonitor.csproj'
$output = Join-Path (Join-Path $PSScriptRoot 'dist') $Runtime
$publishArgs = @(
    'publish', $project, '-c', 'Release', '-r', $Runtime, '--self-contained', 'true', '-o', $output,
    '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true',
    '-p:EnableCompressionInSingleFile=true', '-p:DebugType=embedded'
)

& dotnet @publishArgs
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed (exit code $LASTEXITCODE)." }

$client = Join-Path $output 'PingMonitor.exe'
if (-not (Test-Path -LiteralPath $client -PathType Leaf)) { throw 'PingMonitor.exe was not published.' }
Write-Host "Built $client"
