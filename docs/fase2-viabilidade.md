# Fase 2 — Avaliação de Viabilidade (Proxy DLL nativa)

> **Data da avaliação:** 2026-11-24 (revalidado em 2026-12-01)
> **Build analisado:** GoFoot Playtest v0.5.0 (`BrasfootRevival 1.0.0+a5e01281`), Godot 4.7.0, .NET 8.0.8 self-contained (originalmente avaliado na v0.4.2).
> **Referência:** documento de arquitetura do loader (`arquitetura-mod-loader-gofoot.md`, mantido fora do repositório), seção 5.

## Veredito

A Fase 2 é **viável e de baixo custo** (estimativa de 3 a 4 dias). O núcleo (`GoFootLoader.Core.dll`), o contrato `IGoFootMod` e os mods existentes **não precisam de alteração**.

Porém, a premissa original do documento de arquitetura estava errada: **`version.dll` não é um ponto de entrada confiável** para o `Gofoot.exe`. O proxy correto é **`winmm.dll`**.

## 1. Evidências coletadas

| Item | Resultado | Implicação |
|---|---|---|
| Imports estáticos do `Gofoot.exe` | **Não importa `VERSION.dll`.** Importa `WINMM.dll` (10 funções), `dxgi`, `HID`, `AVRT`, `dwmapi`, `IPHLPAPI`, `uiautomationcore`, entre outros. | Um `version.dll` na pasta do jogo não é carregado na inicialização do processo. |
| Origem do `VERSION.dll` no processo | Apenas *delay-import* do `coreclr.dll`. Nenhuma DLL de sistema importada estaticamente pelo exe (`uiautomationcore`, `AVRT`, `dwmapi`, `HID`, `IPHLPAPI`, `WINMM`, `DWrite`, `CRYPT32`, `bcrypt`, `WSOCK32`, `dxgi`) o importa. | Momento de carga indeterminado (pode nunca ocorrer cedo o bastante). Descartado. |
| `winmm.dll` | Import estático do exe, **fora** da lista KnownDLLs, 181 exports (180 nomeados + 1 só por ordinal). | Carregado antes de qualquer código do jogo e resolvido primeiro na pasta do exe. Candidato ideal. |
| Runtime .NET | 8.0.8 self-contained em `data_BrasfootRevival_windows_x86_64/` (`hostfxr`, `hostpolicy`, `coreclr`). | O IPC de diagnóstico está ativo (já usado pelo launcher da Fase 1). |
| Hosting do Godot | `hostfxr_initialize_for_runtime_config` + `hostfxr_get_runtime_delegate` / `load_assembly_and_get_function_pointer` (component hosting). | `DOTNET_STARTUP_HOOKS` via variável de ambiente provavelmente **não** é processado neste modo (não testado — ver seção 6). |
| ACL da pasta do jogo | `BUILTIN\Usuários: FullControl`. | Logs, `config/` e escrita em `mod.json` funcionam dentro da pasta do jogo sem privilégio de administrador. |
| Anti-cheat | Nenhum detectado. | Sem bloqueio para injeção. |
| Toolchain local | VS 2022 BuildTools (MSVC) e Rust `x86_64-pc-windows-msvc`. | Proxy pode ser feito em C++ ou Rust. |

### Ponto-chave: a Fase 1 já injeta com o jogo em execução

O launcher atual aguarda o pipe de diagnóstico, espera 1 s e envia `ApplyStartupHook` ([Program.cs:183-196](../src/GoFootLoader.Launcher/Program.cs#L183-L196)). O `loader.log` confirma o caminho: *"Injeção fora da thread principal com o jogo em execução; carregando mods na thread principal."*

Um proxy que replique esse fluxo **dentro do próprio processo** cai exatamente no mesmo caminho do Core, que já está validado em produção.

## 2. Arquitetura recomendada: proxy `winmm.dll` + IPC nativo

### 2.1 Layout de distribuição

```text
Gofoot Playtest\
├── Gofoot.exe
├── winmm.dll                     # Proxy nativa (~30-60 KB)
├── gofoot_loader.ini             # enabled=1, dir=GoFootLoader
└── GoFootLoader\                 # = loaderDir (pasta do Bootstrap)
    ├── GoFootLoader.Bootstrap.dll
    ├── GoFootLoader.Core.dll
    ├── 0Harmony.dll
    ├── loader.json
    ├── config\
    ├── logs\
    └── mods\
        ├── mod-menu\
        └── numeracao-camisa\
```

### 2.2 Comportamento do proxy

1. **`DllMain`**: apenas `DisableThreadLibraryCalls` + `CreateThread`. Nenhum trabalho sob o loader lock.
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
| `DOTNET_STARTUP_HOOKS` via variável de ambiente | Provavelmente não executado em component hosting. **Teste pendente** (seção 6); se funcionar, simplifica o proxy drasticamente. |

## 3. Requisitos de migração

### 3.1 Novo projeto `src/GoFootLoader.Proxy`
- C++ (MSVC) com `.def` gerado a partir dos exports de `System32\winmm.dll`, ou Rust com `/DEF:` via `build.rs`.
- Log próprio em `GoFootLoader\logs\proxy.log`.
- Kill switch: `enabled=0` no `.ini`, ou apagar `winmm.dll` para voltar ao jogo vanilla.

### 3.2 Ajustes no código existente
1. **Layout de pastas**: o layout original da seção 2.2 da arquitetura (Core dentro de `mods/`) não funciona, porque `loaderDir` é a pasta do Bootstrap e `modsDir: "mods"` resolveria para `mods/mods`, além de misturar `logs/` e `config/` com as pastas de mods. Com a pasta `GoFootLoader\` da seção 2.1, **o Core não muda**.
2. **Modo Seguro**: hoje o `Shift` é lido pelo launcher, que define `GOFOOT_LOADER_SAFE_MODE`. O proxy define a mesma variável no próprio processo; o Core já a lê em tempo de execução ([CoreBootstrap.cs:321](../src/GoFootLoader.Core/Runtime/CoreBootstrap.cs#L321)).
3. **Proteção contra injeção dupla**: com o proxy instalado e a Steam ainda configurada com `--launch %command%`, haverá dois `ApplyStartupHook`. O guard `_initCalled` do Bootstrap é por cópia do assembly; uma segunda cópia com o mesmo nome no ALC Default provavelmente falha com `FileLoadException` (inofensivo, mas polui o log). Adicionar:
   - guard entre cópias no Bootstrap (`AppDomain.SetData("GoFootLoader.Active", ...)` ou mutex nomeado `Local\GoFootLoader-<pid>`);
   - detecção no launcher: se existir o `winmm.dll` do loader na pasta do jogo, pular a injeção.
4. **(Opcional)** O proxy define `GOFOOT_LOADER_ENTRY=proxy` e o `ModsManagerModal` exibe o modo de entrada.
5. **`loader.json`**: `gameExePath` e `steamAppId` ficam sem uso na Fase 2. O launcher continua útil como ferramenta de desenvolvimento (`--list`, `--enable`, `--disable`, `--attach-only`).
6. **`NativeEntry.InitializeFromNative`** ([StartupHook.cs](../src/GoFootLoader.Bootstrap/StartupHook.cs)) só seria usado na alternativa Doorstop; pode ser mantido ou removido.

### 3.3 Empacotamento
- Script de build que gere um zip com `winmm.dll`, `gofoot_loader.ini` e `GoFootLoader\`.
- Excluir `.pdb`, `Microsoft.Diagnostics.*` e `Microsoft.Extensions.*` (dependências exclusivas do launcher).

## 4. Riscos e mitigações

| Risco | Mitigação |
|---|---|
| Falso positivo de antivírus (proxy DLL sem assinatura é um padrão conhecido de malware) | Código aberto, build reproduzível, verificação no VirusTotal antes de cada release, assinatura de código se possível. O proxy roda dentro do próprio processo e não precisa de `WriteProcessMemory`/`CreateRemoteThread`. |
| Linux / Steam Deck (Proton) | Exige `WINEDLLOVERRIDES="winmm=n,b" %command%` nas opções de inicialização; não é "extrair e jogar" nessa plataforma. Documentar. |
| Update do Godot alterar os imports do exe | Baixo risco para `winmm`. O proxy deve registrar no log quando o runtime não subir em 30 s. |
| Steam remover arquivos extras | Updates e "Verificar integridade dos arquivos" normalmente não removem arquivos desconhecidos. Validar uma vez na prática. |
| Conflito com overlays/outros mods que também usam proxy `winmm.dll` | Documentar; se necessário, oferecer build alternativo como `dinput8.dll` (carregado dinamicamente pelo Godot, portanto mais frágil). |

## 5. Estimativa de esforço

| Item | Esforço |
|---|---|
| Proxy (forwarding + IPC + `.ini` + log) | ~1,5 dia |
| Ajustes no Bootstrap/launcher + testes unitários | ~0,5 dia |
| Script de empacotamento + README para a comunidade | ~0,5 dia |
| Validação real (cold start, `Shift`, `--no-mods`, launcher + proxy juntos, update do jogo, Proton) | ~1 dia |
| **Total** | **~3 a 4 dias** |

## 6. Próximo passo: teste de 5 minutos

Antes de escrever o proxy, verificar se o runtime do jogo honra `DOTNET_STARTUP_HOOKS` em component hosting. Nas opções de inicialização da Steam (removendo temporariamente o `--launch`):

```bat
DOTNET_STARTUP_HOOKS=D:\dev\jogos\GoFoot\mods\gofoot-mod-loader\dist\GoFootLoader.Bootstrap.dll %command%
```

- **Se `dist\logs\loader.log` for gerado:** o proxy pode ser reduzido a ~20 linhas (apenas `SetEnvironmentVariableW` no `DllMain`/thread inicial, sem IPC), com a vantagem de carregar o Core **antes** dos scripts do jogo.
- **Se não for gerado (resultado esperado):** seguir com o proxy `winmm.dll` + IPC descrito na seção 2.
