# Backlog — arquivo (histórico done)

Itens concluídos, preservados para memória. Migrados do antigo `BACKLOG.md` em 2026-07-24. Não voltam pra fila.
Novos itens concluídos podem ser resumidos aqui pelo `reviewer` ao fechar, se valer registrar a decisão.

## Migrados do BACKLOG.md (todos verificados como FEITOS em 2026-07-24)

- **Trade — price-check de upgrades pelo Assist** (feat) — FEITO 2026-07-18. Tools de trade no MCP
  `path-of-building-2` (`trade_leagues`/`trade_stat_ids`/`trade_search`), tabela + link clicável, só price-check
  manual (ToS). Setup: cookie POESESSID em `%LOCALAPPDATA%\pob2-mcp\poesessid.txt`.
- **Crônica em Markdown legível** (feat) — FEITO 2026-07-18. Capítulo por dia, dedupe por cache semeado,
  mini-renderer de markdown seguro (`renderMd`). 38/38 testes.
- **Click-through no overlay** (feat) — FEITO 2026-07-17. `setIgnoreMouseEvents(true,{forward:true})`,
  encaixe na janela do jogo com conversão DPI.
- **Multi-painel / dashboard** (feat) — FEITO. Renderer reestruturado para janelas móveis/redimensionáveis/
  **múltiplas** (`renderer.js:1887`, `openWindow`/`toggleWindow`). O modelo de painel único foi substituído.
- **Bug A — resize lateral não funciona** (bug) — FEITO. A alça virou `.win-resize` com lógica de resize
  operante (`renderer.js:2081`, `index.html:167/725`); o antigo `.panel-resize` não existe mais.
- **Bug D — última tool do Assist presa em "rodando"** (bug) — FEITO 2026-07-18. `assistFinishActivity` roda no
  evento `done`.
- **Bug 1/5 — chip/char errado** (bug) — FEITO 2026-07-17. Combo global de personagem pela API oficial
  (`GET /character/poe2`, OAuth `pob`), parser de level-up/morte em PT-BR.

### Experimento descartado (não reinvestigar)
- **Detecção de char por arquivo local** — DESCARTADO 2026-07-16. Diff de ~96k arquivos: nada local identifica o
  char logado (só shader cache, minimap por hash de área, Client.txt buferizado). **Identidade é server-side** —
  o caminho é a API da conta.
