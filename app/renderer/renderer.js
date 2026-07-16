'use strict';

// ---- elements ----
const hud = document.getElementById('hud');
const backdrop = document.getElementById('backdrop');
const dock = document.getElementById('dock');
const panelTitle = document.getElementById('panel-title');
const panelFrontier = document.getElementById('panel-frontier');
const ctxLoc = document.getElementById('ctx-loc');
const ctxDeaths = document.getElementById('ctx-deaths');
const ctxChars = document.getElementById('ctx-chars');
const link = document.getElementById('link');
const timelineEl = document.getElementById('timeline');
const q = document.getElementById('q');
const send = document.getElementById('send');
const loreAnswer = document.getElementById('lore-answer');
const codexList = document.getElementById('codex-list');
const codexAnswer = document.getElementById('codex-answer');
const itemRead = document.getElementById('item-read');
const itemText = document.getElementById('item-text');
const assistChip = document.getElementById('assist-chip');
const assistToggle = document.getElementById('assist-toggle');
const assistReset = document.getElementById('assist-reset');
const assistOverride = document.getElementById('assist-override');
const assistChar = document.getElementById('assist-char');
const assistCode = document.getElementById('assist-code');
const assistQ = document.getElementById('assist-q');
const assistSend = document.getElementById('assist-send');
const assistStatus = document.getElementById('assist-status');
const assistAnswer = document.getElementById('assist-answer');

const MODULES = ['lore', 'story', 'trade', 'assist', 'codex', 'item'];
const TITLES = { lore: 'Lore', story: 'Story', trade: 'Trade', assist: 'Assistente', codex: 'Codex', item: 'Item Check' };

let ws = null, wsUrl = null, model = 'sonnet';
let openMod = null;
let streaming = false;
let streamTarget = null; // element receiving chunks
let characters = [];
let assistNeedBreak = false; // insert a paragraph break when text resumes after a tool

// ---- init ----
async function init() {
  const cfg = await window.companion.getConfig();
  model = cfg.model || 'sonnet';
  wsUrl = cfg.serviceUrl.replace(/^http/, 'ws') + '/ws';
  connect();
  window.companion.onShown(() => { refresh(); if (openMod === 'lore') q.focus(); });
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
  if (openMod === 'assist') sendMsg({ type: 'assist-status' });
}

function sendMsg(obj) {
  if (ws && ws.readyState === WebSocket.OPEN) ws.send(JSON.stringify(obj));
}

function setLink(on) {
  link.textContent = on ? 'LINK ●' : 'LINK ○';
  link.style.color = on ? 'var(--cyan)' : 'var(--ink-dim)';
}

// ---- incoming ----
function handle(raw) {
  let m; try { m = JSON.parse(raw); } catch { return; }
  switch (m.type) {
    case 'context': renderContext(m); break;
    case 'state': characters = m.characters || []; if (openMod === 'codex') renderCodexList(); break;
    case 'timeline': renderTimeline(m.entries || []); break;
    case 'assist-status': renderAssistStatus(m); break;
    case 'status':
      if (assistStatus) assistStatus.textContent = m.text || '';
      assistNeedBreak = true; // a tool ran; separate the next text turn from the last
      break;
    case 'start':
      streaming = true; lockInput(true);
      assistNeedBreak = false;
      if (assistStatus) assistStatus.textContent = '';
      if (panelFrontier) panelFrontier.textContent = m.frontier ? `▸ ${m.frontier}` : '';
      if (streamTarget) { streamTarget.className = 'answer caret'; streamTarget.textContent = ''; }
      break;
    case 'chunk':
      if (streamTarget) {
        if (assistNeedBreak && streamTarget === assistAnswer && streamTarget.textContent) {
          streamTarget.textContent += '\n\n';
        }
        assistNeedBreak = false;
        streamTarget.textContent += m.text || '';
        streamTarget.scrollTop = streamTarget.scrollHeight;
      }
      break;
    case 'done':
      streaming = false; lockInput(false);
      if (assistStatus) assistStatus.textContent = '';
      if (streamTarget) streamTarget.className = 'answer';
      break;
    case 'error':
      streaming = false; lockInput(false);
      if (assistStatus) assistStatus.textContent = '';
      if (streamTarget) { streamTarget.className = 'answer error'; streamTarget.textContent = '⚠ ' + (m.message || 'erro'); }
      break;
  }
}

function renderContext(m) {
  ctxLoc.textContent = m.location || '—';
  ctxDeaths.textContent = m.recentDeaths > 0 ? `☠ ${m.recentDeaths} recente(s)` : '';
  const chars = m.recentCharacters || [];
  ctxChars.textContent = chars.length ? `· viu ${chars.join(', ')}` : '';
}

const TL_ICONS = { act: '▸', endgame: '◈', death: '☠', beat: '“', level: '⬆' };
function renderTimeline(entries) {
  timelineEl.innerHTML = '';
  for (const e of entries) {
    const row = document.createElement('div');
    row.className = `tl-row ${e.kind}`;
    const ico = document.createElement('span');
    ico.className = `tl-ico ${e.kind}`; ico.textContent = TL_ICONS[e.kind] || '·';
    const txt = document.createElement('span');
    txt.className = 'tl-text'; txt.textContent = e.text;
    const loc = document.createElement('span');
    loc.className = 'tl-loc'; loc.textContent = e.location || '';
    row.append(ico, txt, loc);
    timelineEl.appendChild(row);
  }
  timelineEl.scrollTop = timelineEl.scrollHeight;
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
      document.querySelectorAll('.chip').forEach((c) => c.classList.remove('active'));
      chip.classList.add('active');
      askInto(codexAnswer, `Quem é ${name}? Responda em até 3 frases, sem spoiler além do meu ponto atual.`);
    });
    codexList.appendChild(chip);
  }
}

// ---- asking ----
function askInto(target, question) {
  if (streaming) return;
  if (!ws || ws.readyState !== WebSocket.OPEN) {
    target.className = 'answer error';
    target.textContent = '⚠ serviço offline.';
    return;
  }
  streamTarget = target;
  sendMsg({ type: 'ask', question, model });
}

function lockInput(locked) {
  q.disabled = locked; send.disabled = locked;
  if (assistQ) assistQ.disabled = locked;
  if (assistSend) assistSend.disabled = locked;
}

// ---- assist (coaching) ----
function savedChar() { return (localStorage.getItem('assistChar') || '').trim(); }

function renderAssistStatus(m) {
  if (!m.mcp) {
    assistChip.className = 'assist-chip none';
    assistChip.textContent = '⚠ engine do PoB não configurado (.mcp.json)';
    return;
  }
  // Prefer the character the user picked (persisted) over the log detection, which
  // is unreliable (party members' level-ups also log).
  const chosen = savedChar();
  if (chosen && !assistChar.value) assistChar.value = chosen;
  if (chosen) {
    assistChip.className = 'assist-chip';
    assistChip.textContent = `Analisando: ${chosen}`;
  } else if (m.character) {
    assistChip.className = 'assist-chip';
    assistChip.textContent = `Analisando: ${m.character.name} · ${m.character.cls} (detectado — confirme)`;
  } else {
    assistChip.className = 'assist-chip none';
    assistChip.textContent = m.login
      ? 'Personagem não definido — digite o nome ou cole um código'
      : 'Sem login GGG — cole um share code / link da build';
  }
}

function askAssist(reset = false) {
  if (streaming) return;
  if (!ws || ws.readyState !== WebSocket.OPEN) {
    assistAnswer.className = 'answer error';
    assistAnswer.textContent = '⚠ serviço offline.';
    return;
  }
  let question = assistQ.value.trim();
  if (!question) {
    if (!reset) return;
    question = 'Reanalise minha build atual do zero e aponte a maior fraqueza.';
  }
  streamTarget = assistAnswer;
  if (assistStatus) assistStatus.textContent = reset ? '▸ reimportando do zero…' : '▸ iniciando…';
  const msg = { type: 'assist', question };
  const code = assistCode.value.trim();
  const character = assistChar.value.trim() || savedChar();
  if (code) msg.code = code;
  if (character) { msg.character = character; localStorage.setItem('assistChar', character); }
  if (reset) msg.reset = true;
  sendMsg(msg);
}

// ---- module navigation ----
function openModule(mod) {
  openMod = mod;
  panelTitle.textContent = TITLES[mod] || mod;
  panelFrontier.textContent = '';
  MODULES.forEach((x) => { const v = document.getElementById('m-' + x); if (v) v.hidden = x !== mod; });
  document.querySelectorAll('.dock-btn').forEach((b) => b.classList.toggle('active', b.dataset.mod === mod));
  hud.classList.add('panel-open');
  if (mod === 'lore') { sendMsg({ type: 'timeline' }); q.focus(); }
  else if (mod === 'codex') { sendMsg({ type: 'state' }); renderCodexList(); }
  else if (mod === 'assist') { sendMsg({ type: 'assist-status' }); assistQ.focus(); }
}

function closePanel() {
  openMod = null;
  hud.classList.remove('panel-open');
  document.querySelectorAll('.dock-btn').forEach((b) => b.classList.remove('active'));
}

// ---- events ----
dock.addEventListener('click', (e) => {
  const btn = e.target.closest('.dock-btn');
  if (!btn) return;
  const mod = btn.dataset.mod;
  if (openMod === mod) closePanel(); else openModule(mod);
});

document.getElementById('panel-close').addEventListener('click', closePanel);
// Clicar NÃO fecha (pra poder interagir com o jogo sem o overlay sumir). Só ESC/F6 escondem.

send.addEventListener('click', () => {
  const question = q.value.trim();
  if (question) askInto(loreAnswer, question);
});
q.addEventListener('keydown', (e) => {
  if (e.key === 'Enter') { e.preventDefault(); const v = q.value.trim(); if (v) askInto(loreAnswer, v); }
});

itemRead.addEventListener('click', async () => {
  const t = ((await window.companion.clipboardRead()) || '').trim();
  itemText.textContent = t || '(clipboard vazio — dê Ctrl-C num item no jogo e clique de novo)';
});

assistToggle.addEventListener('click', () => {
  assistOverride.hidden = !assistOverride.hidden;
  if (!assistOverride.hidden) assistChar.focus();
});
assistSend.addEventListener('click', () => askAssist(false));
assistReset.addEventListener('click', () => askAssist(true));
assistQ.addEventListener('keydown', (e) => {
  if (e.key === 'Enter') { e.preventDefault(); askAssist(false); }
});

document.addEventListener('keydown', (e) => {
  if (e.key === 'Escape') {
    e.preventDefault();
    window.companion.hide(); // esconde o overlay mantendo o painel aberto (volta aberto no F6)
  }
});

// ---- painel móvel + redimensionável (persistido) ----
const panelEl = document.querySelector('.panel');
const panelHead = document.querySelector('.panel-head');
const panelResize = document.getElementById('panel-resize');
const GEO_KEY = 'panelGeo';
let drag = null, rz = null;

function switchToFreePosition() {
  const r = panelEl.getBoundingClientRect();
  panelEl.style.left = r.left + 'px';
  panelEl.style.top = r.top + 'px';
  panelEl.style.right = 'auto';
  panelEl.style.bottom = 'auto';
  panelEl.style.transform = 'none';
  return r;
}
function saveGeo() {
  const r = panelEl.getBoundingClientRect();
  const h = getComputedStyle(panelEl).getPropertyValue('--content-h').trim();
  localStorage.setItem(GEO_KEY, JSON.stringify({
    left: Math.round(r.left), top: Math.round(r.top),
    w: Math.round(r.width), h: h ? parseInt(h) : 0,
  }));
}
function restoreGeo() {
  let g; try { g = JSON.parse(localStorage.getItem(GEO_KEY)); } catch { g = null; }
  if (!g) return;
  panelEl.style.left = g.left + 'px'; panelEl.style.top = g.top + 'px';
  panelEl.style.right = 'auto'; panelEl.style.bottom = 'auto'; panelEl.style.transform = 'none';
  if (g.w) panelEl.style.width = g.w + 'px';
  if (g.h) panelEl.style.setProperty('--content-h', g.h + 'px');
}
restoreGeo();

panelHead.addEventListener('mousedown', (e) => {
  if (e.target.closest('#panel-close')) return;
  const r = switchToFreePosition();
  drag = { dx: e.clientX - r.left, dy: e.clientY - r.top };
  e.preventDefault();
});
panelResize.addEventListener('mousedown', (e) => {
  const r = panelEl.getBoundingClientRect();
  rz = { x: e.clientX, w: r.width };
  e.preventDefault(); e.stopPropagation();
});
window.addEventListener('mousemove', (e) => {
  if (drag) {
    const left = Math.max(0, Math.min(e.clientX - drag.dx, window.innerWidth - 140));
    const top = Math.max(26, Math.min(e.clientY - drag.dy, window.innerHeight - 60));
    panelEl.style.left = left + 'px'; panelEl.style.top = top + 'px';
  } else if (rz) {
    // largura apenas (resize lateral)
    const w = Math.max(360, Math.min(rz.w + (e.clientX - rz.x), window.innerWidth - 24));
    panelEl.style.width = w + 'px';
  }
});
window.addEventListener('mouseup', () => {
  if (drag || rz) saveGeo();
  drag = null; rz = null;
});

init();
