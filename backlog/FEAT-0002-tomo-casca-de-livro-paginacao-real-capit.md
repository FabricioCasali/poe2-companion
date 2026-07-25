---
id: FEAT-0002
type: feature
status: done
area: renderer
pillar: self-story
severity: med
created: 2026-07-25
closed: 2026-07-25
source: ideia
---

# Tomo: casca de livro + paginacao real + capitulos (view pura)

## Contexto / repro
O modo Story hoje reproduz a versão ANTERIOR do design: scroll de prosa em streaming.
O redesign canônico ("Tomo", em `overlay-poe-redesign.html` + protótipo `story-livro.html` no
projeto OD `9ddbb642-...`, motor de paginação em `overlay-demo.js:paginateStory`) nunca foi portado.

Esta fatia entrega **só a camada visual** do Tomo — tudo sobre os dados que o serviço **já envia**
no WS `story-history` (`entries:[{ts, location, text}]`). **NÃO muda o contrato WS, não toca backend.**
`location` já viaja no payload (hoje escondida de propósito em `renderer.js:484`), então tratá-la de
forma diegética é decisão de view (ver decisão de produto (a)).

Split do épico: pareia com FEAT-0003 (marginália + capítulos por ato, que exigem delta de WS).

### Escopo — ENTRA
- Casca de livro: dobra de 2 páginas de pergaminho, couro/bronze, fita, selo ❦, capitular iluminada.
- Paginação por **medição real de layout** (portar `paginateStory()` do `overlay-demo.js`): spread de 2 páginas,
  folio, nav `‹ Página X de N ›`, virada animada, **re-paginação no resize** e ao abrir a janela.
  (Substitui o scroll infinito que reconstrói o DOM — limitação de performance conhecida.)
- Divisores de capítulo + faixa-título "A Crônica de X · epíteto · Ato N".
- Pena ❦ animada no lugar do caret ▋ (indicador de "escrevendo ao vivo").
- Tratamento diegético (ou não) do `location` por passagem — conforme decisão (a) do crivo.

### Escopo — FICA DE FORA (vai pra FEAT-0003, exige WS)
- Marginália por página ("Encontros ✦" / "Feitos de Armas ☠") — o dado (beats/NpcLore, feats/BossLore)
  não viaja no payload `story-history` hoje.
- Capítulos **por ato** com atos futuros "bloqueados/Névoa" — exige o ato viajar por entry (o payload não
  o carrega; grouping por ato no cliente seria frágil). Nesta fatia, os capítulos agrupam pelo que o dado
  atual permite (por dia, como hoje), já renderizados como divisores de capítulo do Tomo. Se o crivo
  escolher "por ato" (decisão (b)), o rendering por-ato migra pra FEAT-0003.

### Preserva (não regride)
Onboarding tom/origem, toast "Escrevendo no diário…", streaming ao vivo, ChronicleStore/`.md` como fonte
de verdade, gates (replay não narra, Uncertain pulado), export / abrir pasta.

## Critério de aceite
- [ ] Janela Story renderiza como livro (2 páginas, couro/bronze, fita, selo ❦, capitular) sobre os dados atuais.
- [ ] Prosa paginada por medição real; nav `‹ Página X de N ›` funciona; virada animada.
- [ ] Redimensionar a janela re-pagina sem reconstruir DOM em scroll; abrir a janela pagina na hora.
- [ ] Faixa-título mostra "A Crônica de <char> · <epíteto> · Ato N".
- [ ] Streaming ao vivo continua funcionando com a pena ❦ animada; toast e onboarding intactos.
- [ ] Export / abrir pasta e a fonte-de-verdade `.md` (ChronicleStore) inalterados.
- [ ] Nenhuma mensagem WS nova ou alterada (grep de contrato inalterado nos dois lados).
- [ ] App sobe, health 200, sem regressão nos demais painéis.

## Design de referência (Open Design, projeto 9ddbb642-...)
- `overlay-poe-redesign.html` (casca canônica) · `story-livro.html` / `story-livro-overlay.html` (protótipo do Tomo).
- `overlay-demo.js` → `paginateStory()` (motor de paginação por medição, linha ~115) e `renderStory()`.
- **Pendente:** ux-designer consolida no OD a **spec fundida Tomo + camada de tempo-real** (streaming/pena/toast).

## Etapas da esteira
ux-designer (consolida spec fundida) → **CRIVO DO FABRICIO (obrigatório antes de codar)** → renderer-dev → reviewer.
Sem arquiteto (não há delta de WS). Sem tester/service-dev (não há C#). Valida rodando o app.

## Implementação (aguardando validação visual do usuário + commit)
Casca do Tomo (`app/renderer/index.html`) + motor de paginação por medição real e reescrita de
`renderStoryHistory`/`storyStart`/`storyChunk`/`storyDone` (`app/renderer/renderer.js`) entregues via
edição cirúrgica — `makePassage`/`makeChapterHeading` (DOM-based) foram substituídos por
`storyPassageHtml`/`storyChapterHeadingHtml` (HTML-string, medidos numa `.page.measure` oculta).
Re-paginação em streaming é coalescida por `requestAnimationFrame` (nunca por token) e só remede a
cauda a partir do bloco vivo; spreads de histórico já paginados são preservados. Resize do painel
repagina via `ResizeObserver` com debounce ~140ms. Passagem viva é texto puro escapado
(`escapeHtml`); markdown (`renderMd`, já escapa HTML antes) só entra depois do `story-done` — sem
HTML cru injetado a partir de dado do LLM. **Contrato WS intocado**: nenhum `type` novo/alterado;
consumo continua sobre `story-history`/`story-start`/`story-chunk`/`story-done`/`saga-recap`
(confirmado por diff — `CompanionSocket.cs`/`NarrationEngine.cs` sem menção a `story` nesta rodada).

**Desvio declarado (critério movido de fase):** a faixa-título hoje mostra só "A Crônica de
`<char>`" — o segmento "epíteto · Ato N" fica vazio (`.t2:empty` esconde a linha) porque o dado de
epíteto/ato não viaja no payload `story-history` atual; isso está formalmente dentro do escopo que
o próprio item já delegava a FEAT-0003 ("Capítulos por ato… exige o ato viajar por entry"), então o
critério de aceite "Faixa-título mostra… epíteto · Ato N" fica **parcialmente atendido nesta fatia**
(só o nome do char) até FEAT-0003 entregar o delta de WS.

**Achado do reviewer a corrigir antes do gate** (ver handoff completo): `renderStoryHistory` zera
`storyBuf`/`storyLiveIdx` incondicionalmente; reabrir o painel Story enquanto uma passagem está em
streaming (o painel reenvia `story-history` a cada abertura, `renderer.js:2146`) trunca o buffer da
passagem viva — os chunks recebidos antes da reabertura são perdidos na exibição local até o próximo
refresh completo (o `.md` salvo pelo servidor, fonte de verdade, não é afetado). Também sobrou CSS
morto (`.story-prose`/`.story-passage`/`.story-chapter`/`.story-meta`/`.tome-book`/`.tome-ribbon` em
`index.html:378-424`, ~47 linhas) da casca anterior, incluindo um `.story-text`/`.story-text.md`
sem escopo que hoje só não vaza pro Tomo novo por especificidade de seletor — remover ou reduzir.

Ainda não commitado. Fecha como `done` só depois do gate `verify-regression` verde + validação
visual manual do usuário + SHA do commit que entregar a mudança.

## Fechamento
Entregue no commit `7a4cc67` (gate verify-regression PASS: build 0 erros, 95/95 testes, health 200, WS sem drift; validação visual do usuário OK — aprovou o ship). Fechado em 2026-07-25.

