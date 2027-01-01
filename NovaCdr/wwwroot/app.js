"use strict";

// The page can be shown under a sub-path (the Nova Portal CDR tab), so every URL is relative.
const API_BASE = location.pathname.replace(/[^/]*$/, "");
const $ = (id) => document.getElementById(id);
let state = { setupRequired: false, signedIn: false, calendar: "Gregorian", today: "" };
let currentPage = 1;
let lastTotal = 0;
let lastPageSize = 100;

function say(text, isError) {
  const m = $("message");
  m.textContent = text || "";
  m.className = isError ? "message error" : "message";
}

async function api(path, options) {
  const init = Object.assign({ credentials: "same-origin" }, options || {});
  if (init.body !== undefined) {
    init.method = init.method || "POST";
    init.headers = { "Content-Type": "application/json" };
    init.body = JSON.stringify(init.body);
  }
  let response;
  try {
    response = await fetch(API_BASE + String(path).replace(/^\/+/, ""), init);
  } catch (e) {
    throw new Error("Cannot reach the service.");
  }
  let data = null;
  if (response.status !== 204) {
    try { data = await response.json(); } catch (e) { /* no body */ }
  }
  if (!response.ok) {
    const error = new Error((data && data.error) || "Request failed (" + response.status + ").");
    error.status = response.status;
    throw error;
  }
  return data;
}

function show(which) {
  for (const id of ["setup", "login", "calls", "rankings", "extensions", "status"]) $(id).hidden = id !== which;
  $("nav").hidden = !state.signedIn;
  $("tab-calls").classList.toggle("active", which === "calls");
  $("tab-rankings").classList.toggle("active", which === "rankings");
  $("tab-extensions").classList.toggle("active", which === "extensions");
  $("tab-status").classList.toggle("active", which === "status");
}

async function prefillSetupConnection() {
  const field = $("setup-connection");
  if (field.value !== "") return;
  try {
    const data = await api("api/setup");
    if (data.connectionString && field.value === "") {
      field.value = data.connectionString;
    }
  } catch (e) { /* keep the current value */ }
}

async function refreshState() {
  state = await api("api/state");
  $("date-hint").textContent = "(" + state.calendar + ", e.g. " + state.today + ")";
  $("rank-date-hint").textContent = "(" + state.calendar + ", e.g. " + state.today + ")";
  if (!$("f-from").value) {
    $("f-from").value = state.today;
    $("f-to").value = state.today;
  }
  if (!$("r-from").value) {
    $("r-from").value = state.today;
    $("r-to").value = state.today;
  }
  if (state.setupRequired) {
    await prefillSetupConnection();
    show("setup");
  }
  else if (!state.signedIn) show("login");
  else { show("calls"); loadDepartments(); }
}

function cell(row, text, className) {
  const td = document.createElement("td");
  td.textContent = text;
  if (className) td.className = className;
  row.appendChild(td);
  return td;
}

// The number on the first line, the name (and department) in smaller type under it.
function partyCell(row, number, name, department) {
  const td = cell(row, number, "num");
  const label = [name, department].filter(Boolean).join(" · ");
  if (label) {
    const small = document.createElement("div");
    small.className = "party-name";
    small.textContent = label;
    td.appendChild(small);
  }
}

async function loadDepartments() {
  try {
    const list = await api("api/departments");
    const select = $("f-department");
    const chosen = select.value;
    select.replaceChildren(new Option("All", ""));
    for (const name of list) select.appendChild(new Option(name, name));
    select.value = chosen;
  } catch (e) { /* the filter stays on "All" */ }
}

function tag(parent, text) {
  const span = document.createElement("span");
  span.className = "tag";
  span.textContent = text;
  parent.appendChild(span);
}

function render(data) {
  const body = $("rows");
  body.replaceChildren();
  let group = 0;
  let previous = null;
  for (const r of data.rows) {
    if (previous !== null && r.callKey !== previous) group += 1;
    previous = r.callKey;

    const tr = document.createElement("tr");
    if (group % 2 === 1) tr.classList.add("alt");
    if (r.systemAttempt) tr.classList.add("system");

    cell(tr, r.time, "num");
    partyCell(tr, r.callingUser ? r.calling + " (" + r.callingUser + ")" : r.calling, r.callingName, r.callingDepartment);
    partyCell(tr, r.originalCalled, r.originalCalledName, "");
    partyCell(tr, r.calledUser ? r.finalCalled + " (" + r.calledUser + ")" : r.finalCalled, r.calledName, r.calledDepartment);
    partyCell(tr, r.lastRedirect, r.redirectName, "");
    cell(tr, r.direction);
    cell(tr, r.duration, "num");
    cell(tr, r.answered ? "Yes" : "No");
    const notes = cell(tr, "");
    if (r.forwarded) tag(notes, "forwarded");
    if (r.conference) tag(notes, "conference");
    if (r.systemAttempt) tag(notes, "system");
    cell(tr, r.callKey, "num");
    body.appendChild(tr);
  }

  lastTotal = data.total;
  lastPageSize = data.pageSize;
  currentPage = data.page;
  const pages = Math.max(1, Math.ceil(data.total / data.pageSize));
  $("result").hidden = data.rows.length === 0;
  $("pager").hidden = data.total === 0;
  $("page-label").textContent = "Page " + data.page + " of " + pages + " (" + data.total + " rows)";
  $("prev").disabled = data.page <= 1;
  $("next").disabled = data.page >= pages;
  $("summary").textContent = data.total === 0 ? "No calls match." : "";
}

// The filter fields alone; searching and downloading use this one list, so they cannot drift apart.
function filterQuery() {
  const q = new URLSearchParams();
  const add = (name, id) => { const v = $(id).value.trim(); if (v) q.set(name, v); };
  add("from", "f-from");
  add("to", "f-to");
  add("number", "f-number");
  add("name", "f-name");
  add("department", "f-department");
  add("other", "f-other");
  add("direction", "f-direction");
  add("answered", "f-answered");
  add("minSeconds", "f-min");
  add("maxSeconds", "f-max");
  if ($("f-system").checked) q.set("includeSystem", "true");
  return q;
}

async function search(page) {
  const q = filterQuery();
  q.set("pageSize", $("f-size").value);
  q.set("page", String(page));

  say("Searching...");
  try {
    render(await api("api/calls?" + q.toString()));
    say("");
  } catch (e) {
    handleError(e);
  }
}

function downloadName(response) {
  const match = /filename="?([A-Za-z0-9._-]+)"?/.exec(response.headers.get("Content-Disposition") || "");
  return match ? match[1] : "calls.xlsx";
}

// Everything the filter matches, every page. An error is shown instead of saving an error file.
async function downloadExcel() {
  const q = filterQuery();
  say("Preparing the Excel file...");
  try {
    const response = await fetch(API_BASE + "api/calls/export.xlsx?" + q.toString(), { credentials: "same-origin" });
    if (!response.ok) {
      let data = null;
      try { data = await response.json(); } catch (e) { /* no body */ }
      const error = new Error((data && data.error) || "The export failed (" + response.status + ").");
      error.status = response.status;
      throw error;
    }

    const blob = await response.blob();
    const href = URL.createObjectURL(blob);
    const link = document.createElement("a");
    link.href = href;
    link.download = downloadName(response);
    document.body.appendChild(link);
    link.click();
    link.remove();
    setTimeout(() => URL.revokeObjectURL(href), 60000);
    say("Downloaded " + link.download + ".");
  } catch (e) {
    handleError(e);
  }
}

function handleError(e) {
  if (e.status === 401) {
    state.signedIn = false;
    show("login");
  }
  say(e.message, true);
}

function addStatus(list, label, value) {
  const dt = document.createElement("dt");
  dt.textContent = label;
  const dd = document.createElement("dd");
  dd.textContent = value;
  list.append(dt, dd);
}

function fill(listId, items, empty) {
  const ul = $(listId);
  ul.replaceChildren();
  if (items.length === 0) items = [empty];
  for (const text of items) {
    const li = document.createElement("li");
    li.textContent = text;
    ul.appendChild(li);
  }
}

async function loadStatus() {
  try {
    const s = await api("api/status");
    const list = $("status-list");
    list.replaceChildren();
    addStatus(list, "Last scan", s.lastScan || "never");
    addStatus(list, "Files in the last scan", s.lastImported + " imported, " + s.lastFailed + " failed, " + s.lastWaiting + " waiting");
    addStatus(list, "Files since the service started", s.totalImported + " imported, " + s.totalFailed + " failed");
    addStatus(list, "Files in the failed folder", String(s.failedFiles));
    addStatus(list, "Last error", s.lastError ? s.lastError + " (" + s.lastErrorAt + ")" : "none");
    fill("failed", s.recentFailed.map((f) => f.name + (f.reason ? " - " + f.reason : "")), "none");
    fill("stuck", s.stuckFiles.map((f) => f.name + " - " + f.bytes + " bytes, waiting " + f.ageMinutes + " min"), "none");
    fill("warnings", s.warnings, "none");
    show("status");
    say("");
    await loadPortalKeyStatus();
  } catch (e) {
    handleError(e);
  }
}

async function loadPortalKeyStatus() {
  const status = $("portal-key-status");
  const input = $("portal-key-input");
  const note = $("portal-key-note");
  const save = $("portal-key-save");
  const clear = $("portal-key-clear");
  try {
    const data = await api("api/portal/key");
    status.textContent = data.set ? "Set" : "Not set";
    input.disabled = false;
    save.disabled = false;
    clear.disabled = false;
    note.textContent = "The key can only be changed from this page with a real sign-in.";
  } catch (e) {
    if (e.status === 403) {
      // Opened through the portal: the portal key cannot be changed from here.
      status.textContent = "Set";
      input.disabled = true;
      save.disabled = true;
      clear.disabled = true;
      note.textContent = "Opened through the portal. The portal key can only be changed from the CDR page with a real sign-in.";
      return;
    }
    if (e.status === 401) return;
    note.textContent = "Could not load portal key status.";
  }
}

$("portal-key-form").addEventListener("submit", async (ev) => {
  ev.preventDefault();
  try {
    await api("api/portal/key", { body: { key: $("portal-key-input").value } });
    $("portal-key-input").value = "";
    await loadPortalKeyStatus();
    say("Portal key saved.");
  } catch (e) { say(e.message, true); }
});

$("portal-key-clear").addEventListener("click", async () => {
  try {
    await api("api/portal/key", { method: "DELETE" });
    await loadPortalKeyStatus();
    say("Portal key cleared.");
  } catch (e) { handleError(e); }
});

$("setup-form").addEventListener("submit", async (ev) => {
  ev.preventDefault();
  try {
    await api("api/setup", { body: { password: $("setup-password").value, connectionString: $("setup-connection").value } });
    $("setup-password").value = "";
    say("Saved.");
    await refreshState();
  } catch (e) { say(e.message, true); }
});

$("login-form").addEventListener("submit", async (ev) => {
  ev.preventDefault();
  try {
    await api("api/login", { body: { password: $("login-password").value } });
    $("login-password").value = "";
    say("");
    await refreshState();
  } catch (e) { say(e.message, true); }
});

$("connection-form").addEventListener("submit", async (ev) => {
  ev.preventDefault();
  try {
    await api("api/connection", { body: { connectionString: $("new-connection").value } });
    $("new-connection").value = "";
    say("Connection saved. The next scan uses it.");
  } catch (e) { handleError(e); }
});

$("password-form").addEventListener("submit", async (ev) => {
  ev.preventDefault();
  const current = $("current-password").value;
  const next = $("new-password").value;
  const repeat = $("repeat-password").value;
  if (next !== repeat) { say("The new passwords do not match.", true); return; }
  try {
    await api("api/password", { body: { currentPassword: current, newPassword: next } });
    $("current-password").value = "";
    $("new-password").value = "";
    $("repeat-password").value = "";
    say("Password changed.");
  } catch (e) { say(e.message, true); }
});

const KINDS = ["person", "shortcut", "site", "mobile", "system", "other"];
let extPage = 1;
let extPages = 1;

function fillKinds() {
  for (const id of ["x-kind", "e-kind"]) {
    const select = $(id);
    if (select.options.length > (id === "x-kind" ? 1 : 0)) continue;
    for (const k of KINDS) select.appendChild(new Option(k, k));
  }
}

async function loadExtensions(page) {
  const q = new URLSearchParams({ page: String(page), pageSize: "50" });
  for (const [param, id] of [["text", "x-text"], ["department", "x-department"], ["kind", "x-kind"]]) {
    if ($(id).value.trim()) q.set(param, $(id).value.trim());
  }
  try {
    const result = await api("api/extensions?" + q);
    extPage = result.page;
    extPages = Math.max(1, Math.ceil(result.total / result.pageSize));
    $("ext-summary").textContent = result.total + " numbers";
    const body = $("ext-rows");
    body.replaceChildren();
    for (const r of result.rows) {
      const tr = document.createElement("tr");
      cell(tr, r.dn, "num");
      cell(tr, r.name);
      cell(tr, r.department);
      cell(tr, r.kind);
      cell(tr, r.label);
      cell(tr, r.destination, "num");
      cell(tr, r.source);
      const actions = document.createElement("td");
      actions.className = "actions";
      const edit = document.createElement("button");
      edit.type = "button";
      edit.className = "btn btn-ghost btn-sm";
      edit.textContent = "Edit";
      edit.addEventListener("click", () => editExtension(r));
      const del = document.createElement("button");
      del.type = "button";
      del.className = "btn btn-danger btn-sm";
      del.textContent = "Delete";
      del.addEventListener("click", () => deleteExtension(r));
      actions.append(edit, del);
      tr.appendChild(actions);
      body.appendChild(tr);
    }
    $("ext-table").hidden = result.rows.length === 0;
    $("ext-pager").hidden = extPages <= 1;
    $("ext-page-label").textContent = "Page " + extPage + " of " + extPages;
    $("ext-prev").disabled = extPage <= 1;
    $("ext-next").disabled = extPage >= extPages;
    say("");
  } catch (e) { handleError(e); }
}

async function openExtensions() {
  fillKinds();
  show("extensions");
  try {
    const list = await api("api/departments");
    const select = $("x-department");
    const chosen = select.value;
    select.replaceChildren(new Option("All", ""));
    for (const name of list) select.appendChild(new Option(name, name));
    select.value = chosen;
  } catch (e) { /* the filter stays on "All" */ }
  await loadExtensions(1);
  loadAxl();
}

function axlBody() {
  return {
    host: $("a-host").value, port: Number($("a-port").value), version: $("a-version").value,
    user: $("a-user").value, password: $("a-password").value, trustedThumbprint: $("a-thumbprint").value,
    syncMinutes: Number($("a-minutes").value || 0)
  };
}

function showAxlStatus(s) {
  if (s.error) $("axl-status").textContent = "Last sync failed: " + s.error;
  else if (s.lastSync) $("axl-status").textContent = "Last sync " + s.lastSync + ": " + s.rows + " numbers.";
  else $("axl-status").textContent = "No sync has run yet.";
}

async function loadAxl() {
  try {
    const a = await api("api/axl");
    $("a-host").value = a.host;
    $("a-port").value = a.port;
    $("a-version").value = a.version;
    $("a-user").value = a.user;
    $("a-password").value = "";
    $("a-password-hint").textContent = a.hasPassword ? "(saved; leave empty to keep it)" : "";
    $("a-thumbprint").value = a.trustedThumbprint;
    $("a-minutes").value = a.syncMinutes;
    showAxlStatus(a.status);
  } catch (e) { handleError(e); }
}

$("axl-form").addEventListener("submit", async (ev) => {
  ev.preventDefault();
  try {
    await api("api/axl", { method: "PUT", body: axlBody() });
    await loadAxl();
    say("Saved.");
  } catch (e) { handleError(e); }
});
$("axl-test").addEventListener("click", async () => {
  try {
    const r = await api("api/axl/test", { body: axlBody() });
    say(r.message, !r.ok);
  } catch (e) { handleError(e); }
});
$("axl-sync").addEventListener("click", async () => {
  try {
    say("Syncing...");
    const r = await api("api/axl/sync", { method: "POST", body: {} });
    say(r.message, !r.ok);
    await loadAxl();
    await loadExtensions(1);
  } catch (e) { handleError(e); }
});

function editExtension(r) {
  $("e-dn").value = r.dn;
  $("e-name").value = r.name;
  $("e-department").value = r.department;
  $("e-kind").value = r.kind;
  $("e-label").value = r.label;
  $("e-destination").value = r.destination;
  $("e-dn").focus();
}

async function deleteExtension(r) {
  if (!window.confirm("Delete " + r.dn + (r.name ? " (" + r.name + ")" : "") + "?")) return;
  try {
    await api("api/extensions/" + encodeURIComponent(r.dn), { method: "DELETE" });
    await loadExtensions(extPage);
  } catch (e) { handleError(e); }
}

$("ext-filter-form").addEventListener("submit", (ev) => { ev.preventDefault(); loadExtensions(1); });
$("ext-prev").addEventListener("click", () => loadExtensions(extPage - 1));
$("ext-next").addEventListener("click", () => loadExtensions(extPage + 1));
$("tab-extensions").addEventListener("click", openExtensions);
$("ext-form").addEventListener("submit", async (ev) => {
  ev.preventDefault();
  try {
    await api("api/extensions/" + encodeURIComponent($("e-dn").value.trim()), {
      method: "PUT",
      body: {
        name: $("e-name").value, department: $("e-department").value, kind: $("e-kind").value,
        label: $("e-label").value, destination: $("e-destination").value
      }
    });
    $("ext-form").reset();
    await loadExtensions(extPage);
    say("Saved.");
  } catch (e) { handleError(e); }
});
$("ext-import").addEventListener("click", async () => {
  const file = $("ext-file").files[0];
  if (!file) { say("Choose a CSV file first.", true); return; }
  if (file.size > 5 * 1024 * 1024) { say("The file is larger than 5 MB.", true); return; }
  try {
    const response = await fetch(API_BASE + "api/extensions/import", {
      method: "POST", credentials: "same-origin", headers: { "Content-Type": "text/csv" }, body: file
    });
    let data = null;
    try { data = await response.json(); } catch (e) { /* no body */ }
    if (!response.ok) throw new Error((data && data.error) || "Import failed (" + response.status + ").");
    $("ext-file").value = "";
    await loadExtensions(1);
    say(data.imported + " numbers imported.");
  } catch (e) { handleError(e); }
});

function formatTalk(seconds) {
  const h = Math.floor(seconds / 3600);
  const m = Math.floor((seconds % 3600) / 60);
  const s = seconds % 60;
  return h + ":" + String(m).padStart(2, "0") + ":" + String(s).padStart(2, "0");
}

// The headings and cells of each ranking choice; a choice only ever uses its own set.
const RANK_COLUMNS = {
  extension: ["#", "Number", "Name", "Department", "Calls", "Answered", "Talk time"],
  person: ["#", "Person", "Department", "Calls", "Answered", "Talk time"],
  department: ["#", "Department", "Calls", "Answered", "Talk time"],
  longest: ["Time", "From", "Name", "To", "Name", "Duration"]
};

function rankMode() {
  return $("r-by").value === "longest" ? "longest" : $("r-group").value;
}

function clearRankings() {
  $("rank-head").replaceChildren();
  $("rank-rows").replaceChildren();
  $("rank-table").hidden = true;
  $("rank-summary").textContent = "";
}

function rankHeadings(mode) {
  const head = $("rank-head");
  head.replaceChildren();
  for (const text of RANK_COLUMNS[mode]) {
    const th = document.createElement("th");
    th.textContent = text;
    head.appendChild(th);
  }
}

function rankRow(mode, r, index) {
  const tr = document.createElement("tr");

  if (mode === "longest") {
    cell(tr, r.time, "num");
    cell(tr, r.calling, "num");
    cell(tr, r.callingName);
    cell(tr, r.finalCalled, "num");
    cell(tr, r.calledName);
    cell(tr, formatTalk(r.durationSeconds), "num");
    return tr;
  }

  cell(tr, String(index + 1), "num");

  if (mode === "department") {
    cell(tr, r.key || "(no department)");
    cell(tr, String(r.calls), "num");
    cell(tr, String(r.answeredCalls), "num");
    cell(tr, formatTalk(r.talkSeconds), "num");
    return tr;
  }

  cell(tr, r.key, "num");
  if (mode === "extension") cell(tr, r.name);
  cell(tr, r.department);
  cell(tr, String(r.calls), "num");
  cell(tr, String(r.answeredCalls), "num");
  cell(tr, formatTalk(r.talkSeconds), "num");
  return tr;
}

function rankFields() {
  const longest = $("r-by").value === "longest";
  $("r-group-label").hidden = longest;
  $("r-metric-label").hidden = longest;
}

async function showRankings() {
  const mode = rankMode();
  const q = new URLSearchParams();
  const add = (name, id) => { const v = $(id).value.trim(); if (v) q.set(name, v); };
  add("from", "r-from");
  add("to", "r-to");
  add("by", "r-by");
  if (mode !== "longest") {
    q.set("group", $("r-group").value);
    add("metric", "r-metric");
  }
  add("direction", "r-direction");
  add("top", "r-top");

  // Old rows never stay under the new headings.
  clearRankings();
  rankHeadings(mode);
  say("Loading...");
  try {
    const data = await api("api/reports/rankings?" + q.toString());
    const body = $("rank-rows");
    if (!data.rows || data.rows.length === 0) {
      $("rank-summary").textContent = "No calls match.";
      say("");
      return;
    }
    data.rows.forEach((r, i) => body.appendChild(rankRow(mode, r, i)));
    $("rank-table").hidden = false;
    $("rank-summary").textContent = "";
    say("");
  } catch (e) {
    handleError(e);
  }
}

$("r-by").addEventListener("change", () => { rankFields(); clearRankings(); });
$("r-group").addEventListener("change", clearRankings);
$("rank-form").addEventListener("submit", (ev) => { ev.preventDefault(); showRankings(); });
$("tab-rankings").addEventListener("click", () => { show("rankings"); rankFields(); });

$("filter-form").addEventListener("submit", (ev) => { ev.preventDefault(); search(1); });
$("f-export").addEventListener("click", downloadExcel);
$("prev").addEventListener("click", () => search(currentPage - 1));
$("next").addEventListener("click", () => search(currentPage + 1));
$("tab-calls").addEventListener("click", () => show("calls"));
$("tab-status").addEventListener("click", loadStatus);
$("logout").addEventListener("click", async () => {
  try { await api("api/logout", { method: "POST" }); } catch (e) { /* signing out anyway */ }
  await refreshState();
});

$("direction-toggle").addEventListener("click", () => {
  const next = document.documentElement.dir === "rtl" ? "ltr" : "rtl";
  document.documentElement.dir = next;
  try { localStorage.setItem("novacdr.dir", next); } catch (e) { /* not available */ }
});

try {
  const saved = localStorage.getItem("novacdr.dir");
  if (saved === "rtl" || saved === "ltr") document.documentElement.dir = saved;
} catch (e) { /* not available */ }

refreshState().catch((e) => say(e.message, true));
