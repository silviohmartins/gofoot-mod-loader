# Fase 2 — Avaliação de Viabilidade (Proxy DLL nativa)

> **Status:** **implementada e validada no jogo** em 2026-12-11 (seção 7). Pendentes: teste em sessão online e Linux/Proton.
> **Data da avaliação:** 2026-11-24 (revalidado em 2026-12-01; atualizado em 2026-12-10 para o acesso antecipado; validação da implementação em 2026-12-11; revalidado em 2026-12-12 na v0.6.2 e em 2026-12-14 na v0.6.4)
> **Build analisado:** GoFoot **Acesso Antecipado v0.6.0** (Steam app `4925690`, build `27298419`, `BrasfootRevival 1.0.0+b3f0d81c`), Godot 4.7.0, .NET 8.0.8 self-contained. Validação da implementação na **v0.6.1** (build `27305554`, `BrasfootRevival 1.0.0+93ed3748`). Revalidado na **v0.6.2** (build `27334443`, `BrasfootRevival 1.0.0+995f93bc`) e na **v0.6.4** (build `27393854`, `BrasfootRevival 1.0.0+de5cca35`) sem alterações de código no loader. Avaliações anteriores: Playtest v0.4.2 e v0.5.0 (app `5314620`).
> **Pasta do jogo:** `C:\Program Files (x86)\Steam\steamapps\common\Gofoot` (antes: `...\common\Gofoot Playtest`).
> **Referência:** documento de arquitetura do loader (`arquitetura-mod-loader-gofoot.md`, mantido fora do repositório), seção 5.

## Veredito

A Fase 2 é **viável e de baixo custo** (estimativa de 3 a 4 dias). O núcleo (`GoFootLoader.Core.dll`), o contrato `IGoFootMod` e os mods existentes **não precisam de alteração**.

Porém, a premissa original do documento de arquitetura estava errada: **`version.dll` não é um ponto de entrada confiável** para o `Gofoot.exe`. O proxy correto é **`winmm.dll`**.

**Revalidação na v0.6.0 (acesso antecipado):** a arquitetura **não muda**. Os imports do exe, o runtime .NET e o modo de hosting são idênticos aos da v0.5.0. As mudanças são de ambiente (novo app da Steam e nova pasta) e de escopo de risco (o jogo passou a integrar Steamworks: multiplayer, Workshop e conquistas). Ver seção 1.1.

## 1. Evidências coletadas

| Item | Resultado (v0.6.0) | Implicação |
|---|---|---|
| Imports estáticos do `Gofoot.exe` | **Não importa `VERSION.dll`.** Importa `WINMM.dll` (as mesmas 10 funções: `midiIn*`, `timeBeginPeriod`, `timeEndPeriod`, `timeGetDevCaps`), `dxgi`, `HID`, `AVRT`, `dwmapi`, `IPHLPAPI`, `uiautomationcore`, entre outros. Lista inalterada em relação à v0.5.0. | Um `version.dll` na pasta do jogo não é carregado na inicialização do processo. |
| Origem do `VERSION.dll` no processo | Apenas *delay-import* do `coreclr.dll`. Nenhuma DLL de sistema importada estaticamente pelo exe (`uiautomationcore`, `AVRT`, `dwmapi`, `HID`, `IPHLPAPI`, `WINMM`, `DWrite`, `CRYPT32`, `bcrypt`, `WSOCK32`, `dxgi`) o importa. O novo `steam_api64.dll` também não (importa só `KERNEL32`, `ADVAPI32`, `SHELL32`). | Momento de carga indeterminado (pode nunca ocorrer cedo o bastante). Descartado. |
| `winmm.dll` | Import estático do exe, **fora** da lista KnownDLLs, 181 exports (180 nomeados + 1 só por ordinal). | Carregado antes de qualquer código do jogo e resolvido primeiro na pasta do exe. Candidato ideal. |
| DRM da Steam (SteamStub) | **Ausente.** Seções do exe: `.text`, `.data`, `.rdata`, `.pdata`, `.xdata`, `.bss`, `.edata`, `.idata`, `.tls`, `.rsrc`, `.reloc`, `pck` (sem `.bind`). | O exe não é empacotado; a tabela de imports é a original e o proxy é carregado normalmente. |
| Runtime .NET | 8.0.8 self-contained (`hostfxr`/`hostpolicy`/`coreclr` 8.0.824.36612) em `data_BrasfootRevival_windows_x86_64/`. | O IPC de diagnóstico está ativo (já usado pelo launcher da Fase 1). |
| Hosting do Godot | `hostfxr_initialize_for_runtime_config` + `hostfxr_get_runtime_delegate` / `load_assembly_and_get_function_pointer` (component hosting). GodotSharp 4.7.0. | `DOTNET_STARTUP_HOOKS` via variável de ambiente **não** é processado neste modo (confirmado na v0.6.0 — ver seção 6.1). |
| ACL da pasta do jogo | `BUILTIN\Usuários: FullControl` (herdado da biblioteca da Steam, igual à pasta do Playtest). | Logs, `config/` e escrita em `mod.json` funcionam dentro da pasta do jogo sem privilégio de administrador. |
| Anti-cheat | Nenhum detectado. | Sem bloqueio para injeção. |
| Toolchain local | VS 2022 BuildTools (MSVC 14.44) e Rust `x86_64-pc-windows-msvc`. | Proxy pode ser feito em C++ ou Rust. |

### 1.1 O que mudou do Playtest v0.5.0 para o acesso antecipado v0.6.0

| Mudança | Detalhe | Impacto na Fase 2 |
|---|---|---|
| Novo app da Steam | `4925690` ("Gofoot"), substitui o app do Playtest `5314620`. As opções de inicialização são por app: o `--launch %command%` configurado no Playtest **não** foi herdado (hoje o app `4925690` não tem opções de inicialização). | Nenhum para o proxy. Launcher e README migrados para o novo app id (seção 3.4, concluída). |
| Nova pasta | `steamapps\common\Gofoot`. A pasta `Gofoot Playtest` restou apenas com arquivos de análise (`Gofoot.exe.id0` etc.) e `steam_appid.txt`. | Layout da seção 2.1 atualizado. `Directory.Build.props`, `LoaderConfig` e `dist\loader.json` migrados (seção 3.4, concluída). |
| `steam_api64.dll` na raiz + `Steamworks.NET` 2025.164.1 | Carregado por P/Invoke a partir do código gerenciado (não é import estático do exe). O jogo usa `SteamAPI.InitEx` e não chama `RestartAppIfNecessary`; sem a Steam, segue em modo local ("Recursos Steam indisponíveis; o jogo continua localmente"). | Nenhum para o ponto de entrada. Iniciar o exe fora da Steam continua possível, mas sem recursos online. |
| Multiplayer via Steam Networking | Salas, lobbies e convites (`SteamMatchmaking`, `SteamNetworkingSockets`, `SteamNetTransport`). | **Novo risco:** mods que alteram regras ou dados podem dessincronizar partidas online (seção 4). |
| Steam Workshop ("patches") | `SteamUGC`, `SteamWorkshopService`: inscrição, download e envio de patches de conteúdo. | Canal oficial para conteúdo (dados/imagens). Não substitui o loader (código + Harmony), mas mods que só trocam dados devem preferir o Workshop. Possível sobreposição com mods existentes (ex.: `numeracao-camisa`). |
| Conquistas | `SteamUserStats` e o sinalizador `achievements_eligible`. | **Novo risco:** mods podem afetar a elegibilidade para conquistas (seção 4). |

### Ponto-chave: a Fase 1 já injeta com o jogo em execução

O launcher atual aguarda o pipe de diagnóstico, espera 1 s e envia `ApplyStartupHook` ([Program.cs:183-196](../src/GoFootLoader.Launcher/Program.cs#L183-L196)). O `loader.log` confirma o caminho: *"Injeção fora da thread principal com o jogo em execução; carregando mods na thread principal."*

Um proxy que replique esse fluxo **dentro do próprio processo** cai exatamente no mesmo caminho do Core, que já está validado em produção.

## 2. Arquitetura recomendada: proxy `winmm.dll` + IPC nativo

### 2.1 Layout de distribuição

```text
Gofoot\                           # steamapps\common\Gofoot
├── Gofoot.exe
├── steam_api64.dll               # do jogo (não mexer)
├── data_BrasfootRevival_windows_x86_64\
├── winmm.dll                     # Proxy nativa (~219 KB, CRT estática /MT)
├── gofoot_loader.ini             # enabled=1, dir=GoFootLoader
└── GoFootLoader\                 # = loaderDir (pasta do Bootstrap)
    ├── GoFootLoader.Bootstrap.dll
    ├── GoFootLoader.Core.dll
    ├── 0Harmony.dll
    ├── loader.json               # criado na primeira execução
    ├── config\                   # criado na primeira execução
    ├── logs\                     # proxy.log e loader.log (+ .prev.log)
    └── mods\                     # vem vazia no pacote (LEIA-ME.txt); mods instalados à parte
```

### 2.2 Comportamento do proxy

1. **`DllMain`**: apenas `CreateThread` (e um evento de parada). Nenhum trabalho sob o loader lock. **Não** chamar `DisableThreadLibraryCalls`: o proxy usa CRT estática (`/MT`), que depende das notificações de thread.
2. **Exports**: forwarding dos 181 exports para o `winmm.dll` do sistema usando forwarders com caminho absoluto `\\.\GLOBALROOT\SystemRoot\System32\winmm.dll` (técnica do *Perfect DLL Proxy*). É obrigatório encaminhar **todos** os exports, não só os 10 usados pelo exe: qualquer DLL carregada depois que importe `winmm` receberá o proxy.
3. **Thread de injeção**:
   1. Lê `gofoot_loader.ini` (se `enabled=0`, encerra).
   2. Verifica `Shift` (`GetAsyncKeyState`) e `--no-mods` em `GetCommandLineW`; se ativo, define `GOFOOT_LOADER_SAFE_MODE=1` no próprio processo (`SetEnvironmentVariableW`).
   3. Aguarda `\\.\pipe\dotnet-diagnostic-<PID>` com `WaitNamedPipe` (timeout de 30 s).
   4. Espera 1 s (mesmo comportamento do launcher).
   5. Envia `ApplyStartupHook` com o caminho absoluto de `GoFootLoader\GoFootLoader.Bootstrap.dll` e lê a resposta.
   6. Registra o resultado em `GoFootLoader\logs\proxy.log`.
4. **Protocolo IPC** (~80 linhas): cabeçalho `DOTNET_IPC_V1\0` (14 bytes) + `uint16 size` + `uint8 commandset = 0x04` (Process) + `uint8 commandid = 0x07` (ApplyStartupHook) + `uint16 reserved`; payload = `uint32` com o número de caracteres (incluindo o terminador) + string UTF-16. Validar os IDs contra a especificação `ipc-protocol.md` do repositório `dotnet/diagnostics` antes de implementar.

### 2.3 Alternativas avaliadas e descartadas

| Alternativa | Motivo do descarte |
|---|---|
| `version.dll` | Não é import estático do exe; carga tardia e indeterminada (seção 1). |
| Proxy que apenas executa `GoFootLoader.exe --attach-only` | Exige .NET 8 instalado na máquina do usuário (o launcher é framework-dependent), quebrando o "extrair e jogar". |
| Estilo Doorstop (hook de `hostfxr`) | O Godot carrega `hostfxr` por caminho completo em `data_*`, exigindo detour (ex.: MinHook). O único ganho seria patchar antes de `GameManager._Ready`, algo que o Core já trata. Complexidade e risco não compensam. |
| `DOTNET_STARTUP_HOOKS` via variável de ambiente | **Testado na v0.6.0: não é executado** em component hosting (seção 6.1). |

## 3. Requisitos de migração

### 3.1 Novo projeto `src/GoFootLoader.Proxy`
- C++ (MSVC) com `.def` gerado a partir dos exports de `System32\winmm.dll`, ou Rust com `/DEF:` via `build.rs`.
- Log próprio em `GoFootLoader\logs\proxy.log`.
- Kill switch: `enabled=0` no `.ini`, ou apagar `winmm.dll` para voltar ao jogo vanilla.

### 3.2 Ajustes no código existente
1. **Layout de pastas**: o layout original da seção 2.2 da arquitetura (Core dentro de `mods/`) não funciona, porque `loaderDir` é a pasta do Bootstrap e `modsDir: "mods"` resolveria para `mods/mods`, além de misturar `logs/` e `config/` com as pastas de mods. Com a pasta `GoFootLoader\` da seção 2.1, **o Core não muda**.
2. **Modo Seguro**: hoje o `Shift` é lido pelo launcher, que define `GOFOOT_LOADER_SAFE_MODE`. O proxy define a mesma variável no próprio processo; o Core já a lê em tempo de execução ([CoreBootstrap.cs:321](../src/GoFootLoader.Core/Runtime/CoreBootstrap.cs#L321)).
3. **Proteção contra injeção dupla**: com o proxy instalado e a Steam ainda configurada com `--launch %command%` (agora nas opções de inicialização do app `4925690`), haverá dois `ApplyStartupHook`. O guard `_initCalled` do Bootstrap é por cópia do assembly; uma segunda cópia com o mesmo nome no ALC Default provavelmente falha com `FileLoadException` (inofensivo, mas polui o log). Adicionar:
   - guard entre cópias no Bootstrap (`AppDomain.SetData("GoFootLoader.Active", ...)` ou mutex nomeado `Local\GoFootLoader-<pid>`);
   - detecção no launcher: se existir o `winmm.dll` do loader na pasta do jogo, pular a injeção.
4. **(Opcional)** O proxy define `GOFOOT_LOADER_ENTRY=proxy` e o `ModsManagerModal` exibe o modo de entrada.
5. **`loader.json`**: `gameExePath` e `steamAppId` ficam sem uso na Fase 2. O launcher continua útil como ferramenta de desenvolvimento (`--list`, `--enable`, `--disable`, `--attach-only`).
6. **`NativeEntry.InitializeFromNative`** ([StartupHook.cs](../src/GoFootLoader.Bootstrap/StartupHook.cs)) só seria usado na alternativa Doorstop, descartada. **Removido em 2026-12-11.**

### 3.3 Empacotamento
- Script de build que gere um zip com `winmm.dll`, `gofoot_loader.ini` e `GoFootLoader\`.
- Excluir `.pdb`, `Microsoft.Diagnostics.*` e `Microsoft.Extensions.*` (dependências exclusivas do launcher).

### 3.4 Migração do acesso antecipado (concluída em 2026-12-11)

Referências ao Playtest migradas para o acesso antecipado:

| Arquivo | Referência antiga | Novo valor |
|---|---|---|
| `dist\loader.json` | `gameExePath` em `...\Gofoot Playtest\Gofoot.exe` e `steamAppId` `5314620` | `...\Gofoot\Gofoot.exe` e `4925690` |
| [Directory.Build.props](../Directory.Build.props) | `steamapps\common\Gofoot Playtest` (detecção do `GameDir`) | `steamapps\common\Gofoot` |
| [LoaderConfig.cs](../src/GoFootLoader.Core/Runtime/LoaderConfig.cs) | `DefaultGameExePath` (`...\Gofoot Playtest\Gofoot.exe`) e `DefaultSteamAppId = "5314620"` | `...\Gofoot\Gofoot.exe` e `4925690` |
| [README.md](../README.md) | "GoFoot Playtest" e `steam://rungameid/5314620` | "Gofoot" e `steam://rungameid/4925690` |
| [LauncherAndDiscoveryHardeningTests.cs](../tests/GoFootLoader.Tests/LauncherAndDiscoveryHardeningTests.cs) | `appmanifest_5314620.acf` / `Gofoot Playtest` | `appmanifest_4925690.acf` / `Gofoot` |

Ainda pendente (fora do escopo do loader): revalidar os patches Harmony dos mods contra o `BrasfootRevival.dll` atual (v0.6.4, commit `de5cca35`). O `investimentos` falha ao carregar desde a 0.6.1 (`FinanceHistoryPatch.BeforeRender`: método alvo não existe mais). `mod-menu`, `numeracao-camisa` e `patrocinios` seguem compatíveis com os alvos principais na 0.6.4 (com ressalva em `mod-menu` para `TransferNegotiationService.IsUntouchable`), mas precisam atualizar `testedGameVersion` para 0.6.4. Isso não afeta o proxy, que não depende de tipos do jogo.

## 4. Riscos e mitigações

| Risco | Mitigação |
|---|---|
| Falso positivo de antivírus (proxy DLL sem assinatura é um padrão conhecido de malware) | Código aberto, build reproduzível, verificação no VirusTotal antes de cada release, assinatura de código se possível. O proxy roda dentro do próprio processo e não precisa de `WriteProcessMemory`/`CreateRemoteThread`. |
| Linux / Steam Deck (Proton) | Exige `WINEDLLOVERRIDES="winmm=n,b" %command%` nas opções de inicialização; não é "extrair e jogar" nessa plataforma. Além disso, o forwarding via `\\.\GLOBALROOT\...` não foi validado no Wine e pode falhar ao resolver os imports de `winmm`. Documentar como experimental/não testado; se falhar no Wine, a alternativa é gerar um build específico para Wine com forwarders para `winmm_orig.dll` (cópia renomeada) ou carregar o `winmm` do sistema via `LoadLibrary` + stubs. |
| Update do Godot alterar os imports do exe | Baixo risco para `winmm`. O proxy deve registrar no log quando o runtime não subir em 30 s. |
| Steam remover arquivos extras | **Validado em 2026-12-11:** "Verificar integridade dos arquivos" terminou sem erro e manteve `winmm.dll`, `gofoot_loader.ini` e `GoFootLoader\` (seção 7). Os updates 0.6.0 → 0.6.1 → 0.6.2 → 0.6.4 também não afetaram o loader. |
| Conflito com overlays/outros mods que também usam proxy `winmm.dll` | Documentar; se necessário, oferecer build alternativo como `dinput8.dll` (carregado dinamicamente pelo Godot, portanto mais frágil). |
| Multiplayer online (novo na v0.6.0): com o proxy, os mods ficam ativos em toda partida, inclusive online, e mods que mudam regras ou dados podem dessincronizar host e convidados | Documentar que todos os jogadores da sala devem usar os mesmos mods, ou entrar com `Shift`/`--no-mods`. Opcional: o Core expor aos mods um sinalizador "sessão online" para que se desativem sozinhos. |
| Conquistas (novo na v0.6.0): o jogo controla a elegibilidade (`achievements_eligible`); mods podem desbloquear conquistas indevidamente ou o jogo pode passar a bloqueá-las quando detectar alterações | Documentar; mods que alteram regras de jogo devem avisar no `mod.json`/README. Monitorar mudanças do jogo nesse sinalizador. |
| Updates frequentes no acesso antecipado | Cada update pode trocar o `BrasfootRevival.dll` e quebrar patches Harmony dos mods (não o proxy). O proxy continua carregando o Core; o Core já isola falhas por mod. Revalidar os mods a cada build da Steam. |

## 5. Estimativa de esforço

| Item | Esforço |
|---|---|
| Proxy (forwarding + IPC + `.ini` + log) | ~1,5 dia |
| Ajustes no Bootstrap/launcher + testes unitários | ~0,5 dia |
| Script de empacotamento + README para a comunidade | ~0,5 dia |
| Validação real (cold start, `Shift`, `--no-mods`, launcher + proxy juntos, update do jogo, Proton, partida online com e sem mods) | ~1 dia |
| **Total** | **~3 a 4 dias** |

## 6. Teste de `DOTNET_STARTUP_HOOKS` (concluído)

Antes de escrever o proxy, verificar se o runtime do jogo honra `DOTNET_STARTUP_HOOKS` em component hosting. Nas opções de inicialização do app **Gofoot** (`4925690`) na Steam (hoje sem nenhuma opção configurada; se o `--launch` for adicionado, removê-lo temporariamente):

```bat
cmd /c "set DOTNET_STARTUP_HOOKS=D:\dev\jogos\GoFoot\mods\gofoot-mod-loader\dist\GoFootLoader.Bootstrap.dll&& %command%"
```

- **Se `dist\logs\loader.log` for gerado:** o proxy pode ser reduzido a ~20 linhas (apenas `SetEnvironmentVariableW` no `DllMain`/thread inicial, sem IPC), com a vantagem de carregar o Core **antes** dos scripts do jogo.
- **Se não for gerado (resultado esperado):** seguir com o proxy `winmm.dll` + IPC descrito na seção 2.

> No Windows, a sintaxe `VAR=valor %command%` (válida só no Linux/Proton) faz a Steam tentar executar `VAR=valor` como programa ("O Windows não pode encontrar..."). Por isso o `cmd /c`. O `&&` deve ficar colado ao valor: um espaço antes dele entra no valor da variável.

### 6.1 Resultado (2026-12-10, v0.6.0)

**`DOTNET_STARTUP_HOOKS` não é honrado.** Com o comando acima, o jogo foi iniciado pela Steam às 22:51:18 (`godot.log`: "Conectado (principal). AppID: 4925690") e encerrado às 22:54:02 (`diagnostico.log`). O `dist\logs\loader.log` não foi tocado: a última gravação continua sendo a da sessão anterior via launcher (22:27:40). Nenhum erro relacionado a startup hook no `godot.log`.

Isso é coerente com o modelo de hosting: o processamento de startup hooks ocorre no caminho de execução de aplicativo do `hostpolicy` e não no *component hosting* (`load_assembly_and_get_function_pointer`) usado pelo Godot.

**Decisão:** seguir com o proxy `winmm.dll` + IPC (`ApplyStartupHook`) descrito na seção 2. A alternativa simplificada fica descartada.

## 7. Implementação e validação (2026-12-11)

### 7.1 O que foi entregue

- `src/GoFootLoader.Proxy/`: proxy C++ (MSVC, `/MT`, `/W4 /WX`) com forwarding dos 181 exports, cliente IPC `DOTNET_IPC_V1`, leitura do `gofoot_loader.ini` (`enabled`, `dir`, `waitTimeoutMs`, `startupDelayMs`), Modo Seguro (`Shift`, `--no-mods`, `--safe-mode`), `GOFOOT_LOADER_ENTRY=proxy` e log rotativo `proxy.log`. Único import estático: `KERNEL32.dll`.
- Bootstrap: guard entre cópias (mutex `Local\GoFootLoader-<pid>` + `AppDomain.SetData`) antes de abrir o `loader.log`.
- Launcher: detecta o proxy (versão do binário + `.ini` + `<dir>\GoFootLoader.Bootstrap.dll`) e pula a própria injeção.
- Core/UI: modo de entrada no log (`Entry=proxy|launcher`) e no modal "Mods".
- `scripts/package-release.ps1`: gera `release\GoFootModLoader-v<versão>-win64.zip` só com `winmm.dll`, `gofoot_loader.ini` e `GoFootLoader\`.
- Revisão de código: ver [fase2-revisao.md](fase2-revisao.md) (itens R1 a R6 corrigidos e verificados).

### 7.2 Verificação automática

- `dotnet test GoFootLoader.sln -c Release`: 45/45 aprovados. Repetido em 2026-12-12 contra a v0.6.2 e em 2026-12-14 contra a v0.6.4 (rebuild completo + pacote v1.0.2): 45/45, incluindo os contratos de `LoaderPatches` e `OnlineGuard`.
- `dumpbin` no `winmm.dll`: 181 funções / 180 nomes, todos forwarders; dependência única `KERNEL32.dll`.

### 7.3 Testes manuais no jogo (v0.6.1, pacote instalado em `steamapps\common\Gofoot`)

| # | Teste | Resultado | Evidência |
|---|---|---|---|
| 1 | Abrir pela Steam, sem opções de inicialização | Passou | `proxy.log`: pipe detectado e "ApplyStartupHook aceito (Server OK)"; `loader.log`: `Entry=proxy`, 3 mods carregados (o `investimentos` falha por incompatibilidade com a 0.6.1, não por causa do proxy) |
| 2 | `Shift` ao clicar em Jogar | Passou | `loader.log`: "MODO SEGURO ATIVO", todos os mods `[SAFE_MODE]` |
| 3 | `enabled=0` no `.ini` | Passou | `proxy.log`: "Proxy nativo desativado via gofoot_loader.ini (enabled=0)" |
| 4 | Proxy + `GoFootLoader.exe --launch %command%` | Passou | `launcher.log`: "Proxy nativo winmm.dll ... detectado; pulando injeção"; mesmo PID injetado pelo proxy; uma única sessão no `loader.log`; `dist\logs\loader.log` intocado |
| 5 | Steam > Verificar integridade dos arquivos | Passou | `content_log.txt`: validação concluída com "result No Error", sem downloads; arquivos do loader preservados |
| 6 | Sessão online (suspensão dos mods `allowOnline=false`) | **Pendente** | Não foi possível entrar em sessão online no momento |

Tempo de injeção observado no teste 1: o pipe de diagnóstico surgiu ~1,35 s após a carga do proxy, e o `ApplyStartupHook` foi aceito ~2,8 s após o início do processo.

### 7.4 Pendências

- Teste 6 (sessão online).
- Linux/Steam Deck (Proton): experimental, não testado (seção 4).
- Atualizar os mods para a v0.6.4 (seção 3.4).
- Orientação para outros modders sobre uso online e `allowOnline` (documento futuro de uso do loader).
