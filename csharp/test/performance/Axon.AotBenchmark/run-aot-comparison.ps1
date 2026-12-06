param(
    [string]$RuntimeIdentifier = "win-x64",
    [string]$Affinity = "0xFFFF",
    [int]$ColdLaunches = 10,
    [switch]$IncludeBenchmarkDotNet,
    [switch]$IncludeNoPgoCheck
)

$ErrorActionPreference = "Stop"

$projectDir = $PSScriptRoot
$csproj = Join-Path $projectDir "Axon.AotBenchmark.csproj"
$outRoot = Join-Path $projectDir "out"
$objDir = Join-Path $projectDir "obj"

if ($Affinity) {
    $mask = if ($Affinity.StartsWith("0x", [StringComparison]::OrdinalIgnoreCase)) {
        [Convert]::ToInt64($Affinity.Substring(2), 16)
    } else {
        [Convert]::ToInt64($Affinity, 10)
    }
    [System.Diagnostics.Process]::GetCurrentProcess().ProcessorAffinity = [IntPtr]$mask
}

$jitOut = Join-Path $outRoot "jit"
$aotDefaultOut = Join-Path $outRoot "aot-default"
$aotNativeOut = Join-Path $outRoot "aot-native"

Remove-Item -Recurse -Force -ErrorAction SilentlyContinue $jitOut, $aotDefaultOut, $aotNativeOut

Write-Host "Publishing .NET 11.0 JIT (CoreCLR)..."
dotnet publish $csproj -c Release -r $RuntimeIdentifier --self-contained false -o $jitOut | Out-Null
if ($LASTEXITCODE -ne 0) { throw "JIT publish failed." }

Write-Host "Publishing NativeAOT 11.0 (default portable ISA)..."
Remove-Item -Recurse -Force -ErrorAction SilentlyContinue $objDir
dotnet publish $csproj -c Release -r $RuntimeIdentifier -p:UseAot=true -o $aotDefaultOut | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Default NativeAOT publish failed." }

Write-Host "Publishing NativeAOT 11.0 (IlcInstructionSet=native + OptimizationPreference=Speed)..."
Remove-Item -Recurse -Force -ErrorAction SilentlyContinue $objDir
dotnet publish $csproj -c Release -r $RuntimeIdentifier -p:UseAot=true -p:AotIsa=native -p:AotOpt=Speed -o $aotNativeOut | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Native-ISA NativeAOT publish failed." }

$exeExt = if ($RuntimeIdentifier.StartsWith("win-")) { ".exe" } else { "" }
$jitExe = Join-Path $jitOut "Axon.AotBenchmark$exeExt"
$aotDefaultExe = Join-Path $aotDefaultOut "Axon.AotBenchmark$exeExt"
$aotNativeExe = Join-Path $aotNativeOut "Axon.AotBenchmark$exeExt"

Write-Output "`n=== BINARY SIZES ==="
foreach ($path in @($jitExe, $aotDefaultExe, $aotNativeExe)) {
    $fi = Get-Item $path
    $rel = [System.IO.Path]::GetRelativePath($projectDir, $path)
    Write-Output ("{0,-40} {1,12:N0} bytes ({2:F2} MB)" -f $rel, $fi.Length, ($fi.Length / 1MB))
}

Write-Output "`n=== COLD-START END-TO-END PROCESS WALL TIME ($ColdLaunches fresh launches each, warm OS cache) ==="
$variants = @(
    @{ Name = ".NET 11.0 JIT (CoreCLR)"; Exe = $jitExe },
    @{ Name = "NativeAOT 11.0 (default x64)"; Exe = $aotDefaultExe },
    @{ Name = "NativeAOT 11.0 (native+Speed)"; Exe = $aotNativeExe }
)

foreach ($v in $variants) {
    $null = & $v.Exe --cold
    $times = @()
    $sample = ""
    for ($i = 0; $i -lt $ColdLaunches; $i++) {
        $sw = [System.Diagnostics.Stopwatch]::StartNew()
        $out = & $v.Exe --cold
        $sw.Stop()
        $times += $sw.Elapsed.TotalMilliseconds
        if ($i -eq 0) { $sample = $out }
    }
    $sorted = $times | Sort-Object
    $mid = [int]($sorted.Count / 2)
    $median = if ($sorted.Count % 2 -eq 0) { ($sorted[$mid - 1] + $sorted[$mid]) / 2.0 } else { $sorted[$mid] }
    Write-Output ("{0,-32} | wall median: {1,7:F2} ms (min={2:F2}, max={3:F2}) | {4}" -f $v.Name, $median, $sorted[0], $sorted[-1], $sample)
}

$affinityArgs = if ($Affinity) { @("--affinity", $Affinity) } else { @() }

Write-Output "`n=== STEADY-STATE + FIRST-CALL: .NET 11.0 JIT (CoreCLR, TieredPGO) ==="
& $jitExe @affinityArgs

Write-Output "`n=== STEADY-STATE + FIRST-CALL: NativeAOT 11.0 (DEFAULT: portable x86-64) ==="
& $aotDefaultExe @affinityArgs

Write-Output "`n=== STEADY-STATE + FIRST-CALL: NativeAOT 11.0 (IlcInstructionSet=native + OptimizationPreference=Speed) ==="
& $aotNativeExe @affinityArgs

if ($IncludeBenchmarkDotNet -or $IncludeNoPgoCheck) {
    $repoRoot = (Resolve-Path (Join-Path $projectDir "..\..\..\..")).Path
    $asmBenchProj = Join-Path $repoRoot "assembler\csharp\Axon.Assembler.Bench\Axon.Assembler.Bench.csproj"
    $affDec = if ($Affinity) {
        if ($Affinity.StartsWith("0x", [StringComparison]::OrdinalIgnoreCase)) { [Convert]::ToInt64($Affinity.Substring(2), 16) } else { [Convert]::ToInt64($Affinity, 10) }
    } else { 0 }
    $bdnAffinityArgs = if ($affDec -gt 0) { @("--affinity", "$affDec") } else { @() }

    if ($IncludeBenchmarkDotNet) {
        Write-Output "`n=== BENCHMARKDOTNET: AssemblerVsPureCSharpBenchmarks (.NET 11.0 JIT vs NativeAOT 11.0) ==="
        dotnet run -c Release -f net11.0 --project $asmBenchProj -- --filter "*AssemblerVsPureCSharpBenchmarks*" --job short --warmupCount 3 --iterationCount 8 @bdnAffinityArgs --runtimes net11.0 nativeaot11.0
    }

    if ($IncludeNoPgoCheck) {
        Write-Output "`n=== BENCHMARKDOTNET: Dynamic PGO verification (DOTNET_TieredPGO=0) ==="
        dotnet run -c Release -f net11.0 --project $asmBenchProj -- --filter "*BinV3EncPureString*" "*BinV3DecPureString*" "*V1ParsePureUtf8Struct*" --job short --warmupCount 3 --iterationCount 8 @bdnAffinityArgs --envVars DOTNET_TieredPGO:0 --runtimes net11.0
    }
}
