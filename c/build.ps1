param(
    [string]$OutDir = "$PSScriptRoot\build",
    [switch]$RunTests
)

$ErrorActionPreference = 'Stop'

$vswhere = 'C:\Program Files (x86)\Microsoft Visual Studio\Installer\vswhere.exe'
$vsPath = (& $vswhere -latest -property installationPath | Select-Object -First 1)
if (-not $vsPath) { throw "Visual Studio installation not found." }
$vcvars = Join-Path $vsPath 'VC\Auxiliary\Build\vcvars64.bat'

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

$srcFile  = Join-Path $PSScriptRoot 'src\axon.c'
$testFile = Join-Path $PSScriptRoot 'test\test_axon.c'
$incDir   = Join-Path $PSScriptRoot 'include'
$objFile  = Join-Path $OutDir 'axon.obj'
$libFile  = Join-Path $OutDir 'axon.lib'
$testExe  = Join-Path $OutDir 'test_axon.exe'

$bat = @"
@echo off
call "$vcvars" >nul
cl /nologo /O2 /W4 /std:c11 /I"$incDir" /c /Fo"$objFile" "$srcFile" || exit /b 1
lib /nologo /OUT:"$libFile" "$objFile" || exit /b 1
cl /nologo /O2 /W4 /std:c11 /I"$incDir" "$testFile" "$libFile" /Fo"$OutDir\test_axon.obj" /Fe:"$testExe" || exit /b 1
"@

$tmpBat = Join-Path $OutDir '_build_axon_c.cmd'
Set-Content -Path $tmpBat -Value $bat -Encoding Ascii
cmd.exe /c "`"$tmpBat`""
if ($LASTEXITCODE -ne 0) { throw "C11 build failed with exit code $LASTEXITCODE" }
Remove-Item $tmpBat -ErrorAction SilentlyContinue
Write-Host "Built: $libFile and $testExe"

if ($RunTests) {
    & $testExe
    if ($LASTEXITCODE -ne 0) { throw "test_axon.exe failed with exit code $LASTEXITCODE" }
}
