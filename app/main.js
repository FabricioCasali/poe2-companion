'use strict';

const { app, BrowserWindow, globalShortcut, ipcMain, screen, clipboard } = require('electron');
const { spawn } = require('child_process');
const fs = require('fs');
const path = require('path');

const CONFIG = loadConfig();
let win = null;
let service = null;
let fgPoller = null;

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
function startForegroundWatch() {
  const ps = [
    'Add-Type @"',
    'using System; using System.Runtime.InteropServices;',
    'public class FGWin {',
    '  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();',
    '  [DllImport("user32.dll")] public static extern int GetWindowThreadProcessId(IntPtr h, out int pid);',
    '}',
    '"@',
    'while ($true) {',
    '  $h = [FGWin]::GetForegroundWindow(); $p = 0',
    '  [void][FGWin]::GetWindowThreadProcessId($h, [ref]$p)',
    '  try { (Get-Process -Id $p -ErrorAction Stop).ProcessName } catch { "" }',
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
      applyForeground(buf.slice(0, i).trim());
      buf = buf.slice(i + 1);
    }
  });
  fgPoller.on('error', (e) => console.error('[companion] watcher de foco:', e.message));
}

function applyForeground(procName) {
  if (!win) return;
  const keepTop = /pathofexile/i.test(procName) || win.isFocused();
  if (keepTop === lastKeepTop) return;
  lastKeepTop = keepTop;
  if (keepTop) win.setAlwaysOnTop(true, 'screen-saver');
  else win.setAlwaysOnTop(false);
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
    resizable: false,
    movable: false,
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

app.whenReady().then(() => {
  startService();
  createWindow();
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
});

app.on('will-quit', () => {
  globalShortcut.unregisterAll();
  if (fgPoller && !fgPoller.killed) {
    try { fgPoller.kill(); } catch { /* ignore */ }
  }
  if (service && !service.killed) {
    try { service.kill(); } catch { /* ignore */ }
  }
});

// Overlay app: no dock/taskbar lifecycle; stay alive with no windows open.
app.on('window-all-closed', (e) => e.preventDefault());
