# Backlog — PoE2 Companion

Itens para trabalhar depois (levantados no teste ao vivo de 2026-07-16).

## Novas features

- [ ] **Crônica em Markdown legível (2026-07-18)** — hoje o `ChronicleStore` salva `.md`, mas o
  corpo é prosa corrida com um comentário HTML de metadado por passagem. Melhorar a formatação
  para leitura do player: títulos/capítulos legíveis (data por extenso ou "Capítulo N"), talvez
  agrupar por sessão/ato, e **renderizar o markdown** no painel Story (hoje é texto puro). Opcional:
  botão "abrir pasta da crônica" e export (juntar tudo num arquivo/PDF).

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
