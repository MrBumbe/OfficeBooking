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

    var modalElement = document.getElementById('book-modal');
    if (modalElement && window.bootstrap) {
        var modal = bootstrap.Modal.getOrCreateInstance(modalElement);
        var deskField = modalElement.querySelector('input[name="DeskId"]');

        document.addEventListener('click', function (event) {
            var tile = event.target instanceof Element ? event.target.closest('[data-ob-book]') : null;
            if (!tile || !deskField) {
                return;
            }

            event.preventDefault();
            deskField.value = tile.getAttribute('data-ob-book');
            modalElement.querySelectorAll('[data-ob-desk-label]').forEach(function (el) {
                el.textContent = tile.getAttribute('data-ob-label');
            });
            modal.show();
        });

        modalElement.addEventListener('shown.bs.modal', function () {
            var confirm = modalElement.querySelector('button[type="submit"]');
            if (confirm) {
                confirm.focus();
            }
        });

        // One booking per confirmation: block a double click from posting twice.
        modalElement.querySelector('form').addEventListener('submit', function (event) {
            var form = event.currentTarget;
            if (form.getAttribute('data-submitted')) {
                event.preventDefault();
                return;
            }
            form.setAttribute('data-submitted', 'true');
        });
    }
})();
