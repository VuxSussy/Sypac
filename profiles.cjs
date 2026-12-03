"use strict";

const maxDuration = 15 * 60 * 1000;
const available = value => /^(?:on|true|yes|1)$/i.test(value ?? "");
const integer = (value, label, min, max) => {
  if (!/^[-+]?\d+$/.test(String(value ?? ""))) throw new Error(`${label} must be an integer.`);
  const number = Number(value);
  if (!Number.isSafeInteger(number) || number < min || number > max) throw new Error(`${label} must be between ${min} and ${max}.`);
  return number;
};

function parseProfile(text, filename) {
  const sections = new Map();
  let current;
  for (const row of text.replace(/^\uFEFF/, "").split(/\r?\n/)) {
    const line = row.trim();
    if (!line || /^[;#]/.test(line)) continue;
    const section = line.match(/^\[([^\]]+)\]$/);
    if (section) {
      const name = section[1].toLowerCase();
      if (sections.has(name)) throw new Error(`Duplicate section ${section[1]}.`);
      current = new Map();
      sections.set(name, current);
    } else {
      const divider = line.indexOf("=");
      if (current && divider > 0) current.set(line.slice(0, divider).trim().toLowerCase(), line.slice(divider + 1).trim());
    }
  }

  const selector = sections.get("selector");
  const settings = sections.get("settings");
  const map = sections.get("map");
  if (selector?.get("format") !== "2" || !settings?.get("map") || !settings.get("mode"))
    throw new Error("Expected a Capys profile with Selector Format=2 and Settings.");
  const count = integer(selector.get("count"), "Action count", 0, 90);
  if (!map && count) throw new Error("Profiles with actions must declare the map dimensions.");
  const width = integer(map ? map.get("width") : 800, "Map width", 8, 8192);
  const height = integer(map ? map.get("height") : 600, "Map height", 8, 8192);
  if (width * height > 16_000_000) throw new Error("Map area is too large.");
  const actions = [];
  for (let id = 1; id <= count; id++) {
    const row = sections.get(`index ${id}`);
    if (!row) throw new Error(`Profile is missing Index ${id}.`);
    const name = row.get("indexname") || `Action ${id}`;
    const active = available(row.get("enabled")) && available(row.get("configured"));
    // Keep disabled actions visible without executing or interpreting their defaults.
    if (!active) {
      actions.push({ name, type: "place", active: false, slot: 1, x: 0, y: 0, wait: 0, unsupported: [] });
      continue;
    }
    const recording = row.get("recording") || "";
    const sourceSlot = (row.get("slot") || "").toLowerCase();
    const clickButton = ["7", "leftclick"].includes(sourceSlot) ? "left" :
      ["8", "rightclick"].includes(sourceSlot) ? "right" : null;
    const type = recording ? "recording" : (row.get("type") || (clickButton ? "click" : "place")).toLowerCase();
    const unsupported = [];
    if ((row.get("wave") || "0") !== "0") unsupported.push("wave detection");
    if ((row.get("upgrade") || "0") !== "0") unsupported.push("automatic upgrades");
    if ((row.get("priority") || "first").toLowerCase() !== "first") unsupported.push("unit targeting priority");
    for (const option of ["autoability","autoupgrade","sellunit","beforestart","firstrun","explosionability","mahoragascale","meguminunit","megumiunit"]) {
      if (available(row.get(option))) unsupported.push(option);
    }
    if (!["place","wait","click","key","recording"].includes(type)) unsupported.push(`action type ${type}`);
    const slot = type === "place" ? integer(sourceSlot, `${name} slot`, 1, 6) : 1;
    const usesCoordinates = type === "place" || type === "click";
    actions.push({
      name, active, type, slot, unsupported,
      x: usesCoordinates ? integer(row.get("x") || 0, `${name} X`, 0, width - 1) : 0,
      y: usesCoordinates ? integer(row.get("y") || 0, `${name} Y`, 0, height - 1) : 0,
      waitBefore: integer(row.get("wait") || row.get("ms") || 0, `${name} delay`, 0, maxDuration),
      recording,
      button: (row.get("button") || clickButton || "left").toLowerCase(), key: row.get("key") || ""
    });
  }
  return { name: filename.replace(/\.[^.]+$/, ""), width, height, mode: settings.get("mode"),
    map: settings.get("map"), difficulty: settings.get("difficulty") || "", actions };
}

const keyLabels = new Map([["space","Space"],["return","Enter"],["enter","Enter"],
  ["up","Up"],["down","Down"],["left","Left"],["right","Right"],["shift","ShiftLeft"],
  ["ctrl","ControlLeft"],["control","ControlLeft"],["alt","AltLeft"],["tab","Tab"]]);

function normalizeRecording(recording) {
  if (recording?.version !== 1 || !Array.isArray(recording.events) || !recording.events.length || recording.events.length > 60_000)
    throw new Error("Expected a nonempty version 1 recording.");
  const width = integer(recording.width, "Recording width", 8, 8192);
  const height = integer(recording.height, "Recording height", 8, 8192);
  const duration = integer(recording.duration, "Recording duration", 0, maxDuration);
  let previous = 0;
  const events = recording.events.map(step => {
    const at = integer(step?.at, "Event time", previous, duration);
    previous = at;
    const action = step.action;
    if (action === "keyDown" || action === "keyUp") {
      const key = String(step.key || "");
      if (!/^[a-z0-9]{1,32}$/i.test(key) || /^escape$/i.test(key)) throw new Error("Invalid recording key.");
      return { at, action, key };
    }
    if (!["mouseMove","mouseDown","mouseUp","wheel"].includes(action)) throw new Error(`Unsupported recording action ${action}.`);
    const result = { at, action, x: integer(step.x, "Pointer X", 0, width - 1), y: integer(step.y, "Pointer Y", 0, height - 1) };
    if (action === "mouseDown" || action === "mouseUp") {
      result.button = String(step.button).toLowerCase();
      if (!["left","right","middle"].includes(result.button)) throw new Error("This recording uses an unsupported mouse button.");
    }
    if (action === "wheel") {
      if (step.axis && step.axis !== "vertical") throw new Error("Horizontal scrolling is unsupported.");
      const delta = Number(step.delta);
      result.delta = integer(step.axis || Math.abs(delta) >= 120 ? delta / 120 : delta, "Wheel steps", -20, 20);
      if (!result.delta) throw new Error("Wheel delta cannot be zero.");
    }
    return result;
  });
  return { version: 1, width, height, duration, events };
}

function buildProfileRecording(profile, recordings) {
  const active = profile.actions.filter(action => action.active);
  if (!active.length) throw new Error("This profile has no enabled actions. Add one in Actions.");
  const { width, height } = profile;
  let at = 0;
  const events = [];
  const push = (action, data) => events.push({ at, action, ...data });
  const mark = (value) => {
    at += value;
    if (at > maxDuration) throw new Error("The selected sequence is longer than 15 minutes.");
  };
  const click = (action) => {
    const button = action.button || "left";
    if (!["left","right","middle"].includes(button)) throw new Error(`${action.name}: unsupported mouse button.`);
    const coords = { x: integer(action.x, "Action X", 0, width - 1), y: integer(action.y, "Action Y", 0, height - 1), button };
    push("mouseDown", coords);
    mark(60);
    push("mouseUp", coords);
  };
  const tap = (raw) => {
    const input = String(raw || "").trim();
    const key = keyLabels.get(input.toLowerCase()) || (input.length === 1 ? input.toUpperCase() : input);
    if (!/^(?:[A-Z0-9]|F(?:[1-9]|1[0-2])|sc[0-9a-f]{3}|Space|Enter|Tab|Up|Down|Left|Right|ShiftLeft|ControlLeft|AltLeft)$/i.test(key))
      throw new Error(`Unsupported key ${input}.`);
    push("keyDown", { key });
    mark(65);
    push("keyUp", { key });
  };
  for (const action of active) {
    if (action.unsupported?.length) throw new Error(`${action.name}: ${action.unsupported.join(", ")} requires the original automation logic.`);
    mark(integer(action.waitBefore ?? 0, "Delay", 0, maxDuration));
    if (action.type === "place") {
      tap(integer(action.slot, "Unit slot", 1, 6));
      mark(200);
      click(action);
      mark(350);
    } else if (action.type === "click") {
      click(action);
      mark(150);
    } else if (action.type === "key") {
      tap(action.key);
      mark(100);
    } else if (action.type === "recording") {
      const name = String(action.recording).split(/[\\/]/).pop().replace(/\.[^.]+$/, "").toLowerCase();
      const item = recordings.find(row => row.name.replace(/\.[^.]+$/, "").toLowerCase() === name);
      if (!name || !item) throw new Error(`${action.name}: import the recording ${action.recording} in Recorder first.`);
      const recording = normalizeRecording(item.data);
      if (recording.duration + at > maxDuration || events.length + recording.events.length > 60_000) throw new Error("The selected sequence is too long.");
      const held = new Map();
      for (const source of recording.events) {
        const step = { ...source, at: at + source.at };
        if (step.x !== undefined) {
          step.x = Math.floor(step.x * width / recording.width);
          step.y = Math.floor(step.y * height / recording.height);
        }
        events.push(step);
        const identity = step.key || step.button;
        if (step.action === "keyDown" || step.action === "mouseDown") held.set(identity, step);
        if (step.action === "keyUp" || step.action === "mouseUp") held.delete(identity);
      }
      mark(recording.duration);
      for (const step of held.values()) events.push({ ...step, at, action: step.key ? "keyUp" : "mouseUp" });
    } else if (action.type !== "wait") {
      throw new Error(`Unsupported action ${action.type}.`);
    }
    mark(integer(action.wait ?? 0, "Delay", 0, maxDuration));
  }
  return normalizeRecording({ version: 1, width, height, duration: at, events });
}
module.exports = { parseProfile, normalizeRecording, buildProfileRecording };
