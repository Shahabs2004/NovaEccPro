(function () {
    'use strict';

    var STORAGE_KEY = 'nova.theme';

    function applyTheme(theme, persist) {
        var root = document.documentElement;
        if (theme !== 'light' && theme !== 'dark') theme = 'dark';
        root.dataset.theme = theme;

        if (persist) {
            try { localStorage.setItem(STORAGE_KEY, theme); } catch (error) { /* private mode */ }
        }

        var toggle = document.getElementById('themeToggle');
        if (!toggle) return;

        var light = theme === 'light';
        var label = light ? 'Switch to night theme' : 'Switch to day theme';
        toggle.setAttribute('aria-pressed', String(light));
        toggle.title = label;
        toggle.setAttribute('aria-label', label);
    }

    // Blocking restore: runs as soon as this script is parsed in <head>.
    try {
        var saved = localStorage.getItem(STORAGE_KEY);
        if (saved === 'light' || saved === 'dark') {
            document.documentElement.dataset.theme = saved;
        } else {
            document.documentElement.dataset.theme = 'dark';
        }
    } catch (error) {
        document.documentElement.dataset.theme = 'dark';
    }
    if (!document.documentElement.dataset.theme) {
        document.documentElement.dataset.theme = 'dark';
    }

    function initToggle() {
        var toggle = document.getElementById('themeToggle');
        if (!toggle || toggle._novaThemeBound) return;
        toggle._novaThemeBound = true;
        applyTheme(document.documentElement.dataset.theme === 'light' ? 'light' : 'dark', false);
        toggle.addEventListener('click', function () {
            applyTheme(document.documentElement.dataset.theme === 'light' ? 'dark' : 'light', true);
        });
    }

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', initToggle);
    } else {
        initToggle();
    }

    // Keep tabs, frames and the portal in sync with the same key.
    window.addEventListener('storage', function (event) {
        if (event.key !== STORAGE_KEY) return;
        if (event.newValue === 'light' || event.newValue === 'dark') {
            applyTheme(event.newValue, false);
        }
    });
})();
