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
