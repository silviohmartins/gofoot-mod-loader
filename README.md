# GoFoot Mod Loader

Mod Loader unificado para **GoFoot** (Godot 4.7 + .NET 8 / CoreCLR) com núcleo compartilhado (`GoFootLoader.Core.dll`), API estável (`IGoFootMod` + `IModContext`), **UI in-game "Mods"** no `MainMenu` e launcher Steam 100% C# (`GoFootLoader.exe`) sem modificar arquivos originais do jogo.

## Uso na Steam (recomendado)
Nas propriedades do **GoFoot Playtest** na Steam → **Opções de Inicialização**, cole:

```bat
"D:\dev\jogos\GoFoot\mods\gofoot-mod-loader\dist\GoFootLoader.exe" --launch %command%
```

A Steam passa a carregar automaticamente todos os mods habilitados em `dist\mods\`.

## Comandos do Launcher (`dist\GoFootLoader.exe`)
- `GoFootLoader.exe --launch %command%` — Wrapper da Steam (sem janela de console, injeta `GoFootLoader.Bootstrap.dll`, que carrega o Core no contexto do jogo, e aguarda o jogo encerrar).
- `GoFootLoader.exe` — Inicia `Gofoot.exe` (ou faz hot-attach se já estiver aberto). Se `gameExePath` não existir, procura o jogo nas bibliotecas da Steam.
- `GoFootLoader.exe --attach-only` — Faz hot-attach no `Gofoot.exe` em execução sem reiniciar.
- `GoFootLoader.exe --steam` — Abre via `steam://rungameid/5314620` e injeta o loader.
- `GoFootLoader.exe --no-mods` — Abre em **Modo Seguro** (vanilla, sem mods).
- `GoFootLoader.exe --list` — Lista mods detectados em `mods/` e seu estado.
- `GoFootLoader.exe --enable <id|pasta>` / `--disable <id|pasta>` — Ativa/desativa um mod no `mod.json`.

### Modo Seguro (Safe Mode)
- Segure **`Shift`** ao clicar em **Jogar** na Steam (ou use `--no-mods` / `"safeMode": true` / `"enabled": false` em `dist\loader.json`) para iniciar o jogo 100% vanilla.

## UI In-Game no Menu Principal
O loader adiciona o botão **Mods** no `MainMenu`, abrindo um painel com:
- Versão do loader e do GoFoot, contagem de mods ativos/desativados/erros.
- Status individual (`ATIVO`, `ATIVO (LEGADO)`, `DESATIVADO`, `PENDENTE`, `ERRO`, `INCOMPATÍVEL`, `DEP. AUSENTE`), selo `Offline` / `Online OK` e `SUSPENSO (ONLINE)`.
- Aviso amarelo quando o jogo é mais novo que o `testedGameVersion` do mod.
- Toggle para ativar/desativar cada mod gravando direto no `mod.json` (efeito ao reiniciar).
- Atalhos para abrir a pasta `mods/` e o arquivo `logs/loader.log`.

## Organização das pastas

O loader e os projetos de mods ficam lado a lado na mesma pasta raiz:

```text
D:\dev\jogos\GoFoot\mods\
├── gofoot-mod-loader\        (este repositório: launcher, Bootstrap, Core e testes)
│   └── dist\                 (saída do build e pasta usada em tempo de execução)
├── gofoot-mod-menu\          (código-fonte do mod "Mod Menu")
├── gofoot-numeracao-camisa\  (código-fonte do mod "Numeração de Camisa")
└── gofoot-investimentos\     (análise/planejamento do mod de investimentos)
```

Cada projeto de mod referencia `GoFootLoader.Core.dll` via a propriedade MSBuild `ModLoaderDistDir` (padrão: `..\gofoot-mod-loader\dist`) e, após o build, copia a DLL e o `mod.json` para `gofoot-mod-loader\dist\mods\<pasta-do-mod>\`. Para usar outro local, passe `-p:ModLoaderDistDir=...`.

## Estrutura de `dist\`
```text
dist\
├── GoFootLoader.exe
├── GoFootLoader.Bootstrap.dll
├── GoFootLoader.Core.dll
├── 0Harmony.dll
├── loader.json
├── config\
│   └── com.gofoot.mod-menu\mod_config.json
├── logs\
│   ├── launcher.log  (+ launcher.prev.log da sessão anterior)
│   └── loader.log    (+ loader.prev.log da sessão anterior)
└── mods\
    ├── mod-menu\
    │   ├── mod.json
    │   └── GoFootModMenu.dll
    └── numeracao-camisa\
        ├── mod.json
        └── GoFootNumeracaoCamisa.dll
```

## Criando um novo Mod (`IGoFootMod`)
1. Crie o projeto em `D:\dev\jogos\GoFoot\mods\gofoot-meu-mod\`, ao lado de `gofoot-mod-loader\`. O resultado final (DLL + `mod.json`) deve ir para `gofoot-mod-loader\dist\mods\meu-mod\` — use o target `DeployToModLoader` dos mods existentes como modelo.
2. No `.csproj`, defina `ModLoaderDistDir` como `..\gofoot-mod-loader\dist` e referencie `GoFootLoader.Core.dll`, `BrasfootRevival.dll` e `GodotSharp.dll` com `<Private>false</Private>` e `Lib.Harmony` com `ExcludeAssets="runtime"`.
3. Implemente `IGoFootMod`:

```csharp
using GoFootLoader.Api;

public sealed class MeuMod : IGoFootMod
{
    public void OnLoad(IModContext ctx)
    {
        ctx.Harmony.PatchAll(typeof(MeuMod).Assembly);
        ctx.Log.Info("MeuMod carregado.");
    }

    public void OnGameReady(IModContext ctx, GameManager gm)
    {
        ctx.ShowToast("MeuMod pronto!", ToastKind.Success);
    }
}
```

### Campos opcionais do `mod.json`

- `testedGameVersion`: última versão do GoFoot testada. Em versões mais novas o mod carrega, mas mostra aviso.
- `entryAssembly` precisa ficar dentro da pasta do mod (caminhos com `..` ou absolutos são rejeitados).

### Regras importantes para mods

- `OnLoad` pode rodar **fora da thread principal do Godot** (injeção via diagnóstico .NET). Qualquer chamada à API do Godot deve ir para `ctx.RunOnMainThread(...)` ou para `OnGameReady`.
- Use sempre `ctx.Harmony` (ID = `id` do `mod.json`). Com `"allowOnline": false`, o loader remove todos os patches desse Harmony quando a sessão fica online/remota e os reaplica ao voltar para offline. Implemente `OnSessionModeChanged(ctx, online)` para desfazer efeitos que não sejam patches (nós de UI, timers, eventos).
- A troca é verificada a cada 250 ms; patches que alteram dados sensíveis devem continuar checando `ctx.CanRunInCurrentSession()`.
- Ações que não são patches (ex.: botões de um painel que alteram dinheiro) **não** são bloqueadas pelo loader: cheque `ctx.CanRunInCurrentSession()` ou feche o painel em `OnSessionModeChanged`.
- `OnUnload` é chamado ao fechar o jogo (salve configurações ali) e quando a carga do mod falha no meio.
- Todos os mods compartilham o mesmo contexto do jogo: só existe uma cópia de cada DLL por nome. Se dois mods trouxerem versões diferentes da mesma biblioteca, o loader avisa no log; alinhe as versões.

### `loader.json` inválido

Se `loader.json` tiver erro de sintaxe, o loader e o launcher usam os valores padrão **apenas na sessão atual** e **não sobrescrevem** o arquivo. O erro aparece em `logs/loader.log`, `logs/launcher.log` e no toast inicial.

## Compilar e Testar

```powershell
dotnet build GoFootLoader.sln -c Release   # feche o jogo antes: as DLLs em dist ficam travadas
dotnet test GoFootLoader.sln -c Release
```

O caminho do jogo vem de `Directory.Build.props`: `-p:GameDir=...`, variável `GOFOOT_GAME_DIR`, biblioteca principal da Steam ou o caminho padrão. Os testes de integração aparecem como **Ignorado** se `dist` ou o jogo não existirem.

O launcher roda em qualquer runtime .NET 8 ou mais novo instalado (`RollForward=Major`).
