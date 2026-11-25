// Site-wide scripts. Vanilla JS + Bootstrap bundle only (jQuery is loaded on form pages for validation).
(function () {
    'use strict';

    // Status-message toasts are rendered visible; give them Bootstrap behaviour (auto-hide per data-bs-autohide).
    document.querySelectorAll('.ob-toasts .toast').forEach(function (el) {
        bootstrap.Toast.getOrCreateInstance(el).show();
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
