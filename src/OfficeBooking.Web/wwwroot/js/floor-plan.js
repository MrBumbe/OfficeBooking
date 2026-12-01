// Floor plan zoom & pan (T17b, T17i). Every [data-ob-plan] viewport gets: zoom buttons ([data-ob-zoom] in the same card),
// Ctrl/⌘ + wheel zoom, pinch zoom with two-finger pan, and drag to pan once zoomed in. Markers keep their on-screen size
// (CSS variable --ob-plan-scale). A drag never triggers a marker's click. The image is fitted inside the viewport
// ("contain") and centred, so a viewport may be larger than the image's aspect ratio (the editor's workspace, T17i).
// The editor (floor-plan-editor.js) uses window.obFloorPlan with extra options: plain wheel zoom, a higher maximum zoom,
// forced panning (middle mouse button, Space + drag), zoom to a rectangle, a zoom level label and an overview map.
(function () {
    'use strict';

    var MIN_SCALE = 1;
    var MAX_SCALE = 8;
    var STEP = 1.5;
    var DRAG_THRESHOLD = 5;

    function clamp(value, min, max) {
        return Math.min(max, Math.max(min, value));
    }

    /**
     * Attaches zoom/pan to a viewport. Options:
     *  - canPan(event): may veto panning for a pointer down (the editor uses it for markers and drawing);
     *  - forcePan(event): true when this pointer down must pan whatever is under it (middle button, Space held);
     *  - wheelZoom: the plain mouse wheel zooms (otherwise only Ctrl/⌘ + wheel, the plain wheel scrolls the page);
     *  - maxScale: highest zoom (default 8);
     *  - onChange(): called after every zoom/pan.
     * Returns { zoomBy, fit, scale, toPlan(clientX, clientY) → {x, y} fractions, zoomToRect, centerOn, view }.
     */
    function attach(viewport, options) {
        options = options || {};
        var stage = viewport.querySelector('[data-ob-plan-stage]');
        if (!stage) {
            return null;
        }

        var maxScale = options.maxScale || MAX_SCALE;
        var state = { scale: 1, x: 0, y: 0 };
        var box = { vw: 0, vh: 0, sw: 0, sh: 0 }; // viewport size, fitted (unscaled) stage size – CSS pixels
        var pointers = new Map();
        var gesture = null;
        var suppressClick = false;

        var imageWidth = parseFloat(viewport.style.getPropertyValue('--ob-plan-w')) || 0;
        var imageHeight = parseFloat(viewport.style.getPropertyValue('--ob-plan-h')) || 0;

        var card = viewport.closest('.card') || viewport.parentElement;
        var controls = card ? card.querySelector('[data-ob-plan-controls]') : null;
        var level = card ? card.querySelector('[data-ob-zoom-level]') : null;
        var minimap = card ? card.querySelector('[data-ob-minimap]') : null;
        var minimapView = minimap ? minimap.querySelector('[data-ob-minimap-view]') : null;

        /** Fits the image inside the viewport (keeping its aspect ratio); the stage gets that size in pixels. */
        function measure() {
            box.vw = viewport.clientWidth;
            box.vh = viewport.clientHeight;
            if (imageWidth > 0 && imageHeight > 0 && box.vw > 0 && box.vh > 0) {
                var fit = Math.min(box.vw / imageWidth, box.vh / imageHeight);
                box.sw = imageWidth * fit;
                box.sh = imageHeight * fit;
            } else {
                box.sw = box.vw;
                box.sh = box.vh;
            }
            stage.style.right = 'auto';
            stage.style.bottom = 'auto';
            stage.style.width = box.sw + 'px';
            stage.style.height = box.sh + 'px';
        }

        /** Keeps the plan in view: centred along an axis where it is smaller than the viewport, edge to edge otherwise. */
        function constrain(value, size, room) {
            return size <= room ? (room - size) / 2 : clamp(value, room - size, 0);
        }

        function apply() {
            state.scale = clamp(state.scale, MIN_SCALE, maxScale);
            state.x = constrain(state.x, box.sw * state.scale, box.vw);
            state.y = constrain(state.y, box.sh * state.scale, box.vh);
            stage.style.transform = 'translate(' + state.x + 'px, ' + state.y + 'px) scale(' + state.scale + ')';
            viewport.style.setProperty('--ob-plan-scale', String(state.scale));
            viewport.classList.toggle('is-zoomed', state.scale > 1.001);
            if (level) {
                level.textContent = Math.round(state.scale * 100) + '%';
            }
            renderMinimap();
            if (options.onChange) {
                options.onChange();
            }
        }

        function zoomAt(factor, clientX, clientY) {
            var rect = viewport.getBoundingClientRect();
            var cx = clientX === undefined ? rect.width / 2 : clientX - rect.left;
            var cy = clientY === undefined ? rect.height / 2 : clientY - rect.top;
            var next = clamp(state.scale * factor, MIN_SCALE, maxScale);
            var ratio = next / state.scale;
            state.x = cx - (cx - state.x) * ratio;
            state.y = cy - (cy - state.y) * ratio;
            state.scale = next;
            apply();
        }

        function fit() {
            state.scale = 1;
            state.x = 0;
            state.y = 0;
            apply();
        }

        /** Puts the plan point (fractions) in the middle of the viewport, keeping the zoom. */
        function centerOn(fx, fy) {
            state.x = box.vw / 2 - fx * box.sw * state.scale;
            state.y = box.vh / 2 - fy * box.sh * state.scale;
            apply();
        }

        /** Zooms so that the rectangle (fractions of the image) fills the viewport, with a margin around it. */
        function zoomToRect(x, y, w, h, margin) {
            margin = typeof margin === 'number' ? margin : 0.15;
            var width = Math.max(w, 0.01) * (1 + 2 * margin);
            var height = Math.max(h, 0.01) * (1 + 2 * margin);
            state.scale = clamp(Math.min(box.vw / (width * box.sw), box.vh / (height * box.sh)), MIN_SCALE, maxScale);
            centerOn(x + w / 2, y + h / 2);
        }

        /** The visible part of the plan, as fractions of the image. */
        function view() {
            var w = box.sw * state.scale;
            var h = box.sh * state.scale;
            var x0 = clamp(-state.x / w, 0, 1);
            var y0 = clamp(-state.y / h, 0, 1);
            return {
                x: x0,
                y: y0,
                w: clamp((box.vw - state.x) / w, 0, 1) - x0,
                h: clamp((box.vh - state.y) / h, 0, 1) - y0,
            };
        }

        // ---- overview map (editor): shows the visible part; click or drag on it to move there --------------------------

        function renderMinimap() {
            if (!minimap) {
                return;
            }
            var zoomed = state.scale > 1.001;
            minimap.hidden = !zoomed;
            if (!zoomed || !minimapView) {
                return;
            }
            var v = view();
            minimapView.style.left = (v.x * 100) + '%';
            minimapView.style.top = (v.y * 100) + '%';
            minimapView.style.width = (v.w * 100) + '%';
            minimapView.style.height = (v.h * 100) + '%';
        }

        if (minimap) {
            var minimapDrag = null;
            var moveTo = function (event) {
                var rect = minimap.getBoundingClientRect();
                centerOn(clamp((event.clientX - rect.left) / rect.width, 0, 1), clamp((event.clientY - rect.top) / rect.height, 0, 1));
            };
            minimap.addEventListener('pointerdown', function (event) {
                minimapDrag = event.pointerId;
                minimap.setPointerCapture(event.pointerId);
                moveTo(event);
                event.preventDefault();
            });
            minimap.addEventListener('pointermove', function (event) {
                if (minimapDrag === event.pointerId) {
                    moveTo(event);
                }
            });
            var stopMinimap = function () { minimapDrag = null; };
            minimap.addEventListener('pointerup', stopMinimap);
            minimap.addEventListener('pointercancel', stopMinimap);
        }

        // ---- wheel, pointers, pinch ------------------------------------------------------------------------------------

        viewport.addEventListener('wheel', function (event) {
            if (!options.wheelZoom && !event.ctrlKey && !event.metaKey) {
                return; // plain wheel scrolls the page
            }
            event.preventDefault();
            // Smooth for trackpads (small deltas), one notch of a mouse wheel ≈ 20 %.
            var delta = event.deltaY * (event.deltaMode === 1 ? 16 : event.deltaMode === 2 ? 400 : 1);
            zoomAt(clamp(Math.exp(-delta * 0.0018), 0.5, 2), event.clientX, event.clientY);
        }, { passive: false });

        // The middle button pans: no auto-scroll.
        viewport.addEventListener('mousedown', function (event) {
            if (event.button === 1) {
                event.preventDefault();
            }
        });

        viewport.addEventListener('pointerdown', function (event) {
            var forced = !!options.forcePan && options.forcePan(event);
            if (event.pointerType === 'mouse' && event.button !== 0 && !forced) {
                return;
            }
            pointers.set(event.pointerId, { x: event.clientX, y: event.clientY });
            suppressClick = false;

            if (pointers.size === 2) {
                var pts = Array.from(pointers.values());
                var rect = viewport.getBoundingClientRect();
                var mx = (pts[0].x + pts[1].x) / 2 - rect.left;
                var my = (pts[0].y + pts[1].y) / 2 - rect.top;
                gesture = {
                    type: 'pinch',
                    distance: Math.hypot(pts[0].x - pts[1].x, pts[0].y - pts[1].y),
                    scale: state.scale,
                    // The plan point under the fingers (unscaled stage pixels) stays under them while they move.
                    px: (mx - state.x) / state.scale,
                    py: (my - state.y) / state.scale,
                };
                viewport.setPointerCapture(event.pointerId);
                return;
            }

            if (pointers.size === 1 && (forced || (state.scale > 1.001 && (!options.canPan || options.canPan(event))))) {
                gesture = { type: 'pan', startX: event.clientX, startY: event.clientY, x: state.x, y: state.y, moved: false, id: event.pointerId };
                if (forced) {
                    event.preventDefault();
                }
            } else {
                gesture = null;
            }
        });

        viewport.addEventListener('pointermove', function (event) {
            if (!pointers.has(event.pointerId)) {
                return;
            }
            pointers.set(event.pointerId, { x: event.clientX, y: event.clientY });

            if (gesture && gesture.type === 'pinch' && pointers.size === 2) {
                var pts = Array.from(pointers.values());
                var rect = viewport.getBoundingClientRect();
                var distance = Math.hypot(pts[0].x - pts[1].x, pts[0].y - pts[1].y);
                if (gesture.distance > 0) {
                    state.scale = clamp(gesture.scale * distance / gesture.distance, MIN_SCALE, maxScale);
                    state.x = (pts[0].x + pts[1].x) / 2 - rect.left - gesture.px * state.scale;
                    state.y = (pts[0].y + pts[1].y) / 2 - rect.top - gesture.py * state.scale;
                    apply();
                }
                suppressClick = true;
                event.preventDefault();
                return;
            }

            if (gesture && gesture.type === 'pan' && gesture.id === event.pointerId) {
                var dx = event.clientX - gesture.startX;
                var dy = event.clientY - gesture.startY;
                if (!gesture.moved && Math.hypot(dx, dy) < DRAG_THRESHOLD) {
                    return;
                }
                if (!gesture.moved) {
                    gesture.moved = true;
                    viewport.setPointerCapture(event.pointerId);
                    viewport.classList.add('is-panning');
                }
                state.x = gesture.x + dx;
                state.y = gesture.y + dy;
                apply();
                suppressClick = true;
                event.preventDefault();
            }
        });

        function end(event) {
            pointers.delete(event.pointerId);
            if (pointers.size < 2 && gesture && gesture.type === 'pinch') {
                gesture = null;
            }
            if (gesture && gesture.type === 'pan' && gesture.id === event.pointerId) {
                gesture = null;
            }
            viewport.classList.remove('is-panning');
        }

        viewport.addEventListener('pointerup', end);
        viewport.addEventListener('pointercancel', end);

        // A drag or pinch is not a click on the marker below the finger.
        viewport.addEventListener('click', function (event) {
            if (suppressClick) {
                event.preventDefault();
                event.stopPropagation();
                suppressClick = false;
            }
        }, true);

        if (controls) {
            controls.hidden = false;
            controls.addEventListener('click', function (event) {
                var button = event.target instanceof Element ? event.target.closest('[data-ob-zoom]') : null;
                if (!button) {
                    return;
                }
                var action = button.getAttribute('data-ob-zoom');
                if (action === 'in') {
                    zoomAt(STEP);
                } else if (action === 'out') {
                    zoomAt(1 / STEP);
                } else if (action === 'fit') {
                    fit();
                }
            });
        }

        var hint = card ? card.querySelector('[data-ob-plan-hint]') : null;
        if (hint) {
            hint.classList.remove('d-none');
        }

        /** After a size change the same plan point stays in the middle. */
        function resize() {
            var centre = box.sw > 0
                ? { x: (box.vw / 2 - state.x) / (box.sw * state.scale), y: (box.vh / 2 - state.y) / (box.sh * state.scale) }
                : null;
            measure();
            if (centre && state.scale > 1.001) {
                centerOn(centre.x, centre.y);
            } else {
                apply();
            }
        }

        if (typeof ResizeObserver === 'function') {
            new ResizeObserver(resize).observe(viewport);
        } else {
            window.addEventListener('resize', resize);
        }
        measure();
        apply();

        return {
            zoomBy: function (factor) { zoomAt(factor); },
            fit: fit,
            scale: function () { return state.scale; },
            zoomToRect: zoomToRect,
            centerOn: centerOn,
            view: view,
            toPlan: function (clientX, clientY) {
                var rect = stage.getBoundingClientRect();
                return {
                    x: clamp((clientX - rect.left) / rect.width, 0, 1),
                    y: clamp((clientY - rect.top) / rect.height, 0, 1),
                };
            },
        };
    }

    window.obFloorPlan = { attach: attach };

    document.querySelectorAll('[data-ob-plan]:not([data-ob-plan-editor])').forEach(function (viewport) {
        var plan = attach(viewport);

        // "Find colleague" link (T17o): zoom in around the highlighted desk (value "true" – the others carry "").
        var highlighted = viewport.querySelector('[data-ob-highlight="true"]');
        if (highlighted) {
            var x = parseFloat(highlighted.style.left) / 100;
            var y = parseFloat(highlighted.style.top) / 100;
            if (isFinite(x) && isFinite(y)) {
                plan.zoomToRect(x - 0.25, y - 0.25, 0.5, 0.5, 0);
            }
        }
    });
})();
