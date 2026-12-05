param(
    [string]$OutDir = "$PSScriptRoot\build"
)

$ErrorActionPreference = 'Stop'

# Locate latest MSVC x64 toolchain via vswhere
$vswhere = 'C:\Program Files (x86)\Microsoft Visual Studio\Installer\vswhere.exe'
$vsPath = (& $vswhere -latest -property installationPath | Select-Object -First 1)
if (-not $vsPath) { throw "Visual Studio installation not found." }

$msvcRoot = Join-Path $vsPath 'VC\Tools\MSVC'
$msvcVer = (Get-ChildItem $msvcRoot -Directory | Sort-Object Name -Descending | Select-Object -First 1).Name
$vcvars = Join-Path $vsPath 'VC\Auxiliary\Build\vcvars64.bat'

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

$asmSrc  = Join-Path $PSScriptRoot 'src\axon_kernels_x64.asm'
$dllSrc  = Join-Path $PSScriptRoot 'src\axon_asm_dll.c'
$defFile = Join-Path $PSScriptRoot 'src\axon_asm.def'
$testSrc = Join-Path $PSScriptRoot 'test\test_asm.c'
$incDir  = Join-Path $PSScriptRoot 'include'

$asmObj  = Join-Path $OutDir 'axon_kernels_x64.obj'
$dllObj  = Join-Path $OutDir 'axon_asm_dll.obj'
$dllOut  = Join-Path $OutDir 'axon_asm.dll'
$libOut  = Join-Path $OutDir 'axon_asm_static.lib'
$testExe = Join-Path $OutDir 'test_asm.exe'

$bat = @"
@echo off
call "$vcvars" >nul
ml64 /nologo /c /Fo"$asmObj" "$asmSrc" || exit /b 1
cl /nologo /O2 /MT /W4 /I"$incDir" /DAXON_ASM_BUILD_DLL /c /Fo"$dllObj" "$dllSrc" || exit /b 1
link /nologo /DLL /DEF:"$defFile" /OUT:"$dllOut" "$asmObj" "$dllObj" || exit /b 1
lib /nologo /OUT:"$libOut" "$asmObj" "$dllObj" || exit /b 1
cl /nologo /O2 /MT /W4 /I"$incDir" /DAXON_ASM_STATIC "$testSrc" "$libOut" /Fo"$OutDir\test_asm.obj" /Fe:"$testExe" || exit /b 1
"@

$tmpBat = Join-Path $OutDir '_build_axon_asm.cmd'
Set-Content -Path $tmpBat -Value $bat -Encoding Ascii
cmd.exe /c "`"$tmpBat`""
if ($LASTEXITCODE -ne 0) { throw "Build failed with exit code $LASTEXITCODE" }
Remove-Item $tmpBat -ErrorAction SilentlyContinue
Write-Host "Built: $dllOut (MSVC $msvcVer)"
