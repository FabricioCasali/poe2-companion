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
    model: 'sonnet',
    hotkey: 'CommandOrControl+Shift+Space',
    evalHotkey: 'CommandOrControl+D', // avaliar item copiado (Ctrl-C): upgrade + preço
    sellHotkey: 'Alt+C',              // avaliar item: VALE VENDER? (só preço)
    upgradeHotkey: 'Alt+V',           // avaliar item: É UPGRADE pra mim? (só comparação)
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
  const binDir = path.join(__dirname, '..', 'service', 'bin', 'Debug', 'net10.0');
  const dll = path.join(binDir, 'PoeCompanion.Service.dll');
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

// Keep the overlay always-on-top ONLY while Path of Exile (or the overlay itself) is the
// foreground app — so it doesn't float over other apps (browser, calls) when you alt-tab.
// A single long-lived PowerShell loop reports the foreground process name every ~600ms.
let lastKeepTop = null;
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
    '  public struct RECT { public int Left; public int Top; public int Right; public int Bottom; }',
    '}',
    '"@',
    'while ($true) {',
    '  $h = [FGWin]::GetForegroundWindow(); $p = 0',
    '  [void][FGWin]::GetWindowThreadProcessId($h, [ref]$p)',
    '  $fg = try { (Get-Process -Id $p -ErrorAction Stop).ProcessName } catch { "" }',
    '  $poe = Get-Process | Where-Object { $_.ProcessName -match "PathOfExile" -and $_.MainWindowHandle -ne 0 } | Select-Object -First 1',
    '  $rect = ""',
    '  if ($poe) {',
    '    $r = New-Object FGWin+RECT',
    '    if ([FGWin]::GetWindowRect($poe.MainWindowHandle, [ref]$r)) { $rect = ("{0},{1},{2},{3}" -f $r.Left, $r.Top, $r.Right, $r.Bottom) }',
    '  }',
    '  "$fg|$rect"',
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
  const bar = line.indexOf('|');
  const proc = bar >= 0 ? line.slice(0, bar) : line;
  const rect = bar >= 0 ? line.slice(bar + 1) : '';
  applyForeground(proc.trim());
  if (rect) {
    const n = rect.split(',').map(Number);
    if (n.length === 4 && n.every(Number.isFinite)) applyGameRect(n[0], n[1], n[2], n[3]);
  }
}

function applyForeground(procName) {
  if (!win) return;
  // Ativo = jogo em foco OU o overlay focado. Controla o always-on-top E as binds globais.
  const active = /pathofexile/i.test(procName) || win.isFocused();
  if (active === lastKeepTop) return;
  lastKeepTop = active;
  if (active) { win.setAlwaysOnTop(true, 'screen-saver'); registerShortcuts(); }
  else { win.setAlwaysOnTop(false); unregisterShortcuts(); }
}

// Fit the overlay exactly over the game window. GetWindowRect gives PHYSICAL pixels; Electron's
// setBounds wants DIPs, so convert (matters on scaled displays). Skips minimized/garbage rects.
function applyGameRect(left, top, right, bottom) {
  if (!win) return;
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

function createWindow() {
  // Cover the whole display: the hub is a full-screen overlay (bottom dock +
  // top context strip + a rising panel), mostly transparent so the game shows.
  const { x, y, width, height } = screen.getPrimaryDisplay().bounds;
  win = new BrowserWindow({
    x, y, width, height,
    show: false,
    frame: false,
    transparent: true,
    // resizable/movable so we can programmatically fit the overlay to the game window (the user
    // can't grab it anyway — it's frameless with no drag region).
    resizable: true,
    movable: true,
    minimizable: false,
    maximizable: false,
    fullscreenable: false,
    skipTaskbar: true,
    alwaysOnTop: true,
    hasShadow: false,
    roundedCorners: false,
    webPreferences: {
      preload: path.join(__dirname, 'preload.js'),
      contextIsolation: true,
      nodeIntegration: false,
    },
  });
  // Float above fullscreen-ish windows (game must run in borderless/windowed).
  win.setAlwaysOnTop(true, 'screen-saver');
  win.setVisibleOnAllWorkspaces(true, { visibleOnFullScreen: true });
  win.loadFile(path.join(__dirname, 'renderer', 'index.html'));

  // Start click-through and mostra a janela SEM roubar foco (showInactive): assim a camada
  // ambiente da crônica já pode aparecer sobre o jogo, com o HUD recolhido, sem tirar o foco.
  win.webContents.once('did-finish-load', () => {
    win.setIgnoreMouseEvents(true, { forward: true });
    win.showInactive();
  });

  // A overlay nunca navega: links externos abrem no navegador (via 'open-external'); qualquer
  // tentativa de navegação/nova janela é bloqueada para não substituir o HUD.
  win.webContents.on('will-navigate', (e) => e.preventDefault());
  win.webContents.setWindowOpenHandler(({ url }) => {
    if (/^https?:\/\//i.test(url)) shell.openExternal(url);
    return { action: 'deny' };
  });
}

// A janela do overlay fica SEMPRE visível (transparente + click-through), para que a camada
// ambiente da crônica (o preview do story) possa aparecer sozinha enquanto uma entrada é escrita,
// mesmo com o HUD recolhido. O F6 alterna só o HUD (faixa/dock/painéis) — não a janela — e ao
// ligar traz o foco (para digitar no Assist); ao desligar devolve o foco ao jogo.
let hudOn = false;
// focus=false: mostra o HUD SEM roubar o foco do teclado do jogo (para a avaliação de item por bind —
// assim dá pra dar Ctrl-C num item e Alt+C pra avaliar sem parar de jogar).
function setHud(on, focus = true) {
  if (!win) return;
  hudOn = on;
  if (on) { if (!win.isVisible()) win.showInactive(); if (focus) win.focus(); }
  else if (win.isVisible()) win.blur();
  win.webContents.send('set-hud', on);
}
function toggleHud() { setHud(!hudOn); }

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
  createWindow();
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
  // Toggle mouse capture for click-through. forward:true keeps mousemove flowing while ignoring,
  // so the renderer can detect when the cursor comes back over a panel.
  ipcMain.on('set-ignore-mouse', (_e, ignore) => {
    if (win) win.setIgnoreMouseEvents(!!ignore, { forward: true });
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
});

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
