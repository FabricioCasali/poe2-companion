'use strict';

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
const charCombo = document.getElementById('char-combo');
const charLabel = document.querySelector('.strip-char-label');
const charNew = document.getElementById('char-new');
const storyBody = document.getElementById('story-body');
const storyProse = document.getElementById('story-prose');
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

const MODULES = ['lore', 'story', 'saga', 'trade', 'assist', 'codex', 'item', 'stats', 'tree'];
// Beats de história que entram na timeline da Lore (o resto — level/death — é gameplay, vai na faixa "Agora").
const LORE_KINDS = new Set(['beat', 'act', 'endgame']);

let ws = null, wsUrl = null, model = 'sonnet';
let streaming = false;
let streamTarget = null;      // elemento que recebe os chunks (Lore)
let streamIsAssist = false;   // o stream atual é do Assist (chat) e não da Lore
let currentTurn = null;       // turn do Assist em andamento: { qEl, activityEl, answerEl, raw, stepRows, stepTotal }
let characters = [];
let assistNeedBreak = false;  // insere quebra de parágrafo quando o texto retoma após uma ferramenta
const ASSIST_STEPS_VISIBLE = 3;
let storyCurrent = null;      // <span.story-text> da passagem em streaming (isolado do streamTarget)
let storyBuf = '';            // markdown cru acumulado da passagem em streaming (renderizado ao fim)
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
  document.body.classList.add('hud-off'); // começa com o HUD recolhido; só a camada ambiente fica ativa
  window.companion.onSetHud(setHud);
  // Hotkey de avaliação: lê o item do clipboard e avalia (upgrade + preço) no Assist.
  if (window.companion.onEvalItem) window.companion.onEvalItem(async (mode) => {
    const t = ((await window.companion.clipboardRead()) || '').trim();
    showItem(t);
    evalItem(t, mode);
  });
}

// HUD (faixa/dock/painéis) ligado/desligado pelo F6. A janela nunca some — a camada ambiente da
// crônica (o preview do story) continua podendo aparecer com o HUD recolhido.
function setHud(on) {
  document.body.classList.toggle('hud-off', !on);
  if (on) { refresh(); if (isOpen('lore')) q.focus(); }
  updateToastPositionable(on);
  if (areaGuide) areaGuide.classList.toggle('positionable', on); // strip arrastável só com o HUD ligado
  reevalIgnore();
}

function connect() {
  try { ws = new WebSocket(wsUrl); } catch { setLink(false); return; }
  ws.onopen = () => { setLink(true); refresh(); };
  ws.onclose = () => { setLink(false); setTimeout(connect, 1500); };
  ws.onerror = () => {};
  ws.onmessage = (ev) => handle(ev.data);
}

function refresh() {
  sendMsg({ type: 'context' });
  sendMsg({ type: 'state' });
  sendMsg({ type: 'timeline' });
  // Sincroniza o char escolhido no servidor (vale pro Assist E pra Story), mesmo com o painel fechado.
  // Sem pin: o char é sempre o detectado (logado). O handler 'state' adota o char atual do servidor.
  sendMsg({ type: 'assist-status' });
  sendMsg({ type: 'area-guide' }); // guia da área atual (nome + objetivos)
  // Reconexão: repopula os dados dos módulos que já estão abertos (a janela restaurada
  // dispara os requests antes do socket abrir, e eles se perdem — aqui reenviamos).
  MODULES.forEach(mod => { if (isOpen(mod)) sendModuleData(mod); });
}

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
      // Segue o char EFETIVO do servidor: se o pin salvo ficou obsoleto (você trocou de char), o
      // servidor devolve o char ativo em m.current — adota ele para o combo parar de re-pinar o antigo.
      if (m.current && savedChar() && m.current !== savedChar()) {
        localStorage.setItem('assistChar', m.current);
      }
      populateCharCombo(m.known || [], m.current || '');
      if (isOpen('codex')) renderCodexList();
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
      // A detecção por XP viu você jogando outro char → adota (atualiza combo + painéis).
      if (m.name && m.name !== savedChar()) applyChar(m.name);
      break;
    case 'area-guide': renderAreaGuide(m); break;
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
        a.textContent = currentTurn.raw; // texto puro durante o stream; renderiza markdown no done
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
        a.classList.remove('caret', 'placeholder'); a.classList.add('md');
        a.innerHTML = renderMd(currentTurn.raw);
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
    case 'stats': renderStats(m); break;
    case 'networth': renderNetworth(m); break;
    case 'usage': renderUsage(m); break;
    case 'scars': renderScars(m); break;
  }
}

function renderContext(m) {
  ctxLoc.textContent = m.location || '—';
  ctxDeaths.textContent = m.recentDeaths > 0 ? `☠ ${m.recentDeaths} recente(s)` : '';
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

// ---- Story: crônica ao vivo (mais novo embaixo, auto-scroll pro fim) ----
function storyScrollEnd() { if (storyBody) storyBody.scrollTop = storyBody.scrollHeight; }

// Só a data (como uma entrada de diário). A localização é meta de jogo — fica fora da UI.
function metaLabel(e) {
  if (e && e.ts) { const d = new Date(e.ts); if (!isNaN(d.getTime())) return d.toLocaleString(); }
  return '';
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

function makePassage(text, meta) {
  const p = document.createElement('div');
  p.className = 'story-passage';
  if (meta) { const mt = document.createElement('span'); mt.className = 'story-meta'; mt.textContent = meta; p.appendChild(mt); }
  const tx = document.createElement('span'); tx.className = 'story-text md'; tx.innerHTML = renderMd(text);
  p.appendChild(tx);
  return { p, tx };
}

function makeChapterHeading(label) {
  const h = document.createElement('div');
  h.className = 'story-chapter';
  h.textContent = label;
  return h;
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

function renderStoryHistory(m) {
  if (!storyProse) return;
  storyProse.innerHTML = '';
  storyCurrent = null;
  const entries = m.entries || [];
  setStoryChip(m.character);
  let lastKey = '';
  for (const e of entries) {
    const k = chapterKey(e.ts);
    if (k && k !== lastKey) { storyProse.appendChild(makeChapterHeading(chapterLabel(e.ts))); lastKey = k; }
    storyProse.appendChild(makePassage(e.text, metaLabel(e)).p);
  }
  if (storyEmpty) storyEmpty.style.display = entries.length ? 'none' : '';
  storyScrollEnd();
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

function storyStart(m) {
  toastShow(m && m.character);
  if (!storyProse) return;
  if (storyEmpty) storyEmpty.style.display = 'none';
  if (m && m.character) setStoryChip(m.character);
  const { p, tx } = makePassage('', '');
  p.classList.add('caret');
  tx.classList.remove('md'); // durante o stream é texto puro; renderiza markdown ao fim
  storyProse.appendChild(p);
  storyCurrent = tx;
  storyBuf = '';
  storyScrollEnd();
}

function storyChunk(m) {
  if (!storyCurrent) storyStart({});
  toastChunk(m && m.text);
  storyBuf += (m && m.text) || '';
  storyCurrent.textContent += (m && m.text) || '';
  storyScrollEnd();
}

function storyDone() {
  const caret = storyProse && storyProse.querySelector('.story-passage.caret');
  if (caret) caret.classList.remove('caret');
  if (storyCurrent) { storyCurrent.classList.add('md'); storyCurrent.innerHTML = renderMd(storyBuf); }
  storyBuf = '';
  storyCurrent = null;
  storyScrollEnd();
  toastDone();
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
function requestSaga() { sendMsg({ type: 'saga-timeline', character: savedChar() }); }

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
    const r = await window.companion.chronicleExport(savedChar());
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

// ---- Assist (coaching) ----
function savedChar() { return (localStorage.getItem('assistChar') || '').trim(); }

// Chars adicionados à mão (nível 1 recém-criado que o log ainda não nomeia). Persistem no combo.
function getManualChars() { try { return JSON.parse(localStorage.getItem('manualChars')) || []; } catch { return []; } }
function addManualChar(name) {
  const l = getManualChars();
  if (name && !l.includes(name)) { l.push(name); localStorage.setItem('manualChars', JSON.stringify(l)); }
}

// Rótulo do char no combo: "Nome · Classe · nv N" (limpa sufixo numérico da classe da API).
function charLabelText(k) {
  const cls = (k.cls || '').replace(/\d+$/, '');
  let s = k.name;
  if (cls) s += ` · ${cls}`;
  if (k.level) s += ` · nv ${k.level}`;
  return s;
}

// Combo global de personagem (na faixa "Agora") — vale pra todo o app (Assist e Story).
function populateCharCombo(known, current) {
  if (!charCombo) return;
  const sel = savedChar() || current || '';
  // mescla os detectados no log com os adicionados à mão (dedup por nome)
  const all = known.slice();
  for (const name of getManualChars()) if (!all.some((k) => k.name === name)) all.push({ name, cls: '' });
  if (sel && !all.some((k) => k.name === sel)) all.push({ name: sel, cls: '' });

  charCombo.innerHTML = '';
  const auto = document.createElement('option');
  auto.value = ''; auto.textContent = '(auto-detectar)';
  charCombo.appendChild(auto);
  for (const k of all) {
    const o = document.createElement('option');
    o.value = k.name; o.textContent = charLabelText(k);
    charCombo.appendChild(o);
  }
  const add = document.createElement('option');
  add.value = '__new__'; add.textContent = '✎ Novo personagem…';
  charCombo.appendChild(add);

  charCombo.value = sel;
  if (charLabel) charLabel.classList.remove('hidden');
  charCombo.classList.remove('hidden'); // sempre visível: ao menos "(auto)" + "novo personagem"
}

function renderAssistStatus(m) {
  if (!m.mcp) {
    assistChip.className = 'assist-chip none';
    assistChip.textContent = '⚠ engine do PoB não configurado (.mcp.json)';
    return;
  }
  const chosen = savedChar();
  if (chosen) {
    assistChip.className = 'assist-chip';
    assistChip.textContent = `Analisando: ${chosen}`;
  } else if (m.character) {
    assistChip.className = 'assist-chip';
    assistChip.textContent = `Analisando: ${m.character.name} · ${m.character.cls} (detectado)`;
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
  const character = savedChar();
  if (code) msg.code = code;
  if (character) { msg.character = character; localStorage.setItem('assistChar', character); }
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
  sendMsg({ type: 'equipped', character: (typeof savedChar === 'function' ? savedChar() : '') || undefined });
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
  el.innerHTML = items.length
    ? items.map((s) => `<span class="scar-chip${s.avenged ? ' avenged' : ''}" title="${escHtml(s.cause || '')}">${escHtml(s.title)}</span>`).join('')
    : '<span class="hint">nenhuma cicatriz ainda</span>';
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
  const ch = savedChar() || undefined;
  assistBuildPending = true;
  sendMsg({ type: 'skills', character: ch });
  sendMsg({ type: 'equipped', character: ch });
  sendMsg({ type: 'passives', character: ch });
}
function handleSkills(m) { _abGems = m.gems || []; renderAssistBuild(); }
function renderAssistItems(m) { _abItems = m.items || []; renderAssistBuild(); }
function handleAssistPassives(m) {
  _abPassives = m; renderAssistBuild();
  if (m.allocated) { _treeAlloc = new Set(m.allocated); drawTree(); } // realça na árvore
}

// ================= Árvore de talentos (grafo em canvas, pan/zoom) =================
let _treeLayout = null, _treeNodeMap = null, _treeView = null, _treeAlloc = new Set();

function treeHttpBase() { return (wsUrl || '').replace(/^ws/, 'http').replace(/\/ws$/, ''); }

async function loadTree() {
  const cv = document.getElementById('tree-canvas'); if (!cv) return;
  setupTreeCanvas();
  if (!_treeLayout) {
    try {
      const r = await fetch(treeHttpBase() + '/tree');
      _treeLayout = await r.json();
      _treeNodeMap = new Map((_treeLayout.nodes || []).map((n) => [n.id, n]));
    } catch { _treeLayout = { nodes: [], edges: [] }; _treeNodeMap = new Map(); }
  }
  sendMsg({ type: 'passives', character: savedChar() || undefined });
  // espera o layout do painel (canvas com tamanho) antes de ajustar/desenhar
  requestAnimationFrame(() => { fitTree(); drawTree(); });
}

function fitTree() {
  const cv = document.getElementById('tree-canvas'); if (!cv || !_treeLayout) return;
  const w = cv.clientWidth || 500, h = cv.clientHeight || 400;
  const bw = (_treeLayout.maxX - _treeLayout.minX) || 1, bh = (_treeLayout.maxY - _treeLayout.minY) || 1;
  const scale = Math.min(w / bw, h / bh) * 0.92;
  _treeView = { scale, ox: w / 2 - (_treeLayout.minX + bw / 2) * scale, oy: h / 2 - (_treeLayout.minY + bh / 2) * scale };
}

function drawTree() {
  const cv = document.getElementById('tree-canvas');
  if (!cv || !_treeLayout || !_treeView || !_treeNodeMap) return;
  const w = cv.clientWidth, h = cv.clientHeight;
  if (cv.width !== w || cv.height !== h) { cv.width = w; cv.height = h; }
  const ctx = cv.getContext('2d'); ctx.clearRect(0, 0, w, h);
  const { scale, ox, oy } = _treeView;
  const sx = (x) => x * scale + ox, sy = (y) => y * scale + oy;

  // arestas apagadas
  ctx.strokeStyle = 'rgba(130,120,95,0.16)'; ctx.lineWidth = 1; ctx.beginPath();
  for (const [a, b] of _treeLayout.edges) {
    const na = _treeNodeMap.get(a), nb = _treeNodeMap.get(b); if (!na || !nb) continue;
    ctx.moveTo(sx(na.x), sy(na.y)); ctx.lineTo(sx(nb.x), sy(nb.y));
  }
  ctx.stroke();
  // arestas alocadas (douradas)
  ctx.strokeStyle = 'rgba(224,200,110,0.6)'; ctx.lineWidth = 1.6; ctx.beginPath();
  for (const [a, b] of _treeLayout.edges) {
    if (!(_treeAlloc.has(a) && _treeAlloc.has(b))) continue;
    const na = _treeNodeMap.get(a), nb = _treeNodeMap.get(b); if (!na || !nb) continue;
    ctx.moveTo(sx(na.x), sy(na.y)); ctx.lineTo(sx(nb.x), sy(nb.y));
  }
  ctx.stroke();
  // nós (raio em pixels de tela, constante no zoom)
  for (const n of _treeLayout.nodes) {
    const alloc = _treeAlloc.has(n.id);
    const r = (n.k === 2 ? 4.5 : n.k === 1 ? 3 : 1.3) + (alloc ? 1.6 : 0);
    ctx.beginPath(); ctx.arc(sx(n.x), sy(n.y), r, 0, 6.29);
    ctx.fillStyle = alloc
      ? (n.k === 2 ? '#ffd76a' : n.k === 1 ? '#cfe0ff' : '#e8c877')
      : (n.k === 2 ? '#7d6c34' : n.k === 1 ? '#3c4a70' : 'rgba(120,112,92,0.42)');
    ctx.fill();
  }
  const cnt = document.getElementById('tree-count');
  if (cnt) cnt.textContent = _treeAlloc.size ? `· ${_treeAlloc.size} nós alocados` : '';
}

function setupTreeCanvas() {
  const cv = document.getElementById('tree-canvas'); if (!cv || cv._wired) return; cv._wired = true;
  let drag = null;
  cv.addEventListener('mousedown', (e) => { drag = { x: e.clientX, y: e.clientY }; e.preventDefault(); });
  window.addEventListener('mousemove', (e) => {
    if (!drag || !_treeView) return;
    _treeView.ox += e.clientX - drag.x; _treeView.oy += e.clientY - drag.y;
    drag = { x: e.clientX, y: e.clientY }; drawTree();
  });
  window.addEventListener('mouseup', () => { drag = null; });
  cv.addEventListener('wheel', (e) => {
    if (!_treeView) return; e.preventDefault();
    const rect = cv.getBoundingClientRect(); const mx = e.clientX - rect.left, my = e.clientY - rect.top;
    const f = e.deltaY < 0 ? 1.15 : 1 / 1.15;
    const wx = (mx - _treeView.ox) / _treeView.scale, wy = (my - _treeView.oy) / _treeView.scale;
    _treeView.scale *= f; _treeView.ox = mx - wx * _treeView.scale; _treeView.oy = my - wy * _treeView.scale;
    drawTree();
  }, { passive: false });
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
  if (mod === 'lore') q.focus();
  else if (mod === 'assist') assistQ.focus();
}

// Pede ao serviço os dados que um módulo precisa. Usado ao abrir a janela E no
// refresh() de (re)conexão — senão uma janela restaurada fica presa no placeholder.
function sendModuleData(mod) {
  if (mod === 'lore') sendMsg({ type: 'timeline' });
  else if (mod === 'codex') { sendMsg({ type: 'state' }); renderCodexList(); }
  else if (mod === 'assist') { sendMsg({ type: 'assist-status' }); sendMsg({ type: 'assist-history' }); }
  else if (mod === 'story') { sendMsg({ type: 'story-history' }); sendMsg({ type: 'saga-recap' }); }
  else if (mod === 'saga') { requestSaga(); }
  else if (mod === 'trade') { sendMsg({ type: 'trade-currencies' }); sendMsg({ type: 'trade-listings' }); sendMsg({ type: 'trade-latest' }); }
  else if (mod === 'stats') { sendMsg({ type: 'stats' }); sendMsg({ type: 'usage' }); sendMsg({ type: 'scars' }); sendMsg({ type: 'networth' }); }
  else if (mod === 'tree') { loadTree(); }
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
  else openWindow('lore');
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
  sendMsg({ type: 'assist-forget', character: savedChar() });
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
// Aplica o char atual globalmente (Assist + Story) e recarrega o que depende dele.
function applyChar(name) {
  if (name) localStorage.setItem('assistChar', name); else localStorage.removeItem('assistChar');
  sendMsg({ type: 'state' });    // repopula o combo (com a seleção certa)
  sendMsg({ type: 'context' });
  if (isOpen('story')) { sendMsg({ type: 'story-history' }); sendMsg({ type: 'saga-recap' }); } // o Story percebe na hora
  if (isOpen('saga')) requestSaga();
  if (isOpen('assist')) { sendMsg({ type: 'assist-status' }); sendMsg({ type: 'assist-history' }); } // troca o chat pro char
}

function commitNewChar(raw) {
  const name = (raw || '').trim();
  if (charNew) charNew.classList.add('hidden');
  if (!name) { charCombo.value = savedChar() || ''; reevalIgnore(); return; }
  addManualChar(name);
  applyChar(name);
  reevalIgnore();
}

charCombo.addEventListener('change', () => {
  const name = charCombo.value; // '' = auto-detectar
  if (name === '__new__') {
    if (charNew) { charNew.value = ''; charNew.classList.remove('hidden'); charNew.focus(); reevalIgnore(); }
    return;
  }
  applyChar(name);
});

if (charNew) {
  charNew.addEventListener('keydown', (e) => {
    if (e.key === 'Enter') { e.preventDefault(); e.stopPropagation(); commitNewChar(charNew.value); }
    else if (e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); commitNewChar(''); }
  });
  charNew.addEventListener('blur', () => { if (!charNew.classList.contains('hidden')) commitNewChar(charNew.value); });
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
  if (ignore === mouseIgnored) return;
  mouseIgnored = ignore;
  window.companion.setIgnoreMouse(ignore);
}
function pointerOnChrome(x, y) {
  if (toneModal && !toneModal.hidden) return true;   // modal aberto captura tudo (bloqueia o jogo atrás)
  if (document.activeElement === charCombo || document.activeElement === charNew) return true;
  const el = document.elementFromPoint(x, y);
  return !!(el && el.closest('.win.open, #dock, #char-combo, #char-new, #story-toast.positionable, #story-toast.narrating, #area-guide.positionable'));
}
function updateIgnore(x, y) {
  if (drag || rz) { setIgnore(false); return; } // arrastando/redimensionando: mantém captura
  setIgnore(!pointerOnChrome(x, y));
}
function reevalIgnore() { updateIgnore(lastMouse.x, lastMouse.y); }

window.addEventListener('mousemove', (e) => {
  lastMouse.x = e.clientX; lastMouse.y = e.clientY;
  updateIgnore(e.clientX, e.clientY);
});

// Links externos renderizados no markdown: abrem no navegador (nunca navegam a overlay).
document.addEventListener('click', (e) => {
  const a = e.target && e.target.closest && e.target.closest('.ext-link');
  if (!a) return;
  e.preventDefault();
  const url = a.dataset.href;
  if (url && window.companion && window.companion.openExternal) window.companion.openExternal(url);
});

init();
