// Açık / koyu tema. <head> içinde, sayfa çizilmeden önce yüklenir (yanıp sönme olmasın).
// Seçim bu tarayıcıda saklanır; seçim yoksa işletim sisteminin tercihi kullanılır.
(function () {
    'use strict';

    var KEY = 'fv-theme';

    function stored() {
        try { return localStorage.getItem(KEY); } catch (e) { return null; }
    }

    function preferred() {
        var s = stored();
        if (s === 'light' || s === 'dark') return s;
        return window.matchMedia && window.matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light';
    }

    function apply(theme) {
        document.documentElement.setAttribute('data-bs-theme', theme);
        var icon = document.querySelector('#fvThemeToggle use');
        if (icon) icon.setAttribute('href', '/img/icons.svg#i-' + (theme === 'dark' ? 'sun' : 'moon'));
        var btn = document.getElementById('fvThemeToggle');
        if (btn) btn.setAttribute('aria-label', theme === 'dark' ? 'Açık temaya geç' : 'Koyu temaya geç');
        // Grafikler (dashboard.js) renklerini yeniler.
        document.dispatchEvent(new CustomEvent('fv:theme', { detail: theme }));
    }

    apply(preferred());

    document.addEventListener('DOMContentLoaded', function () {
        apply(preferred());
        var btn = document.getElementById('fvThemeToggle');
        if (!btn) return;
        btn.addEventListener('click', function () {
            var next = document.documentElement.getAttribute('data-bs-theme') === 'dark' ? 'light' : 'dark';
            try { localStorage.setItem(KEY, next); } catch (e) { /* gizli pencere: yalnızca bu sayfa için */ }
            apply(next);
        });
    });
})();
