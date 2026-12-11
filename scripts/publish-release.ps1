<#
.SYNOPSIS
    Publica um release do GoFoot Mod Loader no GitHub a partir desta máquina.

.DESCRIPTION
    1. Verifica pré-requisitos: gh autenticado, branch main, working tree limpo, main igual a origin/main,
       tag v<versão> e release ainda inexistentes.
    2. Roda os testes (dotnet test -c Release) contra o jogo instalado.
    3. Gera o pacote com scripts/package-release.ps1 e o arquivo .sha256.
    4. Pede confirmação, cria a tag anotada v<versão>, faz push da tag e cria o release com o zip anexado.

    A versão vem de <LoaderVersion> em Directory.Build.props. Para lançar uma nova versão, altere-a,
    faça commit/push e rode este script.

.PARAMETER DryRun
    Faz todas as verificações, testes e o pacote, mas não cria tag nem release.

.PARAMETER Draft
    Cria o release como rascunho (só fica público depois de publicado no GitHub).

.PARAMETER Prerelease
    Marca o release como pré-release.

.PARAMETER Yes
    Não pede confirmação antes de criar a tag e o release.

.EXAMPLE
    .\scripts\publish-release.ps1 -DryRun
    .\scripts\publish-release.ps1 -Draft
    .\scripts\publish-release.ps1
#>
param(
    [switch]$DryRun,
    [switch]$Draft,
    [switch]$Prerelease,
    [switch]$Yes
)

$ErrorActionPreference = "Stop"

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repoRoot = (Resolve-Path (Join-Path $scriptDir "..")).Path
. (Join-Path $scriptDir "LoaderVersion.ps1")

function Write-Step([string]$text) { Write-Host "`n=== $text ===" -ForegroundColor Cyan }
function Fail([string]$text) { Write-Host "ERRO: $text" -ForegroundColor Red; exit 1 }

function Invoke-Git {
    $output = & git -C $repoRoot @args 2>&1
    if ($LASTEXITCODE -ne 0) { Fail "git $($args -join ' ') falhou:`n$output" }
    return $output
}

$version = Get-LoaderVersion -RepoRoot $repoRoot
$tag = "v$version"
$zipPath = Join-Path $repoRoot "release\GoFootModLoader-$tag-win64.zip"
$shaPath = "$zipPath.sha256"

Write-Host "GoFoot Mod Loader - publicação do release $tag" -ForegroundColor White
if ($DryRun) { Write-Host "(DryRun: nenhuma tag ou release será criado)" -ForegroundColor Yellow }

# --- 1. Pré-requisitos ----------------------------------------------------------------------------
Write-Step "[1/4] Verificando pré-requisitos"

if (-not (Get-Command gh -ErrorAction SilentlyContinue)) { Fail "GitHub CLI (gh) não encontrado. Instale em https://cli.github.com/." }
& gh auth status *> $null
if ($LASTEXITCODE -ne 0) { Fail "gh não está autenticado. Rode 'gh auth login'." }

$branch = (Invoke-Git rev-parse --abbrev-ref HEAD | Out-String).Trim()
if ($branch -ne "main") { Fail "Branch atual é '$branch'. Releases são feitos a partir de 'main'." }

$dirty = Invoke-Git status --porcelain
if ($dirty) { Fail "Working tree com alterações não commitadas:`n$($dirty -join "`n")" }

Invoke-Git fetch origin main --tags --quiet | Out-Null
$local = (Invoke-Git rev-parse HEAD | Out-String).Trim()
$remote = (Invoke-Git rev-parse origin/main | Out-String).Trim()
if ($local -ne $remote) { Fail "main local ($($local.Substring(0,7))) difere de origin/main ($($remote.Substring(0,7))). Faça pull/push antes." }

$existingTag = Invoke-Git tag --list $tag
if ($existingTag) { Fail "A tag $tag já existe. Atualize <LoaderVersion> em Directory.Build.props para lançar uma nova versão." }

& gh release view $tag --json tagName *> $null
if ($LASTEXITCODE -eq 0) { Fail "Já existe um release $tag no GitHub." }

Write-Host "OK: versão $tag, commit $($local.Substring(0,7)), main sincronizada com origin."

# --- 2. Testes ------------------------------------------------------------------------------------
Write-Step "[2/4] Rodando testes (Release)"
& dotnet test (Join-Path $repoRoot "GoFootLoader.sln") -c Release --nologo
if ($LASTEXITCODE -ne 0) { Fail "Testes falharam. Release cancelado." }

# --- 3. Pacote ------------------------------------------------------------------------------------
Write-Step "[3/4] Gerando pacote"
# O dotnet test acima já compilou a solução em Release; o pacote só compila o proxy nativo.
& (Join-Path $scriptDir "package-release.ps1") -Configuration Release -SkipManagedBuild
if (-not (Test-Path $zipPath)) { Fail "Pacote esperado não encontrado: $zipPath" }

$hash = (Get-FileHash -Path $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
$zipName = Split-Path -Leaf $zipPath
Set-Content -Path $shaPath -Value "$hash  $zipName" -Encoding ASCII -NoNewline

# Garante que o pacote não ficou "sujo" o working tree (release/ e build/ são ignorados).
$dirtyAfter = Invoke-Git status --porcelain
if ($dirtyAfter) { Fail "O build alterou arquivos versionados:`n$($dirtyAfter -join "`n")" }

# --- 4. Tag e release -----------------------------------------------------------------------------
Write-Step "[4/4] Tag e release no GitHub"
$sizeKb = [Math]::Round((Get-Item $zipPath).Length / 1KB, 1)
Write-Host "Tag      : $tag (commit $($local.Substring(0,7)))"
Write-Host "Arquivo  : $zipName ($sizeKb KB)"
Write-Host "SHA-256  : $hash"
Write-Host "Opções   : $(if ($Draft) { 'rascunho ' })$(if ($Prerelease) { 'pré-release' })"

if ($DryRun) {
    Write-Host "`nDryRun concluído. Nada foi publicado." -ForegroundColor Yellow
    exit 0
}

if (-not $Yes) {
    $answer = Read-Host "`nCriar a tag $tag, fazer push e publicar o release no GitHub? (s/N)"
    if ($answer -notmatch '^(s|sim|y|yes)$') {
        Write-Host "Cancelado. Nada foi publicado." -ForegroundColor Yellow
        exit 0
    }
}

$notes = @"
## Instalação

1. Baixe ``$zipName``.
2. Extraia o conteúdo na pasta do jogo (Steam > Gofoot > Gerenciar > Ver arquivos locais).
3. Coloque seus mods em ``GoFootLoader\mods\<pasta-do-mod>\``.
4. Abra o Gofoot pela Steam.

Detalhes no [README](https://github.com/silviohmartins/gofoot-mod-loader/blob/$tag/README.md). Para criar mods, veja o [guia para modders](https://github.com/silviohmartins/gofoot-mod-loader/blob/$tag/MODDING.md).

**SHA-256** do ``$zipName``: ``$hash``
"@

Invoke-Git tag -a $tag -m "GoFoot Mod Loader $tag" | Out-Null
Invoke-Git push origin $tag | Out-Null
Write-Host "Tag $tag enviada."

$ghArgs = @("release", "create", $tag, $zipPath, $shaPath,
    "--title", "GoFoot Mod Loader $tag",
    "--notes", $notes,
    "--generate-notes",
    "--verify-tag")
if ($Draft) { $ghArgs += "--draft" }
if ($Prerelease) { $ghArgs += "--prerelease" }

& gh @ghArgs
if ($LASTEXITCODE -ne 0) {
    Fail "gh release create falhou. A tag $tag já foi enviada; corrija o problema e rode: gh release create $tag `"$zipPath`" `"$shaPath`" --generate-notes"
}

Write-Host "`nRelease $tag publicado." -ForegroundColor Green
