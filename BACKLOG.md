# Backlog — PoE2 Companion

Itens para trabalhar depois (levantados no teste ao vivo de 2026-07-16).

## Novas features

- [x] **Trade — price-check de upgrades pelo Assist** — MVP FEITO (2026-07-18). O agente do Assist
  agora tem tools de trade no MCP `path-of-building-2`: `trade_leagues`, `trade_stat_ids`,
  `trade_search` (site `/api/trade2`, mais baratos primeiro, rate-limited). Peça em linguagem natural
  ("busca um anel com vida e resistências pra mim") → ele acha o slot fraco, monta a busca filtrada,
  mostra tabela (item · preço · mods) + **link clicável** que abre a mesma busca no navegador.
  ToS: só price-check manual — sem auto-whisper/compra/varredura.
  **Setup necessário (uma vez):** cole o cookie **POESESSID** (logado em pathofexile.com, DevTools →
  Application → Cookies) em `%LOCALAPPDATA%\pob2-mcp\poesessid.txt`. Liga: auto (ou env `POE_LEAGUE`).
  Fase 2 (aberta): painel Trade dedicado com formulário de busca manual (`win-trade` já esboçado).

- [x] **Crônica em Markdown legível** — FEITO (2026-07-18). O `.md` agora ganha um **capítulo por dia**
  (`<!--chapter yyyy-MM-dd-->` + `## <data por extenso pt-BR>`), gravado uma vez só por dia (dedupe via
  cache semeado do arquivo, sobrevive a reinício). O `Parse` ficou robusto a headings (`StripDecorations`),
  então arquivos antigos continuam lendo limpos. No painel Story há um **mini-renderer de markdown seguro**
  (`renderMd`, sem dependência, escapa HTML antes — é saída de LLM): parágrafos, quebra, `**negrito**`,
  `*/_ itálico`, `#`/`##` e `>` citação; streaming mostra texto puro e renderiza o markdown ao `story-done`.
  Histórico ganhou **separadores de capítulo por dia** (mesma data por extenso do `.md`). Testes: 38/38
  (3 novos em `ChronicleStoreTests.cs`). Opcional ainda **em aberto**: botão "abrir pasta da crônica"
  (precisa bridge no `preload.js` + `shell.openPath`) e export/juntar em PDF.

- [x] **Click-through no overlay** — FEITO (2026-07-17). `setIgnoreMouseEvents(true,{forward:true})`
  por padrão; o renderer captura só sobre `.win.open`/`#dock`/`#char-combo`/modal via `mousemove`.
  Overlay também passou a **encaixar na janela do jogo** (segue tamanho/posição, com conversão DPI).

- [ ] **Multi-painel / dashboard** — permitir abrir **mais de um módulo ao mesmo tempo**
  (ex.: Lore + Assist + Item lado a lado), funcionando como um dashboard, em vez de um
  painel único que troca de módulo. Envolve repensar o layout (`openMod` único → conjunto
  de painéis), provavelmente reusando o drag/resize já existente por painel.

## Bugs / ajustes do teste

- [ ] **A — resize lateral não funciona.** A alça `.panel-resize` (borda direita) não
  redimensiona. Investigar: se o `mousedown` na alça está pegando, se o `panelEl.style.width`
  no `mousemove` propaga pro frame/card, e z-index/pointer-events sobre a área do jogo.

- [x] **D — última tool do Assist fica presa em "rodando".** FEITO (2026-07-18). `assistFinishActivity`
  agora roda no evento `done` (não só no `start`), então a última etapa vira `.done` e a lista colapsa
  no resumo ao terminar. Corrigido junto da refatoração do Assist em chat.

- [x] **1/5 — chip/char errado.** FEITO (2026-07-17). Combo global "Personagem" na faixa Agora,
  populado pela **API oficial** (`GET /character/poe2`, token OAuth `pob` cacheado + auto-refresh) —
  lista todos os chars da conta com nível/classe, inclusive um recém-criado nível 1. Mesclado com os
  nomes do log; troca vale pro Assist E Story (recarrega na hora); opção "✎ Novo personagem" manual.
  Parser de level-up/morte agora entende **PT-BR** ("chegou ao nível", "morreu") — o Chat Language do
  jogo era PT mesmo com a UI em inglês.

  **Investigação de arquivo local — DESCARTADA (experimento 2026-07-16):** snapshot
  antes/depois de logar, inclusive **trocando** pra um char diferente (Losae), diff de
  ~96k arquivos em `%APPDATA%\Path of Exile 2` + logs + Steam userdata. Resultado: só mudam
  shader cache (render), minimap (nomeado por **hash de área**, não char) e o `Client.txt`
  (buferizado). **Nenhum arquivo local identifica o char logado** — a identidade é
  server-side. Não reinvestigar via filesystem; o caminho é a API da conta.

## Confirmado funcionando (teste 2026-07-16)

- **1** char lembrado · **2** arrastar painel · **3** não fecha no clique · **4** volta
  aberto no F6 · **B** always-on-top só com PoE em foco · **C** Item Check lê o clipboard ·
  **5** memória por char (resume valida — follow-up responde da memória sem reimportar;
  pendente só o default de char errado acima).
