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

    // Brand in the header (T31): when the menu leaves too little room for the name next to the logo, a stub like "A…"
    // is worse than no name – hide it until there is room again (the full name stays in the link's title). If the row
    // still overflows, let the menu items wrap (.is-tight) rather than scroll sideways.
    var header = document.querySelector('.ob-header');
    var brandName = document.querySelector('.ob-header .ob-brand-name');
    var navbar = document.querySelector('.ob-header .navbar');
    var navRow = document.querySelector('.ob-header .navbar > div');
    if (header && brandName && navbar && navRow && window.ResizeObserver) {
        var fitBrand = function () {
            header.classList.remove('is-tight');
            brandName.classList.remove('is-squeezed');
            if (brandName.scrollWidth > brandName.clientWidth && brandName.clientWidth < 64) {
                brandName.classList.add('is-squeezed');
            }
            if (navRow.scrollWidth > navRow.clientWidth) {
                header.classList.add('is-tight');
            }
        };
        new ResizeObserver(fitBrand).observe(navbar);
        window.addEventListener('load', fitBrand); // after fonts and images have their final size
        fitBrand();
    }

    // Character counters (T31): <input maxlength="30" data-ob-char-counter="id-of-output" data-ob-char-recommended="20">
    // shows "12 / 30" in the output element, highlighted (.is-over) above the recommended length.
    document.querySelectorAll('input[data-ob-char-counter]').forEach(function (input) {
        var output = document.getElementById(input.getAttribute('data-ob-char-counter'));
        if (!output) {
            return;
        }
        var max = input.maxLength > 0 ? input.maxLength : null;
        var recommended = parseInt(input.getAttribute('data-ob-char-recommended') || '', 10);
        var update = function () {
            var length = input.value.length;
            output.textContent = max ? length + ' / ' + max : String(length);
            output.classList.toggle('is-over', !isNaN(recommended) && length > recommended);
        };
        input.addEventListener('input', update);
        update();
    });

    // Branding preview (T31): the System settings preview follows the name, the show-name option and a chosen logo
    // before saving. The logo is read as a data: URL (allowed by the CSP's img-src), nothing is uploaded until Save.
    var brandForm = document.querySelector('form[data-ob-branding-form]');
    var brandPreview = document.querySelector('[data-ob-brand-preview]');
    if (brandForm && brandPreview) {
        var nameInput = brandForm.querySelector('input[data-ob-char-counter]');
        var showInput = brandForm.querySelector('input[data-ob-brand-show-name]');
        var logoInput = brandForm.querySelector('input[data-ob-brand-logo-input]');
        var previewName = brandPreview.querySelector('.ob-brand-name');
        var defaultName = brandPreview.getAttribute('data-default-name') || '';
        var refresh = function () {
            var logo = brandPreview.querySelector('.ob-brand-logo');
            var name = nameInput ? nameInput.value.trim().replace(/\s+/g, ' ') : '';
            var showName = !logo || !showInput || showInput.checked;
            if (previewName) {
                previewName.textContent = name || defaultName;
                previewName.classList.toggle('d-none', !showName);
            }
            if (logo) {
                logo.alt = showName ? '' : (name || defaultName);
            }
        };
        [nameInput, showInput].forEach(function (el) {
            if (el) {
                el.addEventListener('input', refresh);
                el.addEventListener('change', refresh);
            }
        });
        if (logoInput) {
            logoInput.addEventListener('change', function () {
                var file = logoInput.files && logoInput.files[0];
                if (!file || !/^image\/(png|jpeg|webp)$/.test(file.type)) {
                    return; // the server explains what is wrong on Save
                }
                var reader = new FileReader();
                reader.addEventListener('load', function () {
                    var logo = brandPreview.querySelector('.ob-brand-logo');
                    if (!logo) {
                        logo = document.createElement('img');
                        logo.className = 'ob-brand-logo';
                        var mark = brandPreview.querySelector('.ob-brand-mark');
                        if (mark) {
                            mark.replaceWith(logo);
                        } else if (previewName) {
                            previewName.before(logo);
                        }
                    }
                    logo.removeAttribute('width');
                    logo.removeAttribute('height');
                    logo.src = String(reader.result);
                    refresh();
                });
                reader.readAsDataURL(file);
            });
        }
        refresh();
    }

    // Forms with data-confirm ask before submitting (e.g. deactivate). No inline handlers (CSP-friendly, T22).
    document.addEventListener('submit', function (event) {
        var form = event.target;
        var message = form instanceof HTMLFormElement ? form.getAttribute('data-confirm') : null;
        if (message && !window.confirm(message)) {
            event.preventDefault();
        }
    });
})();
