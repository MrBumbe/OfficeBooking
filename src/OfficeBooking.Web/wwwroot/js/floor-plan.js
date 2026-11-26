// Floor plan zoom & pan (T17b). Every [data-ob-plan] viewport gets: zoom buttons ([data-ob-zoom] in the same card),
// Ctrl/⌘ + wheel zoom, pinch zoom, and drag to pan once zoomed in. Markers keep their on-screen size (CSS variable
// --ob-plan-scale). A drag never triggers a marker's click. The editor (floor-plan-editor.js) uses window.obFloorPlan.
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
     * Attaches zoom/pan to a viewport. options.canPan(event) may veto panning for a pointer down (the editor uses it
     * for markers and drawing); returns { zoomBy, fit, scale, toPlan(clientX, clientY) → {x, y} fractions }.
     */
    function attach(viewport, options) {
        options = options || {};
        var stage = viewport.querySelector('[data-ob-plan-stage]');
        if (!stage) {
            return null;
        }

        var state = { scale: 1, x: 0, y: 0 };
        var pointers = new Map();
        var gesture = null;
        var suppressClick = false;

        function apply() {
            var width = viewport.clientWidth;
            var height = viewport.clientHeight;
            state.scale = clamp(state.scale, MIN_SCALE, MAX_SCALE);
            state.x = clamp(state.x, width - width * state.scale, 0);
            state.y = clamp(state.y, height - height * state.scale, 0);
            stage.style.transform = 'translate(' + state.x + 'px, ' + state.y + 'px) scale(' + state.scale + ')';
            viewport.style.setProperty('--ob-plan-scale', String(state.scale));
            viewport.classList.toggle('is-zoomed', state.scale > 1.001);
        }

        function zoomAt(factor, clientX, clientY) {
            var rect = viewport.getBoundingClientRect();
            var cx = clientX === undefined ? rect.width / 2 : clientX - rect.left;
            var cy = clientY === undefined ? rect.height / 2 : clientY - rect.top;
            var next = clamp(state.scale * factor, MIN_SCALE, MAX_SCALE);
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

        viewport.addEventListener('wheel', function (event) {
            if (!event.ctrlKey && !event.metaKey) {
                return; // plain wheel scrolls the page
            }
            event.preventDefault();
            zoomAt(event.deltaY < 0 ? 1.2 : 1 / 1.2, event.clientX, event.clientY);
        }, { passive: false });

        viewport.addEventListener('pointerdown', function (event) {
            if (event.pointerType === 'mouse' && event.button !== 0) {
                return;
            }
            pointers.set(event.pointerId, { x: event.clientX, y: event.clientY });
            suppressClick = false;

            if (pointers.size === 2) {
                var pts = Array.from(pointers.values());
                gesture = {
                    type: 'pinch',
                    distance: Math.hypot(pts[0].x - pts[1].x, pts[0].y - pts[1].y),
                    scale: state.scale,
                };
                viewport.setPointerCapture(event.pointerId);
                return;
            }

            if (pointers.size === 1 && state.scale > 1.001 && (!options.canPan || options.canPan(event))) {
                gesture = { type: 'pan', startX: event.clientX, startY: event.clientY, x: state.x, y: state.y, moved: false, id: event.pointerId };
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
                var distance = Math.hypot(pts[0].x - pts[1].x, pts[0].y - pts[1].y);
                if (gesture.distance > 0) {
                    var target = gesture.scale * distance / gesture.distance;
                    zoomAt(target / state.scale, (pts[0].x + pts[1].x) / 2, (pts[0].y + pts[1].y) / 2);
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

        var card = viewport.closest('.card') || viewport.parentElement;
        var controls = card ? card.querySelector('[data-ob-plan-controls]') : null;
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
                } else {
                    fit();
                }
            });
        }

        var hint = card ? card.querySelector('[data-ob-plan-hint]') : null;
        if (hint) {
            hint.classList.remove('d-none');
        }

        window.addEventListener('resize', apply);
        apply();

        return {
            zoomBy: function (factor) { zoomAt(factor); },
            fit: fit,
            scale: function () { return state.scale; },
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
        attach(viewport);
    });
})();
