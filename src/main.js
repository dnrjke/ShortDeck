const KEY = "shortdeck-v2";
const MIN_WIDTH = 220;
const PAD = 48;
const folderSvg = '<svg class="mark" viewBox="0 0 16 13" width="15" height="12" aria-hidden="true"><path fill="currentColor" d="M1 3.1c0-.6.5-1.1 1.1-1.1h3.2L6.6 3.4h7.3c.6 0 1.1.5 1.1 1.1v6.3c0 .6-.5 1.1-1.1 1.1H2.1c-.6 0-1.1-.5-1.1-1.1V3.1z"/></svg>';

const appMode = new URLSearchParams(location.search).has("app");
const embedded = !!(window.chrome && window.chrome.webview);
const widget = document.getElementById("widget");
const menu = document.getElementById("menu");
const measure = document.getElementById("measure");

if (appMode) document.body.classList.add("app");
if (embedded) {
  document.documentElement.classList.add("embedded");
  document.body.classList.add("embedded");
}

function uid() {
  return Math.random().toString(36).slice(2, 9);
}

const STRINGS = {
  en: {
    edit: "Edit Widget",
    done: "Done Editing",
    theme: "Dark Theme",
    opacity: "Opacity",
    backgroundOnly: "Background Only",
    language: "Language",
    english: "English",
    korean: "한국어",
    rename: "Rename",
    delete: "Delete",
    addSection: "Add Row",
    addFile: "Add File",
    addFolder: "Add Folder",
    startup: "Start with Windows",
    close: "Close Window",
    newRow: "New Row",
    newItem: "New Item"
  },
  ko: {
    edit: "위젯 편집",
    done: "편집 완료",
    theme: "어두운 테마",
    opacity: "투명도",
    backgroundOnly: "배경만",
    language: "언어",
    english: "English",
    korean: "한국어",
    rename: "이름 바꾸기",
    delete: "삭제",
    addSection: "행 추가",
    addFile: "파일 추가",
    addFolder: "폴더 추가",
    startup: "시작 프로그램",
    close: "창 닫기",
    newRow: "새 행",
    newItem: "새 항목"
  }
};

function defaults() {
  return {
    dark: false,
    opacity: 1,
    backgroundOnly: false,
    lang: "en",
    coord: "physical",
    x: null,
    y: null,
    sections: [{ id: uid(), name: "Tasks", items: [] }]
  };
}

function normalize(saved) {
  saved.sections.forEach((section) => {
    if (!Array.isArray(section.items)) section.items = [];
  });
  if (!saved.sections.length) saved.sections = defaults().sections;
  return saved;
}

function toPhysical(saved) {
  if (saved.coord === "physical") return saved;
  const dpr = window.devicePixelRatio || 1;
  if (Number.isFinite(saved.x)) saved.x *= dpr;
  if (Number.isFinite(saved.y)) saved.y *= dpr;
  saved.coord = "physical";
  saved.needsSave = true;
  return saved;
}

function load() {
  try {
    const saved = JSON.parse(localStorage.getItem(KEY) || "null");
    if (saved && Array.isArray(saved.sections)) return toPhysical(normalize(saved));
    const old = JSON.parse(localStorage.getItem("shortdeck-v1") || "null");
    if (old && Array.isArray(old.sections)) {
      const dpr = window.devicePixelRatio || 1;
      if (Number.isFinite(old.x)) old.x = old.x / dpr;
      if (Number.isFinite(old.y)) old.y = old.y / dpr;
      return toPhysical(normalize(old));
    }
  } catch (error) {
    /* 저장된 목록이 깨져 있으면 처음 목록을 쓴다 */
  }
  return defaults();
}

const stored = load();
const state = {
  dark: !!stored.dark,
  opacity: clampOpacity(stored.opacity),
  backgroundOnly: stored.backgroundOnly === true,
  lang: stored.lang === "ko" ? "ko" : "en",
  x: Number.isFinite(stored.x) ? stored.x : null,
  y: Number.isFinite(stored.y) ? stored.y : null,
  sections: stored.sections,
  startup: false,
  editing: false,
  rename: null,
  menu: null,
  work: null,
  committing: false
};

let pointer = null;
let gesture = null;
let openedAt = 0;
let shellGeneration = 0;
let fitFrame = 0;

function clampOpacity(value) {
  const number = Number(value);
  if (!Number.isFinite(number)) return 1;
  return Math.max(0.25, Math.min(1, number));
}

function t(key) {
  const pack = STRINGS[state.lang] || STRINGS.en;
  return pack[key] || STRINGS.en[key] || key;
}

function save() {
  localStorage.setItem(KEY, JSON.stringify({
    dark: state.dark,
    opacity: state.opacity,
    backgroundOnly: state.backgroundOnly,
    lang: state.lang,
    coord: "physical",
    x: state.x,
    y: state.y,
    sections: state.sections
  }));
}

const hostPending = new Map();

function hostCall(op, body) {
  const id = uid();
  return new Promise((resolve) => {
    const timer = setTimeout(() => {
      hostPending.delete(id);
      resolve({ ok: false, error: "timeout" });
    }, 120000);
    hostPending.set(id, (message) => {
      clearTimeout(timer);
      resolve(message);
    });
    window.chrome.webview.postMessage(Object.assign({ op, id }, body || {}));
  });
}

async function post(url, body) {
  if (embedded && (url === "/api/pick" || url === "/api/open")) {
    return hostCall(url === "/api/pick" ? "pick" : "open", body);
  }
  try {
    const response = await fetch(url, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(body || {})
    });
    return await response.json();
  } catch (error) {
    return { ok: false };
  }
}

function esc(value) {
  return String(value).replace(/[&<>"']/g, (char) => ({
    "&": "&amp;",
    "<": "&lt;",
    ">": "&gt;",
    '"': "&quot;",
    "'": "&#39;"
  }[char]));
}

function findSection(id) {
  return state.sections.find((section) => section.id === id);
}

function applyTheme() {
  widget.classList.toggle("dark", state.dark);
  document.body.classList.toggle("dark-page", state.dark);
  document.documentElement.lang = state.lang === "ko" ? "ko" : "en";
  document.documentElement.style.colorScheme = state.dark ? "dark" : "light";
}

function applyOpacity(value) {
  if (value !== undefined) state.opacity = clampOpacity(value);
  widget.classList.toggle("bg-only", state.backgroundOnly);
  widget.style.setProperty("--card-alpha", String(state.opacity));
  const fade = state.backgroundOnly ? "1" : String(state.opacity);
  widget.style.opacity = fade;
  menu.style.opacity = state.backgroundOnly ? "1" : String(state.opacity);
}

function renderWidget() {
  applyTheme();
  applyOpacity();
  widget.classList.toggle("editing", state.editing);
  widget.innerHTML = '<div class="insert" id="insert"></div>' + sectionsHtml();
  fit();
  bindRenameInput();
}

function sectionsHtml() {
  return state.sections.map((section) => {
    const headerName = nameHtml(section.name, state.rename && state.rename.sectionId === section.id && !state.rename.itemId);
    const items = section.items.map((item) => {
      const renaming = state.rename && state.rename.itemId === item.id;
      const icon = item.kind === "folder" ? folderSvg : "";
      return '<button type="button" draggable="false" class="row" data-item-id="' + item.id + '" data-section-id="' + section.id + '">' + nameHtml(item.name, renaming) + icon + "</button>";
    }).join("");
    return '<section class="group" data-section="' + section.id + '"><button type="button" draggable="false" class="section-label" data-section-id="' + section.id + '">' + headerName + '<i class="rule"></i></button>' + items + "</section>";
  }).join("");
}

function nameHtml(name, renaming) {
  if (renaming) {
    return '<input id="rename-input" class="name-input" spellcheck="false" autocomplete="off" value="' + esc(name) + '">';
  }
  return '<span class="name">' + esc(name) + "</span>";
}

function fit() {
  widget.style.width = "max-content";
  let content = 0;
  widget.querySelectorAll(".section-label").forEach((row) => {
    const name = row.querySelector(".name, .name-input");
    if (!name) return;
    content = Math.max(content, name.getBoundingClientRect().width + 28);
  });
  widget.querySelectorAll(".row").forEach((row) => {
    const name = row.querySelector(".name, .name-input");
    if (!name) return;
    const icon = row.querySelector(".mark") ? 23 : 0;
    content = Math.max(content, name.getBoundingClientRect().width + 16 + icon);
  });
  const width = Math.max(MIN_WIDTH, Math.ceil(content + 26));
  widget.style.width = (Number.isFinite(width) ? width : MIN_WIDTH) + "px";
}

function sizeInput(input) {
  const style = getComputedStyle(input);
  measure.style.fontSize = style.fontSize;
  measure.style.fontWeight = style.fontWeight;
  measure.textContent = input.value || " ";
  input.style.width = Math.ceil(measure.getBoundingClientRect().width) + 2 + "px";
}

function bindRenameInput() {
  const input = document.getElementById("rename-input");
  if (!input) return;
  sizeInput(input);
  fit();
  input.focus();
  input.select();
  input.addEventListener("input", () => {
    sizeInput(input);
    fit();
  });
  input.addEventListener("keydown", (event) => {
    if (event.isComposing || event.keyCode === 229) return;
    if (event.key === "Enter") {
      event.preventDefault();
      commitRename(false);
    } else if (event.key === "Escape") {
      event.preventDefault();
      commitRename(true);
    }
  });
  input.addEventListener("blur", () => {
    if (!state.committing) commitRename(false);
  });
}

function startRename(target) {
  if (!target || !target.sectionId) return;
  state.editing = true;
  state.rename = { sectionId: target.sectionId, itemId: target.itemId || null };
  renderWidget();
}

function commitRename(cancel) {
  if (state.committing || !state.rename) return;
  state.committing = true;
  const input = document.getElementById("rename-input");
  const rename = state.rename;
  state.rename = null;
  if (!cancel && input) {
    const value = input.value.replace(/[\r\n]/g, "").trim();
    const section = findSection(rename.sectionId);
    if (section && value) {
      if (rename.itemId) {
        const item = section.items.find((entry) => entry.id === rename.itemId);
        if (item) item.name = value;
      } else {
        section.name = value;
      }
      save();
    }
  }
  renderWidget();
  state.committing = false;
}

function addSection() {
  const section = { id: uid(), name: t("newRow"), items: [] };
  state.sections.push(section);
  state.editing = true;
  state.rename = { sectionId: section.id, itemId: null };
  save();
  renderWidget();
}

function pickedEntries(picked) {
  const source = Array.isArray(picked.paths) && picked.paths.length ? picked.paths : [picked];
  return source
    .map((entry) => {
      if (!entry) return null;
      if (typeof entry === "string") return { path: entry, name: "" };
      return { path: entry.path, name: entry.name || "" };
    })
    .filter((entry) => entry && entry.path);
}

function insertionIndex(section, target) {
  if (!target || target.sectionId !== section.id) return section.items.length;
  if (!target.itemId) return 0;
  const index = section.items.findIndex((item) => item.id === target.itemId);
  return index < 0 ? section.items.length : index;
}

async function addItem(kind, target) {
  const picked = await post("/api/pick", { kind });
  if (!picked || !picked.ok || picked.cancelled) return;
  const entries = pickedEntries(picked);
  if (!entries.length) return;
  let section = target && target.sectionId ? findSection(target.sectionId) : null;
  if (!section) section = state.sections[state.sections.length - 1];
  if (!section) {
    section = { id: uid(), name: t("newRow"), items: [] };
    state.sections.push(section);
  }
  const items = entries.map((entry) => ({
    id: uid(),
    name: entry.name || t("newItem"),
    kind,
    path: entry.path
  }));
  section.items.splice(insertionIndex(section, target), 0, ...items);
  state.editing = true;
  state.rename = items.length === 1 ? { sectionId: section.id, itemId: items[0].id } : null;
  save();
  renderWidget();
}

function deleteTarget(target) {
  if (!target || !target.sectionId) return;
  if (target.itemId) {
    const section = findSection(target.sectionId);
    if (section) section.items = section.items.filter((item) => item.id !== target.itemId);
  } else {
    state.sections = state.sections.filter((section) => section.id !== target.sectionId);
    if (!state.sections.length) state.sections.push({ id: uid(), name: t("newRow"), items: [] });
  }
  save();
  renderWidget();
}

async function openItem(sectionId, itemId) {
  const now = Date.now();
  if (now - openedAt < 400) return;
  const section = findSection(sectionId);
  const item = section && section.items.find((entry) => entry.id === itemId);
  if (!item || !item.path) return;
  openedAt = now;
  await post("/api/open", { path: item.path, kind: item.kind });
}

function moveSection(sectionId, index) {
  const current = state.sections.findIndex((section) => section.id === sectionId);
  if (current < 0) return;
  const [section] = state.sections.splice(current, 1);
  state.sections.splice(index, 0, section);
}

function moveItem(itemId, sectionId, index) {
  let moved = null;
  state.sections.forEach((section) => {
    const current = section.items.findIndex((item) => item.id === itemId);
    if (current >= 0) moved = section.items.splice(current, 1)[0];
  });
  const dest = findSection(sectionId);
  if (!moved || !dest) return;
  dest.items.splice(Math.max(0, Math.min(index, dest.items.length)), 0, moved);
}

function menuButton(action, label, checked, danger, attrs) {
  const tick = checked ? '<i class="tick"></i>' : "";
  const className = danger ? ' class="danger"' : "";
  return '<button type="button" data-action="' + action + '"' + (attrs || "") + className + ">" + esc(label) + tick + "</button>";
}

function languageRow() {
  const current = state.lang === "ko" ? t("korean") : t("english");
  return '<button type="button" class="lang" data-action="lang"><span>' + esc(t("language")) + '</span><span class="menu-value">' + esc(current) + "</span></button>";
}

function opacityRow() {
  const value = Math.round(state.opacity * 100);
  return '<label class="slider"><span>' + esc(t("opacity")) + '</span><input type="range" min="25" max="100" step="1" data-action="opacity" value="' + value + '"><span data-opacity-value>' + value + "</span></label>";
}

function renderMenu() {
  if (!state.menu) {
    menu.hidden = true;
    menu.innerHTML = "";
    widget.style.minWidth = "";
    widget.style.minHeight = "";
    scheduleFit();
    return;
  }
  const target = state.menu.target;
  const parts = [
    menuButton("edit", state.editing ? t("done") : t("edit")),
    menuButton("theme", t("theme"), state.dark),
    opacityRow(),
    menuButton("bg-only", t("backgroundOnly"), state.backgroundOnly),
    languageRow()
  ];
  if (embedded) parts.push(menuButton("startup", t("startup"), state.startup));
  if (state.editing) {
    parts.push('<div class="sep"></div>');
    if (target.sectionId) {
      parts.push(menuButton("rename", t("rename")));
      parts.push(menuButton("delete", t("delete"), false, true));
      parts.push('<div class="sep"></div>');
    }
    parts.push(menuButton("add-section", t("addSection")));
    parts.push(menuButton("add-file", t("addFile")));
    parts.push(menuButton("add-folder", t("addFolder")));
  }
  parts.push('<div class="sep"></div>');
  parts.push(menuButton("close", t("close"), false, true));
  menu.hidden = false;
  menu.classList.toggle("dark", state.dark);
  menu.innerHTML = parts.join("");
  positionMenu();
}

function clampMenuToWork(menuWidth, menuHeight) {
  const area = state.work;
  if (!area || !state.menu || !Number.isFinite(state.x) || !Number.isFinite(state.y)) return;
  const dpr = window.devicePixelRatio || 1;
  const margin = 8;
  let x = state.x + state.menu.relX * dpr;
  let y = state.y + state.menu.relY * dpr;
  const boxW = menuWidth * dpr;
  const boxH = menuHeight * dpr;
  const cx = x + boxW / 2;
  const cy = y + boxH / 2;
  if (cx < area.left - 80 || cx > area.right + 80 || cy < area.top - 80 || cy > area.bottom + 80) return;
  const maxX = area.right - margin - boxW;
  const maxY = area.bottom - margin - boxH;
  if (x > maxX) x = Math.max(area.left + margin, maxX);
  if (y > maxY) y = Math.max(area.top + margin, maxY);
  if (x < area.left + margin) x = area.left + margin;
  if (y < area.top + margin) y = area.top + margin;
  state.menu.relX = (x - state.x) / dpr;
  state.menu.relY = (y - state.y) / dpr;
}

function layoutEmbedded() {
  const width = widget.offsetWidth;
  const height = widget.offsetHeight;
  let left = 0;
  let top = 0;
  let right = 0;
  let bottom = 0;
  let mx = 0;
  let my = 0;
  let mw = 0;
  let mh = 0;
  if (state.menu && !menu.hidden) {
    const menuWidth = menu.offsetWidth;
    const menuHeight = menu.offsetHeight;
    clampMenuToWork(menuWidth, menuHeight);
    const relX = state.menu.relX;
    const relY = state.menu.relY;
    left = Math.max(0, Math.ceil(-relX));
    top = Math.max(0, Math.ceil(-relY));
    right = Math.max(0, Math.ceil(relX + menuWidth - width));
    bottom = Math.max(0, Math.ceil(relY + menuHeight - height));
    mx = PAD + left + relX;
    my = PAD + top + relY;
    mw = menuWidth;
    mh = menuHeight;
    menu.style.left = mx + "px";
    menu.style.top = my + "px";
  }
  widget.style.left = (PAD + left) + "px";
  widget.style.top = (PAD + top) + "px";
  return { w: width, h: height, left, top, right, bottom, mx, my, mw, mh };
}

function scheduleFit() {
  if (!embedded || !Number.isFinite(state.x) || !Number.isFinite(state.y)) return;
  if (fitFrame) return;
  fitFrame = requestAnimationFrame(() => {
    fitFrame = 0;
    const metrics = layoutEmbedded();
    window.chrome.webview.postMessage({
      op: "fit",
      generation: shellGeneration,
      x: state.x,
      y: state.y,
      w: metrics.w,
      h: metrics.h,
      left: metrics.left,
      top: metrics.top,
      right: metrics.right,
      bottom: metrics.bottom,
      pad: PAD,
      dpr: window.devicePixelRatio || 1,
      modal: state.menu ? 1 : 0,
      mx: metrics.mx,
      my: metrics.my,
      mw: metrics.mw,
      mh: metrics.mh
    });
  });
}

function positionMenu() {
  if (!state.menu) return;
  if (embedded) {
    scheduleFit();
    return;
  }
  menu.style.left = "0px";
  menu.style.top = "0px";
  const menuWidth = menu.offsetWidth;
  const menuHeight = menu.offsetHeight;
  let left = state.menu.x;
  let top = state.menu.y;
  if (left + menuWidth > window.innerWidth - 8) left = Math.max(8, window.innerWidth - menuWidth - 8);
  if (top + menuHeight > window.innerHeight - 8) top = Math.max(8, window.innerHeight - menuHeight - 8);
  menu.style.left = left + "px";
  menu.style.top = top + "px";
}

function closeMenu() {
  if (!state.menu && menu.hidden) return;
  state.menu = null;
  menu.hidden = true;
  menu.innerHTML = "";
  widget.style.minWidth = "";
  widget.style.minHeight = "";
  fit();
  scheduleFit();
}

function sectionIndexAt(clientY) {
  const groups = [...widget.querySelectorAll(".group")].filter((group) => !group.classList.contains("is-dragging"));
  for (let index = 0; index < groups.length; index += 1) {
    const rect = groups[index].getBoundingClientRect();
    if (clientY < rect.top + rect.height / 2) return { index, lineY: rect.top };
  }
  if (!groups.length) return { index: 0, lineY: widget.getBoundingClientRect().top + 16 };
  const last = groups[groups.length - 1].getBoundingClientRect();
  return { index: groups.length, lineY: last.bottom };
}

function itemTargetAt(clientY) {
  const groups = [...widget.querySelectorAll(".group")].filter((group) => !group.classList.contains("is-dragging"));
  if (!groups.length) return null;
  let group = groups[groups.length - 1];
  for (const candidate of groups) {
    const rect = candidate.getBoundingClientRect();
    if (clientY <= rect.bottom) {
      group = candidate;
      break;
    }
  }
  const items = [...group.querySelectorAll(".row")].filter((row) => !row.classList.contains("is-dragging"));
  const header = group.querySelector(".section-label").getBoundingClientRect();
  if (!items.length) return { sectionId: group.dataset.section, index: 0, lineY: header.bottom };
  for (let index = 0; index < items.length; index += 1) {
    const rect = items[index].getBoundingClientRect();
    if (clientY < rect.top + rect.height / 2) {
      return { sectionId: group.dataset.section, index, lineY: rect.top };
    }
  }
  const last = items[items.length - 1].getBoundingClientRect();
  return { sectionId: group.dataset.section, index: items.length, lineY: last.bottom };
}

function placeInsert(lineY) {
  const insert = document.getElementById("insert");
  const rect = widget.getBoundingClientRect();
  insert.style.display = "block";
  insert.style.top = (lineY - rect.top) + "px";
}

function beginDrag(event) {
  const source = pointer.kind === "section"
    ? widget.querySelector('[data-section="' + pointer.sectionId + '"]')
    : widget.querySelector('[data-item-id="' + pointer.itemId + '"]');
  if (!source) return;
  const rect = source.getBoundingClientRect();
  const ghost = source.cloneNode(true);
  ghost.classList.add("ghost");
  if (state.dark) ghost.classList.add("dark");
  ghost.style.width = rect.width + "px";
  ghost.style.left = rect.left + "px";
  ghost.style.top = rect.top + "px";
  document.body.appendChild(ghost);
  source.classList.add("is-dragging");
  pointer.ghost = ghost;
  pointer.originLeft = rect.left;
  pointer.originTop = rect.top;
  pointer.dragging = true;
  document.body.classList.add("dragging");
  closeMenu();
  onMove(event);
}

function onMove(event) {
  if (!pointer || event.pointerId !== pointer.pointerId) return;
  const distance = Math.hypot(event.clientX - pointer.startX, event.clientY - pointer.startY);
  if (!pointer.dragging) {
    if (distance < 4) return;
    beginDrag(event);
    return;
  }
  pointer.ghost.style.left = (pointer.originLeft + event.clientX - pointer.startX) + "px";
  pointer.ghost.style.top = (pointer.originTop + event.clientY - pointer.startY) + "px";
  const drop = pointer.kind === "section" ? sectionIndexAt(event.clientY) : itemTargetAt(event.clientY);
  pointer.drop = drop;
  if (drop) placeInsert(drop.lineY);
}

function onUp(event) {
  if (!pointer || (event && event.pointerId !== pointer.pointerId)) return;
  window.removeEventListener("pointermove", onMove);
  window.removeEventListener("pointerup", onUp);
  window.removeEventListener("pointercancel", onUp);
  const active = pointer;
  pointer = null;
  document.body.classList.remove("dragging");
  if (active.ghost) active.ghost.remove();
  if (!active.dragging) return;
  if (active.drop) {
    if (active.kind === "section") moveSection(active.sectionId, active.drop.index);
    else moveItem(active.itemId, active.drop.sectionId, active.drop.index);
    save();
  }
  renderWidget();
}

function onGestureMove(event) {
  if (!gesture || event.pointerId !== gesture.pointerId || gesture.sent) return;
  const moved = Math.hypot(event.clientX - gesture.clientX, event.clientY - gesture.clientY) >= 4;
  if (!moved) return;
  gesture.moved = true;
  if (!embedded) return;
  gesture.sent = true;
  window.removeEventListener("pointermove", onGestureMove);
  window.removeEventListener("pointerup", onGestureUp);
  window.removeEventListener("pointercancel", onGestureUp);
  gesture = null;
  window.chrome.webview.postMessage({ op: "drag" });
}

function onGestureUp(event) {
  if (!gesture || event.pointerId !== gesture.pointerId) return;
  window.removeEventListener("pointermove", onGestureMove);
  window.removeEventListener("pointerup", onGestureUp);
  window.removeEventListener("pointercancel", onGestureUp);
  const active = gesture;
  gesture = null;
  if (!active.moved && active.itemId && !state.editing) openItem(active.sectionId, active.itemId);
}


widget.addEventListener("dragstart", (event) => event.preventDefault());

widget.addEventListener("pointerdown", (event) => {
  if (event.button !== 0) return;
  if (event.target.closest("#menu") || event.target.closest("input")) return;
  if (state.rename) {
    commitRename(false);
    return;
  }
  const item = event.target.closest(".row");
  const header = event.target.closest(".section-label");
  if (state.editing && (item || header)) {
    event.preventDefault();
    pointer = {
      pointerId: event.pointerId,
      startX: event.clientX,
      startY: event.clientY,
      kind: item ? "item" : "section",
      sectionId: (item || header).dataset.sectionId,
      itemId: item ? item.dataset.itemId : null,
      dragging: false,
      drop: null,
      ghost: null
    };
    window.addEventListener("pointermove", onMove);
    window.addEventListener("pointerup", onUp);
    window.addEventListener("pointercancel", onUp);
    return;
  }
  gesture = {
    pointerId: event.pointerId,
    startX: event.screenX,
    startY: event.screenY,
    clientX: event.clientX,
    clientY: event.clientY,
    moved: false,
    sent: false,
    itemId: item ? item.dataset.itemId : null,
    sectionId: item ? item.dataset.sectionId : null
  };
  window.addEventListener("pointermove", onGestureMove);
  window.addEventListener("pointerup", onGestureUp);
  window.addEventListener("pointercancel", onGestureUp);
});

widget.addEventListener("dblclick", (event) => {
  if (!state.editing || event.target.closest("input")) return;
  const item = event.target.closest(".row");
  const header = event.target.closest(".section-label");
  if (!item && !header) return;
  startRename({
    sectionId: (item || header).dataset.sectionId,
    itemId: item ? item.dataset.itemId : null
  });
});

widget.addEventListener("contextmenu", (event) => {
  event.preventDefault();
  const item = event.target.closest(".row");
  const header = event.target.closest(".section-label");
  const bounds = widget.getBoundingClientRect();
  state.menu = {
    x: event.clientX,
    y: event.clientY,
    relX: event.clientX - bounds.left,
    relY: event.clientY - bounds.top,
    target: {
      sectionId: item?.dataset.sectionId || header?.dataset.sectionId || null,
      itemId: item?.dataset.itemId || null
    }
  };
  renderMenu();
});

menu.addEventListener("contextmenu", (event) => event.preventDefault());

menu.addEventListener("click", (event) => {
  const button = event.target.closest("button");
  if (!button || !state.menu) return;
  const action = button.dataset.action;
  const target = state.menu.target;
  if (action === "edit") {
    state.editing = !state.editing;
    widget.classList.toggle("editing", state.editing);
    renderMenu();
    return;
  }
  if (action === "theme") {
    state.dark = !state.dark;
    applyTheme();
    save();
    renderMenu();
    return;
  }
  if (action === "bg-only") {
    state.backgroundOnly = !state.backgroundOnly;
    applyOpacity();
    save();
    renderMenu();
    return;
  }
  if (action === "lang") {
    state.lang = state.lang === "ko" ? "en" : "ko";
    applyTheme();
    save();
    renderMenu();
    if (embedded) window.chrome.webview.postMessage({ op: "lang", lang: state.lang });
    return;
  }
  if (action === "startup") {
    if (embedded) window.chrome.webview.postMessage({ op: "startup", enabled: !state.startup, lang: state.lang });
    return;
  }
  if (action === "close") {
    closeMenu();
    save();
    if (embedded) window.chrome.webview.postMessage({ op: "close" });
    return;
  }
  closeMenu();
  if (action === "rename") startRename(target);
  if (action === "delete") deleteTarget(target);
  if (action === "add-section") addSection();
  if (action === "add-file") addItem("file", target);
  if (action === "add-folder") addItem("folder", target);
});

menu.addEventListener("input", (event) => {
  const input = event.target;
  if (input.dataset.action !== "opacity") return;
  applyOpacity(Number(input.value) / 100);
  const label = menu.querySelector("[data-opacity-value]");
  if (label) label.textContent = input.value;
  save();
});

document.addEventListener("pointerdown", (event) => {
  if (!state.menu || event.target.closest("#menu")) return;
  if (event.button === 2) return;
  closeMenu();
  event.preventDefault();
  event.stopPropagation();
}, true);

document.addEventListener("keydown", (event) => {
  if (event.key !== "Escape" || event.isComposing) return;
  if (state.rename) commitRename(true);
  else if (state.menu) closeMenu();
});

new ResizeObserver(() => scheduleFit()).observe(widget);
window.addEventListener("resize", () => scheduleFit());

renderWidget();
if (stored.needsSave) save();

function alignFit(targetDpi, tries) {
  const dpr = window.devicePixelRatio || 1;
  if (Number.isFinite(targetDpi) && Math.abs(dpr - targetDpi) > 0.08 && tries < 10) {
    requestAnimationFrame(() => alignFit(targetDpi, tries + 1));
    return;
  }
  scheduleFit();
}

function rememberWork(msg) {
  if (!Number.isFinite(msg.left) || !Number.isFinite(msg.top) || !Number.isFinite(msg.right) || !Number.isFinite(msg.bottom)) return;
  state.work = { left: msg.left, top: msg.top, right: msg.right, bottom: msg.bottom };
}

if (embedded) {
  window.chrome.webview.addEventListener("message", (event) => {
    const msg = event.data;
    if (!msg) return;
    if (msg.id && hostPending.has(msg.id)) {
      const resolve = hostPending.get(msg.id);
      hostPending.delete(msg.id);
      resolve(msg);
      return;
    }
    if (msg.op === "startup") {
      state.startup = !!msg.enabled;
      if (state.menu) renderMenu();
      return;
    }
    if (msg.op === "dismiss") {
      closeMenu();
      return;
    }
    if (msg.op === "screen") {
      rememberWork(msg);
      return;
    }
    if (msg.op !== "ready" && msg.op !== "placed") return;
    if (msg.op === "placed" && Number.isFinite(msg.generation)) shellGeneration = msg.generation;
    if (Number.isFinite(msg.x)) state.x = msg.x;
    if (Number.isFinite(msg.y)) state.y = msg.y;
    rememberWork(msg);
    save();
    alignFit(msg.dpi, 0);
  });
  window.chrome.webview.postMessage({ op: "startup-query", lang: state.lang });
  if (Number.isFinite(state.x) && Number.isFinite(state.y)) scheduleFit();
  else window.chrome.webview.postMessage({ op: "hello" });
}
