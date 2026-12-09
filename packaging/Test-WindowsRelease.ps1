[CmdletBinding()]
param([Parameter(Mandatory)][string] $ReleaseDirectory)

$ErrorActionPreference = 'Stop'
$release = [IO.Path]::GetFullPath($ReleaseDirectory)
$installers = @(Get-ChildItem -LiteralPath $release -Filter '*-setup.exe' -File)
$archives = @(Get-ChildItem -LiteralPath $release -Filter '*-portable.zip' -File)
if ($installers.Count -ne 1 -or $archives.Count -ne 1) { throw 'Expected one installer and one portable archive.' }
$checksum = Join-Path $release 'SHA256SUMS.txt'
$actual = @(Get-Content -LiteralPath $checksum)
$expected = foreach ($item in @($archives[0], $installers[0])) {
    $hash = Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256
    '{0}  {1}' -f $hash.Hash.ToLowerInvariant(), $item.Name
}
if (($actual -join [Environment]::NewLine) -cne ($expected -join [Environment]::NewLine)) { throw 'Release checksums did not match.' }

function Invoke-Hidden([string] $File, [string[]] $Arguments) {
    $process = Start-Process -FilePath $File -ArgumentList $Arguments -WindowStyle Hidden -PassThru
    try {
        $null = $process.Handle
        if (-not $process.WaitForExit(120000)) { throw "Smoke process timed out: $File" }
        return $process.ExitCode
    }
    finally {
        if (-not $process.HasExited) { Stop-Process -Id $process.Id }
        $process.Dispose()
    }
}

$run = Join-Path (Split-Path -Parent $release) ('release-smoke-' + [Guid]::NewGuid().ToString('N'))
$portable = Join-Path $run 'portable'
$installed = Join-Path $run 'installed'
$occupied = Join-Path $run 'occupied'
$installedFixtures = Join-Path $run 'installed-fixtures'
[IO.Directory]::CreateDirectory($occupied) | Out-Null
$sentinel = Join-Path $occupied 'unrelated.txt'
[IO.File]::WriteAllText($sentinel, 'preserve')

Expand-Archive -LiteralPath $archives[0].FullName -DestinationPath $portable
& (Join-Path $PSScriptRoot 'Test-WindowsPackage.ps1') -PackageDirectory $portable
$switches = @('/SP-', '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/NOCANCEL', '/TASKS=""')
if ((Invoke-Hidden $installers[0].FullName ($switches + ('/DIR="{0}"' -f $occupied))) -eq 0 -or
    [IO.File]::ReadAllText($sentinel) -cne 'preserve') {
    throw 'Setup accepted a pre-existing install directory.'
}
if ((Invoke-Hidden $installers[0].FullName ($switches + ('/DIR="{0}"' -f $installed))) -ne 0) {
    throw 'Clean installation failed.'
}
$uninstaller = Join-Path $installed 'unins000.exe'
$uninstallSwitches = @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART')
try {
    & (Join-Path $PSScriptRoot 'Test-WindowsPackage.ps1') -PackageDirectory $installed -FixtureDirectory $installedFixtures
    $database = @(Get-ChildItem -LiteralPath $installedFixtures -Filter 'devmop.db' -File -Recurse)
    if ($database.Count -ne 1) { throw 'Installed application did not create its isolated state.' }
    $databaseHash = (Get-FileHash -LiteralPath $database[0].FullName).Hash
    $inside = Join-Path $installed 'unrelated.txt'
    [IO.File]::WriteAllText($inside, 'preserve during uninstall')
    $junction = Join-Path $installed 'junction'
    New-Item -Path $junction -ItemType Junction -Target $occupied | Out-Null
    try {
        if ((Invoke-Hidden $uninstaller $uninstallSwitches) -eq 0 -or
            [IO.File]::ReadAllText($sentinel) -cne 'preserve') {
            throw 'Uninstall accepted an installation tree containing a junction.'
        }
    }
    finally { [IO.Directory]::Delete($junction, $false) }
}
finally {
    if ((Test-Path -LiteralPath $uninstaller) -and (Invoke-Hidden $uninstaller $uninstallSwitches) -ne 0) {
        throw 'Uninstallation failed.'
    }
}
if ((Test-Path -LiteralPath (Join-Path $installed 'Desktop\DevMop.Desktop.exe')) -or
    (Test-Path -LiteralPath (Join-Path $installed 'Cli\DevMop.Cli.exe')) -or
    [IO.File]::ReadAllText($inside) -cne 'preserve during uninstall' -or
    (Get-FileHash -LiteralPath $database[0].FullName).Hash -cne $databaseHash) {
    throw 'Uninstall ownership or state preservation failed.'
}
Write-Output 'Installer, portable package, checksums and uninstall smoke tests passed.'
