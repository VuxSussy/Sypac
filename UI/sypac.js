"use strict";

const get = id => document.getElementById(id);
const rewards = [
  ["Gems", "gems"], ["Stat Cube", "stat-cube"], ["Perfect Stat Cube", "perfect-stat-cube"],
  ["Star Remnant", "star-remnant"], ["Cursed Token", "cursed-token"], ["Snow Reaper", "snow-reaper"],
  ["Summer Pearls", "summer-pearls"], ["Enel Portal", "enel-portal"],
  ["Scarlet Ore", "scarlet-ore"], ["Dawn Coins", "dawn-coins"]
];
const log = [
  ["23:39:25", "notice", "Config Complete"],
  ["23:39:24", "action", "Action 11 [DARKMAGE/DPS MAX] Unit Placement Limit Reached (Unique Unit). Moving to Next Action"],
  ["23:39:12", "action", "Action 11 [DARKMAGE/DPS MAX] Placing Unit 2"],
  ["23:39:12", "action", "Action 10 Placement Not Confirmed. Continuing Config"]
];

function renderLog() {
  const query = get("search-log").value.trim().toLowerCase();
  const kind = get("filter-log").value;
  const rows = log.filter(([time, type, message]) =>
    (!kind || kind === type) && (time + " " + message).toLowerCase().includes(query)
  ).map(([time, , message]) => {
    const row = document.createElement("li");
    const clock = document.createElement("time");
    clock.textContent = time;
    const text = document.createElement("span");
    text.textContent = message;
    row.append(clock, text);
    return row;
  });
  get("session-log").replaceChildren(...rows);
  if (!rows.length) {
    const empty = document.createElement("li");
    empty.textContent = "No entries";
    get("session-log").append(empty);
  }
}
get("search-log").addEventListener("input", renderLog);
get("filter-log").addEventListener("change", renderLog);
get("clear-log").addEventListener("click", () => { log.length = 0; renderLog(); });
renderLog();

const hiddenRewards = new Set();
const picker = get("item-tracking-dialog");
function renderRewards() {
  const rows = rewards.filter(([name]) => !hiddenRewards.has(name)).map(([name, icon]) => {
    const card = document.createElement("div");
    card.className = "tracked-item-card";
    const iconBox = document.createElement("span");
    iconBox.className = "tracked-item-icon";
    const img = document.createElement("img");
    img.src = `ItemIcons/${icon}.svg`;
    img.alt = "";
    iconBox.append(img);
    const label = document.createElement("dt");
    label.textContent = name;
    const count = document.createElement("dd");
    count.textContent = "0";
    card.append(iconBox, label, count);
    return card;
  });
  get("tracked-items").replaceChildren(...rows);
}
get("edit-items").addEventListener("click", () => {
  get("tracking-choices").replaceChildren(...rewards.map(([name]) => {
    const row = document.createElement("label");
    row.className = "tracking-choice";
    const choice = document.createElement("input");
    choice.type = "checkbox";
    choice.value = name;
    choice.checked = !hiddenRewards.has(name);
    row.append(choice, name);
    return row;
  }));
  picker.showModal();
});
get("cancel-items").addEventListener("click", () => picker.close());
get("save-items").addEventListener("click", () => {
  hiddenRewards.clear();
  for (const choice of get("tracking-choices").querySelectorAll("input:not(:checked)")) hiddenRewards.add(choice.value);
  renderRewards();
  picker.close();
});
renderRewards();

const content = get("other-content");
const pages = {
  modes: '<form id="mode-form"><label>Gamemode<input id="mode-input" required maxlength="45"></label><label>Map<input id="map-input" required maxlength="60"></label><button type="submit">Apply to preview</button></form>',
  actions: '<div class="view-card"><p>Open Main → Process Log and choose Actions to review the steps shown in the sample session.</p><button type="button" id="view-actions">View action log</button></div>',
  recorder: '<div class="view-card"><label>Open a recording<input id="local-recording" type="file" accept=".json,.txt"></label><output id="file-details" aria-live="polite"></output></div>',
  configs: '<div class="view-card"><label>Inspect a local configuration<input id="local-config" type="file" accept=".ini,.txt,.json"></label><output id="file-details" aria-live="polite"></output></div>',
  detection: '<div class="view-card"><label>Show a local capture in Main<input id="capture-file" type="file" accept="image/png,image/jpeg,image/webp"></label><button type="button" id="reset-capture">Clear capture</button></div>',
  themes: '<div class="view-card"><label>Preview theme<select id="theme-picker"><option value="">Charcoal</option><option value="rose">Rose</option><option value="slate">Slate</option></select></label></div>',
  guide: '<div class="view-card"><p>Use Detection to add a local capture to Main. In Item Tracking you can choose which reward cards to display.</p></div>',
  settings: '<div class="view-card"><p>Playback shortcuts shown in Main are part of the recovered layout. This local viewer handles images, recording metadata and the sample log.</p></div>'
};
let captureUrl;
const captureEmpty = get("capture-empty");
function setCapture(file) {
  const preview = get("game-preview");
  if (captureUrl) URL.revokeObjectURL(captureUrl);
  captureUrl = file ? URL.createObjectURL(file) : undefined;
  preview.replaceChildren();
  if (captureUrl) {
    const img = document.createElement("img");
    img.alt = "Game capture";
    img.src = captureUrl;
    preview.append(img);
  } else {
    preview.append(captureEmpty);
  }
  get("capture-label").textContent = file?.name ?? "";
  openPage("main");
}
function showFileDetails(input, config) {
  input.addEventListener("change", async () => {
    const file = input.files[0];
    const output = get("file-details");
    if (!file) return;
    try {
      if (file.size > 8_000_000) throw new Error("File is larger than 8 MB");
      const bytes = new Uint8Array(await file.arrayBuffer());
      const encoding = bytes[0] === 0xff && bytes[1] === 0xfe ? "utf-16le"
        : bytes[0] === 0xfe && bytes[1] === 0xff ? "utf-16be" : "utf-8";
      const data = new TextDecoder(encoding).decode(bytes);
      if (config) {
        const sections = [...data.matchAll(/^\[([^\]\r\n]+)\]/gm)].map(match => match[1]);
        const names = sections.length ? sections : Object.keys(JSON.parse(data));
        output.textContent = `${file.name} · ${names.slice(0, 10).join(", ")}`;
      } else {
        const recording = JSON.parse(data);
        if (recording.version !== 1 || !Array.isArray(recording.events)) throw new Error("Expected a version 1 recording");
        output.textContent = `${file.name} · ${recording.events.length} events · ${recording.width} × ${recording.height}`;
      }
    } catch (error) {
      output.textContent = error instanceof Error ? error.message : "Unable to read the file";
    }
  });
}
const navigation = document.querySelectorAll("[data-page]");
let desktopPage;
function openPage(page) {
  for (const button of navigation) {
    const selected = button.dataset.page === page;
    button.classList.toggle("active", selected);
    if (selected) button.setAttribute("aria-current", "page"); else button.removeAttribute("aria-current");
  }
  const main = page === "main";
  get("main-screen").hidden = !main;
  get("other-screen").hidden = main;
  if (main) return;
  get("other-title").textContent = document.querySelector(`[data-page="${page}"] span`).textContent;
  if (desktopPage?.(page, content)) return;
  content.innerHTML = pages[page];
  if (page === "modes") {
    get("mode-input").value = get("current-mode").textContent;
    get("map-input").value = get("current-map").textContent;
    get("mode-form").addEventListener("submit", event => {
      event.preventDefault();
      get("current-mode").textContent = get("mode-input").value.trim();
      get("current-map").textContent = get("map-input").value.trim();
      openPage("main");
    });
  }
  if (page === "actions") get("view-actions").onclick = () => {
    get("filter-log").value = "action";
    renderLog();
    openPage("main");
  };
  if (page === "recorder") showFileDetails(get("local-recording"), false);
  if (page === "configs") showFileDetails(get("local-config"), true);
  if (page === "detection") {
    get("capture-file").onchange = event => { if (event.target.files[0]) setCapture(event.target.files[0]); };
    get("reset-capture").disabled = !captureUrl;
    get("reset-capture").onclick = () => setCapture();
  }
  if (page === "themes") {
    get("theme-picker").value = document.body.dataset.previewTheme || "";
    get("theme-picker").onchange = event => document.body.dataset.previewTheme = event.target.value;
  }
}
for (const button of navigation) button.addEventListener("click", () => openPage(button.dataset.page));
get("back-main").addEventListener("click", () => openPage("main"));
