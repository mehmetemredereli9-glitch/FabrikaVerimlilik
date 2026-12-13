// Vardiya kapanış formu: hat / gün / vardiya değişince o vardiyanın duruş ve fire kayıtlarını sunucudan
// alır, Duruş ve Fire alanlarını önerilen toplamlarla doldurur. Mühendis değeri değiştirebilir; kapanışta
// fark denetim izine yazılır. (CSP: sayfada gömülü betik yok, bu dosya ayrı yüklenir.)
(function () {
    'use strict';

    var form = document.getElementById('fvCloseShiftForm');
    if (!form) return;

    var url = form.getAttribute('data-loss-suggest');
    var dateInput = document.getElementById('fvShiftDate');
    var shiftSelect = document.getElementById('fvShiftNo');
    var lineSelect = document.getElementById('fvShiftLine');
    var downtimeInput = document.getElementById('fvDowntime');
    var scrapInput = document.getElementById('fvScrap');
    var revisionInput = document.getElementById('fvRevision');
    var hint = document.getElementById('fvLossHint');
    var orderHint = document.getElementById('fvWorkOrderHint');
    var submit = form.querySelector('button[type="submit"]');
    var requestNo = 0;

    function setHint(text, css) {
        hint.textContent = text;
        hint.className = 'small mt-2 ' + (css || 'text-muted');
    }

    // ERP iş emri: kapanış hattın sıradaki açık iş emrine sayılır.
    function setOrder(o) {
        if (!orderHint) return;
        if (!o) {
            orderHint.className = 'small mt-2 d-none';
            orderHint.textContent = '';
            return;
        }
        var nf = new Intl.NumberFormat('tr-TR');
        orderHint.className = 'small mt-2 text-body-secondary';
        orderHint.textContent = 'İş emri: ' + o.no + ' · ' + o.product + ' · ' + nf.format(o.good) + ' / ' + nf.format(o.quantity) +
            ' adet üretildi, kalan ' + nf.format(o.remaining) + ' · teslim ' + o.due + '. Bu kapanışın iyi adedi bu iş emrine sayılır ve ERP\'ye bildirilir.';
    }

    function refresh() {
        if (!dateInput.value || !shiftSelect.value || !lineSelect.value) return;
        var current = ++requestNo;
        revisionInput.value = ''; // önceki seçimin sürümü gönderilmesin
        var query = '?line=' + encodeURIComponent(lineSelect.value) +
            '&date=' + encodeURIComponent(dateInput.value) +
            '&shift=' + encodeURIComponent(shiftSelect.value);

        fetch(url + query, { headers: { 'Accept': 'application/json' }, credentials: 'same-origin' })
            .then(function (r) { return r.ok ? r.json() : Promise.reject(r.status); })
            .then(function (s) {
                if (current !== requestNo) return; // daha yeni bir seçim yapıldı
                submit.disabled = false;
                revisionInput.value = s.revision === null ? '' : s.revision;
                setOrder(s.workOrder);

                if (s.notStarted) {
                    submit.disabled = true;
                    setHint(s.name + ' (' + s.start + ') henüz başlamadı; başlamamış vardiya kapatılamaz.', 'text-danger');
                    return;
                }
                if (s.closedAs && s.closedLocked) {
                    submit.disabled = true;
                    setHint(lineSelect.value + ' için bu vardiya ' + s.closedAs + ' koduyla kapatılmış ve kilitli. Düzeltme için önce kilidini açın.', 'text-danger');
                    return;
                }

                downtimeInput.value = s.downtimeMinutes;
                document.getElementById('fvBreak').value = s.breakMinutes;
                document.getElementById('fvPlannedStop').value = s.plannedStopMinutes;
                scrapInput.value = s.scrapUnits;

                var prefix = (s.closedAs ? 'Revizyon (' + s.closedAs + '): ' : '') +
                    lineSelect.value + ', ' + s.start + ' - ' + s.end.substring(11) + ': ';
                if (!s.records.length) {
                    setHint(prefix + 'bu saatlerde açılmış bağsız duruş / fire kaydı yok.');
                    return;
                }
                var list = s.records.map(function (r) {
                    return r.code + ' ' + r.time + ' ' + r.title + ' (' + r.impact + (r.category === 'Fire' ? ' ad' : ' dk') + ')';
                }).join(' • ');
                setHint(prefix + s.records.length + ' kayıttan önerildi: ' + list +
                    '. Kayda girmemiş mikro duruş varsa değeri artırabilirsiniz; fark denetim izine yazılır.', 'text-primary');
            })
            .catch(function () {
                if (current !== requestNo) return;
                setHint('Kayıt önerisi alınamadı; duruş ve fireyi elle girin.', 'text-warning');
            });
    }

    [dateInput, shiftSelect, lineSelect].forEach(function (el) { el.addEventListener('change', refresh); });
    refresh();
})();
