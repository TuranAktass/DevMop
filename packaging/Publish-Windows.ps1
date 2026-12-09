[CmdletBinding()]
param(
    [ValidatePattern('^\d+\.\d+\.\d+(?:-[A-Za-z0-9.-]+)?$')]
    [string] $Version = '0.1.0-local',
    [string] $OutputDirectory
)

$ErrorActionPreference = 'Stop'
$workspace = Split-Path -Parent $PSScriptRoot
if (-not $OutputDirectory) {
    $OutputDirectory = Join-Path $workspace ('artifacts\windows-' + $Version + '-' + [Guid]::NewGuid().ToString('N'))
}
$output = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $output) { throw 'The output directory must be new.' }
[IO.Directory]::CreateDirectory($output) | Out-Null

foreach ($target in @('Desktop', 'Cli')) {
    $project = Join-Path $workspace "src\DevMop.$target\DevMop.$target.csproj"
    $destination = Join-Path $output $target
    & dotnet publish $project -c Release -r win-x64 --self-contained -o $destination "-p:Version=$Version" -p:ContinuousIntegrationBuild=true -m:1
    if ($LASTEXITCODE -ne 0) { throw "Publish failed for $target." }
}
Write-Output $output
