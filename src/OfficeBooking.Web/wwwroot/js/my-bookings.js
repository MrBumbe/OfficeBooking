// "My bookings" page (T16). Progressive enhancement: without JavaScript a Cancel link shows an inline confirmation;
// with it the link opens the confirmation dialog, filled from the link's data attributes.
(function () {
    'use strict';

    var modalElement = document.getElementById('cancel-modal');
    if (!modalElement || !window.bootstrap) {
        return;
    }

    var modal = bootstrap.Modal.getOrCreateInstance(modalElement);
    var form = modalElement.querySelector('form');
    var idField = form.querySelector('input[name="BookingId"]');
    var versionField = form.querySelector('input[name="RowVersion"]');

    document.addEventListener('click', function (event) {
        var link = event.target instanceof Element ? event.target.closest('[data-ob-cancel]') : null;
        if (!link) {
            return;
        }

        event.preventDefault();
        idField.value = link.getAttribute('data-ob-cancel');
        versionField.value = link.getAttribute('data-ob-version');
        ['label', 'where', 'when'].forEach(function (name) {
            var target = modalElement.querySelector('[data-ob-field="' + name + '"]');
            if (target) {
                target.textContent = link.getAttribute('data-ob-' + name);
            }
        });
        modal.show();
    });

    modalElement.addEventListener('shown.bs.modal', function () {
        var keep = modalElement.querySelector('.modal-footer [data-bs-dismiss="modal"]');
        if (keep) {
            keep.focus(); // the safe choice has focus
        }
    });

    // One cancellation per confirmation: block a double click from posting twice.
    form.addEventListener('submit', function (event) {
        if (form.getAttribute('data-submitted')) {
            event.preventDefault();
            return;
        }
        form.setAttribute('data-submitted', 'true');
    });
})();

// Cancel several bookings at once (T17p). Without JavaScript "Cancel selected" posts the selection and the server shows an
// inline confirmation; with it a dialog lists the picked bookings (as text) and its button posts Confirmed=true.
(function () {
    'use strict';

    var form = document.getElementById('bulk-cancel');
    var modalElement = document.getElementById('cancel-selected-modal');
    if (!form || !modalElement || !window.bootstrap) {
        return;
    }

    var modal = bootstrap.Modal.getOrCreateInstance(modalElement);
    var button = form.querySelector('[data-ob-bulk-cancel]');
    var counter = form.querySelector('[data-ob-selected-count]');
    var selectAll = form.querySelector('[data-ob-select-all]');
    var list = modalElement.querySelector('[data-ob-selected-list]');

    var boxes = function () {
        return Array.prototype.slice.call(document.querySelectorAll('input[data-ob-select]'));
    };

    var picked = function () {
        return boxes().filter(function (box) { return box.checked; });
    };

    var update = function () {
        var count = picked().length;
        var all = boxes().length;
        button.disabled = count === 0;
        counter.textContent = count > 0 ? ' (' + count + ')' : '';
        selectAll.checked = count > 0 && count === all;
        selectAll.indeterminate = count > 0 && count < all;
    };

    form.querySelector('[data-ob-select-all-wrap]').hidden = false;
    selectAll.addEventListener('change', function () {
        boxes().forEach(function (box) { box.checked = selectAll.checked; });
        update();
    });
    document.addEventListener('change', function (event) {
        if (event.target instanceof HTMLInputElement && event.target.hasAttribute('data-ob-select')) {
            update();
        }
    });

    form.addEventListener('submit', function (event) {
        var submitter = event.submitter;
        if (submitter && submitter.name === 'Confirmed') {
            if (form.getAttribute('data-submitted')) {
                event.preventDefault();
                return;
            }
            form.setAttribute('data-submitted', 'true'); // one post per confirmation
            return;
        }

        event.preventDefault();
        var chosen = picked();
        if (chosen.length === 0) {
            return;
        }

        var title = chosen.length === 1 ? '1 booking' : chosen.length + ' bookings';
        modalElement.querySelectorAll('[data-ob-selected-title]').forEach(function (el) {
            el.textContent = title;
        });
        list.replaceChildren();
        chosen.forEach(function (box) {
            var item = document.createElement('li');
            var desk = document.createElement('div');
            desk.className = 'fw-semibold';
            desk.textContent = 'Desk ' + box.getAttribute('data-ob-label') + ' · ' + box.getAttribute('data-ob-when');
            var where = document.createElement('div');
            where.className = 'text-body-secondary small';
            where.textContent = box.getAttribute('data-ob-where');
            item.appendChild(desk);
            item.appendChild(where);
            list.appendChild(item);
        });
        modal.show();
    });

    modalElement.addEventListener('shown.bs.modal', function () {
        var keep = modalElement.querySelector('.modal-footer [data-bs-dismiss="modal"]');
        if (keep) {
            keep.focus(); // the safe choice has focus
        }
    });

    update();
})();
