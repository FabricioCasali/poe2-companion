'use strict';

// Modo da janela (vem do main via ?mode=): 'overlay' (sobre o jogo, transparente, click-through) ou
// 'desktop' (janela normal, opaca, 100% interativa). O main recria a janela na transição.
const APP_MODE = new URLSearchParams(location.search).get('mode') || 'overlay';
document.body.classList.add(APP_MODE === 'desktop' ? 'desktop' : 'overlay');

// ---- Ajustes (toggles de exibição do overlay) ----
// Estado por localStorage; default = ligado. Aplicado JÁ aqui (antes do render) pra não piscar.
const ovToggles = (() => {
  let t = {};
  try { t = JSON.parse(localStorage.getItem('overlayToggles') || '{}'); } catch {}
  return { areaGuide: t.areaGuide !== false, storyToast: t.storyToast !== false };
})();
function applyToggle(key, shown) {
  document.body.classList.toggle(key === 'areaGuide' ? 'no-area-guide' : 'no-story-toast', !shown);
}
applyToggle('areaGuide', ovToggles.areaGuide);
applyToggle('storyToast', ovToggles.storyToast);
// Liga os checkboxes do painel Ajustes ao estado (chamado no init, quando o DOM está pronto).
function setupToggles() {
  const wire = (id, key) => {
    const el = document.getElementById(id);
    if (!el) return;
    el.checked = ovToggles[key];
    el.addEventListener('change', () => {
      ovToggles[key] = el.checked;
      applyToggle(key, el.checked);
      try { localStorage.setItem('overlayToggles', JSON.stringify(ovToggles)); } catch {}
    });
  };
  wire('tgl-area-guide', 'areaGuide');
  wire('tgl-story-toast', 'storyToast');
}

// ---- captura de bug (FEAT-0001) ----
// Ring buffer das últimas mensagens WS (cap fixo, não vaza memória). Guarda o raw truncado; o `type`
// é extraído só na hora da captura via tryParse — barato e evita parsear tudo no hot path do onmessage.
const WS_RING_CAP = 25;
const wsRing = [];
function pushWsRing(raw) {
  wsRing.push({ ts: Date.now(), raw: String(raw).slice(0, 300) });
  if (wsRing.length > WS_RING_CAP) wsRing.shift();
}
function tryParse(s) { try { return JSON.parse(s); } catch { return null; } }
let lastArea = ''; // última área vista no context (renderContext) — entra no snapshot da captura

// ---- elements ----
const hud = document.getElementById('hud');
const dock = document.getElementById('dock');
const ctxLoc = document.getElementById('ctx-loc');
const ctxDeaths = document.getElementById('ctx-deaths');
const ctxChars = document.getElementById('ctx-chars');
const link = document.getElementById('link');
const timelineEl = document.getElementById('timeline');
const loreFrontier = document.getElementById('lore-frontier');
const q = document.getElementById('q');
const send = document.getElementById('send');
const loreAnswer = document.getElementById('lore-answer');
const codexList = document.getElementById('codex-list');
const codexAnswer = document.getElementById('codex-answer');
const itemRead = document.getElementById('item-read');
const itemEval = document.getElementById('item-eval');
const itemText = document.getElementById('item-text');
const assistChip = document.getElementById('assist-chip');
const assistToggle = document.getElementById('assist-toggle');
const assistReset = document.getElementById('assist-reset');
const assistForget = document.getElementById('assist-forget');
const assistTrade = document.getElementById('assist-trade');
const assistOverride = document.getElementById('assist-override');
const assistCode = document.getElementById('assist-code');
const assistQ = document.getElementById('assist-q');
const assistSend = document.getElementById('assist-send');
const assistChat = document.getElementById('assist-chat');
const assistEmpty = document.getElementById('assist-empty');
const hudCharName = document.getElementById('hud-char-name');
const storyBody = document.getElementById('story-body');
const storyTome = document.getElementById('story-tome');
const storyBandEl = document.getElementById('story-band');
const storyBand1 = document.getElementById('story-band1');
const storyBand2 = document.getElementById('story-band2');
const storyBook = document.getElementById('story-book');
const storySpread = document.getElementById('story-spread');
const storyPrevBtn = document.getElementById('story-prev');
const storyNextBtn = document.getElementById('story-next');
const storyPglabel = document.getElementById('story-pglabel');
const storyNowpill = document.getElementById('story-nowpill');
const storyChip = document.getElementById('story-chip');
const storyEmpty = document.getElementById('story-empty');
const storyRecap = document.getElementById('story-recap');
const storyRecapText = document.getElementById('story-recap-text');
const storyOpenFolder = document.getElementById('story-open-folder');
const storyExport = document.getElementById('story-export');
const storyQuests = document.getElementById('story-quests');
const tradeCurrencies = document.getElementById('trade-currencies');
const tradeListings = document.getElementById('trade-listings');
const tradeLatest = document.getElementById('trade-latest');
const tradeCurRefresh = document.getElementById('trade-cur-refresh');
const tradeListRefresh = document.getElementById('trade-list-refresh');
const convAmount = document.getElementById('conv-amount');
const convFrom = document.getElementById('conv-from');
const convTo = document.getElementById('conv-to');
const convResult = document.getElementById('conv-result');
let tradeCur = []; // últimas cotações {name, value(exalted), divine} — base do conversor
const areaGuide = document.getElementById('area-guide');
const mapOcr = document.getElementById('map-ocr');
let mapOcrTimer = null;
const sagaSpine = document.getElementById('saga-spine');
const sagaEvents = document.getElementById('saga-events');
const sagaRead = document.getElementById('saga-read');
let sagaActs = [], sagaActive = -1, sagaEvent = -1;
const storyToast = document.getElementById('story-toast');
const storyToastStatus = document.getElementById('story-toast-status');
const storyToastPreview = document.getElementById('story-toast-preview');
const toneModal = document.getElementById('tone-modal');
const toneChar = document.getElementById('tone-char');
const toneOpts = document.getElementById('tone-opts');
const bgOpts = document.getElementById('bg-opts');
const bgCustom = document.getElementById('bg-custom');
const onbStart = document.getElementById('onb-start');

// Tons da crônica — o texto vai pro backend (key); o exemplo só ilustra a escolha.
const TONES = [
  { key: 'epica', label: 'Crônica épica', ex: 'E assim ele adentrou as ruínas afogadas, a lâmina ainda úmida de sangue.' },
  { key: 'diario', label: 'Diário', ex: 'Tombei mais um hoje. Ainda sinto o fedor da morte nas mãos.' },
  { key: 'tomo', label: 'Tomo sombrio', ex: 'Reza a crônica que naquela hora ímpia, sob céus de cinza, a besta caiu.' },
  { key: 'sobrio', label: 'Cronista sóbrio', ex: 'Seguiu para terras mais fundas, e ali enfrentou aquilo que o aguardava.' },
];

// Backgrounds prontos (com sabor de PoE). O texto vai pro backend como a origem do char.
const BACKGROUNDS = [
  { label: 'Exilado condenado', text: 'Banido de sua terra natal por um crime que talvez não tenha cometido, foi lançado a estas costas hostis para viver ou perecer.' },
  { label: 'Mercenário sem passado', text: 'Vende a lâmina a quem pagar e não fala de onde veio. A guerra é a única pátria que lhe restou.' },
  { label: 'Nobre em desgraça', text: 'Nasceu em berço de ouro, mas perdeu nome, título e tudo mais. Caça a chance de restaurar sua casa caída.' },
  { label: 'Devoto inabalável', text: 'Movido por uma fé que não vacila, cruza terras amaldiçoadas em busca de sinais dos deuses — ou de provas de sua ausência.' },
  { label: 'Sobrevivente vingativo', text: 'A única alma a escapar quando seu lar virou cinzas. Cada passo adiante é movido por perda e por vingança.' },
  { label: 'Caçador de relíquias', text: 'Persegue artefatos e poderes esquecidos, disposto a desafiar maldições antigas pela próxima descoberta.' },
];

const MODULES = ['anais', 'story', 'trade', 'assist', 'item', 'stats', 'tags', 'ajustes'];
// Beats de história que entram na timeline da Lore (o resto — level/death — é gameplay, vai na faixa "Agora").
const LORE_KINDS = new Set(['beat', 'act', 'endgame']);

let ws = null, wsUrl = null, model = 'sonnet';
let streaming = false;
let streamTarget = null;      // elemento que recebe os chunks (Lore)
let streamIsAssist = false;   // o stream atual é do Assist (chat) e não da Lore
let currentTurn = null;       // turn do Assist em andamento: { qEl, activityEl, answerEl, raw, stepRows, stepTotal }
let characters = [];
let hudChar = '';             // char ATUAL (jogado) que a barra "Agora" reflete — evita stats de char errado sobrescrever
let assistNeedBreak = false;  // insere quebra de parágrafo quando o texto retoma após uma ferramenta
const ASSIST_STEPS_VISIBLE = 3;
let storyBuf = '';            // markdown cru acumulado da passagem em streaming (renderizado ao fim)
// ---- Tomo (FEAT-0002): estado da paginação por medição real ----
let storyEntries = [];        // [{ts, location, text}] — fonte do livro (semeado por story-history, cresce ao vivo)
let storyBlocks = [];         // [{html, live}] — headings + passagens já em HTML, medidos p/ paginar
let storySpreads = [];        // [{l:[idx…], r:[idx…]}] — cada spread aponta índices de storyBlocks
let storyCur = 0;             // spread atual
let storyAtNow = true;        // segue a pena (última spread); false quando o leitor folheia pra trás
let storyMode = 'idle';       // 'idle' | 'history' | 'live'
let storyLiveIdx = -1;        // índice em storyEntries da passagem sendo escrita (-1 = nenhuma)
let storyLiveBlock = -1;      // índice em storyBlocks da passagem viva (é sempre o último bloco)
let storyLiveLead = false;    // a passagem viva é a 1ª do capítulo (ganha capitular)?
let storyLiveChar = '';       // char da passagem viva — reabrir o painel só preserva o stream se for o MESMO
let storyRepagRaf = 0;        // coalesce de re-paginação durante o stream (rAF, nunca por token)
let toastBuf = '';            // texto cru acumulado (recebido do stream) para o preview do diário
let toastShown = 0;           // quantos chars já foram "impressos" (efeito máquina de escrever)
let toastTypeTimer = null;    // intervalo do typewriter
let toastStreamDone = false;  // o stream terminou (o typewriter ainda pode estar drenando o buffer)
let toastHideTimer = null;    // timer que esconde o toast alguns segundos após terminar de imprimir
let pendingToneChar = null;   // char aguardando o onboarding no modal
let selectedBgText = '';      // background preset escolhido (custom no textarea sobrepõe)
let selectedTone = null;      // key do tom escolhido

// ---- init ----
async function init() {
  const cfg = await window.companion.getConfig();
  model = cfg.model || 'sonnet';
  wsUrl = cfg.serviceUrl.replace(/^http/, 'ws') + '/ws';
  buildOnboard();
  connect();
  restoreWindows();
  restoreToastPos();
  setupToggles(); // liga os switches do painel Ajustes
  // Overlay começa com o HUD recolhido (só a camada ambiente). Desktop é uma janela normal → HUD
  // ligado desde o início, pra usar dock/painéis como um app.
  if (APP_MODE === 'desktop') setHud(true);
  else document.body.classList.add('hud-off');
  window.companion.onSetHud(setHud);
  const hudMenu = document.getElementById('hud-menu'); // botão "▤ Menu" na barra → alterna o dock (mesmo que F6)
  if (hudMenu && window.companion.toggleHud) hudMenu.addEventListener('click', () => window.companion.toggleHud());
  // Hotkey de avaliação: lê o item do clipboard e avalia (upgrade + preço) no Assist.
  if (window.companion.onEvalItem) window.companion.onEvalItem(async (mode) => {
    const t = ((await window.companion.clipboardRead()) || '').trim();
    showItem(t);
    evalItem(t, mode);
  });
  // Captura de bug por hotkey (Ctrl+Shift+B no jogo): abre o campo mínimo de anotação.
  if (window.companion.onBugCaptureOpen) window.companion.onBugCaptureOpen(() => openBugCapture());
}

// ---- captura de bug: campo mínimo de 1 linha (não-intrusivo, autofoco) ----
// Enter/✓ monta o snapshot e grava via IPC (main escreve o arquivo); ESC/blur fecha sem gravar.
// O renderer NUNCA toca fs — só monta o payload e delega ao main.
let bugCaptureEl = null;
function buildBugCapture() {
  const wrap = document.createElement('div');
  wrap.id = 'bug-capture';
  wrap.style.cssText = 'position:fixed;left:50%;top:14%;transform:translateX(-50%);z-index:9999;'
    + 'display:none;align-items:center;gap:8px;padding:10px 12px;border-radius:8px;'
    + 'background:rgba(18,16,12,0.96);border:1px solid #b58a4a;box-shadow:0 6px 24px rgba(0,0,0,0.55);'
    + 'font:13px/1.3 system-ui,sans-serif;color:#e8ddc7;';
  const label = document.createElement('span');
  label.textContent = '🐞 Captura:';
  label.style.cssText = 'opacity:0.85;white-space:nowrap;';
  const input = document.createElement('input');
  input.type = 'text';
  input.id = 'bug-capture-input';
  input.placeholder = 'descreva o bug (opcional) — Enter grava, ESC cancela';
  input.autocomplete = 'off';
  input.style.cssText = 'width:360px;padding:6px 8px;border-radius:5px;border:1px solid #6b5a3a;'
    + 'background:#100e0a;color:#e8ddc7;outline:none;';
  wrap.appendChild(label);
  wrap.appendChild(input);
  document.body.appendChild(wrap);
  // Enter grava, ESC cancela. blur fecha sem gravar (devolve o foco pro jogo).
  input.addEventListener('keydown', (e) => {
    if (e.key === 'Enter') { e.preventDefault(); submitBugCapture(); }
    else if (e.key === 'Escape') { e.preventDefault(); closeBugCapture(); }
  });
  input.addEventListener('blur', () => { if (bugCaptureOpen) closeBugCapture(); });
  bugCaptureEl = { wrap, input };
  return bugCaptureEl;
}
let bugCaptureOpen = false;
function openBugCapture() {
  const el = bugCaptureEl || buildBugCapture();
  bugCaptureOpen = true;
  el.wrap.style.display = 'flex';
  el.input.value = '';
  // garante que o overlay capture o mouse enquanto o campo está aberto (senão o clique passaria pro jogo)
  setIgnore(false);
  el.input.focus();
}
function closeBugCapture() {
  if (!bugCaptureOpen) return;
  bugCaptureOpen = false;
  if (bugCaptureEl) bugCaptureEl.wrap.style.display = 'none';
  // devolve o foco pro jogo pelo caminho existente (repassa o mouse/foco pro PoE)
  window.companion.setIgnoreMouse(true);
}
async function submitBugCapture() {
  if (!bugCaptureOpen) return;
  const note = bugCaptureEl ? bugCaptureEl.input.value.trim() : '';
  const payload = {
    note,
    char: hudChar || '',
    area: lastArea || '',
    toggles: { ...ovToggles },
    recentWs: wsRing.map((e) => ({ ts: e.ts, type: tryParse(e.raw)?.type })),
  };
  closeBugCapture(); // fecha já (o gameplay não espera o disco); o main grava e responde
  try { await window.companion.backlogCapture(payload); }
  catch { /* falha de gravação é silenciosa aqui — o main loga/retorna o erro */ }
}

// HUD (faixa/dock/painéis) ligado/desligado pelo F6. A janela nunca some — a camada ambiente da
// crônica (o preview do story) continua podendo aparecer com o HUD recolhido. O 2º arg `inert` (vindo
// do main) marca o estado "aberto-inerte": painéis VISÍVEIS mas a janela é pass-through/não-focável
// (o jogo recebe clique/WASD); F6 re-arma pro interativo (BUG-0004).
function setHud(on, inert = false) {
  document.body.classList.toggle('hud-off', !on);
  document.body.classList.toggle('hud-inert', !!(on && inert));
  if (on) { refresh(); if (!inert && isOpen('anais')) q.focus(); }
  updateToastPositionable(on);
  // strip arrastável só quando o HUD está ligado E interativo (no inerte não dá pra arrastar nada)
  if (areaGuide) areaGuide.classList.toggle('positionable', on && !inert);
  reevalIgnore();
}

function connect() {
  try { ws = new WebSocket(wsUrl); } catch { setLink(false); return; }
  ws.onopen = () => { setLink(true); refresh(); };
  ws.onclose = () => { setLink(false); setTimeout(connect, 1500); };
  ws.onerror = () => {};
  ws.onmessage = (ev) => { pushWsRing(ev.data); handle(ev.data); };
}

function refresh() {
  sendMsg({ type: 'context' });
  sendMsg({ type: 'state' });
  sendMsg({ type: 'timeline' });
  // Sincroniza o char escolhido no servidor (vale pro Assist E pra Story), mesmo com o painel fechado.
  // Sem pin: o char é sempre o detectado (logado). O handler 'state' adota o char atual do servidor.
  sendMsg({ type: 'assist-status' });
  sendMsg({ type: 'area-guide' }); // guia da área atual (nome + objetivos)
  sendMsg({ type: 'stats' });      // HUD sempre-ativo: XP/hora + sessão na barra do topo
  // Reconexão: repopula os dados dos módulos que já estão abertos (a janela restaurada
  // dispara os requests antes do socket abrir, e eles se perdem — aqui reenviamos).
  MODULES.forEach(mod => { if (isOpen(mod)) sendModuleData(mod); });
}
// mantém os stats da barra do topo frescos mesmo com a janela Stats fechada
setInterval(() => { if (ws && ws.readyState === WebSocket.OPEN) sendMsg({ type: 'stats' }); }, 45000);

function sendMsg(obj) {
  if (ws && ws.readyState === WebSocket.OPEN) ws.send(JSON.stringify(obj));
}

// gema de conexão: acesa (dourada) = ligada · opaca = offline
function setLink(on) {
  link.classList.toggle('on', on);
  link.title = on ? 'Conectado ao serviço' : 'Serviço offline';
}

// ---- incoming ----
function handle(raw) {
  let m; try { m = JSON.parse(raw); } catch { return; }
  switch (m.type) {
    case 'context': renderContext(m); break;
    case 'state':
      characters = m.characters || [];
      hudChar = m.current || hudChar;   // char atual (server-side) → barra "Agora" segue ele
      if (hudCharName) hudCharName.textContent = hudChar || '—';
      if (isOpen('anais')) renderCodexList();
      break;
    case 'timeline': renderTimeline(m.entries || []); break;
    case 'assist-status': renderAssistStatus(m); break;
    case 'assist-history': renderAssistHistory(m); break;
    case 'saga-recap':
      if (storyRecap && storyRecapText) {
        const txt = (m.text || '').trim();
        storyRecapText.textContent = txt;
        storyRecap.hidden = !txt;
      }
      if (storyQuests) {
        const q = m.quests;
        if (q && q.total > 0) {
          storyQuests.textContent = `provações: ${q.done}/${q.total}`;
          storyQuests.title = (q.items && q.items.length) ? q.items.join('\n') : 'nenhuma provação registrada ainda';
          storyQuests.hidden = false;
        } else {
          storyQuests.hidden = true;
        }
      }
      break;
    case 'char-detected':
      // A detecção por XP viu você jogando outro char → adota (atualiza barra + painéis).
      hudChar = m.name || hudChar;
      if (hudCharName) hudCharName.textContent = hudChar || '—';
      refreshCharPanels();
      break;
    case 'area-guide': renderAreaGuide(m); break;
    case 'map-ocr': renderMapOcr(m); break;
    case 'tag-synergy': renderTagSynergy(m); break;
    case 'tag-catalog': renderTagCatalog(m); break;
    case 'gem-desc': onGemDesc(m); break;
    case 'assist-blocks': renderAssistBlocks(m); break;
    case 'saga-map': renderSaga(m); break;
    case 'trade-currencies': renderTradeCurrencies(m); break;
    case 'trade-listings': renderTradeListings(m); break;
    case 'trade-latest': renderTradeLatest(m); break;
    case 'assist-forgotten':
      // "nova conversa": o servidor já esqueceu sessão + transcrição — limpa o chat na hora.
      assistClearChat();
      break;
    case 'status':
      // Cada ferramenta do MCP chega aqui → vira uma etapa no turn do Assist.
      if (streamIsAssist) { assistAddStep(m.text || ''); assistNeedBreak = true; }
      break;
    case 'start':
      streaming = true; lockInput(true);
      assistNeedBreak = false;
      setFrontier(m.frontier);
      if (streamIsAssist && currentTurn) {
        currentTurn.raw = '';
        currentTurn.turnId = m.turnId; currentTurn.blocksRendered = false;
        currentTurn.answerEl.dataset.turnId = m.turnId || '';
        currentTurn.answerEl.className = 'chat-a answer placeholder';
        currentTurn.answerEl.textContent = '▸ conjurando análise…';
      } else if (streamTarget) {
        streamTarget.className = 'answer caret'; streamTarget.textContent = '';
      }
      break;
    case 'chunk':
      if (streamIsAssist && currentTurn) {
        const a = currentTurn.answerEl;
        if (a.classList.contains('placeholder')) { a.classList.remove('placeholder'); a.classList.add('caret'); a.textContent = ''; }
        if (assistNeedBreak && currentTurn.raw) currentTurn.raw += '\n\n';
        assistNeedBreak = false;
        currentTurn.raw += (m.text || '');
        // se a resposta é o envelope JSON (sem prosa), não despeja o JSON cru na tela — placeholder até o done
        a.textContent = /^\s*(```|\{)/.test(currentTurn.raw) ? '▸ montando a análise…' : currentTurn.raw;
        assistScrollEnd();
      } else if (streamTarget) {
        streamTarget.textContent += m.text || '';
        streamTarget.scrollTop = streamTarget.scrollHeight;
      }
      break;
    case 'done':
      streaming = false; lockInput(false);
      if (streamIsAssist && currentTurn) {
        assistFinishActivity(); // fecha a última ferramenta (fix: última tool não fica "rodando")
        const a = currentTurn.answerEl;
        if (!currentTurn.blocksRendered) {
          const env = extractEnvelope(currentTurn.raw);            // extrai o envelope do próprio texto
          const html = env ? assistBlocksHTML(env) : null;
          if (html != null) { a.className = 'chat-a answer blocks'; a.innerHTML = html; currentTurn.blocksRendered = true; }
          else { a.classList.remove('caret', 'placeholder'); a.classList.add('md'); a.innerHTML = renderMd(stripEnvelope(currentTurn.raw)); }
        }
        currentTurn = null; streamIsAssist = false;
        if (assistQ) assistQ.value = ''; // limpa o campo após a resposta
        if (isOpen('trade')) sendMsg({ type: 'trade-latest' }); // o agente pode ter buscado no trade
        assistScrollEnd();
      } else if (streamTarget) {
        // Lore/Codex: renderiza o markdown acumulado (antes ficava cru na tela)
        streamTarget.className = 'answer md';
        streamTarget.innerHTML = renderMd(streamTarget.textContent);
      }
      break;
    case 'error':
      streaming = false; lockInput(false);
      if (streamIsAssist && currentTurn) {
        const a = currentTurn.answerEl;
        a.className = 'chat-a answer error'; a.textContent = '⚠ ' + (m.message || 'erro');
        currentTurn = null; streamIsAssist = false;
      } else if (streamTarget) {
        streamTarget.className = 'answer error'; streamTarget.textContent = '⚠ ' + (m.message || 'erro');
      }
      break;
    // ---- Story: push do servidor, totalmente isolado do streamTarget/streaming da Lore/Assist ----
    case 'story-history': renderStoryHistory(m); break;
    case 'story-new-character': openOnboard(m.character, m.cls); break;
    case 'story-start': storyStart(m); break;
    case 'story-chunk': storyChunk(m); break;
    case 'story-done': storyDone(); break;
    case 'equipped': handleEquipped(m); break;
    case 'skills': handleSkills(m); break;
    case 'passives': handleAssistPassives(m); break;
    case 'filter-saved': handleFilterSaved(m); break;
    case 'stats': renderStats(m); break;
    case 'networth': renderNetworth(m); break;
    case 'usage': renderUsage(m); break;
    case 'scars': renderScars(m); break;
  }
}

function renderContext(m) {
  lastArea = m.location || lastArea; // guarda a área p/ o snapshot da captura de bug
  ctxLoc.textContent = m.location || '—';
  ctxDeaths.textContent = String(m.recentDeaths || 0);
  const chars = m.recentCharacters || [];
  ctxChars.textContent = chars.length ? `· viu ${chars.join(', ')}` : '';
}

// mostra a fronteira anti-spoiler no cabeçalho da janela que está perguntando
function setFrontier(frontier) {
  if (!streamTarget) return;
  const win = streamTarget.closest('.win');
  const el = win && win.querySelector('.win-frontier');
  if (el) el.textContent = frontier ? `▸ ${frontier}` : '';
}

// ---- Lore: timeline narrativa (mais recente no topo, sem spoiler) ----
function renderTimeline(entries) {
  timelineEl.innerHTML = '';

  const fr = document.createElement('div');
  fr.className = 'lore-frontier';
  fr.innerHTML = '<span class="lore-node now"></span>' +
    '<span>Até aqui você chegou — além disto, névoa. Pergunte para entender o que já viu.</span>';
  timelineEl.appendChild(fr);

  const lore = (entries || []).filter((e) => LORE_KINDS.has(e.kind));
  if (!lore.length) {
    const empty = document.createElement('div');
    empty.className = 'lore-empty';
    empty.textContent = 'Sua história ainda vai começar a ser escrita aqui.';
    timelineEl.appendChild(empty);
    return;
  }

  // NOTE(port): o serviço manda {kind, text, location}. Quando LoreGate/Chronicle
  // passar a emitir beats estruturados {act, title, desc, location, npc}, dá pra
  // reintroduzir o agrupamento por ato + título/resumo separados (ver preview).
  for (let i = lore.length - 1; i >= 0; i--) { // mais recente primeiro
    const e = lore[i];
    const beat = document.createElement('div');
    beat.className = 'lore-beat';
    const node = document.createElement('span'); node.className = 'lore-node';
    const title = document.createElement('div'); title.className = 'lore-title'; title.textContent = e.text || '';
    beat.append(node, title);
    if (e.location) {
      const meta = document.createElement('div'); meta.className = 'lore-meta'; meta.textContent = e.location;
      beat.appendChild(meta);
    }
    timelineEl.appendChild(beat);
  }
  timelineEl.scrollTop = 0; // topo = agora
}

// Escapa só o que abre tag/entidade (< e &). Um '>' solto na prosa é inofensivo e é
// preservado para o marcador de citação do markdown.
function escapeHtml(s) {
  return String(s == null ? '' : s).replace(/&/g, '&amp;').replace(/</g, '&lt;');
}

// Formatação inline sobre texto JÁ escapado: links [txt](http…), **negrito**, *itálico*/_itálico_.
// Só links http(s); abrem no navegador via delegação de clique (nunca navegam a overlay).
function inlineMd(s) {
  return s
    .replace(/\[([^\]]+)\]\((https?:\/\/[^\s)]+)\)/g,
      (_m, txt, url) => `<a class="ext-link" data-href="${url}">${txt}</a>`)
    .replace(/\*\*([^*]+)\*\*/g, '<strong>$1</strong>')
    .replace(/(^|[\s(])\*([^*\n]+)\*(?=[\s).,;:!?]|$)/g, '$1<em>$2</em>')
    .replace(/(^|[\s(])_([^_\n]+)_(?=[\s).,;:!?]|$)/g, '$1<em>$2</em>');
}

// Célula por célula de uma linha de tabela markdown (remove os pipes das bordas).
function mdRowCells(line) {
  let s = line.trim();
  if (s.startsWith('|')) s = s.slice(1);
  if (s.endsWith('|')) s = s.slice(0, -1);
  return s.split('|').map((c) => c.trim());
}
// É uma linha separadora de tabela? (ex.: |---|:--:|) — pipes, traços (- – —), dois-pontos e espaço.
function isTableSep(line) { return /[-–—]/.test(line) && /^[\s|:\-–—]+$/.test(line) && line.includes('|'); }
function mdTable(lines) {
  const head = mdRowCells(lines[0]);
  const body = lines.slice(2).map(mdRowCells);
  const th = head.map((c) => `<th>${inlineMd(c)}</th>`).join('');
  const rows = body.map((cells) => `<tr>${head.map((_, i) => `<td>${inlineMd(cells[i] || '')}</td>`).join('')}</tr>`).join('');
  return `<table><thead><tr>${th}</tr></thead><tbody>${rows}</tbody></table>`;
}

// Mini-renderizador de markdown, seguro e sem dependência (o renderer é vanilla, sem bundler).
// Varre linha a linha, então tabelas e títulos são detectados MESMO sem linha em branco separando
// (o LLM costuma colar a tabela logo após o texto). Cobre: parágrafos, quebra simples, títulos
// #/##, > citação e tabelas GitHub. Nada de links/imagens/HTML cru — a entrada é saída de LLM.
function renderMd(raw) {
  const text = escapeHtml((raw || '').replace(/\r\n/g, '\n').trim());
  if (!text) return '';
  const lines = text.split('\n');
  const out = [];
  let para = [];
  let quote = [];
  const flushPara = () => { if (para.length) { out.push(`<p>${para.map(inlineMd).join('<br>')}</p>`); para = []; } };
  const flushQuote = () => { if (quote.length) { out.push(`<blockquote>${quote.map((l) => inlineMd(l.replace(/^>\s?/, ''))).join('<br>')}</blockquote>`); quote = []; } };
  const flushAll = () => { flushQuote(); flushPara(); };
  for (let i = 0; i < lines.length; i++) {
    const line = lines[i];
    // tabela: uma linha com '|' seguida de uma linha separadora — pode estar colada no texto acima
    if (line.includes('|') && i + 1 < lines.length && isTableSep(lines[i + 1])) {
      flushAll();
      const tbl = [line, lines[i + 1]]; i += 2;
      while (i < lines.length && lines[i].includes('|') && lines[i].trim() !== '') { tbl.push(lines[i]); i++; }
      i--; // compensa o incremento do for
      out.push(mdTable(tbl));
      continue;
    }
    if (line.trim() === '') { flushAll(); continue; }
    const h = line.match(/^(#{1,6})\s+(.*)$/);
    if (h) { flushAll(); const lvl = Math.min(h[1].length + 2, 4); out.push(`<h${lvl}>${inlineMd(h[2])}</h${lvl}>`); continue; }
    if (/^>\s?/.test(line)) { flushPara(); quote.push(line); continue; }
    flushQuote(); para.push(line);
  }
  flushAll();
  return out.join('');
}

// ---- Tomo: HTML dos blocos (heading / passagem). A passagem viva sai como texto puro
// (renderiza markdown só no story-done); a location vira a linha itálica sépia .loc. ----
function storyChapterHeadingHtml(n, label) {
  return `<div class="chap-eyebrow">Capítulo ${n}</div><div class="chap-title">${escapeHtml(label)}</div><hr class="chap-rule" />`;
}
function storyPassageHtml(entry, lead, live) {
  const loc = entry.location ? `<span class="loc">${escapeHtml(entry.location)}</span>` : '';
  const cls = 'passage' + (lead ? ' lead' : '') + (live ? ' writing' : '');
  const body = live
    ? `<span class="story-text">${escapeHtml(entry.text || '')}</span>`
    : `<span class="story-text md">${renderMd(entry.text || '')}</span>`;
  return `<div class="${cls}">${loc}${body}</div>`;
}

// Data por extenso em pt-BR, inicial capitalizada — o mesmo capítulo do .md.
function chapterLabel(ts) {
  const d = new Date(ts);
  if (isNaN(d.getTime())) return '';
  const s = d.toLocaleDateString('pt-BR', { weekday: 'long', day: '2-digit', month: 'long', year: 'numeric' });
  return s.charAt(0).toUpperCase() + s.slice(1);
}
function chapterKey(ts) { const d = new Date(ts); return isNaN(d.getTime()) ? '' : d.toDateString(); }

function setStoryChip(character) {
  if (!storyChip) return;
  if (character) { storyChip.className = 'story-chip'; storyChip.textContent = `Crônica de ${character}`; }
  else { storyChip.className = 'story-chip none'; storyChip.textContent = 'Aguardando o primeiro personagem…'; }
}

// Faixa-título do tomo. band1 = "A Crônica de <char>"; band2 (epíteto · Ato) fica vazia
// nesta fase — o dado não viaja no story-history (é FEAT-0003); CSS esconde .t2:empty.
function storyUpdateBand(character) {
  if (!storyBandEl) return;
  if (character) { storyBand1.textContent = `A Crônica de ${character}`; storyBand2.textContent = ''; storyBandEl.hidden = false; }
  else storyBandEl.hidden = true;
}

// Alterna entre o livro (paginado) e o estado vazio; tome-mode dá altura definida ao body
// (necessário pra medição da paginação) e trava o scroll — a navegação é por página.
function storyShowTome(show) {
  if (storyBody) storyBody.classList.toggle('tome-mode', show);
  if (storyTome) storyTome.style.display = show ? '' : 'none';
  if (storyEmpty) storyEmpty.style.display = show ? 'none' : '';
}

// Monta storyBlocks a partir de storyEntries: divisor de capítulo por DIA + passagens.
// A 1ª passagem de cada capítulo é 'lead' (capitular iluminada). Marca a passagem viva.
function storyBuildBlocks() {
  const arr = [];
  let lastKey = '', chapN = 0, firstAfterHead = false;
  storyLiveLead = false;
  storyEntries.forEach((e, i) => {
    const k = chapterKey(e.ts);
    if (k && k !== lastKey) { chapN++; arr.push({ html: storyChapterHeadingHtml(chapN, chapterLabel(e.ts)) }); lastKey = k; firstAfterHead = true; }
    const lead = firstAfterHead; firstAfterHead = false;
    const isLive = i === storyLiveIdx;
    if (isLive) storyLiveLead = lead;
    arr.push({ html: storyPassageHtml(e, lead, isLive), live: isLive });
  });
  if (!arr.length) arr.push({ html: '' });
  storyBlocks = arr;
  storyLiveBlock = storyLiveIdx >= 0 ? storyBlocks.length - 1 : -1;
}

// Abaixo de ~640px o spread cai pra 1 página por vez (mesma nav).
function storyIsSingle() { return storySpread && storySpread.clientWidth < 640; }

// Paginação por medição real: empilha blocos numa .page.measure oculta até estourar a altura
// útil, então fecha a página. paginateFrom(start) preserva as spreads de histórico (todas antes
// de `start`) e re-mede só da cauda — durante o stream, `start` = bloco vivo (o último).
function storyPaginateFrom(startBlock) {
  if (!storySpread) return;
  const single = storyIsSingle();
  storySpread.classList.toggle('single', single);
  let keep = [], nextBlock = 0;
  for (const s of storySpreads) {
    const all = s.l.concat(s.r);
    const maxIdx = all.length ? Math.max.apply(null, all) : -1;
    if (maxIdx < startBlock) { keep.push(s); nextBlock = maxIdx + 1; } else break;
  }
  storySpreads = keep;
  const meas = document.createElement('div'); meas.className = 'page measure'; storySpread.appendChild(meas);
  const limit = meas.clientHeight;
  const sides = single ? ['l'] : ['l', 'r'];
  let bi = nextBlock, guard = storyBlocks.length * 4 + 20, steps = 0;
  while (bi < storyBlocks.length && steps++ < guard) {
    const pair = { l: [], r: [] };
    for (const side of sides) {
      meas.innerHTML = ''; const bucket = [];
      while (bi < storyBlocks.length) {
        meas.insertAdjacentHTML('beforeend', storyBlocks[bi].html);
        if (meas.scrollHeight > limit + 1) {
          if (meas.childElementCount === 1) { bucket.push(bi); bi++; } // bloco maior que a página: fica sozinho
          else { meas.removeChild(meas.lastElementChild); }
          break;
        }
        bucket.push(bi); bi++;
      }
      pair[side] = bucket;
    }
    storySpreads.push(pair);
  }
  storySpread.removeChild(meas);
  if (!storySpreads.length) storySpreads.push({ l: [], r: [] });
}

function storyRenderSpread(instant) {
  if (!storySpread) return;
  const s = storySpreads[storyCur] || { l: [], r: [] };
  const single = storySpread.classList.contains('single');
  const html = (side) => side.map((i) => (storyBlocks[i] ? storyBlocks[i].html : '')).join('');
  const paint = () => {
    const leftFolio = single ? (storyCur + 1) : (storyCur * 2 + 1);
    let inner = `<div class="page left">${html(s.l)}<span class="folio">${leftFolio}</span></div>`;
    if (!single) inner += `<div class="page right">${html(s.r)}<span class="folio">${storyCur * 2 + 2}</span></div>`;
    storySpread.innerHTML = inner;
    storySpread.classList.remove('turning');
  };
  const reduce = window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches;
  // vira sem animação no modo instantâneo, com reduced-motion, ou seguindo a pena ao vivo
  if (instant || reduce || storyMode === 'live') paint();
  else { storySpread.classList.add('turning'); setTimeout(paint, 150); }
  const total = storySpreads.length;
  if (storyPglabel) storyPglabel.textContent = total ? `Página ${storyCur + 1} de ${total}` : '';
  if (storyPrevBtn) storyPrevBtn.disabled = storyCur === 0;
  if (storyNextBtn) storyNextBtn.disabled = storyCur >= total - 1;
  if (storyNowpill) storyNowpill.classList.toggle('show', storyMode === 'live' && !storyAtNow);
}

// Re-pagina e reposiciona: ao vivo seguindo a pena → última spread; senão preserva a página do
// leitor pela âncora (índice do 1º bloco da spread atual). instant sempre (sem virada animada).
function storyRepaginate(fromBlock, keepAnchor) {
  const wasNow = storyAtNow;
  const curSpread = storySpreads[storyCur];
  const anchorBlock = (curSpread && (curSpread.l.length ? curSpread.l[0] : (curSpread.r[0] != null ? curSpread.r[0] : 0))) || 0;
  storyPaginateFrom(fromBlock == null ? 0 : fromBlock);
  if (storyMode === 'live' && wasNow) storyCur = storySpreads.length - 1;
  else if (keepAnchor) {
    const found = storySpreads.findIndex((s) => s.l.includes(anchorBlock) || s.r.includes(anchorBlock));
    storyCur = found >= 0 ? found : Math.min(storyCur, storySpreads.length - 1);
  } else storyCur = Math.min(storyCur, storySpreads.length - 1);
  if (storyCur < 0) storyCur = 0;
  storyRenderSpread(true);
}

// Durante o stream: coalesce a re-paginação num rAF (jamais por token) e re-mede só a cauda.
function storyScheduleRepaginate() {
  if (storyRepagRaf) return;
  storyRepagRaf = requestAnimationFrame(() => {
    storyRepagRaf = 0;
    storyRepaginate(storyLiveBlock >= 0 ? storyLiveBlock : 0, true);
  });
}

if (storyPrevBtn) storyPrevBtn.addEventListener('click', () => {
  if (storyCur > 0) { storyCur--; if (storyMode === 'live') storyAtNow = (storyCur === storySpreads.length - 1); storyRenderSpread(false); }
});
if (storyNextBtn) storyNextBtn.addEventListener('click', () => {
  if (storyCur < storySpreads.length - 1) { storyCur++; if (storyMode === 'live') storyAtNow = (storyCur === storySpreads.length - 1); storyRenderSpread(false); }
});
if (storyNowpill) storyNowpill.addEventListener('click', () => {
  storyAtNow = true; storyCur = Math.max(0, storySpreads.length - 1); storyRenderSpread(false); storyNowpill.classList.remove('show');
});

// Re-paginação no resize (janela ou alça do painel), debounce ~140ms, preservando a âncora.
if (window.ResizeObserver && storyBook) {
  let storyRzTimer = 0;
  const ro = new ResizeObserver(() => {
    if (storyMode === 'idle') return;
    if (storyTome && storyTome.style.display === 'none') return;
    clearTimeout(storyRzTimer);
    storyRzTimer = setTimeout(() => {
      if (storyMode === 'idle') return;
      if (storyBlocks.length) storyRepaginate(0, true);
    }, 140);
  });
  ro.observe(storyBook);
}

function renderStoryHistory(m) {
  if (!storySpread) return;
  const hist = (m.entries || []).map((e) => ({ ts: e.ts, location: e.location, text: e.text }));
  setStoryChip(m.character);
  storyUpdateBand(m.character);
  // Reabrir o painel reenvia story-history, mas o servidor só persiste a passagem no FINAL do
  // stream. Se há stream ativo do MESMO char, preserva a passagem viva (storyBuf) por cima do
  // histórico do servidor — em vez de descartá-la. Troca de char (ou sem stream) → reset normal.
  const liveEntry = (storyLiveIdx >= 0) ? storyEntries[storyLiveIdx] : null;
  const keepLive = !!liveEntry && !!storyBuf && !!m.character && m.character === storyLiveChar;
  if (keepLive) {
    liveEntry.text = storyBuf;
    storyEntries = hist.concat([liveEntry]);
    storyLiveIdx = storyEntries.length - 1;
    storyMode = 'live';
    storyShowTome(true);
    storyBuildBlocks();
    storyPaginateFrom(0);
    storyAtNow = true;
    storyCur = Math.max(0, storySpreads.length - 1); // reabre seguindo a pena
    storyRenderSpread(true);
    return;
  }
  storyEntries = hist;
  storyLiveIdx = -1; storyLiveBlock = -1; storyBuf = '';
  storyMode = 'history';
  const has = storyEntries.length > 0;
  storyShowTome(has);
  if (!has) { storySpreads = []; storyBlocks = []; return; }
  storyBuildBlocks();
  storyPaginateFrom(0);
  storyCur = 0;              // o tomo abre no começo da crônica (capítulo I)
  storyAtNow = false;
  storyRenderSpread(true);
}

// ---- prévia do diário: mostra a crônica sendo escrita, semi-transparente e posicionável, sobre o
// jogo (click-through). Aparece sozinha durante a narração — mesmo com o HUD recolhido. Com o HUD
// ligado (F6), entra em modo "posicionar" (arrastável) mesmo sem narração, pro jogador escolher onde. ----
let toastNarrating = false;

function restoreToastPos() {
  if (!storyToast) return;
  try {
    const p = JSON.parse(localStorage.getItem('storyToastPos') || 'null');
    if (p && Number.isFinite(p.left) && Number.isFinite(p.top)) {
      storyToast.style.left = p.left + 'px';
      storyToast.style.top = p.top + 'px';
      storyToast.style.right = 'auto';
    }
  } catch { /* posição padrão do CSS */ }
}
function saveToastPos() {
  if (!storyToast) return;
  const r = storyToast.getBoundingClientRect();
  localStorage.setItem('storyToastPos', JSON.stringify({ left: Math.round(r.left), top: Math.round(r.top) }));
}

// Com o HUD ligado a prévia vira arrastável e aparece (placeholder, se não estiver narrando) pro
// jogador posicioná-la; com o HUD recolhido, só aparece durante a narração e é click-through.
function updateToastPositionable(hudOn) {
  if (!storyToast) return;
  storyToast.classList.toggle('positionable', !!hudOn);
  // Narração em andamento (ou entrada recém-escrita ainda no ar): a prévia PERMANECE visível,
  // independentemente do HUD — apertar F6 nunca a esconde. Só some no fim natural ou no dispensar
  // (botão direito). Isso não mexe no placeholder, que segue o HUD abaixo.
  if (toastNarrating) {
    storyToast.hidden = false; storyToast.classList.add('show');
    return;
  }
  if (hudOn) {
    if (toastHideTimer) { clearTimeout(toastHideTimer); toastHideTimer = null; }
    if (storyToastStatus) storyToastStatus.textContent = 'Prévia da crônica — arraste para posicionar';
    if (storyToastPreview) storyToastPreview.textContent = 'O texto do diário aparece aqui enquanto é escrito.';
    storyToast.classList.remove('writing', 'done', 'narrating');
    storyToast.hidden = false; void storyToast.offsetWidth; storyToast.classList.add('show');
  } else {
    storyToast.classList.remove('show', 'narrating');
    storyToast.hidden = true;
  }
}

// Impressão pausada (estilo RPG): o stream enche o buffer; o typewriter revela devagar. Rola sozinho
// pro fim, com fade no topo (via máscara CSS). Acelera só quando fica MUITO atrás, pra não durar demais.
function toastStartTyper() { if (!toastTypeTimer) toastTypeTimer = setInterval(toastTick, 45); }
function toastStopTyper() { if (toastTypeTimer) { clearInterval(toastTypeTimer); toastTypeTimer = null; } }
function toastTick() {
  if (!storyToast || !storyToastPreview) { toastStopTyper(); return; }
  if (toastShown < toastBuf.length) {
    const remaining = toastBuf.length - toastShown;
    const step = remaining > 3000 ? 2 : 1; // 1 char por tick (ritmo de leitura); só acelera com backlog enorme
    toastShown = Math.min(toastBuf.length, toastShown + step);
    storyToastPreview.textContent = toastBuf.slice(0, toastShown);
    storyToastPreview.scrollTop = storyToastPreview.scrollHeight; // acompanha o texto (fade no topo via CSS)
  } else if (toastStreamDone) {
    toastStopTyper();
    toastFinalize();                 // imprimiu tudo e o stream acabou → finaliza
  } else {
    toastStopTyper();                // alcançou o buffer; espera mais chunks (toastChunk religa)
  }
}

function toastShow(character) {
  if (!storyToast) return;
  toastNarrating = true;
  toastStreamDone = false;
  toastBuf = ''; toastShown = 0;
  if (toastHideTimer) { clearTimeout(toastHideTimer); toastHideTimer = null; }
  if (storyToastPreview) { storyToastPreview.textContent = ''; storyToastPreview.scrollTop = 0; }
  if (storyToastStatus) storyToastStatus.textContent = character ? `Escrevendo no diário de ${character}…` : 'Escrevendo no diário…';
  storyToast.classList.remove('done');
  storyToast.classList.add('writing', 'narrating'); // 'narrating' → captura o botão direito p/ dispensar
  storyToast.hidden = false;
  void storyToast.offsetWidth; // força reflow p/ a transição de fade-in
  storyToast.classList.add('show');
  reevalIgnore(); // passa a capturar o mouse sobre o toast (p/ o botão direito chegar)
  toastStartTyper();
}

function toastChunk(text) {
  if (!storyToast || !toastNarrating) return;
  toastBuf += (text || '');
  toastStartTyper();
}

function toastDone() {
  if (!storyToast || !toastNarrating) return;
  toastStreamDone = true;   // deixa o typewriter drenar o resto do buffer; toastTick finaliza ao alcançar
  toastStartTyper();
}

function toastFinalize() {
  storyToast.classList.remove('writing');
  storyToast.classList.add('done');
  if (storyToastStatus) storyToastStatus.textContent = '✓ Nova entrada no diário';
  if (toastHideTimer) clearTimeout(toastHideTimer);
  toastHideTimer = setTimeout(() => {
    toastNarrating = false;
    if (!document.body.classList.contains('hud-off')) {
      updateToastPositionable(true);           // HUD ligado → volta ao modo posicionar
    } else {
      storyToast.classList.remove('show', 'narrating');
      toastHideTimer = setTimeout(() => { storyToast.hidden = true; toastHideTimer = null; reevalIgnore(); }, 400);
    }
  }, 15000);
}

// Dispensar a prévia agora (botão direito): fecha na hora, cancela timers e devolve o mouse ao jogo.
function dismissToast() {
  if (!storyToast) return;
  toastNarrating = false;
  toastStreamDone = true;
  toastStopTyper();
  if (toastHideTimer) { clearTimeout(toastHideTimer); toastHideTimer = null; }
  storyToast.classList.remove('show', 'writing', 'done', 'narrating');
  storyToast.hidden = true;
  reevalIgnore();
}
if (storyToast) storyToast.addEventListener('contextmenu', (e) => { e.preventDefault(); dismissToast(); });

// arrastar a prévia (só quando posicionável, i.e., HUD ligado); persiste a posição escolhida
if (storyToast) storyToast.addEventListener('mousedown', (e) => {
  if (!storyToast.classList.contains('positionable')) return;
  e.preventDefault();
  const r = storyToast.getBoundingClientRect();
  const offX = e.clientX - r.left, offY = e.clientY - r.top;
  function move(ev) {
    const left = Math.max(0, Math.min(window.innerWidth - 60, ev.clientX - offX));
    const top = Math.max(0, Math.min(window.innerHeight - 30, ev.clientY - offY));
    storyToast.style.left = left + 'px'; storyToast.style.top = top + 'px'; storyToast.style.right = 'auto';
  }
  function up() { document.removeEventListener('mousemove', move); document.removeEventListener('mouseup', up); saveToastPos(); }
  document.addEventListener('mousemove', move); document.addEventListener('mouseup', up);
});

// Mostrador de quest arrastável (só com o HUD ligado); posição persistida.
function restoreAreaGuidePos() {
  if (!areaGuide) return;
  try {
    const p = JSON.parse(localStorage.getItem('agPos') || 'null');
    if (p && typeof p.left === 'number' && typeof p.top === 'number') {
      areaGuide.style.left = p.left + 'px'; areaGuide.style.top = p.top + 'px'; areaGuide.style.right = 'auto';
    }
  } catch {}
}
restoreAreaGuidePos();
if (areaGuide) areaGuide.addEventListener('mousedown', (e) => {
  if (!areaGuide.classList.contains('positionable')) return;
  e.preventDefault();
  const r = areaGuide.getBoundingClientRect();
  const offX = e.clientX - r.left, offY = e.clientY - r.top;
  function move(ev) {
    const left = Math.max(0, Math.min(window.innerWidth - 60, ev.clientX - offX));
    const top = Math.max(0, Math.min(window.innerHeight - 30, ev.clientY - offY));
    areaGuide.style.left = left + 'px'; areaGuide.style.top = top + 'px'; areaGuide.style.right = 'auto';
  }
  function up() {
    document.removeEventListener('mousemove', move); document.removeEventListener('mouseup', up);
    try { localStorage.setItem('agPos', JSON.stringify({ left: parseInt(areaGuide.style.left, 10) || 0, top: parseInt(areaGuide.style.top, 10) || 0 })); } catch {}
  }
  document.addEventListener('mousemove', move); document.addEventListener('mouseup', up);
});

// storyStart/chunk/done: a prévia (toast) sobre o jogo é independente e sempre roda; o livro
// (paginação/render) só trabalha com o painel aberto — fechado, a prévia cobre o ao vivo e o
// tomo é remontado do servidor ao reabrir. A passagem viva é acrescida ao FIM de storyEntries.
function storyStart(m) {
  toastShow(m && m.character);
  if (m && m.character) { setStoryChip(m.character); storyUpdateBand(m.character); storyLiveChar = m.character; }
  storyBuf = '';
  storyEntries = storyEntries.slice();
  storyEntries.push({ ts: Date.now(), location: (m && m.location) || '', text: '' });
  storyLiveIdx = storyEntries.length - 1;
  storyMode = 'live';
  storyAtNow = true;
  if (!storySpread || !isOpen('story')) return;
  storyShowTome(true);
  storyBuildBlocks();
  storyPaginateFrom(0);
  storyCur = Math.max(0, storySpreads.length - 1);
  storyRenderSpread(true);
}

function storyChunk(m) {
  if (storyLiveIdx < 0) storyStart({});
  toastChunk(m && m.text);
  storyBuf += (m && m.text) || '';
  storyEntries[storyLiveIdx].text = storyBuf;
  if (!storySpread || !isOpen('story') || storyLiveBlock < 0) return;
  // reconstrói SÓ o bloco vivo (uma passagem) e re-mede a cauda, coalescido por rAF
  storyBlocks[storyLiveBlock] = { html: storyPassageHtml(storyEntries[storyLiveIdx], storyLiveLead, true), live: true };
  storyScheduleRepaginate();
}

function storyDone() {
  toastDone();
  if (storyLiveIdx < 0) { storyMode = storyEntries.length ? 'history' : 'idle'; return; }
  storyEntries[storyLiveIdx].text = storyBuf;
  storyLiveIdx = -1; storyBuf = '';
  storyMode = 'history';
  if (!storySpread || !isOpen('story')) { storyLiveBlock = -1; return; }
  if (storyRepagRaf) { cancelAnimationFrame(storyRepagRaf); storyRepagRaf = 0; }
  const wasNow = storyAtNow;
  storyBuildBlocks();       // sem passagem viva → última passagem renderiza markdown, tira a pena
  storyPaginateFrom(0);
  storyCur = wasNow ? Math.max(0, storySpreads.length - 1) : Math.min(storyCur, storySpreads.length - 1);
  storyRenderSpread(true);
}

// ---- modal de onboarding da crônica (origem + tom) ----
function buildOnboard() {
  if (bgOpts) {
    bgOpts.innerHTML = '';
    for (const b of BACKGROUNDS) {
      const el = document.createElement('button');
      el.className = 'bg-opt';
      const name = document.createElement('span'); name.className = 'bg-name'; name.textContent = b.label;
      const desc = document.createElement('span'); desc.className = 'bg-desc'; desc.textContent = b.text;
      el.append(name, desc);
      el.addEventListener('click', () => {
        const on = el.classList.contains('sel');
        bgOpts.querySelectorAll('.bg-opt').forEach((x) => x.classList.remove('sel'));
        if (on) { selectedBgText = ''; }
        else { el.classList.add('sel'); selectedBgText = b.text; if (bgCustom) bgCustom.value = ''; }
      });
      bgOpts.appendChild(el);
    }
  }
  if (toneOpts) {
    toneOpts.innerHTML = '';
    for (const t of TONES) {
      const el = document.createElement('button');
      el.className = 'tone-opt';
      const name = document.createElement('span'); name.className = 'tone-name'; name.textContent = t.label;
      const ex = document.createElement('span'); ex.className = 'tone-ex'; ex.textContent = t.ex;
      el.append(name, ex);
      el.addEventListener('click', () => {
        toneOpts.querySelectorAll('.tone-opt').forEach((x) => x.classList.remove('sel'));
        el.classList.add('sel'); selectedTone = t.key;
        if (onbStart) onbStart.disabled = false;
      });
      toneOpts.appendChild(el);
    }
  }
  // Digitar uma origem própria sobrepõe (e desmarca) o preset.
  if (bgCustom) bgCustom.addEventListener('input', () => {
    if (bgCustom.value.trim()) { bgOpts && bgOpts.querySelectorAll('.bg-opt').forEach((x) => x.classList.remove('sel')); selectedBgText = ''; }
  });
  if (onbStart) onbStart.addEventListener('click', submitOnboard);
}

function openOnboard(character, cls) {
  pendingToneChar = character || null;
  selectedBgText = ''; selectedTone = null;
  if (bgCustom) bgCustom.value = '';
  if (bgOpts) bgOpts.querySelectorAll('.bg-opt').forEach((x) => x.classList.remove('sel'));
  if (toneOpts) toneOpts.querySelectorAll('.tone-opt').forEach((x) => x.classList.remove('sel'));
  if (onbStart) onbStart.disabled = true;
  if (toneChar) toneChar.textContent = character ? (cls ? `${character} · ${cls}` : character) : '—';
  if (toneModal) toneModal.hidden = false;
  reevalIgnore(); // modal abriu: captura o mouse já (bloqueia cliques no jogo atrás)
}

function submitOnboard() {
  if (!selectedTone || !pendingToneChar) return;
  const background = (bgCustom && bgCustom.value.trim()) || selectedBgText || '';
  sendMsg({ type: 'story-onboard', character: pendingToneChar, tone: selectedTone, background });
  if (toneModal) toneModal.hidden = true;
  pendingToneChar = null;
  reevalIgnore();
}

function renderCodexList() {
  codexList.innerHTML = '';
  if (!characters.length) {
    const hint = document.createElement('span');
    hint.className = 'hint'; hint.textContent = 'Nenhum personagem registrado ainda.';
    codexList.appendChild(hint);
    return;
  }
  for (const name of characters) {
    const chip = document.createElement('button');
    chip.className = 'chip'; chip.textContent = name;
    chip.addEventListener('click', () => {
      document.querySelectorAll('#codex-list .chip').forEach((c) => c.classList.remove('active'));
      chip.classList.add('active');
      askInto(codexAnswer, `Quem é ${name}? Responda em até 3 frases, sem spoiler além do meu ponto atual.`);
    });
    codexList.appendChild(chip);
  }
}

// ---- Cronologia: saga do mundo mesclada com a do jogador ----
function requestSaga() { sendMsg({ type: 'saga-timeline' }); }

// Cronologia ramificada: espinha do mundo (seletor) + palco fixo (ramo | conto).
const SG_GLYPH = { boss: '⚔', quest: '✦', death: '†', arrival: '⟡' };
function sgEsc(s) { return (s || '').replace(/[&<>"]/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c])); }

// Guia da área: nome + descrição + objetivos (chefes a matar) do mapa atual. Dado do jogo (WorldAreas).
function renderAreaGuide(m) {
  if (!areaGuide) return;
  const g = m.guide;
  if (!g || !g.name) { areaGuide.hidden = true; areaGuide.innerHTML = ''; return; }
  const act = g.act ? 'Ato ' + g.act + (g.level ? ' · nv ' + g.level : '') : '';
  let obj = '';
  if (g.town) obj = '<li class="ag-town">🏠 Cidade — descanse, reequipe e siga</li>';
  else if (g.bosses && g.bosses.length) obj = g.bosses.map(b => '<li class="ag-boss">⚔ Derrote ' + sgEsc(b) + '</li>').join('');
  else if (g.monsters && g.monsters.length) obj = '<li class="ag-mon">Espreitam aqui: ' + sgEsc(g.monsters.join(', ')) + '</li>';
  areaGuide.innerHTML =
    '<div class="ag-head"><span class="ag-name">' + sgEsc(g.name) + '</span>' + (act ? '<span class="ag-act">' + act + '</span>' : '') + '</div>' +
    (g.desc ? '<div class="ag-desc">' + sgEsc(g.desc) + '</div>' : '') +
    (obj ? '<ul class="ag-obj">' + obj + '</ul>' : '');
  areaGuide.hidden = false;
}

// Leitura OCR do painel do mapa (disparada ao apertar Tab no jogo). Echo pra validar a captura;
// some sozinha após um tempo pra não virar entulho na tela.
function renderMapOcr(m) {
  if (!mapOcr) return;
  const lines = Array.isArray(m.lines) ? m.lines : [];
  if (!lines.length) return;
  mapOcr.innerHTML =
    '<div class="mo-head">Mapa · OCR</div>' +
    '<ul class="mo-lines">' + lines.map(l => '<li>' + sgEsc(l) + '</li>').join('') + '</ul>';
  mapOcr.hidden = false;
  if (mapOcrTimer) clearTimeout(mapOcrTimer);
  mapOcrTimer = setTimeout(() => { mapOcr.hidden = true; mapOcr.innerHTML = ''; }, 12000);
}

// Sinergia por tags: perfil de tags do char + suportes/skills afins que ele não usa. As tags que
// batem com o perfil vêm destacadas; "validar" pede ao coach o ganho de DPS real.
function renderTagSynergy(m) {
  const sub = document.getElementById('tags-char-sub');
  if (sub) sub.textContent = m.character || '';
  const prof = document.getElementById('tags-profile');
  const profArr = m.profile || [];
  if (prof) {
    prof.innerHTML = profArr.length
      ? profArr.map((p) => `<span class="ab-tag ts-prof-tag">${escHtml(p.tag)}<span class="ts-count">${p.count}</span></span>`).join('')
      : '<span class="hint">sem gemas — faça login GGG no Assist e selecione o personagem.</span>';
  }
  renderTsList('tags-supports', m.supports || []);
  renderTsList('tags-skills', m.skills || []);
}
function renderTsList(id, items) {
  const el = document.getElementById(id); if (!el) return;
  if (!items.length) { el.innerHTML = '<span class="hint">—</span>'; return; }
  el.innerHTML = items.map((s) => {
    const matched = new Set((s.matched || []).map((t) => (t || '').toLowerCase()));
    const tags = (s.tags || []).map((t) =>
      `<span class="ab-tag${matched.has((t || '').toLowerCase()) ? ' ts-match' : ''}">${escHtml(t)}</span>`).join('');
    return `<div class="ab-gem ts-sug" data-gem="${escHtml(s.name)}">
      <div class="ab-gem-head"><span class="ab-gem-name">${escHtml(s.name)}</span>${s.type ? `<span class="ab-gem-lvl">${escHtml(s.type)}</span>` : ''}<button class="ts-validate" data-name="${escHtml(s.name)}" title="Pedir ao coach o ganho de DPS">validar</button></div>
      <div class="ab-tags">${tags}</div>
    </div>`;
  }).join('');
}
// "validar" (delegado): manda o coach avaliar a gema/suporte com a build atual e abre o Assist.
const tagsBody = document.getElementById('tags-body');
if (tagsBody) tagsBody.addEventListener('click', (e) => {
  const btn = e.target.closest('.ts-validate'); if (!btn) return;
  const name = btn.dataset.name || '';
  const q = `Vale a pena usar "${name}" na minha build atual? Se for suporte, confirme o ganho com optimize_supports; se for skill ativa, avalie a sinergia com calc_stats. Seja objetivo, com números de DPS.`;
  sendMsg({ type: 'assist', question: q });
  openWindow('assist');
});

// ============ Tooltip de gema (hover) — estilo do jogo, descrição sob demanda (poe2db + cache) ============
// Qualquer elemento com [data-gem] (id-slug OU nome) mostra a tooltip ao passar o mouse. Nome/tags vêm
// do catálogo; a descrição é buscada no serviço (poe2db, idioma do jogo) na 1ª vez e cacheada.
const gemDescCache = new Map();   // gem -> { name, kind, type, tags, text } (idioma fixo na sessão)
let gemHover = null;              // gema atualmente sob o cursor
const gemMouse = { x: 0, y: 0 };
const gemTip = document.createElement('div');
gemTip.className = 'gem-tip'; gemTip.hidden = true;
(function () {
  const st = document.createElement('style');
  st.textContent =
    '.gem-tip{position:fixed;z-index:5000;min-width:200px;max-width:360px;padding:9px 12px 10px;pointer-events:none;'
    + 'background:linear-gradient(180deg,oklch(0.13 0.012 60 / 0.98),oklch(0.09 0.01 60 / 0.98));'
    + 'border:1px solid var(--border-soft);box-shadow:0 8px 24px oklch(0.04 0.01 60 / .7);border-radius:2px;}'
    + '.gem-tip[hidden]{display:none;}'
    + '.gt-name{font-family:var(--f-display);font-size:14px;font-weight:700;text-align:center;letter-spacing:0.02em;color:oklch(0.85 0.11 195);}'
    + '.gt-name.support{color:oklch(0.85 0.08 150);}'
    + '.gt-tags{font-size:9.5px;text-align:center;color:var(--ink-dim);text-transform:uppercase;letter-spacing:0.07em;margin-top:2px;}'
    + '.gt-sep{height:1px;margin:7px -12px;background:linear-gradient(90deg,transparent,var(--gold-soft) 20%,var(--gold-soft) 80%,transparent);}'
    + '.gt-desc{font-size:12px;line-height:1.5;color:oklch(0.82 0.03 85);}'
    + '.gt-loading{font-size:11px;color:var(--ink-dim);font-style:italic;margin-top:4px;text-align:center;}';
  document.head.appendChild(st);
  document.body.appendChild(gemTip);
})();
function placeGemTip() {
  const w = gemTip.offsetWidth, h = gemTip.offsetHeight;
  let left = gemMouse.x + 14, top = gemMouse.y + 16;
  if (left + w > window.innerWidth - 8) left = gemMouse.x - w - 14;
  if (top + h > window.innerHeight - 8) top = gemMouse.y - h - 16;
  gemTip.style.left = Math.max(8, left) + 'px';
  gemTip.style.top = Math.max(8, top) + 'px';
}
function showGemTip(html) { gemTip.innerHTML = html; gemTip.hidden = false; placeGemTip(); }
function hideGemTip() { gemTip.hidden = true; }
function gemTipHtml(d) {
  const tagLine = [d.gemType, ...(d.tags || [])].filter(Boolean).join(', ');
  return `<div class="gt-name${d.kind === 'support' ? ' support' : ''}">${escHtml(d.name || d.gem || '')}</div>`
    + (tagLine ? `<div class="gt-tags">${escHtml(tagLine)}</div>` : '')
    + '<div class="gt-sep"></div>'
    + `<div class="gt-desc">${escHtml(d.text || 'Sem descrição disponível.')}</div>`;
}
document.addEventListener('mouseover', (e) => {
  const el = e.target.closest('[data-gem]'); if (!el) return;
  const gem = el.getAttribute('data-gem'); if (!gem) return;
  gemHover = gem;
  const cached = gemDescCache.get(gem);
  if (cached) { showGemTip(gemTipHtml(cached)); return; }
  // Feedback imediato: mostra o nome (do próprio elemento) + "carregando…" enquanto a descrição chega.
  const nm = ((el.querySelector('.ab-gem-name, .nm') || {}).textContent || gem).trim();
  showGemTip(`<div class="gt-name">${escHtml(nm)}</div><div class="gt-loading">carregando descrição…</div>`);
  sendMsg({ type: 'gem-desc', gem });
});
document.addEventListener('mouseout', (e) => {
  const el = e.target.closest('[data-gem]');
  if (el && el.getAttribute('data-gem') === gemHover) { gemHover = null; hideGemTip(); }
});
document.addEventListener('mousemove', (e) => { gemMouse.x = e.clientX; gemMouse.y = e.clientY; if (!gemTip.hidden) placeGemTip(); });
function onGemDesc(m) {
  gemDescCache.set(m.gem, m);
  if (gemHover === m.gem) showGemTip(gemTipHtml(m));
}

// ============ TAGS — Explorador (busca · grafo de correlação · arquétipos · cobertura · coach) ============
// Consome a msg WS `tag-catalog` (gems + cooccurrence + archetypes + glossary), computada pelo serviço.
let TC = null;
const EX_EXCL = new Set(['support', 'strength', 'dexterity', 'intelligence']);
const EXPL = { tags: [], mode: 'and', kind: 'all', unused: false, focus: null, sel: new Set(), profile: new Set(), universe: [] };

function renderTagCatalog(m) {
  TC = { gems: m.gems || [], cooccurrence: m.cooccurrence || {}, archetypes: m.archetypes || [], glossary: m.glossary || {} };
  EXPL.profile = new Set();
  TC.gems.forEach((g) => { if (g.used) (g.tags || []).forEach((t) => { if (!EX_EXCL.has((t || '').toLowerCase())) EXPL.profile.add(t); }); });
  EXPL.universe = Object.keys(TC.cooccurrence).sort();
  if (!EXPL.focus || !TC.cooccurrence[EXPL.focus]) {
    const prof = [...EXPL.profile].filter((t) => TC.cooccurrence[t]).sort((a, b) => TC.cooccurrence[b].count - TC.cooccurrence[a].count);
    EXPL.focus = prof[0] || [...EXPL.universe].sort((a, b) => TC.cooccurrence[b].count - TC.cooccurrence[a].count)[0] || null;
  }
  const empty = document.getElementById('ex-empty'), main = document.getElementById('ex-main');
  if (!TC.gems.length) { if (empty) empty.hidden = false; if (main) main.hidden = true; return; }
  if (empty) empty.hidden = true; if (main) main.hidden = false;
  explRenderAll();
}
function explFocusOf(t) {
  const info = TC && TC.cooccurrence[t]; if (!info) return [];
  const base = info.count || 1;
  return Object.entries(info.co || {}).map(([tag, n]) => ({ tag, n, pct: Math.round(n / base * 100) })).sort((a, b) => b.pct - a.pct);
}
const explEff = () => (EXPL.tags.length ? EXPL.tags : (EXPL.focus ? [EXPL.focus] : []));
function explResults() {
  const f = explEff(); if (!f.length) return [];
  return TC.gems.filter((g) => {
    if (EXPL.kind !== 'all' && g.kind !== EXPL.kind) return false;
    if (EXPL.unused && g.used) return false;
    return EXPL.mode === 'and' ? f.every((t) => g.tags.includes(t)) : f.some((t) => g.tags.includes(t));
  });
}
const explTagSpan = (t) => `<span class="${explEff().includes(t) || EXPL.profile.has(t) ? 'mt' : ''}" data-tag="${escHtml(t)}">${escHtml(t)}</span>`;
function explRenderList() {
  const r = explResults();
  document.getElementById('ex-count').textContent = `${r.length} gema${r.length === 1 ? '' : 's'} · ${EXPL.mode === 'and' ? 'todas as tags' : 'qualquer tag'}`;
  document.getElementById('ex-list').innerHTML = r.length ? r.map((g) => {
    const sel = EXPL.sel.has(g.id);
    const tags = (g.tags || []).filter((t) => !EX_EXCL.has((t || '').toLowerCase())).map(explTagSpan).join('');
    return `<div class="gem ${g.kind === 'support' ? '' : 'sk'} ${g.used ? 'have' : ''} ${sel ? 'on' : ''}" data-gem="${escHtml(g.id)}"><span class="sel">${sel ? '✓' : ''}</span><span class="nm" data-open="${escHtml(g.name)}">${escHtml(g.name)}</span>${g.used ? '<span class="ub">tem</span>' : ''}<span class="tgs">${tags}</span></div>`;
  }).join('') : `<div class="cover-txt">Nenhuma gema com essas tags${EXPL.unused ? ' que você já não use' : ''}. Tente OU, ou tire uma tag.</div>`;
}
const explRenderChips = () => { document.getElementById('tag-chips').innerHTML = EXPL.tags.map((t) => `<span class="tc">${escHtml(t)}<b data-del="${escHtml(t)}">✕</b></span>`).join(''); };
function explRenderSuggest() {
  const q = (document.getElementById('tag-input').value || '').trim().toLowerCase();
  const list = EXPL.universe.filter((t) => !EXPL.tags.includes(t) && (!q || t.toLowerCase().includes(q))).slice(0, 14);
  document.getElementById('tag-suggest').innerHTML = list.map((t) => `<span class="${EXPL.profile.has(t) ? 'mine' : ''}" data-add="${escHtml(t)}">${escHtml(t)}${EXPL.profile.has(t) ? ' ·' : ''}</span>`).join('');
}
function explRenderGraph() {
  document.getElementById('graph-focus').textContent = EXPL.focus || '—';
  const co = explFocusOf(EXPL.focus).slice(0, 8), W = 288, H = 250, cx = 144, cy = 120, R = 86;
  const max = Math.max(1, ...co.map((o) => o.pct));
  let edges = '', nodes = '';
  co.forEach((o, i) => {
    const a = (-90 + i * (360 / co.length)) * Math.PI / 180, x = cx + R * Math.cos(a), y = cy + R * Math.sin(a);
    const w = 1 + (o.pct / max) * 3.4, op = 0.22 + (o.pct / max) * 0.5;
    edges += `<line x1="${cx}" y1="${cy}" x2="${x.toFixed(1)}" y2="${y.toFixed(1)}" stroke="#c8a34a" stroke-opacity="${op.toFixed(2)}" stroke-width="${w.toFixed(1)}"/>`;
    const mine = EXPL.profile.has(o.tag), r = 5.5 + (o.pct / max) * 4, ly = y < cy ? y - r - 4 : y + r + 11;
    nodes += `<g class="gnode" data-tag="${escHtml(o.tag)}"><circle cx="${x.toFixed(1)}" cy="${y.toFixed(1)}" r="${r.toFixed(1)}" fill="${mine ? '#c8a34a' : '#0b0c10'}" stroke="${mine ? '#e6c86a' : '#24b7ad'}" stroke-width="1.4"/><text x="${x.toFixed(1)}" y="${ly.toFixed(1)}" text-anchor="middle" font-size="10" fill="${mine ? '#e6c86a' : '#c8c4ba'}">${escHtml(o.tag)} <tspan fill="#8a857a" font-size="8">${o.pct}%</tspan></text></g>`;
  });
  const cnode = EXPL.focus ? `<g class="gnode" data-tag="${escHtml(EXPL.focus)}"><circle cx="${cx}" cy="${cy}" r="17" fill="#e6c86a" stroke="#000" stroke-width="1.5"/><text x="${cx}" y="${cy + 4}" text-anchor="middle" font-size="10" font-weight="700" fill="#1a1206">${escHtml(EXPL.focus)}</text></g>` : '';
  document.getElementById('ex-graph').innerHTML = `<svg viewBox="0 0 ${W} ${H}">${edges}${cnode}${nodes}</svg>`;
}
function explRenderCover() {
  const f = EXPL.focus, info = f ? TC.cooccurrence[f] : null;
  const tot = info ? info.count : 0, have = f ? TC.gems.filter((g) => g.used && g.tags.includes(f)).length : 0;
  const pct = tot ? Math.round(have / tot * 100) : 0;
  document.getElementById('ex-cover').innerHTML = f
    ? `<div class="cover-bar"><i style="width:${pct}%"></i></div><div class="cover-txt">Você usa <b style="color:var(--gold)">${have}</b> das <b>${tot}</b> gemas <b>${escHtml(f)}</b> do catálogo (${pct}%).</div>`
    : '<span class="hint">—</span>';
}
const explRenderDetail = () => {
  const f = EXPL.focus;
  document.getElementById('ex-detail').innerHTML = f
    ? `<div class="detail-card"><div class="dn">${escHtml(f)}</div><div class="dd">${escHtml(TC.glossary[f] || 'Tag do catálogo de gemas.')}</div></div>`
    : '<span class="hint">—</span>';
};
function explRenderCoach() {
  const n = EXPL.sel.size, bar = document.getElementById('coach-bar');
  bar.classList.toggle('on', n > 0);
  if (n) bar.querySelector('.c-txt').innerHTML = `<b>${n}</b> gema${n === 1 ? '' : 's'} selecionada${n === 1 ? '' : 's'} — pergunte qual encaixa melhor.`;
}
const explRenderArch = () => { document.getElementById('arch-row').innerHTML = (TC.archetypes || []).map((a, i) => `<span class="arch" data-arch="${i}">${escHtml(a.tags.join(' · '))}<span class="n">${a.gemIds.length}</span></span>`).join(''); };
function explRenderAll() { explRenderArch(); explRenderChips(); explRenderSuggest(); explRenderList(); explRenderGraph(); explRenderCover(); explRenderDetail(); explRenderCoach(); }
function explAddTag(t) { if (!EXPL.tags.includes(t)) { EXPL.tags.push(t); EXPL.focus = t; } document.getElementById('tag-input').value = ''; explRenderAll(); }
function explDelTag(t) { EXPL.tags = EXPL.tags.filter((x) => x !== t); if (EXPL.focus === t) EXPL.focus = EXPL.tags[0] || EXPL.focus; explRenderAll(); }
function explSetFocus(t) { if (!TC || !TC.cooccurrence[t]) return; EXPL.focus = t; explRenderGraph(); explRenderCover(); explRenderDetail(); if (!EXPL.tags.length) explRenderList(); }
function explAskCoach(names) {
  names = (names || []).filter(Boolean); if (!names.length) return;
  const q = names.length === 1
    ? `Vale a pena usar "${names[0]}" na minha build atual? Se for suporte, confirme com optimize_supports; se for skill, avalie a sinergia com calc_stats. Objetivo, com números de DPS.`
    : `Destas gemas, qual encaixa melhor na minha build atual e por quê? ${names.map((n) => `"${n}"`).join(', ')}. Compare com números (DPS/defesa).`;
  sendMsg({ type: 'assist', question: q });
  openWindow('assist');
}
(function explSetup() {
  const root = document.getElementById('tags-explorer'); if (!root) return;
  document.querySelectorAll('#win-tags .tab').forEach((b) => b.addEventListener('click', () => {
    document.querySelectorAll('#win-tags .tab').forEach((x) => x.classList.toggle('on', x === b));
    document.querySelectorAll('#win-tags .tabpane').forEach((p) => p.classList.toggle('on', p.dataset.pane === b.dataset.tab));
  }));
  root.addEventListener('click', (e) => {
    if (!TC) return;
    const arch = e.target.closest('.arch'); if (arch) { const a = TC.archetypes[+arch.dataset.arch]; if (a) { EXPL.tags = [...a.tags]; EXPL.focus = a.tags[0]; explRenderAll(); } return; }
    const add = e.target.closest('[data-add]'); if (add) { explAddTag(add.dataset.add); return; }
    const del = e.target.closest('[data-del]'); if (del) { explDelTag(del.dataset.del); return; }
    const mode = e.target.closest('.ex-mode button'); if (mode) { EXPL.mode = mode.dataset.mode; root.querySelectorAll('.ex-mode button').forEach((x) => x.classList.toggle('on', x === mode)); explRenderList(); return; }
    const kind = e.target.closest('.ex-facets .fg button'); if (kind) { EXPL.kind = kind.dataset.kind; root.querySelectorAll('.ex-facets .fg button').forEach((x) => x.classList.toggle('on', x === kind)); explRenderList(); return; }
    const selb = e.target.closest('.gem .sel'); if (selb) { const id = selb.closest('.gem').dataset.gem; EXPL.sel.has(id) ? EXPL.sel.delete(id) : EXPL.sel.add(id); explRenderList(); explRenderCoach(); return; }
    const tag = e.target.closest('.gem .tgs span, .gnode'); if (tag && tag.dataset.tag) { explSetFocus(tag.dataset.tag); return; }
    const open = e.target.closest('.nm[data-open]'); if (open) { explAskCoach([open.dataset.open]); return; }
  });
  const inp = document.getElementById('tag-input');
  if (inp) {
    inp.addEventListener('input', () => { if (TC) explRenderSuggest(); });
    inp.addEventListener('keydown', (e) => { if (e.key === 'Enter' && TC) { const q = e.target.value.trim().toLowerCase(); const mt = EXPL.universe.find((t) => t.toLowerCase() === q) || EXPL.universe.find((t) => !EXPL.tags.includes(t) && t.toLowerCase().includes(q)); if (mt) explAddTag(mt); } });
  }
  const un = document.getElementById('ex-unused'); if (un) un.addEventListener('change', (e) => { EXPL.unused = e.target.checked; explRenderList(); });
  const cg = document.getElementById('coach-go'); if (cg) cg.addEventListener('click', () => { explAskCoach([...EXPL.sel].map((id) => { const g = TC && TC.gems.find((x) => x.id === id); return g ? g.name : null; })); });
})();

// Anais: sub-nav do miolo (Eventos / Diário / Codex) — a espinha e a ask-bar ficam sempre visíveis.
(function anaisNav() {
  const win = document.getElementById('win-anais'); if (!win) return;
  win.querySelectorAll('.an-tab').forEach((b) => b.addEventListener('click', () => {
    win.querySelectorAll('.an-tab').forEach((x) => x.classList.toggle('on', x === b));
    win.querySelectorAll('.an-view').forEach((v) => v.classList.toggle('on', v.dataset.view === b.dataset.view));
  }));
})();

function renderSaga(m) {
  if (!sagaSpine) return;
  sagaActs = m.acts || [];
  sagaSpine.innerHTML = '';
  if (!sagaActs.length) {
    sagaSpine.innerHTML = '<span class="hint">jogue um pouco — a cronologia se preenche conforme você avança.</span>';
    if (sagaEvents) sagaEvents.innerHTML = ''; if (sagaRead) sagaRead.innerHTML = '';
    return;
  }
  sagaActs.forEach((a, i) => {
    const st = document.createElement('div');
    st.className = 'sg-station' + (a.locked ? ' locked' : '') + (a.current ? ' current' : '');
    if (a.current) { const h = document.createElement('div'); h.className = 'sg-here'; h.textContent = 'você está aqui'; st.appendChild(h); }
    const tag = document.createElement('div'); tag.className = 'sg-act'; tag.textContent = a.locked ? 'selado' : a.label; st.appendChild(tag);
    const node = document.createElement(a.locked ? 'div' : 'button'); node.className = 'sg-node'; if (!a.locked) node.type = 'button';
    node.innerHTML = '<span class="sg-dot"></span>'; st.appendChild(node);
    const t = document.createElement('div'); t.className = 'sg-title'; t.textContent = a.title; st.appendChild(t);
    const n = (a.events || []).length;
    if (!a.locked && n) { const c = document.createElement('div'); c.className = 'sg-count'; c.textContent = n + (n === 1 ? ' momento' : ' momentos'); st.appendChild(c); }
    if (!a.locked) node.addEventListener('click', () => sagaSelectAct(i));
    sagaSpine.appendChild(st);
  });
  // abre no ato atual (ou no último não-selado) para o palco nunca ficar vazio
  let cur = sagaActs.findIndex(a => a.current);
  if (cur < 0) for (let k = 0; k < sagaActs.length; k++) if (!sagaActs[k].locked) cur = k;
  if (cur >= 0) sagaSelectAct(cur);
}

function sagaSelectAct(i) {
  sagaActive = i; sagaEvent = -1;
  [...sagaSpine.children].forEach((n, idx) => n.classList.toggle('active', idx === i));
  sagaRenderEvents(); sagaRenderRead();
}

function sagaRenderEvents() {
  if (!sagaEvents) return;
  const a = sagaActs[sagaActive]; const evs = a.events || [];
  sagaEvents.innerHTML = '<p class="saga-lane">' + sgEsc(a.label) + ' · sua jornada</p>';
  if (!evs.length) { const e = document.createElement('p'); e.className = 'hint'; e.textContent = 'nenhum marco registrado neste ato ainda.'; sagaEvents.appendChild(e); return; }
  const list = document.createElement('div'); list.className = 'sg-vlist';
  evs.forEach((ev, j) => {
    const el = document.createElement('button'); el.type = 'button'; el.className = 'sg-ev ' + ev.kind;
    el.innerHTML = '<span class="sg-ev-g ' + ev.kind + '">' + (SG_GLYPH[ev.kind] || '•') + '</span>' +
      '<span><span class="st">' + sgEsc(ev.title) + '</span></span>';
    el.addEventListener('click', () => {
      sagaEvent = j;
      list.querySelectorAll('.sg-ev.sel').forEach(n => n.classList.remove('sel'));
      el.classList.add('sel'); sagaRenderRead();
    });
    list.appendChild(el);
  });
  sagaEvents.appendChild(list);
}

function sagaRenderRead() {
  if (!sagaRead) return;
  const a = sagaActs[sagaActive];
  if (sagaEvent < 0) {
    sagaRead.innerHTML = '<div class="saga-crumb">' + sgEsc(a.label) + ' · o mundo</div>' +
      '<div class="saga-rtitle">' + sgEsc(a.title) + '</div>' +
      '<div class="saga-lead">' + sgEsc(a.world || '—') + '</div>' +
      ((a.events || []).length ? '<div class="saga-prompt">Toque num momento seu, à esquerda, para ler o conto.</div>' : '');
  } else {
    const ev = a.events[sagaEvent]; const tale = (ev.tale || '').trim();
    sagaRead.innerHTML = '<div class="saga-crumb">' + sgEsc(a.label) + ' › <span class="ev">' + (SG_GLYPH[ev.kind] || '') + ' ' + sgEsc(ev.title) + '</span></div>' +
      '<div class="saga-rtitle">' + sgEsc(ev.title) + '</div>' +
      (tale ? '<div class="saga-tale">' + sgEsc(tale) + '</div>'
            : '<div class="saga-prompt">Este momento ainda não tem uma passagem narrada — jogue mais e a crônica escreve.</div>');
  }
}
// Crônica: abrir pasta / exportar
if (storyOpenFolder && window.companion.chronicleOpenFolder)
  storyOpenFolder.addEventListener('click', () => window.companion.chronicleOpenFolder());
if (storyExport && window.companion.chronicleExport)
  storyExport.addEventListener('click', async () => {
    const r = await window.companion.chronicleExport(hudChar);
    const label = storyExport.textContent;
    storyExport.textContent = (r && r.ok) ? '✓ exportada' : ('⚠ ' + ((r && r.message) || 'erro'));
    setTimeout(() => { storyExport.textContent = label; }, 2200);
  });

// ---- Trade: cotações, minhas listagens, sugestões do assistente ----
function renderTradeCurrencies(m) {
  if (!tradeCurrencies) return;
  if (m.error) { tradeCurrencies.innerHTML = ''; const e = document.createElement('div'); e.className = 'trade-err'; e.textContent = m.error; tradeCurrencies.appendChild(e); return; }
  tradeCurrencies.innerHTML = '';
  const items = m.items || [];
  tradeCur = items;
  if (!items.length) { tradeCurrencies.innerHTML = '<span class="hint">sem cotações.</span>'; return; }
  // cabeçalho
  for (const h of ['Moeda', 'Exalted', 'Divine']) {
    const el = document.createElement('span'); el.className = 'trade-cur-hd'; el.textContent = h;
    if (h !== 'Moeda') el.style.textAlign = 'right';
    tradeCurrencies.appendChild(el);
  }
  for (const it of items) {
    const n = document.createElement('span'); n.className = 'trade-cur-name'; n.textContent = it.name;
    const v = document.createElement('span'); v.className = 'trade-cur-val'; v.textContent = fmtNum(it.value);
    const d = document.createElement('span'); d.className = 'trade-cur-div'; d.textContent = fmtNum(it.divine);
    tradeCurrencies.append(n, v, d);
  }
  populateConverter(items);
}
function fmtEx(v) { return fmtNum(v) + ' ex'; }
function fmtNum(v) {
  if (typeof v !== 'number') return '—';
  if (v >= 1000) return Math.round(v).toLocaleString('pt-BR');
  if (v >= 1) return v.toFixed(1);
  return v.toFixed(3);
}

// ---- conversor de moedas (usa o valor em Exalted como base comum) ----
function populateConverter(items) {
  if (!convFrom || !convTo) return;
  const prevFrom = convFrom.value, prevTo = convTo.value;
  const opts = items.map((it) => `<option value="${escapeHtml(it.name)}">${escapeHtml(it.name)}</option>`).join('');
  convFrom.innerHTML = opts; convTo.innerHTML = opts;
  // defaults: Divine -> Exalted (o que o player mais converte)
  convFrom.value = prevFrom || (items.find((i) => i.name === 'Divine Orb') ? 'Divine Orb' : items[0]?.name || '');
  convTo.value = prevTo || (items.find((i) => i.name === 'Exalted Orb') ? 'Exalted Orb' : items[0]?.name || '');
  convert();
}
function convert() {
  if (!convResult) return;
  const from = tradeCur.find((i) => i.name === convFrom.value);
  const to = tradeCur.find((i) => i.name === convTo.value);
  const amt = parseFloat(convAmount.value);
  if (!from || !to || !to.value || !isFinite(amt)) { convResult.textContent = '—'; return; }
  convResult.textContent = fmtNum((amt * from.value) / to.value);
}

// Um item de trade (nome · preço · mods · copiar whisper). Reusado por listagens e sugestões.
function makeTradeItem(it) {
  const el = document.createElement('div'); el.className = 'trade-item';
  const top = document.createElement('div'); top.className = 'trade-item-top';
  const nm = document.createElement('span'); nm.className = 'trade-item-name'; nm.textContent = it.item_name || '?';
  const pr = document.createElement('span'); pr.className = 'trade-item-price'; pr.textContent = it.price || 's/ preço';
  top.append(nm, pr); el.appendChild(top);
  const mods = (it.mods || []).filter(Boolean);
  if (mods.length) { const md = document.createElement('div'); md.className = 'trade-item-mods'; md.textContent = mods.join(' · '); el.appendChild(md); }
  if (it.whisper) {
    const act = document.createElement('div'); act.className = 'trade-item-actions';
    const b = document.createElement('button'); b.className = 'trade-copy'; b.textContent = 'copiar whisper';
    b.addEventListener('click', () => {
      if (window.companion && window.companion.clipboardWrite) window.companion.clipboardWrite(it.whisper);
      b.textContent = '✓ copiado'; setTimeout(() => { b.textContent = 'copiar whisper'; }, 1500);
    });
    act.appendChild(b); el.appendChild(act);
  }
  return el;
}

function renderTradeList(container, m, emptyMsg) {
  if (!container) return;
  container.innerHTML = '';
  if (m.error) { const e = document.createElement('div'); e.className = 'trade-err'; e.textContent = m.error; container.appendChild(e); return; }
  const listings = m.listings || [];
  if (m.searchUrl) {
    const a = document.createElement('a'); a.className = 'ext-link'; a.dataset.href = m.searchUrl; a.textContent = 'abrir a busca no site ↗';
    const wrap = document.createElement('div'); wrap.style.marginBottom = '8px'; wrap.appendChild(a); container.appendChild(wrap);
  }
  if (!listings.length) { const h = document.createElement('span'); h.className = 'hint'; h.textContent = emptyMsg; container.appendChild(h); return; }
  for (const it of listings) container.appendChild(makeTradeItem(it));
}
function renderTradeListings(m) { renderTradeList(tradeListings, m, 'nenhum item seu à venda no momento.'); }
function renderTradeLatest(m) {
  renderTradeList(tradeLatest, m, 'peça um upgrade no Assist — os itens aparecem aqui.');
  if (tradeLatest && m.median) {
    const md = document.createElement('div'); md.className = 'trade-median';
    md.textContent = `Mediana (preço real de mercado): ${m.median} — os mais baratos podem ser isca.`;
    tradeLatest.insertBefore(md, tradeLatest.firstChild);
  }
  if (tradeLatest && m.ts) { const t = document.createElement('div'); t.className = 'trade-updated'; const d = new Date(m.ts); t.textContent = isNaN(d) ? '' : 'atualizado ' + d.toLocaleString('pt-BR'); tradeLatest.appendChild(t); }
}
if (tradeCurRefresh) tradeCurRefresh.addEventListener('click', () => sendMsg({ type: 'trade-currencies' }));
if (convAmount) convAmount.addEventListener('input', convert);
if (convFrom) convFrom.addEventListener('change', convert);
if (convTo) convTo.addEventListener('change', convert);
if (tradeListRefresh) tradeListRefresh.addEventListener('click', () => { if (tradeListings) tradeListings.innerHTML = '<span class="hint">buscando…</span>'; sendMsg({ type: 'trade-listings' }); });

// ---- asking ----
function askInto(target, question) {
  if (streaming) return;
  if (!ws || ws.readyState !== WebSocket.OPEN) {
    target.className = 'answer error';
    target.textContent = '⚠ serviço offline.';
    return;
  }
  streamTarget = target;
  streamIsAssist = false;
  sendMsg({ type: 'ask', question, model });
}

function lockInput(locked) {
  q.disabled = locked; send.disabled = locked;
  if (assistQ) assistQ.disabled = locked;
  if (assistSend) { assistSend.disabled = locked; assistSend.textContent = locked ? 'Analisando…' : 'Analisar'; }
}

// ---- Assist: chat (histórico rolável por personagem) ----
function assistScrollEnd() {
  // só o histórico rola (a barra + a caixa de pergunta ficam fixas); vai pro fim (mais recente)
  if (assistChat) assistChat.scrollTop = assistChat.scrollHeight;
}
function assistClearChat() {
  if (!assistChat) return;
  assistChat.innerHTML = '';
  currentTurn = null; streamIsAssist = false;
  if (assistEmpty) assistEmpty.hidden = false;
}
function makeQBubble(question) {
  const qEl = document.createElement('div'); qEl.className = 'chat-q';
  const mark = document.createElement('span'); mark.className = 'chat-q-mark'; mark.textContent = '❯';
  const tx = document.createElement('span'); tx.className = 'chat-q-text'; tx.textContent = question;
  qEl.append(mark, tx);
  return qEl;
}
// Cria um turn novo (pergunta + área de ferramentas + resposta) e o torna o turn corrente.
function assistNewTurn(question) {
  if (assistEmpty) assistEmpty.hidden = true;
  const turn = document.createElement('div'); turn.className = 'chat-turn';
  const activityEl = document.createElement('div'); activityEl.className = 'chat-activity activity';
  const answerEl = document.createElement('div'); answerEl.className = 'chat-a answer placeholder';
  turn.append(makeQBubble(question), activityEl, answerEl);
  assistChat.appendChild(turn);
  currentTurn = { activityEl, answerEl, raw: '', stepRows: [], stepTotal: 0 };
  assistScrollEnd();
  return currentTurn;
}
// Renderiza o histórico salvo do personagem (perguntas + respostas em markdown).
function renderAssistHistory(m) {
  if (!assistChat) return;
  assistChat.innerHTML = '';
  currentTurn = null; streamIsAssist = false;
  const turns = m.turns || [];
  for (const t of turns) {
    const turn = document.createElement('div'); turn.className = 'chat-turn';
    const answerEl = document.createElement('div'); answerEl.className = 'chat-a answer md';
    answerEl.innerHTML = renderMd(t.answer);
    turn.append(makeQBubble(t.question), answerEl);
    assistChat.appendChild(turn);
  }
  if (assistEmpty) assistEmpty.hidden = turns.length > 0;
  assistScrollEnd();
}
// ---- Assist: etapas ao vivo (no turn corrente; só as N últimas ficam visíveis) ----
function assistAddStep(text) {
  if (!currentTurn) return;
  const t = currentTurn;
  const prev = t.stepRows[t.stepRows.length - 1];
  if (prev) { prev.classList.remove('run'); prev.classList.add('done'); }
  const row = document.createElement('div');
  row.className = 'act-step run';
  const mark = document.createElement('span'); mark.className = 'act-mark';
  const name = document.createElement('span'); name.className = 'act-name'; name.textContent = text;
  row.append(mark, name);
  t.activityEl.appendChild(row);
  t.stepRows.push(row);
  t.stepTotal++;
  while (t.stepRows.length > ASSIST_STEPS_VISIBLE) t.stepRows.shift().remove();
  assistScrollEnd();
}
function assistFinishActivity() {
  if (!currentTurn) return;
  const t = currentTurn;
  const prev = t.stepRows[t.stepRows.length - 1];
  if (prev) { prev.classList.remove('run'); prev.classList.add('done'); }
  if (t.stepTotal) {
    t.activityEl.innerHTML =
      `<span class="act-summary">${t.stepTotal} ferramentas consultadas · fundamentado na sua build</span>`;
  } else {
    t.activityEl.remove();
  }
  t.stepRows = []; t.stepTotal = 0;
}

// ---- Assist: renderização rica por blocos (contrato assist-blocks) ----
// O modelo termina a resposta com um envelope ```json {mode,blocks}; o serviço extrai e manda
// assist-blocks {turnId,envelope}. Aqui trocamos o markdown daquele turno pela renderização rica.
// Tokens {{id}} viram tooltip da gema/suporte, resolvido contra o catálogo TC (tag-catalog).
const AB_DESLUG = (id) => String(id || '').replace(/-/g, ' ').replace(/\b\w/g, (c) => c.toUpperCase());
const abEntity = (id) => ((TC && TC.gems) ? TC.gems.find((g) => g.id === id) : null);
function abTok(text) {
  return escHtml(String(text == null ? '' : text)).replace(/\{\{([\w-]+)\}\}/g, (mm, id) => {
    const e = abEntity(id);
    return e ? `<span class="tok" data-tok="${escHtml(id)}">${escHtml(e.name)}</span>` : escHtml(AB_DESLUG(id));
  });
}
function abRef(v) {
  if (v && typeof v === 'object' && v.text != null) return escHtml(v.text);
  const e = abEntity(v);
  return e ? `<span class="tok" data-tok="${escHtml(v)}">${escHtml(e.name)}</span>` : escHtml(AB_DESLUG(v || '?'));
}
const AB_ALLOW = { coaching: ['verdict', 'prose', 'swap', 'table', 'note'], market: ['prose', 'item', 'note'], lore: ['prose', 'note'] };
function abBlock(b, mode) {
  if (!b || !b.type) return '';
  if (!(AB_ALLOW[mode] || []).includes(b.type)) return `<p class="blk-prose">${abTok(b.text || '')}</p>`;
  switch (b.type) {
    case 'verdict': return `<div class="blk-verdict">${abTok(b.text)}</div>`;
    case 'prose': return abTok(b.text).split(/\n\n+/).map((p) => `<p class="blk-prose">${p}</p>`).join('');
    case 'note': { const ic = { info: 'ⓘ', warn: '⚠', spoiler: '❢' }[b.tone] || 'ⓘ'; return `<div class="blk-note ${b.tone || 'info'}"><span class="i">${ic}</span><span>${abTok(b.text)}</span></div>`; }
    case 'swap': {
      const deltas = (b.deltas || []).map((d) => {
        const dir = d.dir === 'up' ? 'up' : d.dir === 'down' ? 'down' : '';
        const before = d.before != null ? `<span class="b4">${escHtml(d.before)}</span>` : '';
        const note = d.note ? `<span class="note">${escHtml(d.note)}</span>` : '';
        return `<div class="blk-delta ${dir}"><span class="lab">${abTok(d.label)}</span><span class="val">${before}<span class="to">${escHtml(d.after)}</span>${note}</span></div>`;
      }).join('');
      const neg = /^-/.test(b.tag || '');
      const tag = b.tag ? `<span class="blk-swap-tag ${neg ? 'neg' : ''}">${escHtml(b.tag)}</span>` : '';
      const why = b.why ? `<div class="blk-why">${abTok(b.why)}</div>` : '';
      return `<div class="blk-swap"><div class="blk-swap-head">${abRef(b.from)}<span class="arw">→</span>${abRef(b.to)}${tag}</div>${deltas ? `<div>${deltas}</div>` : ''}${why}</div>`;
    }
    case 'item': {
      const e = b.ref ? abEntity(b.ref) : null;
      const rar = b.rarity || 'rare';
      const name = (b.ref && e) ? `<span class="blk-item-name tok" data-tok="${escHtml(b.ref)}">${escHtml(e.name)}</span>` : `<span class="blk-item-name">${escHtml(b.name || 'Item')}</span>`;
      const mods = (b.mods || []).map((mm) => `<li>${escHtml(mm)}</li>`).join('');
      const price = b.price ? `<span class="blk-item-price">${escHtml(b.price)}</span>` : '';
      const acts = (b.actions || []).map((a) => {
        if (a.action === 'copy_whisper' && b.whisper) return `<button class="blk-copy" data-w="${escHtml(b.whisper)}">${escHtml(a.label)}</button>`;
        if (a.action === 'open_trade' && b.tradeUrl) return `<a class="ext-link" data-href="${escHtml(b.tradeUrl)}">${escHtml(a.label)} ↗</a>`;
        return '';
      }).join('');
      return `<div class="blk-item ${rar}"><div class="blk-item-head">${name}${price}</div>${mods ? `<ul class="blk-item-mods">${mods}</ul>` : ''}${acts ? `<div class="blk-item-actions">${acts}</div>` : ''}</div>`;
    }
    case 'table': {
      const cols = (b.cols || []).map((c) => `<th>${escHtml(c)}</th>`).join('');
      const rows = (b.rows || []).map((r) => `<tr>${(r || []).map((c) => `<td>${abTok(c)}</td>`).join('')}</tr>`).join('');
      return `<table class="blk-table">${b.title ? `<caption>${escHtml(b.title)}</caption>` : ''}<thead><tr>${cols}</tr></thead><tbody>${rows}</tbody></table>`;
    }
    default: return `<p class="blk-prose">${abTok(b.text || '')}</p>`;
  }
}
function assistBlocksHTML(env) {
  if (!env || !Array.isArray(env.blocks)) return null;
  const mode = env.mode || 'coaching';
  return env.blocks.map((b) => abBlock(b, mode)).join('');
}
// Extrai o envelope {mode,blocks} do texto da resposta (com ```json, sem fence, ou prosa+JSON).
// Torna o front independente da msg assist-blocks: se o modelo mandou o JSON, a gente renderiza.
function extractEnvelope(raw) {
  if (!raw) return null;
  const ok = (o) => (o && typeof o === 'object' && o.mode && Array.isArray(o.blocks)) ? o : null;
  const tryParse = (s) => { try { return ok(JSON.parse(s)); } catch { return null; } };
  const nofence = String(raw).replace(/```(?:json)?/gi, '').trim();
  let o = tryParse(nofence); if (o) return o;                 // resposta é só o envelope
  const i = nofence.indexOf('{'), j = nofence.lastIndexOf('}');
  if (i >= 0 && j > i) { o = tryParse(nofence.slice(i, j + 1)); if (o) return o; } // prosa + JSON no fim
  return null;
}
// Remove o envelope (fence + objeto) do markdown de fallback pra não vazar JSON na tela.
function stripEnvelope(raw) {
  const s = String(raw || '').replace(/```json[\s\S]*?```\s*$/i, '').replace(/```[\s\S]*?```\s*$/i, '').trim();
  return s || String(raw || '');
}
function renderAssistBlocks(m) {
  if (!assistChat) return;
  const html = assistBlocksHTML(m.envelope); if (html == null) return; // envelope inválido → mantém markdown
  let el = null;
  if (currentTurn && currentTurn.turnId === m.turnId) el = currentTurn.answerEl;
  if (!el && m.turnId) el = assistChat.querySelector('.chat-a[data-turn-id="' + m.turnId + '"]');
  if (!el) { const all = assistChat.querySelectorAll('.chat-a'); el = all[all.length - 1]; }
  if (!el) return;
  el.className = 'chat-a answer blocks';
  el.innerHTML = html;
  if (currentTurn) currentTurn.blocksRendered = true;
  assistScrollEnd();
}
// tooltip da entidade (hover em .tok) — resolvido contra o catálogo TC
const abTT = document.createElement('div'); abTT.id = 'assist-tt'; document.body.appendChild(abTT);
function abPosTT(x, y) {
  const w = abTT.offsetWidth, h = abTT.offsetHeight; let nx = x + 15, ny = y + 15;
  if (nx + w > window.innerWidth - 8) nx = x - w - 15;
  if (ny + h > window.innerHeight - 8) ny = y - h - 15;
  abTT.style.left = Math.max(8, nx) + 'px'; abTT.style.top = Math.max(8, ny) + 'px';
}
function abShowTT(id, x, y) {
  const e = abEntity(id); if (!e) return;
  const tags = (e.tags || []).filter((t) => !EX_EXCL.has((t || '').toLowerCase())).map((t) => `<span>${escHtml(t)}</span>`).join('');
  abTT.innerHTML = `<div class="tt-name">${escHtml(e.name)}</div><div class="tt-sub">${escHtml(e.kind === 'support' ? 'Gema de Suporte' : 'Gema de Habilidade')}${e.type ? ' · ' + escHtml(e.type) : ''}</div>${tags ? `<div class="tt-tags">${tags}</div>` : ''}`;
  abTT.classList.add('on'); abPosTT(x, y);
}
if (assistChat) {
  assistChat.addEventListener('mouseover', (e) => { const t = e.target.closest('.tok[data-tok]'); if (t) abShowTT(t.dataset.tok, e.clientX, e.clientY); });
  assistChat.addEventListener('mousemove', (e) => { if (abTT.classList.contains('on')) abPosTT(e.clientX, e.clientY); });
  assistChat.addEventListener('mouseout', (e) => { if (e.target.closest('.tok[data-tok]')) abTT.classList.remove('on'); });
  assistChat.addEventListener('click', (e) => {
    const c = e.target.closest('.blk-copy'); if (c && !c.dataset.done) {
      if (window.companion && window.companion.clipboardWrite) window.companion.clipboardWrite(c.dataset.w || '');
      c.dataset.done = '1'; const tx = c.textContent; c.textContent = '✓ copiado'; setTimeout(() => { c.textContent = tx; c.dataset.done = ''; }, 1500);
    }
  });
}

// ---- Assist (coaching) ----

function renderAssistStatus(m) {
  if (!m.mcp) {
    assistChip.className = 'assist-chip none';
    assistChip.textContent = '⚠ engine do PoB não configurado (.mcp.json)';
    return;
  }
  const chosen = m.character?.name || hudChar;
  if (chosen) {
    assistChip.className = 'assist-chip';
    assistChip.textContent = m.character
      ? `Analisando: ${m.character.name} · ${m.character.cls}`
      : `Analisando: ${chosen}`;
  } else {
    assistChip.className = 'assist-chip none';
    assistChip.textContent = m.login
      ? 'Escolha o personagem na faixa “Agora” ↑ (ou cole um código)'
      : 'Sem login GGG — cole um share code / link da build';
  }
}

// Núcleo do Assist: abre um turn (com o rótulo 'bubble' no balão) e envia 'question' pro agente.
// bubble pode ser um rótulo curto (ex.: "Avaliar item copiado") enquanto question leva o texto cheio.
function runAssist({ question, bubble = null, code = null, reset = false, source = null, status = '▸ conjurando análise…' }) {
  if (streaming) return;
  if (!ws || ws.readyState !== WebSocket.OPEN) {
    const turn = assistNewTurn('(serviço offline)');
    turn.answerEl.className = 'chat-a answer error';
    turn.answerEl.textContent = '⚠ serviço offline.';
    currentTurn = null;
    return;
  }
  const turn = assistNewTurn(bubble || question);
  turn.answerEl.textContent = status;
  streamTarget = turn.answerEl;
  streamIsAssist = true;
  const msg = { type: 'assist', question };
  if (code) msg.code = code;
  if (reset) msg.reset = true;
  if (source) msg.source = source; // medidor de tokens: 'trade' (item eval) vs 'assist' (coaching)
  sendMsg(msg);
}

function askAssist(reset = false) {
  let question = assistQ.value.trim();
  if (!question) {
    if (!reset) return;
    question = 'Reanalise minha build atual do zero e aponte a maior fraqueza.';
  }
  runAssist({ question, code: assistCode.value.trim() || null, reset,
    status: reset ? '▸ reimportando do zero' : '▸ conjurando análise…' });
}

// ---- render do item no estilo tooltip do jogo (cores por raridade + layout de seções) ----
const RARITY_COLORS = {
  normal: '#c8c8c8', magic: '#8888ff', rare: '#ffff77', unique: '#af6025',
  gem: '#1ba29b', currency: '#aa9e82', quest: '#4ae63a', relic: '#82ad6a',
};
// rótulos que são PROPRIEDADE/REQUISITO (rótulo apagado + valor branco), não mod.
const PROP_LABEL = /^(Physical|Fire|Cold|Lightning|Chaos|Elemental) Damage|^(Critical Hit Chance|Critical Strike Chance|Attacks per Second|Reload Time|Weapon Range|Armour|Evasion Rating|Energy Shield|Block|Spirit|Quality|Requirements|Level|Str|Dex|Int|Strength|Dexterity|Intelligence|Sockets|Item Level|Stack Size|Limited to|Radius|Requires|Rune)\b/i;

function escHtml(s) { return (s || '').replace(/[&<>]/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;' }[c])); }

// Recebe o texto do clipboard do PoE2 e devolve HTML no visual do tooltip do jogo.
function renderItemTooltip(raw) {
  const text = (raw || '').replace(/\r/g, '').trim();
  if (!text) return '';
  const lines = text.split('\n');
  let rarity = 'normal';
  for (const l of lines.slice(0, 5)) { const m = /^Rarity:\s*(\w+)/i.exec(l.trim()); if (m) { rarity = m[1].toLowerCase(); break; } }
  const rc = RARITY_COLORS[rarity] || RARITY_COLORS.normal;

  const blocks = []; let cur = [];
  for (const l of lines) { if (/^-{3,}$/.test(l.trim())) { blocks.push(cur); cur = []; } else cur.push(l); }
  if (cur.length) blocks.push(cur);

  const out = [];
  blocks.forEach((blk, bi) => {
    if (bi === 0) {
      const cls = (blk.find((l) => /^Item Class:/i.test(l.trim())) || '').replace(/^Item Class:\s*/i, '').trim();
      const names = blk.map((l) => l.trim()).filter((l) => l && !/^(Item Class|Rarity):/i.test(l));
      out.push(`<div class="it-head" style="--rc:${rc}">`);
      names.forEach((n) => out.push(`<div class="it-name" style="color:${rc}">${escHtml(n)}</div>`));
      if (cls) out.push(`<div class="it-class">${escHtml(cls)}</div>`);
      out.push('</div>');
      return;
    }
    out.push('<hr class="it-div">');
    blk.forEach((l) => {
      const t = l.trim();
      if (!t) { out.push('<div class="it-gap"></div>'); return; }
      if (/^(Corrupted|Mirrored|Split|Unmodifiable)$/i.test(t)) { out.push(`<div class="it-corrupt">${escHtml(t)}</div>`); return; }
      const pm = /^([A-Za-z][A-Za-z ]+?):\s*(.*)$/.exec(t);
      if (pm && PROP_LABEL.test(t)) {
        const label = pm[1]; const val = pm[2];
        if (!val) { out.push(`<div class="it-prop"><span class="it-lbl">${escHtml(label)}:</span></div>`); return; }
        const aug = /\(augmented\)/i.test(val);
        out.push(`<div class="it-prop"><span class="it-lbl">${escHtml(label)}: </span><span class="${aug ? 'it-aug' : 'it-val'}">${escHtml(val)}</span></div>`);
        return;
      }
      const tagged = escHtml(t).replace(/\((implicit|crafted|fractured|enchant|rune|desecrated|scourge|corrupted)\)/gi, '<span class="it-tag">($1)</span>');
      const kls = /\((crafted|rune|enchant)\)/i.test(t) ? 'it-craft' : 'it-mod';
      out.push(`<div class="${kls}">${tagged}</div>`);
    });
  });
  return `<div class="it-tip it-r-${rarity}">${out.join('')}</div>`;
}

function looksLikeItem(t) { return !!t && /(Item Class|Rarity|Rarete|Raridade|---)/i.test(t); }

// Mostra o item copiado no painel: tooltip do jogo se for item, senão a mensagem crua.
function showItem(raw) {
  const t = (raw || '').trim();
  hideEquippedCompare(); // por padrão sem comparação; o modo 'upgrade' religa
  if (!itemText) return;
  if (looksLikeItem(t)) itemText.innerHTML = renderItemTooltip(t);
  else itemText.textContent = t || '(clipboard vazio — dê Ctrl-C num item no jogo)';
}

// Render de um item EQUIPADO (vindo estruturado da API GGG) no MESMO visual do tooltip.
function renderApiItem(it) {
  const rc = RARITY_COLORS[it.rarity] || RARITY_COLORS.normal;
  const out = [`<div class="it-head" style="--rc:${rc}">`];
  if (it.name) out.push(`<div class="it-name" style="color:${rc}">${escHtml(it.name)}</div>`);
  if (it.typeLine) out.push(`<div class="it-name" style="color:${rc}">${escHtml(it.typeLine)}</div>`);
  if (it.itemClass) out.push(`<div class="it-class">${escHtml(it.itemClass)}</div>`);
  out.push('</div>');
  if (it.properties && it.properties.length) {
    out.push('<hr class="it-div">');
    it.properties.forEach((p) => out.push(`<div class="it-prop"><span class="it-lbl">${escHtml(p.label)}: </span><span class="${p.augmented ? 'it-aug' : 'it-val'}">${escHtml(p.value)}</span></div>`));
  }
  if (it.requirements && it.requirements.length) {
    out.push('<hr class="it-div">');
    const rq = it.requirements.map((r) => `${escHtml(r.label)} <span class="it-val">${escHtml(r.value)}</span>`).join(', ');
    out.push(`<div class="it-prop"><span class="it-lbl">Requer </span>${rq}</div>`);
  }
  if (it.implicits && it.implicits.length) {
    out.push('<hr class="it-div">');
    it.implicits.forEach((m) => out.push(`<div class="it-craft">${escHtml(m)} <span class="it-tag">(implicit)</span></div>`));
  }
  const ex = it.explicits || []; const ru = it.runes || [];
  if (ex.length || ru.length) {
    out.push('<hr class="it-div">');
    ex.forEach((m) => out.push(`<div class="it-mod">${escHtml(m)}</div>`));
    ru.forEach((m) => out.push(`<div class="it-craft">${escHtml(m)} <span class="it-tag">(rune)</span></div>`));
  }
  if (it.corrupted) { out.push('<hr class="it-div"><div class="it-corrupt">Corrupted</div>'); }
  return `<div class="it-tip it-r-${it.rarity}">${out.join('')}</div>`;
}

// Item Class do jogo → slot(s) de equipamento (inventoryId da API). Dois slots p/ arma/anel.
function slotsForItemClass(cls) {
  const c = (cls || '').toLowerCase();
  if (/helmet|helm|circlet|hood|mask/.test(c)) return ['Helm'];
  if (/body arm|chest|plate|robe|garb|vest|raiment/.test(c)) return ['BodyArmour'];
  if (/glove|gauntlet|mitt/.test(c)) return ['Gloves'];
  if (/boot|greave|shoe/.test(c)) return ['Boots'];
  if (/amulet/.test(c)) return ['Amulet'];
  if (/\bring/.test(c)) return ['Ring', 'Ring2'];
  if (/belt|sash/.test(c)) return ['Belt'];
  if (/quiver/.test(c)) return ['Offhand', 'Weapon2'];
  if (/foci|focus|shield|buckler/.test(c)) return ['Offhand', 'Weapon2', 'Weapon'];
  if (/crossbow|bow|wand|sceptre|scepter|staff|staves|quarterstaff|talisman|mace|sword|axe|spear|flail|dagger|claw|trap/.test(c)) return ['Weapon', 'Weapon2'];
  return [];
}

let pendingCompareSlots = null;
// No modo "é upgrade" (Alt+V): pede o(s) item(ns) equipado(s) no mesmo slot pra comparar lado a lado.
function requestEquippedCompare(itemRaw) {
  const col = document.getElementById('item-equipped-col');
  const eq = document.getElementById('item-equipped');
  const m = /^Item Class:\s*(.+)$/im.exec(itemRaw || '');
  const slots = slotsForItemClass(m ? m[1] : '');
  if (!slots.length) { hideEquippedCompare(); return; }
  pendingCompareSlots = slots;
  if (col) col.hidden = false;
  if (eq) eq.innerHTML = '<div class="hint">buscando equipado…</div>';
  sendMsg({ type: 'equipped' });
}
function handleEquipped(m) {
  if (assistBuildPending) { assistBuildPending = false; renderAssistItems(m); return; }
  if (!pendingCompareSlots) return;
  const eq = document.getElementById('item-equipped');
  const matches = (m.items || []).filter((i) => pendingCompareSlots.includes(i.slot));
  if (eq) eq.innerHTML = matches.length
    ? matches.map(renderApiItem).join('<div class="it-gap"></div>')
    : '<div class="hint">(nada equipado nesse slot)</div>';
  pendingCompareSlots = null;
}
function hideEquippedCompare() {
  pendingCompareSlots = null;
  const col = document.getElementById('item-equipped-col');
  if (col) col.hidden = true;
}

// ================= painel Stats (XP/tempo · cicatrizes · net worth · tokens) =================
function fmtNum(n) {
  n = Number(n) || 0;
  if (Math.abs(n) >= 1e6) return (n / 1e6).toFixed(2) + 'M';
  if (Math.abs(n) >= 1e3) return (n / 1e3).toFixed(1) + 'k';
  return String(Math.round(n));
}
function fmtDur(min) {
  min = Math.round(Number(min) || 0);
  if (min < 60) return min + 'm';
  const h = Math.floor(min / 60), m = min % 60;
  return h + 'h' + (m ? ' ' + m + 'm' : '');
}
function tile(k, v, sub) {
  return `<div class="stat-tile"><span class="k">${escHtml(k)}</span><span class="v">${escHtml(String(v))}${sub ? ` <small>${escHtml(sub)}</small>` : ''}</span></div>`;
}

function renderStats(m) {
  // Barra "Agora" (topo): só reflete o char ATUAL (o que você joga). Ignora stats de outro char
  // (ex.: um pin obsoleto no boot), senão os dados vazios dele sobrescrevem os do char corrente.
  if (!hudChar || !m.character || m.character === hudChar) {
    const hx = document.getElementById('hud-xph'); if (hx) hx.textContent = m.xpPerHour ? fmtNum(m.xpPerHour) : '—';
    const hs = document.getElementById('hud-sess'); if (hs) hs.textContent = (m.xpGainedSession ? '+' + fmtNum(m.xpGainedSession) + ' · ' : '') + fmtDur(m.sessionMinutes || 0);
  }
  const el = document.getElementById('stats-char'); if (!el) return;
  el.innerHTML = [
    tile('Nível', m.level || '—'),
    tile('XP / hora', m.xpPerHour ? fmtNum(m.xpPerHour) : '—'),
    tile('Sessão', fmtDur(m.sessionMinutes)),
    tile('Hoje', fmtDur(m.playMinutesToday)),
    tile('Tempo total', fmtDur(m.playMinutesTotal)),
    tile('Sessões', m.sessions || 0),
  ].join('');
  const sub = document.getElementById('stats-char-sub');
  if (sub) sub.textContent = m.character ? '· ' + m.character : '';
}

function renderScars(m) {
  const el = document.getElementById('stats-scars'); if (!el) return;
  const items = m.items || [];
  if (!items.length) { el.innerHTML = '<span class="hint">nenhuma cicatriz ainda</span>'; return; }
  // se o serviço mandar a fala da cicatriz (ScarCatalog.LoreLine) em `desc`, vira card; senão, chip.
  const rich = items.some((s) => s.desc);
  el.innerHTML = rich
    ? items.map((s) => `<div class="scar-card${s.avenged ? ' avenged' : ''}"><div class="t">${escHtml(s.title)}</div>${s.desc ? `<div class="d">${escHtml(s.desc)}</div>` : ''}</div>`).join('')
    : items.map((s) => `<span class="scar-chip${s.avenged ? ' avenged' : ''}" title="${escHtml(s.cause || '')}">${escHtml(s.title)}</span>`).join('');
}

function renderNetworth(m) {
  const el = document.getElementById('stats-econ'); if (!el) return;
  if (m.error) { el.innerHTML = `<span class="hint">${escHtml(m.error)}</span>`; return; }
  const tiles = [tile('Net worth', fmtNum(m.totalExalted), 'ex')];
  if (m.gainedExalted) tiles.push(tile('Ganho', (m.gainedExalted > 0 ? '+' : '') + fmtNum(m.gainedExalted), 'ex · ' + Math.round(m.sinceMinutes) + 'm'));
  const rows = (m.items || []).slice(0, 8)
    .map((x) => `<div class="stat-row"><span class="rk">${x.qty}× ${escHtml(x.name)}</span><span class="rv">${x.value} ex</span></div>`).join('');
  el.innerHTML = `<div class="stat-grid">${tiles.join('')}</div>`
    + (rows ? `<div class="stat-rows">${rows}</div>` : '')
    + (m.capped ? '<span class="hint">(100 stacks mais baratos)</span>' : '');
}

function renderUsage(m) {
  const el = document.getElementById('stats-usage'); if (!el || !m.total) return;
  const tiles = [
    tile('Total in', fmtNum(m.total.input)),
    tile('Total out', fmtNum(m.total.output)),
    tile('Hoje', fmtNum(m.today.input) + '/' + fmtNum(m.today.output)),
  ];
  if (m.last24h) tiles.push(tile('24h', fmtNum(m.last24h.input) + '/' + fmtNum(m.last24h.output)));
  const rows = (m.bySource || [])
    .map((s) => `<div class="stat-row"><span class="rk">${escHtml(s.source)}</span><span class="rv">${fmtNum(s.input)} in · ${fmtNum(s.output)} out · ${s.runs}×</span></div>`).join('');
  el.innerHTML = `<div class="stat-grid">${tiles.join('')}</div>` + (rows ? `<div class="stat-rows">${rows}</div>` : '');
}

// ================= ficha da build no Assist (gemas + equipamento, estilo do jogo) =================
let assistBuildPending = false;
let _abGems = null, _abItems = null, _abPassives = null;

function toggleAssistBuild() {
  const el = document.getElementById('assist-build'); if (!el) return;
  if (!el.hidden) { el.hidden = true; return; }
  el.hidden = false;
  _abGems = null; _abItems = null; _abPassives = null;
  el.innerHTML = '<span class="hint">carregando a build…</span>';
  assistBuildPending = true;
  sendMsg({ type: 'skills' });
  sendMsg({ type: 'equipped' });
  sendMsg({ type: 'passives' });
}
function handleSkills(m) { _abGems = m.gems || []; renderAssistBuild(); }
function renderAssistItems(m) { _abItems = m.items || []; renderAssistBuild(); }
function handleAssistPassives(m) { _abPassives = m; renderAssistBuild(); }

// Loot filter salvo pelo agente → confirma no chat com o caminho e como selecionar no jogo.
function handleFilterSaved(m) {
  if (!assistChat) return;
  const note = document.createElement('div');
  note.className = 'chat-note' + (m.ok ? '' : ' error');
  note.textContent = m.ok
    ? `✓ Loot filter salvo (${m.name}.filter). No jogo: Opções → Interface → Filtro de Itens → selecione "${m.name}" (recarrega ao trocar de área).`
    : `⚠ Não consegui salvar o loot filter: ${m.error || 'erro'}`;
  assistChat.appendChild(note);
  assistScrollEnd();
}

function renderGemCard(g) {
  const tags = (g.tags || []).slice(0, 5).map((t) => `<span class="ab-tag">${escHtml(t)}</span>`).join('');
  const sup = (g.supports || []).map((s) => `<span class="ab-sup">${escHtml(s)}</span>`).join('');
  return `<div class="ab-gem">
    <div class="ab-gem-head"><span class="ab-gem-name">${escHtml(g.name)}</span>${g.level ? `<span class="ab-gem-lvl">Nv ${escHtml(g.level)}</span>` : ''}</div>
    ${tags ? `<div class="ab-tags">${tags}</div>` : ''}
    ${sup ? `<div class="ab-sups">${sup}</div>` : ''}
  </div>`;
}
function renderAssistBuild() {
  const el = document.getElementById('assist-build'); if (!el || el.hidden) return;
  if (_abGems === null && _abItems === null) return;
  const out = [];
  if (_abGems !== null) {
    out.push('<div class="ab-sec-title">Gemas</div>');
    out.push(`<div class="ab-gems">${_abGems.length ? _abGems.map(renderGemCard).join('') : '<span class="hint">—</span>'}</div>`);
  }
  if (_abItems !== null) {
    out.push('<div class="ab-sec-title">Equipamento</div>');
    out.push(`<div class="ab-items">${_abItems.length ? _abItems.map(renderApiItem).join('') : '<span class="hint">—</span>'}</div>`);
  }
  if (_abPassives !== null) {
    const ks = _abPassives.keystones || [], nt = _abPassives.notables || [];
    out.push(`<div class="ab-sec-title">Árvore de talentos <span class="stats-sec-sub">${_abPassives.count || 0} nós</span></div>`);
    const chips = ks.map((k) => `<span class="ab-key">${escHtml(k)}</span>`).join('')
      + nt.map((n) => `<span class="ab-notable">${escHtml(n)}</span>`).join('');
    out.push(`<div class="ab-passives">${chips || '<span class="hint">—</span>'}</div>`);
  }
  el.innerHTML = out.join('') || '<span class="hint">sem dados da build — faça login GGG no Assist.</span>';
}

// Avaliar item copiado (Ctrl-C) no Assist. Três modos:
//   'upgrade' (Alt+V) → só compara com o equipado (simulate_item vs. get_equipped)
//   'sell'    (Alt+C) → só preço no trade (trade_stat_ids/trade_search)
//   'both'    (Ctrl+D) → os dois. Resultado aparece no chat do Assist.
function evalItem(rawItem, mode = 'both') {
  const item = (rawItem || '').trim();
  if (!item || !/(Item Class|Rarity|Rarete|Raridade|---)/i.test(item)) {
    if (itemText) itemText.textContent = '(clipboard não parece um item do PoE2 — dê Ctrl-C num item e tente de novo)';
    return;
  }
  const UP = 'É UPGRADE pra minha build atual? Identifique o slot, use get_equipped nesse slot e ' +
    'simulate_item com o texto do item pra comparar, e diga o ganho/perda real (DPS, vida/ES, resistências) ' +
    'e se vale equipar.';
  const SELL = 'QUANTO VALE no trade? Use trade_stat_ids nos mods relevantes e trade_search; me dê a faixa de ' +
    'preço (do mais barato à mediana), se vale vender ou é lixo de vendor, 1-2 whispers e o link da busca.';
  let head, body, bubble, status;
  if (mode === 'sell') {
    head = 'Vale a pena VENDER este item? (texto do jogo abaixo). Seja CONCISO e direto:';
    body = SELL; bubble = 'Avaliar item — vale vender?'; status = '▸ checando preço no trade…';
  } else if (mode === 'upgrade') {
    head = 'Este item é UPGRADE pra mim? (texto do jogo abaixo). Seja CONCISO e direto:';
    body = UP; bubble = 'Avaliar item — é upgrade?'; status = '▸ comparando com o equipado…';
    if (!isOpen('item')) openWindow('item');
    requestEquippedCompare(item); // mostra o equipado no mesmo slot, lado a lado
  } else {
    head = 'Avalie este item que acabei de pegar (texto do jogo abaixo). Seja CONCISO e direto:';
    body = '1) ' + UP + '\n2) ' + SELL; bubble = 'Avaliar item (upgrade + preço)'; status = '▸ avaliando o item…';
  }
  const question = head + '\n' + body + '\nResponda em Markdown, curto. ITEM:\n' + item;
  if (!isOpen('assist')) openWindow('assist');
  runAssist({ question, bubble, status, source: 'trade' }); // item eval conta como 'trade' no medidor
}

// ================= janelas (movíveis · redimensionáveis · múltiplas) =================
const winOf = {};
MODULES.forEach((m) => { winOf[m] = document.getElementById('win-' + m); });
const GEO_KEY = 'poeWindows';
let geo = {}; try { geo = JSON.parse(localStorage.getItem(GEO_KEY)) || {}; } catch { geo = {}; }
let zTop = 20, cascade = 0;

function saveGeo() { localStorage.setItem(GEO_KEY, JSON.stringify(geo)); }
function isOpen(mod) { return winOf[mod] && winOf[mod].classList.contains('open'); }
function dockActive(mod, on) {
  const b = dock.querySelector(`.dock-btn[data-mod="${mod}"]`);
  if (b) b.classList.toggle('active', on);
}
function bringFront(w) {
  document.querySelectorAll('.win.front').forEach((x) => x.classList.remove('front'));
  w.classList.add('front'); w.style.zIndex = ++zTop;
}
function placeWindow(w, mod) {
  const g = geo[mod];
  if (g && g.left != null) {
    w.style.left = g.left + 'px'; w.style.top = g.top + 'px';
    if (g.w) w.style.width = g.w + 'px';
    if (g.h) w.style.setProperty('--content-h', g.h + 'px');
  } else if (!w.dataset.placed) {
    const bx = Math.max(20, Math.min(340 + cascade * 36, window.innerWidth - 380));
    const by = 90 + cascade * 32;
    w.style.left = bx + 'px'; w.style.top = by + 'px';
    cascade = (cascade + 1) % 6;
  }
  w.dataset.placed = '1';
}

function openWindow(mod) {
  const w = winOf[mod]; if (!w) return;
  placeWindow(w, mod);
  w.classList.add('open'); bringFront(w); dockActive(mod, true);
  geo[mod] = Object.assign({}, geo[mod], { open: true }); saveGeo();
  sendModuleData(mod);
  if (mod === 'anais') q.focus();
  else if (mod === 'assist') assistQ.focus();
}

// Pede ao serviço os dados que um módulo precisa. Usado ao abrir a janela E no
// refresh() de (re)conexão — senão uma janela restaurada fica presa no placeholder.
function sendModuleData(mod) {
  if (mod === 'anais') { sendMsg({ type: 'timeline' }); sendMsg({ type: 'state' }); renderCodexList(); requestSaga(); }
  else if (mod === 'assist') { sendMsg({ type: 'assist-status' }); sendMsg({ type: 'assist-history' }); if (!TC) sendMsg({ type: 'tag-synergy' }); }
  else if (mod === 'story') { sendMsg({ type: 'story-history' }); sendMsg({ type: 'saga-recap' }); }
  else if (mod === 'trade') { sendMsg({ type: 'trade-currencies' }); sendMsg({ type: 'trade-listings' }); sendMsg({ type: 'trade-latest' }); }
  else if (mod === 'stats') { sendMsg({ type: 'stats' }); sendMsg({ type: 'usage' }); sendMsg({ type: 'scars' }); sendMsg({ type: 'networth' }); }
  else if (mod === 'tags') { sendMsg({ type: 'tag-synergy' }); }
}
function closeWindow(mod) {
  const w = winOf[mod]; if (!w) return;
  w.classList.remove('open'); dockActive(mod, false);
  geo[mod] = Object.assign({}, geo[mod], { open: false }); saveGeo();
}
function toggleWindow(mod) { isOpen(mod) ? closeWindow(mod) : openWindow(mod); }

function persistWindowGeo(mod) {
  const w = winOf[mod]; const r = w.getBoundingClientRect();
  const h = getComputedStyle(w).getPropertyValue('--content-h').trim();
  geo[mod] = Object.assign({}, geo[mod], {
    left: Math.round(r.left), top: Math.round(r.top), w: Math.round(r.width), h: h.endsWith('px') ? parseInt(h) : 0,
  });
  saveGeo();
}

function restoreWindows() {
  const anyOpen = MODULES.some((m) => geo[m] && geo[m].open);
  if (anyOpen) MODULES.forEach((m) => { if (geo[m] && geo[m].open) openWindow(m); });
  else openWindow('anais');
}

// ---- events ----
dock.addEventListener('click', (e) => {
  const btn = e.target.closest('.dock-btn');
  if (btn) toggleWindow(btn.dataset.mod);
});

document.querySelectorAll('.win').forEach((w) => {
  const mod = w.dataset.mod;
  w.addEventListener('mousedown', () => bringFront(w));
  w.querySelector('.win-close').addEventListener('click', () => closeWindow(mod));
});
// Clicar no jogo NÃO fecha as janelas (pra interagir com o jogo sem sumir). Só ESC/hotkey escondem o overlay.

send.addEventListener('click', () => { const v = q.value.trim(); if (v) askInto(loreAnswer, v); });
q.addEventListener('keydown', (e) => { if (e.key === 'Enter') { e.preventDefault(); const v = q.value.trim(); if (v) askInto(loreAnswer, v); } });

itemRead.addEventListener('click', async () => {
  const t = ((await window.companion.clipboardRead()) || '').trim();
  showItem(t);
});
if (itemEval) itemEval.addEventListener('click', async () => {
  const t = ((await window.companion.clipboardRead()) || '').trim();
  showItem(t);
  evalItem(t);
});

assistToggle.addEventListener('click', () => {
  assistOverride.hidden = !assistOverride.hidden;
  if (!assistOverride.hidden && assistCode) assistCode.focus();
  reevalIgnore();
});
assistSend.addEventListener('click', () => askAssist(false));
assistReset.addEventListener('click', () => askAssist(true));
// Ações rápidas de coaching: 1 clique → pergunta pronta pro Assist.
document.querySelectorAll('.assist-quick .qa').forEach((b) => b.addEventListener('click', () => {
  const q = b.dataset.q; if (q) runAssist({ question: q, bubble: b.textContent });
}));
// Ver build: mostra/esconde a ficha (gemas + equipamento) no estilo do jogo.
const assistBuildToggle = document.getElementById('assist-build-toggle');
if (assistBuildToggle) assistBuildToggle.addEventListener('click', toggleAssistBuild);
// Reset leve: esquece a sessão salva do char atual; a próxima pergunta começa uma conversa nova.
if (assistForget) assistForget.addEventListener('click', () => {
  sendMsg({ type: 'assist-forget' });
});
// Conectar conta do trade: abre o login oficial e captura o POESESSID; mostra o resultado no chat.
if (assistTrade) assistTrade.addEventListener('click', async () => {
  if (!window.companion || !window.companion.tradeLogin) return;
  assistTrade.disabled = true; const label = assistTrade.textContent; assistTrade.textContent = 'conectando…';
  try {
    const r = await window.companion.tradeLogin();
    const turn = assistNewTurn('Conectar conta do trade');
    turn.answerEl.classList.remove('placeholder');
    turn.answerEl.textContent = (r && r.ok ? '✓ ' : '⚠ ') + ((r && r.message) || 'sem resposta');
    currentTurn = null;
  } finally { assistTrade.disabled = false; assistTrade.textContent = label; }
});
// Login disparado pela BANDEJA (fora do botão in-app): reflete o resultado no chat do Assist,
// senão o usuário não recebe confirmação nenhuma de que o POESESSID foi capturado.
if (window.companion && window.companion.onTradeConnected)
  window.companion.onTradeConnected((info) => {
    const turn = assistNewTurn('Conectar conta do trade');
    turn.answerEl.classList.remove('placeholder');
    turn.answerEl.textContent = (info && info.ok ? '✓ ' : '⚠ ') + ((info && info.message) || 'conta conectada.');
    currentTurn = null;
  });
assistQ.addEventListener('keydown', (e) => { if (e.key === 'Enter') { e.preventDefault(); askAssist(false); } });
// O char é resolvido server-side (CurrentCharacter()); aqui só re-pedimos o que os painéis abertos dependem dele.
function refreshCharPanels() {
  sendMsg({ type: 'context' });
  if (isOpen('story')) { sendMsg({ type: 'story-history' }); sendMsg({ type: 'saga-recap' }); } // o Story percebe na hora
  if (isOpen('anais')) requestSaga();
  if (isOpen('assist')) { sendMsg({ type: 'assist-status' }); sendMsg({ type: 'assist-history' }); } // troca o chat pro char
}

document.addEventListener('keydown', (e) => {
  if (e.key === 'Escape') {
    e.preventDefault();
    if (toneModal && !toneModal.hidden) { toneModal.hidden = true; pendingToneChar = null; reevalIgnore(); return; }
    window.companion.hide();
  }
});

// ---- drag (pela cabeça) + resize (pela alça) ----
let drag = null, rz = null;
document.querySelectorAll('.win-head').forEach((head) => {
  head.addEventListener('mousedown', (e) => {
    if (e.target.closest('.win-close')) return;
    const w = head.closest('.win'); const r = w.getBoundingClientRect();
    drag = { w, dx: e.clientX - r.left, dy: e.clientY - r.top };
    e.preventDefault();
  });
});
document.querySelectorAll('.win-resize').forEach((handle) => {
  handle.addEventListener('mousedown', (e) => {
    const w = handle.closest('.win'); const r = w.getBoundingClientRect();
    const h = getComputedStyle(w).getPropertyValue('--content-h').trim();
    rz = { w, x: e.clientX, y: e.clientY, w0: r.width, h0: h.endsWith('px') ? parseInt(h) : Math.round(0.34 * window.innerHeight) };
    bringFront(w); e.preventDefault(); e.stopPropagation();
  });
});
window.addEventListener('mousemove', (e) => {
  if (drag) {
    const left = Math.max(0, Math.min(e.clientX - drag.dx, window.innerWidth - 140));
    const top = Math.max(44, Math.min(e.clientY - drag.dy, window.innerHeight - 60));
    drag.w.style.left = left + 'px'; drag.w.style.top = top + 'px';
  } else if (rz) {
    const width = Math.max(340, Math.min(rz.w0 + (e.clientX - rz.x), window.innerWidth - 24));
    const ch = Math.max(120, Math.min(rz.h0 + (e.clientY - rz.y), window.innerHeight - 160));
    rz.w.style.width = width + 'px'; rz.w.style.setProperty('--content-h', ch + 'px');
  }
});
window.addEventListener('mouseup', () => {
  if (drag) persistWindowGeo(drag.w.dataset.mod);
  if (rz) persistWindowGeo(rz.w.dataset.mod);
  drag = null; rz = null;
  reevalIgnore(); // soltou o arraste: reavalia se ainda capturamos o mouse aqui
});

// ================= click-through =================
// O overlay cobre a tela toda, mas só deve "pegar" o mouse quando o cursor está sobre uma janela
// aberta, o dock ou o modal. No resto (área vazia), repassa o clique pro jogo — assim dá pra jogar
// com o Lore/Story aberto. As janelas continuam sem fechar ao clicar fora (só ESC/hotkey escondem).
let mouseIgnored = null;
let lastMouse = { x: 0, y: 0 };

function setIgnore(ignore) {
  if (APP_MODE === 'desktop') ignore = false; // janela normal é sempre interativa (sem click-through)
  if (ignore === mouseIgnored) return;
  mouseIgnored = ignore;
  window.companion.setIgnoreMouse(ignore);
}
// Click-through por ESTADO DO HUD (não por-pixel): passa o mouse pro jogo quando o HUD está recolhido
// OU inerte, e nada está sendo arrastado. Chamado por setHud (F6/main) e no mouseup. Sem o
// mousemove-por-pixel + sem o forward:true no main, o cursor não pisca mais entre desktop e jogo.
function reevalIgnore() {
  if (APP_MODE !== 'overlay') { setIgnore(false); return; }
  const passThrough = document.body.classList.contains('hud-off')
    || document.body.classList.contains('hud-inert');
  setIgnore(passThrough && !drag && !rz);
}

// Links externos renderizados no markdown: abrem no navegador (nunca navegam a overlay).
document.addEventListener('click', (e) => {
  const a = e.target && e.target.closest && e.target.closest('.ext-link');
  if (!a) return;
  e.preventDefault();
  const url = a.dataset.href;
  if (url && window.companion && window.companion.openExternal) window.companion.openExternal(url);
});

init();
