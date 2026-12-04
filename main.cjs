const { app, BrowserWindow, Menu, ipcMain } = require("electron");
const { pathToFileURL } = require("node:url");
const path = require("node:path");
const { mkdtempSync, rmSync } = require("node:fs");
const { tmpdir } = require("node:os");
const { setupRuntime } = require("./runtime.cjs");

app.enableSandbox();
app.setName("Sypac");
const entry = path.join(__dirname, "UI", "sypac.html");
const pageUrl = pathToFileURL(entry).href;
const verify = process.argv.includes("--verify-ui");
if (verify) {
  const scratch = mkdtempSync(path.join(tmpdir(), "sypac-verify-"));
  app.setPath("userData", scratch);
  process.once("exit", () => rmSync(scratch, { recursive: true, force: true }));
}

async function createWindow() {
  const window = new BrowserWindow({
    title: "Sypac",
    width: 1500,
    height: 940,
    minWidth: 390,
    minHeight: 560,
    show: false,
    backgroundColor: "#25262c",
    icon: path.join(__dirname, "UI", "AppIcon.png"),
    webPreferences: {
      contextIsolation: true,
      nodeIntegration: false,
      sandbox: true,
      preload: path.join(__dirname, "bridge.cjs"),
      partition: "sypac-local"
    }
  });
  window.webContents.on("will-navigate", (event, url) => {
    if (url !== pageUrl) event.preventDefault();
  });
  window.webContents.setWindowOpenHandler(() => ({ action: "deny" }));
  const session = window.webContents.session;
  session.setPermissionRequestHandler((_contents, _permission, respond) => respond(false));
  session.webRequest.onBeforeRequest({ urls: ["http://*/*", "https://*/*"] }, (_request, respond) =>
    respond({ cancel: true })
  );
  if (process.platform !== "darwin") window.removeMenu();

  await window.loadFile(entry);
  if (!verify) {
    window.show();
    return;
  }

  const result = await window.webContents.executeJavaScript(`(async () => {
    const waitFor = async (check) => {
      for (let attempt = 0; attempt < 80; attempt++) {
        if (check()) return;
        await new Promise(resolve => setTimeout(resolve, 25));
      }
      throw new Error("Timed out waiting for the Sypac view.");
    };
    const upload = (selector, filename, source) => {
      const input = document.querySelector(selector);
      const transfer = new DataTransfer();
      transfer.items.add(new File([source], filename));
      input.files = transfer.files;
      input.dispatchEvent(new Event("change"));
    };
    await waitFor(() => document.querySelector("#session-label").textContent.startsWith("Ready."));
    const preview = document.querySelector("#game-preview");
    const isEmpty = () => !!preview.querySelector("#capture-empty") && !preview.querySelector("img") &&
      getComputedStyle(preview).backgroundImage === "none";
    if (!isEmpty()) throw new Error("Expected an empty game preview at startup.");
    document.querySelector('[data-page="detection"]').click();
    const canvas = document.createElement("canvas");
    const png = await new Promise(resolve => canvas.toBlob(resolve, "image/png"));
    upload("#capture-file", "Verify capture.png", png);
    await preview.querySelector("img").decode();
    document.querySelector('[data-page="detection"]').click();
    document.querySelector("#reset-capture").click();
    if (!isEmpty()) throw new Error("Expected an empty game preview after clearing the capture.");
    document.querySelector('[data-page="configs"]').click();
    const profile = ["[Selector]","Format=2","Count=0","[Map]","Width=800","Height=600","[Settings]","Mode=Story","Map=Verify Map"].join("\\n");
    upload("#profile-file", "Verify.txt", profile);
    await waitFor(() => document.querySelector("#action-map")?.textContent.includes("Verify Map"));
    document.querySelector("#action-x").value = 200;
    document.querySelector("#action-y").value = 100;
    document.querySelector("#action-wave").value = 6;
    document.querySelector("#action-upgrade").value = "MAX";
    document.querySelector("#action-priority").value = "closest";
    document.querySelector("#action-ability").checked = true;
    document.querySelector("#add-action-form").requestSubmit();
    await waitFor(() => document.querySelector("#profile-action-list")?.textContent.includes("(200, 100)"));
    document.querySelector('[data-page="recorder"]').click();
    upload("#recording-file", "Verify recording.json", JSON.stringify({version: 1, width: 800, height: 600, duration: 15,
      events: [{action:"keyDown", key:"A", at:1},{action:"keyUp", key:"A", at:10}]}));
    await waitFor(() => document.querySelector("#recorder-summary")?.textContent.includes("2 events"));
    const persisted = await window.sypac.load();
    document.querySelector('[data-page="main"]').click();
    const screen = await window.sypac.run({command: "screen"});
    return {
    title: document.title,
    items: document.querySelectorAll(".tracked-item-card").length,
    overview: document.querySelector("#overview h1")?.textContent.trim(),
    screen: screen.width > 0,
    workspace: persisted.profiles[0]?.actions.length === 1 && persisted.profiles[0].actions[0].wave === 6 &&
      persisted.profiles[0].actions[0].upgrade === "MAX" && persisted.profiles[0].actions[0].priority === "closest" &&
      persisted.profiles[0].actions[0].autoAbility && persisted.recordings[0]?.data.events.length === 2,
    isolation: typeof require === "undefined" && typeof process === "undefined"
    };
  })()`);
  if (result.title !== "Sypac" || result.items !== 10 || !result.screen || !result.workspace ||
      result.overview !== "Overview" || !result.isolation) {
    throw new Error(JSON.stringify(result));
  }
  console.log("Verified packaged dashboard, capture import and clear, profile import, Action editor, recording import and native engine.");
  app.exit(0);
}

function reportFailure(error) {
  console.error(error);
  app.exit(1);
}

app.whenReady().then(async () => {
  setupRuntime({ app, ipcMain, pageUrl });
  if (process.platform === "darwin") {
    Menu.setApplicationMenu(Menu.buildFromTemplate([
      { role: "appMenu" }, { role: "editMenu" }, { role: "viewMenu" }, { role: "windowMenu" }
    ]));
  }
  await createWindow();
}).catch(reportFailure);

app.on("activate", () => {
  if (BrowserWindow.getAllWindows().length === 0) createWindow().catch(reportFailure);
});
app.on("window-all-closed", () => {
  if (process.platform !== "darwin") app.quit();
});
