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
  onShown: (cb) => ipcRenderer.on('shown', () => cb()),
});
