[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $BeforeCli,
    [Parameter(Mandatory)][string] $AfterCli,
    [Parameter(Mandatory)][string] $OutputDirectory,
    [ValidateRange(1, 5)][int] $Runs = 3
)

$ErrorActionPreference = 'Stop'
$before = (Resolve-Path -LiteralPath $BeforeCli).Path
$after = (Resolve-Path -LiteralPath $AfterCli).Path
$output = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $output) { throw 'Use a new output directory.' }
$root = Join-Path $output 'workspace'
[IO.Directory]::CreateDirectory($root) | Out-Null

function Write-Entry([string] $RelativePath, [string] $Value) {
    $path = Join-Path $root $RelativePath
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path)) | Out-Null
    [IO.File]::WriteAllText($path, $Value)
}

Write-Entry 'product/app.slnx' '<Solution><Project Path="service/app.csproj"/><Project Path="library/lib.csproj"/></Solution>'
Write-Entry 'product/tools.slnx' '<Solution><Project Path="service/app.csproj"/></Solution>'
Write-Entry 'product/service/app.csproj' '<Project />'
Write-Entry 'product/library/lib.csproj' '<Project />'
Write-Entry 'product/service/bin/Debug/net10.0/app.deps.json' '{}'
Write-Entry 'product/service/bin/Debug/net10.0/.playwright/package/package.json' '{}'
Write-Entry 'product/service/bin/Debug/net10.0/.playwright/package/cli.js' ''
Write-Entry 'product/service/bin/Debug/net10.0/.playwright/package/browsers.json' '{}'
Write-Entry 'product/artifacts/run/benchmark.json' '{}'
for ($i = 0; $i -lt 224; $i++) { Write-Entry "product/artifacts/run/workspace/case-$i/app.csproj" '<Project />' }
Write-Entry 'web/package.json' '{"workspaces":["apps/*","packages/*"]}'
Write-Entry 'web/apps/client/package.json' '{"dependencies":{"next":"15"}}'
Write-Entry 'web/packages/core/package.json' '{}'
Write-Entry 'web/node_modules/fixture/package.json' '{}'
Write-Entry 'mobile/pubspec.yaml' "name: fixture`ndependencies:`n  flutter:`n    sdk: flutter"
Write-Entry 'mobile/android/settings.gradle' "include ':app'"
Write-Entry 'mobile/android/app/build.gradle' 'plugins {}'
Write-Entry 'dart/pubspec.yaml' 'name: plain'
Write-Entry 'python/pyproject.toml' '[project]'
Write-Entry 'python/local-env/pyvenv.cfg' 'home = C:\Toolchain'
Write-Entry 'python/local-env/Lib/site-packages/package/package.json' '{}'
Write-Entry 'jvm/pom.xml' '<project><modules><module>module</module></modules></project>'
Write-Entry 'jvm/module/pom.xml' '<project/>'
$data = [byte[]]::new(2048)
foreach ($project in @('product', 'web', 'mobile', 'dart', 'python', 'jvm')) {
    for ($dir = 0; $dir -lt 10; $dir++) {
        $folder = Join-Path $root "$project/data/set-$dir"
        [IO.Directory]::CreateDirectory($folder) | Out-Null
        for ($file = 0; $file -lt 500; $file++) { [IO.File]::WriteAllBytes((Join-Path $folder "$file.data"), $data) }
    }
}

function Measure-Version([string] $Version, [string] $Cli, [int] $Run) {
    $jsonPath = Join-Path $output "$Version-$Run.json"
    $errorPath = Join-Path $output "$Version-$Run.stderr.log"
    $arguments = @('scan', '--root', ('"{0}"' -f $root), '--json')
    if ($Version -eq 'after') { $arguments += '--no-preferences' }
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $process = Start-Process -FilePath $Cli -ArgumentList $arguments -RedirectStandardOutput $jsonPath `
        -RedirectStandardError $errorPath -WindowStyle Hidden -PassThru
    try {
        $null = $process.Handle
        [long] $peak = 0
        do {
            if (-not $process.HasExited) { $peak = [Math]::Max($peak, $process.PeakWorkingSet64) }
            $process.Refresh()
            if ($timer.Elapsed.TotalMinutes -ge 3) { throw 'Fixture scan timed out.' }
        } until ($process.WaitForExit(25))
        $timer.Stop()
        if ($process.ExitCode -ne 0) { throw "$Version scan $Run exited $($process.ExitCode)." }
        $scan = Get-Content -LiteralPath $jsonPath -Raw | ConvertFrom-Json
        [ordered]@{
            version = $Version; run = $Run; elapsedMs = $timer.ElapsedMilliseconds; peakWorkingSetBytes = $peak
            projects = $scan.discovery.projects.Count; files = $scan.storage.fileEntries; logicalBytes = $scan.storage.logicalBytes
            uniqueLogicalBytes = $scan.storage.uniqueLogicalBytes; allocatedBytes = $scan.storage.allocatedBytes
            warnings = $scan.warnings.Count; proposals = $scan.proposals.Count; metrics = $scan.metrics
        }
    }
    finally {
        if (-not $process.HasExited) { Stop-Process -Id $process.Id }
        $process.Dispose()
    }
}

$measurements = for ($run = 1; $run -le $Runs; $run++) {
    if ($run % 2 -eq 1) {
        Measure-Version 'before' $before $run
        Measure-Version 'after' $after $run
    } else {
        Measure-Version 'after' $after $run
        Measure-Version 'before' $before $run
    }
}
$measurements | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $output 'results.json') -Encoding UTF8
$measurements | ConvertTo-Json -Depth 6
