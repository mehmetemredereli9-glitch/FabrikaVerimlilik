// Canlı ekran (SignalR). Sunucu bir vardiya kapanışı, duruş / fire kaydı ya da kilit değişikliği
// kaydettiğinde açık olan tüm ekranlara olay gönderir:
//  • Her ekranda sağ altta kısa bir bildirim çıkar.
//  • Dashboard'da içerik sayfa yenilenmeden güncellenir ve değişen kartlar kısa süre vurgulanır.
//  • Form içeren diğer ekranlar kendiliğinden yenilenmez (yazılan veri kaybolmasın); bildirimde
//    "Yenile" düğmesi çıkar.
// Bağlantı koparsa kendiliğinden yeniden bağlanır; üst çubuktaki nokta bağlantı durumunu gösterir.
(function () {
    'use strict';

    var indicator = document.getElementById('fvLive');
    var toasts = document.getElementById('fvToasts');
    if (!window.signalR || !indicator || !toasts) return;

    var STATES = {
        connecting: 'Bağlanıyor…',
        live: 'Canlı: değişiklikler anında görünür',
        offline: 'Canlı bağlantı yok: yeniden deneniyor'
    };

    function setState(state) {
        indicator.setAttribute('data-state', state);
        indicator.setAttribute('title', STATES[state]);
        var label = indicator.querySelector('.fv-live-text');
        if (label) label.textContent = state === 'live' ? 'Canlı' : state === 'connecting' ? 'Bağlanıyor' : 'Çevrimdışı';
    }

    var isDashboard = function () { return !!document.getElementById('dashboardData'); };

    // ---- Bildirim ----
    function showToast(update) {
        var toast = document.createElement('div');
        toast.className = 'toast fv-toast fv-toast-' + (update.severity || 'info');
        toast.setAttribute('role', 'status');
        toast.setAttribute('aria-live', 'polite');
        toast.setAttribute('aria-atomic', 'true');

        var body = document.createElement('div');
        body.className = 'toast-body d-flex gap-2 align-items-start';

        var dot = document.createElement('span');
        dot.className = 'fv-toast-dot';
        dot.setAttribute('aria-hidden', 'true');

        var text = document.createElement('div');
        text.className = 'flex-grow-1 min-w-0';
        var title = document.createElement('div');
        title.className = 'fw-semibold';
        title.textContent = update.title;      // textContent: sunucudan gelen metin HTML olarak yorumlanmaz
        var detail = document.createElement('div');
        detail.className = 'small text-body-secondary text-break';
        detail.textContent = update.detail;
        text.append(title, detail);

        if (!isDashboard()) {
            var reload = document.createElement('button');
            reload.type = 'button';
            reload.className = 'btn btn-link btn-sm p-0 mt-1 fv-toast-action';
            reload.textContent = 'Sayfayı yenile';
            reload.addEventListener('click', function () { location.reload(); });
            text.append(reload);
        }

        var close = document.createElement('button');
        close.type = 'button';
        close.className = 'btn-close btn-close-sm ms-1';
        close.setAttribute('data-bs-dismiss', 'toast');
        close.setAttribute('aria-label', 'Kapat');

        body.append(dot, text, close);
        toast.append(body);
        toasts.prepend(toast);
        while (toasts.children.length > 4) toasts.lastElementChild.remove();

        var instance = bootstrap.Toast.getOrCreateInstance(toast, { delay: 7000 });
        toast.addEventListener('hidden.bs.toast', function () { toast.remove(); });
        instance.show();
    }

    // ---- Dashboard'u yerinde yenile ----
    var refreshTimer = null;
    var refreshPending = false;

    function scheduleRefresh() {
        refreshPending = true;
        if (document.visibilityState !== 'visible') return;   // görünür olunca yenilenir
        clearTimeout(refreshTimer);
        refreshTimer = setTimeout(refreshDashboard, 600);      // art arda gelen olayları birleştir
    }

    function snapshotValues(root) {
        var map = {};
        root.querySelectorAll('[data-live-key]').forEach(function (el) {
            map[el.getAttribute('data-live-key')] = el.textContent.trim();
        });
        return map;
    }

    function refreshDashboard() {
        refreshPending = false;
        var content = document.getElementById('fvContent');
        if (!content) return;
        var before = snapshotValues(content);
        indicator.classList.add('fv-live-pulse');

        fetch(location.href, { credentials: 'same-origin', headers: { 'X-Requested-With': 'fetch' } })
            .then(function (r) { return r.ok && !r.redirected ? r.text() : Promise.reject(r.status); })
            .then(function (html) {
                var next = new DOMParser().parseFromString(html, 'text/html').getElementById('fvContent');
                if (!next) return;
                // Açılmış "Ayrıntılar" bölümü yenilemede açık kalsın.
                content.querySelectorAll('details[open][id]').forEach(function (d) {
                    var fresh = next.querySelector('#' + d.id);
                    if (fresh) fresh.open = true;
                });
                // Açık uyarı (TempData) mesajları korunur, yalnızca sayfa gövdesi değişir.
                content.querySelectorAll(':scope > :not(.alert)').forEach(function (el) { el.remove(); });
                Array.prototype.slice.call(next.children)
                    .filter(function (el) { return !el.classList.contains('alert'); })
                    .forEach(function (el) { content.append(document.adoptNode(el)); });
                if (window.fvInitDashboard) window.fvInitDashboard();
                if (window.fvInitColumns) window.fvInitColumns();

                // Değeri değişen göstergeleri kısa süre vurgula.
                content.querySelectorAll('[data-live-key]').forEach(function (el) {
                    var key = el.getAttribute('data-live-key');
                    if (before[key] !== undefined && before[key] !== el.textContent.trim()) {
                        var card = el.closest('tr') || el.closest('.card') || el;
                        card.classList.remove('fv-flash');
                        void card.offsetWidth;   // animasyonu yeniden başlat
                        card.classList.add('fv-flash');
                    }
                });
            })
            .catch(function () { /* bir sonraki olayda yeniden denenir */ })
            .finally(function () {
                setTimeout(function () { indicator.classList.remove('fv-live-pulse'); }, 900);
            });
    }

    document.addEventListener('visibilitychange', function () {
        if (document.visibilityState === 'visible' && refreshPending && isDashboard()) scheduleRefresh();
    });

    // ---- Bağlantı ----
    var connection = new signalR.HubConnectionBuilder()
        .withUrl('/hubs/live')
        .withAutomaticReconnect([0, 2000, 5000, 10000, 30000])
        .configureLogging(signalR.LogLevel.Warning)
        .build();

    connection.on('update', function (update) {
        showToast(update);
        if (isDashboard()) scheduleRefresh();
    });
    // Makine kartı (OPC UA): her okumada hat durumları ve sayaçlar yerinde güncellenir.
    var numberFormat = new Intl.NumberFormat('tr-TR');
    connection.on('machines', function (payload) {
        var card = document.getElementById('fvMachines');
        if (!card) return;
        var badge = card.querySelector('[data-machine-conn]');
        if (badge) {
            badge.textContent = payload.connected ? 'Bağlı' : 'Bağlantı yok';
            badge.className = 'ms-auto badge ' + (payload.connected ? 'text-bg-success' : 'text-bg-warning');
        }
        (payload.lines || []).forEach(function (m) {
            var box = card.querySelector('[data-machine-line="' + CSS.escape(m.line) + '"]');
            if (!box) return;
            box.classList.toggle('is-running', m.running);
            box.classList.toggle('is-stopped', !m.running);
            box.classList.remove('is-unknown');
            box.querySelector('[data-field="status"]').textContent = m.status;
            updateLineStatus(box, m);
            box.querySelector('[data-field="since"]').textContent = m.running ? '' : m.minutes + ' dk';
            var count = box.querySelector('[data-field="count"]');
            if (!count) return;
            var text = numberFormat.format(m.count);
            if (count.textContent !== text) {
                count.textContent = text;
                count.classList.remove('fv-tick');
                void count.offsetWidth;
                count.classList.add('fv-tick');
            }
        });
    });

    // Operatör durum kartı: büyük Çalışıyor / Durdu yazısı, simgesi ve vardiya ilerlemesi.
    function updateLineStatus(box, m) {
        var state = box.querySelector('[data-field="state"]');
        if (!state) return;
        state.textContent = m.running ? 'Çalışıyor' : 'Durdu';
        box.querySelector('[data-field="status"]').textContent = m.running ? '' : m.status;
        box.querySelector('[data-field="icon"]').textContent = m.running ? '▶' : '■';
        var bar = box.querySelector('[role="progressbar"]');
        if (!bar) return;
        var target = Number(bar.getAttribute('aria-valuemax'));
        bar.setAttribute('aria-valuenow', Math.min(m.shiftCount, target));
        bar.firstElementChild.style.width = Math.min(100, m.shiftCount / target * 100) + '%';
        box.querySelector('[data-field="produced"]').textContent = numberFormat.format(m.shiftCount);
    }

    connection.onreconnecting(function () { setState('offline'); });
    connection.onreconnected(function () {
        setState('live');
        if (isDashboard()) scheduleRefresh();   // kopukken kaçan değişiklikleri al
    });
    connection.onclose(function () {
        setState('offline');
        setTimeout(start, 15000);
    });

    function start() {
        setState('connecting');
        connection.start()
            .then(function () { setState('live'); })
            .catch(function () { setState('offline'); setTimeout(start, 15000); });
    }

    start();
})();
