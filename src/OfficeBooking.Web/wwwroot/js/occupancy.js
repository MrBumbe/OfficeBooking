// Occupancy page (T17). Progressive enhancement: without JavaScript the filter has a "Show" button; with it the filter
// refreshes on change, and a new site leaves out the floor so the server picks one on that site.
(function () {
    'use strict';

    var filter = document.getElementById('occupancy-filter');
    if (!filter) {
        return;
    }

    filter.addEventListener('change', function (event) {
        var target = event.target;
        if (!(target instanceof HTMLInputElement || target instanceof HTMLSelectElement)) {
            return;
        }

        if (target instanceof HTMLInputElement && target.type === 'date' && !target.value) {
            return; // half-typed date – wait for a complete one
        }

        var reset = target.getAttribute('data-ob-reset');
        if (reset) {
            reset.split(',').forEach(function (name) {
                var field = filter.elements.namedItem(name);
                if (field instanceof HTMLSelectElement) {
                    field.disabled = true;
                }
            });
        }

        if (typeof filter.requestSubmit === 'function') {
            filter.requestSubmit();
        } else {
            filter.submit();
        }
    });
})();
