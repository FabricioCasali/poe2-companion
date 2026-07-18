'use strict';

const { app, BrowserWindow, globalShortcut, ipcMain, screen, clipboard, Tray, Menu, nativeImage } = require('electron');
const { spawn } = require('child_process');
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
  const keepTop = /pathofexile/i.test(procName) || win.isFocused();
  if (keepTop === lastKeepTop) return;
  lastKeepTop = keepTop;
  if (keepTop) win.setAlwaysOnTop(true, 'screen-saver');
  else win.setAlwaysOnTop(false);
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

  // Start click-through: the whole overlay lets the mouse pass to the game until the renderer
  // says the cursor is over a panel/dock. forward:true still delivers mousemove so it can tell.
  win.webContents.once('did-finish-load', () => win.setIgnoreMouseEvents(true, { forward: true }));
}

function toggleWindow() {
  if (!win) return;
  if (win.isVisible()) {
    win.hide();
  } else {
    win.show();
    win.focus();
    win.webContents.send('shown');
  }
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
      { label: 'Mostrar / ocultar overlay', click: toggleWindow },
      { type: 'separator' },
      { label: 'Sair (encerrar app e serviço)', click: quitApp },
    ]));
    tray.on('click', toggleWindow);
  } catch (e) {
    console.error('[companion] não consegui criar o ícone da bandeja:', e.message);
  }
}

app.whenReady().then(() => {
  startService();
  createWindow();
  createTray();
  startForegroundWatch();

  const ok = globalShortcut.register(CONFIG.hotkey, toggleWindow);
  if (!ok) console.error(`[companion] não consegui registrar o hotkey "${CONFIG.hotkey}".`);

  ipcMain.handle('get-config', () => ({
    serviceUrl: CONFIG.serviceUrl,
    model: CONFIG.model,
    hotkey: CONFIG.hotkey,
  }));
  ipcMain.handle('clipboard-read', () => clipboard.readText());
  ipcMain.on('hide', () => win && win.hide());
  // Toggle mouse capture for click-through. forward:true keeps mousemove flowing while ignoring,
  // so the renderer can detect when the cursor comes back over a panel.
  ipcMain.on('set-ignore-mouse', (_e, ignore) => {
    if (win) win.setIgnoreMouseEvents(!!ignore, { forward: true });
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
