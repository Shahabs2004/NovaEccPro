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
}

async function save() {
  message("Saving...", false);
  const body = {
    emergencyGroupName: $("emergency-name").value.trim(),
    allowedDomainGroups: groups.map((g) => ({ name: g.name }))
  };

  const response = await fetch("/api/portal/access", {
    method: "PUT",
    headers: Object.assign({ "Content-Type": "application/json" }, header),
    body: JSON.stringify(body)
  });

  if (!response.ok) {
    const problem = await response.json().catch(() => ({ error: "The save did not work." }));
    message(problem.error || "The save did not work.", true);
    return;
  }

  const data = await response.json();
  groups = data.allowedDomainGroups || [];
  emergencyName = data.emergencyGroupName || "";
  emergencySid = data.emergencyGroupSid || "";
  render();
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

load();
