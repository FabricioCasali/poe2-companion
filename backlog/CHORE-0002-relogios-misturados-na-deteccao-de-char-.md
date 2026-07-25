---
id: CHORE-0002
type: chore
status: done
area: service
pillar: deteccao-char
severity: low
created: 2026-07-25
closed: 2026-07-25
source: revisao-deteccao-char
---

# Relogios misturados na deteccao de char (ev.Ts do log vs DateTime.Now da API)

## Contexto / repro
Sinais do log usam o timestamp da linha (`ev.Ts` em `CharacterTracker.Feed`); `NoteApiCurrent` e `RestoreLast` usam `DateTime.Now`. Como "quem vale é o último sinal", uma corrida entre um evento de log atrasado (tail do replay, clock skew) e um poll da API pode inverter a ordem real dos sinais. Baixo impacto prático; fonte de não-determinismo na disputa entre fontes. Avaliar normalizar (ex.: tudo em relógio de parede do serviço, ou carimbar a fonte no `DetectedCharacter`).

## Decisão registrada
**Aceitar e documentar** (não normalizar os dois relógios num só). `Current` continua last-writer-wins
pela ordem do `_lock` de `GameState`, não por `Ts` — introduzir um guard `max(Ts)` faria o sinal de log
(mais preciso: level-up/morte são inequívocos) perder sistematicamente pro poll da API quando o log
está com timestamp mais antigo (delay de flush do arquivo). Em vez de unificar, a invariante dos **dois
domínios de relógio que nunca se comparam entre si** foi nomeada e documentada nos três pontos onde o
risco de misturar é real:
- **Domínio A** (relógio de parede LOCAL, `DateTime.Now`): `ev.Ts` do `Client.txt`, alimenta recência —
  `CharacterTracker._seenAt`/`DetectedCharacter.Ts`/`Known()`, e `GameState._pendingSince` (idade da
  quarentena pro backstop de 3 min).
- **Domínio B** (`DateTime.UtcNow`): `GameState._unconfirmedSinceUtc` (quando a quarentena ligou) e
  `observedAtUtc` de `NoteApiCurrent`/`PoeAccount.ApiCurrentAt` — o gate de frescor do BUG-0002, que só
  compara UTC contra UTC.
- Comentário-INVARIANTE espelhado em `GameState.cs` (junto aos campos do domínio B) e em
  `CharacterTracker.cs` (junto a `_seenAt`), para qualquer novo campo de tempo já nascer sabendo em qual
  domínio vive e não comparar os dois entre si por engano.

Nenhuma reordenação de sinais foi introduzida — o comportamento de "quem vale é o último sinal" (por
ordem do lock) permanece; só ficou explícito por quê isso é seguro e onde NÃO misturar os relógios.

## Critério de aceite
- [x] Decisão registrada (normalizar ou aceitar documentado) — aceitar, documentado acima + nos comentários-INVARIANTE de `GameState.cs`/`CharacterTracker.cs`
- [x] Se normalizar: testes de ordenação entre fontes — N/A (decisão foi aceitar, não normalizar); a suíte de quarentena/gate de frescor (`GameStateCharacterTests.cs`) já cobre a disputa log-vs-API dentro do domínio B

## Status
Implementado (documentação/invariante) + suíte verde (95/95), aguardando commit/SHA — reviewer não
fecha (`done`) sem o gate `verify-regression` verde e o SHA do commit que entrega.

## Fechamento
Entregue no commit `b3362d3` (gate verify-regression PASS, suite 95/95 verde). Fechado pelo reviewer em 2026-07-25.

