---
id: BUG-0002
type: bug
status: done
area: service
pillar: deteccao-char
severity: high
created: 2026-07-25
closed: 2026-07-25
source: revisao-deteccao-char
---

# Quarentena de troca de char pode ser furada por ApiCurrent stale via requisicao de UI

## Contexto / repro
`KnownCharsAsync` (`service/Api/CompanionSocket.cs:701`), chamado a cada `state` e `assist-status` do overlay, tem efeito colateral: `state.NoteApiCurrent(account.ApiCurrent)`. O `ApiCurrent` (`PoeAccount.cs:367`) só muda quando um fetch novo vê ganho de XP, e o `ListAsync` tem cache de 120s — ou seja, pode estar **stale**.

Repro: relogar do char A pro char B → vão >45s + área liga a quarentena (`Confirmed=false`) → overlay pede `state` → `KnownCharsAsync` re-nota o char **A** (stale) → `NoteApiCurrent` seta `Confirmed=true` → a quarentena **drena os eventos do char B pro char A** (contaminação de crônica/stats/cicatrizes). A janela é real: o relog demora menos que o próximo fetch com delta de XP.

Direção de fix (a confirmar pelo arquiteto): não aceitar re-nota de `ApiCurrent` stale durante quarentena — ex.: `NoteApiCurrent` só reconfirma se o timestamp do fetch que originou o `ApiCurrent` for mais novo que o instante do `MarkUnconfirmed`, ou remover o efeito colateral do caminho de UI e deixar a reconfirmação por API exclusivamente com o `BuildPollService` (que já fura o cache no poll de troca suspeita).

## Critério de aceite
- [x] Durante quarentena, uma requisição `state`/`assist-status` com `ApiCurrent` stale NÃO reconfirma o char nem drena o buffer
- [x] Poll fresco da API (delta de XP novo) continua reconfirmando e drenando normalmente
- [x] Teste xUnit cobrindo o cenário do repro
- [x] Build + suite verdes

## Implementação (aguardando commit/SHA)
- `PoeAccount`: novo `ApiCurrentAt` (sticky, envelhece de propósito quando nenhum char ganha XP no fetch) ao
  lado do já existente `ApiCurrent`.
- `GameState`: `_unconfirmedSinceUtc` gravado em `MarkSwitchSuspected()`; `NoteApiCurrent(name, cls,
  observedAtUtc)` ganhou o gate — dentro da quarentena, `observedAtUtc` nulo ou <= início da quarentena
  faz early-return (não reconfirma, não drena).
- Callers atualizados: `CompanionSocket.cs:701` (`KnownCharsAsync`) e `BuildPollService.cs` passam
  `account.ApiCurrentAt`.
- Testes: `GameStateCharacterTests.cs` — `ApiReconfirm_StaleTimestamp_DoesNotDrainQuarantine` (repro exato
  do bug) e `ApiReconfirm_NullTimestamp_DuringQuarantine_DoesNotDrain`, mais 2 testes existentes ajustados
  pra nova assinatura. Suíte: **91/91 verde**. `dotnet build` sem erros.
- Sem mudança de contrato WS (o único ponto de contato com `CompanionSocket.cs` é a chamada interna a
  `NoteApiCurrent`, não um `type` novo/alterado).
- **Status**: gate `verify-regression` **PASS** (25/07 — build 0 erros/0 warnings, 91/91 testes, app sobe
  com health 200 e boot limpo, contrato WS sem drift). Aguardando apenas o commit/SHA para fechar como `done`.

## Fechamento
Entregue no commit `b3362d3` (gate verify-regression PASS, suite 95/95 verde). Fechado pelo reviewer em 2026-07-25.

