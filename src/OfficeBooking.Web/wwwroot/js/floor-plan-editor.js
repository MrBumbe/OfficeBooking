// Floor plan editor (T17b, T17g). Desks mode: select a desk in the list (or on the plan), click the plan to place it,
// drag a marker to move it, arrow keys nudge it (Shift = larger steps), Delete removes it from the plan. Ctrl/⌘/Shift +
// click selects several desks; dragging or nudging one moves them all. A desk can be given a shape ("Draw as shape"):
// corner handles resize it, the round handle rotates it (snaps to 0/90/180/270° unless Alt is held), Alt + arrows change
// its size and [ / ] its rotation; "Apply this size/rotation" copies the primary desk's values to the other selected
// desks. Areas mode: select an area, drag on the plan to draw its rectangle, drag the rectangle to move it.
// "Save layout" posts the whole layout as JSON; nothing is stored before that. Positions are fractions (0–1) of the image;
// desk sizes are fractions of the image width (so shapes keep their proportions when rotated).
// T17h: "Add desks" mode – click the plan for a new dot desk, drag for a shape; the area comes from the area rectangle
// under the desk (else the chosen area) and the code is the next free one in that area's series (editable). "Copy" makes
// copies of the selection in a row (count, direction, spacing) with the next free codes. "Delete desk" marks never-booked
// desks for deletion and booked ones for deactivation (bookings are kept). New, deleted and deactivated desks are sent
// with the layout and saved in the same transaction – an abandoned editor leaves nothing behind.
// T17i: "New area" creates an area in the editor (named in the side panel, drawn on the plan); areas can be renamed here.
// New and renamed areas travel with the layout too (new areas under a temporary key that the server swaps for their id).
// Workspace: plain wheel zoom at the pointer, pan with the middle button or Space + drag, overview map, zoom to the
// selection, + / − / 0 / Z / F keys, a hideable side panel and full screen.
// T17j: "Snap" (on by default, remembered per browser) snaps moves, corner resizes, drawn shapes and placed dots to a
// square grid (size chosen in the toolbar, % of the plan width): the nearer edge of the dragged desk – or of the whole
// selection's bounding box – lands on a grid line, a dot's centre does. Alt drags freely; desks that are not at
// 0/90/180/270° are never snapped. The grid is shown while dragging. Align/Distribute buttons line up a multi-selection.
// T17l: "Objects" (separate toggle, on by default) snaps a moved desk/selection to nearby desks (edges/centres in line,
// edge to edge, equal spacing in the row/column) and to the inside edges of its area rectangle, within a few screen
// pixels; it wins over the grid per axis. Pink guide lines/gap markers show what it snaps to.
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
    var addToggle = editor.querySelector('[data-ob-add-toggle]');
    var addPanel = editor.querySelector('[data-ob-add-panel]');
    var addArea = editor.querySelector('[data-ob-add-area]');
    var addDone = editor.querySelector('[data-ob-add-done]');
    var deleteButton = editor.querySelector('[data-ob-delete-desk]');
    var deleteLabel = editor.querySelector('[data-ob-delete-label]');
    var newPanel = editor.querySelector('[data-ob-new-panel]');
    var newCode = editor.querySelector('[data-ob-new-code]');
    var newArea = editor.querySelector('[data-ob-new-area]');
    var newError = editor.querySelector('[data-ob-new-error]');
    var copyPanel = editor.querySelector('[data-ob-copy-panel]');
    var copyCount = editor.querySelector('[data-ob-copy-count]');
    var copyDirection = editor.querySelector('[data-ob-copy-direction]');
    var copySpacing = editor.querySelector('[data-ob-copy-spacing]');
    var copyButton = editor.querySelector('[data-ob-copy]');
    var deskList = editor.querySelector('[data-ob-list="desks"]');
    var noDesks = editor.querySelector('[data-ob-no-desks]');
    var areaList = editor.querySelector('[data-ob-list="areas"]');
    var newAreaButton = editor.querySelector('[data-ob-new-area-button]');
    var areaPanel = editor.querySelector('[data-ob-area-panel]');
    var areaNameInput = editor.querySelector('[data-ob-area-name]');
    var areaError = editor.querySelector('[data-ob-area-error]');
    var areaNote = editor.querySelector('[data-ob-area-note]');
    var areaLink = editor.querySelector('[data-ob-area-link]');
    var discardAreaButton = editor.querySelector('[data-ob-discard-area]');
    var workspace = editor.querySelector('[data-ob-workspace]');
    var zoomSelectionButton = editor.querySelector('[data-ob-zoom-selection]');
    var panelToggle = editor.querySelector('[data-ob-panel-toggle]');
    var fullscreenButton = editor.querySelector('[data-ob-fullscreen]');
    var saveShortcut = editor.querySelector('[data-ob-save-shortcut]');
    var undoButton = editor.querySelector('[data-ob-undo]');
    var redoButton = editor.querySelector('[data-ob-redo]');
    var snapToggle = editor.querySelector('[data-ob-snap]');
    var gridSelect = editor.querySelector('[data-ob-grid-size]');
    var objectsToggle = editor.querySelector('[data-ob-snap-objects]');
    var alignPanel = editor.querySelector('[data-ob-align-panel]');

    var data = JSON.parse(dataElement.textContent || '{}');
    var desks = new Map();
    var areas = new Map();
    (data.desks || []).forEach(function (d) { desks.set(d.id, d); });
    (data.areas || []).forEach(function (a) {
        a.originalName = a.name;
        areas.set(a.id, a);
    });
    var AREA_NAME_MAX = 100;
    var PANEL_KEY = 'ob.planEditor.panelHidden';

    var mode = 'desks';
    var selected = null; // primary selection: { kind: 'desks' | 'areas', id }
    var group = new Set(); // all selected desk ids (desks mode; includes the primary)
    var dirty = false;
    var drag = null;
    var lastSize = null;
    var adding = false;
    var draftSeq = 0;
    var copyKey = null;

    var CODE_MAX = 20;
    var DOT_EXTENT = 0.03; // default copy spacing for dot desks (fraction of the plan width)
    var MAX_COPIES = 200;
    var SERIES = /^(.*?)(\d+)$/;
    var siteCodes = new Set((data.siteCodes || []).map(function (c) { return String(c).toUpperCase(); }));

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

    // ---- snapping to the grid (T17j) ------------------------------------------------------------------------------
    // Everything here works in "width units": x and y both as fractions of the image width, so grid cells are square.

    var SNAP_KEY = 'ob.planEditor.snap';
    var GRID_KEY = 'ob.planEditor.grid';
    var GRID_MIN_PX = 8; // grid lines closer than this on screen are thinned out (every 2nd, 4th, … line is drawn)
    var gridOn = true;
    var gridStep = 0.005;

    /** Grid snapping applies unless it is switched off or Alt is held during the drag. */
    var snapping = function (event) { return gridOn && !(event && event.altKey); };
    var toGrid = function (value) { return Math.round(value / gridStep) * gridStep; };

    /** The shift that puts the nearer of two edges (lo, hi) on a grid line. */
    function edgeShift(lo, hi) {
        var a = toGrid(lo) - lo;
        var b = toGrid(hi) - hi;
        return Math.abs(a) <= Math.abs(b) ? a : b;
    }

    /** A plan point (fractions of the image) moved to the nearest grid crossing. */
    function snapPoint(p, k) {
        return { x: clamp(toGrid(p.x), 0, 1), y: clamp(toGrid(p.y * k) / k, 0, 1) };
    }

    /** Dots and shapes at 0/90/180/270° snap; freely rotated shapes do not. */
    var isSquare = function (desk) { return !isDeskShape(desk) || (desk.r || 0) % 90 === 0; };

    /** Half the width/height of a desk's axis-aligned bounding box in width units (a dot is a point). */
    function halfExtents(desk) {
        if (!isDeskShape(desk)) {
            return { hx: 0, hy: 0 };
        }
        var t = (desk.r || 0) * Math.PI / 180;
        var c = Math.abs(Math.cos(t));
        var s = Math.abs(Math.sin(t));
        return { hx: (desk.w * c + desk.h * s) / 2, hy: (desk.w * s + desk.h * c) / 2 };
    }

    /** Bounding box of desks in width units, or null when there are none. */
    function boxOf(list, k) {
        var box = null;
        list.forEach(function (d) {
            var e = halfExtents(d);
            var b = { x0: d.x - e.hx, x1: d.x + e.hx, y0: d.y * k - e.hy, y1: d.y * k + e.hy };
            box = box
                ? { x0: Math.min(box.x0, b.x0), x1: Math.max(box.x1, b.x1), y0: Math.min(box.y0, b.y0), y1: Math.max(box.y1, b.y1) }
                : b;
        });
        return box;
    }

    // ---- snapping to other desks and area edges (T17l) ----------------------------------------------------------------
    // A dragged desk (or the selection's bounding box) snaps per axis to the best target within OBJECT_SNAP_PX screen
    // pixels: edges/centres lined up with another desk, edge to edge with a desk beside it, the same gap as between the
    // two nearest neighbours in the row/column (or centred between two), and the inside edges of the area rectangle it
    // is in. An object snap wins over the grid on that axis; the grid applies when nothing is in reach. Guide lines show
    // what it lines up with. Boxes use width units; per axis they are read as { a0, a1 } (that axis) and { b0, b1 }.

    var OBJECTS_KEY = 'ob.planEditor.snapObjects';
    var OBJECT_SNAP_PX = 6;
    var SAME = 1e-5; // width units – "the same line" when collecting guides
    var objectsOn = true;

    /** Object snapping applies unless it is switched off or Alt is held during the drag. */
    var objectSnapping = function (event) { return objectsOn && !(event && event.altKey); };

    function boxRecord(x0, x1, y0, y1) {
        return { x0: x0, x1: x1, y0: y0, y1: y1, dot: x1 - x0 < 1e-9 && y1 - y0 < 1e-9 };
    }

    /** Snap targets for a desk drag: the other placed desks at right angles, and the area rectangles. */
    function snapTargets(movingDesks, k) {
        var moving = new Set(movingDesks);
        var list = [];
        desks.forEach(function (d) {
            if (moving.has(d) || !isPlaced(d) || d.pending === 'delete' || !isSquare(d)) {
                return;
            }
            var b = boxOf([d], k);
            list.push(boxRecord(b.x0, b.x1, b.y0, b.y1));
        });
        var rects = [];
        areas.forEach(function (a) {
            if (hasShape(a)) {
                rects.push(boxRecord(a.x, a.x + a.w, a.y * k, (a.y + a.h) * k));
            }
        });
        return { desks: list, areas: rects };
    }

    /** A box seen along one axis: a0/a1/ac on the snapping axis, b0/b1/bc across it. */
    function onAxis(box, axis) {
        return axis === 'x'
            ? { a0: box.x0, a1: box.x1, ac: (box.x0 + box.x1) / 2, b0: box.y0, b1: box.y1, bc: (box.y0 + box.y1) / 2, dot: box.dot }
            : { a0: box.y0, a1: box.y1, ac: (box.y0 + box.y1) / 2, b0: box.x0, b1: box.x1, bc: (box.x0 + box.x1) / 2, dot: box.dot };
    }

    /** Whether two boxes share a row (axis x) / column (axis y): their cross ranges overlap, within the tolerance. */
    var sameRow = function (m, t, tol) { return m.b0 - tol <= t.b1 && t.b0 <= m.b1 + tol; };

    /** Distance between two boxes across the axis (0 when they overlap) – the nearer target wins a tie. */
    var crossGap = function (m, t) { return Math.max(0, t.b0 - m.b1, m.b0 - t.b1); };

    /**
     * The best snap along one axis for the moving box m (already moved by the raw drag), or null: { shift, spacing }
     * where spacing describes an equal-gap snap for its guides.
     */
    function bestAxisSnap(m, targets, areaRects, tol) {
        var best = null;
        function offer(shift, dist, spacing) {
            if (Math.abs(shift) > tol) {
                return;
            }
            if (!best || Math.abs(shift) < Math.abs(best.shift) - 1e-9
                || (Math.abs(shift) <= Math.abs(best.shift) + 1e-9 && dist < best.dist)) {
                best = { shift: shift, dist: dist, spacing: spacing || null };
            }
        }

        var before = [];
        var after = [];
        targets.forEach(function (t) {
            var d = crossGap(m, t);
            offer(t.a0 - m.a0, d);
            offer(t.a1 - m.a1, d);
            offer(t.ac - m.ac, d);
            if (sameRow(m, t, tol)) {
                if (!m.dot && !t.dot) {
                    offer(t.a1 - m.a0, 0); // edge to edge, right/below of t
                    offer(t.a0 - m.a1, 0); // edge to edge, left/above of t
                }
                if (t.ac < m.ac) {
                    before.push(t);
                } else if (t.ac > m.ac) {
                    after.push(t);
                }
            }
        });

        // Equal spacing in the row: the gap between the two nearest neighbours on one side, or centred between the
        // nearest neighbour on each side.
        before.sort(function (p, q) { return q.ac - p.ac; });
        after.sort(function (p, q) { return p.ac - q.ac; });
        var l1 = before[0];
        var r1 = after[0];
        var l2 = l1 && before.find(function (t) { return t.a1 <= l1.a0 + SAME; });
        var r2 = r1 && after.find(function (t) { return t.a0 >= r1.a1 - SAME; });
        if (l1 && l2 && l1.a1 <= m.a0 + tol) {
            var gapL = l1.a0 - l2.a1;
            offer(l1.a1 + gapL - m.a0, 0, { gap: gapL, pairs: [[l2, l1], [l1, null]] });
        }
        if (r1 && r2 && r1.a0 >= m.a1 - tol) {
            var gapR = r2.a0 - r1.a1;
            offer(r1.a0 - gapR - m.a1, 0, { gap: gapR, pairs: [[null, r1], [r1, r2]] });
        }
        if (l1 && r1) {
            var free = r1.a0 - l1.a1 - (m.a1 - m.a0);
            if (free > 0) {
                offer(l1.a1 + free / 2 - m.a0, 0, { gap: free / 2, pairs: [[l1, null], [null, r1]] });
            }
        }

        // The inside edges of the area rectangle the box's centre is in (not for a lone dot).
        if (!m.dot) {
            areaRects.forEach(function (r) {
                if (m.ac >= r.a0 && m.ac <= r.a1 && m.bc >= r.b0 && m.bc <= r.b1) {
                    offer(r.a0 - m.a0, 0);
                    offer(r.a1 - m.a1, 0);
                }
            });
        }
        return best;
    }

    /** Guide lines for a snapped axis: every target and area edge that lines up with the moved box, or the equal gaps. */
    function axisGuides(axis, m, snap, targets, areaRects, tol) {
        var guides = [];
        if (snap.spacing) {
            snap.spacing.pairs.forEach(function (pair) {
                var p = pair[0] || m;
                var q = pair[1] || m;
                // Just outside the row (below it / right of a column), clear of the lined-up edges' guide lines.
                guides.push({ kind: 'gap', axis: axis, from: p.a1, to: q.a0, at: Math.max(p.b1, q.b1) + tol });
            });
            return guides;
        }
        [m.a0, m.ac, m.a1].forEach(function (v, i) {
            if (i === 1 && m.dot) {
                return; // a dot's edges and centre are the same line
            }
            var from = m.b0;
            var to = m.b1;
            var hit = false;
            targets.forEach(function (t) {
                var lined = i === 1 ? Math.abs(t.ac - v) < SAME
                    : Math.abs((i === 0 ? t.a0 : t.a1) - v) < SAME
                        || (!m.dot && !t.dot && sameRow(m, t, tol) && Math.abs((i === 0 ? t.a1 : t.a0) - v) < SAME);
                if (lined) {
                    hit = true;
                    from = Math.min(from, t.b0);
                    to = Math.max(to, t.b1);
                }
            });
            if (!m.dot && i !== 1) {
                areaRects.forEach(function (r) {
                    var inside = m.ac >= r.a0 && m.ac <= r.a1 && m.bc >= r.b0 && m.bc <= r.b1;
                    if (inside && Math.abs((i === 0 ? r.a0 : r.a1) - v) < SAME) {
                        hit = true;
                        from = Math.min(from, r.b0);
                        to = Math.max(to, r.b1);
                    }
                });
            }
            if (hit) {
                guides.push({ kind: 'line', axis: axis, at: v, from: from, to: to });
            }
        });
        return guides;
    }

    /** Snaps one axis of the moving box: objects first, else the grid. Returns { shift, guides }. */
    function snapAxis(axis, box, event, tol, targets) {
        var m = onAxis(box, axis);
        if (objectSnapping(event)) {
            var list = targets.desks.map(function (t) { return onAxis(t, axis); });
            var rects = targets.areas.map(function (r) { return onAxis(r, axis); });
            var snap = bestAxisSnap(m, list, rects, tol);
            if (snap) {
                var moved = onAxis(axis === 'x'
                    ? boxRecord(box.x0 + snap.shift, box.x1 + snap.shift, box.y0, box.y1)
                    : boxRecord(box.x0, box.x1, box.y0 + snap.shift, box.y1 + snap.shift), axis);
                return { shift: snap.shift, guides: axisGuides(axis, moved, snap, list, rects, tol) };
            }
        }
        return { shift: snapping(event) ? edgeShift(m.a0, m.a1) : 0, guides: [] };
    }

    // Existing shapes give the default size of the next "Draw as shape".
    desks.forEach(function (d) {
        if (!lastSize && isDeskShape(d)) {
            lastSize = { w: d.w, h: d.h };
        }
    });

    var spaceHeld = false;
    var zoom = window.obFloorPlan.attach(viewport, {
        wheelZoom: true,
        maxScale: 16,
        forcePan: function (event) {
            return spaceHeld || (event.pointerType === 'mouse' && event.button === 1);
        },
        canPan: function (event) {
            var target = event.target instanceof Element ? event.target : null;
            if (target && target.closest('.ob-plan-desk, .ob-plan-area')) {
                return false;
            }
            if (adding) {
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
        if (desk.elShape !== shape || desk.elCode !== desk.code) {
            buildDeskContent(desk, shape);
            desk.elShape = shape;
            desk.elCode = desk.code;
            el.title = desk.label;
            el.setAttribute('data-desk-code', desk.code);
        }
        var available = desk.active && desk.bookable && desk.pending !== 'deactivate';
        el.classList.toggle('ob-plan-desk-free', available);
        el.classList.toggle('ob-plan-desk-unavailable', !available);
        el.classList.toggle('is-new', !!desk.isNew);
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
        var label = el.querySelector('.ob-plan-area-name');
        if (label.textContent !== area.name) {
            label.textContent = area.name;
        }
        el.classList.toggle('is-new', !!area.isNew);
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
                if (kind === 'desks' && item.pending) {
                    badge.textContent = item.pending === 'delete' ? 'Delete on save' : 'Deactivate on save';
                    badge.className = 'badge ' + (item.pending === 'delete' ? 'text-bg-danger' : 'text-bg-warning');
                } else if (item.isNew) {
                    badge.textContent = kind === 'areas' && !on ? 'New · draw it' : 'New';
                    badge.className = 'badge text-bg-primary';
                } else {
                    badge.textContent = !on ? 'Not placed' : kind === 'desks' && isDeskShape(item) ? 'Shape' : 'On plan';
                    badge.className = 'badge ' + (on ? 'text-bg-success' : 'text-bg-light border');
                }
                if (kind === 'areas') {
                    var label = li.querySelector('[data-ob-area-label]');
                    var text = (item.name || '(no name)') + (item.active ? '' : ' (inactive)');
                    if (label && label.textContent !== text) {
                        label.textContent = text;
                    }
                }
                li.classList.toggle('is-pending', kind === 'desks' && item.pending === 'delete');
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
        if (mode === 'desks' && adding) {
            text = 'Click the plan to add a desk, or drag to draw its shape. Press Esc or Done to stop adding.';
        } else if (mode === 'desks') {
            text = !item
                ? 'Select a desk in the list (or on the plan), then click its place on the plan. Drag markers to move them.'
                : group.size > 1
                    ? 'Drag one of the selected desks to move them all, or use the arrow keys. Resizing one resizes them all (each keeps its rotation). Click an empty spot to clear the selection.'
                    : isPlaced(item)
                        ? 'Drag desk ' + item.code + ' or use the arrow keys to move it. Click an empty spot to clear the selection.'
                        : 'Click the plan to put desk ' + item.code + ' there.';
        } else {
            text = item
                ? 'Drag on the plan to draw the rectangle of area ' + item.name + (hasShape(item) ? ', or drag the rectangle to move it.' : '.')
                : 'Select an area in the list, then drag on the plan to draw its rectangle – or create one with New area.';
        }
        help.textContent = text;
        addToggle.disabled = areas.size === 0;
        addToggle.title = areas.size === 0 ? 'Add an area first (New area)' : 'Create desks by clicking the plan';
        zoomSelectionButton.disabled = !selectionBounds();
        renderAreaPanel(mode === 'areas' && item ? item : null);
        editor.classList.toggle('is-placing', mode === 'desks' && !!item && !isPlaced(item) && group.size <= 1);
        editor.classList.toggle('is-drawing', mode === 'areas' && !!item);
        editor.classList.toggle('is-adding', mode === 'desks' && adding);
        addToggle.classList.toggle('active', adding);
        addToggle.setAttribute('aria-pressed', adding ? 'true' : 'false');
        addPanel.hidden = !(mode === 'desks' && adding);
        if (noDesks) {
            noDesks.hidden = desks.size > 0;
        }
        renderShapePanel(item);
        renderDeskActions(item);
        renderAlignPanel();
    }

    /** Delete/deactivate button, new-desk fields and copy panel for the desk selection (T17h). */
    function renderDeskActions(item) {
        var list = mode === 'desks' && item ? selectedDesks() : [];
        deleteButton.hidden = list.length === 0;
        if (list.length > 0) {
            var saved = list.filter(function (d) { return !d.isNew; });
            var undo = saved.length > 0 && saved.length === list.length && saved.every(function (d) { return !!d.pending; });
            var actionable = list.some(function (d) { return d.isNew || d.pending || !d.booked || d.deskActive; });
            var onlyDeactivate = saved.length === list.length && saved.every(function (d) { return d.booked; });
            var plural = list.length > 1 ? 's' : '';
            deleteLabel.textContent = undo ? 'Undo' : onlyDeactivate ? 'Deactivate desk' + plural : 'Delete desk' + plural;
            deleteButton.disabled = !actionable;
            deleteButton.title = !actionable
                ? 'Already inactive (desks with bookings are kept)'
                : undo ? 'Keep the desk' + plural : onlyDeactivate ? 'Booked desks are deactivated, not deleted – bookings are kept' : '';
        }

        var draft = list.length === 1 && item.isNew ? item : null;
        newPanel.hidden = !draft;
        if (draft) {
            if (document.activeElement !== newCode) {
                newCode.value = draft.code;
            }
            newArea.value = draft.areaId;
            var error = codeError(draft);
            newError.textContent = error;
            newCode.classList.toggle('is-invalid', !!error);
        }

        var copyable = list.filter(function (d) { return isPlaced(d) && d.pending !== 'delete'; });
        copyPanel.hidden = copyable.length === 0;
        if (copyable.length > 0) {
            var key = copyable.map(function (d) { return d.id; }).join(',') + '|' + copyDirection.value;
            if (key !== copyKey) {
                copyKey = key;
                copySpacing.value = (copyExtent(copyable, copyDirection.value) * 100).toFixed(1);
            }
            copyButton.innerHTML = '';
            var icon = document.createElement('i');
            icon.className = 'bi bi-copy';
            icon.setAttribute('aria-hidden', 'true');
            copyButton.appendChild(icon);
            copyButton.appendChild(document.createTextNode(copyable.length > 1 ? ' Copy ' + copyable.length + ' desks' : ' Copy'));
        }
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

    /**
     * Called after every change: flags unsaved changes and records an undo step. Changes with the same coalesce key
     * within a moment (typing a code or name, holding an arrow key) become one step.
     */
    function markDirty(coalesceKey) {
        if (!dirty) {
            dirty = true;
            dirtyLabel.textContent = 'Unsaved changes.';
            dirtyLabel.classList.add('text-warning-emphasis', 'fw-semibold');
            renderSaveShortcut();
        }
        record(coalesceKey);
    }

    // ---- undo / redo (T17i follow-up) -----------------------------------------------------------------------------
    // Snapshots of every desk's and area's editable state (new desks/areas included by reference, so undo brings back a
    // dropped draft and drops a created one). The snapshot after the last change is kept; a change pushes it on the undo
    // stack. Nothing is sent to the server – undo works on the unsaved layout only.

    var HISTORY_MAX = 200;
    var history = { undo: [], redo: [], last: null, lastKey: null, lastAt: 0 };

    function snapshot() {
        var state = { desks: [], areas: [] };
        var keys = [];
        desks.forEach(function (d) {
            state.desks.push({
                ref: d, x: d.x, y: d.y, w: d.w, h: d.h, r: d.r, pending: d.pending || null,
                undo: d.undo ? { x: d.undo.x, y: d.undo.y, w: d.undo.w, h: d.undo.h, r: d.undo.r } : null,
                code: d.code, areaId: d.areaId,
            });
            keys.push([d.id, d.x, d.y, d.w, d.h, d.r, d.pending || null, d.code, d.areaId]);
        });
        areas.forEach(function (a) {
            state.areas.push({ ref: a, name: a.name, x: a.x, y: a.y, w: a.w, h: a.h });
            keys.push([a.id, a.name, a.x, a.y, a.w, a.h]);
        });
        state.key = JSON.stringify(keys);
        return state;
    }

    function record(coalesceKey) {
        var now = snapshot();
        if (!history.last || now.key === history.last.key) {
            history.last = history.last || now;
            return;
        }
        var merge = !!coalesceKey && coalesceKey === history.lastKey && Date.now() - history.lastAt < 1500 && history.undo.length > 0;
        if (!merge) {
            history.undo.push(history.last);
            if (history.undo.length > HISTORY_MAX) {
                history.undo.shift();
            }
        }
        history.last = now;
        history.redo = [];
        history.lastKey = coalesceKey || null;
        history.lastAt = Date.now();
        renderHistoryButtons();
    }

    function detachDesk(desk) {
        if (desk.el) {
            desk.el.remove();
            desk.el = null;
        }
        if (desk.li) {
            desk.li.remove();
        }
        desks.delete(desk.id);
    }

    function detachArea(area) {
        if (area.el) {
            area.el.remove();
            area.el = null;
        }
        if (area.li) {
            area.li.remove();
        }
        areas.delete(area.id);
    }

    function restore(state) {
        var keepDesks = new Set(state.desks.map(function (e) { return e.ref; }));
        var keepAreas = new Set(state.areas.map(function (e) { return e.ref; }));
        Array.from(desks.values()).forEach(function (d) {
            if (!keepDesks.has(d)) {
                detachDesk(d); // only new desks ever leave the map
            }
        });
        Array.from(areas.values()).forEach(function (a) {
            if (!keepAreas.has(a)) {
                detachArea(a);
            }
        });
        state.areas.forEach(function (e) {
            var a = e.ref;
            if (!areas.has(a.id)) {
                areas.set(a.id, a);
                areaList.appendChild(a.li);
            }
            a.name = e.name;
            a.x = e.x;
            a.y = e.y;
            a.w = e.w;
            a.h = e.h;
        });
        state.desks.forEach(function (e) {
            var d = e.ref;
            if (!desks.has(d.id)) {
                desks.set(d.id, d);
                deskList.appendChild(d.li);
            }
            d.x = e.x;
            d.y = e.y;
            d.w = e.w;
            d.h = e.h;
            d.r = e.r;
            d.pending = e.pending;
            d.undo = e.undo;
            d.code = e.code;
            d.areaId = e.areaId;
        });
        areas.forEach(function (a) { refreshDeskAreaNames(a.id); });
        renderAreaOptions();
        group.forEach(function (id) {
            if (!desks.has(id)) {
                group.delete(id);
            }
        });
        if (selected && !(selected.kind === 'desks' ? desks : areas).has(selected.id)) {
            var next = group.values().next().value;
            selected = next ? { kind: 'desks', id: next } : null;
        }
        render();
    }

    function undo() {
        if (history.undo.length === 0 || drag) {
            return;
        }
        history.redo.push(history.last);
        restore(history.undo.pop());
        history.last = snapshot();
        history.lastKey = null;
        renderHistoryButtons();
        help.textContent = 'Undone. Ctrl + Y redoes it.';
    }

    function redo() {
        if (history.redo.length === 0 || drag) {
            return;
        }
        history.undo.push(history.last);
        restore(history.redo.pop());
        history.last = snapshot();
        history.lastKey = null;
        renderHistoryButtons();
        help.textContent = 'Redone.';
    }

    function renderHistoryButtons() {
        undoButton.disabled = history.undo.length === 0;
        redoButton.disabled = history.redo.length === 0;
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
        if (mode !== 'desks') {
            adding = false;
        }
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

    // ---- new desks, codes, copies, deletion (T17h) -----------------------------------------------------------------

    /** True when the code is used by a saved desk of the site or by another new desk in the editor. */
    function codeTaken(code, except) {
        if (siteCodes.has(code)) {
            return true;
        }
        var taken = false;
        desks.forEach(function (d) {
            if (d.isNew && d !== except && d.code === code) {
                taken = true;
            }
        });
        return taken;
    }

    function codeError(desk) {
        if (!desk.code) {
            return 'Enter a code.';
        }
        if (/\s/.test(desk.code)) {
            return 'The code must not contain spaces.';
        }
        if (desk.code.length > CODE_MAX) {
            return 'At most ' + CODE_MAX + ' characters.';
        }
        return codeTaken(desk.code, desk) ? 'Another desk on this site already uses ' + desk.code + '.' : '';
    }

    /** Next free code after seed in its series: 1S05 → 1S06 (skipping used codes, keeping the zero padding). */
    function nextCode(seed) {
        var match = SERIES.exec(seed || '');
        var prefix = match ? match[1] : (seed || 'D');
        var n = match ? parseInt(match[2], 10) : 0;
        var width = match ? match[2].length : 2;
        for (var i = 0; i < 100000; i++) {
            n += 1;
            var digits = String(n);
            while (digits.length < width) {
                digits = '0' + digits;
            }
            var code = (prefix + digits).slice(0, CODE_MAX);
            if (!codeTaken(code)) {
                return code;
            }
        }
        return '';
    }

    /** The area's series: its highest-numbered desk code (saved or new); new areas start at D01. */
    function suggestCode(areaId) {
        var best = null;
        desks.forEach(function (d) {
            var match = d.areaId === areaId ? SERIES.exec(d.code) : null;
            var n = match ? parseInt(match[2], 10) : -1;
            if (match && (!best || n > best.n)) {
                best = { code: d.code, n: n };
            }
        });
        return nextCode(best ? best.code : '');
    }

    /** The smallest area rectangle containing the point, if any. */
    function areaAt(x, y) {
        var best = null;
        areas.forEach(function (a) {
            if (hasShape(a) && x >= a.x && x <= a.x + a.w && y >= a.y && y <= a.y + a.h && (!best || a.w * a.h < best.w * best.h)) {
                best = a;
            }
        });
        return best;
    }

    function areaName(areaId) {
        var area = areas.get(areaId);
        return area ? area.name : '';
    }

    /** Image height / width (positions are fractions of each; sizes and spacing are fractions of the width). */
    function planRatio() {
        var rect = stage.getBoundingClientRect();
        return rect.width > 0 ? rect.height / rect.width : 1;
    }

    function createDraft(areaId, code, place) {
        draftSeq += 1;
        var desk = {
            id: 'new-' + draftSeq, isNew: true, code: code, label: code, areaId: areaId,
            active: true, deskActive: true, bookable: true, booked: false,
            x: place.x, y: place.y,
            w: typeof place.w === 'number' ? place.w : null,
            h: typeof place.h === 'number' ? place.h : null,
            r: place.r || 0,
        };
        desks.set(desk.id, desk);

        var li = document.createElement('li');
        li.className = 'list-group-item list-group-item-action d-flex justify-content-between align-items-center gap-2';
        li.setAttribute('role', 'button');
        li.setAttribute('tabindex', '0');
        li.setAttribute('data-ob-item', desk.id);
        li.setAttribute('data-testid', 'plan-desk-item');
        var text = document.createElement('span');
        text.className = 'min-w-0';
        var codeEl = document.createElement('span');
        codeEl.className = 'fw-medium ob-plan-item-code';
        var areaEl = document.createElement('span');
        areaEl.className = 'd-block small text-body-secondary text-truncate';
        text.appendChild(codeEl);
        text.appendChild(areaEl);
        var badge = document.createElement('span');
        badge.className = 'badge';
        badge.setAttribute('data-ob-badge', '');
        li.appendChild(text);
        li.appendChild(badge);
        deskList.appendChild(li);
        desk.li = li;
        updateDraftItem(desk);
        return desk;
    }

    function updateDraftItem(desk) {
        desk.label = desk.code || '(no code)';
        desk.li.setAttribute('data-desk-code', desk.code);
        desk.li.querySelector('.ob-plan-item-code').textContent = desk.label;
        desk.li.querySelector('.text-truncate').textContent = areaName(desk.areaId) + ' · new';
    }

    function removeDraft(desk) {
        if (desk.el) {
            desk.el.remove();
            desk.el = null;
        }
        desk.li.remove();
        desks.delete(desk.id);
        group.delete(desk.id);
        if (selected && selected.id === desk.id) {
            var next = group.values().next().value;
            selected = next ? { kind: 'desks', id: next } : null;
        }
    }

    /** Adds a new desk where the plan was clicked (dot) or a rectangle was drawn (shape), then selects it. */
    function addDeskAt(place) {
        var area = areaAt(place.x, place.y);
        var areaId = area ? area.id : addArea.value;
        if (!areaId) {
            return;
        }
        var desk = createDraft(areaId, suggestCode(areaId), place);
        rememberSize(desk);
        markDirty();
        select('desks', desk.id, false);
    }

    /** Extent of the desks along the copy direction (fraction of the plan width): a row of copies lies edge to edge. */
    function copyExtent(list, direction) {
        var k = planRatio();
        var horizontal = direction === 'right' || direction === 'left';
        var min = Infinity;
        var max = -Infinity;
        list.forEach(function (d) {
            var half = DOT_EXTENT / 2;
            if (isDeskShape(d)) {
                var t = (d.r || 0) * Math.PI / 180;
                var c = Math.abs(Math.cos(t));
                var s = Math.abs(Math.sin(t));
                half = (horizontal ? d.w * c + d.h * s : d.w * s + d.h * c) / 2;
            }
            var centre = horizontal ? d.x : d.y * k;
            min = Math.min(min, centre - half);
            max = Math.max(max, centre + half);
        });
        return Math.max(0.001, max - min);
    }

    /** Copies the selected desks count times in a row; copies get the next free codes of their source's series. */
    function copySelection(count, direction, spacing) {
        var sources = selectedDesks()
            .filter(function (d) { return isPlaced(d) && d.pending !== 'delete'; })
            .sort(function (a, b) { return a.code < b.code ? -1 : a.code > b.code ? 1 : 0; });
        if (sources.length === 0 || !(spacing > 0)) {
            return;
        }
        count = Math.max(1, Math.min(50, Math.floor(count) || 1));
        count = Math.min(count, Math.floor(MAX_COPIES / sources.length) || 1);
        var k = planRatio();
        var vector = { right: [1, 0], left: [-1, 0], down: [0, 1], up: [0, -1] }[direction] || [1, 0];
        var created = [];
        for (var i = 1; i <= count; i++) {
            sources.forEach(function (s) {
                var copy = createDraft(s.areaId, nextCode(s.code), {
                    x: round(clamp(s.x + vector[0] * spacing * i, 0, 1)),
                    y: round(clamp(s.y + (vector[1] * spacing * i) / k, 0, 1)),
                    w: isDeskShape(s) ? s.w : null,
                    h: isDeskShape(s) ? s.h : null,
                    r: isDeskShape(s) ? s.r || 0 : 0,
                });
                created.push(copy);
            });
        }
        group = new Set(created.map(function (d) { return d.id; }));
        selected = { kind: 'desks', id: created[created.length - 1].id };
        markDirty();
        render();
        help.textContent = created.length + (created.length === 1 ? ' copy' : ' copies') + ' added. They are created when you save the layout.';
    }

    /**
     * Delete on the selection: new desks are dropped at once; saved desks are marked – never booked ones are deleted,
     * booked ones deactivated (bookings are kept) – when the layout is saved. Asks first; on a marked selection it undoes.
     */
    function deleteSelection() {
        var list = selectedDesks();
        var saved = list.filter(function (d) { return !d.isNew; });
        if (saved.length > 0 && saved.length === list.length && saved.every(function (d) { return !!d.pending; })) {
            saved.forEach(function (d) {
                if (d.pending === 'delete' && d.undo) {
                    d.x = d.undo.x;
                    d.y = d.undo.y;
                    d.w = d.undo.w;
                    d.h = d.undo.h;
                    d.r = d.undo.r;
                }
                d.pending = null;
                d.undo = null;
            });
            markDirty();
            render();
            return;
        }

        var toDelete = saved.filter(function (d) { return !d.pending && !d.booked; });
        var toDeactivate = saved.filter(function (d) { return !d.pending && d.booked && d.deskActive; });
        var codes = function (items) { return items.map(function (d) { return d.code; }).join(', '); };
        var lines = [];
        if (toDelete.length > 0) {
            lines.push('Delete ' + codes(toDelete) + ' when the layout is saved? Never booked – the desk' + (toDelete.length > 1 ? 's are' : ' is') + ' removed for good.');
        }
        if (toDeactivate.length > 0) {
            lines.push(codes(toDeactivate) + (toDeactivate.length > 1 ? ' have' : ' has') + ' bookings, so ' + (toDeactivate.length > 1 ? 'they are' : 'it is') + ' deactivated instead (bookings are kept).');
        }
        if (lines.length > 0 && !window.confirm(lines.join('\n\n'))) {
            return;
        }

        list.filter(function (d) { return d.isNew; }).forEach(removeDraft);
        toDelete.forEach(function (d) {
            d.pending = 'delete';
            d.undo = { x: d.x, y: d.y, w: d.w, h: d.h, r: d.r };
            d.x = null;
            d.y = null;
            d.w = null;
            d.h = null;
            d.r = 0;
        });
        toDeactivate.forEach(function (d) { d.pending = 'deactivate'; });
        markDirty();
        render();
    }

    function setAdding(on) {
        if (on && mode !== 'desks') {
            var radio = editor.querySelector('#mode-desks');
            radio.checked = true;
            setMode('desks');
        }
        adding = !!on && !addToggle.disabled;
        render();
    }

    // ---- areas in the editor (T17i) ------------------------------------------------------------------------------

    /** A fresh random id (RFC 4122 v4) – the temporary key of a new area; crypto.randomUUID needs HTTPS, this does not. */
    function newKey() {
        var bytes = new Uint8Array(16);
        window.crypto.getRandomValues(bytes);
        bytes[6] = (bytes[6] & 0x0f) | 0x40;
        bytes[8] = (bytes[8] & 0x3f) | 0x80;
        var hex = Array.prototype.map.call(bytes, function (b) { return ('0' + b.toString(16)).slice(-2); }).join('');
        return hex.slice(0, 8) + '-' + hex.slice(8, 12) + '-' + hex.slice(12, 16) + '-' + hex.slice(16, 20) + '-' + hex.slice(20);
    }

    function areaNameTaken(name, except) {
        var lower = name.toLowerCase();
        var taken = false;
        areas.forEach(function (a) {
            if (a !== except && (a.name || '').toLowerCase() === lower) {
                taken = true;
            }
        });
        return taken;
    }

    function areaNameError(area) {
        var name = (area.name || '').trim();
        if (!name) {
            return 'Enter a name.';
        }
        if (name.length > AREA_NAME_MAX) {
            return 'At most ' + AREA_NAME_MAX + ' characters.';
        }
        return areaNameTaken(name, area) ? 'Another area on this floor is already called ' + name + '.' : '';
    }

    function suggestAreaName() {
        for (var n = areas.size + 1; n < 10000; n++) {
            if (!areaNameTaken('Area ' + n)) {
                return 'Area ' + n;
            }
        }
        return '';
    }

    /** Both area pickers (add mode, new desk) list every area, new ones included, in the list's order. */
    function renderAreaOptions() {
        [addArea, newArea].forEach(function (select) {
            var value = select.value;
            select.textContent = '';
            areas.forEach(function (a) {
                var option = document.createElement('option');
                option.value = a.id;
                option.textContent = (a.name || '(no name)') + (a.active ? '' : ' (inactive)') + (a.isNew ? ' (new)' : '');
                select.appendChild(option);
            });
            if (value && areas.has(value)) {
                select.value = value;
            }
        });
    }

    /** Area names in the desk list follow a rename. */
    function refreshDeskAreaNames(areaId) {
        desks.forEach(function (d) {
            if (d.areaId !== areaId) {
                return;
            }
            if (d.isNew) {
                updateDraftItem(d);
                return;
            }
            var li = deskList.querySelector('[data-ob-item="' + d.id + '"] .text-truncate');
            if (li) {
                li.textContent = areaName(d.areaId) + (d.active ? '' : ' · inactive');
            }
        });
    }

    function renderAreaPanel(area) {
        areaPanel.hidden = !area;
        if (!area) {
            return;
        }
        if (document.activeElement !== areaNameInput) {
            areaNameInput.value = area.name;
        }
        var error = areaNameError(area);
        areaError.textContent = error;
        areaNameInput.classList.toggle('is-invalid', !!error);
        var renamed = !area.isNew && area.name.trim() !== area.originalName;
        areaNote.textContent = area.isNew
            ? 'New area – created when the layout is saved.' + (hasShape(area) ? '' : ' Drag on the plan to draw it.')
            : renamed ? 'Renamed – saved with the layout (was ' + area.originalName + ').' : '';
        areaLink.hidden = area.isNew || !area.url;
        if (!area.isNew && area.url) {
            areaLink.href = area.url;
            areaLink.title = 'Desks, sort order, deactivate or delete';
        }
        discardAreaButton.hidden = !area.isNew;
    }

    function createDraftArea() {
        var area = { id: newKey(), isNew: true, name: suggestAreaName(), active: true, x: null, y: null, w: null, h: null };
        areas.set(area.id, area);
        var li = document.createElement('li');
        li.className = 'list-group-item list-group-item-action d-flex justify-content-between align-items-center gap-2';
        li.setAttribute('role', 'button');
        li.setAttribute('tabindex', '0');
        li.setAttribute('data-ob-item', area.id);
        li.setAttribute('data-testid', 'plan-area-item');
        var label = document.createElement('span');
        label.className = 'fw-medium text-truncate';
        label.setAttribute('data-ob-area-label', '');
        var badge = document.createElement('span');
        badge.className = 'badge';
        badge.setAttribute('data-ob-badge', '');
        li.appendChild(label);
        li.appendChild(badge);
        areaList.appendChild(li);
        area.li = li;
        renderAreaOptions();
        return area;
    }

    function startNewArea() {
        if (mode !== 'areas') {
            editor.querySelector('#mode-areas').checked = true;
            setMode('areas');
        }
        var area = createDraftArea();
        markDirty();
        select('areas', area.id, false);
        if (!workspace.classList.contains('is-panel-hidden')) {
            areaNameInput.focus();
            areaNameInput.select();
        }
    }

    /** Drops a new (unsaved) area; its new desks go with it, after asking. */
    function discardArea(area) {
        var drafts = [];
        desks.forEach(function (d) {
            if (d.isNew && d.areaId === area.id) {
                drafts.push(d);
            }
        });
        if (drafts.length > 0 && !window.confirm('Discard area ' + area.name + ' and its ' + drafts.length + ' new desk' + (drafts.length > 1 ? 's' : '') + '?')) {
            return;
        }
        drafts.forEach(removeDraft);
        detachArea(area);
        selected = null;
        renderAreaOptions();
        markDirty();
        render();
    }

    /** Bounding box (fractions of the image) of the selected desks or area, or null when nothing placed is selected. */
    function selectionBounds() {
        var item = current();
        if (!item) {
            return null;
        }
        if (selected.kind === 'areas') {
            return hasShape(item) ? { x: item.x, y: item.y, w: item.w, h: item.h } : null;
        }
        var k = planRatio();
        var box = null;
        selectedDesks().filter(isPlaced).forEach(function (d) {
            var hx = DOT_EXTENT / 2;
            var hy = DOT_EXTENT / 2;
            if (isDeskShape(d)) {
                var t = (d.r || 0) * Math.PI / 180;
                var c = Math.abs(Math.cos(t));
                var s = Math.abs(Math.sin(t));
                hx = (d.w * c + d.h * s) / 2;
                hy = (d.w * s + d.h * c) / 2;
            }
            var x0 = d.x - hx;
            var x1 = d.x + hx;
            var y0 = d.y - hy / k;
            var y1 = d.y + hy / k;
            box = box
                ? { x0: Math.min(box.x0, x0), x1: Math.max(box.x1, x1), y0: Math.min(box.y0, y0), y1: Math.max(box.y1, y1) }
                : { x0: x0, x1: x1, y0: y0, y1: y1 };
        });
        return box ? { x: box.x0, y: box.y0, w: box.x1 - box.x0, h: box.y1 - box.y0 } : null;
    }

    function zoomToSelection() {
        var bounds = selectionBounds();
        if (bounds) {
            zoom.zoomToRect(bounds.x, bounds.y, bounds.w, bounds.h, 0.6);
        }
    }

    // ---- grid, snap settings and alignment (T17j) ----------------------------------------------------------------

    var gridLayer = document.createElement('div');
    gridLayer.className = 'ob-plan-grid';
    gridLayer.setAttribute('aria-hidden', 'true');
    gridLayer.setAttribute('data-testid', 'plan-grid');
    stage.insertBefore(gridLayer, stage.querySelector('.ob-plan-image').nextSibling);

    var guideLayer = document.createElement('div');
    guideLayer.className = 'ob-plan-guides';
    guideLayer.setAttribute('aria-hidden', 'true');
    guideLayer.setAttribute('data-testid', 'plan-guides');
    stage.appendChild(guideLayer);

    /**
     * Draws the snap guides of a desk drag (T17l): 'line' = lined-up edges/centres or an area edge, 'gap' = an equal gap.
     * Guides are in width units; k converts y to fractions of the image height.
     */
    function drawGuides(guides, k) {
        guideLayer.textContent = '';
        guides.forEach(function (g) {
            var el = document.createElement('span');
            var vertical = (g.kind === 'line') === (g.axis === 'x'); // a line across x is vertical, a gap along x horizontal
            el.className = 'ob-plan-guide ' + (g.kind === 'gap' ? 'ob-plan-guide-gap ' : '') + (vertical ? 'is-vertical' : 'is-horizontal');
            el.setAttribute('data-testid', 'plan-guide-' + g.kind);
            var lo = Math.min(g.from, g.to);
            var len = Math.abs(g.to - g.from);
            if (g.axis === 'x') {
                // line: x = at, from/to along y – gap: from/to along x, at y
                el.style.left = pct(g.kind === 'line' ? g.at : lo);
                el.style.top = pct((g.kind === 'line' ? lo : g.at) / k);
                el.style[g.kind === 'line' ? 'height' : 'width'] = pct(g.kind === 'line' ? len / k : len);
            } else {
                el.style.top = pct((g.kind === 'line' ? g.at : lo) / k);
                el.style.left = pct(g.kind === 'line' ? lo : g.at);
                el.style[g.kind === 'line' ? 'width' : 'height'] = pct(g.kind === 'line' ? len : len / k);
            }
            guideLayer.appendChild(el);
        });
    }

    /** Sizes the drawn grid to the current zoom; too dense lines are thinned out to every 2nd, 4th, … line. */
    function updateGrid() {
        var rect = stage.getBoundingClientRect();
        if (rect.width <= 0) {
            return;
        }
        var every = 1;
        while (rect.width * gridStep * every < GRID_MIN_PX && every < 64) {
            every *= 2;
        }
        var cell = gridStep * every;
        gridLayer.style.setProperty('--ob-grid-x', (cell * 100) + '%');
        gridLayer.style.setProperty('--ob-grid-y', (cell * rect.width / rect.height * 100) + '%');
    }

    /** Shows the grid while a drag that snaps is under way (Alt hides it, as it turns snapping off). */
    function showGrid(event, on) {
        var visible = on && snapping(event);
        if (visible && !editor.classList.contains('is-snap-grid')) {
            updateGrid();
        }
        editor.classList.toggle('is-snap-grid', visible);
    }

    function remember(key, value) {
        try {
            window.localStorage.setItem(key, value);
        } catch (e) {
            // storage blocked – the choice just is not remembered
        }
    }

    function setSnap(on, store) {
        gridOn = on;
        snapToggle.checked = on;
        gridSelect.disabled = !on;
        if (store) {
            remember(SNAP_KEY, on ? '1' : '0');
        }
    }

    function setObjects(on, store) {
        objectsOn = on;
        objectsToggle.checked = on;
        if (store) {
            remember(OBJECTS_KEY, on ? '1' : '0');
        }
    }

    function setGridStep(value, store) {
        var option = Array.prototype.find.call(gridSelect.options, function (o) { return parseFloat(o.value) === value; });
        if (!option) {
            return;
        }
        gridStep = value;
        gridSelect.value = option.value;
        if (store) {
            remember(GRID_KEY, option.value);
        }
    }

    /** Placed desks of the selection that the Align buttons move (desks marked for deletion stay put). */
    function alignable() {
        return mode === 'desks' ? selectedDesks().filter(function (d) { return isPlaced(d) && d.pending !== 'delete'; }) : [];
    }

    function renderAlignPanel() {
        var list = alignable();
        alignPanel.hidden = list.length < 2;
        alignPanel.querySelectorAll('[data-ob-align$="space"]').forEach(function (button) {
            button.disabled = list.length < 3;
        });
    }

    /**
     * Lines up the selected desks by the edges/centres of their bounding boxes, against the selection's bounding box
     * (left/right/top/bottom/hcenter/vcenter), or spaces 3+ desks with equal gaps between the first and last one
     * (hspace/vspace). Rotated desks count with their axis-aligned bounding box; dots are points.
     */
    function alignSelection(how) {
        var list = alignable();
        if (list.length < 2) {
            return;
        }
        var k = planRatio();
        var items = list.map(function (d) { return { desk: d, box: boxOf([d], k) }; });
        var all = boxOf(list, k);
        var shifts = new Map();
        if (how === 'hspace' || how === 'vspace') {
            if (items.length < 3) {
                return;
            }
            var lo = how === 'hspace' ? 'x0' : 'y0';
            var hi = how === 'hspace' ? 'x1' : 'y1';
            items.sort(function (a, b) { return (a.box[lo] + a.box[hi]) - (b.box[lo] + b.box[hi]); });
            var first = items[0].box;
            var last = items[items.length - 1].box;
            var used = items.reduce(function (sum, it) { return sum + it.box[hi] - it.box[lo]; }, 0);
            var gap = (last[hi] - first[lo] - used) / (items.length - 1);
            var cursor = first[lo];
            items.forEach(function (it) {
                var shift = cursor - it.box[lo];
                shifts.set(it.desk, how === 'hspace' ? { x: shift, y: 0 } : { x: 0, y: shift });
                cursor += it.box[hi] - it.box[lo] + gap;
            });
        } else {
            items.forEach(function (it) {
                var b = it.box;
                var s = { x: 0, y: 0 };
                switch (how) {
                    case 'left': s.x = all.x0 - b.x0; break;
                    case 'right': s.x = all.x1 - b.x1; break;
                    case 'hcenter': s.x = (all.x0 + all.x1 - b.x0 - b.x1) / 2; break;
                    case 'top': s.y = all.y0 - b.y0; break;
                    case 'bottom': s.y = all.y1 - b.y1; break;
                    case 'vcenter': s.y = (all.y0 + all.y1 - b.y0 - b.y1) / 2; break;
                    default: return;
                }
                shifts.set(it.desk, s);
            });
        }
        shifts.forEach(function (s, d) {
            d.x = round(clamp(d.x + s.x, 0, 1));
            d.y = round(clamp(d.y + s.y / k, 0, 1));
        });
        markDirty();
        render();
    }

    // ---- workspace: side panel, full screen (T17i) ----------------------------------------------------------------

    function setPanelHidden(hidden) {
        workspace.classList.toggle('is-panel-hidden', hidden);
        panelToggle.setAttribute('aria-pressed', hidden ? 'true' : 'false');
        panelToggle.title = hidden ? 'Show the side panel' : 'Hide the side panel';
        panelToggle.setAttribute('aria-label', panelToggle.title);
        try {
            window.localStorage.setItem(PANEL_KEY, hidden ? '1' : '0');
        } catch (e) {
            // storage blocked – the choice just is not remembered
        }
        renderSaveShortcut();
    }

    function setFullscreen(on) {
        editor.classList.toggle('is-fullscreen', on);
        document.body.classList.toggle('ob-editor-fullscreen', on);
        fullscreenButton.setAttribute('aria-pressed', on ? 'true' : 'false');
        fullscreenButton.title = on ? 'Leave full screen (F or Esc)' : 'Full screen (F)';
        fullscreenButton.setAttribute('aria-label', on ? 'Leave full screen' : 'Full screen');
        var icon = fullscreenButton.querySelector('.bi');
        icon.className = 'bi ' + (on ? 'bi-fullscreen-exit' : 'bi-arrows-fullscreen');
        renderSaveShortcut();
    }

    /** A Save button in the toolbar whenever the side panel (with its Save button) is out of reach. */
    function renderSaveShortcut() {
        var narrow = window.matchMedia('(max-width: 991.98px)').matches;
        saveShortcut.hidden = !(workspace.classList.contains('is-panel-hidden') && !narrow) && !editor.classList.contains('is-fullscreen');
        saveShortcut.classList.toggle('btn-primary', dirty);
        saveShortcut.classList.toggle('btn-outline-primary', !dirty);
    }

    function setSpaceHeld(on) {
        spaceHeld = on;
        editor.classList.toggle('is-pan-ready', on);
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

    newAreaButton.addEventListener('click', startNewArea);
    undoButton.addEventListener('click', undo);
    redoButton.addEventListener('click', redo);
    zoomSelectionButton.addEventListener('click', zoomToSelection);
    panelToggle.addEventListener('click', function () {
        setPanelHidden(!workspace.classList.contains('is-panel-hidden'));
    });
    fullscreenButton.addEventListener('click', function () {
        setFullscreen(!editor.classList.contains('is-fullscreen'));
    });
    saveShortcut.addEventListener('click', function () { submitLayout(); });
    snapToggle.addEventListener('change', function () { setSnap(snapToggle.checked, true); });
    objectsToggle.addEventListener('change', function () { setObjects(objectsToggle.checked, true); });
    gridSelect.addEventListener('change', function () { setGridStep(parseFloat(gridSelect.value), true); });
    alignPanel.addEventListener('click', function (event) {
        var button = event.target instanceof Element ? event.target.closest('[data-ob-align]') : null;
        if (button && !button.disabled) {
            alignSelection(button.getAttribute('data-ob-align'));
        }
    });
    window.addEventListener('resize', renderSaveShortcut);

    areaNameInput.addEventListener('input', function () {
        var area = current();
        if (!area || selected.kind !== 'areas') {
            return;
        }
        area.name = areaNameInput.value.trim();
        refreshDeskAreaNames(area.id);
        renderAreaOptions();
        markDirty('name:' + area.id);
        render();
    });

    discardAreaButton.addEventListener('click', function () {
        var area = current();
        if (area && selected.kind === 'areas' && area.isNew) {
            discardArea(area);
        }
    });

    addToggle.addEventListener('click', function () { setAdding(!adding); });
    addDone.addEventListener('click', function () { setAdding(false); });
    deleteButton.addEventListener('click', deleteSelection);
    copyButton.addEventListener('click', function () {
        copySelection(parseFloat(copyCount.value), copyDirection.value, parseFloat(copySpacing.value) / 100);
    });
    copyDirection.addEventListener('change', function () { render(); });

    newCode.addEventListener('input', function () {
        var desk = current();
        if (!desk || !desk.isNew) {
            return;
        }
        desk.code = newCode.value.trim().toUpperCase();
        updateDraftItem(desk);
        markDirty('code:' + desk.id);
        render();
    });

    newArea.addEventListener('change', function () {
        var desk = current();
        if (!desk || !desk.isNew) {
            return;
        }
        desk.areaId = newArea.value;
        updateDraftItem(desk);
        markDirty();
        render();
    });

    removeButton.addEventListener('click', function () {
        var item = current();
        if (!item) {
            return;
        }
        if (selected.kind === 'desks') {
            selectedDesks().filter(function (d) { return d.isNew; }).forEach(removeDraft);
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

    /** The other selected desks with a shape, with their size when a resize drag starts. */
    function otherShapes(primary) {
        return selectedDesks()
            .filter(function (d) { return d !== primary && isDeskShape(d); })
            .map(function (d) { return { desk: d, w: d.w, h: d.h }; });
    }

    viewport.addEventListener('pointerdown', function (event) {
        if ((event.pointerType === 'mouse' && event.button !== 0) || spaceHeld) {
            return; // the middle button and Space + drag pan the plan (floor-plan.js)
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
                // Only the dragged desk turns: selected desks keep their own angles ("Apply this rotation" copies it).
                drag = { kind: 'rotate', item: desk, cx: box.left + box.width / 2, cy: box.top + box.height / 2, moved: false, id: event.pointerId };
            } else {
                var u = toUnits(event.clientX, event.clientY);
                var theta = (desk.r || 0) * Math.PI / 180;
                var corner = CORNERS[name];
                var offset = rotateVector(-corner[0] * desk.w / 2, -corner[1] * desk.h / 2, theta);
                drag = {
                    kind: 'resize', item: desk, sx: corner[0], sy: corner[1], theta: theta, k: u.k,
                    ax: desk.x + offset.x, ay: desk.y * u.k + offset.y, moved: false, id: event.pointerId,
                    w0: desk.w, h0: desk.h, others: otherShapes(desk),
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
            var movingDesks = moving.map(function (m) { return m.desk; });
            var k = planRatio();
            // The selection snaps by its bounding box – only when no desk in it is rotated off the right angles.
            var box = movingDesks.every(isSquare) ? boxOf(movingDesks, k) : null;
            var targets = box ? snapTargets(movingDesks, k) : null;
            drag = { kind: 'desk', item: desk, start: p, moving: moving, box: box, targets: targets, k: k, moved: false, id: event.pointerId };
            marker.setPointerCapture(event.pointerId);
            event.preventDefault();
            return;
        }

        if (mode === 'desks' && adding && event.isPrimary) {
            var preview = document.createElement('div');
            preview.className = 'ob-plan-desk-draft';
            preview.hidden = true;
            stage.appendChild(preview);
            drag = { kind: 'add', x0: p.x, y0: p.y, cx: event.clientX, cy: event.clientY, draft: preview, moved: false, id: event.pointerId };
            viewport.setPointerCapture(event.pointerId);
            event.preventDefault();
            return;
        }

        // An area that is not on the plan yet (e.g. just created) is drawn even on top of other areas' rectangles.
        var shape = target ? target.closest('[data-ob-area]') : null;
        var selectedArea = mode === 'areas' ? current() : null;
        if (mode === 'areas' && shape && !(selectedArea && !hasShape(selectedArea))) {
            var area = areas.get(shape.getAttribute('data-ob-area'));
            select('areas', area.id);
            drag = { kind: 'move-area', item: area, dx: area.x - p.x, dy: area.y - p.y, k: planRatio(), moved: false, id: event.pointerId };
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
        if (drag.kind === 'add') {
            // A tap may wobble a little: only a real drag draws a shape.
            if (!drag.moved && Math.abs(event.clientX - drag.cx) + Math.abs(event.clientY - drag.cy) < 8) {
                return;
            }
            drag.moved = true;
            showGrid(event, true);
            var box = drawnRect(drag, p, event);
            drag.draft.hidden = false;
            drag.draft.style.left = pct(box.x);
            drag.draft.style.top = pct(box.y);
            drag.draft.style.width = pct(box.w);
            drag.draft.style.height = pct(box.h);
            return;
        }
        drag.moved = true;
        showGrid(event, drag.kind !== 'rotate' && !(drag.kind === 'desk' && !drag.box) && !(drag.kind === 'resize' && !isSquare(drag.item)));
        if (drag.kind === 'desk') {
            var dx = p.x - drag.start.x;
            var dy = p.y - drag.start.y;
            var guides = [];
            if (drag.box) {
                // Per axis: a nearby desk or area edge first, else the grid (T17l). Tolerance in screen pixels.
                var du = dy * drag.k;
                var tol = OBJECT_SNAP_PX / Math.max(1, stage.getBoundingClientRect().width);
                var moved = boxRecord(drag.box.x0 + dx, drag.box.x1 + dx, drag.box.y0 + du, drag.box.y1 + du);
                var sx = snapAxis('x', moved, event, tol, drag.targets);
                var sy = snapAxis('y', moved, event, tol, drag.targets);
                dx += sx.shift;
                du += sy.shift;
                dy = du / drag.k;
                guides = sx.guides.concat(sy.guides);
            }
            drawGuides(guides, drag.k);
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
            if (snapping(event) && isSquare(drag.item)) {
                // The dragged corner lands on a grid crossing (the opposite corner stays where it is).
                u.x = toGrid(u.x);
                u.y = toGrid(u.y);
            }
            var local = rotateVector(u.x - drag.ax, u.y - drag.ay, -drag.theta);
            var w = size(drag.sx * local.x);
            var h = size(drag.sy * local.y);
            var centre = rotateVector(drag.sx * w / 2, drag.sy * h / 2, drag.theta);
            drag.item.w = w;
            drag.item.h = h;
            drag.item.x = round(clamp(drag.ax + centre.x, 0, 1));
            drag.item.y = round(clamp((drag.ay + centre.y) / drag.k, 0, 1));
            // The other selected shapes change width/depth by the same amount, each around its own centre and keeping
            // its own rotation.
            drag.others.forEach(function (o) {
                o.desk.w = size(o.w + (w - drag.w0));
                o.desk.h = size(o.h + (h - drag.h0));
                renderDesk(o.desk);
            });
            renderDesk(drag.item);
            renderShapePanel(drag.item);
        } else if (drag.kind === 'move-area') {
            var a = drag.item;
            var ax = p.x + drag.dx;
            var ay = p.y + drag.dy;
            if (snapping(event)) {
                ax += edgeShift(ax, ax + a.w);
                var ayu = ay * drag.k;
                ayu += edgeShift(ayu, ayu + a.h * drag.k);
                ay = ayu / drag.k;
            }
            a.x = round(clamp(ax, 0, 1 - a.w));
            a.y = round(clamp(ay, 0, 1 - a.h));
            renderArea(a);
        } else if (drag.kind === 'draw') {
            var r = drawnRect(drag, p, event);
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
        showGrid(event, false);
        drawGuides([], 1);
        if (finished.kind === 'add') {
            finished.draft.remove();
            lastDragEnd = Date.now();
            if (event.type === 'pointercancel') {
                return;
            }
            var end = zoom.toPlan(event.clientX, event.clientY);
            var box = drawnRect(finished, end, event);
            var k = planRatio();
            if (finished.moved && box.w >= MIN_SIZE && box.h * k >= MIN_SIZE) {
                addDeskAt({ x: round(box.x + box.w / 2), y: round(box.y + box.h / 2), w: size(box.w), h: size(box.h * k), r: 0 });
            } else {
                var dot = snapping(event) ? snapPoint({ x: finished.x0, y: finished.y0 }, k) : { x: finished.x0, y: finished.y0 };
                addDeskAt({ x: round(clamp(dot.x, 0, 1)), y: round(clamp(dot.y, 0, 1)) });
            }
            return;
        }
        if (finished.kind === 'draw') {
            finished.draft.remove();
            var p = zoom.toPlan(event.clientX, event.clientY);
            var r = drawnRect(finished, p, event);
            if (finished.moved && r.w >= 0.01 && r.h >= 0.01) {
                finished.item.x = r.x;
                finished.item.y = r.y;
                finished.item.w = r.w;
                finished.item.h = r.h;
                markDirty();
            } else if (!finished.moved && hasShape(finished.item)) {
                lastDragEnd = Date.now();
                select('areas', null, false); // a click beside a drawn area clears the selection
                return;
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
        if (mode !== 'desks' || adding || spaceHeld || Date.now() - lastDragEnd < 50) {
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
        // A click on an empty spot places a desk that is not on the plan yet; otherwise it clears the selection
        // (placed desks are moved by dragging or with the arrow keys, never by a stray click).
        if (isPlaced(desk) || group.size > 1 || desk.pending === 'delete') {
            select('desks', null, false);
            return;
        }
        var p = zoom.toPlan(event.clientX, event.clientY);
        if (snapping(event)) {
            p = snapPoint(p, planRatio());
        }
        desk.x = round(p.x);
        desk.y = round(p.y);
        markDirty();
        render();
    });

    /** The rectangle drawn from the drag's start to a plan point, both corners on the grid while snapping. */
    function drawnRect(dragState, end, event) {
        var a = { x: dragState.x0, y: dragState.y0 };
        var b = end;
        if (snapping(event)) {
            var k = planRatio();
            a = snapPoint(a, k);
            b = snapPoint(b, k);
        }
        return rectOf(a.x, a.y, b.x, b.y);
    }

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
        if ((event.ctrlKey || event.metaKey) && !event.altKey && (event.key === 's' || event.key === 'S')) {
            event.preventDefault(); // Ctrl + S saves the layout, also while typing a code or name
            submitLayout();
            return;
        }
        if (target instanceof HTMLElement && target.closest('input, select, textarea')) {
            return; // fields keep their own undo
        }
        if ((event.ctrlKey || event.metaKey) && !event.altKey && (event.key === 'z' || event.key === 'Z' || event.key === 'y' || event.key === 'Y')) {
            event.preventDefault();
            if (event.key === 'y' || event.key === 'Y' || event.shiftKey) {
                redo();
            } else {
                undo();
            }
            return;
        }
        if (event.key === 'Escape' && adding) {
            event.preventDefault();
            setAdding(false);
            return;
        }
        if (event.key === 'Escape' && editor.classList.contains('is-fullscreen')) {
            event.preventDefault();
            setFullscreen(false);
            return;
        }
        if (event.code === 'Space' && !(target instanceof HTMLElement && target.closest('button, a, summary, [role="button"]'))) {
            event.preventDefault(); // Space + drag pans; the page must not scroll
            if (!event.repeat) {
                setSpaceHeld(true);
            }
            return;
        }
        if (!event.ctrlKey && !event.metaKey && !event.altKey) {
            switch (event.key) {
                case '+':
                case '=':
                    event.preventDefault();
                    zoom.zoomBy(1.5);
                    return;
                case '-':
                case '_':
                    event.preventDefault();
                    zoom.zoomBy(1 / 1.5);
                    return;
                case '0':
                    event.preventDefault();
                    zoom.fit();
                    return;
                case 'z':
                case 'Z':
                    event.preventDefault();
                    zoomToSelection();
                    return;
                case 'f':
                case 'F':
                    event.preventDefault();
                    setFullscreen(!editor.classList.contains('is-fullscreen'));
                    return;
                default:
                    break;
            }
        }
        if (!item) {
            return;
        }
        var placed = selected.kind === 'desks' ? isPlaced(item) : hasShape(item);
        if (!placed) {
            return;
        }

        if (selected.kind === 'desks' && (event.ctrlKey || event.metaKey) && (event.key === 'd' || event.key === 'D')) {
            event.preventDefault();
            copySelection(1, copyDirection.value, parseFloat(copySpacing.value) / 100);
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
            markDirty('key-rotate');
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
        markDirty(event.altKey ? 'key-size' : 'key-move');
        render();
    });

    document.addEventListener('keyup', function (event) {
        if (event.code === 'Space' && spaceHeld) {
            setSpaceHeld(false);
        }
    });
    window.addEventListener('blur', function () { setSpaceHeld(false); });

    // ---- save ----------------------------------------------------------------------------------------------------

    /** Submits the save form like its button does (validation in the submit handler included). */
    function submitLayout() {
        if (typeof saveForm.requestSubmit === 'function') {
            saveForm.requestSubmit();
        } else {
            saveForm.querySelector('[type="submit"]').click();
        }
    }

    /** Shows the side panel again when a field in it must be fixed. */
    function revealPanel() {
        if (workspace.classList.contains('is-panel-hidden')) {
            setPanelHidden(false);
        }
    }

    saveForm.addEventListener('submit', function (event) {
        var invalidArea = null;
        areas.forEach(function (a) {
            if (!invalidArea && (a.isNew || a.name !== a.originalName) && areaNameError(a)) {
                invalidArea = a;
            }
        });
        if (invalidArea) {
            event.preventDefault();
            editor.querySelector('#mode-areas').checked = true;
            setMode('areas');
            select('areas', invalidArea.id, false);
            revealPanel();
            help.textContent = 'Area ' + (invalidArea.name || '(no name)') + ': ' + areaNameError(invalidArea) + ' Fix the name, then save again.';
            areaNameInput.focus();
            return;
        }

        var invalid = null;
        desks.forEach(function (d) {
            if (!invalid && d.isNew && codeError(d)) {
                invalid = d;
            }
        });
        if (invalid) {
            event.preventDefault();
            editor.querySelector('#mode-desks').checked = true;
            setMode('desks');
            select('desks', invalid.id, false);
            revealPanel();
            help.textContent = 'Desk ' + invalid.label + ': ' + codeError(invalid) + ' Fix the code, then save again.';
            newCode.focus();
            return;
        }

        var layout = { desks: [], areas: [], newDesks: [], deleteDesks: [], deactivateDesks: [], newAreas: [], renameAreas: [] };
        areas.forEach(function (a) {
            if (a.isNew) {
                layout.newAreas.push({ key: a.id, name: a.name });
            } else if (a.name !== a.originalName) {
                layout.renameAreas.push({ id: a.id, name: a.name });
            }
        });
        desks.forEach(function (d) {
            if (d.pending === 'delete') {
                layout.deleteDesks.push(d.id);
                return;
            }
            if (d.pending === 'deactivate') {
                layout.deactivateDesks.push(d.id);
            }
            if (!isPlaced(d)) {
                return;
            }
            var entry = d.isNew ? { areaId: d.areaId, code: d.code, x: d.x, y: d.y } : { id: d.id, x: d.x, y: d.y };
            if (isDeskShape(d)) {
                entry.w = d.w;
                entry.h = d.h;
                entry.r = d.r || 0;
            }
            (d.isNew ? layout.newDesks : layout.desks).push(entry);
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

    try {
        if (window.localStorage.getItem(PANEL_KEY) === '1') {
            setPanelHidden(true);
        }
    } catch (e) {
        // storage blocked – start with the panel shown
    }
    var storedSnap = null;
    var storedGrid = null;
    var storedObjects = null;
    try {
        storedSnap = window.localStorage.getItem(SNAP_KEY);
        storedGrid = window.localStorage.getItem(GRID_KEY);
        storedObjects = window.localStorage.getItem(OBJECTS_KEY);
    } catch (e) {
        // storage blocked – snapping on with the default grid
    }
    setSnap(storedSnap !== '0', false);
    setObjects(storedObjects !== '0', false);
    setGridStep(storedGrid ? parseFloat(storedGrid) : parseFloat(gridSelect.value), false);
    renderAreaOptions();
    renderSaveShortcut();
    setMode('desks');
    history.last = snapshot();
    renderHistoryButtons();

    // On a desktop the plan is sized to the window: bring the editor into view when the page opens at the top.
    if (window.scrollY === 0 && window.matchMedia('(min-width: 992px)').matches) {
        editor.scrollIntoView({ block: 'start' });
    }
})();
