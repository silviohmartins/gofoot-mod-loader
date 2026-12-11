# GoFoot Mod Loader

Carregador de mods para o **GoFoot** (Godot 4.7 + .NET 8). Basta extrair na pasta do jogo e jogar pela Steam: nenhum arquivo original do jogo é modificado e não é preciso instalar .NET.

O loader adiciona um botão **Mods** ao menu principal, isola falhas de cada mod, oferece Modo Seguro e suspende automaticamente mods que não devem rodar em partidas online.

Quer criar um mod? Veja o **[Guia para modders](MODDING.md)**.

## Instalação

1. Baixe o pacote `GoFootModLoader-v<versão>-win64.zip`.
2. Extraia o conteúdo **diretamente na pasta do jogo** (por padrão `C:\Program Files (x86)\Steam\steamapps\common\Gofoot\`). Para achar a pasta: Steam > botão direito no Gofoot > Gerenciar > Ver arquivos locais.
3. Copie cada mod que quiser usar para `GoFootLoader\mods\<pasta-do-mod>\` (cada mod em sua própria subpasta, com `mod.json` e a DLL).
4. Abra o **Gofoot** normalmente pela Steam. Não é preciso configurar Opções de Inicialização.

Depois da primeira execução, a pasta do jogo fica assim:

```text
Gofoot\
├── Gofoot.exe
├── steam_api64.dll                 (do jogo)
├── data_BrasfootRevival_windows_x86_64\   (do jogo)
├── winmm.dll                       (inicializador do loader)
├── gofoot_loader.ini               (liga/desliga o loader)
└── GoFootLoader\
    ├── GoFootLoader.Bootstrap.dll
    ├── GoFootLoader.Core.dll
    ├── 0Harmony.dll
    ├── loader.json                 (configurações; criado na primeira execução)
    ├── config\                     (configurações de cada mod)
    ├── logs\                       (proxy.log e loader.log)
    └── mods\                       (seus mods, um por subpasta)
```

A "Verificação de integridade dos arquivos" da Steam e as atualizações do jogo não removem os arquivos do loader.

## Uso

### Painel "Mods"

No menu principal, o botão **Mods** abre um painel com:

- versão do loader e do jogo, e contagem de mods ativos, desativados e com erro;
- status de cada mod (`ATIVO`, `DESATIVADO`, `ERRO`, `INCOMPATÍVEL`, `DEP. AUSENTE`...), se roda online (`Online OK` / `Offline`) e se está `SUSPENSO (ONLINE)`;
- aviso quando o jogo é mais novo que a última versão testada pelo autor do mod;
- botão para ativar/desativar cada mod (vale ao reiniciar o jogo);
- atalhos para abrir a pasta de mods e o log.

### Modo Seguro

Abre o jogo sem carregar nenhum mod, sem desinstalar nada:

- segure **`Shift`** ao clicar em **Jogar** na Steam; ou
- adicione `--no-mods` nas Opções de Inicialização do Gofoot na Steam; ou
- defina `"safeMode": true` em `GoFootLoader\loader.json`.

### Desativar ou desinstalar

- **Desativar sem apagar:** em `gofoot_loader.ini`, troque para `enabled=0`.
- **Desinstalar:** apague `winmm.dll` da pasta do jogo (e, se quiser, `gofoot_loader.ini` e a pasta `GoFootLoader\`).

### Partidas online e conquistas

- Mods marcados pelo autor como `"allowOnline": false` são **suspensos automaticamente** em sessões online e voltam ao sair delas. Mods com `"allowOnline": true` continuam ativos.
- Mods que alteram regras ou dados podem dessincronizar partidas online. Na dúvida, entre online em **Modo Seguro**.
- Mods que alteram regras podem afetar a elegibilidade para conquistas da Steam.

### Problemas

- Um mod com erro não impede os outros nem o jogo de abrir. Veja o motivo no painel **Mods** ou em `GoFootLoader\logs\loader.log`.
- Se o jogo não abrir com o loader, abra em Modo Seguro ou desative em `gofoot_loader.ini` e verifique `GoFootLoader\logs\proxy.log`.
- Após uma atualização do GoFoot, alguns mods podem parar de funcionar até que seus autores os atualizem.
- Outro programa ou mod que também use um `winmm.dll` na pasta do jogo não pode coexistir com o loader.

### Linux / Steam Deck (Proton) — experimental

Não testado. Se quiser tentar, adicione nas Opções de Inicialização do Gofoot na Steam:

```bash
WINEDLLOVERRIDES="winmm=n,b" %command%
```

Se o jogo não abrir, remova essa opção ou apague `winmm.dll` da pasta do jogo.

### Configurações (`GoFootLoader\loader.json`)

| Campo | Padrão | Descrição |
|---|---|---|
| `enabled` | `true` | Liga/desliga o carregamento de mods |
| `modsDir` | `"mods"` | Pasta dos mods, relativa a `GoFootLoader\` |
| `logLevel` | `"Info"` | `Debug`, `Info`, `Warn` ou `Error` |
| `safeMode` | `false` | Modo Seguro permanente |
| `safeModeHoldShift` | `true` | Permite ativar o Modo Seguro segurando `Shift` |
| `enableLegacyMods` | `true` | Aceita mods no formato antigo (sem `IGoFootMod`) |
| `showMainMenuButton` | `true` | Mostra o botão **Mods** no menu principal |
| `showStartupToast` | `true` | Mostra a notificação de resumo ao abrir o jogo |

Se o arquivo tiver erro de sintaxe, o loader usa os valores padrão só naquela sessão, não sobrescreve o arquivo e mostra o erro no log e na notificação inicial.

## Desenvolvimento do loader

### Estrutura do repositório

```text
gofoot-mod-loader\
├── src\
│   ├── GoFootLoader.Proxy\       winmm.dll em C++ (inicializa o loader dentro do processo do jogo)
│   ├── GoFootLoader.Bootstrap\   ponto de entrada .NET (carrega o Core no contexto do jogo)
│   ├── GoFootLoader.Core\        núcleo: descoberta e carga de mods, API IGoFootMod, UI "Mods"
│   └── GoFootLoader.Launcher\    GoFootLoader.exe: ferramenta de linha de comando para desenvolvimento
├── tests\GoFootLoader.Tests\
├── scripts\package-release.ps1   gera o zip de distribuição
└── dist\                         saída do build .NET (usada pelo launcher e pelos mods em desenvolvimento)
```

### Como funciona

O `Gofoot.exe` carrega `winmm.dll` ao iniciar. A `winmm.dll` do loader repassa todas as funções para a `winmm.dll` do Windows e, numa thread própria, aguarda o runtime .NET do jogo subir e pede a ele (pelo canal de diagnóstico do .NET, comando `ApplyStartupHook`) que carregue o `GoFootLoader.Bootstrap.dll`. O Bootstrap carrega o Core no mesmo contexto de assemblies do jogo, e o Core carrega os mods.

O processo de inicialização fica registrado em `GoFootLoader\logs\proxy.log`.

### Compilar, testar e empacotar

Requisitos: .NET 8 SDK e Visual Studio 2022 Build Tools (C++) para o proxy.

```powershell
dotnet build GoFootLoader.sln -c Release
dotnet test GoFootLoader.sln -c Release

# Só o proxy nativo
.\src\GoFootLoader.Proxy\build.ps1 -Configuration Release -VerifyExports

# Pacote completo em release\GoFootModLoader-v<versão>-win64.zip
.\scripts\package-release.ps1 -Configuration Release
```

A versão do loader fica num lugar só: `<LoaderVersion>` em `Directory.Build.props`. Ela vale para todas as DLLs, para a `winmm.dll`, para o nome do zip e para a tag do release.

O caminho do jogo vem de `Directory.Build.props`: `-p:GameDir=...`, variável `GOFOOT_GAME_DIR`, biblioteca principal da Steam (`steamapps\common\Gofoot`) ou o caminho padrão. Os testes de integração aparecem como **Ignorado** se `dist` ou o jogo não existirem.

O proxy é linkado estaticamente (`/MT`) e depende só de `kernel32.dll`.

### Publicar um release

Requisitos: [GitHub CLI](https://cli.github.com/) autenticado (`gh auth login`) e o jogo instalado (os testes rodam contra ele).

1. Altere `<LoaderVersion>` em `Directory.Build.props` (ex.: `1.0.2`), faça commit e push na `main`.
2. Rode:

```powershell
.\scripts\publish-release.ps1 -DryRun   # verifica tudo, roda os testes e gera o zip, sem publicar
.\scripts\publish-release.ps1           # publica (pede confirmação)
```

O script confere se a `main` está limpa e igual à `origin/main` e se a tag ainda não existe. Depois roda os testes, gera o zip e o `.sha256`, cria e envia a tag `v<versão>` e publica o release no GitHub com os dois arquivos anexados e as notas geradas a partir dos commits. Use `-Draft` para criar como rascunho e `-Prerelease` para marcar como pré-release.

### Launcher (`dist\GoFootLoader.exe`)

Ferramenta para desenvolvimento. Requer .NET 8 (ou mais novo) instalado. Se o loader já estiver instalado na pasta do jogo, o launcher detecta e não injeta de novo.

- `GoFootLoader.exe` — inicia o `Gofoot.exe` com os mods de `dist\mods\` (ou faz hot-attach se o jogo já estiver aberto).
- `GoFootLoader.exe --attach-only` — injeta no `Gofoot.exe` em execução, sem reiniciar.
- `GoFootLoader.exe --steam` — abre pela Steam (`steam://rungameid/4925690`) e injeta.
- `GoFootLoader.exe --launch %command%` — para usar nas Opções de Inicialização da Steam.
- `GoFootLoader.exe --no-mods` — abre em Modo Seguro.
- `GoFootLoader.exe --list` — lista os mods e seus estados.
- `GoFootLoader.exe --enable <id|pasta>` / `--disable <id|pasta>` — ativa/desativa um mod no `mod.json`.

O caminho do jogo e o AppID ficam em `dist\loader.json` (`gameExePath`, `steamAppId`). Se `gameExePath` não existir, o launcher procura o jogo nas bibliotecas da Steam.
