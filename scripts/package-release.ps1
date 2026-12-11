param(
    [ValidateSet("Release", "Debug")]
    [string]$Configuration = "Release",
    [string]$OutputDir = "",
    [string]$GameDir = "",
    [switch]$SkipNativeBuild,
    [switch]$SkipManagedBuild
)

$ErrorActionPreference = "Stop"

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repoRoot = (Resolve-Path (Join-Path $scriptDir "..")).Path

if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $repoRoot "release"
}

$proxyScript = Join-Path $repoRoot "src\GoFootLoader.Proxy\build.ps1"
$proxyDll = Join-Path $repoRoot "src\GoFootLoader.Proxy\build\$Configuration\winmm.dll"
$proxyIni = Join-Path $repoRoot "src\GoFootLoader.Proxy\gofoot_loader.ini"
$distDir = Join-Path $repoRoot "dist"
$slnPath = Join-Path $repoRoot "GoFootLoader.sln"

if (-not $SkipNativeBuild) {
    Write-Host "=== [1/4] Compilando proxy nativo (winmm.dll) ==="
    & $proxyScript -Configuration $Configuration -VerifyExports
}

if (-not $SkipManagedBuild) {
    Write-Host "=== [2/4] Compilando solucao .NET ($Configuration) ==="
    $buildArgs = @("build", $slnPath, "-c", $Configuration)
    if (-not [string]::IsNullOrWhiteSpace($GameDir)) {
        $buildArgs += "-p:GameDir=$GameDir"
    }
    & dotnet @buildArgs
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet build falhou (exit=$LASTEXITCODE)."
    }
}

# Le a versao do projeto Core.
[xml]$coreCsproj = Get-Content (Join-Path $repoRoot "src\GoFootLoader.Core\GoFootLoader.Core.csproj")
$version = ($coreCsproj.Project.PropertyGroup.Version | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -First 1).Trim()
if ([string]::IsNullOrWhiteSpace($version)) {
    $version = "1.0.0"
}

$requiredFiles = @(
    $proxyDll,
    $proxyIni,
    (Join-Path $distDir "GoFootLoader.Bootstrap.dll"),
    (Join-Path $distDir "GoFootLoader.Core.dll"),
    (Join-Path $distDir "0Harmony.dll")
)
foreach ($f in $requiredFiles) {
    if (-not (Test-Path $f)) {
        throw "Arquivo obrigatorio nao encontrado: $f"
    }
}

Write-Host "=== [3/4] Montando layout de distribuicao (Fase 2) ==="
$stageDir = Join-Path $OutputDir "stage"
if (Test-Path $stageDir) {
    Remove-Item -Recurse -Force $stageDir
}

$loaderStageDir = Join-Path $stageDir "GoFootLoader"
$modsStageDir = Join-Path $loaderStageDir "mods"
New-Item -ItemType Directory -Force -Path $modsStageDir | Out-Null

Copy-Item $proxyDll (Join-Path $stageDir "winmm.dll")
Copy-Item $proxyIni (Join-Path $stageDir "gofoot_loader.ini")
Copy-Item (Join-Path $distDir "GoFootLoader.Bootstrap.dll") (Join-Path $loaderStageDir "GoFootLoader.Bootstrap.dll")
Copy-Item (Join-Path $distDir "GoFootLoader.Core.dll") (Join-Path $loaderStageDir "GoFootLoader.Core.dll")
Copy-Item (Join-Path $distDir "0Harmony.dll") (Join-Path $loaderStageDir "0Harmony.dll")

@"
Coloque cada mod em sua propria subpasta aqui dentro (ex.: mods\meu-mod\mod.json + MeuMod.dll).
"@ | Set-Content -Path (Join-Path $modsStageDir "LEIA-ME.txt") -Encoding UTF8

# Garantia explicita contra vazamento de artefatos do launcher ou simbolos de debug.
$forbiddenPatterns = @(
    "*.pdb",
    "*.deps.json",
    "*.runtimeconfig.json",
    "Microsoft.Diagnostics.*",
    "Microsoft.Extensions.*",
    "GoFootLoader.exe",
    "GoFootLoader.dll"
)
foreach ($pattern in $forbiddenPatterns) {
    $leaked = Get-ChildItem -Path $stageDir -Recurse -File -Filter $pattern -ErrorAction SilentlyContinue
    if ($leaked) {
        $names = ($leaked | ForEach-Object { $_.FullName }) -join ", "
        throw "Artefato proibido encontrado no pacote de release: $names"
    }
}

Write-Host "=== [4/4] Gerando arquivo ZIP ==="
$zipName = "GoFootModLoader-v$version-win64.zip"
$zipPath = Join-Path $OutputDir $zipName
if (Test-Path $zipPath) {
    Remove-Item -Force $zipPath
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($stageDir, $zipPath, [System.IO.Compression.CompressionLevel]::Optimal, $false)

$zipInfo = Get-Item $zipPath
$hash = (Get-FileHash -Path $zipPath -Algorithm SHA256).Hash
Write-Host ""
Write-Host "Pacote gerado com sucesso:"
Write-Host "  Arquivo : $($zipInfo.FullName)"
Write-Host "  Tamanho : $([Math]::Round($zipInfo.Length / 1KB, 1)) KB"
Write-Host "  SHA-256 : $hash"
Write-Host ""
Write-Host "Conteudo do pacote:"
Get-ChildItem -Path $stageDir -Recurse -File | ForEach-Object {
    $rel = $_.FullName.Substring($stageDir.Length + 1)
    Write-Host ("  - {0} ({1:N1} KB)" -f $rel, ($_.Length / 1KB))
}
