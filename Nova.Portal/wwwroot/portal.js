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
    el.textContent = "Emergency sign-in is not active: save the emergency group first.";
  } else {
    el.textContent = "Emergency sign-in is active for group " + (emergencyName || "") + ".";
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
    if (response.status === 409 && problem.confirmable === true && window.confirm(text)) {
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
  document.body.classList.toggle('cdr-active', name === 'cdr');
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
setInterval(() => { const vs = document.getElementById('view-settings'); if (vs && !vs.hidden) { refreshEccStatus(); refreshCdrStatus(); } }, 30000);
refreshEccStatus();
window.addEventListener('hashchange', () => {
  const box = document.getElementById('ecc-key-box');
  if (box) box.hidden = true;
  const v = document.getElementById('ecc-key-value');
  if (v) v.value = '';
});

// ---- CDR connection card ----
function cdrErrorText(response, data) {
  if (response && response.status === 502 && !(data && data.error)) return 'CDR did not answer.';
  return eccErrorText(response, data);
}

async function refreshCdrStatus() {
  const el = document.getElementById('cdr-status');
  try {
    const r = await fetch('/api/portal/cdr/status');
    const d = await r.json().catch(() => ({}));
    if (el) el.textContent = r.ok ? (d.state || 'unknown') : cdrErrorText(r, d);
  } catch (e) { if (el) el.textContent = cdrErrorText(null, null); }
}

async function saveCdrUrl() {
  const url = document.getElementById('cdr-url').value.trim();
  const r = await fetch('/api/portal/cdr/settings', {
    method: 'PUT',
    headers: Object.assign({ 'Content-Type': 'application/json' }, header),
    body: JSON.stringify({ cdrBaseUrl: url })
  });
  const d = await r.json().catch(() => ({}));
  const note = document.getElementById('cdr-note');
  if (note) note.textContent = r.ok ? 'Saved.' : cdrErrorText(r, d);
  if (r.ok) document.getElementById('cdr-url').value = d.cdrBaseUrl;
}

async function generateCdrKey() {
  if (!window.confirm('This replaces the current key. CDR must be updated with the new key or the portal loses its CDR connection.')) return;
  const r = await fetch('/api/portal/cdr/key', {
    method: 'POST',
    headers: Object.assign({ 'Content-Type': 'application/json' }, header),
    body: '{}'
  });
  const d = await r.json().catch(() => ({}));
  if (r.ok) {
    const box = document.getElementById('cdr-key-box');
    if (box) box.hidden = false;
    const v = document.getElementById('cdr-key-value');
    if (v) v.value = d.key;
  } else {
    const note = document.getElementById('cdr-note');
    if (note) note.textContent = cdrErrorText(r, d);
  }
}

function copyCdrKey() {
  const v = document.getElementById('cdr-key-value');
  if (v && navigator.clipboard) navigator.clipboard.writeText(v.value);
}

const cdrStatusButton = document.getElementById('cdr-status-refresh');
if (cdrStatusButton) cdrStatusButton.addEventListener('click', refreshCdrStatus);
const cdrUrlButton = document.getElementById('cdr-url-save');
if (cdrUrlButton) cdrUrlButton.addEventListener('click', saveCdrUrl);
const cdrKeyButton = document.getElementById('cdr-generate-key');
if (cdrKeyButton) cdrKeyButton.addEventListener('click', generateCdrKey);
const cdrCopyButton = document.getElementById('cdr-key-copy');
if (cdrCopyButton) cdrCopyButton.addEventListener('click', copyCdrKey);
window.addEventListener('hashchange', () => {
  const box = document.getElementById('cdr-key-box');
  if (box) box.hidden = true;
  const v = document.getElementById('cdr-key-value');
  if (v) v.value = '';
});

async function loadCdrSettings() {
  try {
    const r = await fetch('/api/portal/cdr/settings');
    if (!r.ok) return;
    const d = await r.json();
    const el = document.getElementById('cdr-url');
    if (el) el.value = d.cdrBaseUrl || '';
  } catch (e) { /* the status line shows the problem */ }
}

loadCdrSettings();
refreshCdrStatus();

load();
