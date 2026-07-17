# Backlog — PoE2 Companion

Itens para trabalhar depois (levantados no teste ao vivo de 2026-07-16).

## Novas features

- [ ] **Click-through no overlay** — passar o clique do mouse pro programa **abaixo** do
  overlay quando o clique **não** cai num objeto (painel/dock/faixa). Hoje o overlay
  full-screen captura todo o input. Caminho técnico: Electron `win.setIgnoreMouseEvents(true,
  { forward: true })` por padrão e desligar por região (sobre painel/dock/chip) via
  `mouseover`/`mouseout` no renderer chamando um IPC que alterna `setIgnoreMouseEvents`.
  Assim dá pra `Ctrl-C` num item / clicar no jogo **sem** F6.

- [ ] **Multi-painel / dashboard** — permitir abrir **mais de um módulo ao mesmo tempo**
  (ex.: Lore + Assist + Item lado a lado), funcionando como um dashboard, em vez de um
  painel único que troca de módulo. Envolve repensar o layout (`openMod` único → conjunto
  de painéis), provavelmente reusando o drag/resize já existente por painel.

## Bugs / ajustes do teste

- [ ] **A — resize lateral não funciona.** A alça `.panel-resize` (borda direita) não
  redimensiona. Investigar: se o `mousedown` na alça está pegando, se o `panelEl.style.width`
  no `mousemove` propaga pro frame/card, e z-index/pointer-events sobre a área do jogo.

- [ ] **1/5 — chip ainda mostra "SkaraLee".** A detecção por log é furada (party member
  também loga level-up). **Solução confirmada — usar a API da conta:**
  1. `list_characters()` (token OAuth em cache) → lista real dos chars da conta.
  2. Default inteligente = o char do log (level-up/morte) mais recente **que também está na
     conta** — isso filtra SkaraLee (não é da conta) e outros party members.
  3. Dropdown com os chars reais, pré-selecionado no default, lembrado.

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
