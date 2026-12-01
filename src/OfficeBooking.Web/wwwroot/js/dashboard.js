// Admin dashboard (T21). Progressive enhancement: the figures are server-rendered (incl. a daily table); with JavaScript
// the daily series becomes a Chart.js chart (bookings as bars, occupancy % as a line) and the site picker submits on change.
(function () {
    'use strict';

    var filter = document.getElementById('dashboard-filter');
    if (filter) {
        var site = filter.elements.namedItem('site');
        if (site instanceof HTMLSelectElement) {
            site.addEventListener('change', function () {
                if (typeof filter.requestSubmit === 'function') {
                    filter.requestSubmit();
                } else {
                    filter.submit();
                }
            });
        }
    }

    var dataBlock = document.getElementById('dashboard-data');
    var canvas = document.getElementById('dashboard-chart');
    if (!dataBlock || !canvas || typeof window.Chart !== 'function') {
        return; // no data or Chart.js missing – the table stays the only view
    }

    var data;
    try {
        data = JSON.parse(dataBlock.textContent || 'null');
    } catch (e) {
        return;
    }

    if (!data || !data.labels || data.labels.length === 0) {
        return;
    }

    var styles = getComputedStyle(document.documentElement);
    function cssVar(name, fallback) {
        var value = styles.getPropertyValue(name).trim();
        return value || fallback;
    }

    var primary = cssVar('--ob-primary', '#1d5fd1');
    var accent = cssVar('--ob-desk-booked', '#c2410c');
    var muted = cssVar('--ob-desk-unavailable', '#8a94a3');
    var text = cssVar('--ob-text-muted', '#5b6676');
    var grid = cssVar('--ob-border', '#e2e6ec');

    var wrapper = canvas.parentElement;
    if (wrapper) {
        wrapper.hidden = false;
    }

    var barColors = data.open.map(function (open) { return open ? primary : muted; });

    // eslint-disable-next-line no-new
    new window.Chart(canvas, {
        data: {
            labels: data.labels,
            datasets: [
                {
                    type: 'line',
                    label: 'Occupancy %',
                    data: data.percent,
                    yAxisID: 'percent',
                    borderColor: accent,
                    backgroundColor: accent,
                    borderWidth: 2,
                    pointRadius: data.labels.length > 60 ? 0 : 2,
                    tension: 0.25,
                    order: 0
                },
                {
                    type: 'bar',
                    label: 'Bookings',
                    data: data.bookings,
                    yAxisID: 'bookings',
                    backgroundColor: barColors,
                    borderRadius: 3,
                    maxBarThickness: 28,
                    order: 1
                }
            ]
        },
        options: {
            responsive: true,
            maintainAspectRatio: false,
            animation: false,
            interaction: { mode: 'index', intersect: false },
            plugins: {
                legend: { labels: { color: text, usePointStyle: true } },
                tooltip: {
                    callbacks: {
                        footer: function (items) {
                            var i = items.length ? items[0].dataIndex : -1;
                            return i >= 0 && !data.open[i] ? 'Closed day (not in averages)' : '';
                        }
                    }
                }
            },
            scales: {
                x: { ticks: { color: text, autoSkip: true, maxRotation: 0 }, grid: { display: false } },
                bookings: {
                    type: 'linear',
                    position: 'left',
                    beginAtZero: true,
                    ticks: { color: text, precision: 0 },
                    grid: { color: grid },
                    title: { display: true, text: 'Bookings', color: text }
                },
                percent: {
                    type: 'linear',
                    position: 'right',
                    min: 0,
                    max: 100,
                    ticks: { color: text, callback: function (v) { return v + ' %'; } },
                    grid: { drawOnChartArea: false },
                    title: { display: true, text: 'Occupancy', color: text }
                }
            }
        }
    });
})();
