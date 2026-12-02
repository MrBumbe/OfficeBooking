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

    // "Book for" (T17m): managers book for themselves, a colleague or a guest. Shows the fields of the chosen option and
    // fills the person list from the server as the user types (names are inserted as option values, never as HTML).
    document.querySelectorAll('[data-ob-book-for]').forEach(function (fieldset) {
        var person = fieldset.querySelector('[data-ob-person]');
        var list = person ? document.getElementById(person.getAttribute('list')) : null;
        var guestName = fieldset.querySelector('input[name="GuestName"]');
        var site = fieldset.getAttribute('data-ob-site');

        var apply = function () {
            var checked = fieldset.querySelector('input[name="BookFor"]:checked');
            var mode = checked ? checked.value : 'Self';
            fieldset.querySelectorAll('[data-ob-for]').forEach(function (el) {
                el.hidden = el.getAttribute('data-ob-for').split(' ').indexOf(mode) < 0;
            });
            if (guestName) {
                guestName.required = mode === 'Guest';
            }
            if (person) {
                person.required = mode === 'Colleague';
            }
        };

        fieldset.addEventListener('change', function (event) {
            if (event.target instanceof HTMLInputElement && event.target.name === 'BookFor') {
                apply();
            }
        });
        apply();

        if (!person || !list || !site) {
            return;
        }

        var timer = null;
        var lastTerm = null;
        person.addEventListener('input', function () {
            window.clearTimeout(timer);
            var term = person.value.trim();
            if (term.length < 2 || term === lastTerm || term.indexOf(' (') > 0) {
                return; // too short, unchanged, or an entry picked from the list
            }
            timer = window.setTimeout(function () {
                lastTerm = term;
                var url = '?handler=Users&site=' + encodeURIComponent(site) + '&q=' + encodeURIComponent(term);
                fetch(url, { headers: { 'Accept': 'application/json' }, credentials: 'same-origin' })
                    .then(function (response) { return response.ok ? response.json() : []; })
                    .then(function (names) {
                        list.replaceChildren();
                        (Array.isArray(names) ? names : []).forEach(function (name) {
                            var option = document.createElement('option');
                            option.value = name;
                            list.appendChild(option);
                        });
                    })
                    .catch(function () { /* the picker is a convenience; typing DOMAIN\name still works */ });
            }, 250);
        });
    });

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
            resetDays();
            updateHoliday();
            modal.show();
        });

        // "Book more than one day" (T17p): opening the panel loads the desk's days for the same slot from the server and
        // shows one toggle per day; the picked days are posted as Dates. A closed panel posts nothing extra.
        var moreDays = modalElement.querySelector('[data-ob-more-days]');
        var daysBox = moreDays ? moreDays.querySelector('[data-ob-days]') : null;
        var daysTools = moreDays ? moreDays.querySelector('[data-ob-days-tools]') : null;
        var daysHelp = moreDays ? moreDays.querySelector('[data-ob-days-help]') : null;
        var helpText = daysHelp ? daysHelp.textContent : '';
        var bookText = modalElement.querySelector('[data-ob-book-text]');
        var canBookForOthers = moreDays && moreDays.getAttribute('data-ob-can-book-for-others') === 'true';
        var loadedFor = null;

        var dayInputs = function () {
            return daysBox ? Array.prototype.slice.call(daysBox.querySelectorAll('input[name="Dates"]')) : [];
        };

        var bookingForSelf = function () {
            var checked = modalElement.querySelector('input[name="BookFor"]:checked');
            return !checked || checked.value === 'Self';
        };

        // Days on which the user has another desk cannot be booked for themselves (one desk at a time).
        var applyOwnDays = function () {
            var self = !canBookForOthers || bookingForSelf();
            dayInputs().forEach(function (input) {
                if (input.getAttribute('data-ob-own') === 'true' && input.getAttribute('data-ob-free') === 'true') {
                    input.disabled = self || !moreDays.open;
                    if (input.disabled) {
                        input.checked = false;
                    }
                }
            });
        };

        // Public holidays and closure days (T33, ADR-063): booking one needs the "Book anyway" tick. It is shown and
        // required only while a picked day is a holiday – the dialog's own day, or a day picked in the calendar.
        var holidayBox = modalElement.querySelector('[data-ob-holiday-confirm]');
        var holidayCheck = holidayBox ? holidayBox.querySelector('input[name="ConfirmHoliday"]') : null;
        var holidayNames = holidayBox ? holidayBox.querySelector('[data-ob-holiday-names]') : null;
        var mainHoliday = holidayBox ? holidayBox.getAttribute('data-ob-main-holiday') : null;

        function updateHoliday() {
            if (!holidayBox || !holidayCheck) {
                return;
            }
            var names = [];
            var picking = moreDays && moreDays.open && dayInputs().length > 0;
            if (picking) {
                dayInputs().forEach(function (input) {
                    if (input.checked && !input.disabled && input.getAttribute('data-ob-holiday')) {
                        names.push(input.getAttribute('data-ob-holiday-label') || input.getAttribute('data-ob-holiday'));
                    }
                });
            } else if (mainHoliday) {
                names.push(mainHoliday);
            }
            var show = modalElement.getAttribute('data-ob-current-mode') === 'book' && names.length > 0;
            holidayBox.hidden = !show;
            holidayCheck.disabled = !show;
            holidayCheck.required = show;
            if (!show) {
                holidayCheck.checked = false;
            }
            if (holidayNames && names.length > 0) {
                holidayNames.textContent = names.join(', ');
            }
        }

        var updateCount = function () {
            var count = dayInputs().filter(function (input) { return input.checked && !input.disabled; }).length;
            var counter = moreDays ? moreDays.querySelector('[data-ob-days-count]') : null;
            if (counter) {
                counter.textContent = String(count);
            }
            if (bookText) {
                bookText.textContent = moreDays && moreDays.open && count > 1 ? 'Book ' + count + ' days' : 'Book desk';
            }
            if (daysHelp && count > 0) {
                daysHelp.textContent = helpText;
                daysHelp.classList.remove('text-danger');
            }
            updateHoliday();
        };

        var setDaysEnabled = function (on) {
            dayInputs().forEach(function (input) {
                input.disabled = !on || input.getAttribute('data-ob-free') !== 'true';
            });
            applyOwnDays();
            updateCount();
        };

        var formField = function (name) {
            var input = modalElement.querySelector('form input[type="hidden"][name="' + name + '"]');
            return input ? input.value : '';
        };

        // Same markup as Pages/Shared/_DeskDays.cshtml (T32) – keep the two in step.
        var element = function (tag, className, text) {
            var node = document.createElement(tag);
            if (className) {
                node.className = className;
            }
            if (text !== undefined && text !== null) {
                node.textContent = text;
            }
            return node;
        };

        var icon = function (name, extra) {
            var node = element('i', 'bi ' + name + (extra ? ' ' + extra : ''));
            node.setAttribute('aria-hidden', 'true');
            return node;
        };

        var renderDays = function (calendar) {
            daysBox.replaceChildren();
            var weeks = calendar && Array.isArray(calendar.weeks) ? calendar.weeks : [];
            if (weeks.length === 0) {
                if (daysTools) {
                    daysTools.hidden = true;
                }
                return;
            }

            daysBox.appendChild(element('div', 'ob-cal-title', calendar.title));
            var grid = element('div', 'ob-cal ob-cal-cols-' + calendar.weekdays.length);
            grid.setAttribute('role', 'group');
            grid.setAttribute('aria-label', 'Days to book');
            var hidden = function (node) {
                node.setAttribute('aria-hidden', 'true');
                return node;
            };
            grid.appendChild(hidden(element('div', 'ob-cal-corner')));
            calendar.weekdays.forEach(function (name) {
                grid.appendChild(hidden(element('div', 'ob-cal-head', name)));
            });
            weeks.forEach(function (week) {
                grid.appendChild(hidden(element('div', 'ob-cal-week', 'W' + week.number)));
                week.cells.forEach(function (cell) {
                    if (!cell.isDay) {
                        grid.appendChild(hidden(element('div', 'ob-cal-outside', cell.text)));
                        return;
                    }

                    var id = 'modal-day-' + cell.date;
                    var input = element('input', 'btn-check');
                    input.type = 'checkbox';
                    input.name = 'Dates';
                    input.id = id;
                    input.value = cell.date;
                    input.autocomplete = 'off';
                    input.checked = !!cell.selected;
                    input.setAttribute('data-ob-free', cell.isFree ? 'true' : 'false');
                    input.setAttribute('data-ob-own', cell.own ? 'true' : 'false');
                    if (cell.holiday) {
                        input.setAttribute('data-ob-holiday', cell.holiday);
                        input.setAttribute('data-ob-holiday-label', cell.label.split(' – ')[0] + ' (' + cell.holiday + ')');
                    }

                    var tag = element('label', 'btn btn-sm btn-outline-primary ob-day ob-day-' + cell.css);
                    tag.htmlFor = id;
                    if (cell.note) {
                        tag.title = cell.note;
                    }
                    tag.appendChild(hidden(element('span', 'ob-day-num', cell.text)));
                    if (cell.icon) {
                        tag.appendChild(icon(cell.icon, 'ob-day-icon'));
                    }
                    tag.appendChild(icon('bi-check-lg', 'ob-day-check'));
                    tag.appendChild(element('span', 'visually-hidden', cell.label));
                    grid.appendChild(input);
                    grid.appendChild(tag);
                });
            });
            daysBox.appendChild(grid);

            var legend = element('ul', 'ob-cal-legend');
            (calendar.legend || []).forEach(function (item) {
                var entry = element('li');
                var swatch = hidden(element('span', 'ob-cal-swatch ob-day-' + item.css));
                swatch.appendChild(icon(item.icon));
                entry.appendChild(swatch);
                entry.appendChild(document.createTextNode(item.text));
                legend.appendChild(entry);
            });
            daysBox.appendChild(legend);

            if (daysTools) {
                daysTools.hidden = false;
            }
            setDaysEnabled(moreDays.open);
        };

        var loadDays = function () {
            var desk = deskField ? deskField.value : '';
            if (!desk || loadedFor === desk) {
                return;
            }
            loadedFor = desk;
            daysBox.textContent = 'Loading days…';
            var query = '?handler=DeskDays&desk=' + encodeURIComponent(desk) + '&date=' + encodeURIComponent(formField('Date')) +
                '&slot=' + encodeURIComponent(formField('Slot'));
            if (formField('Start') && formField('End')) {
                query += '&start=' + encodeURIComponent(formField('Start')) + '&end=' + encodeURIComponent(formField('End'));
            }
            fetch(query, { headers: { 'Accept': 'application/json' }, credentials: 'same-origin' })
                .then(function (response) {
                    if (!response.ok) {
                        throw new Error('HTTP ' + response.status);
                    }
                    return response.json();
                })
                .then(function (calendar) {
                    if (loadedFor === desk) {
                        renderDays(calendar);
                    }
                })
                .catch(function () {
                    loadedFor = null;
                    daysBox.textContent = 'The days could not be loaded. Close and open the panel to try again.';
                });
        };

        function resetDays() {
            if (!moreDays) {
                return;
            }
            moreDays.open = false;
            loadedFor = null;
            daysBox.replaceChildren();
            if (daysTools) {
                daysTools.hidden = true;
            }
            updateCount();
        }

        if (moreDays && daysBox) {
            moreDays.addEventListener('toggle', function () {
                if (moreDays.open) {
                    loadDays();
                }
                setDaysEnabled(moreDays.open);
            });
            daysBox.addEventListener('change', updateCount);
            modalElement.addEventListener('change', function (event) {
                if (event.target instanceof HTMLInputElement && event.target.name === 'BookFor') {
                    applyOwnDays();
                    updateCount();
                }
            });
            // Holidays are never picked in bulk (owner 2026-12-02) – only one by one, with the confirmation.
            moreDays.querySelector('[data-ob-days-all]').addEventListener('click', function () {
                dayInputs().forEach(function (input) {
                    if (!input.disabled && !input.getAttribute('data-ob-holiday')) {
                        input.checked = true;
                    }
                });
                updateCount();
            });
            moreDays.querySelector('[data-ob-days-none]').addEventListener('click', function () {
                dayInputs().forEach(function (input) {
                    input.checked = false;
                });
                updateCount();
            });
        }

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
            if (moreDays && moreDays.open && dayInputs().length > 0
                && !dayInputs().some(function (input) { return input.checked && !input.disabled; })) {
                event.preventDefault();
                if (daysHelp) {
                    daysHelp.textContent = 'Pick at least one day.';
                    daysHelp.classList.add('text-danger');
                }
                return;
            }
            form.setAttribute('data-submitted', 'true');
        });
    }

    // "Find colleague" link (T17o): scroll to the note above the plan (the marker itself sits in the zoomable stage);
    // without a plan to the highlighted tile in the list. Match the value: Razor always renders data-* attributes,
    // so every desk carries data-ob-highlight="" and only the highlighted one has "true".
    var highlighted = document.querySelector('[data-ob-highlight="true"]');
    if (highlighted) {
        var reduce = window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches;
        var hasPlan = !!highlighted.closest('[data-testid="floor-plan"]');
        var target = hasPlan ? document.querySelector('[data-testid="highlight-info"]') || highlighted : highlighted;
        target.scrollIntoView({ block: hasPlan ? 'start' : 'center', behavior: reduce ? 'auto' : 'smooth' });
    }
})();
