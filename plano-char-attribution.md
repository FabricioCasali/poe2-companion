# Plano — Fim da contaminação de história entre chars

## Problema
A crônica/história de um personagem às vezes recebe eventos de OUTRO char. Causa: quando o
jogador **troca de char sem subir de nível**, `CharacterTracker.Current` fica preso no char antigo
até o poll da API (5 min) detectar a troca por ganho de XP. Nessa janela, os eventos (área, morte)
são atribuídos ao char errado.

## Fatos apurados (não mudar sem reconferir)
- **Não existe sinal de logout no Client.txt.** Não há linha de "character select"; ir pro menu
  não gera área. "X has left the area" é membro de party; "Abandon" é nome de área/ruído.
- **A API GGG NÃO tem campo de "char atual".** `PoeAccount.ApiCurrent` (linha ~286) INFERE o char
  ativo por **quem ganhou XP entre dois fetches** — precisa de 2 polls (~10 min) E ganho de XP.
- **XP/hora:** `BuildPollService` usa `PeriodicTimer(FromMinutes(BuildPollMinutes=5))`. O valor só
  muda a cada ~5 min (2+ amostras pra sair do "—"). Renderer re-pede `stats` a cada 45s (só releitura).
- **Sinais de "quem sou" hoje:** `level_up` (instantâneo, só o próprio char loga), `death` de char
  já conhecido, e `NoteApiCurrent` (XP-delta da API, autoritativo mas lento).
- **Ponto de atribuição:** `GameState.Feed` (linha ~40): `current = tracker.Current;` →
  `chronicle.Feed(ev, current?.Name)` e `new ChronicleEvent(entry, current)` → observers (narração).

## Estratégia: XP-gain = char logado + gate por confirmação
Insight do usuário: **quem está ganhando XP é o char logado.** Combinar com level-up e segurar
eventos enquanto o char não estiver confirmado.

Propriedade que torna o desenho seguro: **marcar "não confirmado" por engano é grátis** — os
eventos ficam num buffer e, ao reconfirmar o MESMO char (level-up ou XP), drenam pra ele. Então a
detecção de fronteira pode ser leniente (sem falso-negativo custoso).

## Status: IMPLEMENTADO (build limpo, 89 testes verdes, 6 novos)

## Implementação (3 partes)

### 1. `CharacterTracker.cs` — estado de confirmação
- Novo `bool Confirmed { get; private set; } = true;` — **nasce true** (refinamento vs. rascunho): a
  quarentena é opt-in explícito, só `MarkUnconfirmed()` a liga. Assim o replay do boot (que nunca
  marca troca suspeita) processa tudo na hora, idêntico ao comportamento sem a feature — sem risco de
  bufferizar os eventos anteriores ao 1º level-up do replay.
- `level_up` e `death` de char conhecido → `Confirmed = true`.
- `NoteApiCurrent` (ganho de XP) → `Confirmed = true`.
- `RestoreLast()` → `Confirmed = true` (redundante com o default, mas explícito no boot).
- Novo `MarkUnconfirmed()` → `Confirmed = false` (chamado na fronteira de relog).

### 2. `GameState.cs` — buffer + drain
- Campo `List<LogEvent> _pending`.
- Em `Feed(ev)` (sob o lock atual):
  - Alimenta o tracker (`tracker.Feed(ev)`), que pode confirmar via level_up/death.
  - Se `!tracker.Confirmed`: `_pending.Add(ev)` e **retorna** (não escreve na crônica).
  - Se confirmado e há `_pending`: drena em ordem (FIFO) via o caminho normal (`chronicle.Feed` +
    notify) ANTES de processar o evento atual — todos com o char agora confirmado.
- Novo `MarkSwitchSuspected()`: chama `tracker.MarkUnconfirmed()` (passa a bufferizar).
- `NoteApiCurrent` (já roteado pelo GameState) deve **drenar** `_pending` após confirmar.
- **Salvaguarda contra buffer infinito** (char maxado que não sobe XP nem level): timeout/cap — se
  `_pending` passar de N eventos OU do mais antigo ter > ~3 min, drena pro `Current` atual (melhor
  palpite) pra não perder eventos. Logar quando isso acontecer.

### 3. `LogWatcherService.cs` — detecção de fronteira (só no caminho AO VIVO)
- Rastrear o timestamp do último evento processado no callback ao vivo.
- Ao chegar um evento (área/`instance`) com **vão desde o último > ~45s** → você provavelmente
  esteve no character select/afk → `state.MarkSwitchSuspected()`.
- **NÃO** aplicar no replay do boot (`LogWatcher.Replay`) — replay reconstrói histórico e não deve
  bufferizar (segue confirmando por level-up normalmente).
- ~~(Opcional, nice-to-have) disparar um poll imediato da API no relog pra encurtar a espera de
  confirmação por XP.~~ **VERIFICADO — baixo valor, ver "Achado sobre o poll imediato" abaixo.** O
  trigger manual existe (`ReturnToTownSignal.Nudge`), mas o caminho on-demand não faz detecção de
  char, e a detecção por XP precisa de 2 amostras com ganho entre elas — um poll logo após o relog
  só grava baseline, não confirma. Confirmação confiável fica por conta do level-up (instantâneo) e
  da salvaguarda de timeout.

## Verificação
- Trocar de char SEM subir de nível → durante a janela incerta, nada é escrito na crônica do char
  antigo; ao confirmar (level-up OU próximo poll de XP), os eventos entram no char CERTO.
- Ficar AFK > 45s e voltar no MESMO char → eventos bufferizam brevemente e drenam pro mesmo char
  (sem perda, sem contaminação).
- Boot com replay → crônica idêntica à de hoje (gate não atua no replay).
- Char maxado (sem level-up/XP) → salvaguarda de timeout drena pro Current (não trava a crônica).

## Notas / riscos
- Atribuição correta depende de o buffer preservar ORDEM (FIFO) e drenar sob o mesmo lock.
- A "frente/localização" do topo pode congelar durante a janela incerta (aceitável — é breve).
- Precisa de teste AO VIVO trocando de char (não dá pra reproduzir só com replay).

## Esboço de código (assinaturas reais)

### `CharacterTracker.cs`
Hoje `Current`, `Feed`, `RestoreLast`, `NoteApiCurrent` já existem. Acrescentar:

```csharp
/// <summary>O char atual está confirmado como o que está logado agora? Falso durante a janela
/// de relog, quando eventos devem bufferizar em vez de contaminar a crônica do char anterior.</summary>
public bool Confirmed { get; private set; }

/// <summary>Marca a fronteira de relog: o próximo bloco de eventos fica em quarentena até um
/// sinal de identidade (level-up, morte conhecida ou XP da API) reconfirmar quem é o char.</summary>
public void MarkUnconfirmed() => Confirmed = false;
```

Nos pontos que hoje setam `Current`, setar `Confirmed = true`:
- `Feed` caso `level_up` → confirma (só o próprio char loga).
- `Feed` caso `death` de nome ∈ `_knownMine` → confirma.
- `NoteApiCurrent` → confirma (autoritativo).
- `RestoreLast` → confirma (melhor palpite do boot; sem isso um char maxado nunca drenaria).

> Nota: `level_up` de um char **diferente** do `Current` também confirma — e ainda troca o
> `Current` para o novo nome. Isso é o comportamento certo: o buffer drena pro char que o
> level-up acabou de identificar (ver ordem de drain em `GameState.Feed`).

### `GameState.cs`
Campo novo ao lado de `_observers`:

```csharp
private readonly List<LogEvent> _pending = new();
private DateTime _pendingSince;        // Ts do evento mais antigo em quarentena (para o cap de tempo)
private const int PendingCap = 200;    // salvaguarda contra buffer infinito (char maxado)
private static readonly TimeSpan PendingMaxAge = TimeSpan.FromMinutes(3);
```

`Feed(ev)` reestruturado (tudo sob o `_lock` atual):
1. `tracker.Feed(ev)` (pode confirmar via level-up/morte).
2. Se `!tracker.Confirmed`: guarda o evento e sai **sem** tocar `gate`/`chronicle`/`scars`/observers.
   Marca `_pendingSince` se era o 1º da quarentena.
3. Se confirmado e `_pending` não vazio: **primeiro** drena o buffer em ordem (FIFO) pelo caminho
   normal (o mesmo corpo que hoje faz `gate.Feed` + `chronicle.Feed` + scars + notify), **depois**
   processa `ev`. Todos saem com `tracker.Current` já confirmado.
4. Salvaguarda: antes de bufferizar mais, se `_pending.Count >= PendingCap` **ou**
   `ev.Ts - _pendingSince > PendingMaxAge`, força um drain pro `Current` atual (melhor palpite) e
   loga um aviso — não perde eventos nem trava a crônica.

Para não duplicar o corpo de processamento, extrair um privado
`private (ChronicleEntry? entry, DetectedCharacter? who) Apply(LogEvent ev)` com o que hoje está
dentro do `lock` (linhas 46–67), chamado tanto no drain quanto no evento corrente. Os observers
continuam sendo notificados **fora** do lock, iterando a lista de `(entry, who)` acumulada.

Método novo, chamado pelo watcher ao vivo:

```csharp
/// <summary>Suspeita de troca de char (vão longo desde o último evento ao vivo): põe a atribuição
/// em quarentena até um sinal de identidade reconfirmar. Marcar por engano é grátis (drena depois).</summary>
public void MarkSwitchSuspected()
{
    lock (_lock) tracker.MarkUnconfirmed();
}
```

`NoteApiCurrent` já roteia pelo `GameState` (linha 129) e chama `tracker.NoteApiCurrent`, que agora
confirma — mas o drain do `_pending` acontece dentro do `_lock`. Então `NoteApiCurrent` precisa, após
confirmar, drenar o buffer explicitamente (não passa por `Feed`). Extrair um `DrainPending()` privado
reaproveitável e chamá-lo de dentro do `lock` em `NoteApiCurrent` e no passo 3 do `Feed`.

### `LogWatcherService.cs`
No callback ao vivo (linha 71–75), rastrear o Ts do último evento e detectar o vão:

```csharp
DateTime lastLiveTs = default;
await watcher.RunAsync(ev =>
{
    if (lastLiveTs != default && ev.Kind is "area" or "instance"
        && ev.Ts - lastLiveTs > TimeSpan.FromSeconds(45))
        state.MarkSwitchSuspected();     // vão longo → provável character select/afk
    lastLiveTs = ev.Ts;

    state.Feed(ev);
    if (ev.Kind == "area") PublishGuide(ev.GetString("code"), ct);
}, fromStart: false, ct: ct).ConfigureAwait(false);
```

O replay do boot (linha 42–46) chama `state.Feed` direto, **sem** essa detecção — correto: o replay
não deve bufferizar, e como `RestoreLast` roda **depois** dele já confirmando, a crônica reconstruída
sai idêntica à de hoje.

## Plano de testes (xUnit, ancorado no que já existe)
Base: `GameStateCharacterTests.New()` e o helper `Lvl(name, cls, lvl, time)` já dão o esqueleto.
Precisa de um helper de área — usar `LogParser.ParseLine` com uma linha de "entering area" (ver
`ChronicleTests`/`LogParserVoiceTests` para o formato exato do `instance`/`area`).

- **Quarentena e drain por level-up:** `MarkSwitchSuspected()` → alimenta 1 evento de área → a
  timeline do char antigo NÃO cresce → `Feed(Lvl("NovoChar", ...))` → a área bufferizada aparece na
  Cronologia do **NovoChar**, não do antigo.
- **Drain por XP da API:** mesmo cenário, mas confirma via `NoteApiCurrent("NovoChar", ...)` em vez de
  level-up → buffer drena pro NovoChar.
- **AFK no mesmo char (sem contaminação, sem perda):** `MarkSwitchSuspected()` → evento de área →
  `Feed(Lvl("MesmoChar", ...))` (o char já era o `Current`) → evento vai pro MesmoChar, ordem
  preservada.
- **Salvaguarda de cap:** com `Confirmed=false`, empurrar `PendingCap+1` eventos → o excedente drena
  pro `Current` atual (assert de que a crônica recebeu, não ficou presa).
- **Replay não bufferiza:** replay via `state.Feed` direto + `RestoreLastCharacter()` → snapshot da
  timeline idêntico ao baseline atual (teste de regressão — comparar com `ChronicleStoreTests`).
- **Ordem FIFO no drain:** bufferizar A, B, C → confirmar → asserir que entraram A, B, C nessa ordem.

## Achado sobre o poll imediato (verificado no código)
- **Trigger manual existe:** `ReturnToTownSignal` (`service/Narration/ReturnToTownSignal.cs`) é um
  `Channel<string>` com `.Nudge(char)` best-effort — o padrão pronto pra "peça um poll agora".
- **Mas o caminho on-demand não detecta char.** No `BuildPollService`, a detecção por XP
  (`account.ListAsync` → `ApiCurrent` → `state.NoteApiCurrent`) vive **só** no `RunPeriodicAsync`
  (timer, linhas 45–57). O consumidor do `ReturnToTownSignal` (`RunOnDemandAsync`) só chama
  `PollAsync` (build diff de um char específico). Um `Nudge` **não confirma o char** hoje.
- **E `ApiCurrent` exige 2 amostras com XP entre elas.** Em `PoeAccount` (linhas 261–287) o ativo é o
  maior **delta de XP** entre o `ListAsync` atual e o `_lastXp` anterior. Um poll logo após o relog só
  grava o baseline — sem delta, `ApiCurrent` fica `null` e nada confirma. A confirmação por XP só vem
  no **segundo** poll, depois de ganhar XP.
- **Conclusão:** poll imediato no relog **não encurta a confirmação de forma confiável** — só ajuda se
  já havia XP acumulado desde o último poll periódico, o que não é o caso de um char recém-logado. Os
  caminhos que funcionam continuam sendo o **level-up** (instantâneo → buffer drena na hora) e, para
  char maxado, a **salvaguarda de timeout**. Item 4 rebaixado (fora do escopo inicial).

## Ordem de implementação
1. `CharacterTracker`: `Confirmed` + `MarkUnconfirmed` (+ setar `Confirmed=true` nos 4 pontos). Testes
   unitários do tracker isolado (`CharacterTrackerTests`).
2. `GameState`: extrair `Apply`/`DrainPending`, adicionar `_pending` + gate no `Feed` +
   `MarkSwitchSuspected`. Testes de `GameStateCharacterTests`.
3. `LogWatcherService`: detecção de vão no callback ao vivo. Verificação AO VIVO (trocar de char sem
   subir de nível) — não coberta por teste automatizado.
4. ~~Trigger manual de poll da API no relog.~~ **Descartado no escopo inicial** (ver achado acima): o
   custo-benefício não fecha por causa da exigência de 2 amostras de XP.

## Decisões em aberto (confirmar antes de codar)
- **Limiar do vão (45s):** chute inicial. Character select + carregar zona costuma passar disso; um
  transição normal de mapa é bem menor. Ajustável — talvez logar o vão observado por um tempo pra
  calibrar.
- **`PendingMaxAge`/`PendingCap`:** 3 min / 200 eventos. O teto de tempo casa com o pior caso de
  "char maxado que só anda por mapas" — antes do próximo poll de XP (~5 min) confirmar. Como o poll
  imediato foi descartado, esse timeout é **o** backstop real; 3 min é o teto pra não perder eventos.
