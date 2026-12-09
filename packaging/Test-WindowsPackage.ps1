[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $PackageDirectory,
    [string] $FixtureDirectory = $PackageDirectory
)

$ErrorActionPreference = 'Stop'
$package = [IO.Path]::GetFullPath($PackageDirectory)
$desktop = Join-Path $package 'Desktop\DevMop.Desktop.exe'
$cli = Join-Path $package 'Cli\DevMop.Cli.exe'
foreach ($executable in @($desktop, $cli)) {
    if (-not (Test-Path -LiteralPath $executable -PathType Leaf)) {
        throw "Published Windows executable was not found: $executable"
    }
    $runtimeConfig = [IO.Path]::ChangeExtension($executable, 'runtimeconfig.json')
    $runtime = (Get-Content -Raw -LiteralPath $runtimeConfig | ConvertFrom-Json).runtimeOptions
    $coreClr = Join-Path (Split-Path -Parent $executable) 'coreclr.dll'
    if (@($runtime.includedFrameworks.name) -notcontains 'Microsoft.NETCore.App' -or
        -not (Test-Path -LiteralPath $coreClr -PathType Leaf)) {
        throw "The application does not include its .NET runtime: $executable"
    }
}
$fixture = Join-Path ([IO.Path]::GetFullPath($FixtureDirectory)) ('smoke-' + [Guid]::NewGuid().ToString('N'))
$workspace = Join-Path $fixture 'sample workspace'
$state = Join-Path $fixture 'desktop state'
$output = Join-Path $workspace 'bin'
$projectFile = Join-Path $workspace 'Smoke.csproj'
$artifact = Join-Path $output 'generated.txt'
[IO.Directory]::CreateDirectory($output) | Out-Null
[IO.File]::WriteAllText($projectFile, '<Project />')
[IO.File]::WriteAllText($artifact, 'isolated build output')

$response = & $cli scan --root
if ($LASTEXITCODE -ne 2 -or ($response | ConvertFrom-Json).error -ne 'invalidInput') {
    throw 'Packaged CLI did not report invalid scan arguments.'
}

$response = & $cli scan --root $workspace --json
if ($LASTEXITCODE -ne 0) { throw 'Packaged CLI scan failed.' }
$scan = $response | ConvertFrom-Json
if ($scan.status -ne 'completed' -or @($scan.discovery.projects).Count -ne 1 -or
    $scan.discovery.projects[0].path -ne $workspace) {
    throw 'Packaged CLI did not discover the isolated fixture.'
}
$id = $scan.discovery.projects[0].id
$response = & $cli projects inspect $id --root $workspace
if ($LASTEXITCODE -ne 0) { throw 'Packaged CLI project inspection failed.' }
$inspection = $response | ConvertFrom-Json
if ($inspection.project.id -ne $id -or @($inspection.proposals.path) -notcontains $output) {
    throw 'Packaged CLI did not report the fixture build output.'
}

$process = Start-Process -FilePath $desktop -ArgumentList @('--verify-startup', ('"{0}"' -f $state)) -WindowStyle Hidden -PassThru
try {
    $null = $process.Handle
    if (-not $process.WaitForExit(30000)) { throw 'Packaged desktop startup timed out.' }
    if ($process.ExitCode -ne 0 -or -not (Test-Path -LiteralPath (Join-Path $state 'devmop.db'))) {
        throw 'Packaged desktop did not initialize isolated application state.'
    }
}
finally {
    if (-not $process.HasExited) { Stop-Process -Id $process.Id }
    $process.Dispose()
}
if ([IO.File]::ReadAllText($projectFile) -cne '<Project />' -or
    [IO.File]::ReadAllText($artifact) -cne 'isolated build output') {
    throw 'The fixture was modified during the package smoke test.'
}
Write-Output 'Windows package smoke test passed.'
