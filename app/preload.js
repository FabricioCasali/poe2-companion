'use strict';

const { contextBridge, ipcRenderer } = require('electron');

// Minimal, safe bridge: the renderer talks to the C# service over a WebSocket by
// itself; the main process supplies config, handles hide + "shown", and reads the
// clipboard for the Item Check action (PoE copies an item's text with Ctrl-C).
// Clipboard is read in the MAIN process (reliable) and returned via invoke.
contextBridge.exposeInMainWorld('companion', {
  getConfig: () => ipcRenderer.invoke('get-config'),
  hide: () => ipcRenderer.send('hide'),
  clipboardRead: () => ipcRenderer.invoke('clipboard-read'),
  clipboardWrite: (text) => ipcRenderer.send('clipboard-write', text),
  onShown: (cb) => ipcRenderer.on('shown', () => cb()),
  // HUD ligado/desligado (F6/ESC/bandeja). A janela em si nunca some — só o HUD (faixa/dock/painéis).
  onSetHud: (cb) => ipcRenderer.on('set-hud', (_e, on) => cb(!!on)),
  // Hotkey de avaliação de item (lê o clipboard e avalia upgrade+preço).
  onEvalItem: (cb) => ipcRenderer.on('eval-item', () => cb()),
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
  onTradeConnected: (cb) => ipcRenderer.on('trade-connected', (_e, info) => cb(info)),
});
