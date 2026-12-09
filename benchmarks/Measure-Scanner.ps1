[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Cli,
    [Parameter(Mandatory)][string] $OutputDirectory,
    [ValidateRange(1, 1000)][int] $Projects = 100,
    [ValidateRange(1, 1500)][int] $FilesPerProject = 300,
    [ValidateRange(1, 5)][int] $Runs = 3
)

$ErrorActionPreference = 'Stop'
$executable = [IO.Path]::GetFullPath($Cli)
$assembly = [IO.Path]::ChangeExtension($executable, '.dll')
if (-not (Test-Path -LiteralPath $executable -PathType Leaf)) { throw 'The packaged CLI executable was not found.' }
$destination = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $destination) { throw 'The benchmark directory must be new.' }
$fixture = Join-Path $destination 'workspace'
[IO.Directory]::CreateDirectory($fixture) | Out-Null
$content = [byte[]]::new(2048)
for ($i = 0; $i -lt $content.Length; $i++) { $content[$i] = $i % 251 }
for ($p = 0; $p -lt $Projects; $p++) {
    $project = Join-Path $fixture ('project-{0:D4}' -f $p)
    $generated = Join-Path $project 'bin'
    $source = Join-Path $project 'src'
    [IO.Directory]::CreateDirectory($generated) | Out-Null
    [IO.Directory]::CreateDirectory($source) | Out-Null
    [IO.File]::WriteAllText((Join-Path $project 'fixture.csproj'), '<Project />')
    for ($f = 0; $f -lt $FilesPerProject; $f++) {
        $dir = if ($f % 4 -eq 0) { $source } else { $generated }
        [IO.File]::WriteAllBytes((Join-Path $dir ('file-{0:D4}.fixture' -f $f)), $content)
    }
}

$measurements = foreach ($run in 1..$Runs) {
    $start = @{
        FilePath = $executable
        ArgumentList = @('scan', '--root', ('"{0}"' -f $fixture), '--json')
        RedirectStandardOutput = Join-Path $destination "scan-$run.json"
        RedirectStandardError = Join-Path $destination "scan-$run.stderr.log"
        WindowStyle = 'Hidden'
        PassThru = $true
    }
    $stopwatch = [Diagnostics.Stopwatch]::StartNew()
    $process = Start-Process @start
    [int64] $memory = 0
    try {
        $null = $process.Handle
        do {
            if (-not $process.HasExited) { $memory = [Math]::Max($memory, $process.PeakWorkingSet64) }
            $process.Refresh()
            if ($stopwatch.Elapsed.TotalMinutes -ge 5) { throw 'The scan exceeded the benchmark deadline.' }
        } until ($process.WaitForExit(25))
        $stopwatch.Stop()
        $memory = [Math]::Max($memory, $process.PeakWorkingSet64)
        if ($process.ExitCode -ne 0) { throw "Scan $run exited with $($process.ExitCode)." }
    }
    finally {
        if (-not $process.HasExited) { Stop-Process -Id $process.Id }
        $process.Dispose()
    }
    $result = Get-Content -LiteralPath $start.RedirectStandardOutput -Raw | ConvertFrom-Json
    if ($result.status -ne 'completed' -or $result.discovery.projects.Count -ne $Projects) {
        throw "Scan $run returned an unexpected result."
    }
    [ordered]@{
        run = $run
        elapsedMs = $stopwatch.ElapsedMilliseconds
        peakWorkingSetBytes = $memory
        discoveredProjects = $result.discovery.projects.Count
        proposals = $result.proposals.Count
        warnings = $result.warnings.Count
    }
}
$info = [ordered]@{
    osVersion = [Environment]::OSVersion.Version.ToString()
    architecture = [Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString()
    logicalProcessors = [Environment]::ProcessorCount
    cliSha256 = (Get-FileHash -LiteralPath $executable -Algorithm SHA256).Hash
    cliAssemblySha256 = if (Test-Path -LiteralPath $assembly -PathType Leaf) {
        (Get-FileHash -LiteralPath $assembly -Algorithm SHA256).Hash
    } else { $null }
    fixture = @{ projectCount = $Projects; filesPerProject = $FilesPerProject; dataBytesPerFile = $content.Length }
    measurements = @($measurements)
}
$info | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $destination 'benchmark.json') -Encoding UTF8
$info | ConvertTo-Json -Depth 4
