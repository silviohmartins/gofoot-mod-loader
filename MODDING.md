# Guia para modders — GoFoot Mod Loader

Este guia explica como criar um mod para o GoFoot usando o GoFoot Mod Loader: configurar o projeto, escrever o código, declarar o `mod.json`, testar e distribuir.

Para instalar o loader como jogador, veja o [README](README.md).

## Requisitos

- **GoFoot** instalado pela Steam (Windows).
- **GoFoot Mod Loader** instalado na pasta do jogo (veja o [README](README.md)).
- **.NET 8 SDK** para compilar o mod.
- Conhecimento básico de C# e de [Harmony](https://harmony.pardeike.net/) (biblioteca de patches em tempo de execução).
- Um descompilador .NET (ILSpy, dnSpy ou similar) para estudar o código do jogo em `BrasfootRevival.dll`.

## Como o loader carrega um mod

1. Ao abrir o jogo, o loader procura subpastas em `GoFootLoader\mods\`. Cada subpasta com um `mod.json` é um mod.
2. O loader valida o `mod.json` (campos obrigatórios, versões mínimas, dependências) e define a ordem de carga.
3. A DLL indicada em `entryAssembly` é carregada no mesmo contexto do jogo, com acesso direto aos tipos de `BrasfootRevival.dll` e `GodotSharp.dll`.
4. O loader cria uma instância de cada classe que implementa `IGoFootMod` e chama `OnLoad`.
5. Quando o menu principal do jogo fica pronto, o loader chama `OnGameReady`.

Se um mod falhar, só ele é desativado; os outros continuam carregando. O motivo aparece no painel "Mods" do menu principal e em `GoFootLoader\logs\loader.log`.

## Estrutura de um mod instalado

```text
Gofoot\GoFootLoader\
├── mods\
│   └── meu-mod\                  pasta do mod (o nome é livre)
│       ├── mod.json              obrigatório
│       ├── MeuMod.dll            DLL indicada em entryAssembly
│       └── (outras DLLs ou arquivos do mod, se houver)
└── config\
    └── com.autor.meu-mod\        criada pelo loader; use para configurações (ctx.ConfigDirectory)
```

## Passo a passo: criando o projeto

### 1. Criar o projeto

```powershell
dotnet new classlib -n MeuMod -f net8.0
```

### 2. Configurar o `.csproj`

Use o modelo abaixo. Ajuste `GameDir` se o jogo estiver em outra biblioteca da Steam e `ModFolderName` com o nome da pasta do seu mod.

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>
    <AssemblyName>MeuMod</AssemblyName>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <LangVersion>latest</LangVersion>
    <CopyLocalLockFileAssemblies>false</CopyLocalLockFileAssemblies>

    <GameDir Condition="'$(GameDir)' == ''">C:\Program Files (x86)\Steam\steamapps\common\Gofoot</GameDir>
    <GameDataDir>$(GameDir)\data_BrasfootRevival_windows_x86_64</GameDataDir>
    <LoaderDir>$(GameDir)\GoFootLoader</LoaderDir>
    <ModFolderName>meu-mod</ModFolderName>
  </PropertyGroup>

  <ItemGroup>
    <!-- Harmony: compilar contra ele, mas NÃO distribuir (o loader fornece uma cópia única). -->
    <PackageReference Include="Lib.Harmony" Version="2.3.3" ExcludeAssets="runtime" />

    <!-- DLLs do loader e do jogo: só para compilar, nunca copiar para a saída. -->
    <Reference Include="GoFootLoader.Core">
      <HintPath>$(LoaderDir)\GoFootLoader.Core.dll</HintPath>
      <Private>false</Private>
    </Reference>
    <Reference Include="BrasfootRevival">
      <HintPath>$(GameDataDir)\BrasfootRevival.dll</HintPath>
      <Private>false</Private>
    </Reference>
    <Reference Include="GodotSharp">
      <HintPath>$(GameDataDir)\GodotSharp.dll</HintPath>
      <Private>false</Private>
    </Reference>

    <None Update="mod.json" CopyToOutputDirectory="PreserveNewest" />
  </ItemGroup>

  <!-- Opcional: após o build, copia o mod direto para a pasta de mods do jogo. Feche o jogo antes. -->
  <Target Name="DeployToGame" AfterTargets="Build" Condition="Exists('$(LoaderDir)')">
    <MakeDir Directories="$(LoaderDir)\mods\$(ModFolderName)" />
    <Copy SourceFiles="$(TargetPath);$(ProjectDir)mod.json" DestinationFolder="$(LoaderDir)\mods\$(ModFolderName)" />
  </Target>
</Project>
```

Pontos importantes:
- Use a mesma versão do Harmony que o loader distribui (hoje, 2.3.3). Não coloque `0Harmony.dll` na pasta do mod: o loader ignora essa cópia e registra um aviso.
- `GoFootLoader.Core.dll`, `BrasfootRevival.dll` e `GodotSharp.dll` devem ficar com `<Private>false</Private>`. Elas já estão no processo do jogo.

### 3. Criar o `mod.json`

```json
{
  "id": "com.autor.meu-mod",
  "name": "Meu Mod",
  "version": "1.0.0",
  "author": "Seu nome",
  "description": "O que o mod faz, em uma frase.",
  "entryAssembly": "MeuMod.dll",
  "minLoaderVersion": "1.0.0",
  "minGameVersion": "0.6.0",
  "testedGameVersion": "0.6.1",
  "enabled": true,
  "allowOnline": false,
  "dependencies": [],
  "loadAfter": []
}
```

Veja a referência completa dos campos em [Referência do `mod.json`](#referência-do-modjson).

### 4. Implementar `IGoFootMod`

```csharp
using GoFootLoader.Api;
using HarmonyLib;

namespace MeuMod;

public sealed class MeuMod : IGoFootMod
{
    public void OnLoad(IModContext ctx)
    {
        // Aplique os patches sempre pelo Harmony do contexto.
        ctx.Harmony.PatchAll(typeof(MeuMod).Assembly);
        ctx.Log.Info($"Meu Mod v{ctx.Manifest.Version} carregado (GoFoot {ctx.GameVersion}).");
    }

    public void OnGameReady(IModContext ctx, GameManager gameManager)
    {
        // Thread principal do Godot: pode mexer em nós, UI etc.
        ctx.ShowToast("Meu Mod pronto!", ToastKind.Success);
    }

    public void OnSessionModeChanged(IModContext ctx, bool onlineOrRemote)
    {
        // Desfaça (online) ou refaça (offline) o que não for patch Harmony: UI, timers, eventos.
    }

    public void OnUnload()
    {
        // Salve configurações e libere recursos.
    }
}

[HarmonyPatch(typeof(AlgumaClasseDoJogo), nameof(AlgumaClasseDoJogo.AlgumMetodo))]
internal static class AlgumMetodoPatch
{
    private static void Postfix()
    {
        // ...
    }
}
```

`OnGameReady`, `OnSessionModeChanged` e `OnUnload` são opcionais: implemente só os que usar.

### 5. Compilar e testar

```powershell
dotnet build -c Release
```

Com o alvo `DeployToGame` do modelo, a DLL e o `mod.json` vão direto para `GoFootLoader\mods\meu-mod\`. Abra o jogo pela Steam e confira:
- o painel **Mods** no menu principal (status do mod e mensagem de erro, se houver);
- `GoFootLoader\logs\loader.log` (o log do seu mod aparece com o prefixo `[com.autor.meu-mod]`).

## Ciclo de vida

| Método | Quando é chamado | Thread |
|---|---|---|
| `OnLoad(ctx)` | Uma vez, logo após a DLL ser carregada | **Pode não ser a thread principal do Godot** |
| `OnGameReady(ctx, gameManager)` | Quando o `GameManager` do jogo fica pronto (ou logo após o `OnLoad`, se o jogo já estiver aberto) | Principal |
| `OnSessionModeChanged(ctx, online)` | Quando a sessão alterna entre offline e online/remota | Principal |
| `OnUnload()` | Ao fechar o jogo, ou se o carregamento do mod falhar no meio | — |

Se a DLL tiver mais de uma classe implementando `IGoFootMod`, todas são instanciadas (em ordem alfabética do nome completo) e compartilham o mesmo contexto.

## API do contexto (`IModContext`)

| Membro | Uso |
|---|---|
| `Manifest` | Dados do seu `mod.json` |
| `ModDirectory` | Pasta do mod (para ler arquivos que você distribui junto) |
| `ConfigDirectory` | Pasta para configurações do usuário: `GoFootLoader\config\<id>\`. Não grave na pasta do mod |
| `Harmony` | Instância do Harmony com ID igual ao `id` do mod. **Use sempre esta** |
| `Log` | Logger (`Debug`, `Info`, `Warn`, `Error(msg, ex)`) gravando em `loader.log` |
| `LoaderVersion` / `GameVersion` | Versões do loader e do jogo em execução |
| `LoadedMods` | Lista de mods e seus status (útil para integração entre mods) |
| `IsOnlineOrRemote()` | `true` se a sessão atual é online/multiplayer |
| `CanRunInCurrentSession()` | `true` se o mod pode agir agora (`allowOnline=true` ou sessão offline) |
| `IsSuspendedForOnline` | `true` enquanto o loader mantém os patches do mod removidos por sessão online |
| `RunOnMainThread(action)` | Executa a ação na thread principal do Godot |
| `ShowToast(msg, kind)` | Mostra uma notificação no jogo (`ToastKind` do próprio jogo) |

## Regras para escrever um mod

1. **Thread principal:** `OnLoad` pode rodar fora da thread principal. Qualquer chamada à API do Godot (nós, cenas, UI) deve ir para `ctx.RunOnMainThread(...)` ou para `OnGameReady`.
2. **Use sempre `ctx.Harmony`.** Só os patches feitos por ele são controlados pelo loader (suspensão online, limpeza em caso de falha). Não crie outra instância de `Harmony`.
3. **Não quebre os outros mods.** Trate exceções dentro dos seus patches: uma exceção num `Prefix`/`Postfix` pode interromper o jogo. Prefira `Postfix` e evite `Prefix` que retorne `false` sem necessidade.
4. **Configurações em `ctx.ConfigDirectory`.** A pasta do mod pode ser substituída numa atualização; a de configuração não.
5. **Dependências de terceiros:** coloque as DLLs extras na pasta do mod; o loader as encontra ali. Só existe **uma cópia de cada DLL por nome** no processo: se dois mods trouxerem versões diferentes da mesma biblioteca, vale a primeira carregada e o loader registra um aviso. Evite dependências desnecessárias.
6. **Sem mudanças permanentes sem aviso:** se o mod altera o save do jogador de forma que não dá para desfazer, deixe isso claro na descrição.

## Sessões online

O jogo tem multiplayer pela Steam. O loader detecta quando a sessão é online/remota e, para mods com `"allowOnline": false`:

1. chama `OnSessionModeChanged(ctx, true)`;
2. remove todos os patches do `ctx.Harmony` do mod;
3. ao voltar para offline, reaplica os patches e chama `OnSessionModeChanged(ctx, false)`.

A verificação ocorre a cada 250 ms. O que **não** é patch Harmony (botões de um painel, timers, eventos que você assinou) não é bloqueado automaticamente: cheque `ctx.CanRunInCurrentSession()` antes de agir, ou feche/desative esses elementos em `OnSessionModeChanged`.

Use `"allowOnline": true` apenas em mods puramente visuais ou que não alteram regras, dados ou resultados. Mods que alteram o jogo podem dessincronizar a partida dos outros jogadores.

## Referência do `mod.json`

| Campo | Obrigatório | Descrição |
|---|---|---|
| `id` | Sim | Identificador único. Use o formato `com.autor.nome-do-mod`. Também é o ID do Harmony e o nome da pasta de configuração |
| `entryAssembly` | Sim | Nome da DLL principal, dentro da pasta do mod (caminhos com `..` ou absolutos são rejeitados) |
| `name` | Não | Nome exibido no painel "Mods" (padrão: `id`) |
| `version` | Não | Versão do mod (padrão: `1.0.0`) |
| `author`, `description` | Não | Exibidos no painel "Mods" |
| `minLoaderVersion` | Não | Versão mínima do loader. Abaixo dela, o mod fica como `INCOMPATÍVEL` |
| `minGameVersion` | Não | Versão mínima do GoFoot. Abaixo dela, o mod fica como `INCOMPATÍVEL` |
| `testedGameVersion` | Não | Última versão do GoFoot testada. Em versões mais novas o mod carrega, mas mostra um aviso |
| `enabled` | Não | `false` desativa o mod (padrão: `true`). O jogador pode alterar pelo painel "Mods" |
| `allowOnline` | Não | `true` mantém o mod ativo em sessões online (padrão: `false`) |
| `dependencies` | Não | IDs de mods obrigatórios. Se algum faltar ou falhar, este mod fica como `DEP. AUSENTE` e é carregado depois deles |
| `loadAfter` | Não | IDs de mods que, se existirem, devem carregar antes deste (dependência opcional) |

O `mod.json` aceita comentários e vírgulas finais.

## Atualizações do jogo

O GoFoot está em acesso antecipado e recebe atualizações frequentes. Uma atualização pode renomear ou remover métodos que seus patches usam; nesse caso o Harmony falha ao aplicar o patch e o loader marca o mod como `ERRO`, com a mensagem no log (ex.: `Undefined target method for patch method ...`).

Boas práticas:
- Mantenha `testedGameVersion` atualizado a cada versão que você testar.
- Para patches frágeis, localize o método com `AccessTools.Method(...)` e, se não existir, registre um aviso e desative só aquela funcionalidade em vez de falhar o mod inteiro.
- Use `minGameVersion` quando o mod depender de algo que só existe a partir de certa versão.

## Depuração

- **Logs:** `GoFootLoader\logs\loader.log` (loader e mods) e `proxy.log` (inicialização). A sessão anterior fica em `*.prev.log`.
- **Nível de log:** em `GoFootLoader\loader.json`, use `"logLevel": "Debug"` para ver as mensagens `ctx.Log.Debug(...)`.
- **Modo Seguro:** segure `Shift` ao clicar em Jogar para abrir o jogo sem mods.
- **Painel "Mods":** mostra status, erro e aviso de versão de cada mod, e permite ativar/desativar (efeito ao reiniciar).

## Distribuição

Distribua um zip com a pasta do mod pronta para ser copiada em `GoFootLoader\mods\`:

```text
meu-mod\
├── mod.json
├── MeuMod.dll
└── (DLLs de terceiros, se houver)
```

Não inclua: `0Harmony.dll`, `GoFootLoader.*.dll`, `BrasfootRevival.dll`, `GodotSharp.dll`, nem qualquer arquivo do jogo.

## Checklist antes de publicar

- [ ] `id` único no formato `com.autor.nome-do-mod`.
- [ ] `allowOnline` correto (`false` para qualquer mod que altere regras, dados ou resultados).
- [ ] `minLoaderVersion`, `minGameVersion` e `testedGameVersion` preenchidos.
- [ ] Todos os patches via `ctx.Harmony`; chamadas ao Godot fora de `OnLoad` ou via `RunOnMainThread`.
- [ ] Configurações gravadas em `ctx.ConfigDirectory`.
- [ ] Testado com o jogo aberto pela Steam, sem erros no `loader.log`.
- [ ] Testado junto com outros mods populares, se possível.
- [ ] Zip sem DLLs do loader, do jogo ou do Harmony.
