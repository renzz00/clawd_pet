// The overlay's only link to the app: frames and sounds in, mouse events out.
'use strict';
const { contextBridge, ipcRenderer } = require('electron');

contextBridge.exposeInMainWorld('pet', {
  onFrame: cb => ipcRenderer.on('frame', (_e, f) => cb(f)),
  onSound: cb => ipcRenderer.on('sound', (_e, name) => cb(name)),
  mouse: (type, button) => ipcRenderer.send('mouse', type, button),
});
