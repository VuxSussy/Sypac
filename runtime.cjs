const { spawn } = require("node:child_process");
const { createInterface } = require("node:readline");
const { readFile, writeFile, rename, unlink } = require("node:fs/promises");
const { randomUUID } = require("node:crypto");
const path = require("node:path");
const { parseProfile, normalizeRecording, buildMatchPlan } = require("./profiles.cjs");

function setupRuntime({ app, ipcMain, pageUrl }) {
  const filename = path.join(app.getPath("userData"), "workspace.json");
  const maximumBytes = 32_000_000;
  let active;
  let saveQueue = Promise.resolve();

  function handle(channel, call) {
    ipcMain.handle(`sypac:${channel}`, (event, data) => {
      if (event.senderFrame?.url !== pageUrl) throw new Error("Unexpected Sypac frame.");
      return call(data, event.sender);
    });
  }

  handle("load", async () => {
    try {
      const data = await readFile(filename);
      if (data.length > maximumBytes) throw new Error("The saved workspace exceeds 32 MB.");
      return JSON.parse(data);
    } catch (error) {
      if (error.code === "ENOENT") return null;
      throw error;
    }
  });

  handle("save", workspace => {
    if (!Array.isArray(workspace?.recordings) || !Array.isArray(workspace?.profiles))
      throw new Error("Invalid workspace.");
    const payload = JSON.stringify(workspace);
    if (Buffer.byteLength(payload) > maximumBytes) throw new Error("The workspace exceeds 32 MB.");
    const save = async () => {
      const temporary = `${filename}.${randomUUID()}.tmp`;
      try {
        await writeFile(temporary, payload, { mode: 0o600, flag: "wx" });
        await rename(temporary, filename);
      } finally {
        await unlink(temporary).catch(error => { if (error.code !== "ENOENT") throw error; });
      }
    };
    const result = saveQueue.then(save);
    saveQueue = result.catch(() => {});
    return result;
  });

  handle("profile", ({ text, name } = {}) => {
    if (typeof text !== "string" || text.length > 1_000_000 || typeof name !== "string" || !name || name.length > 200)
      throw new Error("Invalid profile file.");
    return parseProfile(text, name);
  });
  handle("recording", normalizeRecording);

  handle("run", (request, sender) => {
    if (active) throw new Error("Sypac already has an active operation.");
    if (!["screen", "pick", "capture", "play", "record"].includes(request?.command))
      throw new Error("Unsupported operation.");
    const input = { command: request.command, area:request.area, repeats: request.repeats, speed:request.speed };
    if (request.command === "play") {
      if (request.profile) {
        input.followMatch = request.followMatch === true;
        input.actions = buildMatchPlan(request.profile, request.recordings, input.followMatch);
      } else {
        input.recording = normalizeRecording(request.recording);
      }
    }
    const data = JSON.stringify(input);
    if (Buffer.byteLength(data) > 16_000_000) throw new Error("The recording is too large.");
    const base = app.isPackaged ? path.join(process.resourcesPath, "engine") : path.join(__dirname, "Engine", "bin", "Debug", "net10.0");
    const engine = path.join(base, process.platform === "win32" ? "SypacEngine.exe" : "SypacEngine");
    return new Promise((resolve, reject) => {
      const worker = spawn(engine, [], { windowsHide: true });
      active = worker;
      let reportedError;
      let result;
      let diagnostics = "";
      worker.stdin.on("error", () => {});
      worker.stderr.on("data", chunk => {
        diagnostics = (diagnostics + chunk).slice(-500);
      });
      const lines = createInterface({ input: worker.stdout });
      lines.on("line", line => {
        try {
          const event = JSON.parse(line);
          if (event.type === "result") result = event.value;
          else if (event.type === "error") reportedError = event.value;
          else if (!sender.isDestroyed()) sender.send("sypac:status", event);
        } catch {
          reportedError = "Invalid response from the native engine.";
          worker.stdin.end("stop\n");
        }
      });
      worker.on("error", error => { reportedError = error.message; });
      worker.on("close", code => {
        lines.close();
        active = undefined;
        if (reportedError || code !== 0 || result === undefined) {
          reject(new Error(reportedError || diagnostics || "The native engine stopped unexpectedly."));
        } else {
          resolve(result);
        }
      });
      worker.stdin.write(data + "\n");
    });
  });
  handle("control", command => {
    if (!["pause", "stop"].includes(command)) throw new Error("Unsupported control.");
    if (active?.stdin.writable) active.stdin.write(command + "\n");
  });
  app.on("before-quit", () => { if (active?.stdin.writable) active.stdin.end("stop\n"); });
}
module.exports = { setupRuntime };
