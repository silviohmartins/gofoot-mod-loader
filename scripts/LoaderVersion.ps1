# Le a versao unica do loader (<LoaderVersion> em Directory.Build.props).
# Uso: . .\scripts\LoaderVersion.ps1; $v = Get-LoaderVersion -RepoRoot <raiz do repositorio>

function Get-LoaderVersion {
    param([Parameter(Mandatory)][string]$RepoRoot)

    $propsPath = Join-Path $RepoRoot "Directory.Build.props"
    [xml]$props = Get-Content -Raw $propsPath
    $version = $props.Project.PropertyGroup |
        ForEach-Object { $_.LoaderVersion } |
        Where-Object { -not [string]::IsNullOrWhiteSpace($_) } |
        Select-Object -First 1

    if ([string]::IsNullOrWhiteSpace($version)) {
        throw "<LoaderVersion> nao encontrado em $propsPath."
    }

    $version = $version.Trim()
    if ($version -notmatch '^\d+\.\d+\.\d+$') {
        throw "<LoaderVersion> invalido em ${propsPath}: '$version' (esperado MAJOR.MINOR.PATCH)."
    }
    return $version
}
