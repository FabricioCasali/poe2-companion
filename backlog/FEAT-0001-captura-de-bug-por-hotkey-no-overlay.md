---
id: FEAT-0001
type: feature
status: done
area: renderer
pillar: statistics
severity: med
created: 2026-07-24
closed: 2026-07-25
source: ideia
---

> **Progresso (2026-07-24):** implementado pela esteira (Arquiteto → renderer-dev → reviewer+gate).
> Tocou `app/config.json`, `app/main.js`, `app/preload.js`, `app/renderer/renderer.js` (UI via DOM, sem tocar
> index.html). Gate `verify-regression` **PASS**: build 0 erros, 89/89 testes, `node --check` ok, health 200,
> sem drift de contrato WS. **Pendente para `done`:** (1) teste manual ao vivo — `Ctrl+Shift+B` com o jogo em
> foco e conferir o `CAP-*.md`; (2) commit (o `reviewer` fecha com o SHA).

# Captura de bug por hotkey no overlay (com contexto automático)

Primeiro item real do backlog — será a **primeira rodada completa da esteira** (PO → Arquiteto →
service-dev → renderer-dev → tester → reviewer → gate). Valida o fluxo ponta a ponta E entrega o canal de
captura de baixa fricção que sustenta este próprio backlog.

## Contexto / repro
Bugs deste app aparecem **jogando PoE2 ao vivo**, quando não dá pra alt-tab e escrever markdown. Hoje eles se
perdem (foi assim que o `BACKLOG.md` apodreceu). Queremos uma tecla no overlay que registre o bug com **contexto
automático de repro**, gravando um arquivo em `backlog/inbox/` que o `po` grooma depois.

## Escopo
- `config.json`: nova `bugHotkey` (default `CommandOrControl+Shift+B`).
- `app/main.js`: registra `globalShortcut`, ativo **só com PoE em foco** (reusar o foreground-watch existente);
  handler IPC `backlog-capture` que grava `backlog/inbox/CAP-<timestamp>.md`.
- `app/preload.js`: expõe `window.companion.backlogCapture(payload)` e o push `onBugCaptureOpen`.
- `app/renderer/renderer.js`: ao receber `bug-capture-open`, abre um **campo mínimo não-intrusivo** (descrição
  opcional, 1 linha) e monta o snapshot: char atual, área, **últimas N mensagens WS** (ring buffer novo no
  `onmessage`), toggles de painel, timestamp. Chama `backlogCapture`.
- Arquivo gerado segue o schema do backlog (`status: inbox`, `source: playtest`).

## Fora de escopo (fase 2)
- Print da tela junto (`win.webContents.capturePage()`).
- Auto-classificação de área/pilar (fica pro `po` no grooming).

## Invariantes a respeitar
- Adicionar canal IPC = editar preload.js **e** main.js **e** renderer.js (padrão documentado no CONVENTIONS.md).
- Não reescrever `renderer.js`/`index.html` inteiros — Grep → Edit cirúrgico.
- O ring buffer de mensagens WS no cliente deve ser pequeno e não vazar memória (cap fixo).

## Critério de aceite
- [ ] Com PoE em foco, `Ctrl+Shift+B` abre o campo de captura sem atrapalhar o gameplay.
- [ ] Ao confirmar, um `backlog/inbox/CAP-<ts>.md` é criado com char, área, últimas mensagens WS e timestamp.
- [ ] `node scripts/backlog.mjs index` lista a captura em `inbox`.
- [ ] Nada quebra no gate `verify-regression` (build + 89 testes verdes + app sobe + health 200).

## Fechamento
Entregue no commit `b3362d3` (gate verify-regression PASS, suite 95/95 verde). Fechado pelo reviewer em 2026-07-25.

