"use strict";

const header = { "X-Nova-Portal": "1" };
let groups = [];
let emergencyName = "";
let emergencySid = "";

const $ = (id) => document.getElementById(id);

function message(text, isError) {
  const box = $("message");
  box.textContent = text;
  box.className = isError ? "error" : "muted";
}

function render() {
  const body = $("groups");
  body.innerHTML = "";
  for (let i = 0; i < groups.length; i++) {
    const row = document.createElement("tr");
    const name = document.createElement("td");
    name.textContent = groups[i].name;
    const sid = document.createElement("td");
    sid.textContent = groups[i].sid;
    const action = document.createElement("td");
    const remove = document.createElement("button");
    remove.type = "button";
    remove.className = "remove";
    remove.textContent = "Remove";
    remove.addEventListener("click", () => {
      groups.splice(i, 1);
      render();
    });
    action.appendChild(remove);
    row.appendChild(name);
    row.appendChild(sid);
    row.appendChild(action);
    body.appendChild(row);
  }
  $("no-groups").hidden = groups.length > 0;
}

function updateEmergencyStatus() {
  const el = $("emergency-status");
  if (!el) return;
  if (!emergencySid) {
    el.textContent = "Emergency group: inactive";
  } else {
    el.textContent = "Emergency group: active (" + (emergencyName || "") + ")";
  }
}

async function load() {
  const state = await fetch("/api/portal/state");
  if (state.ok) {
    const me = await state.json();
    $("who").textContent = me.user + " (" + me.kind + ")";
  }

  const response = await fetch("/api/portal/access");
  if (!response.ok) {
    message("The access list could not be read.", true);
    return;
  }

  const data = await response.json();
  groups = data.allowedDomainGroups || [];
  emergencyName = data.emergencyGroupName || "";
  emergencySid = data.emergencyGroupSid || "";
  $("emergency-name").value = emergencyName;
  render();
  updateEmergencyStatus();
}

async function save(confirmed) {
  message("Saving...", false);
  const body = {
    emergencyGroupName: $("emergency-name").value.trim(),
    allowedDomainGroups: groups.map((g) => ({ name: g.name })),
    confirmLockout: !!confirmed
  };

  const response = await fetch("/api/portal/access", {
    method: "PUT",
    headers: Object.assign({ "Content-Type": "application/json" }, header),
    body: JSON.stringify(body)
  });

  if (!response.ok) {
    const problem = await response.json().catch(() => ({ error: "The save did not work." }));
    const text = problem.error || "The save did not work.";
    if (response.status === 409 && window.confirm(text)) {
      return save(true);
    }
    message(text, true);
    return;
  }

  const data = await response.json();
  groups = data.allowedDomainGroups || [];
  emergencyName = data.emergencyGroupName || "";
  emergencySid = data.emergencyGroupSid || "";
  render();
  updateEmergencyStatus();
  message("Saved. The new list is in force now.", false);
}

$("add").addEventListener("submit", (event) => {
  event.preventDefault();
  const input = $("new-group");
  const name = input.value.trim();
  if (name.length === 0) return;
  if (groups.some((g) => g.name.toLowerCase() === name.toLowerCase())) {
    message("That group is already in the list.", true);
    return;
  }
  groups.push({ name: name, sid: "" });
  input.value = "";
  render();
  message("Press Save changes to check the name and store it.", false);
});

$("save").addEventListener("click", () => save());

$("save-emergency").addEventListener("click", () => save());

$("logout").addEventListener("click", async () => {
  await fetch("/api/portal/logout", { method: "POST", headers: header });
  window.location.reload();
});

// ---- routing + ECC connection card ----
function showView(name) {
  document.body.classList.toggle('ecc-active', name === 'ecc');
  document.querySelectorAll('.view').forEach(v => { v.hidden = (v.id !== 'view-' + name); });
  document.querySelectorAll('nav a[data-route]').forEach(a => a.classList.toggle('active', a.dataset.route === name));
}
function route() {
  const name = (location.hash || '#settings').replace('#', '');
  const allowed = ['ecc', 'cdr', 'ivr', 'settings'];
  showView(allowed.includes(name) ? name : 'settings');
}
window.addEventListener('hashchange', route);
route();

function eccErrorText(response, data) {
  if (data && data.error) return data.error;
  if (response && response.status === 401) return 'Sign in required.';
  if (response && response.status === 403) return 'Access denied.';
  if (response && response.status === 502) return 'ECC did not answer.';
  if (response && response.status) return 'HTTP ' + response.status + '.';
  return 'Network error.';
}
function eccErrorMessage(response, data) { return eccErrorText(response, data); }
function errorText(response, data) { return eccErrorText(response, data); }
function toEccError(response, data) { return eccErrorText(response, data); }

async function refreshEccStatus() {
  try {
    const r = await fetch('/api/portal/ecc/status');
    const d = await r.json().catch(() => ({}));
    const el = document.getElementById('ecc-status');
    if (el) {
      if (!r.ok) el.textContent = eccErrorText(r, d);
      else el.textContent = d.state + (d.product ? ' ' + d.product + ' ' + (d.version || '') : '');
    }
  } catch (e) { const el = document.getElementById('ecc-status'); if (el) el.textContent = eccErrorText(null, null); }
}
async function saveEccUrl() {
  const url = document.getElementById('ecc-url').value.trim();
  const r = await fetch('/api/portal/ecc/settings', { method: 'PUT', headers: Object.assign({ 'Content-Type': 'application/json' }, header), body: JSON.stringify({ eccBaseUrl: url }) });
  const d = await r.json().catch(() => ({}));
  const note = document.getElementById('ecc-note');
  if (note) note.textContent = r.ok ? 'Saved.' : eccErrorText(r, d);
  if (r.ok) document.getElementById('ecc-url').value = d.eccBaseUrl;
}
async function generateEccKey() {
  if (!window.confirm('This replaces the current key. ECC must be updated with the new key or the portal loses its ECC connection.')) return;
  const r = await fetch('/api/portal/ecc/key', { method: 'POST', headers: Object.assign({ 'Content-Type': 'application/json' }, header), body: '{}' });
  const d = await r.json().catch(() => ({}));
  if (r.ok) {
    const box = document.getElementById('ecc-key-box');
    if (box) box.hidden = false;
    const v = document.getElementById('ecc-key-value');
    if (v) v.value = d.key;
  } else {
    const note = document.getElementById('ecc-note');
    if (note) note.textContent = eccErrorText(r, d);
  }
}
function copyEccKey() {
  const v = document.getElementById('ecc-key-value');
  if (v && navigator.clipboard) navigator.clipboard.writeText(v.value);
}
const rbtn = document.getElementById('ecc-status-refresh');
if (rbtn) rbtn.addEventListener('click', refreshEccStatus);
const sbtn = document.getElementById('ecc-url-save');
if (sbtn) sbtn.addEventListener('click', saveEccUrl);
const gbtn = document.getElementById('ecc-generate-key');
if (gbtn) gbtn.addEventListener('click', generateEccKey);
const cbtn = document.getElementById('ecc-key-copy');
if (cbtn) cbtn.addEventListener('click', copyEccKey);
setInterval(() => { const vs = document.getElementById('view-settings'); if (vs && !vs.hidden) refreshEccStatus(); }, 30000);
refreshEccStatus();
window.addEventListener('hashchange', () => {
  const box = document.getElementById('ecc-key-box');
  if (box) box.hidden = true;
  const v = document.getElementById('ecc-key-value');
  if (v) v.value = '';
});

load();
