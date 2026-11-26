// "Book a desk" page (T15). Progressive enhancement: without JavaScript the filter has a submit button and a desk link
// shows an inline confirmation; with it the filter refreshes on change and a desk opens the confirmation dialog.
(function () {
    'use strict';

    var filter = document.getElementById('booking-filter');
    if (filter) {
        var customTimes = document.getElementById('custom-times');

        var setCustom = function (on) {
            if (!customTimes) {
                return;
            }
            customTimes.classList.toggle('d-none', !on);
            customTimes.querySelectorAll('input').forEach(function (input) {
                input.disabled = !on;
            });
        };

        var submit = function () {
            if (typeof filter.requestSubmit === 'function') {
                filter.requestSubmit();
            } else {
                filter.submit();
            }
        };

        filter.addEventListener('change', function (event) {
            var target = event.target;
            if (!(target instanceof HTMLInputElement || target instanceof HTMLSelectElement)) {
                return;
            }

            // A new site/building makes the lower levels meaningless: leave them out so the server picks defaults.
            var reset = target.getAttribute('data-ob-reset');
            if (reset) {
                reset.split(',').forEach(function (name) {
                    var field = filter.elements.namedItem(name);
                    if (field instanceof HTMLSelectElement) {
                        field.disabled = true;
                    }
                });
            }

            if (target.name === 'slot') {
                var custom = target.value === 'Custom';
                setCustom(custom);
                if (custom) {
                    return; // wait for the times and "Show desks"
                }
            }

            if (target.name === 'start' || target.name === 'end') {
                return;
            }

            if (target.name === 'date' && !target.value) {
                return;
            }

            submit();
        });
    }

    // Desk dialog (T17f): every desk opens it. A free desk (data-ob-book) can be booked from it; other desks show their
    // details only. Details come from the page's JSON data block and are inserted as text, never as HTML.
    var modalElement = document.getElementById('book-modal');
    if (modalElement && window.bootstrap) {
        var modal = bootstrap.Modal.getOrCreateInstance(modalElement);
        var deskField = modalElement.querySelector('input[name="DeskId"]');
        var details = {};
        var dataBlock = document.getElementById('ob-desk-details');
        if (dataBlock) {
            try {
                details = JSON.parse(dataBlock.textContent) || {};
            } catch (e) {
                details = {};
            }
        }

        var setRow = function (name, visible) {
            modalElement.querySelectorAll('[data-ob-row="' + name + '"]').forEach(function (el) {
                el.hidden = !visible;
            });
        };

        var field = function (name) {
            return modalElement.querySelector('[data-ob-field="' + name + '"]');
        };

        document.addEventListener('click', function (event) {
            var tile = event.target instanceof Element ? event.target.closest('[data-ob-desk]') : null;
            if (!tile) {
                return;
            }

            event.preventDefault();
            var id = tile.getAttribute('data-ob-desk');
            var info = details[id] || {};
            var bookable = tile.hasAttribute('data-ob-book') && !!deskField;

            if (deskField) {
                deskField.value = bookable ? id : '';
            }
            modalElement.querySelectorAll('[data-ob-desk-label]').forEach(function (el) {
                el.textContent = info.label || tile.getAttribute('data-ob-label') || '';
            });
            modalElement.querySelectorAll('[data-ob-mode]').forEach(function (el) {
                el.hidden = el.getAttribute('data-ob-mode') !== (bookable ? 'book' : 'details');
            });

            var area = field('area');
            if (area) {
                area.textContent = info.area || '';
            }

            var status = field('status');
            if (status) {
                status.textContent = (info.statusText || '') + (info.bookedBy ? ' – ' + info.bookedBy : '');
            }
            setRow('status', !bookable && !!info.statusText);

            var equipment = field('equipment');
            var tags = Array.isArray(info.equipment) ? info.equipment : [];
            if (equipment) {
                equipment.replaceChildren();
                tags.forEach(function (tag) {
                    var item = document.createElement('li');
                    item.className = 'ob-tag';
                    item.textContent = tag;
                    equipment.appendChild(item);
                });
            }
            setRow('equipment', tags.length > 0);

            var note = field('note');
            if (note) {
                note.textContent = info.note || '';
            }
            setRow('note', !!info.note);

            modalElement.setAttribute('data-ob-current-mode', bookable ? 'book' : 'details');
            modal.show();
        });

        modalElement.addEventListener('shown.bs.modal', function () {
            var bookable = modalElement.getAttribute('data-ob-current-mode') === 'book';
            var target = bookable
                ? modalElement.querySelector('button[type="submit"]')
                : modalElement.querySelector('.modal-footer [data-bs-dismiss="modal"]');
            if (target) {
                target.focus();
            }
        });

        // One booking per confirmation: block a double click from posting twice.
        modalElement.querySelector('form').addEventListener('submit', function (event) {
            var form = event.currentTarget;
            if (form.getAttribute('data-submitted') || !deskField || !deskField.value) {
                event.preventDefault();
                return;
            }
            form.setAttribute('data-submitted', 'true');
        });
    }
})();
