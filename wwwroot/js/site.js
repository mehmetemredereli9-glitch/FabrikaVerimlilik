// FabrikaVerimlilik MES — tüm sayfalarda ortak davranışlar.
//
// Sayfalarda gömülü JavaScript (onclick="...", <script>...</script>) YOKTUR: Content-Security-Policy
// yalnızca bu sunucudaki .js dosyalarının çalışmasına izin verir (script-src 'self'). Böylece bir
// alana kötü niyetli HTML/JS yazılsa bile tarayıcı onu çalıştırmaz. Davranışlar data-* öznitelikleriyle
// işaretlenir ve burada olay dinleyicileriyle bağlanır.
(function () {
    'use strict';

    // <form data-confirm="Emin misiniz?"> : gönderimden önce onay sorar.
    // POST formları çift gönderime karşı korunur: düğme "İşleniyor..." olur, 4 sn sonra (veya geri
    // tuşuyla dönülünce) eski hâline gelir. Asıl koruma sunucudadır (benzersiz index, kilit kuralları).
    document.addEventListener('submit', function (e) {
        var form = e.target;
        if (!(form instanceof HTMLFormElement)) return;

        // <form data-reason-prompt="Neden?"> : gönderimden önce gerekçe sorar ve "reason" alanına yazar
        // (ör. vardiya kilidini açmak). Gerekçenin geçerliliğini sunucu denetler.
        var reasonPrompt = form.getAttribute('data-reason-prompt');
        if (reasonPrompt) {
            var reason = window.prompt(reasonPrompt, '');
            if (reason === null) {
                e.preventDefault();
                return;
            }
            var field = form.querySelector('input[name="reason"]');
            if (!field) {
                field = document.createElement('input');
                field.type = 'hidden';
                field.name = 'reason';
                form.appendChild(field);
            }
            field.value = reason.trim();
        }

        var message = form.getAttribute('data-confirm');
        if (message && !window.confirm(message)) {
            e.preventDefault();
            return;
        }

        if ((form.getAttribute('method') || 'get').toLowerCase() !== 'post') return;
        if (form.dataset.fvSubmitted === '1') {
            e.preventDefault();
            return;
        }
        form.dataset.fvSubmitted = '1';
        // Düğmeler bir sonraki adımda kilitlenir: tarayıcı form verisini topladıktan sonra. (Gönderen
        // düğme o anda disabled olsaydı, name/value taşıyorsa değeri forma eklenmezdi.)
        setTimeout(function () {
            form.querySelectorAll('button[type="submit"], button:not([type]), input[type="submit"]').forEach(function (b) {
                if (!b.dataset.fvOrigLabel) b.dataset.fvOrigLabel = b.tagName === 'BUTTON' ? b.textContent.trim() : b.value;
                if (b.tagName === 'BUTTON') b.textContent = 'İşleniyor...'; else b.value = 'İşleniyor...';
                b.disabled = true;
            });
        }, 0);
        setTimeout(function () { restoreForm(form); }, 4000);
    });

    function restoreForm(form) {
        delete form.dataset.fvSubmitted;
        form.querySelectorAll('[data-fv-orig-label]').forEach(function (b) {
            if (b.tagName === 'BUTTON') b.textContent = b.dataset.fvOrigLabel; else b.value = b.dataset.fvOrigLabel;
            b.disabled = false;
        });
    }

    // Tarayıcının geri tuşuyla (bfcache) dönülen sayfada düğmeler kilitli kalmasın.
    window.addEventListener('pageshow', function () {
        document.querySelectorAll('form[data-fv-submitted]').forEach(restoreForm);
    });

    // <select data-auto-submit> / <input type="date" data-auto-submit> : değişince formu gönderir.
    // Duruş nedeni yalnızca duruş kaydında zorunlu; fire kaydında seçilmez.
    document.addEventListener('change', function (e) {
        if (e.target.name !== 'category' || !e.target.form) return;
        var reason = e.target.form.querySelector('[data-fv-reason]');
        if (reason) reason.required = e.target.value === 'Duruş';
    });

    document.addEventListener('change', function (e) {
        var el = e.target;
        if (!(el instanceof HTMLElement) || !el.hasAttribute('data-auto-submit') || !el.form) return;
        if (el instanceof HTMLInputElement && el.type === 'date' && !/^\d{4}-\d{2}-\d{2}$/.test(el.value)) return;
        el.form.submit();
    });

    document.addEventListener('click', function (e) {
        var target = e.target instanceof Element ? e.target : null;
        if (!target) return;

        // <button data-print> : sayfayı yazdırır.
        if (target.closest('[data-print]')) {
            window.print();
            return;
        }

        // <a data-history-back> : bir önceki sayfaya döner (javascript: bağlantısı CSP ile yasak).
        var back = target.closest('[data-history-back]');
        if (back) {
            e.preventDefault();
            if (window.history.length > 1) window.history.back(); else window.location.href = '/';
            return;
        }

        // <input type="checkbox" data-select-all=".secici"> : eşleşen tüm kutuları işaretler/kaldırır.
        var all = target.closest('[data-select-all]');
        if (all instanceof HTMLInputElement) {
            document.querySelectorAll(all.getAttribute('data-select-all')).forEach(function (c) { c.checked = all.checked; });
            return;
        }

        // <button data-collect-ids="kapsayiciId" data-collect-from=".secici"> : seçili kutuların değerlerini
        // gönderilecek formun içine gizli "selectedIds" alanları olarak ekler.
        var collect = target.closest('[data-collect-ids]');
        if (collect) {
            var box = document.getElementById(collect.getAttribute('data-collect-ids'));
            if (!box) return;
            box.replaceChildren();
            document.querySelectorAll((collect.getAttribute('data-collect-from') || '') + ':checked').forEach(function (chk) {
                var input = document.createElement('input');
                input.type = 'hidden';
                input.name = 'selectedIds';
                input.value = chk.value;
                box.appendChild(input);
            });
            return;
        }

        // <button data-copy-target="#id"> : hedef elemanın metnini panoya kopyalar.
        var copy = target.closest('[data-copy-target]');
        if (copy) {
            var source = document.querySelector(copy.getAttribute('data-copy-target'));
            if (!source || !navigator.clipboard) { copy.textContent = 'Elle kopyalayın'; return; }
            navigator.clipboard.writeText(source.textContent.trim()).then(
                function () { copy.textContent = 'Kopyalandı'; },
                function () { copy.textContent = 'Elle kopyalayın'; });
        }
    });
})();

// Sol menü grupları: açık / kapalı durumu localStorage'da tutulur; bulunulan sayfanın grubu her zaman açık gelir.
(function () {
    'use strict';
    var KEY = 'fv-nav';
    var state = {};
    try { state = JSON.parse(localStorage.getItem(KEY)) || {}; } catch (e) { /* depo kapalı ya da bozuk: varsayılan */ }

    function set(button, open) {
        button.setAttribute('aria-expanded', open ? 'true' : 'false');
        document.getElementById(button.getAttribute('aria-controls')).hidden = !open;
    }

    document.querySelectorAll('[data-nav-toggle]').forEach(function (button) {
        var panel = document.getElementById(button.getAttribute('aria-controls'));
        set(button, state[button.getAttribute('data-nav-toggle')] === true || !!panel.querySelector('.active'));
        button.addEventListener('click', function () {
            var open = button.getAttribute('aria-expanded') !== 'true';
            set(button, open);
            state[button.getAttribute('data-nav-toggle')] = open;
            try { localStorage.setItem(KEY, JSON.stringify(state)); } catch (e) { /* yoksay */ }
        });
    });
})();

// Operatör ekranındaki +/- düğmeleri.
document.addEventListener('click', function (e) {
    var button = e.target instanceof Element ? e.target.closest('[data-step]') : null;
    if (!button) return;
    var input = document.getElementById(button.getAttribute('data-target'));
    var next = Math.max(Number(input.min) || 0, (Number(input.value) || 0) + Number(button.getAttribute('data-step')));
    input.value = input.max ? Math.min(Number(input.max), next) : next;
});

// Tablolarda kolon seçimi: 5 ve daha çok sütunlu tablolara "Sütunlar" menüsü eklenir; gizlenen sütunlar
// sayfa ve tablo bazında localStorage'da tutulur.
(function () {
    'use strict';

    function init() {
        document.querySelectorAll('#fvContent table.table').forEach(function (table, index) {
            var head = table.tHead && table.tHead.rows.length === 1 ? Array.from(table.tHead.rows[0].cells) : [];
            if (head.length < 5 || table.dataset.fvColumns) return;
            table.dataset.fvColumns = '1';

            var key = 'fv-cols:' + location.pathname + ':' + index;
            var hidden = [];
            try { hidden = JSON.parse(localStorage.getItem(key)) || []; } catch (e) { /* varsayılan: hepsi görünür */ }

            function apply() {
                Array.from(table.rows).forEach(function (row) {
                    if (row.cells.length !== head.length) return; // "kayıt yok" gibi birleşik satırlar
                    Array.from(row.cells).forEach(function (cell, i) {
                        cell.classList.toggle('fv-col-hidden', hidden.indexOf(head[i].textContent.trim()) !== -1);
                    });
                });
            }

            var menu = document.createElement('details');
            menu.className = 'fv-columns d-print-none';
            var summary = document.createElement('summary');
            summary.textContent = 'Sütunlar';
            menu.appendChild(summary);
            var list = document.createElement('div');
            list.className = 'd-flex flex-wrap gap-3';
            head.forEach(function (th) {
                var name = th.textContent.trim();
                if (!name) return;
                var label = document.createElement('label');
                var box = document.createElement('input');
                box.type = 'checkbox';
                box.className = 'form-check-input me-1';
                box.checked = hidden.indexOf(name) === -1;
                box.addEventListener('change', function () {
                    hidden = hidden.filter(function (h) { return h !== name; });
                    if (!box.checked) hidden.push(name);
                    try { localStorage.setItem(key, JSON.stringify(hidden)); } catch (e) { /* yoksay */ }
                    apply();
                });
                label.appendChild(box);
                label.appendChild(document.createTextNode(name));
                list.appendChild(label);
            });
            menu.appendChild(list);
            var anchor = table.closest('.table-responsive') || table;
            anchor.parentNode.insertBefore(menu, anchor);
            apply();
        });
    }

    window.fvInitColumns = init;
    init();
})();
