'use strict';

const { app, BrowserWindow, globalShortcut, ipcMain, screen, clipboard, shell, session, dialog, Tray, Menu, nativeImage } = require('electron');
const { spawn } = require('child_process');
const https = require('https');
const fs = require('fs');
const path = require('path');

const CONFIG = loadConfig();
let win = null;
let service = null;
let fgPoller = null;
let tray = null;

function loadConfig() {
  const defaults = {
    clientTxtPath: '',
    gameLanguage: '', // idioma do jogo (BCP-47: "pt-BR", "en", …). Vazio → pt-BR. EN é sempre fallback.
    model: 'sonnet',
    hotkey: 'CommandOrControl+Shift+Space',
    evalHotkey: 'CommandOrControl+D', // avaliar item copiado (Ctrl-C): upgrade + preço
    sellHotkey: 'Alt+C',              // avaliar item: VALE VENDER? (só preço)
    upgradeHotkey: 'Alt+V',           // avaliar item: É UPGRADE pra mim? (só comparação)
    bugHotkey: 'CommandOrControl+Shift+B', // captura de bug: abre o campo de anotação no overlay
    serviceUrl: 'http://127.0.0.1:8848',
    spawnService: true,
  };
  try {
    const raw = fs.readFileSync(path.join(__dirname, 'config.json'), 'utf8');
    return { ...defaults, ...JSON.parse(raw) };
  } catch {
    return defaults;
  }
}

// Start the C# service (already-built binary) as a child so the app is one click.
// If the binary isn't built yet, we skip and just connect to a running instance.
function startService() {
  if (!CONFIG.spawnService) return;
  // Resolve the build output dir under bin/Debug — the folder name carries the TFM
  // (e.g. net10.0-windows10.0.19041.0), so pick whichever one holds the built DLL.
  const debugRoot = path.join(__dirname, '..', 'service', 'bin', 'Debug');
  const DLL_NAME = 'PoeCompanion.Service.dll';
  let binDir = path.join(debugRoot, 'net10.0');
  if (!fs.existsSync(path.join(binDir, DLL_NAME)) && fs.existsSync(debugRoot)) {
    const hit = fs.readdirSync(debugRoot)
      .map((d) => path.join(debugRoot, d))
      .find((d) => fs.existsSync(path.join(d, DLL_NAME)));
    if (hit) binDir = hit;
  }
  const dll = path.join(binDir, DLL_NAME);
  if (!fs.existsSync(dll)) {
    console.warn(`[companion] serviço não compilado (${dll}). ` +
      `Rode "dotnet build" em service/, ou suba o serviço à parte.`);
    return;
  }
  service = spawn('dotnet', [dll], {
    cwd: binDir,
    env: {
      ...process.env,
      Companion__ClientTxtPath: CONFIG.clientTxtPath || '',
      Companion__GameLanguage: CONFIG.gameLanguage || '',
      Companion__Model: CONFIG.model || 'sonnet',
    },
    // windowsHide + piped stdio: no separate dotnet console window pops up.
    // We forward the service's logs into our own stdout instead.
    windowsHide: true,
    stdio: ['ignore', 'pipe', 'pipe'],
  });
  service.stdout.on('data', (d) => process.stdout.write(`[svc] ${d}`));
  service.stderr.on('data', (d) => process.stderr.write(`[svc] ${d}`));
  service.on('error', (err) => console.error('[companion] falha ao iniciar serviço:', err.message));
  service.on('exit', (code) => console.log('[companion] serviço encerrou com código', code));
}

// O overlay NÃO usa "owned window" (GWLP_HWNDPARENT) — isso quebrava o WASD (tecla segurada) do jogo.
// Em vez disso, a visibilidade é decidida por heurística de foreground (applyOverlayVisibility): um
// PowerShell longo reporta, a cada ~600ms, o processo em foreground (binds de item), o rect da janela
// do jogo (encaixe do overlay), o HWND do jogo e o HWND em foreground (comparação confiável de foco).
let lastForeground = null;
let lastShow = null;       // último estado de visibilidade do overlay (heurística de "não cobrir outro app")
let lastRectKey = null;
function startForegroundWatch() {
  // One long-lived PowerShell loop reports, every ~600ms: the foreground process name (for the
  // always-on-top logic) AND the Path of Exile window rectangle (so we can fit the overlay to the
  // game window instead of the whole desktop). Line format: "<procName>|left,top,right,bottom".
  const ps = [
    'Add-Type @"',
    'using System; using System.Runtime.InteropServices;',
    'public class FGWin {',
    '  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();',
    '  [DllImport("user32.dll")] public static extern int GetWindowThreadProcessId(IntPtr h, out int pid);',
    '  [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool GetWindowRect(IntPtr h, out RECT r);',
    '  [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool GetClientRect(IntPtr h, out RECT r);',
    '  [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool ClientToScreen(IntPtr h, ref POINT p);',
    '  public struct RECT { public int Left; public int Top; public int Right; public int Bottom; }',
    '  public struct POINT { public int X; public int Y; }',
    '}',
    '"@',
    'while ($true) {',
    '  $h = [FGWin]::GetForegroundWindow(); $p = 0',
    '  [void][FGWin]::GetWindowThreadProcessId($h, [ref]$p)',
    '  $fg = try { (Get-Process -Id $p -ErrorAction Stop).ProcessName } catch { "" }',
    '  $poe = Get-Process | Where-Object { $_.ProcessName -match "PathOfExile" -and $_.MainWindowHandle -ne 0 } | Select-Object -First 1',
    '  $rect = ""',
    '  if ($poe) {',
    '    $hg = $poe.MainWindowHandle',
    '    $c = New-Object FGWin+RECT',
    // Área-CLIENTE (não a janela): em modo windowed, exclui a barra de título/bordas do Windows, então
    // o overlay encaixa exatamente sobre o render do jogo (em borderless, cliente == janela).
    '    if ([FGWin]::GetClientRect($hg, [ref]$c)) {',
    '      $o = New-Object FGWin+POINT; $o.X = 0; $o.Y = 0',
    '      [void][FGWin]::ClientToScreen($hg, [ref]$o)',
    '      $rect = ("{0},{1},{2},{3}" -f $o.X, $o.Y, ($o.X + ($c.Right - $c.Left)), ($o.Y + ($c.Bottom - $c.Top)))',
    '    }',
    '  }',
    '  $hwnd = if ($poe) { "$($poe.MainWindowHandle)" } else { "" }',
    '  "$fg|$rect|$hwnd|$($h)"',
    '  [Console]::Out.Flush()',
    '  Start-Sleep -Milliseconds 600',
    '}',
  ].join('\n');
  try {
    fgPoller = spawn('powershell', ['-NoProfile', '-NonInteractive', '-Command', ps], { windowsHide: true });
  } catch (e) {
    console.error('[companion] watcher de foco falhou:', e.message);
    return;
  }
  let buf = '';
  fgPoller.stdout.on('data', (d) => {
    buf += d.toString();
    let i;
    while ((i = buf.indexOf('\n')) >= 0) {
      handleWatchLine(buf.slice(0, i).trim());
      buf = buf.slice(i + 1);
    }
  });
  fgPoller.on('error', (e) => console.error('[companion] watcher de foco:', e.message));
}

function handleWatchLine(line) {
  const parts = line.split('|');
  const proc = (parts[0] || '').trim();
  const rect = (parts[1] || '').trim();
  const gameHwnd = (parts[2] || '').trim();
  const fgHwnd = (parts[3] || '').trim();
  const gamePresent = gameHwnd !== '' && gameHwnd !== '0';

  // O jogo dita o MODO da janela: aberto → overlay; fechado → janela desktop normal.
  setMode(gamePresent ? 'overlay' : 'desktop');
  if (!gamePresent || currentMode !== 'overlay') return;

  const n = rect ? rect.split(',').map(Number) : [];
  const rectOk = n.length === 4 && n.every(Number.isFinite);
  const minimized = rectOk && (n[0] <= -30000 || n[1] <= -30000); // rect fora da tela = jogo minimizado

  applyForeground(proc);                                      // binds de item (com o jogo/overlay em foco)
  applyOverlayVisibility(proc, minimized, fgHwnd, gameHwnd);  // esconde só quando OUTRO app real está na frente
  if (rectOk && !minimized) applyGameRect(n[0], n[1], n[2], n[3]);
}

// Binds globais de avaliação de item: registradas só quando o jogo (ou o overlay) está em foco,
// para não vazar Ctrl+D/Alt+C/Alt+V em outros apps. A VISIBILIDADE do overlay NÃO é decidida aqui —
// quem cuida disso é applyOverlayVisibility (heurística de foreground).
function applyForeground(procName) {
  if (!win) return;
  const foreground = /pathofexile/i.test(procName) || win.isFocused();
  if (foreground === lastForeground) return;
  lastForeground = foreground;
  if (foreground) registerShortcuts();
  else unregisterShortcuts();
}

// Processos de shell/desktop — NÃO são "app real" que cobriria o jogo, então mantêm o overlay visível.
const SHELL_PROCS = /^(explorer|StartMenuExperienceHost|SearchHost|SearchApp|ShellExperienceHost|TextInputHost|LockApp|dwm|ApplicationFrameHost)$/i;

// Sem owned-window (ele quebrava o WASD do jogo — tecla segurada). Heurística de visibilidade: o
// overlay fica visível quando o JOGO está em foco, quando o próprio overlay está em foco (HUD aberto),
// ou quando o foco é o shell/desktop/menu iniciar (nada cobrindo o jogo). Esconde quando OUTRO app real
// está na frente, ou o jogo minimizou — assim nunca flutua sobre outra janela, sem tocar no input do jogo.
function applyOverlayVisibility(proc, minimized, fgHwnd, gameHwnd) {
  if (!win || currentMode !== 'overlay') return;
  // "Jogo em foco" por HANDLE (confiável) — não depende do nome do processo, que às vezes vem vazio
  // (Get-Process falha) e fazia o overlay aparecer sobre outro app (ex.: Discord).
  const fgGame = fgHwnd !== '' && fgHwnd === gameHwnd;
  const fgOverlay = win.isFocused();               // overlay em foco (HUD aberto)
  const fgShell = SHELL_PROCS.test(proc);          // desktop/menu iniciar → manter sobre o jogo
  const show = !minimized && (fgGame || fgOverlay || fgShell);
  if (show === lastShow) return;
  lastShow = show;
  if (show) {
    win.setAlwaysOnTop(true, 'screen-saver');
    if (!win.isVisible()) win.showInactive();
    // Reaparecendo por conta do JOGO em foreground: nunca voltar interativo por conta própria —
    // senão o clique/tecla que o jogador mirou no jogo aterrissa na janela transparente e mata o
    // WASD (BUG-0004). HUD aberto volta INERTE (painéis visíveis, pass-through); HUD fechado fica
    // pass-through. Só o F6 re-arma a interação.
    if (hudOn) setHudInert(true); else setInteractive(false);
  } else if (win.isVisible()) {
    // Vai esconder (outro app cobriu o jogo, ou minimizou): fixa o estado inerte pra que, ao
    // reaparecer, não volte interativo sozinho.
    if (hudOn) setHudInert(true); else setInteractive(false);
    win.hide();
  }
}

// Fit the overlay exactly over the game window. GetWindowRect gives PHYSICAL pixels; Electron's
// setBounds wants DIPs, so convert (matters on scaled displays). Skips minimized/garbage rects.
function applyGameRect(left, top, right, bottom) {
  if (!win || currentMode !== 'overlay') return;
  const width = right - left;
  const height = bottom - top;
  if (left <= -30000 || top <= -30000) return; // minimized (off-screen magic coords)
  if (width < 300 || height < 200) return;       // garbage / not a real game window
  const key = `${left},${top},${width},${height}`;
  if (key === lastRectKey) return;               // unchanged → nothing to do
  lastRectKey = key;
  let bounds;
  try { bounds = screen.screenToDipRect(win, { x: left, y: top, width, height }); }
  catch { bounds = { x: left, y: top, width, height }; }
  win.setBounds(bounds);
}

// ---- Conectar conta do trade: abre o site oficial, o jogador loga lá, e capturamos o cookie
// POESESSID da sessão dessa janela (o password é digitado no site do GGG, nunca por nós). O cookie
// é validado com UMA chamada autenticada ao trade antes de salvar, e gravado no arquivo que o
// pob_mcp lê. Isto NÃO automatiza trade — só captura a sessão que o próprio jogador criou.
const TRADE_PARTITION = 'persist:poe-trade';
let tradeLoginWin = null;

function poesessidFilePath() {
  const base = process.env.LOCALAPPDATA || app.getPath('userData');
  return path.join(base, 'pob2-mcp', 'poesessid.txt');
}

async function cookieHeaderFor(ses, url) {
  const cookies = await ses.cookies.get({ url });
  return cookies.map((c) => `${c.name}=${c.value}`).join('; ');
}
async function readPoesessid(ses) {
  const cookies = await ses.cookies.get({ url: 'https://www.pathofexile.com', name: 'POESESSID' });
  return cookies.length ? cookies[0].value : null;
}

// Prova que a sessão está logada: um POST autenticado ao search do trade (liga Standard, sempre
// existe). 200/429 = autenticado; 401/403 = ainda não logado. Manda todos os cookies da sessão
// (inclui cf_clearance do Cloudflare, se houver) pra bater igual ao browser.
function validateSessid(cookieHeader) {
  return new Promise((resolve) => {
    const body = JSON.stringify({ query: { status: { option: 'online' } }, sort: { price: 'asc' } });
    const req = https.request('https://www.pathofexile.com/api/trade2/search/poe2/Standard', {
      method: 'POST',
      headers: {
        'Content-Type': 'application/json',
        'Accept': 'application/json',
        'User-Agent': 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) pob2-mcp/1.0 (+price-check)',
        'Cookie': cookieHeader,
      },
    }, (res) => { res.resume(); resolve(res.statusCode === 200 || res.statusCode === 429); });
    req.on('error', () => resolve(false));
    req.setTimeout(15000, () => { req.destroy(); resolve(false); });
    req.write(body); req.end();
  });
}

// pushResult: empurra o resultado ao renderer via 'trade-connected'. Usado só quando o login
// NÃO parte do botão in-app (ex.: bandeja) — o botão já mostra o resultado pelo resolve do invoke.
async function tradeLogin(pushResult = false) {
  if (tradeLoginWin && !tradeLoginWin.isDestroyed()) { tradeLoginWin.focus(); return { ok: false, message: 'A janela de login já está aberta.' }; }
  const ses = session.fromPartition(TRADE_PARTITION);
  const w = new BrowserWindow({
    width: 980, height: 840, title: 'Entrar na conta do Path of Exile — captura do POESESSID p/ trade',
    autoHideMenuBar: true, backgroundColor: '#0d0d0d',
    webPreferences: { partition: TRADE_PARTITION, contextIsolation: true, nodeIntegration: false },
  });
  tradeLoginWin = w;

  return await new Promise((resolve) => {
    let done = false;
    let checking = false;
    async function tryCapture() {
      if (done || checking || w.isDestroyed()) return;
      const url = w.webContents.getURL();
      if (/\/login/i.test(url)) return;             // ainda na tela de login
      const sessid = await readPoesessid(ses);
      if (!sessid) return;
      checking = true;
      const cookieHeader = await cookieHeaderFor(ses, 'https://www.pathofexile.com');
      const valid = await validateSessid(cookieHeader);
      checking = false;
      if (!valid || done) return;                   // ainda não autenticado → segue esperando
      done = true;
      try {
        fs.mkdirSync(path.dirname(poesessidFilePath()), { recursive: true });
        fs.writeFileSync(poesessidFilePath(), sessid, 'utf8');
      } catch (e) { console.error('[companion] falha ao salvar POESESSID:', e.message); }
      if (pushResult && win) win.webContents.send('trade-connected', { ok: true, message: 'Trade conectado — POESESSID capturado e salvo.' });
      resolve({ ok: true, message: 'Trade conectado — POESESSID capturado e salvo.' });
      if (!w.isDestroyed()) w.close();
    }
    w.webContents.on('did-navigate', tryCapture);
    w.webContents.on('did-navigate-in-page', tryCapture);
    w.webContents.on('did-frame-navigate', tryCapture);
    w.on('closed', () => { tradeLoginWin = null; if (!done) resolve({ ok: false, message: 'Login cancelado — POESESSID não capturado.' }); });
    w.loadURL('https://www.pathofexile.com/login');
  });
}

// A janela tem DOIS modos, recriada na transição (frame/transparent são fixos na criação, não dá
// pra alternar em runtime):
//   'overlay'  — com o jogo aberto: sem moldura, transparente, click-through, ancorada ao jogo.
//   'desktop'  — com o jogo fechado: janela NATIVA normal (moldura, título, redimensiona, taskbar).
let currentMode = null;

// Opções da janela do overlay: cobre o display, transparente, sem moldura, sempre-no-topo.
function overlayOpts() {
  const { x, y, width, height } = screen.getPrimaryDisplay().bounds;
  return {
    x, y, width, height, show: false, frame: false, transparent: true,
    resizable: true, movable: true, minimizable: false, maximizable: false,
    fullscreenable: false, skipTaskbar: true, alwaysOnTop: true, hasShadow: false, roundedCorners: false,
  };
}

// Opções da janela desktop: janela normal do Windows (moldura nativa, opaca, redimensionável, taskbar).
function desktopOpts() {
  return {
    width: 1180, height: 760, minWidth: 900, minHeight: 560, show: false, center: true,
    title: 'PoE2 Companion', frame: true, transparent: false, backgroundColor: '#12100e',
    resizable: true, movable: true, minimizable: true, maximizable: true, fullscreenable: true,
    skipTaskbar: false, alwaysOnTop: false,
  };
}

function createWindow(mode) {
  currentMode = mode;
  lastShow = null;        // janela nova → reavalia visibilidade
  lastForeground = null;  // reavalia as binds
  lastRectKey = null;
  hudOn = false;          // janela nova começa com o HUD recolhido (overlay) / o renderer reabre no desktop
  hudInert = false;
  win = new BrowserWindow({
    ...(mode === 'overlay' ? overlayOpts() : desktopOpts()),
    webPreferences: {
      preload: path.join(__dirname, 'preload.js'),
      contextIsolation: true,
      nodeIntegration: false,
    },
  });

  if (mode === 'overlay') {
    // Float above fullscreen-ish windows (game must run in borderless/windowed).
    win.setAlwaysOnTop(true, 'screen-saver');
    win.setVisibleOnAllWorkspaces(true, { visibleOnFullScreen: true });
    // Perdeu o foco (clicou no jogo / tabulou) com o HUD interativo aberto → cai pra INERTE sem
    // recolher os painéis (BUG-0004). setHudInert marca hudInert ANTES do blur interno, então o
    // blur que ele mesmo dispara já vê o estado inerte e não re-entra aqui (sem loop).
    win.on('blur', () => {
      if (currentMode !== 'overlay' || !hudOn || hudInert) return;
      setHudInert(true);
    });
  }
  // O renderer lê o modo pela query (?mode=…) e ajusta o visual (opaco + barra própria no desktop).
  win.loadFile(path.join(__dirname, 'renderer', 'index.html'), { query: { mode } });

  win.webContents.once('did-finish-load', () => {
    if (mode === 'overlay') {
      win.setIgnoreMouseEvents(true); // click-through começa ligado (sem forward → sem flicker de cursor)
      win.setFocusable(false);        // NÃO-ativável enquanto joga: nunca rouba o "janela ativa" do jogo,
      win.showInactive();             // então o WASD (tecla segurada, precisa do jogo ativo) funciona.
    } else {
      win.show(); // janela normal: aparece e pode receber foco
    }
  });

  // Nunca navega: links externos vão pro navegador; navegação/nova janela é bloqueada.
  win.webContents.on('will-navigate', (e) => e.preventDefault());
  win.webContents.setWindowOpenHandler(({ url }) => {
    if (/^https?:\/\//i.test(url)) shell.openExternal(url);
    return { action: 'deny' };
  });

  // No modo desktop, fechar a janela (X) encerra o app — comportamento de aplicação normal. A troca
  // de modo usa destroy() (não dispara 'close'), então isto só pega o X do usuário.
  if (mode === 'desktop') win.on('close', () => { if (!isQuitting) quitApp(); });
}

// Troca de modo: recria a janela (cria a nova ANTES de destruir a antiga, pra nunca ficar sem janela).
function setMode(mode) {
  if (mode === currentMode) return;
  const old = win;
  createWindow(mode);
  if (old && !old.isDestroyed()) { try { old.destroy(); } catch { /* ignore */ } }
  if (mode === 'desktop') unregisterShortcuts(); // binds são coisa de jogo aberto
}

// A janela do overlay fica SEMPRE visível (transparente + click-through), para que a camada
// ambiente da crônica (o preview do story) possa aparecer sozinha enquanto uma entrada é escrita,
// mesmo com o HUD recolhido. O HUD tem TRÊS estados:
//   - fechado:           painéis escondidos, janela pass-through + não-focável (o jogo tem tudo).
//   - aberto-interativo: painéis visíveis, janela captura mouse/teclado (F6 abriu, dá pra digitar).
//   - aberto-inerte:     painéis VISÍVEIS mas janela pass-through + não-focável — o jogo continua
//                        recebendo clique/WASD. É pra cá que caímos ao devolver o foco ao jogo
//                        (blur/foreground) SEM recolher o HUD; o F6 re-arma pro interativo (BUG-0004).
// A fonte de verdade dos dois flags mora AQUI no main; o renderer é sincronizado via 'set-hud'.
let hudOn = false;       // HUD aberto (painéis renderizados)?
let hudInert = false;    // se aberto, está inerte (visível mas pass-through/não-focável)?

// Helper único de armar/desarmar a interação da janela do overlay — pra não espalhar
// setIgnoreMouseEvents/setFocusable/focus soltos pelo código. on: captura mouse + focável + foco;
// off: pass-through + não-focável (+ blur se estava focada). SEM forward:true (flicker de cursor
// banido), SEM owned-window (quebra WASD).
function setInteractive(on) {
  if (!win || currentMode !== 'overlay') return;
  if (on) {
    win.setIgnoreMouseEvents(false);
    win.setFocusable(true);
    win.focus();
  } else {
    win.setIgnoreMouseEvents(true);
    win.setFocusable(false);
    if (win.isFocused()) win.blur();
  }
}

// Alterna só o eixo interativo/inerte de um HUD já ABERTO (sem recolher os painéis). Marca hudInert
// ANTES de chamar setInteractive: assim o 'blur' que o próprio setInteractive(false) dispara já vê o
// estado inerte e não re-entra (evita loop). Sincroniza o renderer (classe hud-inert) via 'set-hud'.
function setHudInert(inert) {
  if (!win || currentMode !== 'overlay' || !hudOn) return;
  if (inert === hudInert) return;
  hudInert = inert;
  setInteractive(!inert);
  win.webContents.send('set-hud', hudOn, hudInert);
}

// focus=false: mostra o HUD SEM roubar o foco do teclado do jogo (avaliação de item por bind — dá pra
// dar Ctrl-C num item e Alt+C pra avaliar sem parar de jogar) → abre já em modo INERTE.
function setHud(on, focus = true) {
  if (!win) return;
  const wasOpen = hudOn;
  hudOn = on;
  if (currentMode === 'overlay') {
    if (on) {
      if (!win.isVisible()) win.showInactive();
      // Só (re)define o eixo interativo/inerte numa transição de fato (fechado→aberto). Se o HUD JÁ
      // estava aberto (ex.: digitando no Assist) e um bind de eval reabre, PRESERVA o estado atual —
      // não kicka de interativo pra inerte no meio da digitação.
      if (!wasOpen) { hudInert = !focus; setInteractive(focus); } // F6 → interativo; eval → inerte
    } else {
      hudInert = false;
      setInteractive(false);      // recolheu → pass-through, devolve mouse/teclado (e WASD) pro jogo
    }
  } else {
    hudInert = false;             // desktop é sempre janela normal, 100% interativa
  }
  win.webContents.send('set-hud', on, hudInert);
}

// F6: fechado → abre interativo; aberto-INERTE → re-arma interativo (NÃO fecha!); aberto-INTERATIVO → fecha.
function toggleHud() {
  if (!hudOn) { setHud(true, true); return; }
  if (currentMode === 'overlay' && hudInert) { setHudInert(false); return; }
  setHud(false);
}

// ---- Hotkeys globais: só ATIVOS com o jogo (ou o overlay) em foco. Fora disso, ficam desregistrados
// para não vazar em outros apps (Ctrl+D no console, Alt+C/V num editor, etc.). O watcher de foco
// (applyForeground) liga/desliga conforme o app em primeiro plano.
let shortcutsOn = false;
function registerEval(accel, mode, label) {
  if (!accel) return;
  const ok = globalShortcut.register(accel, () => {
    setHud(true, false); // mostra o HUD sem roubar o teclado do jogo (avalia o item sem interromper)
    if (win) win.webContents.send('eval-item', mode);
  });
  if (!ok) console.error(`[companion] não consegui registrar o hotkey de ${label} "${accel}".`);
}
function registerShortcuts() {
  if (shortcutsOn) return;
  shortcutsOn = true;
  if (CONFIG.hotkey && !globalShortcut.register(CONFIG.hotkey, toggleHud))
    console.error(`[companion] não consegui registrar o hotkey "${CONFIG.hotkey}".`);
  registerEval(CONFIG.evalHotkey, 'both', 'avaliação');
  registerEval(CONFIG.sellHotkey, 'sell', 'venda');
  registerEval(CONFIG.upgradeHotkey, 'upgrade', 'upgrade');
  // Captura de bug: herda o mesmo gate de foco (só registrado com o jogo/overlay em primeiro plano).
  if (CONFIG.bugHotkey && !globalShortcut.register(CONFIG.bugHotkey, () => {
    if (win && currentMode === 'overlay') setInteractive(true); // arma p/ digitar no campo de captura
    if (win) win.webContents.send('bug-capture-open');
  })) console.error(`[companion] não consegui registrar o hotkey de captura "${CONFIG.bugHotkey}".`);
}
function unregisterShortcuts() {
  if (!shortcutsOn) return;
  shortcutsOn = false;
  globalShortcut.unregisterAll();
}

let isQuitting = false;
function quitApp() { isQuitting = true; app.quit(); } // will-quit encerra serviço + watcher

// Ícone na bandeja do sistema: o overlay não tem barra de tarefas (skipTaskbar), então este é o
// único jeito de encerrar de vez — o clique alterna o overlay; "Sair" mata o app e o serviço.
function createTray() {
  try {
    const icon = nativeImage.createFromPath(path.join(__dirname, 'tray-icon.png'));
    tray = new Tray(icon.isEmpty() ? nativeImage.createEmpty() : icon);
    tray.setToolTip('PoE2 Companion');
    tray.setContextMenu(Menu.buildFromTemplate([
      { label: 'Mostrar / ocultar HUD (F6)', click: toggleHud },
      { label: 'Conectar conta do trade (POESESSID)…', click: () => { tradeLogin(true); } },
      { type: 'separator' },
      { label: 'Sair (encerrar app e serviço)', click: quitApp },
    ]));
    tray.on('click', toggleHud);
  } catch (e) {
    console.error('[companion] não consegui criar o ícone da bandeja:', e.message);
  }
}

app.whenReady().then(() => {
  startService();
  // Começa como janela desktop normal (jogo geralmente fechado ao abrir o companion); o watcher
  // troca pra overlay assim que detectar o PoE aberto.
  createWindow('desktop');
  createTray();
  startForegroundWatch();
  // As binds globais (F6 + avaliação de item) são registradas pelo watcher de foco (applyForeground)
  // só quando o jogo/overlay está em primeiro plano — para não interferir em outros apps.

  ipcMain.handle('get-config', () => ({
    serviceUrl: CONFIG.serviceUrl,
    model: CONFIG.model,
    hotkey: CONFIG.hotkey,
  }));
  ipcMain.handle('clipboard-read', () => clipboard.readText());
  ipcMain.on('clipboard-write', (_e, text) => { if (typeof text === 'string') clipboard.writeText(text); });
  ipcMain.on('hide', () => setHud(false)); // ESC recolhe o HUD (a janela continua visível p/ o preview)
  ipcMain.on('toggle-hud', () => toggleHud());   // botão "▤ Menu" na barra do topo alterna o dock (mesmo que F6)
  // Toggle mouse capture for click-through. forward:true keeps mousemove flowing while ignoring,
  // so the renderer can detect when the cursor comes back over a panel.
  ipcMain.on('set-ignore-mouse', (_e, ignore) => {
    // Click-through só no overlay; a janela desktop é sempre 100% interativa. O renderer pede
    // ignore=true (recolhido/inerte/área vazia) ou ignore=false (sobre painel / arrastando). Delegamos
    // ao MESMO helper que arma/desarma a interação, pra não divergir do resto do fluxo (BUG-0004).
    if (win && currentMode === 'overlay') setInteractive(!ignore);
  });
  // Abre link externo (ex.: busca do trade) no navegador — só http/https, nunca na janela do overlay.
  ipcMain.on('open-external', (_e, url) => {
    if (typeof url === 'string' && /^https?:\/\//i.test(url)) shell.openExternal(url);
  });
  // Conectar conta do trade: abre o login oficial e captura o POESESSID por callback.
  ipcMain.handle('trade-login', () => tradeLogin());

  // Crônica: abrir a pasta / exportar (salvar como) o .md do personagem.
  ipcMain.handle('chronicle-open-folder', () => {
    const dir = path.join(process.env.LOCALAPPDATA || app.getPath('userData'), 'poe2-companion', 'chronicles');
    return shell.openPath(dir);
  });
  ipcMain.handle('chronicle-export', async (_e, character) => {
    const dir = path.join(process.env.LOCALAPPDATA || app.getPath('userData'), 'poe2-companion', 'chronicles');
    const safe = String(character || 'personagem').replace(/[<>:"/\\|?*]/g, '_').trim() || 'personagem';
    const src = path.join(dir, safe + '.md');
    if (!fs.existsSync(src)) return { ok: false, message: 'ainda não há crônica para este personagem.' };
    const { canceled, filePath } = await dialog.showSaveDialog(win, {
      title: 'Exportar crônica', defaultPath: `Cronica de ${safe}.md`,
      filters: [{ name: 'Markdown', extensions: ['md'] }, { name: 'Texto', extensions: ['txt'] }],
    });
    if (canceled || !filePath) return { ok: false, message: 'cancelado' };
    try { fs.copyFileSync(src, filePath); return { ok: true, message: 'crônica exportada.' }; }
    catch (e) { return { ok: false, message: 'falha ao salvar: ' + e.message }; }
  });

  // Captura de bug: grava o snapshot montado no renderer em backlog/inbox/CAP-<ts>.md (repo root, não app/).
  // Main é autoritativo do timestamp/id — o ts do payload não entra no nome do arquivo (nada controlado pelo usuário).
  ipcMain.handle('backlog-capture', (_e, p) => {
    try {
      const dir = path.join(__dirname, '..', 'backlog', 'inbox');
      fs.mkdirSync(dir, { recursive: true });
      const d = new Date();
      const pad = (n) => String(n).padStart(2, '0');
      const id = `CAP-${d.getFullYear()}${pad(d.getMonth() + 1)}${pad(d.getDate())}-${pad(d.getHours())}${pad(d.getMinutes())}${pad(d.getSeconds())}`;
      const file = path.join(dir, `${id}.md`);
      fs.writeFileSync(file, buildCaptureMd(id, p, d), 'utf8');
      return { ok: true, id, file };
    } catch (e) { return { ok: false, message: e.message }; }
  });
});

// Monta o markdown da captura de playtest seguindo o schema do backlog (frontmatter inbox/playtest).
// `p` é o payload do renderer { note, char, area, toggles, recentWs:[{ts,type}] }; `d` é o Date do main.
function buildCaptureMd(id, p, d) {
  const pad = (n) => String(n).padStart(2, '0');
  const day = `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
  const clock = `${pad(d.getHours())}:${pad(d.getMinutes())}:${pad(d.getSeconds())}`;
  const dash = (v) => (v && String(v).trim()) ? String(v).trim() : '—';
  const char = dash(p && p.char);
  const area = dash(p && p.area);
  const note = (p && p.note && String(p.note).trim()) ? String(p.note).trim() : '(sem descrição)';
  const toggles = (p && p.toggles) || {};
  const togStr = Object.keys(toggles).length
    ? Object.keys(toggles).map((k) => `${k}=${toggles[k] ? 'on' : 'off'}`).join(' · ')
    : '—';
  const ws = Array.isArray(p && p.recentWs) ? p.recentWs : [];
  const wsLines = ws.length
    ? ws.map((e) => {
        const t = new Date(e && e.ts ? e.ts : Date.now());
        return `- ${pad(t.getHours())}:${pad(t.getMinutes())}:${pad(t.getSeconds())} · ${e && e.type ? e.type : '?'}`;
      }).join('\n')
    : '- (nenhuma)';
  return `---
id: ${id}
type: bug
status: inbox
source: playtest
created: ${day}
---

# Captura de playtest — ${area} (${char})

**Quando:** ${day} ${clock}
**Char:** ${char}
**Área:** ${area}
**Toggles:** ${togStr}

## Descrição
${note}

## Últimas mensagens WS (${ws.length})
${wsLines}
`;
}

app.on('will-quit', () => {
  globalShortcut.unregisterAll();
  if (tray) { try { tray.destroy(); } catch { /* ignore */ } tray = null; }
  if (fgPoller && !fgPoller.killed) {
    try { fgPoller.kill(); } catch { /* ignore */ }
  }
  if (service && !service.killed) {
    try { service.kill(); } catch { /* ignore */ }
  }
});

// Overlay app: no dock/taskbar lifecycle; stay alive with no windows open — a menos que o
// usuário tenha pedido "Sair" pela bandeja.
app.on('window-all-closed', (e) => { if (!isQuitting) e.preventDefault(); });
