---
id: BUG-0004
type: bug
status: done
area: renderer
pillar: statistics
severity: high
created: 2026-07-25
closed: 2026-07-25
source: playtest
---

# Overlay rouba inputs do jogo ao reativar a janela do PoE com painel aberto

## Contexto / repro
Com o HUD aberto (F6, ou um painel ativo) e o overlay em modo `overlay`, ao alternar de volta pro jogo
(clicar na janela do PoE, Alt+Tab, ou o watcher de foreground detectar o jogo em primeiro plano de novo)
o overlay permanecia **interativo**: `win.setIgnoreMouseEvents(false)` + `setFocusable(true)` continuavam
valendo, então o clique do jogador (mirado no jogo) e o WASD (tecla segurada) aterrissavam na janela
transparente do overlay em vez de irem pro jogo. O jogo parava de andar/atirar até o jogador reabrir e
fechar o HUD manualmente.

**Causa raiz**: o estado "interativo" (`setIgnoreMouseEvents`/`setFocusable`/foco) só era montado quando o
HUD abria (F6) e desmontado quando o HUD fechava — nunca era reavaliado quando a janela apenas *perdia o
foco* (jogo reativado) mantendo o HUD aberto. `applyOverlayVisibility` (heurística de foreground) cuidava
só de mostrar/esconder a janela, não de rearmar o pass-through. Resultado: HUD aberto + jogo em foco =
overlay capturando input por engano.

## Decisão de produto
Em vez de fechar o HUD automaticamente ao perder o foco (perderia o estado visual dos painéis), o HUD
ganhou um terceiro estado: **aberto-inerte** — painéis continuam VISÍVEIS (contexto não se perde) mas a
janela vira pass-through + não-focável, então o jogo recebe clique/teclado/WASD normalmente. Os 3 estados:
- **fechado**: painéis escondidos, pass-through, não-focável.
- **aberto-interativo**: painéis visíveis, captura mouse/teclado (só chega aqui via F6 ou re-arme
  explícito).
- **aberto-inerte**: painéis visíveis, pass-through + não-focável — é pra cá que se cai ao perder o foco
  (blur) ou ao o overlay reaparecer por conta do jogo (nunca por conta própria volta interativo).

F6 agora cicla em 3 estados: fechado → interativo; interativo → fechado; **inerte → re-arma interativo**
(não fecha os painéis). Visibilidade (`applyOverlayVisibility`) sempre re-exibe em modo inerte quando o
HUD estava aberto, nunca interativo, pra nunca reintroduzir o roubo de input.

## Implementação (aguardando gate + commit/SHA)
- `app/main.js`: removida a abordagem de "owned window" (`GWLP_HWNDPARENT`/`setOverlayOwner`, já não usada
  na prática — quebrava o WASD por outro motivo e tinha sido abandonada). Novo helper único
  `setInteractive(on)` centraliza `setIgnoreMouseEvents`/`setFocusable`/`focus`/`blur` (nada mais chama
  essas APIs do BrowserWindow diretamente). `setHudInert(inert)` alterna só o eixo interativo/inerte de um
  HUD já aberto, marcando `hudInert` **antes** de chamar `setInteractive(false)` — o `blur` que o próprio
  `setInteractive(false)` dispara já vê `hudInert=true` e não re-entra (sem loop). `win.on('blur')`
  (registrado só em modo overlay) chama `setHudInert(true)` quando o HUD está aberto e ainda interativo.
  `applyOverlayVisibility` chama o mesmo par (`setHudInert(true)` / `setInteractive(false)`) tanto ao
  reaparecer quanto antes de esconder, pra nunca voltar interativo sozinho.
- `app/preload.js`: `onSetHud` repassa o 2º argumento (`inert`) do canal IPC `set-hud`.
- `app/renderer/renderer.js`: `setHud(on, inert)` aplica a classe `hud-inert` no `<body>`; `reevalIgnore()`
  passa a considerar `hud-off` OU `hud-inert` como pass-through (removidos `pointerOnChrome`/`updateIgnore`,
  a checagem por-pixel via `mousemove` que tinha sido substituída por reavaliação por estado).
- `app/renderer/index.html`: CSS `.hud-inert` esmaece levemente os painéis/dock (`opacity: 0.75`) como
  sinal visual de "só olhando, sem interação" — a captura real de mouse é bloqueada no nível do SO
  (`setIgnoreMouseEvents`), o CSS é só feedback.
- Sem mudança de contrato WS — é IPC main↔renderer puro (`set-hud`), os dois lados (`main.js`/`preload.js`/
  `renderer.js`) foram sincronizados juntos.

## Critério de aceite
- [x] Build do serviço não é afetado (mudança é 100% Electron); `dotnet build`/`dotnet test` continuam
      verdes (não há teste automatizado pro Electron — front não tem suíte, ver `CONVENTIONS.md`).
- [x] Nenhum uso restante de `setIgnoreMouseEvents(..., { forward: true })`, de owned-window
      (`GWLP_HWNDPARENT`/`setOverlayOwner`), nem de `pointerOnChrome`/`updateIgnore`.
- [ ] **Validação manual do usuário pendente**: abrir o overlay com o jogo rodando, abrir o HUD (F6),
      alternar o foco pro jogo (clicar na janela do PoE) e confirmar que (a) o painel continua visível
      levemente esmaecido, (b) WASD/clique voltam a responder no jogo imediatamente, (c) F6 re-arma o HUD
      pro estado interativo sem precisar fechar e reabrir.
- [ ] Gate `verify-regression` verde (build + testes + app sobe + sem drift de contrato) antes de fechar
      como `done`.

## Fechamento
Ainda não commitado. Fecha como `done` só depois do gate verde + validação manual do usuário + SHA do
commit que entregar a mudança.

## Fechamento
Entregue no commit `7a4cc67` (gate verify-regression PASS: build 0 erros, 95/95 testes, health 200, WS sem drift; validação visual do usuário OK — aprovou o ship). Fechado em 2026-07-25.

