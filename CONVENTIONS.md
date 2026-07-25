# Convenções — PoE2 Companion

Documento mantido pelo agente `reviewer`. Quando uma convenção nova e legítima aparecer no código,
o Revisor atualiza aqui (detalhe) e reflete a regra crítica no `CLAUDE.md` (curto). As **3 regras críticas**
e a esteira de agentes ficam no `CLAUDE.md`; este arquivo é o detalhe por camada.

---

## 1. C# — serviço (`service/`)

- **Target**: .NET 10, TFM `net10.0-windows10.0.19041.0` (o `-windows` é obrigatório pro WinRT OCR). `Nullable`
  e `ImplicitUsings` habilitados. **Sem `LangVersion` fixado** (usa o default do net10), sem analyzers,
  sem `TreatWarningsAsErrors`, sem `.sln`/`.editorconfig`/`Directory.Build.props`.
- **Sem NuGet novo sem aval do Arquiteto.** O serviço hoje não tem PackageReference nenhum (captura é P/Invoke,
  OCR é WinRT). Introduzir dependência é decisão de arquitetura, não de implementação.
- **Namespaces file-scoped**: `namespace PoeCompanion.Service.Logging;`.
- **`sealed` por padrão** em classes e records. **`sealed record`** para DTOs/mensagens
  (`public sealed record StateSnapshot(...)`).
- **Primary constructors** são o estilo dominante para serviços/DI:
  `MapOcrService(IOptions<CompanionOptions> options, NarrationHub hub, ILogger<MapOcrService> logger)`.
- **Regex** via `static partial class` + `[GeneratedRegex]` (source-generated), nunca `new Regex` em hot path.
- **Logging**: `ILogger<T>` injetado por primary-ctor, templates estruturados **em pt-BR**
  (`logger.LogInformation("Replay inicial: {Count} eventos de {Path}.", seeded, path)`).
- **Async**: `.ConfigureAwait(false)` em **todo** await de código de serviço. `CancellationToken` threaded por toda
  cadeia async (`RunAsync(..., CancellationToken ct)` → `Task.Delay(x, ct)`).
- **Nullable** ativo e usado de verdade: `string?`, `?.`, `!` (null-forgiving) só onde o parse garante.
- **Comentários em pt-BR** para raciocínio de domínio; XML `<summary>` pode ser en. Combine com o arquivo ao redor.

### Invariantes de confiabilidade/performance (guardadas pelo Arquiteto)
- `GameState`: um `object _lock` serializa todo acesso; notificações são coletadas dentro do lock e os
  **observers disparam fora** dele. Observer é **enqueue-only, nunca async/LLM**. Buffer `_pending` limitado
  (`PendingCap=200`, `PendingMaxAge=3min`).
- `LogWatcher.Replay` é **duas passadas** sobre o arquivo (coleta subs de chat, depois parseia) — streaming, não
  bufferiza o arquivo inteiro. O replay de boot **não** dispara detecção de troca de char (só o caminho ao vivo,
  `LogWatcherService`, via gap > 45s + evento de área).
- **Quarentena de troca de char + gate de frescor (BUG-0002).** `LogWatcherService` chama
  `GameState.MarkSwitchSuspected()` ao vivo (gap > 45s entre eventos + evento `area`/`instance`), o que zera
  `CharacterTracker.Confirmed` e carimba `_unconfirmedSinceUtc`. Enquanto não confirmado, `Feed` bufferiza os
  eventos em `_pending` (FIFO, cap `PendingCap=200` / `PendingMaxAge=3min`, mesma salvaguarda de sempre) em vez
  de aplicá-los ao char anterior. Reconfirmação por level-up/morte conhecida é sempre aceita (sinal do próprio
  log, síncrono). Reconfirmação por `GameState.NoteApiCurrent(name, cls, observedAtUtc)` (API) tem um **gate de
  frescor**: `observedAtUtc` nulo OU `<= _unconfirmedSinceUtc` → early-return, mantém a quarentena. Motivo:
  `PoeAccount.ApiCurrent`/`ApiCurrentAt` são **sticky** — só mudam quando um fetch vê ganho de XP, então podem
  apontar o char ANTERIOR por minutos após um relog (o `ListAsync` tem cache de 120s); qualquer caller que
  re-note o `ApiCurrent` sem checar o frescor (ex.: efeito colateral de `KnownCharsAsync` a cada `state`/
  `assist-status`) furaria a quarentena. `BuildPollService` tem um caminho de poll imediato
  (`SwitchSuspectedSignal`, canal bounded(1) + `_lastSwitchPollUtc` espaçado 12s) que, se `PoeAccount.
  HasRateBudget()` permitir, chama `PoeAccount.ListNowAsync` (força o fetch, fura o cache de 120s) pra
  produzir um `ApiCurrentAt` fresco o quanto antes. Qualquer novo caller de `NoteApiCurrent` **deve** passar o
  timestamp real da observação (não `DateTime.UtcNow` do momento da chamada) — passar "agora" desativaria o
  gate de propósito.
- Narração: consumidor é `BackgroundService` lendo um `Channel<NMsg>` **unbounded** (`SingleReader`); produtores só
  `TryWrite` (não bloqueiam). Catchup limitado (`CatchupMaxEvents=200`, `CatchupMaxAgeMinutes=180`).
- OCR: `BackgroundService` com poll; overlap de captura **descartado** via `Interlocked.CompareExchange`
  (não enfileira). Erros em `LogDebug` (quieto).
- Envio WS: **um `SemaphoreSlim(1,1)` por socket** serializa toda escrita (um WebSocket não aceita escrita
  concorrente).
- **Salvaguarda de quarentena drena um PALPITE, não uma confirmação (BUG-0003).** Quando `GameState`
  estoura o cap/tempo da quarentena (ver acima) sem reconfirmar o char, a drenagem marca
  `ChronicleEntry.Uncertain = true` no evento (aditivo no record, default `false`). Trade-off explícito
  de produto: o evento aparece **sob o char anterior**, marcado incerto — não sob o char certo (isso
  precisaria de heurística complementar, não implementada). Um evento `Uncertain`:
  - **pula a cicatriz** (`GameState.Apply`: `if (!uncertain && scars is not null && ...)`) — não se forja
    uma morte permanente num palpite;
  - **pula a narração** no seam do `NarrationEngine.Enqueue` (`if (ev.Entry.Uncertain) return;`, antes da
    máquina de segmentos) — não vira prosa canônica no char errado;
  - **ainda credita playtime** (`stats.RecordActivity` roda sempre) — quem jogou gastou o tempo, só o
    "quem" pode escorregar;
  - **vai pro campo aditivo `uncertain` no payload WS `timeline`** (ver §4), pra Cronologia eventualmente
    sinalizar (a UI ainda não lê o campo neste corte).
  Drenagem por RECONFIRMAÇÃO real (level-up, morte de char conhecido, XP fresco da API) NUNCA marca
  incerto — só a salvaguarda (estouro de cap/tempo) marca.
- **Dois domínios de relógio que nunca se comparam entre si (CHORE-0002).** Decisão: aceitar e documentar,
  não normalizar num relógio único. **Domínio A** (parede LOCAL, `DateTime.Now`): `ev.Ts` do `Client.txt`
  → recência (`CharacterTracker._seenAt`/`DetectedCharacter.Ts`/`Known()`, `GameState._pendingSince`).
  **Domínio B** (`DateTime.UtcNow`): `GameState._unconfirmedSinceUtc` / `observedAtUtc` de
  `NoteApiCurrent` / `PoeAccount.ApiCurrentAt` — o gate de frescor do BUG-0002, que só compara UTC contra
  UTC. Campos do domínio B carregam o sufixo `Utc` no nome. `Current` continua last-writer-wins pela
  ordem do `_lock`, **não** por `Ts` — não introduzir um guard `max(Ts)` (faria o log, sinal mais preciso,
  perder sistematicamente pro poll quando o arquivo atrasa o flush). O comentário-INVARIANTE está
  espelhado em `GameState.cs` (junto aos campos do domínio B) e `CharacterTracker.cs` (junto a
  `_seenAt`) — qualquer novo campo de tempo deve nascer sabendo em qual domínio vive.

---

## 2. Testes (`tests/PoeCompanion.Tests/`)

- **xUnit 2.9.3 puro.** `Microsoft.NET.Test.Sdk 17.14.1` + `coverlet.collector`. **Sem FluentAssertions, sem Moq/
  NSubstitute** — asserções são `Assert.*` (`Assert.Equal`, `Assert.Contains`, `Assert.Single`, `Assert.True(cond, msg)`).
  Não introduzir libs de teste novas.
- `<Using Include="Xunit" />` é global — arquivos de teste **não** escrevem `using Xunit;`.
- **Só `[Fact]`** nos testes atuais (nenhum `[Theory]`/`[InlineData]` em uso — só adicione se realmente couber).
- **Nome**: `Metodo_Cenario_Esperado` em PascalCase com underscores
  (`MostRecentLevelUp_IsTheCurrentCharacter`, `Death_OfUnknownName_IsIgnored`).
- **Arrange**: helpers estáticos locais de fábrica (`Lvl(...)`, `Area(...)`, `LevelUp(...)`, `New()`) que constroem
  `LogEvent`/`GameState` em memória.
- **Testes que tocam disco**: implementam `IDisposable`, criam temp-dir em `Path.GetTempPath() + Guid`,
  `File.WriteAllText`, e limpam no `Dispose()`. JSON de fixture com raw string literals (`"""..."""`).
- **Serialização da suíte**: `[assembly: CollectionBehavior(DisableTestParallelization = true)]`
  (`LogParserI18nTests.cs:5`) — a suíte roda **serial** porque `LogParser` guarda **locale global** via `Configure()`.
  Teste que muda locale **reseta em `finally`** com `LogParser.Configure(null)`. Não há `[Collection]`/`IClassFixture`.
- Comando: `dotnet test "tests/PoeCompanion.Tests/PoeCompanion.Tests.csproj"`.
- Comentários de teste em pt-BR (raciocínio de domínio).

---

## 3. Renderer / front (`app/`)

- **Sem framework, sem bundler, sem lint/test.** `renderer.js` é **script plano** (`'use strict';`, ~148 funções
  top-level, estado em globais top-level, termina chamando `init();`). Estilo/markup convivem em `index.html`.
- **Editar sempre por Grep → Edit cirúrgico.** Nunca reescrever `renderer.js`/`index.html` inteiros.
- **Consumo de WS**: `switch (m.type)` em `renderer.js:294` (dentro de `handle(raw)`). Cada `case` chama um handler
  **`render<Coisa>(m)`** (alguns `on*`/`handle*`/`story*`). Novo `type` → novo `case` + novo `render*`.
- **Estado** vive em globais mutáveis (`ws`, `characters`, `currentTurn`, `TC` = cache do tag-catalog que gateia
  tooltips de gema, buffers de story-stream…). Geometria persistida em `localStorage`. Sem store/classe.
- **Saída de LLM** é renderizada por `renderMd(raw)` — markdown seguro que **escapa HTML antes**. Não injetar HTML cru.
- **Comentários em pt-BR**, densidade parecida com o entorno.

### Paginação por medição real (Tomo, FEAT-0002)
- Views que precisam paginar conteúdo variável (não scroll infinito) constroem os blocos como
  **HTML-string** (`story<Coisa>Html(...)` retornando `` `<div>...</div>` ``, não `document.createElement`)
  e medem numa `.page.measure` — um elemento off-tela (`position:absolute; visibility:hidden`) onde os
  blocos são empilhados um a um (`insertAdjacentHTML`) até `scrollHeight` estourar a altura útil; aí a
  página fecha. Todo texto que entra em HTML-string **tem que passar por `escapeHtml`/`renderMd` antes**
  — texto vivo (ainda em streaming) é escapado como texto puro; só vira markdown (`renderMd`, que já
  escapa) depois que a passagem termina. Nunca interpolar texto de LLM/jogo direto na template string.
- **Streaming nunca repagina por token.** Repaginação durante um stream ao vivo é **coalescida por
  `requestAnimationFrame`** (um `storyScheduleRepaginate()`-like: se já há um rAF pendente, não agenda
  outro) e **só remede a cauda** — os blocos/spreads já paginados antes do bloco "vivo" (em edição) são
  preservados, não remedidos do zero. Resize do container que abriga a paginação usa `ResizeObserver`
  com **debounce** (~140ms) chamando a mesma rotina de repaginação com preservação de âncora (a página
  em que o leitor estava), não reabre sempre na primeira página.
- Cuidado ao reconstruir uma view a partir de uma mensagem "history" (ex.: `story-history`) enquanto um
  stream ao vivo está em andamento: se a reconstrução zera o buffer/índice da passagem viva
  incondicionalmente, reabrir a janela nesse meio-tempo trunca o que já havia sido transmitido (a fonte
  de verdade no servidor não é afetada, só a exibição local fica incompleta até o próximo refresh
  completo). Rotinas de "history"/reset devem preservar ou re-sincronizar o estado de streaming em
  andamento, não descartá-lo.

### Estados de interação da janela overlay (BUG-0004)
- O HUD tem **três estados**, não dois: `fechado` (painéis escondidos, pass-through, não-focável),
  `aberto-interativo` (painéis visíveis, captura mouse/teclado) e `aberto-inerte` (painéis **visíveis**
  mas pass-through/não-focável — o jogo continua recebendo clique/WASD). A fonte de verdade dos dois
  flags (`hudOn`/`hudInert`) mora em `app/main.js`; o renderer é sincronizado via IPC `set-hud` com
  **2 argumentos** (`on`, `inert`) — `preload.js:onSetHud` repassa ambos, `renderer.js:setHud(on, inert)`
  aplica a classe `hud-inert` no `<body>`.
- **`setInteractive(on)`** (`app/main.js`) é o **único** ponto que chama
  `setIgnoreMouseEvents`/`setFocusable`/`focus`/`blur` do `BrowserWindow` do overlay — não espalhar essas
  chamadas em outros lugares. **Nunca usar `setIgnoreMouseEvents(ignore, { forward: true })`** (causava
  flicker de cursor) e **nunca reintroduzir "owned window" (`SetWindowLongPtr GWLP_HWNDPARENT`)** — quebra
  o WASD (tecla segurada) do jogo.
- Reavaliar o eixo interativo/inerte de um HUD **já aberto** é `setHudInert(inert)`, chamado quando a
  janela perde o foco (`win.on('blur')`, jogo reativado) e por `applyOverlayVisibility` (heurística de
  foreground) tanto ao reaparecer quanto antes de esconder — **nunca** volta interativo por conta própria,
  só o F6 re-arma. **Reentrância**: `setHudInert` marca `hudInert = true` **antes** de chamar
  `setInteractive(false)`, pra que o `blur` que o próprio `setInteractive(false)` dispara (via
  `win.blur()`) já veja o estado inerte e retorne cedo (`if (... || hudInert) return;`) em vez de
  re-entrar num loop.
- `renderer.js:reevalIgnore()` decide o click-through **por estado do HUD** (`hud-off` OU `hud-inert`),
  não por posição do cursor — não reintroduzir a checagem por-pixel via `mousemove`
  (`pointerOnChrome`/`updateIgnore`, removida no BUG-0004).

### IPC (main ↔ renderer)
- O renderer **nunca** toca Node direto — tudo por `window.companion` exposto em `app/preload.js`
  (`contextBridge.exposeInMainWorld('companion', {...})`).
- Três formas: `ipcRenderer.invoke(...)` (request/response), `ipcRenderer.send(...)` (fire-and-forget),
  `ipcRenderer.on(...)` (push main→renderer).
- **Adicionar um canal IPC = 3 edições**: (1) método no objeto `companion` em `preload.js`; (2) `ipcMain.handle`/
  `ipcMain.on` correspondente em `app/main.js` (bloco ~`:490-535`); (3) chamada `window.companion.<nome>()` no
  `renderer.js`. Obs.: o dado de jogo em si vem pelo **WebSocket**, não por IPC.
- O serviço C# é spawnado por `main.js:37-73`: varre `service/bin/Debug` atrás de `PoeCompanion.Service.dll`
  (porque o TFM real é `net10.0-windows...`), passa config via env `Companion__*` (double-underscore = binding .NET).
- `app/package.json`: único script é `start: electron .`; única devDep é `electron`.

---

## 4. Contrato WebSocket (a superfície de drift nº1)

- **Envelope**: `JsonSerializer` com `new JsonSerializerOptions(JsonSerializerDefaults.Web)`
  (`CompanionSocket.cs:49`) → **camelCase**, case-insensitive na leitura. Envio por
  `SendAsync(socket, payload, gate, ct)` (`CompanionSocket.cs:707`), sempre pela `SemaphoreSlim` do socket.
- **Toda mensagem é um objeto anônimo com `type` como 1º campo**: `new { type = "state", ... }`,
  `new { type = "map-ocr", text, lines, ts }`. Push server→cliente reusa `NarrationHub.PublishAsync(payload, ct)`.
- **Catálogo autoritativo do protocolo**: XML-doc em `CompanionSocket.cs:11-46` (server) e o `switch (m.type)` em
  `renderer.js:294` (cliente). Qualquer mudança de `type`/shape toca **os dois**.
- **Char é sempre auto-detectado; o campo `character` no payload do cliente é opcional em quase todo
  handler** (`equipped`, `passives`, `skills`, `tag-synergy`, `tag-catalog`, `saga-timeline`,
  `assist-history`, `assist-forget`, `story-history`, `story-onboard`, `assist`). Padrão idêntico em
  cada um: `var ch = !string.IsNullOrWhiteSpace(character) ? character : state.CurrentCharacter()?.Name;`
  (`CompanionSocket.cs`). A UI **não envia mais** `character` (não há seletor manual — ver Invariantes
  no `CLAUDE.md`); o parâmetro sobrevive só como override server-side, hoje sem consumidor no cliente.
  `assist-status` é quem expõe o char efetivo pro chip da UI: `character: {name, cls}` (objeto, não
  string) — os demais ecoam `character` como string simples no retorno.
- **~42 `type` consumidos pelo cliente**, por grupo:
  - **Assist (render rico)**: `assist-blocks` (envelope com blocos: `verdict`/`prose`/`note`/`swap`/`item`/`table`),
    `assist-status`, `assist-history`, `assist-forgotten`, `equipped`, `skills`, `passives`, `filter-saved`,
    `tag-synergy`, `gem-desc`.
  - **Tag catalog (tooltips de gema)**: `tag-catalog` (popula `TC`), `tag-synergy`.
  - **Story / crônica**: `saga-recap`, `saga-map`, `story-history`, `story-new-character`,
    `story-start`/`story-chunk`/`story-done`.
  - **Stats / networth / scars / usage**: `stats`, `networth`, `usage`, `scars`.
  - **"Agora" / mundo & lore**: `context`, `state`, `timeline`, `char-detected`, `area-guide`, `map-ocr`.
    `timeline` inclui `uncertain` (bool) por entrada desde o BUG-0003 — campo **aditivo**, não exigiu
    novo `case` no renderer (ele ignora chaves desconhecidas); `false`/ausente = atribuição normal, `true`
    = drenado pela salvaguarda de quarentena (ver Invariantes §1). A UI ainda não lê o campo.
  - **Trade**: `trade-currencies`, `trade-listings`, `trade-latest`.
  - **Streaming/controle (compartilhado)**: `status`, `start`, `chunk`, `done`, `error`.

---

## 5. Integração Open Design (definição de UX/spec)

- Projeto OD espelho: **"Explorando projeto POE2 overlay PoB"** (`id 9ddbb642-4744-4bb5-a2b5-61e7bfd1a4a3`),
  linkado a este repo. Contém mockups (`overlay-poe-redesign.html`, `assist.html`, crônica…) e specs
  (`backend-spec.md`, `assist-render-contract.md`, `tags-explorer-plan.md`) alinhados aos contratos reais.
- Fontes tipográficas do jogo (Fontin) e assets (`crest.png`, `stone.png`) vivem lá — reusar, não inventar.
- O `ux-designer` desenha no OD; o `renderer-dev` implementa no Electron. O OD precisa estar rodando; se as tools
  MCP não carregarem por ToolSearch, o servidor está desconectado (reconectar via `/mcp`).

---

## 6. Backlog de tasks/bugs (`backlog/`)

Fila **arquivo-por-item** — a fonte de verdade são os arquivos; `_index.md` é **gerado** por `scripts/backlog.mjs`
(nunca editar à mão). Substitui o antigo `BACKLOG.md` (que apodrecia por ser arquivo único editado à mão).

- **Estrutura**: `backlog/<ID>-<slug>.md` (itens), `backlog/inbox/CAP-*.md` (capturas cruas de playtest/`/bug`),
  `backlog/_index.md` (gerado), `backlog/_archive.md` (histórico done), `backlog/README.md` (schema).
- **Schema (frontmatter)**: `id` (`BUG-`/`FEAT-`/`CHORE-` + nº monotônico), `type`, `status`
  (`inbox`|`groomed`|`in-progress`|`done`|`wontfix`), `area`, `pillar` (1 dos 6 de `direcao.md`), `severity`,
  `created`, `closed`, `source` (`playtest`|`ideia`|`regressao`). Corpo = contexto/repro + critério de aceite.
- **Ciclo (anti-apodrecimento)**: `inbox` → PO grooma → `groomed` → esteira → `in-progress` → **gate
  `verify-regression` verde + SHA** → reviewer marca `done` (`closed` preenchido). Item **só é `done` com prova**.
- **Comandos**: `node scripts/backlog.mjs new <bug|feature|chore> "<título>"` cria; `... index` regenera.
  No Claude Code: `/bug` e `/task`. O PO é o dono do grooming; o reviewer é quem fecha.
- O gerador ignora arquivos sem frontmatter/`id` e os que começam com `_`, então `README.md`/`_archive.md`/
  `_index.md` não entram na contagem.
- **Captura por hotkey no overlay** (`CommandOrControl+Shift+B`, configurável via `CONFIG.bugHotkey` em
  `app/config.json`): registrada em `registerShortcuts()` (`app/main.js`) — herda o gate de foco, não é
  registrada no `whenReady`. O main empurra `bug-capture-open` (push IPC, main→renderer); o renderer monta um
  campo de anotação de 1 linha e, no Enter, monta o payload `{ note, char, area, toggles, recentWs }` — o
  renderer **nunca toca `fs`**. `recentWs` vem de um ring buffer local (`wsRing`, cap fixo `WS_RING_CAP=25`,
  raw truncado a 300 chars) alimentado em todo `ws.onmessage`. O payload vai por `invoke('backlog-capture', ...)`;
  o **main é autoritativo do timestamp/id** (`CAP-AAAAMMDD-HHMMSS`) — nada do payload do renderer entra no nome
  do arquivo — e grava em `backlog/inbox/` (`path.join(__dirname, '..', 'backlog', 'inbox')`, repo root).
  Sem novo `type` de WS: é IPC puro, nenhum `case` novo no `switch(m.type)`.
