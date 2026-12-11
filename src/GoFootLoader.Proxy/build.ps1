param(
    [ValidateSet("Release", "Debug")]
    [string]$Configuration = "Release",
    [string]$OutDir = "",
    [switch]$VerifyExports
)

$ErrorActionPreference = "Stop"

$proxyDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repoRoot = Resolve-Path (Join-Path $proxyDir "..\..")
if ([string]::IsNullOrWhiteSpace($OutDir)) {
    $OutDir = Join-Path $proxyDir "build\$Configuration"
}

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$objDir = Join-Path $proxyDir "build\obj\$Configuration"
New-Item -ItemType Directory -Force -Path $objDir | Out-Null

function Find-VcVars64 {
    $vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
    if (Test-Path $vswhere) {
        $installPath = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath 2>$null
        if (-not [string]::IsNullOrWhiteSpace($installPath)) {
            $candidate = Join-Path $installPath "VC\Auxiliary\Build\vcvars64.bat"
            if (Test-Path $candidate) { return $candidate }
        }
    }

    $roots = @(
        "${env:ProgramFiles(x86)}\Microsoft Visual Studio",
        "${env:ProgramFiles}\Microsoft Visual Studio"
    )
    foreach ($root in $roots) {
        if (Test-Path $root) {
            $found = Get-ChildItem $root -Recurse -Filter "vcvars64.bat" -ErrorAction SilentlyContinue | Select-Object -First 1
            if ($found) { return $found.FullName }
        }
    }
    throw "vcvars64.bat nao encontrado. Instale o Visual Studio 2022 Build Tools (Desktop development with C++)."
}

# Versao unica do loader (Directory.Build.props) -> version_gen.h, incluido por version.rc.
. (Join-Path $repoRoot "scripts\LoaderVersion.ps1")
$loaderVersion = Get-LoaderVersion -RepoRoot $repoRoot
$verParts = $loaderVersion.Split('.')
$versionHeader = @"
// Gerado por build.ps1 a partir de Directory.Build.props. Nao editar.
#pragma once
#define GOFOOT_VER_COMMA $($verParts[0]),$($verParts[1]),$($verParts[2]),0
#define GOFOOT_VER_STR "$loaderVersion"
#define GOFOOT_VER_FILE_STR "$loaderVersion.0"
"@
Set-Content -Path (Join-Path $objDir "version_gen.h") -Value $versionHeader -Encoding ASCII

$vcVars = Find-VcVars64
$outDll = Join-Path $OutDir "winmm.dll"
$resFile = Join-Path $objDir "version.res"

if ($Configuration -eq "Release") {
    $clFlags = "/nologo /std:c++17 /W4 /WX /O2 /MT /EHsc /DNDEBUG /LD"
    $linkFlags = "/OPT:REF /OPT:ICF /INCREMENTAL:NO"
    $rcDefine = ""
} else {
    $clFlags = "/nologo /std:c++17 /W4 /WX /Od /MTd /Zi /EHsc /D_DEBUG /LD"
    $linkFlags = "/DEBUG"
    $rcDefine = "/d_DEBUG"
}

$cmd = @(
    "`"$vcVars`" >nul"
    "rc /nologo $rcDefine /i `"$objDir`" /fo `"$resFile`" `"$proxyDir\version.rc`""
    "cl $clFlags /Fo`"$objDir\\`" `"$proxyDir\proxy.cpp`" `"$proxyDir\ipc_client.cpp`" `"$resFile`" /Fe:`"$outDll`" /link /MACHINE:X64 /IMPLIB:`"$objDir\winmm.lib`" $linkFlags kernel32.lib"
) -join " && "

Write-Host "Compilando GoFootLoader.Proxy v$loaderVersion ($Configuration x64)..."
& cmd /c $cmd
if ($LASTEXITCODE -ne 0) {
    throw "Falha ao compilar GoFootLoader.Proxy (exit=$LASTEXITCODE)."
}

$sizeKb = [Math]::Round((Get-Item $outDll).Length / 1KB, 1)
Write-Host "OK: $outDll ($sizeKb KB)"

if ($VerifyExports) {
    $dumpCmd = "`"$vcVars`" >nul && dumpbin /EXPORTS `"$outDll`" && dumpbin /IMPORTS `"$outDll`""
    $dumpOut = & cmd /c $dumpCmd
    if ($LASTEXITCODE -ne 0) {
        throw "dumpbin falhou."
    }
    $funcLine = ($dumpOut | Select-String "number of functions").ToString().Trim()
    $nameLine = ($dumpOut | Select-String "number of names").ToString().Trim()
    Write-Host "Verificacao PE: $funcLine | $nameLine"
    if ($funcLine -notmatch "\b181\b" -or $nameLine -notmatch "\b180\b") {
        throw "Contagem de exports inesperada! Esperado 181 functions / 180 names."
    }
}
