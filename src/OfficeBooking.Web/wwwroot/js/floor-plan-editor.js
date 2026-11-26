// Floor plan editor (T17b). Desks mode: select a desk in the list (or on the plan), click the plan to place it, drag a
// marker to move it, arrow keys nudge it (Shift = larger steps), Delete removes it from the plan. Areas mode: select an
// area, drag on the plan to draw its rectangle, drag the rectangle to move it. "Save layout" posts the whole layout as
// JSON; nothing is stored before that. Positions are fractions (0–1) of the image.
(function () {
    'use strict';

    var editor = document.querySelector('[data-ob-editor]');
    var dataElement = document.getElementById('plan-data');
    if (!editor || !dataElement || !window.obFloorPlan) {
        return;
    }

    var viewport = editor.querySelector('[data-ob-plan]');
    var stage = viewport.querySelector('[data-ob-plan-stage]');
    var help = editor.querySelector('[data-ob-editor-help]');
    var selectedLabel = editor.querySelector('[data-ob-selected]');
    var removeButton = editor.querySelector('[data-ob-remove]');
    var dirtyLabel = editor.querySelector('[data-ob-dirty]');
    var saveForm = editor.querySelector('[data-ob-save-form]');
    var layoutField = editor.querySelector('[data-ob-layout]');

    var data = JSON.parse(dataElement.textContent || '{}');
    var desks = new Map();
    var areas = new Map();
    (data.desks || []).forEach(function (d) { desks.set(d.id, d); });
    (data.areas || []).forEach(function (a) { areas.set(a.id, a); });

    var mode = 'desks';
    var selected = null; // { kind: 'desks' | 'areas', id }
    var dirty = false;
    var drag = null;

    var round = function (value) { return Math.round(value * 10000) / 10000; };
    var clamp = function (value, min, max) { return Math.min(max, Math.max(min, value)); };
    var pct = function (value) { return (value * 100).toFixed(2) + '%'; };
    var isPlaced = function (item) { return typeof item.x === 'number' && typeof item.y === 'number'; };
    var hasShape = function (area) { return isPlaced(area) && typeof area.w === 'number' && typeof area.h === 'number'; };

    var zoom = window.obFloorPlan.attach(viewport, {
        canPan: function (event) {
            var target = event.target instanceof Element ? event.target : null;
            if (target && target.closest('.ob-plan-desk, .ob-plan-area')) {
                return false;
            }
            return !(mode === 'areas' && selected && selected.kind === 'areas');
        },
    });

    // ---- rendering -----------------------------------------------------------------------------------------------

    function deskElement(desk) {
        if (!desk.el) {
            var el = document.createElement('span');
            el.className = 'ob-plan-desk ' + (desk.active && desk.bookable ? 'ob-plan-desk-free' : 'ob-plan-desk-unavailable');
            el.textContent = desk.code;
            el.title = desk.label;
            el.setAttribute('data-ob-desk', desk.id);
            el.setAttribute('data-testid', 'plan-edit-desk');
            el.setAttribute('data-desk-code', desk.code);
            el.setAttribute('tabindex', '-1');
            stage.appendChild(el);
            desk.el = el;
        }
        return desk.el;
    }

    function areaElement(area) {
        if (!area.el) {
            var el = document.createElement('div');
            el.className = 'ob-plan-area';
            el.setAttribute('data-ob-area', area.id);
            el.setAttribute('data-testid', 'plan-edit-area');
            var name = document.createElement('span');
            name.className = 'ob-plan-area-name';
            name.textContent = area.name;
            el.appendChild(name);
            stage.insertBefore(el, stage.querySelector('.ob-plan-desk'));
            area.el = el;
        }
        return area.el;
    }

    function renderDesk(desk) {
        if (!isPlaced(desk)) {
            if (desk.el) {
                desk.el.remove();
                desk.el = null;
            }
            return;
        }
        var el = deskElement(desk);
        el.style.left = pct(desk.x);
        el.style.top = pct(desk.y);
        el.classList.toggle('is-selected', !!selected && selected.kind === 'desks' && selected.id === desk.id);
    }

    function renderArea(area) {
        if (!hasShape(area)) {
            if (area.el) {
                area.el.remove();
                area.el = null;
            }
            return;
        }
        var el = areaElement(area);
        el.style.left = pct(area.x);
        el.style.top = pct(area.y);
        el.style.width = pct(area.w);
        el.style.height = pct(area.h);
        el.classList.toggle('is-selected', !!selected && selected.kind === 'areas' && selected.id === area.id);
    }

    function renderLists() {
        editor.querySelectorAll('[data-ob-list]').forEach(function (list) {
            var kind = list.getAttribute('data-ob-list');
            var items = kind === 'desks' ? desks : areas;
            var placed = 0;
            list.querySelectorAll('[data-ob-item]').forEach(function (li) {
                var item = items.get(li.getAttribute('data-ob-item'));
                if (!item) {
                    return;
                }
                var on = kind === 'desks' ? isPlaced(item) : hasShape(item);
                placed += on ? 1 : 0;
                var badge = li.querySelector('[data-ob-badge]');
                badge.textContent = on ? 'On plan' : 'Not placed';
                badge.className = 'badge ' + (on ? 'text-bg-success' : 'text-bg-light border');
                var isSelected = !!selected && selected.kind === kind && selected.id === item.id;
                li.classList.toggle('is-selected', isSelected);
                li.setAttribute('aria-pressed', isSelected ? 'true' : 'false');
            });
            var count = editor.querySelector('[data-ob-count="' + kind + '"]');
            if (count) {
                count.textContent = placed + ' of ' + items.size + ' on the plan';
            }
        });
    }

    function renderSelection() {
        var item = current();
        selectedLabel.textContent = item ? (selected.kind === 'desks' ? 'Desk ' + item.label : 'Area ' + item.name) : 'Nothing';
        removeButton.disabled = !item || !(selected.kind === 'desks' ? isPlaced(item) : hasShape(item));

        var text;
        if (mode === 'desks') {
            text = item
                ? 'Click the plan to put desk ' + item.code + ' there' + (isPlaced(item) ? ', drag its marker, or use the arrow keys.' : '.')
                : 'Select a desk in the list (or on the plan), then click its place on the plan. Drag markers to move them.';
        } else {
            text = item
                ? 'Drag on the plan to draw the rectangle of area ' + item.name + (hasShape(item) ? ', or drag the rectangle to move it.' : '.')
                : 'Select an area in the list, then drag on the plan to draw its rectangle.';
        }
        help.textContent = text;
        editor.classList.toggle('is-placing', mode === 'desks' && !!item);
        editor.classList.toggle('is-drawing', mode === 'areas' && !!item);
    }

    function render() {
        desks.forEach(renderDesk);
        areas.forEach(renderArea);
        renderLists();
        renderSelection();
    }

    function current() {
        if (!selected) {
            return null;
        }
        return (selected.kind === 'desks' ? desks : areas).get(selected.id) || null;
    }

    function markDirty() {
        if (!dirty) {
            dirty = true;
            dirtyLabel.textContent = 'Unsaved changes.';
            dirtyLabel.classList.add('text-warning-emphasis', 'fw-semibold');
        }
    }

    function select(kind, id) {
        selected = id ? { kind: kind, id: id } : null;
        render();
    }

    function setMode(next) {
        mode = next;
        editor.classList.toggle('is-mode-areas', mode === 'areas');
        editor.querySelectorAll('[data-ob-panel]').forEach(function (panel) {
            panel.hidden = panel.getAttribute('data-ob-panel') !== mode;
        });
        if (selected && selected.kind !== mode) {
            selected = null;
        }
        render();
    }

    // ---- list & toolbar ------------------------------------------------------------------------------------------

    editor.querySelectorAll('input[name="plan-mode"]').forEach(function (radio) {
        radio.addEventListener('change', function () {
            if (radio.checked) {
                setMode(radio.value);
            }
        });
    });

    editor.querySelectorAll('[data-ob-list]').forEach(function (list) {
        var kind = list.getAttribute('data-ob-list');
        var activate = function (li) {
            var id = li.getAttribute('data-ob-item');
            select(kind, selected && selected.kind === kind && selected.id === id ? null : id);
        };
        list.addEventListener('click', function (event) {
            var li = event.target instanceof Element ? event.target.closest('[data-ob-item]') : null;
            if (li) {
                activate(li);
            }
        });
        list.addEventListener('keydown', function (event) {
            var li = event.target instanceof Element ? event.target.closest('[data-ob-item]') : null;
            if (li && (event.key === 'Enter' || event.key === ' ')) {
                event.preventDefault();
                activate(li);
            }
        });
    });

    removeButton.addEventListener('click', function () {
        var item = current();
        if (!item) {
            return;
        }
        item.x = null;
        item.y = null;
        if (selected.kind === 'areas') {
            item.w = null;
            item.h = null;
        }
        markDirty();
        render();
    });

    // ---- plan interactions ---------------------------------------------------------------------------------------

    viewport.addEventListener('pointerdown', function (event) {
        if (event.pointerType === 'mouse' && event.button !== 0) {
            return;
        }
        var target = event.target instanceof Element ? event.target : null;
        var p = zoom.toPlan(event.clientX, event.clientY);

        var marker = target ? target.closest('[data-ob-desk]') : null;
        if (mode === 'desks' && marker) {
            var desk = desks.get(marker.getAttribute('data-ob-desk'));
            select('desks', desk.id);
            drag = { kind: 'desk', item: desk, dx: desk.x - p.x, dy: desk.y - p.y, moved: false, id: event.pointerId };
            marker.setPointerCapture(event.pointerId);
            event.preventDefault();
            return;
        }

        var shape = target ? target.closest('[data-ob-area]') : null;
        if (mode === 'areas' && shape) {
            var area = areas.get(shape.getAttribute('data-ob-area'));
            select('areas', area.id);
            drag = { kind: 'move-area', item: area, dx: area.x - p.x, dy: area.y - p.y, moved: false, id: event.pointerId };
            shape.setPointerCapture(event.pointerId);
            event.preventDefault();
            return;
        }

        var item = current();
        if (mode === 'areas' && item && event.isPrimary) {
            var draft = document.createElement('div');
            draft.className = 'ob-plan-area ob-plan-draft';
            stage.appendChild(draft);
            drag = { kind: 'draw', item: item, x0: p.x, y0: p.y, draft: draft, moved: false, id: event.pointerId };
            viewport.setPointerCapture(event.pointerId);
            event.preventDefault();
        }
    });

    viewport.addEventListener('pointermove', function (event) {
        if (!drag || drag.id !== event.pointerId) {
            return;
        }
        var p = zoom.toPlan(event.clientX, event.clientY);
        drag.moved = true;
        if (drag.kind === 'desk') {
            drag.item.x = round(clamp(p.x + drag.dx, 0, 1));
            drag.item.y = round(clamp(p.y + drag.dy, 0, 1));
            renderDesk(drag.item);
        } else if (drag.kind === 'move-area') {
            var a = drag.item;
            a.x = round(clamp(p.x + drag.dx, 0, 1 - a.w));
            a.y = round(clamp(p.y + drag.dy, 0, 1 - a.h));
            renderArea(a);
        } else if (drag.kind === 'draw') {
            var r = rectOf(drag.x0, drag.y0, p.x, p.y);
            drag.draft.style.left = pct(r.x);
            drag.draft.style.top = pct(r.y);
            drag.draft.style.width = pct(r.w);
            drag.draft.style.height = pct(r.h);
        }
    });

    function endDrag(event) {
        if (!drag || drag.id !== event.pointerId) {
            return;
        }
        var finished = drag;
        drag = null;
        if (finished.kind === 'draw') {
            finished.draft.remove();
            var p = zoom.toPlan(event.clientX, event.clientY);
            var r = rectOf(finished.x0, finished.y0, p.x, p.y);
            if (finished.moved && r.w >= 0.01 && r.h >= 0.01) {
                finished.item.x = r.x;
                finished.item.y = r.y;
                finished.item.w = r.w;
                finished.item.h = r.h;
                markDirty();
            }
        } else if (finished.moved) {
            markDirty();
        }
        // The click that follows a marker drag must not place the selected desk again.
        lastDragEnd = Date.now();
        render();
    }

    var lastDragEnd = 0;
    viewport.addEventListener('pointerup', endDrag);
    viewport.addEventListener('pointercancel', endDrag);

    viewport.addEventListener('click', function (event) {
        if (mode !== 'desks' || Date.now() - lastDragEnd < 50) {
            return;
        }
        var target = event.target instanceof Element ? event.target : null;
        if (target && target.closest('[data-ob-desk]')) {
            return;
        }
        var desk = current();
        if (!desk) {
            return;
        }
        var p = zoom.toPlan(event.clientX, event.clientY);
        desk.x = round(p.x);
        desk.y = round(p.y);
        markDirty();
        render();
    });

    function rectOf(x0, y0, x1, y1) {
        var x = round(clamp(Math.min(x0, x1), 0, 1));
        var y = round(clamp(Math.min(y0, y1), 0, 1));
        return {
            x: x,
            y: y,
            w: round(clamp(Math.abs(x1 - x0), 0, 1 - x)),
            h: round(clamp(Math.abs(y1 - y0), 0, 1 - y)),
        };
    }

    // Keyboard: nudge or remove the selected desk / area (not while typing in a field).
    document.addEventListener('keydown', function (event) {
        var item = current();
        var target = event.target;
        if (!item || (target instanceof HTMLElement && target.closest('input, select, textarea'))) {
            return;
        }
        var placed = selected.kind === 'desks' ? isPlaced(item) : hasShape(item);
        if (!placed) {
            return;
        }

        var step = event.shiftKey ? 0.02 : 0.005;
        var dx = 0;
        var dy = 0;
        switch (event.key) {
            case 'ArrowLeft': dx = -step; break;
            case 'ArrowRight': dx = step; break;
            case 'ArrowUp': dy = -step; break;
            case 'ArrowDown': dy = step; break;
            case 'Delete':
            case 'Backspace':
                event.preventDefault();
                removeButton.click();
                return;
            default:
                return;
        }

        event.preventDefault();
        if (selected.kind === 'desks') {
            item.x = round(clamp(item.x + dx, 0, 1));
            item.y = round(clamp(item.y + dy, 0, 1));
        } else {
            item.x = round(clamp(item.x + dx, 0, 1 - item.w));
            item.y = round(clamp(item.y + dy, 0, 1 - item.h));
        }
        markDirty();
        render();
    });

    // ---- save ----------------------------------------------------------------------------------------------------

    saveForm.addEventListener('submit', function () {
        var layout = { desks: [], areas: [] };
        desks.forEach(function (d) {
            if (isPlaced(d)) {
                layout.desks.push({ id: d.id, x: d.x, y: d.y });
            }
        });
        areas.forEach(function (a) {
            if (hasShape(a)) {
                layout.areas.push({ id: a.id, x: a.x, y: a.y, w: a.w, h: a.h });
            }
        });
        layoutField.value = JSON.stringify(layout);
        dirty = false;
    });

    window.addEventListener('beforeunload', function (event) {
        if (dirty) {
            event.preventDefault();
            event.returnValue = '';
        }
    });

    setMode('desks');
})();
