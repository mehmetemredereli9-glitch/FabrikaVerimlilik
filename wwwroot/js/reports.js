// Rapor ekranındaki SPC kontrol kartları ve fire grafiği. Veri <script type="application/json" id="reportData">
// bloğundan okunur (CSP gömülü betiğe izin vermez).
(function () {
    'use strict';
    var dataEl = document.getElementById('reportData');
    if (!dataEl || !window.Chart) return;
    var data = JSON.parse(dataEl.textContent);
    var charts = [];

    function line(label, value, count, color) {
        return { label: label, data: Array(count).fill(value), borderColor: color, borderDash: [6, 4], pointRadius: 0, borderWidth: 1.5 };
    }

    function spc(id, spcData, label) {
        var canvas = document.getElementById(id);
        if (!canvas || !spcData) return;
        var points = spcData.points;
        var n = points.length;
        charts.push(new Chart(canvas, {
            type: 'line',
            data: {
                labels: points.map(function (p) { return p.label; }),
                datasets: [
                    {
                        label: label, data: points.map(function (p) { return p.value; }), borderColor: 'rgb(37, 99, 235)',
                        pointBackgroundColor: points.map(function (p) { return p.outOfControl ? 'rgb(220, 38, 38)' : 'rgb(37, 99, 235)'; }),
                        pointRadius: points.map(function (p) { return p.outOfControl ? 6 : 2; }),
                        pointStyle: points.map(function (p) { return p.outOfControl ? 'triangle' : 'circle'; })
                    },
                    line('Ortalama', spcData.mean, n, 'rgb(100, 116, 139)'),
                    line('Üst limit (+3σ)', spcData.ucl, n, 'rgb(220, 38, 38)'),
                    line('Alt limit (−3σ)', spcData.lcl, n, 'rgb(220, 38, 38)')
                ]
            },
            options: { responsive: true, maintainAspectRatio: false, scales: { x: { ticks: { maxTicksLimit: 12 } } } }
        }));
    }

    function theme() {
        var dark = document.documentElement.getAttribute('data-bs-theme') === 'dark';
        var text = dark ? '#cbd5e1' : '#475569';
        var grid = dark ? 'rgba(148, 163, 184, .16)' : 'rgba(15, 23, 42, .08)';
        Chart.defaults.color = text;
        Chart.defaults.borderColor = grid;
        charts.forEach(function (chart) {
            Object.values(chart.options.scales || {}).forEach(function (s) {
                s.ticks = Object.assign(s.ticks || {}, { color: text });
                s.grid = Object.assign(s.grid || {}, { color: grid });
            });
            chart.update('none');
        });
    }

    theme();
    spc('spcOee', data.oee, 'OEE (%)');
    spc('spcScrap', data.scrapRate, 'Fire oranı (%)');
    var scrap = document.getElementById('scrapByLine');
    if (scrap) {
        charts.push(new Chart(scrap, {
            type: 'bar',
            data: {
                labels: data.scrapByLine.map(function (r) { return r.key; }),
                datasets: [{ label: 'Fire oranı (%)', data: data.scrapByLine.map(function (r) { return r.rate; }), backgroundColor: 'rgb(37, 99, 235)' }]
            },
            options: { responsive: true, maintainAspectRatio: false, scales: { y: { beginAtZero: true } } }
        }));
    }
    theme();
    document.addEventListener('fv:theme', theme);
})();
