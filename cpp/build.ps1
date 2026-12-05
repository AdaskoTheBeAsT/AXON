param(
    [string]$OutDir = "$PSScriptRoot\build",
    [switch]$RunTests
)

$ErrorActionPreference = 'Stop'

# Locate latest MSVC x64 toolchain via vswhere
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
if (-not (Test-Path $vswhere)) {
    throw "vswhere.exe not found at $vswhere"
}
$vsPath = (& $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath | Select-Object -First 1)
if (-not $vsPath) {
    throw "Visual Studio C++ x64 build tools not found."
}

$msvcRoot = Join-Path $vsPath 'VC\Tools\MSVC'
$msvcVer = (Get-ChildItem $msvcRoot -Directory | Sort-Object Name -Descending | Select-Object -First 1).Name
$vcvars = Join-Path $vsPath 'VC\Auxiliary\Build\vcvars64.bat'

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

$incDir     = Join-Path $PSScriptRoot 'include'
$parserSrc  = Join-Path $PSScriptRoot 'src\axon_parser.cpp'
$binarySrc  = Join-Path $PSScriptRoot 'src\axon_binary.cpp'
$exampleSrc = Join-Path $PSScriptRoot 'example\main.cpp'
$testSrc    = Join-Path $PSScriptRoot 'test\test_axon.cpp'

$parserObj  = Join-Path $OutDir 'axon_parser.obj'
$binaryObj  = Join-Path $OutDir 'axon_binary.obj'
$libOut     = Join-Path $OutDir 'axon_parser.lib'
$exampleExe = Join-Path $OutDir 'example.exe'
$testExe    = Join-Path $OutDir 'test_axon.exe'

$bat = @"
@echo off
call "$vcvars" >nul
cl /nologo /O2 /EHsc /W4 /std:c++20 /I"$incDir" /c /Fo"$parserObj" "$parserSrc" || exit /b 1
cl /nologo /O2 /EHsc /W4 /std:c++20 /I"$incDir" /c /Fo"$binaryObj" "$binarySrc" || exit /b 1
lib /nologo /OUT:"$libOut" "$parserObj" "$binaryObj" || exit /b 1
cl /nologo /O2 /EHsc /W4 /std:c++20 /I"$incDir" "$exampleSrc" "$libOut" /Fo"$OutDir\main.obj" /Fe:"$exampleExe" || exit /b 1
cl /nologo /O2 /EHsc /W4 /std:c++20 /I"$incDir" "$testSrc" "$libOut" /Fo"$OutDir\test_axon.obj" /Fe:"$testExe" || exit /b 1
"@

$tmpBat = Join-Path $OutDir '_build_axon_cpp.cmd'
Set-Content -Path $tmpBat -Value $bat -Encoding Ascii
cmd.exe /c "`"$tmpBat`""
$exitCode = $LASTEXITCODE
Remove-Item $tmpBat -ErrorAction SilentlyContinue
if ($exitCode -ne 0) {
    throw "Build failed with exit code $exitCode"
}

Write-Host "Built C++20 AXON library & executables (MSVC $msvcVer):"
Write-Host "  $libOut"
Write-Host "  $exampleExe"
Write-Host "  $testExe"

if ($RunTests) {
    Write-Host "`nRunning example.exe..."
    & $exampleExe
    if ($LASTEXITCODE -ne 0) { throw "example.exe failed with exit code $LASTEXITCODE" }

    Write-Host "`nRunning test_axon.exe..."
    & $testExe
    if ($LASTEXITCODE -ne 0) { throw "test_axon.exe failed with exit code $LASTEXITCODE" }
}
