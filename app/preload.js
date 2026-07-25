'use strict';

const { contextBridge, ipcRenderer } = require('electron');

// Minimal, safe bridge: the renderer talks to the C# service over a WebSocket by
// itself; the main process supplies config, handles hide, and reads the
// clipboard for the Item Check action (PoE copies an item's text with Ctrl-C).
// Clipboard is read in the MAIN process (reliable) and returned via invoke.
contextBridge.exposeInMainWorld('companion', {
  getConfig: () => ipcRenderer.invoke('get-config'),
  hide: () => ipcRenderer.send('hide'),
  toggleHud: () => ipcRenderer.send('toggle-hud'),
  clipboardRead: () => ipcRenderer.invoke('clipboard-read'),
  clipboardWrite: (text) => ipcRenderer.send('clipboard-write', text),
  // HUD ligado/desligado (F6/ESC/bandeja) + flag INERTE (aberto mas pass-through/não-focável). A
  // janela em si nunca some — só o HUD (faixa/dock/painéis) e o nível de interação mudam.
  onSetHud: (cb) => ipcRenderer.on('set-hud', (_e, on, inert) => cb(!!on, !!inert)),
  // Hotkeys de avaliação de item. Passa o MODO: 'both' (upgrade+preço) | 'sell' (vale vender?) | 'upgrade' (é upgrade?).
  onEvalItem: (cb) => ipcRenderer.on('eval-item', (_e, mode) => cb(mode || 'both')),
  // Click-through: the renderer tells main to capture the mouse only while the cursor is over a
  // panel/dock (so empty areas pass clicks to the game). forward:true keeps mousemove flowing.
  setIgnoreMouse: (ignore) => ipcRenderer.send('set-ignore-mouse', ignore),
  // Abre um link http(s) no navegador padrão (ex.: a busca do trade). Main valida o esquema.
  openExternal: (url) => ipcRenderer.send('open-external', url),
  // Conecta a conta do trade: abre o login oficial, captura o POESESSID. Resolve {ok, message}.
  tradeLogin: () => ipcRenderer.invoke('trade-login'),
  // Crônica: abrir a pasta / exportar (salvar como) o .md do personagem.
  chronicleOpenFolder: () => ipcRenderer.invoke('chronicle-open-folder'),
  chronicleExport: (character) => ipcRenderer.invoke('chronicle-export', character),
  // Captura de bug por hotkey: grava um CAP-<ts>.md em backlog/inbox/ com o snapshot montado no renderer.
  backlogCapture: (payload) => ipcRenderer.invoke('backlog-capture', payload),
  onBugCaptureOpen: (cb) => ipcRenderer.on('bug-capture-open', () => cb()),
  onTradeConnected: (cb) => ipcRenderer.on('trade-connected', (_e, info) => cb(info)),
});
