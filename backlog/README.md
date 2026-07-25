# Backlog — como funciona

Fila de tarefas e bugs do PoE2 Companion. **A fonte de verdade são os arquivos deste diretório** — o `_index.md`
é gerado e nunca deve ser editado à mão. Isso impede o apodrecimento que o antigo `BACKLOG.md` sofria.

## Estrutura
- `backlog/<ID>-<slug>.md` — um item por arquivo (task/bug/chore).
- `backlog/inbox/CAP-*.md` — capturas cruas (playtest via hotkey do overlay, ou `/bug`), aguardando grooming do PO.
- `backlog/_index.md` — **gerado** (`node scripts/backlog.mjs index`): roll-up por status.
- `backlog/_archive.md` — histórico de itens concluídos (memória; não volta pra fila).

## Schema (frontmatter)
```yaml
id: BUG-0007            # BUG-/FEAT-/CHORE- + nº monotônico (o gerador atribui)
type: bug | feature | chore
status: inbox | groomed | in-progress | done | wontfix
area: renderer | service | ws-contract | assist | ocr | narration | ...
pillar: lore | self-story | assistente | trade | codex | statistics   # dos 6 pilares (direcao.md)
severity: low | med | high
created: 2026-07-24
closed: null           # data quando status=done
source: playtest | ideia | regressao
```
Corpo = contexto/repro + critério de aceite.

## Ciclo de vida (anti-apodrecimento)
`inbox` → (PO grooma: dedup, liga a pilar/Open Design, define aceite) → `groomed` → (esteira começa) →
`in-progress` → (**gate `verify-regression` passa** → reviewer fecha com o SHA do commit) → `done`.

Um item **só vira `done` com prova** (gate verde + SHA). Fechar é parte do Definition of Done, não memória.

## Comandos
- Novo item: `node scripts/backlog.mjs new <bug|feature|chore> "<título>"`
- Regenerar índice: `node scripts/backlog.mjs index`
- No Claude Code: `/bug <descrição>` e `/task <descrição>` criam o item já no schema.
