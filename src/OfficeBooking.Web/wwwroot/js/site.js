// Site-wide scripts. Vanilla JS + Bootstrap bundle only (jQuery is loaded on form pages for validation).
(function () {
    'use strict';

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

    // Forms with data-confirm ask before submitting (e.g. deactivate). No inline handlers (CSP-friendly, T22).
    document.addEventListener('submit', function (event) {
        var form = event.target;
        var message = form instanceof HTMLFormElement ? form.getAttribute('data-confirm') : null;
        if (message && !window.confirm(message)) {
            event.preventDefault();
        }
    });
})();
