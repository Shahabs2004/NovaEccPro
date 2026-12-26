(() => {
    'use strict';

    const API_BASE = location.pathname.replace(/[^/]*$/, '');

    const state = {
        token: localStorage.getItem('nova.token') || '',
        tab: 'overview',
        settings: null,
        requests: [],
        expanded: new Set(),
        filter: '',
        live: true,
        tick: 0,
        contacts: { items: [], total: 0, page: 1, pageSize: 25, search: '', editingId: null, message: null, dirty: false },
        rules: { items: [], editingId: null, message: null }
    };

    const $ = (selector, root = document) => root.querySelector(selector);
    const $$ = (selector, root = document) => Array.from(root.querySelectorAll(selector));

    const escapeHtml = value => String(value ?? '').replace(/[&<>"']/g, character => ({
        '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;'
    }[character]));

    function toast(message, kind = 'info') {
        const element = $('#toast');
        element.textContent = message;
        element.className = `toast show ${kind}`;
        clearTimeout(element._timer);
        element._timer = setTimeout(() => { element.className = 'toast'; }, 4600);
    }

    async function api(path, options = {}) {
        const init = { ...options, headers: { ...(options.headers || {}) } };

        if (state.token) init.headers['X-Dashboard-Token'] = state.token;

        if (options.json !== undefined) {
            init.headers['Content-Type'] = 'application/json';
            init.body = JSON.stringify(options.json);
            init.method = options.method || 'POST';
        }

        const url = path.startsWith('http') ? path : API_BASE + String(path).replace(/^\/+/, '');
        const response = await fetch(url, init);
        const type = response.headers.get('content-type') || '';
        const payload = type.includes('json') ? await response.json() : await response.text();

        if (response.status === 401) {
            // The sign-in cookie expired or was dropped: go back to the password page.
            if (payload && payload.error === 'Sign in required.') {
                window.location.replace(API_BASE + 'login.html');
                throw new Error('unauthorized');
            }

            toast('Dashboard token required — enter it under SQL & Settings.', 'error');
            showTab('settings');
            throw new Error('unauthorized');
        }

        if (!response.ok) {
            throw new Error((payload && payload.message) || (payload && payload.error) || `Request failed (${response.status})`);
        }

        return payload;
    }

    const time = value => {
        const date = new Date(value);
        return Number.isNaN(date.getTime()) ? '—' : date.toLocaleTimeString([], { hour12: false });
    };

    const prettyXml = xml => xml ? xml.replace(/>\s*</g, '>\n<') : '(empty)';

    /* ---------------- tabs ---------------- */

    function showTab(name) {
        state.tab = name;

        $$('.tab').forEach(tab => tab.classList.toggle('active', tab.dataset.tab === name));
        $$('.panel').forEach(panel => panel.classList.toggle('active', panel.id === `panel-${name}`));

        if (name === 'settings') {
            loadStatus();
            if (!state.settings) loadSettings();
            loadPortalKeyStatus();
        }
        if (name === 'service') loadService();
        if (name === 'requests') loadRequests();
        if (name === 'numbers') loadContacts();
        if (name === 'rules') loadRules();
    }

    /* ---------------- status ---------------- */

    async function loadStatus() {
        try {
            const status = await api('api/status');
            const pill = $('#statusPill');

            pill.className = 'status-pill online';
            $('#statusText').textContent = status.isService ? 'Service running' : 'Console running';
            $('#appVersion').textContent = status.version;
            $('#modeChip').textContent = status.mode;

            const listenChip = $('#listenChip');
            if (listenChip) listenChip.textContent = `running on :${status.port}`;

            const stats = status.stats;
            const foundRate = stats.total ? Math.round((stats.found / stats.total) * 100) : 0;

            $('#statTotal').textContent = stats.total;
            $('#statTotalSub').textContent = `${stats.errors} error(s) this session`;
            $('#statFound').textContent = stats.found;
            $('#statFoundSub').textContent = `${foundRate}% hit rate · ${stats.notFound} without a name`;
            $('#statCache').textContent = stats.cacheHits;
            $('#statAvg').innerHTML = `${stats.averageMs}<small>ms</small>`;
            $('#statAvgSub').textContent = `last ${stats.lastMs} ms`;

            $('#endpointList').innerHTML = (status.endpoints || [])
                .map(url => `<div class="endpoint"><code>${escapeHtml(url)}</code>
                    <button class="btn btn-ghost btn-sm" data-copy="${escapeHtml(url)}">Copy</button></div>`)
                .join('') || '<span class="muted">No network endpoint detected.</span>';

            $('#dbServer').textContent = status.sql.server;
            $('#dbName').textContent = status.sql.database;
            $('#dbVersion').textContent = status.database.serverVersion || '—';
            $('#dbChecked').textContent = time(status.database.checkedAt);

            const dbChip = $('#dbChip');
            dbChip.className = `chip ${status.database.online ? 'chip-ok' : 'chip-error'}`;
            dbChip.textContent = status.database.online ? 'online' : 'offline';
            dbChip.title = status.database.message || '';

            const refresh = (status.cucm && status.cucm.directory) || {};
            const refreshLine = $('#cucmRefreshStatus');
            if (refreshLine) {
                if (!refresh.lastRefreshUtc) {
                    refreshLine.textContent = '—';
                    refreshLine.title = '';
                } else {
                    const parts = [time(refresh.lastRefreshUtc), refresh.result || '—', `${refresh.rows ?? 0} row(s)`];
                    if (refresh.reason) parts.push(refresh.reason);
                    refreshLine.textContent = parts.join(' · ');
                    refreshLine.title = refresh.reason || '';
                }
            }

            renderRecent();
        } catch (error) {
            $('#statusPill').className = 'status-pill offline';
            $('#statusText').textContent = error.message === 'unauthorized' ? 'Token required' : 'Offline';
        }
    }

    /* ---------------- requests ---------------- */

    async function loadRequests() {
        try {
            const payload = await api('api/requests');
            state.requests = (payload.items || []).filter(record => record?.callerNumber?.trim() && record.callerNumber.trim() !== '-');
            renderRequests();

            if (payload.stats) {
                const hc = $('#healthChecks');
                const lh = $('#lastHealthCheck');
                if (hc) hc.textContent = payload.stats.healthChecks ?? 0;
                if (lh) lh.textContent = payload.stats.lastHealthCheckUtc ? time(payload.stats.lastHealthCheckUtc) : 'never';
            }

            if (state.tab === 'overview') renderRecent();
        } catch (error) {
            if (error.message !== 'unauthorized') console.warn(error);
        }
    }

    function renderRecent() {
        const body = $('#recentBody');
        if (!body) return;

        const items = state.requests.slice(0, 8);

        if (!items.length) {
            body.innerHTML = '<tr><td colspan="6" class="empty">No requests yet. Point CUCM at the endpoint above or use the tester.</td></tr>';
            return;
        }

        body.innerHTML = items.map(record => {
            const chip = record.error ? 'chip-error'
                : record.action === 'reject' ? 'chip-error'
                : record.action === 'divert' ? 'chip-warn' : 'chip-ok';
            const label = record.error ? 'Error'
                : record.action === 'reject' ? 'Deny'
                : record.action === 'divert' ? 'Divert' : 'Permit';

            const callerName = (record.name && String(record.name).trim()) || 'Unknown';
            const calledName = (record.calledName && String(record.calledName).trim()) || 'Unknown';
            const recentNameText = callerName + ' → ' + calledName;            return `<tr>
                <td>${time(record.timeUtc)}</td>
                <td class="mono">${escapeHtml(record.callerNumber || '—')}</td>
                <td>${escapeHtml(recentNameText)}</td>
                <td><span class="chip ${chip}">${label}</span></td>
                <td class="num">${record.durationMs}</td>
                <td class="muted">${escapeHtml(record.remoteAddress)}</td>
            </tr>`;
        }).join('');
    }

    function renderRequests() {
        const body = $('#requestsBody');
        const wrap = body ? body.closest('.table-wrap') : null;
        const savedScrollTop = wrap ? wrap.scrollTop : 0;
        const savedScrollLeft = wrap ? wrap.scrollLeft : 0;
        const filter = state.filter.trim().toLowerCase();

        const items = state.requests.filter(record => {
            if (!filter) return true;
            return (record.callerNumber || '').toLowerCase().includes(filter)
                || (record.calledNumber || '').toLowerCase().includes(filter)
                || (record.transformedCalledNumber || '').toLowerCase().includes(filter)
                || (record.name || '').toLowerCase().includes(filter)
                || (record.calledName || '').toLowerCase().includes(filter);
        });

        if (!items.length) {
            body.innerHTML = `<tr><td colspan="8" class="empty">${filter ? 'No requests match this filter.' : 'No requests captured yet.'}</td></tr>`;
            if (wrap) { wrap.scrollTop = savedScrollTop; wrap.scrollLeft = savedScrollLeft; }
            return;
        }

        body.innerHTML = items.map(record => {
            const open = state.expanded.has(record.id);
            const chip = record.error ? 'chip-error'
                : record.action === 'reject' ? 'chip-error'
                : record.action === 'divert' ? 'chip-warn' : 'chip-ok';
            const label = record.error ? 'Error'
                : record.action === 'reject' ? 'Deny'
                : record.action === 'divert' ? 'Divert' : 'Permit';

            const pathParts = [record.callerNumber, record.calledNumber, record.transformedCalledNumber]
                .filter(value => value && String(value).trim())
                .map(value => String(value).trim());
            const uniquePath = pathParts.filter((value, index) => index === 0 || value !== pathParts[index - 1]);
            const pathText = uniquePath.length ? uniquePath.join(' → ') : '—';
            const callerName = (record.name && String(record.name).trim()) || 'Unknown';
            const calledName = (record.calledName && String(record.calledName).trim()) || 'Unknown';
            const nameText = callerName + ' → ' + calledName;
            const row = `<tr class="req-row ${open ? 'open' : ''}" data-id="${record.id}">
                <td class="num muted">${record.id}</td>
                <td>${time(record.timeUtc)}</td>
                <td class="mono">${escapeHtml(pathText)}</td>
                <td>${escapeHtml(nameText)}</td>
                <td><span class="chip ${chip}">${label}</span></td>
                <td class="num">${record.durationMs}</td>
                <td class="muted">${escapeHtml(record.remoteAddress)}${record.fromCache ? ' · cache' : ''}</td>
                <td class="chev">${open ? '▾' : '▸'}</td>
            </tr>`;

            if (!open) return row;

            return row + `<tr class="detail"><td colspan="8">
                ${record.error ? `<div class="error-line">${escapeHtml(record.error)}</div>` : ''}
                <div class="muted" style="margin-bottom:10px">
                    Decision <strong>${escapeHtml(record.decision)}</strong> · action <strong>${escapeHtml(record.action)}</strong>
                    · rule <strong>${escapeHtml(record.rule || 'default')}</strong>
                </div>
                <div class="xml-grid">
                    <div><h4>Request from CUCM (HTTP ${record.statusCode} answered)</h4><pre>${escapeHtml(prettyXml(record.requestXml))}</pre></div>
                    <div><h4>Answer sent</h4><pre>${escapeHtml(prettyXml(record.responseXml))}</pre></div>
                </div>
            </td></tr>`;
        }).join('');
        if (wrap) { wrap.scrollTop = savedScrollTop; wrap.scrollLeft = savedScrollLeft; }
    }

    /* ---------------- numbers database ---------------- */

    async function loadContacts() {
        const contacts = state.contacts;

        try {
            const query = new URLSearchParams({
                page: String(contacts.page),
                pageSize: String(contacts.pageSize)
            });
            if (contacts.search) query.set('search', contacts.search);

            const payload = await api(`api/contacts?${query}`);

            contacts.items = payload.items || [];
            contacts.total = payload.total || 0;
            contacts.page = payload.page || 1;
            contacts.pageSize = payload.pageSize || 25;
            contacts.message = payload.message || null;
            contacts.dirty = true;

            renderContacts();
        } catch (error) {
            if (error.message === 'unauthorized') return;
            contacts.items = [];
            contacts.total = 0;
            contacts.message = error.message;
            renderContacts();
        }
    }

    function renderContacts() {
        const body = $('#contactsBody');
        const contacts = state.contacts;

        if (!contacts.items.length) {
            const empty = contacts.message
                ? escapeHtml(contacts.message)
                : contacts.search ? 'No contacts match this search.' : 'No contacts yet — add one here or import a CSV.';

            body.innerHTML = `<tr><td colspan="5" class="empty">${empty}</td></tr>`;
        } else {
            body.innerHTML = contacts.items.map(contact => `<tr>
                <td class="num muted">${contact.id}</td>
                <td class="mono">${escapeHtml(contact.callerNumber)}</td>
                <td>${escapeHtml(contact.phoneName)}</td>
                <td class="muted">${escapeHtml(new Date(contact.updatedAt).toLocaleString())}</td>
                <td class="actions">
                    <button class="btn btn-ghost btn-sm" data-edit="${contact.id}">Edit</button>
                    <button class="btn btn-danger btn-sm" data-delete="${contact.id}">Delete</button>
                </td>
            </tr>`).join('');
        }

        const start = contacts.total ? (contacts.page - 1) * contacts.pageSize + 1 : 0;
        const end = Math.min(contacts.page * contacts.pageSize, contacts.total);

        $('#contactsPageInfo').textContent = `${start}–${end} of ${contacts.total}`;
        $('#btnContactsPrev').disabled = contacts.page <= 1;
        $('#btnContactsNext').disabled = end >= contacts.total;
    }

    function openContactForm(contact) {
        const contacts = state.contacts;
        contacts.editingId = contact ? contact.id : null;

        $('#contactForm').hidden = false;
        $('#contactNumber').value = contact ? contact.callerNumber : '';
        $('#contactName').value = contact ? contact.phoneName : '';
        $('#contactFormState').textContent = contact ? `Editing #${contact.id}` : 'New contact';
        $('#contactNumber').focus();
    }

    function closeContactForm() {
        state.contacts.editingId = null;
        $('#contactForm').hidden = true;
        $('#contactNumber').value = '';
        $('#contactName').value = '';
        $('#contactFormState').textContent = '';
    }

    async function saveContact() {
        const contacts = state.contacts;
        const number = $('#contactNumber').value.trim();
        const name = $('#contactName').value.trim();

        if (!number || !name) {
            toast('Both caller number and display name are required.', 'error');
            return;
        }

        const button = $('#btnContactSave');
        button.disabled = true;

        try {
            const path = contacts.editingId ? `api/contacts/${contacts.editingId}` : 'api/contacts';
            const method = contacts.editingId ? 'PUT' : 'POST';
            const result = await api(path, { method, json: { number, name } });

            toast(result.message, result.ok ? 'ok' : 'error');

            if (result.ok) {
                closeContactForm();
                await loadContacts();
                loadStatus();
            }
        } catch (error) {
            toast(error.message, 'error');
        } finally {
            button.disabled = false;
        }
    }

    async function deleteContact(id) {
        const contact = state.contacts.items.find(item => item.id === id);
        const label = contact ? `${contact.callerNumber} — ${contact.phoneName}` : `#${id}`;

        if (!window.confirm(`Delete ${label}?`)) return;

        try {
            const result = await api(`api/contacts/${id}`, { method: 'DELETE' });
            toast(result.message, result.ok ? 'ok' : 'error');

            if (result.ok) {
                if (state.contacts.editingId === id) closeContactForm();
                await loadContacts();
                loadStatus();
            }
        } catch (error) {
            toast(error.message, 'error');
        }
    }

    /* ---------------- routing rules ---------------- */

    async function loadRules() {
        try {
            const payload = await api('api/rules');
            state.rules.items = payload.items || [];
            state.rules.message = payload.message || null;
            renderRules();
        } catch (error) {
            if (error.message === 'unauthorized') return;
            state.rules.items = [];
            state.rules.message = error.message;
            renderRules();
        }
    }

    function describeRule(rule) {
        const field = rule.matchOn === 'called' ? 'called' : 'caller';
        return `${field} ${rule.matchType} ${rule.pattern}`;
    }

    function renderRules() {
        const body = $('#rulesBody');
        const rules = state.rules.items;

        if (!rules.length) {
            body.innerHTML = `<tr><td colspan="7" class="empty">${state.rules.message ? escapeHtml(state.rules.message) : 'No rules yet — every call follows the default action.'}</td></tr>`;
        } else {
            body.innerHTML = rules.map(rule => {
                const chip = rule.action === 'deny' ? 'chip-error' : rule.action === 'divert' ? 'chip-warn' : 'chip-ok';
                const target = rule.action === 'divert'
                    ? `&rarr; ${escapeHtml(rule.destination || '(none)')}`
                    : rule.action === 'deny' ? 'reject' : 'route normally';
                const extras = [rule.reason, rule.announcementId ? 'ann ' + rule.announcementId : null, rule.resetHistory]
                    .filter(Boolean).map(escapeHtml).join(' · ');

                return `<tr>
                    <td class="num">${rule.priority}</td>
                    <td>${escapeHtml(rule.name)}</td>
                    <td class="mono">${escapeHtml(describeRule(rule))}</td>
                    <td><span class="chip ${chip}">${escapeHtml(rule.action)}</span></td>
                    <td class="muted">${target}${extras ? ' · ' + extras : ''}</td>
                    <td>${rule.enabled ? 'yes' : '<span class="muted">no</span>'}</td>
                    <td class="actions">
                        <button class="btn btn-ghost btn-sm" data-rule-edit="${rule.id}">Edit</button>
                        <button class="btn btn-danger btn-sm" data-rule-delete="${rule.id}">Delete</button>
                    </td>
                </tr>`;
            }).join('');
        }

        $('#rulesSummary').textContent =
            `${rules.filter(rule => rule.enabled).length} enabled of ${rules.length} rule(s); lowest priority is evaluated first.`;
    }

    function openRuleForm(rule) {
        state.rules.editingId = rule ? rule.id : null;

        $('#ruleForm').hidden = false;
        $('#ruleName').value = rule ? rule.name : '';
        $('#rulePriority').value = rule ? rule.priority : 100;
        $('#ruleMatchOn').value = rule ? rule.matchOn : 'caller';
        $('#ruleMatchType').value = rule ? rule.matchType : 'wildcard';
        $('#rulePattern').value = rule ? rule.pattern : '';
        $('#ruleAction').value = rule ? rule.action : 'permit';
        $('#ruleDestination').value = rule?.destination || '';
        $('#ruleReason').value = rule?.reason || '';
        $('#ruleAnnouncement').value = rule?.announcementId || '';
        $('#ruleReset').value = rule?.resetHistory || '';
        $('#ruleModifyCalling').value = rule?.modifyCallingNumber || '';
        $('#ruleEnabled').checked = rule ? rule.enabled : true;
        $('#ruleFormState').textContent = rule ? `Editing #${rule.id}` : 'New rule';
        $('#ruleName').focus();
    }

    function closeRuleForm() {
        state.rules.editingId = null;
        $('#ruleForm').hidden = true;
        $('#ruleFormState').textContent = '';
    }

    async function saveRule() {
        const payload = {
            name: $('#ruleName').value.trim(),
            priority: Number($('#rulePriority').value || 100),
            enabled: $('#ruleEnabled').checked,
            matchOn: $('#ruleMatchOn').value,
            matchType: $('#ruleMatchType').value,
            pattern: $('#rulePattern').value.trim(),
            action: $('#ruleAction').value,
            destination: $('#ruleDestination').value.trim(),
            reason: $('#ruleReason').value.trim(),
            announcementId: $('#ruleAnnouncement').value.trim(),
            resetHistory: $('#ruleReset').value || null,
            modifyCallingNumber: $('#ruleModifyCalling').value.trim()
        };

        if (!payload.name || !payload.pattern) {
            toast('Rule name and pattern are required.', 'error');
            return;
        }

        const button = $('#btnRuleSave');
        button.disabled = true;

        try {
            const editing = state.rules.editingId;
            const result = await api(editing ? `api/rules/${editing}` : 'api/rules', {
                method: editing ? 'PUT' : 'POST',
                json: payload
            });

            toast(result.message, result.ok ? 'ok' : 'error');

            if (result.ok) {
                closeRuleForm();
                await loadRules();
                loadStatus();
            }
        } catch (error) {
            toast(error.message, 'error');
        } finally {
            button.disabled = false;
        }
    }

    async function deleteRule(id) {
        const rule = state.rules.items.find(item => item.id === id);
        if (!window.confirm(`Delete rule ${rule ? rule.name : '#' + id}?`)) return;

        try {
            const result = await api(`api/rules/${id}`, { method: 'DELETE' });
            toast(result.message, result.ok ? 'ok' : 'error');

            if (result.ok) {
                if (state.rules.editingId === id) closeRuleForm();
                await loadRules();
            }
        } catch (error) {
            toast(error.message, 'error');
        }
    }

    /* ---------------- settings ---------------- */

    async function loadSettings() {
        try {
            state.settings = await api('api/settings');
            fillForm(state.settings);

            const passwordSet = state.settings.sql.passwordSet;
            $('#pwState').textContent = passwordSet ? '— a password is saved' : '— none saved';
        } catch (error) {
            if (error.message !== 'unauthorized') toast(error.message, 'error');
        }
    }

    const readPath = (object, path) => path.split('.').reduce((current, key) => current?.[key], object);

    function fillForm(settings) {
        $$('[data-path]').forEach(element => {
            const value = readPath(settings, element.dataset.path);
            if (element.type === 'checkbox') element.checked = Boolean(value);
            else element.value = value ?? '';
        });

        $('#clearPassword').checked = false;
        const passwordInput = $('[data-path="sql.password"]');
        if (passwordInput) passwordInput.value = '';

        $('#clearAxlPassword').checked = false;
        const axlPasswordInput = $('[data-path="cucm.axlPassword"]');
        if (axlPasswordInput) axlPasswordInput.value = '';

        $('#clearUdsPassword').checked = false;
        const udsPasswordInput = $('[data-path="cucm.udsPassword"]');
        if (udsPasswordInput) udsPasswordInput.value = '';

        // The dashboard password is write-only: the server never sends it back.
        const dashboardPassword = $('[data-path="security.dashboardPassword"]');
        if (dashboardPassword) {
            dashboardPassword.value = '';
            dashboardPassword.placeholder = settings.security?.dashboardPasswordSet
                ? 'Saved — leave blank to keep it'
                : 'Not set — using the built-in default';
        }

        // AXL/UDS passwords are write-only: the server never sends them back.
        const axlPassword = $('[data-path="cucm.axlPassword"]');
        if (axlPassword) {
            axlPassword.value = '';
            axlPassword.placeholder = settings.cucm?.axlPasswordSet
                ? 'Saved — leave blank to keep it'
                : 'Not set';
        }

        const udsPassword = $('[data-path="cucm.udsPassword"]');
        if (udsPassword) {
            udsPassword.value = '';
            udsPassword.placeholder = settings.cucm?.udsPasswordSet
                ? 'Saved — leave blank to keep it'
                : 'Not set';
        }

        // Show defaults for new fields when not present in saved settings.
        if (settings.cucm) {
            if (!settings.cucm.axlQuery) {
                const axlQuery = $('[data-path="cucm.axlQuery"]');
                if (axlQuery) axlQuery.value = '';
            }
            if (!settings.cucm.didMappings) {
                const didMappings = $('[data-path="cucm.didMappings"]');
                if (didMappings) didMappings.value = '';
            }
        }
    }

    async function loadPortalKeyStatus() {
        const status = $('#portalKeyStatus');
        const input = $('#portalKeyInput');
        const note = $('#portalKeyNote');
        const saveBtn = $('#btnPortalKeySave');
        const clearBtn = $('#btnPortalKeyClear');

        try {
            const response = await fetch(API_BASE + 'api/portal/key', { credentials: 'same-origin' });
            if (response.status === 401) {
                // Not signed in; treat like the rest of the dashboard (redirect handled elsewhere).
                if (status) status.textContent = 'Not set';
                return;
            }
            if (response.status === 403) {
                // Opened through the portal: keep controls disabled with the note.
                if (status) status.textContent = 'Set';
                if (input) { input.disabled = true; input.placeholder = 'Managed by ECC'; }
                if (saveBtn) saveBtn.disabled = true;
                if (clearBtn) clearBtn.disabled = true;
                if (note) note.textContent = 'Opened through the portal. The portal key can only be changed from this ECC page with a real dashboard session.';
                return;
            }
            if (!response.ok) throw new Error('failed');
            const data = await response.json();
            if (status) status.textContent = data.set ? 'Set' : 'Not set';
            if (input) input.disabled = false;
            if (saveBtn) saveBtn.disabled = false;
            if (clearBtn) clearBtn.disabled = false;
            if (note) note.textContent = 'Paste the key shown once on the Nova Portal page. ECC keeps only a hash. It can only be changed from this ECC page.';
        } catch (error) {
            if (note) note.textContent = 'Could not load portal key status.';
        }
    }

    async function savePortalKey() {
        const input = $('#portalKeyInput');
        const value = input ? input.value.trim() : '';
        try {
            const response = await fetch(API_BASE + 'api/portal/key', {
                method: 'POST',
                credentials: 'same-origin',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify({ key: value })
            });
            if (!response.ok) {
                const payload = await response.json().catch(() => ({}));
                throw new Error(payload.message || 'Save failed');
            }
            if (input) input.value = '';
            await loadPortalKeyStatus();
            toast('Portal key saved.', 'ok');
        } catch (error) {
            toast(error.message || 'Save failed', 'error');
        }
    }

    async function clearPortalKey() {
        try {
            const response = await fetch(API_BASE + 'api/portal/key', { method: 'DELETE', credentials: 'same-origin' });
            if (!response.ok) throw new Error('Clear failed');
            await loadPortalKeyStatus();
            toast('Portal key cleared.', 'ok');
        } catch (error) {
            toast(error.message || 'Clear failed', 'error');
        }
    }

    function collectForm() {
        const dto = JSON.parse(JSON.stringify(state.settings || {}));

        $$('[data-path]').forEach(element => {
            const keys = element.dataset.path.split('.');
            let target = dto;

            for (let index = 0; index < keys.length - 1; index++) {
                if (!target[keys[index]]) target[keys[index]] = {};
                target = target[keys[index]];
            }

            let value;
            if (element.type === 'checkbox') value = element.checked;
            else if (element.type === 'number') value = Number(element.value);
            else value = element.value;

            target[keys[keys.length - 1]] = value;
        });

        dto.sql.clearPassword = $('#clearPassword').checked;
        dto.cucm.clearAxlPassword = $('#clearAxlPassword').checked;
        dto.cucm.clearUdsPassword = $('#clearUdsPassword').checked;

        // Ensure the cucm object exists in the DTO.
        if (!dto.cucm) dto.cucm = {};

        return dto;
    }

    async function saveSettings() {
        const button = $('#btnSave');
        button.disabled = true;

        try {
            const dto = collectForm();

            if (dto.security.dashboardToken) {
                state.token = dto.security.dashboardToken;
                localStorage.setItem('nova.token', state.token);
            }

            const result = await api('api/settings', { json: dto });
            state.settings = await api('api/settings');
            fillForm(state.settings);

            $('#saveState').textContent = result.message;
            toast(result.message, 'ok');
            loadStatus();
        } catch (error) {
            if (error.message !== 'unauthorized') toast(error.message, 'error');
        } finally {
            button.disabled = false;
        }
    }

    async function testConnection() {
        const button = $('#btnTestConn');
        button.disabled = true;

        try {
            const result = await api('api/settings/test', { json: collectForm() });
            toast(result.message, result.ok ? 'ok' : 'error');
        } catch (error) {
            toast(error.message, 'error');
        } finally {
            button.disabled = false;
        }
    }

    async function initDatabase() {
        try {
            const result = await api('api/database/initialize', { method: 'POST', json: {} });
            toast(result.message, result.ok ? 'ok' : 'error');
            loadStatus();
        } catch (error) {
            toast(error.message, 'error');
        }
    }

    /* ---------------- tools ---------------- */

    async function runLookup() {
        const number = $('#testNumber').value.trim();
        const called = $('#testCalled').value.trim();
        const box = $('#lookupResult');

        if (!number) {
            toast('Enter a caller number first.', 'error');
            return;
        }

        try {
            const result = await api('api/lookup', { json: { number, called } });
            const isDeny = result.action === 'reject';
            const isDivert = result.action === 'divert';

            box.className = `result-box ${isDeny ? 'bad' : 'ok'}`;

            const outcome = isDeny
                ? 'Deny — the call is rejected'
                : isDivert
                    ? `Divert → ${escapeHtml(result.destination || '(no destination)')}`
                    : `Permit — routes normally${result.name ? ` as “${escapeHtml(result.name)}”` : ''}`;

            box.innerHTML = `
                <div><strong>${escapeHtml(result.number)}</strong>
                    ${called ? `&rarr; ${escapeHtml(called)}` : ''} : <strong>${outcome}</strong></div>
                <div class="muted" style="margin-top:6px">
                    Decision ${escapeHtml(result.decision)} · rule ${escapeHtml(result.rule || 'default')}
                    ${result.fromCache ? ' · name from cache' : ''}
                    ${result.error ? ` · <span class="text-error">${escapeHtml(result.error)}</span>` : ''}
                </div>
                <pre>${escapeHtml(result.responseXml)}</pre>`;
        } catch (error) {
            box.className = 'result-box bad';
            box.textContent = error.message;
        }
    }

    async function resolveCucmNumber() {
        const input = $('#cucmResolveNumber');
        const box = $('#cucmResolveResult');
        const number = input.value.trim();

        if (!number) {
            toast('Enter a number first.', 'error');
            return;
        }

        box.className = 'result-box muted';
        box.textContent = 'Resolving…';

        try {
            // The /api/cucm/resolve endpoint is MapGet and expects the number as a query
            // parameter, not a JSON body.  Pass it directly in the URL.
            const result = await api(`api/cucm/resolve?number=${encodeURIComponent(number)}`);

            if (!result.ok) {
                box.className = 'result-box bad';
                box.textContent = result.message || 'Resolution failed.';
                return;
            }

            const normalized = result.normalized || number;
            const source = result.source || '—';
            const matchedField = result.matchedField || '—';
            const name = result.name || null;
            const elapsed = result.elapsedMs != null ? `${result.elapsedMs} ms` : '—';

            const rawName = result.rawName != null ? result.rawName : null;
            const nameHtml = name
                ? (rawName && rawName !== name
                    ? `<span class="chip chip-ok">${escapeHtml(name)}</span> <span class="muted">(raw: ${escapeHtml(rawName)})</span>`
                    : `<span class="chip chip-ok">${escapeHtml(name)}</span>`)
                : `<span class="muted">${escapeHtml(normalized)} (no name found)</span>`;

            box.className = 'result-box ok';
            box.innerHTML = `
                <div><strong>${escapeHtml(number)}</strong> → normalized <strong>${escapeHtml(normalized)}</strong></div>
                <div style="margin-top:6px">
                    Source: ${escapeHtml(source)} · matched field: ${escapeHtml(matchedField)}<br>
                    Name: ${nameHtml} · ${escapeHtml(elapsed)}
                </div>`;
        } catch (error) {
            box.className = 'result-box bad';
            box.textContent = error.message;
        }
    }

    async function importContacts() {
        const input = $('#importFile');
        const box = $('#importResult');
        const file = input.files && input.files[0];

        if (!file) {
            toast('Choose a CSV file first.', 'error');
            return;
        }

        const button = $('#btnImport');
        button.disabled = true;
        box.className = 'result-box muted';
        box.textContent = 'Importing…';

        try {
            const form = new FormData();
            form.append('file', file);

            const response = await fetch(API_BASE + 'api/import', {
                method: 'POST',
                body: form,
                headers: state.token ? { 'X-Dashboard-Token': state.token } : {}
            });

            const result = await response.json();

            box.className = `result-box ${result.ok ? 'ok' : 'bad'}`;
            box.textContent = result.message || (result.ok ? 'Import finished.' : 'Import failed.');
            if (result.ok && result.duplicates) box.textContent += ` (${result.duplicates} duplicate number(s) in file)`;
            if (result.ok) {
                toast(result.message, 'ok');
                loadRequests();
                loadStatus();
                if (state.contacts.dirty) loadContacts();
            }
        } catch (error) {
            box.className = 'result-box bad';
            box.textContent = error.message;
        } finally {
            button.disabled = false;
            input.value = '';
        }
    }

    /* ---------------- service ---------------- */

    async function loadService() {
        try {
            const info = await api('api/service');
            const chip = $('#serviceChip');

            chip.className = `chip ${info.installed ? (info.state === 'RUNNING' ? 'chip-ok' : 'chip-warn') : ''}`;
            chip.textContent = info.installed ? info.state.toLowerCase() : 'not installed';

            $('#serviceName').textContent = `${info.displayName} · ${info.serviceName}`;
            $('#serviceProcess').textContent = info.runningAsService ? 'running as a Windows Service' : 'console session';
            $('#serviceElevated').textContent = info.elevated ? 'yes' : 'no — install needs elevated rights';

            const running = info.installed && info.state === 'RUNNING';
            $('#btnServiceStart').disabled = !info.installed || running;
            $('#btnServiceStop').disabled = !running;
            $('#btnServiceRestart').disabled = !running;
        } catch (error) {
            if (error.message !== 'unauthorized') toast(error.message, 'error');
        }
    }

    async function serviceAction(action) {
        const box = $('#serviceResult');
        box.className = 'result-box muted';
        box.textContent = 'Working…';

        try {
            const result = await api(`api/service/${action}`, { method: 'POST', json: {} });
            box.className = `result-box ${result.ok ? 'ok' : 'bad'}`;
            box.textContent = result.message || 'Done.';
            loadService();
            loadStatus();
        } catch (error) {
            box.className = 'result-box bad';
            box.textContent = error.message;
        }
    }

    /* ---------------- wiring ---------------- */

    document.addEventListener('DOMContentLoaded', () => {
        $$('.tab').forEach(tab => tab.addEventListener('click', () => showTab(tab.dataset.tab)));
        $$('[data-goto]').forEach(button => button.addEventListener('click', () => showTab(button.dataset.goto)));

        // Day/night theme: the badge in the header flips it, and the choice survives a reload.
        const themeRoot = document.documentElement;
        const themeToggle = $('#themeToggle');

        const applyTheme = (theme, persist) => {
            themeRoot.dataset.theme = theme;

            if (persist) {
                try {
                    localStorage.setItem('nova.theme', theme);
                } catch (error) {
                    // Private mode can refuse storage; the theme still applies to this page.
                }
            }

            if (!themeToggle) return;

            const light = theme === 'light';
            const label = light ? 'Switch to night theme' : 'Switch to day theme';
            themeToggle.setAttribute('aria-pressed', String(light));
            themeToggle.title = label;
            themeToggle.setAttribute('aria-label', label);
        };

        applyTheme(themeRoot.dataset.theme === 'light' ? 'light' : 'dark', false);

        themeToggle?.addEventListener('click', () => {
            applyTheme(themeRoot.dataset.theme === 'light' ? 'dark' : 'light', true);
        });

        // Sign out: drop the server session cookie, then show the password page.
        $('#btnSignOut')?.addEventListener('click', async () => {
            try {
                await fetch(API_BASE + 'api/logout', { method: 'POST', credentials: 'same-origin' });
            } catch (error) {
                // The cookie is cleared server-side when the request lands; leave anyway.
            }

            window.location.replace(API_BASE + 'login.html');
        });

        $('#requestsBody').addEventListener('click', event => {
            const row = event.target.closest('tr.req-row');
            if (!row) return;

            const id = Number(row.dataset.id);
            if (state.expanded.has(id)) state.expanded.delete(id);
            else state.expanded.add(id);

            renderRequests();
        });

        document.addEventListener('click', event => {
            const button = event.target.closest('[data-copy]');
            if (!button) return;

            navigator.clipboard?.writeText(button.dataset.copy)
                .then(() => toast('Endpoint copied.', 'ok'))
                .catch(() => toast('Copy failed.', 'error'));
        });

        $('#autoRefresh').addEventListener('change', event => {
            state.live = event.target.checked;
        });

        $('#requestFilter').addEventListener('input', event => {
            state.filter = event.target.value;
            renderRequests();
        });

        $('#btnRuleNew').addEventListener('click', () => openRuleForm(null));
        $('#btnRuleSave').addEventListener('click', saveRule);
        $('#btnRuleCancel').addEventListener('click', closeRuleForm);
        $('#btnRuleRefresh').addEventListener('click', loadRules);

        $('#rulesBody').addEventListener('click', event => {
            const editButton = event.target.closest('[data-rule-edit]');
            if (editButton) {
                const rule = state.rules.items.find(item => item.id === Number(editButton.dataset.ruleEdit));
                if (rule) openRuleForm(rule);
                return;
            }

            const deleteButton = event.target.closest('[data-rule-delete]');
            if (deleteButton) deleteRule(Number(deleteButton.dataset.ruleDelete));
        });

        $('#btnContactNew').addEventListener('click', () => openContactForm(null));
        $('#btnContactSave').addEventListener('click', saveContact);
        $('#btnContactCancel').addEventListener('click', closeContactForm);
        $('#btnContactRefresh').addEventListener('click', loadContacts);
        $('#btnContactNormalize').addEventListener('click', async () => {
            try {
                const result = await api('api/contacts/normalize', { method: 'POST', json: {} });
                toast(result.message, 'ok');
                if (state.contacts.dirty) loadContacts();
            } catch (error) {
                toast(error.message, 'error');
            }
        });

        $('#btnContactsPrev').addEventListener('click', () => {
            if (state.contacts.page > 1) {
                state.contacts.page--;
                loadContacts();
            }
        });
        $('#btnContactsNext').addEventListener('click', () => {
            state.contacts.page++;
            loadContacts();
        });

        let searchTimer;
        $('#contactSearch').addEventListener('input', event => {
            clearTimeout(searchTimer);
            searchTimer = setTimeout(() => {
                state.contacts.search = event.target.value.trim();
                state.contacts.page = 1;
                loadContacts();
            }, 300);
        });

        $('#contactsBody').addEventListener('click', event => {
            const editButton = event.target.closest('[data-edit]');
            if (editButton) {
                const contact = state.contacts.items.find(item => item.id === Number(editButton.dataset.edit));
                if (contact) openContactForm(contact);
                return;
            }

            const deleteButton = event.target.closest('[data-delete]');
            if (deleteButton) deleteContact(Number(deleteButton.dataset.delete));
        });

        $('#contactNumber').addEventListener('keydown', event => {
            if (event.key === 'Enter') saveContact();
        });
        $('#contactName').addEventListener('keydown', event => {
            if (event.key === 'Enter') saveContact();
            if (event.key === 'Escape') closeContactForm();
        });

        $('#btnReload').addEventListener('click', loadRequests);
        $('#btnClear').addEventListener('click', async () => {
            await api('api/requests/clear', { method: 'POST', json: {} });
            state.expanded.clear();
            await loadRequests();
            toast('History cleared.', 'ok');
        });

        $('#btnSave').addEventListener('click', saveSettings);
        $('#btnPortalKeySave')?.addEventListener('click', savePortalKey);
        $('#btnPortalKeyClear')?.addEventListener('click', clearPortalKey);
        $('#btnTestConn').addEventListener('click', testConnection);
        $('#btnInitDb').addEventListener('click', initDatabase);
        $('#btnDbInit').addEventListener('click', initDatabase);
        $('#btnLookup').addEventListener('click', runLookup);
        $('#testNumber').addEventListener('keydown', event => {
            if (event.key === 'Enter') runLookup();
        });

        $('#btnCucmResolve').addEventListener('click', resolveCucmNumber);
        $('#cucmResolveNumber').addEventListener('keydown', event => {
            if (event.key === 'Enter') resolveCucmNumber();
        });

        $('#btnAxlTest').addEventListener('click', async () => {
            const box = $('#cucmResolveResult');
            box.className = 'result-box muted';
            box.textContent = 'Testing AXL…';

            try {
                // Build a CucmDto from the form, using the freshly typed password.
                const form = collectForm();
                const dto = {
                    axlEnabled: form.cucm.axlEnabled,
                    axlHost: form.cucm.axlHost,
                    axlPort: form.cucm.axlPort,
                    axlVersion: form.cucm.axlVersion,
                    axlUser: form.cucm.axlUser,
                    axlPassword: form.cucm.axlPassword || '',
                    axlPasswordSet: !!form.cucm.axlPassword,
                    axlTimeoutSeconds: form.cucm.axlTimeoutSeconds,
                    axlQuery: form.cucm.axlQuery || '',
                    tlsValidateCertificates: form.cucm.tlsValidateCertificates,
                    tlsTrustedThumbprint: form.cucm.tlsTrustedThumbprint || ''
                };
                const result = await api('api/cucm/axl/test', { json: dto });
                box.className = `result-box ${result.ok ? 'ok' : 'bad'}`;
                box.textContent = result.message || (result.ok ? 'AXL test passed.' : 'AXL test failed.');
            } catch (error) {
                box.className = 'result-box bad';
                box.textContent = error.message;
            }
        });

        $('#btnAxlResetQuery').addEventListener('click', () => {
            const queryInput = $('[data-path="cucm.axlQuery"]');
            if (queryInput) queryInput.value = NovaEccPro.CucmDefaultQuery;
            toast('AXL query reset to default.', 'info');
        });

        $('#btnAxlRefresh').addEventListener('click', async () => {
            const box = $('#cucmResolveResult');
            box.className = 'result-box muted';
            box.textContent = 'Refreshing AXL directory…';

            try {
                const result = await api('api/cucm/axl/refresh', { method: 'POST', json: {} });
                box.className = `result-box ${result.ok ? 'ok' : 'bad'}`;
                box.textContent = result.message || (result.ok ? 'AXL directory refreshed.' : 'Refresh failed.');
            } catch (error) {
                box.className = 'result-box bad';
                box.textContent = error.message;
            }

            loadStatus();
        });

        $('#btnUdsTest').addEventListener('click', async () => {
            const box = $('#cucmResolveResult');
            box.className = 'result-box muted';
            box.textContent = 'Testing UDS…';

            try {
                const form = collectForm();
                const dto = {
                    udsEnabled: form.cucm.udsEnabled,
                    udsHost: form.cucm.udsHost,
                    udsPort: form.cucm.udsPort || 8443,
                    udsUser: form.cucm.udsUser || '',
                    udsPassword: form.cucm.udsPassword || '',
                    udsPasswordSet: !!form.cucm.udsPassword,
                    udsTimeoutSeconds: form.cucm.udsTimeoutSeconds,
                    tlsValidateCertificates: form.cucm.tlsValidateCertificates,
                    tlsTrustedThumbprint: form.cucm.tlsTrustedThumbprint || ''
                };
                const result = await api('api/cucm/uds/test', { json: dto });
                box.className = `result-box ${result.ok ? 'ok' : 'bad'}`;
                box.textContent = result.message || (result.ok ? 'UDS test passed.' : 'UDS test failed.');
            } catch (error) {
                box.className = 'result-box bad';
                box.textContent = error.message;
            }
        });

        $('#btnImport').addEventListener('click', importContacts);
        $('#btnServiceStart').addEventListener('click', () => serviceAction('start'));
        $('#btnServiceStop').addEventListener('click', () => serviceAction('stop'));
        $('#btnServiceRestart').addEventListener('click', () => serviceAction('restart'));
        $('#btnInstall').addEventListener('click', () => serviceAction('install'));
        $('#btnUninstall').addEventListener('click', () => serviceAction('uninstall'));
        $('#btnServiceRefresh').addEventListener('click', loadService);

        loadStatus();
        loadRequests();

        setInterval(() => {
            if (document.hidden) return;
            state.tick++;

            if (state.live && (state.tab === 'overview' || state.tab === 'requests')) {
                loadRequests();
                if (state.tick % 3 === 0) loadStatus();
            }
        }, 2500);
    });
})();
