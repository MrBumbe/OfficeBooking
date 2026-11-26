// Floor plan editor (T17b, T17g). Desks mode: select a desk in the list (or on the plan), click the plan to place it,
// drag a marker to move it, arrow keys nudge it (Shift = larger steps), Delete removes it from the plan. Ctrl/⌘/Shift +
// click selects several desks; dragging or nudging one moves them all. A desk can be given a shape ("Draw as shape"):
// corner handles resize it, the round handle rotates it (snaps to 0/90/180/270° unless Alt is held), Alt + arrows change
// its size and [ / ] its rotation; "Apply this size/rotation" copies the primary desk's values to the other selected
// desks. Areas mode: select an area, drag on the plan to draw its rectangle, drag the rectangle to move it.
// "Save layout" posts the whole layout as JSON; nothing is stored before that. Positions are fractions (0–1) of the image;
// desk sizes are fractions of the image width (so shapes keep their proportions when rotated).
(function () {
    'use strict';

    var editor = document.querySelector('[data-ob-editor]');
    var dataElement = document.getElementById('plan-data');
    if (!editor || !dataElement || !window.obFloorPlan) {
        return;
    }

    var MIN_SIZE = 0.002;
    var MAX_SIZE = 0.5;
    var SNAP_DEGREES = 5;
    var DEFAULT_SIZE = { w: 0.05, h: 0.025 };

    var viewport = editor.querySelector('[data-ob-plan]');
    var stage = viewport.querySelector('[data-ob-plan-stage]');
    var help = editor.querySelector('[data-ob-editor-help]');
    var selectedLabel = editor.querySelector('[data-ob-selected]');
    var removeButton = editor.querySelector('[data-ob-remove]');
    var dirtyLabel = editor.querySelector('[data-ob-dirty]');
    var saveForm = editor.querySelector('[data-ob-save-form]');
    var layoutField = editor.querySelector('[data-ob-layout]');
    var shapePanel = editor.querySelector('[data-ob-shape-panel]');
    var shapeHelp = editor.querySelector('[data-ob-shape-help]');
    var shapeFields = editor.querySelector('[data-ob-shape-fields]');
    var makeShapeButton = editor.querySelector('[data-ob-make-shape]');
    var resetDotButton = editor.querySelector('[data-ob-reset-dot]');
    var multiPanel = editor.querySelector('[data-ob-multi]');
    var applyLabel = editor.querySelector('[data-ob-apply-label]');

    var data = JSON.parse(dataElement.textContent || '{}');
    var desks = new Map();
    var areas = new Map();
    (data.desks || []).forEach(function (d) { desks.set(d.id, d); });
    (data.areas || []).forEach(function (a) { areas.set(a.id, a); });

    var mode = 'desks';
    var selected = null; // primary selection: { kind: 'desks' | 'areas', id }
    var group = new Set(); // all selected desk ids (desks mode; includes the primary)
    var dirty = false;
    var drag = null;
    var lastSize = null;

    var round = function (value) { return Math.round(value * 10000) / 10000; };
    var clamp = function (value, min, max) { return Math.min(max, Math.max(min, value)); };
    var pct = function (value) { return (value * 100).toFixed(2) + '%'; };
    var isPlaced = function (item) { return typeof item.x === 'number' && typeof item.y === 'number'; };
    var hasShape = function (area) { return isPlaced(area) && typeof area.w === 'number' && typeof area.h === 'number'; };
    var isDeskShape = function (desk) { return isPlaced(desk) && typeof desk.w === 'number' && typeof desk.h === 'number'; };
    var size = function (value) { return round(clamp(value, MIN_SIZE, MAX_SIZE)); };

    /** Rotation in degrees, normalised to 0 ≤ r < 360 with 1 decimal (as the server stores it). */
    function normalizeRotation(degrees) {
        var r = Math.round((((degrees % 360) + 360) % 360) * 10) / 10;
        return r >= 360 ? 0 : r;
    }

    /** Snaps to 0/90/180/270° when within a few degrees (unless free rotation is requested). */
    function snapRotation(degrees, free) {
        var r = normalizeRotation(degrees);
        if (free) {
            return r;
        }
        var nearest = Math.round(r / 90) * 90;
        return Math.abs(r - nearest) <= SNAP_DEGREES ? normalizeRotation(nearest) : r;
    }

    // Existing shapes give the default size of the next "Draw as shape".
    desks.forEach(function (d) {
        if (!lastSize && isDeskShape(d)) {
            lastSize = { w: d.w, h: d.h };
        }
    });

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
            el.title = desk.label;
            el.setAttribute('data-ob-desk', desk.id);
            el.setAttribute('data-testid', 'plan-edit-desk');
            el.setAttribute('data-desk-code', desk.code);
            el.setAttribute('tabindex', '-1');
            stage.appendChild(el);
            desk.el = el;
            desk.elShape = null;
        }
        return desk.el;
    }

    function buildDeskContent(desk, shape) {
        var el = desk.el;
        el.textContent = '';
        if (!shape) {
            el.textContent = desk.code;
            return;
        }
        var code = document.createElement('span');
        code.className = 'ob-plan-desk-code';
        code.textContent = desk.code;
        el.appendChild(code);
    }

    function renderHandles(desk, show) {
        var existing = desk.el.querySelectorAll('[data-ob-handle]');
        if (!show) {
            existing.forEach(function (h) { h.remove(); });
            return;
        }
        if (existing.length) {
            return;
        }
        ['nw', 'ne', 'se', 'sw', 'rotate'].forEach(function (name) {
            var handle = document.createElement('span');
            handle.className = 'ob-plan-handle';
            handle.setAttribute('data-ob-handle', name);
            handle.setAttribute('data-testid', 'plan-handle-' + name);
            handle.setAttribute('aria-hidden', 'true');
            handle.title = name === 'rotate' ? 'Drag to rotate (hold Alt to turn off snapping)' : 'Drag to resize';
            desk.el.appendChild(handle);
        });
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
        var shape = isDeskShape(desk);
        if (desk.elShape !== shape) {
            buildDeskContent(desk, shape);
            desk.elShape = shape;
        }
        el.classList.toggle('is-shape', shape);
        el.style.left = pct(desk.x);
        el.style.top = pct(desk.y);
        if (shape) {
            el.style.width = (desk.w * 100).toFixed(3) + '%';
            el.style.aspectRatio = desk.w + ' / ' + desk.h;
            el.style.setProperty('--ob-desk-rot', (desk.r || 0) + 'deg');
            el.setAttribute('data-rotation', String(desk.r || 0));
        } else {
            el.style.width = '';
            el.style.aspectRatio = '';
            el.style.removeProperty('--ob-desk-rot');
            el.removeAttribute('data-rotation');
        }
        var isPrimary = !!selected && selected.kind === 'desks' && selected.id === desk.id;
        el.classList.toggle('is-selected', group.has(desk.id));
        el.classList.toggle('is-primary', isPrimary && group.size > 1);
        renderHandles(desk, shape && isPrimary && mode === 'desks');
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
                badge.textContent = !on ? 'Not placed' : kind === 'desks' && isDeskShape(item) ? 'Shape' : 'On plan';
                badge.className = 'badge ' + (on ? 'text-bg-success' : 'text-bg-light border');
                var isSelected = kind === 'desks' ? group.has(item.id) : !!selected && selected.kind === kind && selected.id === item.id;
                li.classList.toggle('is-selected', isSelected);
                li.setAttribute('aria-pressed', isSelected ? 'true' : 'false');
            });
            var count = editor.querySelector('[data-ob-count="' + kind + '"]');
            if (count) {
                count.textContent = placed + ' of ' + items.size + ' on the plan';
            }
        });
    }

    function renderShapePanel(item) {
        var desk = mode === 'desks' && item && isPlaced(item) ? item : null;
        shapePanel.hidden = !desk;
        if (!desk) {
            return;
        }
        var shape = isDeskShape(desk);
        makeShapeButton.hidden = shape;
        resetDotButton.hidden = !shape;
        shapeFields.hidden = !shape;
        shapeHelp.textContent = shape
            ? 'Drag the corners to resize, the round handle to rotate. Sizes are % of the plan width.'
            : 'Shown as a dot. Give the desk its real size on the plan to colour its whole footprint.';
        if (shape) {
            setField('w', (desk.w * 100).toFixed(2));
            setField('h', (desk.h * 100).toFixed(2));
            setField('r', String(desk.r || 0));
        }
        var others = selectedDesks().filter(function (d) { return d.id !== desk.id; }).length;
        multiPanel.hidden = !shape || others === 0;
        applyLabel.textContent = 'Apply this size to ' + others + ' other selected ' + (others === 1 ? 'desk' : 'desks');
    }

    function setField(name, value) {
        var input = shapeFields.querySelector('[data-ob-shape-field="' + name + '"]');
        if (input && document.activeElement !== input) {
            input.value = value;
        }
    }

    function renderSelection() {
        var item = current();
        if (!item) {
            selectedLabel.textContent = 'Nothing';
        } else if (selected.kind === 'desks' && group.size > 1) {
            selectedLabel.textContent = group.size + ' desks (last: ' + item.code + ')';
        } else {
            selectedLabel.textContent = selected.kind === 'desks' ? 'Desk ' + item.label : 'Area ' + item.name;
        }
        removeButton.disabled = !item || !(selected.kind === 'desks'
            ? selectedDesks().some(isPlaced)
            : hasShape(item));

        var text;
        if (mode === 'desks') {
            text = !item
                ? 'Select a desk in the list (or on the plan), then click its place on the plan. Drag markers to move them.'
                : group.size > 1
                    ? 'Drag one of the selected desks to move them all, or use the arrow keys. Click the plan to put desk ' + item.code + ' there.'
                    : 'Click the plan to put desk ' + item.code + ' there' + (isPlaced(item) ? ', drag its marker, or use the arrow keys.' : '.');
        } else {
            text = item
                ? 'Drag on the plan to draw the rectangle of area ' + item.name + (hasShape(item) ? ', or drag the rectangle to move it.' : '.')
                : 'Select an area in the list, then drag on the plan to draw its rectangle.';
        }
        help.textContent = text;
        editor.classList.toggle('is-placing', mode === 'desks' && !!item);
        editor.classList.toggle('is-drawing', mode === 'areas' && !!item);
        renderShapePanel(item);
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

    function selectedDesks() {
        var list = [];
        group.forEach(function (id) {
            var desk = desks.get(id);
            if (desk) {
                list.push(desk);
            }
        });
        return list;
    }

    function markDirty() {
        if (!dirty) {
            dirty = true;
            dirtyLabel.textContent = 'Unsaved changes.';
            dirtyLabel.classList.add('text-warning-emphasis', 'fw-semibold');
        }
    }

    /** Selects an item; with additive (Ctrl/⌘/Shift) a desk is added to / removed from the multi-selection. */
    function select(kind, id, additive) {
        if (kind === 'desks' && additive && id) {
            if (group.has(id) && group.size > 1) {
                group.delete(id);
                if (selected && selected.id === id) {
                    var next = group.values().next().value;
                    selected = { kind: 'desks', id: next };
                }
            } else {
                group.add(id);
                selected = { kind: 'desks', id: id };
            }
        } else {
            selected = id ? { kind: kind, id: id } : null;
            group = new Set(kind === 'desks' && id ? [id] : []);
        }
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
            group = new Set();
        }
        render();
    }

    function rememberSize(desk) {
        if (isDeskShape(desk)) {
            lastSize = { w: desk.w, h: desk.h };
        }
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
        var activate = function (li, additive) {
            var id = li.getAttribute('data-ob-item');
            if (additive) {
                select(kind, id, true);
                return;
            }
            var only = selected && selected.kind === kind && selected.id === id && group.size <= 1;
            select(kind, only ? null : id, false);
        };
        list.addEventListener('click', function (event) {
            var li = event.target instanceof Element ? event.target.closest('[data-ob-item]') : null;
            if (li) {
                activate(li, event.ctrlKey || event.metaKey || event.shiftKey);
            }
        });
        list.addEventListener('keydown', function (event) {
            var li = event.target instanceof Element ? event.target.closest('[data-ob-item]') : null;
            if (li && (event.key === 'Enter' || event.key === ' ')) {
                event.preventDefault();
                activate(li, event.ctrlKey || event.metaKey || event.shiftKey);
            }
        });
    });

    removeButton.addEventListener('click', function () {
        var item = current();
        if (!item) {
            return;
        }
        if (selected.kind === 'desks') {
            selectedDesks().forEach(function (d) {
                d.x = null;
                d.y = null;
                d.w = null;
                d.h = null;
                d.r = 0;
            });
        } else {
            item.x = null;
            item.y = null;
            item.w = null;
            item.h = null;
        }
        markDirty();
        render();
    });

    makeShapeButton.addEventListener('click', function () {
        var desk = current();
        if (!desk || !isPlaced(desk)) {
            return;
        }
        var initial = lastSize || DEFAULT_SIZE;
        desk.w = initial.w;
        desk.h = initial.h;
        desk.r = 0;
        rememberSize(desk);
        markDirty();
        render();
    });

    resetDotButton.addEventListener('click', function () {
        selectedDesks().forEach(function (d) {
            d.w = null;
            d.h = null;
            d.r = 0;
        });
        markDirty();
        render();
    });

    shapeFields.addEventListener('change', function (event) {
        var input = event.target instanceof HTMLInputElement ? event.target : null;
        var desk = current();
        if (!input || !desk || !isDeskShape(desk)) {
            return;
        }
        var value = parseFloat(input.value);
        var field = input.getAttribute('data-ob-shape-field');
        if (!isFinite(value)) {
            render();
            return;
        }
        if (field === 'w') {
            desk.w = size(value / 100);
        } else if (field === 'h') {
            desk.h = size(value / 100);
        } else {
            desk.r = normalizeRotation(value);
        }
        rememberSize(desk);
        markDirty();
        input.value = field === 'r' ? String(desk.r) : (desk[field] * 100).toFixed(2);
        render();
    });

    multiPanel.addEventListener('click', function (event) {
        var button = event.target instanceof Element ? event.target.closest('[data-ob-apply]') : null;
        var source = current();
        if (!button || !source || !isDeskShape(source)) {
            return;
        }
        var what = button.getAttribute('data-ob-apply');
        selectedDesks().forEach(function (d) {
            if (d === source || !isPlaced(d)) {
                return;
            }
            if (what === 'size') {
                d.w = source.w;
                d.h = source.h;
                d.r = typeof d.r === 'number' ? d.r : 0;
            } else if (isDeskShape(d)) {
                d.r = source.r || 0;
            }
        });
        markDirty();
        render();
    });

    // ---- plan interactions ---------------------------------------------------------------------------------------

    /** Pointer position in "width units": x and y both as fractions of the image width (uniform in both axes). */
    function toUnits(clientX, clientY) {
        var rect = stage.getBoundingClientRect();
        return { x: (clientX - rect.left) / rect.width, y: (clientY - rect.top) / rect.width, k: rect.height / rect.width };
    }

    function rotateVector(x, y, radians) {
        var c = Math.cos(radians);
        var s = Math.sin(radians);
        return { x: x * c - y * s, y: x * s + y * c };
    }

    var CORNERS = { nw: [-1, -1], ne: [1, -1], se: [1, 1], sw: [-1, 1] };

    viewport.addEventListener('pointerdown', function (event) {
        if (event.pointerType === 'mouse' && event.button !== 0) {
            return;
        }
        var target = event.target instanceof Element ? event.target : null;
        var p = zoom.toPlan(event.clientX, event.clientY);

        var handle = target ? target.closest('[data-ob-handle]') : null;
        var desk;
        if (mode === 'desks' && handle) {
            desk = desks.get(handle.closest('[data-ob-desk]').getAttribute('data-ob-desk'));
            var name = handle.getAttribute('data-ob-handle');
            if (name === 'rotate') {
                var box = desk.el.getBoundingClientRect();
                drag = { kind: 'rotate', item: desk, cx: box.left + box.width / 2, cy: box.top + box.height / 2, moved: false, id: event.pointerId };
            } else {
                var u = toUnits(event.clientX, event.clientY);
                var theta = (desk.r || 0) * Math.PI / 180;
                var corner = CORNERS[name];
                var offset = rotateVector(-corner[0] * desk.w / 2, -corner[1] * desk.h / 2, theta);
                drag = {
                    kind: 'resize', item: desk, sx: corner[0], sy: corner[1], theta: theta, k: u.k,
                    ax: desk.x + offset.x, ay: desk.y * u.k + offset.y, moved: false, id: event.pointerId,
                };
            }
            handle.setPointerCapture(event.pointerId);
            event.preventDefault();
            event.stopPropagation();
            return;
        }

        var marker = target ? target.closest('[data-ob-desk]') : null;
        if (mode === 'desks' && marker) {
            desk = desks.get(marker.getAttribute('data-ob-desk'));
            var additive = event.ctrlKey || event.metaKey || event.shiftKey;
            if (additive) {
                select('desks', desk.id, true);
            } else if (!group.has(desk.id)) {
                select('desks', desk.id, false);
            } else {
                selected = { kind: 'desks', id: desk.id };
                render();
            }
            var moving = selectedDesks().filter(isPlaced).map(function (d) { return { desk: d, x: d.x, y: d.y }; });
            drag = { kind: 'desk', item: desk, start: p, moving: moving, moved: false, id: event.pointerId };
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
            var dx = p.x - drag.start.x;
            var dy = p.y - drag.start.y;
            drag.moving.forEach(function (m) {
                m.desk.x = round(clamp(m.x + dx, 0, 1));
                m.desk.y = round(clamp(m.y + dy, 0, 1));
                renderDesk(m.desk);
            });
        } else if (drag.kind === 'rotate') {
            var angle = Math.atan2(event.clientX - drag.cx, -(event.clientY - drag.cy)) * 180 / Math.PI;
            drag.item.r = snapRotation(angle, event.altKey);
            renderDesk(drag.item);
            renderShapePanel(drag.item);
        } else if (drag.kind === 'resize') {
            var u = toUnits(event.clientX, event.clientY);
            var local = rotateVector(u.x - drag.ax, u.y - drag.ay, -drag.theta);
            var w = size(drag.sx * local.x);
            var h = size(drag.sy * local.y);
            var centre = rotateVector(drag.sx * w / 2, drag.sy * h / 2, drag.theta);
            drag.item.w = w;
            drag.item.h = h;
            drag.item.x = round(clamp(drag.ax + centre.x, 0, 1));
            drag.item.y = round(clamp((drag.ay + centre.y) / drag.k, 0, 1));
            renderDesk(drag.item);
            renderShapePanel(drag.item);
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
            if (finished.kind === 'resize') {
                rememberSize(finished.item);
            }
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

    // Keyboard (not while typing in a field): arrows move the selection, Alt + arrows resize the primary desk shape,
    // [ / ] rotate it, Delete takes the selection off the plan.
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

        if (event.key === 'Delete' || event.key === 'Backspace') {
            event.preventDefault();
            removeButton.click();
            return;
        }

        if (selected.kind === 'desks' && isDeskShape(item) && (event.code === 'BracketLeft' || event.code === 'BracketRight')) {
            event.preventDefault();
            var turn = (event.shiftKey ? 15 : 1) * (event.code === 'BracketLeft' ? -1 : 1);
            item.r = normalizeRotation((item.r || 0) + turn);
            markDirty();
            render();
            return;
        }

        var dx = 0;
        var dy = 0;
        switch (event.key) {
            case 'ArrowLeft': dx = -1; break;
            case 'ArrowRight': dx = 1; break;
            case 'ArrowUp': dy = -1; break;
            case 'ArrowDown': dy = 1; break;
            default: return;
        }
        event.preventDefault();

        if (event.altKey && selected.kind === 'desks') {
            if (!isDeskShape(item)) {
                return;
            }
            var grow = event.shiftKey ? 0.005 : 0.001;
            item.w = size(item.w + dx * grow);
            item.h = size(item.h + dy * grow);
            rememberSize(item);
        } else {
            var step = event.shiftKey ? 0.02 : 0.005;
            if (selected.kind === 'desks') {
                selectedDesks().filter(isPlaced).forEach(function (d) {
                    d.x = round(clamp(d.x + dx * step, 0, 1));
                    d.y = round(clamp(d.y + dy * step, 0, 1));
                });
            } else {
                item.x = round(clamp(item.x + dx * step, 0, 1 - item.w));
                item.y = round(clamp(item.y + dy * step, 0, 1 - item.h));
            }
        }
        markDirty();
        render();
    });

    // ---- save ----------------------------------------------------------------------------------------------------

    saveForm.addEventListener('submit', function () {
        var layout = { desks: [], areas: [] };
        desks.forEach(function (d) {
            if (!isPlaced(d)) {
                return;
            }
            var entry = { id: d.id, x: d.x, y: d.y };
            if (isDeskShape(d)) {
                entry.w = d.w;
                entry.h = d.h;
                entry.r = d.r || 0;
            }
            layout.desks.push(entry);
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
