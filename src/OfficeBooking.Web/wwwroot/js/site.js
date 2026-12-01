// Site-wide scripts. Vanilla JS + Bootstrap bundle only (jQuery is loaded on form pages for validation).
(function () {
    'use strict';

    // Computed styles (T22): the Content Security Policy forbids inline style="" attributes, so server-computed
    // positions and sizes (floor plan markers and areas, meter widths) come as data-ob-style="left: 25%; top: 50%"
    // and are applied here through the CSSOM, which CSP allows. Runs first: floor-plan.js reads these values.
    // Only layout properties and the app's own custom properties are accepted.
    var allowedStyle = /^(left|top|width|height|aspect-ratio|background|--ob-[a-z-]+)$/;
    document.querySelectorAll('[data-ob-style]').forEach(function (el) {
        el.getAttribute('data-ob-style').split(';').forEach(function (declaration) {
            var colon = declaration.indexOf(':');
            if (colon < 0) {
                return;
            }
            var name = declaration.slice(0, colon).trim();
            var value = declaration.slice(colon + 1).trim();
            if (allowedStyle.test(name) && value) {
                el.style.setProperty(name, value);
            }
        });
    });

    // Status-message toasts are rendered visible; give them Bootstrap behaviour (auto-hide per data-bs-autohide).
    document.querySelectorAll('.ob-toasts .toast').forEach(function (el) {
        bootstrap.Toast.getOrCreateInstance(el).show();
    });

    // Keep focus in the field when a submit button is pressed with the mouse. Otherwise the field's blur re-runs
    // client validation, which removes a server-side error message; the button moves up between mousedown and
    // mouseup and the first click is lost. Keyboard use is unaffected; the submit still validates the whole form.
    document.addEventListener('mousedown', function (event) {
        var target = event.target instanceof Element ? event.target.closest('button[type="submit"]') : null;
        if (target && event.button === 0) {
            event.preventDefault();
        }
    });

    // Print buttons (T29): <button data-ob-print class="d-none"> is shown only with JavaScript and opens the print dialog
    // (where "Save as PDF" is offered). Without JavaScript the browser's own print command does the same.
    document.querySelectorAll('[data-ob-print]').forEach(function (button) {
        button.classList.remove('d-none');
        button.addEventListener('click', function () {
            window.print();
        });
    });

    // Person pickers (T27): <input data-ob-user-picker="?handler=Users…" list="…"> fills its datalist with
    // "Display Name (DOMAIN\name)" suggestions from the page handler. Typing a sign-in name still works without it.
    document.querySelectorAll('input[data-ob-user-picker]').forEach(function (input) {
        var list = input.list;
        var url = input.getAttribute('data-ob-user-picker');
        if (!list || !url) {
            return;
        }

        var timer = null;
        var lastTerm = null;
        input.addEventListener('input', function () {
            window.clearTimeout(timer);
            var term = input.value.trim();
            if (term.length < 2 || term === lastTerm || term.indexOf(' (') > 0) {
                return; // too short, unchanged, or an entry picked from the list
            }
            timer = window.setTimeout(function () {
                lastTerm = term;
                var separator = url.indexOf('?') >= 0 ? '&' : '?';
                fetch(url + separator + 'q=' + encodeURIComponent(term), { headers: { 'Accept': 'application/json' }, credentials: 'same-origin' })
                    .then(function (response) { return response.ok ? response.json() : []; })
                    .then(function (names) {
                        list.replaceChildren();
                        (Array.isArray(names) ? names : []).forEach(function (name) {
                            var option = document.createElement('option');
                            option.value = name;
                            list.appendChild(option);
                        });
                    })
                    .catch(function () { /* convenience only */ });
            }, 250);
        });
    });

    // Forms with data-confirm ask before submitting (e.g. deactivate). No inline handlers (CSP-friendly, T22).
    document.addEventListener('submit', function (event) {
        var form = event.target;
        var message = form instanceof HTMLFormElement ? form.getAttribute('data-confirm') : null;
        if (message && !window.confirm(message)) {
            event.preventDefault();
        }
    });
})();
