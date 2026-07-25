---
id: BUG-0003
type: bug
status: done
area: service
pillar: deteccao-char
severity: med
created: 2026-07-25
closed: 2026-07-25
source: revisao-deteccao-char
---

# Char maxado (sem delta de XP) e invisivel pra deteccao via API - salvaguarda drena pro char anterior

## Contexto / repro
A detecção por API é por delta de XP entre fetches (`PoeAccount.cs:342-360`). Um char nível 100 (ou com XP parado) nunca gera delta → a API nunca o aponta como ativo. Se ele também não morre nem upa, trocar PRA ele nunca reconfirma a identidade: a quarentena segura até estourar o cap (200 eventos / 3 min) e a salvaguarda (`GameState.cs:62-72`) drena pro `Current` **anterior** — contaminação silenciosa da crônica/stats/cicatrizes, só com warning no log.

Ideias a avaliar (arquiteto): usar a própria salvaguarda pra marcar os eventos drenados como "atribuição incerta"; ou heurística complementar (ex.: se a API lista os chars e NENHUM ganhou XP durante a quarentena, o char ativo provavelmente é um sem-delta — cruzar com morte/área); ou aceitar e sinalizar na UI.

## Decisão de produto adotada
**Palpite-marcado** (a 1ª ideia do contexto), sem heurística complementar: quando a salvaguarda estoura
(cap de 200 eventos OU 3 min sem reconfirmar), os eventos em quarentena drenam pro `Current` anterior
como faziam antes, mas agora carimbados `ChronicleEntry.Uncertain = true`. Trade-off explícito: os
eventos do char não-detectável (maxado/sem delta) aparecem **sob o char anterior**, marcados incertos —
não sob o char certo (isso exigiria a heurística complementar, não implementada). Consequências:
- **Sem cicatriz**: uma morte com atribuição incerta não forja cicatriz permanente (não gravamos uma
  memória falsa e irreversível no char errado) — `GameState.Apply(ev, uncertain: true)` pula o bloco de
  `scars.OnDeath`.
- **Sem narração**: `NarrationEngine.Enqueue` retorna cedo pra `ev.Entry.Uncertain` — o palpite não vira
  prosa canônica. A cauda incerta fica muda até a próxima reconfirmação real.
- **Playtime é creditado mesmo incerto** (`stats.RecordActivity` roda sempre): quem jogou gastou o
  tempo; só o "quem exatamente" pode escorregar.
- **Cronologia** recebe o campo aditivo `uncertain` (via `timeline`/WS) para eventualmente sinalizar na
  UI (não implementado neste corte — a UI ainda não lê o campo).

Não fechado: nenhuma UI consome `uncertain` ainda (fica pra um item de renderer separado, se o produto
quiser sinalizar visualmente). O comportamento do serviço já não é mais contaminação silenciosa.

## Critério de aceite
- [x] Definição de comportamento pro caso "troca pra char sem delta de XP" (não pode ser contaminação silenciosa) — decisão acima
- [x] Teste xUnit do cenário — `GameStateCharacterTests.cs`: `MaxedSwitch_SafeguardDrain_MarksUncertain`,
      `MaxedSwitch_SafeguardDrain_DoesNotForgeScar`, `ReconfirmedDrain_IsNotUncertain`,
      `Death_DuringQuarantine_ReconfirmsKnownMaxedChar` (+ suíte completa 95/95 verde)

## Status
Implementado + testado (build 0 erros, `dotnet test` 95/95 verde), aguardando commit/SHA — reviewer não
fecha (`done`) sem o gate `verify-regression` verde e o SHA do commit que entrega.

## Fechamento
Entregue no commit `b3362d3` (gate verify-regression PASS, suite 95/95 verde). Fechado pelo reviewer em 2026-07-25.

