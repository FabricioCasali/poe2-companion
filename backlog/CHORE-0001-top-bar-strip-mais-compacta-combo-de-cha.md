---
id: CHORE-0001
type: chore
status: done
area: renderer
pillar: statistics
severity: med
created: 2026-07-25
closed: 2026-07-25
source: playtest
---

# Top bar (strip) mais compacta + combo de char no protótipo do OD

## Contexto / repro
A `.strip` (HUD sempre visível, topo do overlay — `app/renderer/index.html:72+`, marcação em
~660-666) é alta demais. Durante o jogo ela se sobrepõe ao nome das spells e à barra de vida dos
mobs — fere a premissa de overlay não-intrusivo. Fabricio quer reduzir a altura em **30-40%**.

**Atualização (crivo do Fabricio, 2026-07-25):** a troca manual de char foi **cortada** (ver
BUG-0001, agora "remover a troca manual"). Portanto a strip compacta **não leva combo** — o char
detectado vira **texto só-leitura** (rótulo + nome do char logado, sem `<select>` nem input de novo
char). O protótipo do OD está em **iteração** com essa direção e **aguarda novo crivo do Fabricio**
antes de codar o renderer.

Escopo só de view / chrome — **sem novo dado, sem tocar contrato WS.**

## Critério de aceite
- [ ] Altura efetiva da `.strip` reduzida em 30-40% vs. atual (medir antes/depois; padding, font-size
      de `strip-loc`/`strip-stat`, altura de `.char-combo`/`.char-new` ajustados juntos p/ não estourar).
- [ ] Legibilidade preservada: localização, net worth/stats e combo continuam legíveis sobre o jogo.
- [ ] Char detectado exibido como **texto só-leitura** na strip (sem combo/`<select>`, sem input de
      novo char) — sem quebra de layout/overflow na altura reduzida.
- [ ] Protótipo do OD (`overlay-poe-redesign.html`) atualizado: strip compacta **sem combo**, char como
      texto só-leitura, aprovado pelo Fabricio ANTES de codar o renderer.
- [ ] Coordenar com BUG-0001: a remoção da combo no `index.html` acontece lá; aqui é o desenho/altura.
- [ ] App sobe e a strip renderiza sem regressão visual nos demais elementos do header.

## Revisão (2026-07-25, reviewer)
Implementado (working tree, **não commitado**): `.strip`/`#context-strip` reestruturado em células
`.hud-cell` rotuladas (Área/XP-hora/Sessão/Mortes/Personagem), CSS da combo antiga removido
(`.char-combo`, `.char-new`, `.strip-char-label`), célula "Personagem" virou `#hud-char-name`
só-leitura + `#ctx-chars` mantido. Alinhado ao critério de aceite (sem combo, texto só-leitura).

**Achado (severidade média) — cleanup incompleto**: o layout antigo baseado em `.strip-label`/
`.strip-loc`/`.strip-chip`/`.strip-stat` (`app/renderer/index.html:80-87`) foi abandonado pelo novo
markup `.hud-cell`, mas essas 4 regras CSS **ficaram órfãs** (nenhum elemento no markup atual usa
essas classes — confirmado por grep). É exatamente o tipo de "CSS morto" que este item promete
limpar; falta remover essas ~8 linhas. Encaminhar a `renderer-dev`.

**Gate**: `dotnet build`/`dotnet test` verdes (89 testes) nesta sessão — mas isso cobre só o lado C#,
que este item nem toca. Falta rodar `verify-regression` completo (app sobe, health 200, inspeção
visual da altura reduzida) antes de fechar como `done`. Sem SHA ainda (nada commitado).

## Fechamento
Entregue no commit `b3362d3` (gate verify-regression PASS, suite 95/95 verde). Fechado pelo reviewer em 2026-07-25.

