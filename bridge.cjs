const { contextBridge, ipcRenderer } = require("electron");

contextBridge.exposeInMainWorld("sypac", {
  load: () => ipcRenderer.invoke("sypac:load"),
  save: workspace => ipcRenderer.invoke("sypac:save", workspace),
  importProfile: (text, name) => ipcRenderer.invoke("sypac:profile", { text, name }),
  importRecording: data => ipcRenderer.invoke("sypac:recording", data),
  run: request => ipcRenderer.invoke("sypac:run", request),
  control: command => ipcRenderer.invoke("sypac:control", command),
  onStatus: callback => ipcRenderer.on("sypac:status", (_event, message) => callback(message))
});
