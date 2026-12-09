// Dashboard: OEE trendi, duruş Pareto grafiği ve "ne olurdu?" simülatörü.
// Veriler sayfadaki <script type="application/json" id="dashboardData"> bloğundan okunur
// (JSON bloğu çalıştırılmaz; CSP gömülü betik çalıştırmaya izin vermez).
// Canlı güncellemede (live.js) sayfa içeriği yenilenir ve window.fvInitDashboard() yeniden çağrılır.
(function () {
    'use strict';

    // Grafik renkleri açık / koyu temaya uyar (theme.js "fv:theme" olayı yayar).
    var charts = [];
    var paretoLine = null;
    function themeColors() {
        var dark = document.documentElement.getAttribute('data-bs-theme') === 'dark';
        return {
            text: dark ? '#cbd5e1' : '#475569',
            grid: dark ? 'rgba(148, 163, 184, .16)' : 'rgba(15, 23, 42, .08)',
            cumulative: dark ? '#e2e8f0' : 'rgb(15, 23, 42)'
        };
    }
    function applyTheme() {
        if (!window.Chart) return;
        var c = themeColors();
        Chart.defaults.color = c.text;
        Chart.defaults.borderColor = c.grid;
        Chart.defaults.font.family = getComputedStyle(document.body).fontFamily;
        if (paretoLine) paretoLine.borderColor = c.cumulative;
        charts.forEach(function (chart) {
            Object.values(chart.options.scales || {}).forEach(function (s) {
                s.ticks = Object.assign(s.ticks || {}, { color: c.text });
                s.grid = Object.assign(s.grid || {}, { color: c.grid });
            });
            chart.update('none');
        });
    }
    document.addEventListener('fv:theme', applyTheme);

    function init() {
        var dataEl = document.getElementById('dashboardData');
        if (!dataEl) return;
        var data = JSON.parse(dataEl.textContent);

        charts.forEach(function (chart) { chart.destroy(); });
        charts = [];
        paretoLine = null;
        applyTheme();

        var trendCanvas = document.getElementById('oeeTrendChart');
        if (trendCanvas && window.Chart) {
            charts.push(new Chart(trendCanvas, {
                type: 'line',
                data: {
                    labels: data.trendLabels,
                    datasets: [
                        { label: 'OEE (%)', data: data.trendValues, borderColor: 'rgb(37, 99, 235)', backgroundColor: 'rgba(37, 99, 235, .15)', tension: .25, spanGaps: true, fill: true },
                        { label: 'Hedef', data: data.trendLabels.map(function () { return data.target; }), borderColor: 'rgb(220, 38, 38)', borderDash: [6, 4], pointRadius: 0 }
                    ]
                },
                options: { responsive: true, scales: { y: { min: 0, max: 100 } } }
            }));
        }

        var paretoCanvas = document.getElementById('paretoChart');
        if (paretoCanvas && window.Chart) {
            charts.push(new Chart(paretoCanvas, {
                data: {
                    labels: data.paretoLabels,
                    datasets: [
                        { type: 'bar', label: 'Duruş (dk)', data: data.paretoMinutes, backgroundColor: 'rgba(239, 68, 68, .75)', yAxisID: 'y' },
                        { type: 'line', label: 'Kümülatif (%)', data: data.paretoCumulative, borderColor: themeColors().cumulative, yAxisID: 'y1', tension: .2 }
                    ]
                },
                options: {
                    responsive: true,
                    scales: {
                        y: { beginAtZero: true, position: 'left' },
                        y1: { min: 0, max: 100, position: 'right', grid: { drawOnChartArea: false } }
                    }
                }
            }));
            paretoLine = charts[charts.length - 1].data.datasets[1];
        }
        applyTheme();

        // --- Simülatör: sunucudaki OeeCalculator ile birebir aynı formül ---
        var lines = data.simLines || [];
        var select = document.getElementById('simLine');
        if (!select || lines.length === 0) return;

        function oee(plannedMinutes, downtime, plannedUnits, produced, scrap) {
            if (plannedMinutes <= 0) return { a: 0, p: 0, q: 0, o: 0 };
            downtime = Math.min(Math.max(downtime, 0), plannedMinutes);
            produced = Math.max(produced, 0);
            scrap = Math.min(Math.max(scrap, 0), produced);
            var run = plannedMinutes - downtime;
            var a = run / plannedMinutes * 100;
            var capacity = Math.max(0, plannedUnits) * run / plannedMinutes; // çalışma süresinde ideal hızla üretilebilecek adet
            var p = capacity > 0 ? Math.min(Math.max(produced / capacity * 100, 0), 100) : 0;
            var q = produced > 0 ? (produced - scrap) / produced * 100 : 0;
            return { a: a, p: p, q: q, o: a / 100 * p / 100 * q / 100 * 100 };
        }

        function fmt(v) {
            return v.toLocaleString('tr-TR', { minimumFractionDigits: 1, maximumFractionDigits: 1 });
        }

        function render() {
            var l = lines.find(function (x) { return x.code === select.value; });
            if (!l) return;
            var dGain = Math.max(0, Number(document.getElementById('simDowntime').value) || 0) * l.shifts;
            var sGain = Math.max(0, Number(document.getElementById('simScrap').value) || 0) * l.shifts;

            var before = oee(l.plannedMinutes, l.downtime, l.plannedUnits, l.produced, l.scrap);

            // Kazanılan süre, hattın çalıştığı süredeki ortalama hızla üretime eklenir.
            var runMinutes = Math.max(1, l.plannedMinutes - l.downtime);
            var recoveredMinutes = Math.min(dGain, l.downtime);
            var extraUnits = Math.round(l.produced / runMinutes * recoveredMinutes);
            var recoveredScrap = Math.min(sGain, l.scrap);
            var after = oee(l.plannedMinutes, l.downtime - recoveredMinutes, l.plannedUnits, l.produced + extraUnits, l.scrap - recoveredScrap);
            var diff = after.o - before.o;

            var line1 = document.createElement('div');
            line1.className = 'fw-bold ' + (diff > 0 ? 'text-success' : 'text-muted');
            line1.textContent = l.code + ': OEE %' + fmt(before.o) + ' → %' + fmt(after.o) + ' (' + (diff >= 0 ? '+' : '') + fmt(diff) + ' puan)';
            var line2 = document.createElement('div');
            line2.textContent = recoveredMinutes + ' dk duruş kazancı ≈ ' + extraUnits + ' ek adet • ' + recoveredScrap +
                ' adet fire sağlam ürüne döner (' + l.shifts + ' vardiya toplamı).';
            document.getElementById('simResult').replaceChildren(line1, line2);
        }

        ['simLine', 'simDowntime', 'simScrap'].forEach(function (id) {
            document.getElementById(id).addEventListener('input', render);
        });
        render();
    }

    window.fvInitDashboard = init;
    init();
})();
