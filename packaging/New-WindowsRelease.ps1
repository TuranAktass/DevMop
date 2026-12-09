[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+(?:-[A-Za-z0-9.-]+)?$')][string] $Version,
    [Parameter(Mandatory)][string] $PackageDirectory,
    [Parameter(Mandatory)][string] $OutputDirectory,
    [string] $InnoCompiler
)

$ErrorActionPreference = 'Stop'
$workspace = Split-Path -Parent $PSScriptRoot
$package = [IO.Path]::GetFullPath($PackageDirectory)
$output = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $output) { throw 'The release output directory must be new.' }
if (-not $InnoCompiler) {
    $command = Get-Command iscc.exe -ErrorAction SilentlyContinue
    $InnoCompiler = if ($command) { $command.Source } else {
        Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Inno Setup 6\ISCC.exe'
    }
}
if (-not (Test-Path -LiteralPath $InnoCompiler -PathType Leaf)) { throw 'Inno Setup 6 compiler was not found.' }
$inputs = @(
    (Join-Path $package 'Desktop'),
    (Join-Path $package 'Cli'),
    (Join-Path $workspace 'README.md'),
    (Join-Path $workspace 'docs')
)
foreach ($path in $inputs) {
    if (-not (Test-Path -LiteralPath $path)) { throw "Missing package input $path" }
}
[IO.Directory]::CreateDirectory($output) | Out-Null
$prefix = "DevMop-$Version-win-x64"
$portable = Join-Path $output "$prefix-portable.zip"
Compress-Archive -LiteralPath $inputs -DestinationPath $portable -CompressionLevel Optimal
& $InnoCompiler "/DPackageRoot=$package" "/DReleaseVersion=$Version" "/O$output" (Join-Path $PSScriptRoot 'DevMop.iss')
if ($LASTEXITCODE -ne 0) { throw 'Installer compilation failed.' }
$installer = Join-Path $output "$prefix-setup.exe"
$lines = foreach ($path in @($portable, $installer)) {
    $file = Get-FileHash -LiteralPath $path -Algorithm SHA256
    '{0}  {1}' -f $file.Hash.ToLowerInvariant(), [IO.Path]::GetFileName($path)
}
[IO.File]::WriteAllLines((Join-Path $output 'SHA256SUMS.txt'), [string[]]$lines, [Text.Encoding]::ASCII)
