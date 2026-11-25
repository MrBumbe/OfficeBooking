// Site-wide scripts. Vanilla JS + Bootstrap bundle only (jQuery is loaded on form pages for validation).
(function () {
    'use strict';

    // Status-message toasts are rendered visible; give them Bootstrap behaviour (auto-hide per data-bs-autohide).
    document.querySelectorAll('.ob-toasts .toast').forEach(function (el) {
        bootstrap.Toast.getOrCreateInstance(el).show();
    });
})();
