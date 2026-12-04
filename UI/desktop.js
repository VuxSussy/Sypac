"use strict";

if (window.sypac) {
  const api = window.sypac;
  let workspace = { profiles: [], recordings: [], profileId: "", source: "", area: null, speed: 1, repeats: 1, followMatch: true };
  let job;
  let jobKind;
  const session = { wins: 0, losses: 0, startedAt: 0 };

  const profile = () => workspace.profiles.find(item => item.id === workspace.profileId);
  const selected = () => {
    const [kind, id] = workspace.source.split(":");
    return (kind === "profile" ? workspace.profiles : workspace.recordings).find(item => item.id === id);
  };
  const prettyError = error => error.message
    .replace(/^Error invoking remote method '[^']+': Error: /, "").replace(/Loopline/g, "Sypac");
  function notice(text, logType = "notice") {
    get("session-label").textContent = text;
    log.unshift([new Date().toLocaleTimeString("en-GB"), logType, text]);
    if (log.length > 100) log.length = 100;
    renderLog();
  }
  async function persist(message) {
    await api.save(workspace);
    refresh();
    if (message) notice(message);
  }
  function itemOption(select, value, label) {
    const option = new Option(label, value);
    select.add(option);
  }
  function refresh() {
    const item = selected();
    const activeProfile = workspace.source.startsWith("profile:") ? item : null;
    get("current-mode").textContent = activeProfile?.mode ?? (item ? "Recording" : "—");
    get("current-map").textContent = activeProfile?.map ?? "—";
    get("run-summary").textContent = item ? item.name : "No macro selected";
    get("macro-start").disabled = !!job || !item;
    get("macro-pause").disabled = jobKind !== "play";
    get("macro-stop").disabled = !job;
    get("macro-record").disabled = !!job;
    get("wins").textContent = session.wins;
    get("losses").textContent = session.losses;
    const completed = session.wins + session.losses;
    get("match-count").textContent = completed;
    get("win-rate").textContent = completed ? `${Math.round(session.wins * 1000 / completed) / 10}%` : "—";
  }
  function area() {
    if (!workspace.area) throw new Error("Set the Roblox region in Settings first.");
    return workspace.area;
  }

  async function run(command, fields = {}) {
    if (job) throw new Error("Stop the current operation first.");
    jobKind = command;
    job = api.run({ command, ...fields });
    refresh();
    try {
      return await job;
    } finally {
      job = undefined;
      jobKind = undefined;
      refresh();
    }
  }
  async function play(test = false) {
    const item = selected();
    if (!item) throw new Error("Select a profile in Modes or a recording in Recorder.");
    const fromProfile = workspace.source.startsWith("profile:");
    const fields = fromProfile
      ? { profile: item, recordings: workspace.recordings, followMatch: !test && workspace.followMatch }
      : { recording: item.data };
    const region = area();
    if (fields.followMatch && !session.startedAt) session.startedAt = Date.now();
    const finish = await run("play", { ...fields, area: region, repeats: test ? 1 : workspace.repeats, speed: test ? 1 : workspace.speed });
    refresh();
    notice(finish);
  }
  async function record() {
    const data = await run("record", { area: area() });
    if (typeof data === "string") return notice(data);
    const normalized = await api.importRecording(data);
    const name = `Recording ${new Date().toLocaleString("en-GB",{hour12:false}).replace(/[/:,]/g,"-")}`;
    const id = crypto.randomUUID();
    workspace.recordings.push({ id, name, data: normalized });
    workspace.source = `recording:${id}`;
    await persist(`Saved ${normalized.events.length} recorded actions.`);
    openPage("recorder");
  }
  async function captureGame() {
    const result = await run("capture", { area: area() });
    if (result === "Stopped.") return notice(result);
    const pixels = Uint8Array.from(atob(result), value => value.charCodeAt(0));
    setCapture(new File([pixels], "Roblox capture.jpg", { type: "image/jpeg" }));
    notice("Captured Roblox region.");
  }
  async function selectRegion() {
    const result = await run("pick");
    if (result === "Stopped.") return notice(result);
    workspace.area = result;
    await persist(`Region set to ${result.width} × ${result.height}.`);
    openPage("settings");
  }
  async function read(file, limit) {
    if (!file || file.size > limit) throw new Error("Select a valid file within the size limit.");
    const bytes = new Uint8Array(await file.arrayBuffer());
    const encoding = bytes[0] === 255 && bytes[1] === 254 ? "utf-16le"
      : bytes[0] === 254 && bytes[1] === 255 ? "utf-16be" : "utf-8";
    return new TextDecoder(encoding).decode(bytes);
  }
  const protect = handler => async event => {
    event?.preventDefault?.();
    try { await handler(event); } catch (error) { notice(prettyError(error)); }
  };

  get("sample-shortcuts").hidden = true;
  get("desktop-controls").hidden = false;
  get("macro-start").onclick = protect(() => play());
  get("macro-pause").onclick = protect(() => api.control("pause"));
  get("macro-stop").onclick = protect(() => api.control("stop"));
  get("macro-record").onclick = protect(record);
  log.length = 0;
  renderLog();
  get("session-time").textContent = "00:00:00";
  window.setInterval(() => {
    if (!session.startedAt) return;
    const seconds = Math.floor((Date.now() - session.startedAt) / 1000);
    get("session-time").textContent = [Math.floor(seconds / 3600), Math.floor(seconds / 60) % 60, seconds % 60]
      .map(value => String(value).padStart(2, "0")).join(":");
  }, 1000);
  api.onStatus(event => {
    if (event.type === "status") notice(event.value, jobKind === "play" ? "action" : "notice");
    if (event.type === "progress") get("run-summary").textContent = `Playing ${event.value}%`;
    if (event.type === "matchResult") {
      if (!session.startedAt) session.startedAt = Date.now();
      if (event.value === "victory") session.wins++;
      if (event.value === "defeat") session.losses++;
      refresh();
      notice(event.value === "victory" ? "Victory confirmed." : "Defeat confirmed.");
    }
  });
  document.addEventListener("keydown", event => {
    if (event.repeat || event.metaKey || event.ctrlKey || event.altKey) return;
    if (["INPUT","SELECT","TEXTAREA"].includes(document.activeElement?.tagName) && event.key !== "Escape") return;
    const commands = {
      F1: () => play(), F2: () => api.control("pause"),
      F3: () => api.control("stop"), Escape: () => api.control("stop"),
      F8: record, F10: () => play(true)
    };
    if (commands[event.key]) protect(commands[event.key])(event);
  });

  desktopPage = (page, panel) => {
    if (page === "modes") {
      panel.innerHTML = '<div class="view-card"><label>Profile and map<select id="selected-profile"></select></label><output id="profile-summary"></output><div class="runtime-buttons"><button type="button" id="mode-use">Use profile</button><button type="button" id="mode-import">Import profile</button><button type="button" id="mode-actions">Actions</button></div></div>';
      const list = get("selected-profile");
      itemOption(list,"","Select an imported profile…");
      for (const item of workspace.profiles) itemOption(list,item.id,`${item.mode} · ${item.map} — ${item.name}`);
      list.value = workspace.profileId;
      function summary() {
        const item = workspace.profiles.find(row => row.id === list.value);
        get("profile-summary").textContent = item
          ? `${item.actions.filter(action => action.active).length} enabled actions · ${item.width} × ${item.height}`
          : "Import a Capys profile in Configs.";
        get("mode-use").disabled = !item;
      }
      list.onchange = summary;
      summary();
      get("mode-use").onclick = protect(async () => {
        workspace.profileId = list.value;
        workspace.source = `profile:${list.value}`;
        await persist(`Selected ${profile().map}.`);
        openPage("main");
      });
      get("mode-import").onclick = () => openPage("configs");
      get("mode-actions").onclick = protect(async () => {
        if (list.value) {
          workspace.profileId = list.value;
          await persist();
        }
        openPage("actions");
      });
      return true;
    }
    if (page === "configs") {
      panel.innerHTML = '<div class="view-card"><label>Import Capys profile<input id="profile-file" type="file" accept=".ini,.txt"></label><p class="muted">Import a Selector Format 2 file from Settings/Configs. Choose a map in Modes and review its enabled actions.</p><button type="button" id="configs-modes">Go to Modes</button></div>';
      get("configs-modes").onclick = () => openPage("modes");
      get("profile-file").onchange = protect(async event => {
        const file = event.target.files[0];
        if (!file) return;
        const imported = await api.importProfile(await read(file,1_000_000),file.name);
        imported.id = crypto.randomUUID();
        workspace.profiles.push(imported);
        workspace.profileId = imported.id;
        workspace.source = `profile:${imported.id}`;
        await persist(`Imported ${imported.map} with ${imported.actions.filter(action => action.active).length} enabled actions.`);
        openPage("actions");
      });
      return true;
    }
    if (page === "actions") {
      const item = profile();
      if (!item) {
        panel.innerHTML = '<div class="view-card"><p>Choose a profile in Modes first.</p><button type="button" id="action-modes">Go to Modes</button></div>';
        get("action-modes").onclick = () => openPage("modes");
        return true;
      }
      panel.innerHTML = '<section class="view-card"><h2 id="action-map"></h2><ol id="profile-action-list" class="profile-actions"></ol></section><form id="add-action-form"><h2>Add action</h2><div class="runtime-fields"><label>Type<select id="action-type"><option value="place">Place unit</option><option value="click">Click</option><option value="wait">Wait</option><option value="key">Key</option><option value="recording">Recording</option></select></label><label id="slot-field">Slot<input id="action-slot" type="number" value="1" min="1" max="6"></label><label id="x-field">X<input id="action-x" type="number" min="0" value="0"></label><label id="y-field">Y<input id="action-y" type="number" min="0" value="0"></label><label id="key-field">Key<input id="action-key" maxlength="16"></label><label id="recording-field">Recording<select id="action-recording"></select></label><label>Wave (0 = any)<input id="action-wave" type="number" value="0" min="0" max="999" required></label><label id="upgrade-field">Upgrade level or MAX<input id="action-upgrade" value="0" pattern="[0-9]{1,2}|[Mm][Aa][Xx]" required></label><label id="priority-field">Targeting priority<select id="action-priority"><option value="first">First</option><option value="last">Last</option><option value="strongest">Strongest</option><option value="weakest">Weakest</option><option value="closest">Closest</option><option value="farthest">Farthest</option><option value="flying">Flying</option><option value="soaring">Soaring</option></select></label><label id="ability-field"><input id="action-ability" type="checkbox"> Auto Ability</label><label>Wait after action (ms)<input id="action-wait" type="number" value="0" min="0" max="900000"></label><label><input id="action-before-start" type="checkbox"> Before Start</label><label><input id="action-first-run" type="checkbox"> First Run only</label></div><button type="submit">Add to profile</button></form>';
      get("action-map").textContent = `${item.map} · ${item.mode}`;
      const list = get("profile-action-list");
      if (!item.actions.length) {
        const row = document.createElement("li");
        row.textContent = "This profile has no actions.";
        list.append(row);
      }
      for (const action of item.actions) {
        const row = document.createElement("li");
        const coordinates = action.type === "place" || action.type === "click" ? ` (${action.x}, ${action.y})` : "";
        row.textContent = `${action.name} · ${action.type}${coordinates}${action.active ? "" : " · Disabled"}`;
        if (action.wave) row.append(` · Wave ${action.wave}`);
        if (action.upgrade) row.append(` · Upgrade ${action.upgrade}`);
        if (action.priority && action.priority !== "first") row.append(` · ${action.priority}`);
        if (action.autoAbility) row.append(" · Auto Ability");
        if (action.beforeStart) row.append(" · Before Start");
        if (action.firstRun) row.append(" · First Run");
        if (action.unsupported?.length) row.append(` · Requires ${action.unsupported.join(", ")}`);
        list.append(row);
      }
      get("action-x").max = item.width - 1;
      get("action-y").max = item.height - 1;
      itemOption(get("action-recording"),"","Select a recording…");
      for (const row of workspace.recordings) itemOption(get("action-recording"),row.name,row.name);
      function actionFields() {
        const type = get("action-type").value;
        get("slot-field").hidden = type !== "place";
        get("upgrade-field").hidden = get("priority-field").hidden = get("ability-field").hidden = type !== "place";
        get("action-upgrade").disabled = type !== "place";
        get("x-field").hidden = get("y-field").hidden = !["place","click"].includes(type);
        get("key-field").hidden = type !== "key";
        get("recording-field").hidden = type !== "recording";
      }
      get("action-type").onchange = actionFields;
      actionFields();
      get("add-action-form").onsubmit = protect(async () => {
        if (job) throw new Error("Stop the current operation first.");
        if (item.actions.length >= 90) throw new Error("A profile supports up to 90 actions.");
        const type = get("action-type").value;
        const key = get("action-key").value.trim();
        const recording = get("action-recording").value;
        if (type === "key" && !key || type === "recording" && !recording) throw new Error("Complete the action fields.");
        const wave = Number(get("action-wave").value);
        const upgradeText = get("action-upgrade").value.toUpperCase();
        const upgrade = type === "place" ? (upgradeText === "MAX" ? "MAX" : Number(upgradeText)) : 0;
        const priority = type === "place" ? get("action-priority").value : "first";
        const autoAbility = type === "place" && get("action-ability").checked;
        const beforeStart = get("action-before-start").checked;
        if (beforeStart && (wave || upgrade || priority !== "first" || autoAbility))
          throw new Error("Before Start cannot wait for a wave or change unit settings.");
        item.actions.push({ name: `Action ${item.actions.length + 1}`, type, active: true, unsupported: [],
          slot:Number(get("action-slot").value), x:Number(get("action-x").value), y:Number(get("action-y").value),
          wait:Number(get("action-wait").value), key, recording, button:"left", wave, upgrade, priority, autoAbility, beforeStart,
          firstRun: get("action-first-run").checked });
        await persist(`Added action to ${item.map}.`);
        openPage("actions");
      });
      return true;
    }
    if (page === "recorder") {
      panel.innerHTML = '<div class="view-card"><label>Import a recording<input id="recording-file" type="file" accept=".txt,.json"></label><label>Saved recording<select id="recording-choice"></select></label><output id="recorder-summary"></output><div class="runtime-buttons"><button type="button" id="begin-recording">Record · F8</button><button type="button" id="use-recording">Select for Start</button><button type="button" id="test-recording">Play once · F10</button></div></div>';
      const list = get("recording-choice");
      itemOption(list,"","Select a recording…");
      for (const row of workspace.recordings) itemOption(list,row.id,row.name);
      if (workspace.source.startsWith("recording:")) list.value = workspace.source.slice(10);
      function describe() {
        const row = workspace.recordings.find(item => item.id === list.value);
        get("recorder-summary").textContent = row ? `${row.data.events.length} events · ${(row.data.duration / 1000).toFixed(2)} s` : "Record a session or import a Capys recording.";
        get("use-recording").disabled = get("test-recording").disabled = !row;
      }
      list.onchange = describe;
      describe();
      get("recording-file").onchange = protect(async event => {
        const file = event.target.files[0];
        if (!file) return;
        const data = await api.importRecording(JSON.parse(await read(file,8_000_000)));
        const id = crypto.randomUUID();
        workspace.recordings.push({ id, name: file.name, data });
        workspace.source = `recording:${id}`;
        await persist(`Imported ${data.events.length} events.`);
        openPage("recorder");
      });
      get("begin-recording").onclick = protect(record);
      const select = async () => {
        workspace.source = `recording:${list.value}`;
        await persist();
      };
      get("use-recording").onclick = protect(async () => { await select(); openPage("main"); });
      get("test-recording").onclick = protect(async () => { await select(); await play(true); });
      return true;
    }
    if (page === "settings") {
      panel.innerHTML = '<form id="runtime-settings"><h2>Roblox region</h2><div class="runtime-fields"><label>X<input id="region-x" type="number" required></label><label>Y<input id="region-y" type="number" required></label><label>Width<input id="region-width" type="number" min="8" max="8192" required></label><label>Height<input id="region-height" type="number" min="8" max="8192" required></label><label>Repeats<input id="repeat-setting" type="number" min="1" max="20" required></label><label>Speed<input id="speed-setting" type="number" min="0.25" max="4" step="0.25" required></label></div><label><input id="follow-match" type="checkbox"> Track results and replay profile matches</label><div class="runtime-buttons"><button type="submit">Save settings</button><button type="button" id="pick-region">Pick two corners</button></div><p class="muted">Place Roblox on your primary display. Pick its top-left and bottom-right corners before running. Match detection uses the full game client. On Mac, allow Input Monitoring, Accessibility and Screen Recording when prompted.</p></form>';
      for (const [key, fallback] of Object.entries({x:0,y:0,width:800,height:600})) get(`region-${key}`).value = workspace.area?.[key] ?? fallback;
      get("repeat-setting").value = workspace.repeats;
      get("speed-setting").value = workspace.speed;
      get("follow-match").checked = workspace.followMatch;
      get("runtime-settings").onsubmit = protect(async () => {
        workspace.area = Object.fromEntries(["x","y","width","height"].map(key => [key,Number(get(`region-${key}`).value)]));
        workspace.repeats = Number(get("repeat-setting").value);
        workspace.speed = Number(get("speed-setting").value);
        workspace.followMatch = get("follow-match").checked;
        await persist("Settings saved.");
      });
      get("pick-region").onclick = protect(selectRegion);
      return true;
    }
    if (page === "detection") {
      panel.innerHTML = '<div class="view-card"><label>Show a local capture in Main<input id="capture-file" type="file" accept="image/png,image/jpeg,image/webp"></label><div class="runtime-buttons"><button type="button" id="live-capture">Capture Roblox region</button><button type="button" id="reset-capture">Clear capture</button></div><p class="muted">The capture is a still image. Screen Recording permission is required on Mac.</p></div>';
      get("capture-file").onchange = event => { const file = event.target.files[0]; if (file) setCapture(file); };
      get("live-capture").onclick = protect(captureGame);
      get("reset-capture").disabled = !captureUrl;
      get("reset-capture").onclick = () => setCapture();
      return true;
    }
    if (page === "guide") {
      panel.innerHTML = '<div class="view-card"><p>Set the Roblox region in Settings. For a recording, open Recorder, start capture and switch to Roblox during the countdown. Esc stops and saves.</p><p>For a profile, import it in Configs, choose its map in Modes and open that map in Roblox. Review Actions before starting.</p><p>Start with F1 in Sypac, switch to Roblox in three seconds, press F2 in Roblox to pause and Esc to stop.</p></div>';
      return true;
    }
    return false;
  };

  refresh();
  api.load().then(data => {
    if (data) workspace = { ...workspace, ...data };
    refresh();
    notice("Ready. Set the Roblox region in Settings.");
  }).catch(error => notice(prettyError(error)));
}
