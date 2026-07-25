---
id: BUG-0001
type: chore
status: done
area: renderer
pillar: self-story
severity: med
created: 2026-07-25
closed: 2026-07-25
source: playtest
---

# Remover a troca manual de personagem da UI (auto-only)

## Decisão (crivo do Fabricio, 2026-07-25)
Escopo invertido. Não consertar o pin manual: **remover a troca manual de char da UI por completo.**
"Só gera confusão; quem quiser ver outro char, loga nele." O app segue **sempre** o char detectado
automaticamente (fonte server-side via Client.txt). O design de pin do solution-architect foi
**descartado — não implementar.** Vira chore de simplificação (remove código + simplifica contrato),
não bug de correção.

## Escopo
Remover a combo e todo o conceito de "char selecionado manualmente"; deixar o fluxo **auto-only**
coerente. Pontos de remoção/ajuste:
- **`index.html`** (~662-667): remover `#char-combo`, `#char-new`, `strip-char-label`. A strip passa a
  exibir o char detectado como **texto só-leitura** (alinhar com o novo desenho do CHORE-0001).
- **`renderer.js`**: remover `applyChar()` (~2108), o listener `charCombo.addEventListener('change')`
  (~2126), `commitNewChar`/`charNew` (~2117-2141), `populateCharCombo` (~1575) e a chamada em ~306,
  o desvio de foco em ~2202.
- **Cuidado — acoplamento profundo:** `savedChar()` (lê `localStorage.assistChar`, def. em ~1556) é
  usado como parâmetro `character` em **~15 pontos** (`assist` 962/1122, `saga-timeline` 891, `equipped`
  1780, `tag-synergy` 2013/2017, `assist-forget` 2083, `chronicleExport` 1235, etc.) e o handler `state`
  (303-305) e `char-detected` (329-332) **escrevem/leem** `assistChar`. Remover a combo **não** é só
  apagar o `<select>`: cada call-site precisa passar a usar o **char detectado** (`m.current` /
  `char-detected`) em vez de `assistChar`. Definir se `assistChar` é eliminado de vez ou vira só um
  cache do detectado (o Arquiteto decide o mínimo que mantém o fluxo coerente e não quebra Assist/Story).
- **Serviço** — decisão anotada pro arquiteto/service-dev: o `case "set-character"` já é **no-op**
  (`CompanionSocket.cs:400-403`). Como o renderer deixa de enviá-lo, pode **sair do contrato** (limpar
  doc + case) ou **ficar como compat** (no-op silencioso). Preferência do PO: remover para não deixar
  contrato morto, salvo motivo de compat que o arquiteto identifique.

Fora de escopo: qualquer forma de pin/override manual; mudança na detecção server-side.

## Critério de aceite
- [ ] Sem combo/campo de troca de char na strip; char detectado aparece como texto só-leitura.
- [ ] App opera 100% no char detectado; trocar de char = logar no char dentro do jogo (detecção ao vivo).
- [ ] Assist, Story/Saga, Stats, equipped, tags, chronicle export e forget continuam funcionando,
      todos mirando o char detectado (nenhum call-site órfão apontando pra `assistChar` inexistente).
- [ ] `char-detected` ao vivo continua atualizando o app para o novo char logado.
- [ ] `set-character` resolvido: removido do contrato **ou** documentado como no-op de compat
      (contrato WS sincronizado nos dois lados; sem `type` morto pendurado).
- [ ] Nada de `localStorage.assistChar` sobrando como seletor manual (só como cache do detectado, se
      o arquiteto optar por manter).
- [ ] Build + `dotnet test` verdes; app sobe e a strip renderiza sem regressão.

## Esteira sugerida
`solution-architect (delta enxuto: mapear os ~15 call-sites de savedChar → detectado + decidir destino
do assistChar/set-character) → renderer-dev (remoção no index.html/renderer.js) → service-dev (limpar/
manter set-character) → reviewer`. Sem ux-designer dedicado aqui (o desenho da strip só-leitura vive no
CHORE-0001). Sem tester dedicado se o serviço só perder o case no-op; **com** tester se o arquiteto
mexer em algo testável do lado C#.

## Revisão (2026-07-25, reviewer)
Implementado (working tree, **não commitado**). Conferido linha a linha contra o escopo:
- `renderer.js`: `savedChar`/`populateCharCombo`/`applyChar`/`commitNewChar`/`getManualChars`/
  `addManualChar`/`charLabelText` e os listeners de `charCombo`/`charNew` **removidos por completo**
  (grep confirma zero ocorrências no código; só sobra menção no texto deste backlog). `char-detected`
  e `state` agora setam `hudChar` direto e chamam `refreshCharPanels()`. `chronicleExport` passa
  `hudChar` (única exceção documentada, correta). O chip do Assist (`renderAssistStatus`) lê
  `m.character?.name`/`m.character.cls`, batendo com o objeto que o servidor manda.
- `CompanionSocket.cs`: `case "set-character"` e a linha correspondente do XML-doc do protocolo
  **removidos juntos** (o case já era no-op documentado como "compat com clientes antigos" — remoção
  é segura, sem regressão funcional).
- **Confirmado**: todos os handlers que o renderer chama sem `character` (`saga-timeline`, `assist`,
  `equipped`, `skills`, `passives`, `tag-synergy`, `tag-catalog`, `assist-history`, `assist-forget`,
  `story-history`, `story-onboard`) têm o fallback `state.CurrentCharacter()?.Name` quando o payload
  não traz o campo — inclusive `assist` via `StreamAssistAsync` (`detected = state.CurrentCharacter()`).
  `assist-status` emite `character: {name, cls}` como esperado. Documentei esse padrão em
  `CONVENTIONS.md` §4 (novo bullet) e a regra crítica em `CLAUDE.md` (invariante "auto-only").

**Achado (severidade baixa) — dado morto, não bug**: `KnownCharsAsync` (`CompanionSocket.cs:694`)
continua sendo chamado nos casos `state` e `assist-status` e o array `known` continua no payload de
ambos, mas **nenhum lugar do renderer lê mais `m.known`** (grep: zero ocorrências). Atenção:
`KnownCharsAsync` tem um efeito colateral que **precisa continuar** — `state.NoteApiCurrent(...)`
alimenta a autodetecção via API — então a função em si não pode sumir. Sugestão pro `service-dev`:
ou parar de enviar o campo `known` no JSON (mantendo a chamada pelo efeito colateral), ou confirmar
que ele serve a um consumidor futuro documentado. Não bloqueia o gate; é limpeza opcional.

**Achado (comentário desatualizado, cosmético)**: `CompanionSocket.cs:566` — comentário
"Effective character: the dropdown override wins" ainda fala de "dropdown", que não existe mais na
UI. Ajustar a próxima vez que alguém mexer ali perto (não vale um commit dedicado).

**Gate**: `dotnet build "service/PoeCompanion.Service.csproj"` → 0 erros; `dotnet test
"tests/PoeCompanion.Tests/PoeCompanion.Tests.csproj"` → 89/89 verdes (rodado nesta revisão). Falta
`verify-regression` completo (app sobe, `/health` 200, checagem de drift automatizada) e o commit
(SHA) antes de fechar como `done` — **não commitei nada**, decisão do Fabricio.

## Fechamento
Entregue no commit `b3362d3` (gate verify-regression PASS, suite 95/95 verde). Fechado pelo reviewer em 2026-07-25.

