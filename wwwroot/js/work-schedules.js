// Haftalık çalışma çizelgesi: personel "Detay" paneli (geçen hafta / bu hafta karşılaştırması).
// Veriler <script type="application/json" id="personDetailsData"> bloğundan okunur.
// Tablo hücreleri textContent ile doldurulur (innerHTML yok): veri ne içerirse içersin HTML olarak yorumlanmaz.
(function () {
    'use strict';

    var dataEl = document.getElementById('personDetailsData');
    var drawer = document.getElementById('personDetailDrawer');
    if (!dataEl || !drawer) return;
    var details = JSON.parse(dataEl.textContent);

    function hours(v) {
        return Number(v || 0).toFixed(1).replace('.', ',') + ' sa';
    }

    function signedHours(v) {
        var n = Number(v || 0);
        return (n > 0 ? '+' : '') + n.toFixed(1).replace('.', ',') + ' sa';
    }

    function setText(id, text) {
        var el = document.getElementById(id);
        if (el) el.textContent = text;
    }

    function cell(text, className) {
        var td = document.createElement('td');
        td.className = 'small' + (className ? ' ' + className : '');
        td.textContent = text;
        return td;
    }

    function renderDays(tbodyId, days) {
        var tbody = document.getElementById(tbodyId);
        if (!tbody) return;
        tbody.replaceChildren();
        days.forEach(function (d) {
            var tr = document.createElement('tr');
            var dayCell = document.createElement('td');
            dayCell.className = 'small';
            var strong = document.createElement('strong');
            strong.textContent = d.day;
            var date = document.createElement('span');
            date.className = 'text-muted';
            date.textContent = ' (' + d.date + ')';
            dayCell.append(strong, date);
            tr.append(dayCell, cell(d.shiftText), cell(d.overtime > 0 ? '+' + hours(d.overtime) : '-', 'text-end'), cell(hours(d.total), 'text-end fw-semibold'));
            tbody.appendChild(tr);
        });
    }

    function open(code) {
        var info = details[code];
        if (!info) return;

        setText('pdTitle', info.name + ' (' + info.code + ') — Geçen Hafta & Bu Hafta Detayı');
        setText('pdMeta', info.role + ' • ' + info.team + ' • ' + info.line);
        setText('pdPastTotal', hours(info.pastTotal));
        setText('pdPastSub', info.pastActiveDays + ' gün çalışma • ' + hours(info.pastRegular) + ' normal');
        setText('pdCurTotal', hours(info.curTotal));
        setText('pdCurSub', info.curActiveDays + ' gün çalışma • ' + hours(info.curRegular) + ' normal');

        var diffTotal = document.getElementById('pdDiffTotal');
        diffTotal.textContent = signedHours(info.diffTotal);
        diffTotal.className = 'fw-bold fs-6 ' + (info.diffTotal > 0 ? 'text-success' : info.diffTotal < 0 ? 'text-danger' : 'text-dark');

        setText('pdDiffOt', signedHours(info.diffOt));
        setText('pdOtCompare', 'Geçen: ' + hours(info.pastOt) + ' → Bu: ' + hours(info.curOt));
        setText('pdPastRange', info.pastRange);
        setText('pdCurRange', info.curRange);

        renderDays('pdPastBody', info.pastDays);
        renderDays('pdCurBody', info.curDays);

        drawer.hidden = false;
        drawer.scrollIntoView({ behavior: 'smooth', block: 'start' });
    }

    document.addEventListener('click', function (e) {
        var target = e.target instanceof Element ? e.target : null;
        if (!target) return;

        var opener = target.closest('[data-person-detail]');
        if (opener) {
            e.preventDefault();
            open(opener.getAttribute('data-person-detail'));
            return;
        }
        if (target.closest('[data-close-person-detail]')) {
            drawer.hidden = true;
        }
    });
})();
