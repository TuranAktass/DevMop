[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Cli,
    [Parameter(Mandatory)][string] $Trainer,
    [Parameter(Mandatory)][string] $OutputDirectory
)

$ErrorActionPreference = 'Stop'
$cliPath = (Resolve-Path -LiteralPath $Cli).Path
$trainerPath = (Resolve-Path -LiteralPath $Trainer).Path
$out = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $out) { throw 'Use a new experiment output directory.' }
[IO.Directory]::CreateDirectory($out) | Out-Null

function Write-LabeledFixture([string] $Partition) {
    $root = Join-Path $out "tree-$Partition"
    [IO.Directory]::CreateDirectory($root) | Out-Null
    $truth = @{}
    function Write-Entry([string] $RelativePath, [string] $Content) {
        $path = Join-Path $root $RelativePath
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path)) | Out-Null
        [IO.File]::WriteAllText($path, $Content)
    }
    if ($Partition -eq 'train') {
        Write-Entry 'assembly/product.slnx' '<Solution><Project Path="core/app.csproj"/><Project Path="tools/tool.csproj"/></Solution>'
        Write-Entry 'assembly/core/app.csproj' '<Project/>'
        Write-Entry 'assembly/tools/tool.csproj' '<Project/>'
        Write-Entry 'assembly/core/bin/Debug/net10.0/app.deps.json' '{}'
        Write-Entry 'assembly/core/bin/Debug/net10.0/package.json' '{}'
        Write-Entry 'assembly/notes.txt' ''
        $truth['assembly'] = 'projectRoot'; $truth['assembly/core'] = 'sourceComponent'; $truth['assembly/tools'] = 'toolComponent'
        $truth['assembly/core/bin'] = 'buildOutput'; $truth['assembly/core/bin/Debug/net10.0'] = 'buildOutput'
        Write-Entry 'javascript/package.json' '{"workspaces":["apps/*"]}'
        foreach ($index in 1..8) {
            Write-Entry "javascript/apps/app-$index/package.json" '{}'
            Write-Entry "javascript/node_modules/dep-$index/package.json" '{}'
            $truth["javascript/apps/app-$index"] = 'sourceComponent'
            $truth["javascript/node_modules/dep-$index"] = 'dependencyDirectory'
        }
        $truth['javascript'] = 'projectRoot'; $truth['javascript/node_modules'] = 'dependencyDirectory'
        Write-Entry 'jvm/pom.xml' '<project><modules><module>module</module></modules></project>'
        Write-Entry 'jvm/module/pom.xml' '<project/>'
        $truth['jvm'] = 'projectRoot'; $truth['jvm/module'] = 'sourceComponent'
        Write-Entry 'benchmark-run/benchmark.json' '{}'
    } else {
        Write-Entry 'handheld/pubspec.yaml' "name: fixture`ndependencies:`n  flutter:`n    sdk: flutter"
        Write-Entry 'handheld/android/settings.gradle' "include ':app'"
        Write-Entry 'handheld/android/app/build.gradle' 'plugins {}'
        Write-Entry 'handheld/ios/Main.xcodeproj/project.pbxproj' '// fixture'
        $truth['handheld'] = 'projectRoot'; $truth['handheld/android'] = 'sourceComponent'
        $truth['handheld/android/app'] = 'sourceComponent'; $truth['handheld/ios/Main.xcodeproj'] = 'sourceComponent'
        Write-Entry 'website/package.json' '{"dependencies":{"next":"15"}}'
        Write-Entry 'website/.next/build-manifest.json' '{}'
        Write-Entry 'website/.next/standalone/package.json' '{}'
        $truth['website'] = 'projectRoot'; $truth['website/.next'] = 'buildOutput'; $truth['website/.next/standalone'] = 'buildOutput'
        Write-Entry 'scriptable/pyproject.toml' '[project]'
        Write-Entry 'scriptable/toolchain/pyvenv.cfg' 'home = C:\Toolchain'
        foreach ($index in 1..5) {
            Write-Entry "scriptable/toolchain/Lib/site-packages/mod-$index/package.json" '{}'
            $truth["scriptable/toolchain/Lib/site-packages/mod-$index"] = 'dependencyDirectory'
        }
        $truth['scriptable'] = 'projectRoot'; $truth['scriptable/toolchain'] = 'dependencyDirectory'
        Write-Entry 'gradle/settings.gradle.kts' 'include(":subproject")'
        Write-Entry 'gradle/subproject/build.gradle.kts' 'plugins {}'
        $truth['gradle'] = 'projectRoot'; $truth['gradle/subproject'] = 'sourceComponent'
        Write-Entry 'benchmark-run/benchmark.json' '{"format":2}'
    }
    $count = if ($Partition -eq 'train') { 24 } else { 12 }
    foreach ($index in 1..$count) {
        $relative = "benchmark-run/snapshot/case-$index"
        $manifest = if ($Partition -eq 'train') { 'unit.csproj' } else { 'package.json' }
        $content = if ($Partition -eq 'train') { '<Project/>' } else { '{}' }
        Write-Entry "$relative/$manifest" $content
        $truth[$relative] = 'benchmarkFixture'
    }
    Write-Entry 'userdata/notes.data' 'designed negative case'
    $truth['userdata'] = 'unknown'

    $dataset = Join-Path $out "$Partition.devmop-dataset.jsonl"
    $review = Join-Path $out "$Partition.devmop-review.jsonl"
    $labels = Join-Path $out "$Partition-labels.jsonl"
    $labeled = Join-Path $out "$Partition-labeled.jsonl"
    & $cliPath scan --no-preferences --root $root --dataset $dataset --review-index $review --diagnostics | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Fixture scan $Partition failed." }
    $rows = foreach ($line in Get-Content -LiteralPath $review) {
        $item = $line | ConvertFrom-Json
        $relative = $item.path.Substring($root.Length).TrimStart('\').Replace('\', '/')
        if ($truth.ContainsKey($relative)) {
            @{ sampleId = $item.sampleId; label = $truth[$relative]; provenance = 'syntheticFixture' } | ConvertTo-Json -Compress
        }
    }
    if ($rows.Count -ne $truth.Count) { throw "Fixture expectations did not match all sampled paths for $Partition." }
    [IO.File]::WriteAllLines($labels, [string[]] $rows)
    & $trainerPath label $dataset $labels $labeled
    if ($LASTEXITCODE -ne 0) { throw "Fixture labeling $Partition failed." }
    return $labeled
}

$trainPath = Write-LabeledFixture 'train'
$holdoutPath = Write-LabeledFixture 'holdout'
& $trainerPath train $trainPath $holdoutPath (Join-Path $out 'evaluation')
if ($LASTEXITCODE -ne 0) { throw 'Fixture training failed.' }
