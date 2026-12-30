/**
 * @file contourDrawInterop.js
 * High-frame-rate (60-120 FPS) SVG tooth contour drawing engine used by fullscreen Editor Mode.
 *
 * Keeps all high-frequency pointermove tracking and live draft SVG rendering in JavaScript
 * (avoiding Blazor interop jitter during drags) and invokes .NET only when the vertex count
 * changes or a contour is finalized/cancelled.
 *
 * Supports two seamless input styles simultaneously:
 *  - Freehand trace: press and drag around a tooth, then release to auto-close & RDP-simplify.
 *  - Point-by-point polygon: click vertices, then click the start marker, double-click, or press Enter.
 */

window.contourDrawInterop = {
    /**
     * Attaches an interactive contour drawing session to an overlay `<svg>` element whose viewBox
     * maps 1:1 to `(imageWidth x imageHeight)` in native radiograph pixel coordinates.
     *
     * @param {SVGSVGElement} svgElement Overlay SVG receiving pointer events and rendering draft geometry.
     * @param {number} imageWidth Natural radiograph width in pixels.
     * @param {number} imageHeight Natural radiograph height in pixels.
     * @param {object} dotNetRef Blazor reference exposing `OnDraftPointCountChanged`, `OnContourCompleted`, and `OnContourCancelled`.
     * @returns {{ undoPoint: () => void, finish: () => boolean, dispose: () => void }|null}
     */
    startSession(svgElement, imageWidth, imageHeight, dotNetRef) {
        if (!svgElement || imageWidth <= 0 || imageHeight <= 0) return null;

        const SVG_NS = 'http://www.w3.org/2000/svg';

        // Base distance thresholds expressed in native image pixels at 1x zoom (divided by live zoom at runtime).
        /** Minimum distance between consecutive sampled points during a freehand drag. */
        const baseMinSampleDist = Math.max(4, imageWidth * 0.004);
        /** Pointer movement threshold required to distinguish a freehand drag from a stationary click. */
        const baseDragStartDist = Math.max(6, imageWidth * 0.006);
        /** Snap radius around the first vertex to close a click-by-click polygon. */
        const baseCloseSnapDist = Math.max(12, imageWidth * 0.012);
        /** Ramer-Douglas-Peucker simplification tolerance for compact freehand polygons. */
        const baseSimplifyEps = Math.max(2, imageWidth * 0.0018);

        /**
         * Computes the active CSS zoom factor of the radiograph container (`rect.width / clientWidth`)
         * so stroke widths, vertex handles, and snap distances remain constant in screen pixels
         * whether the user is zoomed in (2x-4x) or in full panoramic view (1x).
         * @returns {number}
         */
        const getZoomScale = () => {
            const clientW = svgElement.clientWidth;
            if (!clientW || clientW <= 0) return 1;
            const rectW = svgElement.getBoundingClientRect().width;
            return rectW > 0 ? Math.max(1, rectW / clientW) : 1;
        };

        /** Accumulated draft contour vertices in native image pixel coordinates. */
        let points = [];
        /** Current cursor position in native image pixel coordinates (used for rubber-band preview). */
        let cursor = null;
        /** True while the primary pointer button is held down. */
        let pointerDown = false;
        /** Active pointerId captured during a stroke to ignore multi-touch interference. */
        let activePointerId = null;
        /** True once pointer movement exceeds `dragStartDist` while pressed (freehand mode). */
        let isDraggingFreehand = false;
        /** Image-space coordinates where the current pointerdown began. */
        let downPoint = null;
        /** Total path length traced during the current freehand drag (prevents accidental micro-drag closes). */
        let dragTravel = 0;

        // Create reusable SVG primitives inside the drawing layer.
        const pathEl = document.createElementNS(SVG_NS, 'polygon');
        pathEl.setAttribute('class', 'draft-contour-fill');

        const lineEl = document.createElementNS(SVG_NS, 'polyline');
        lineEl.setAttribute('class', 'draft-contour-stroke');

        const rubberEl = document.createElementNS(SVG_NS, 'line');
        rubberEl.setAttribute('class', 'draft-contour-rubber');
        rubberEl.style.display = 'none';

        const verticesGroup = document.createElementNS(SVG_NS, 'g');

        svgElement.replaceChildren(pathEl, lineEl, rubberEl, verticesGroup);

        /**
         * Converts a viewport pointer event to clamped native radiograph pixel coordinates.
         * Because CSS `scale() translate()` preserves axis alignment, `getBoundingClientRect()`
         * maps accurately at every zoom level and pan offset.
         * @param {PointerEvent} e
         * @returns {{ x: number, y: number }|null}
         */
        const toImagePoint = (e) => {
            const rect = svgElement.getBoundingClientRect();
            if (rect.width <= 0 || rect.height <= 0) return null;
            const x = ((e.clientX - rect.left) / rect.width) * imageWidth;
            const y = ((e.clientY - rect.top) / rect.height) * imageHeight;
            return {
                x: Math.max(0, Math.min(imageWidth, x)),
                y: Math.max(0, Math.min(imageHeight, y))
            };
        };

        /** Euclidean distance in image pixels between two 2D points. */
        const dist = (a, b) => Math.hypot(a.x - b.x, a.y - b.y);

        /** Informs Blazor of the current vertex count so Undo/Finish buttons enable/disable reactively. */
        const notifyCount = () => {
            dotNetRef.invokeMethodAsync('OnDraftPointCountChanged', points.length).catch(() => {});
        };

        /**
         * Re-renders the translucent draft polygon fill, dashed outline, rubber-band segment,
         * and zoom-compensated vertex handles directly in the SVG DOM.
         */
        const render = () => {
            const zoom = getZoomScale();
            const strokeW = Math.max(0.8, (imageWidth / 520) / zoom);
            const ptRadius = Math.max(1.8, (imageWidth / 280) / zoom);
            const closeSnapDist = baseCloseSnapDist / zoom;

            if (points.length === 0) {
                pathEl.setAttribute('points', '');
                lineEl.setAttribute('points', '');
                rubberEl.style.display = 'none';
                verticesGroup.replaceChildren();
                return;
            }

            const ptsStr = points.map(p => `${p.x.toFixed(1)},${p.y.toFixed(1)}`).join(' ');
            lineEl.setAttribute('points', ptsStr);
            lineEl.setAttribute('stroke-width', strokeW.toFixed(2));
            lineEl.setAttribute('stroke-dasharray', `${(strokeW * 2.2).toFixed(1)} ${(strokeW * 1.6).toFixed(1)}`);

            // Show translucent polygon fill once at least 3 vertices form an area.
            if (points.length >= 3) {
                pathEl.setAttribute('points', ptsStr);
            } else {
                pathEl.setAttribute('points', '');
            }

            // Show rubber-band preview line from the last clicked vertex to the live cursor.
            if (cursor && !isDraggingFreehand) {
                const last = points[points.length - 1];
                rubberEl.setAttribute('x1', last.x.toFixed(1));
                rubberEl.setAttribute('y1', last.y.toFixed(1));
                rubberEl.setAttribute('x2', cursor.x.toFixed(1));
                rubberEl.setAttribute('y2', cursor.y.toFixed(1));
                rubberEl.setAttribute('stroke-width', (strokeW * 0.85).toFixed(2));
                rubberEl.style.display = '';
            } else {
                rubberEl.style.display = 'none';
            }

            // Render vertex handles in click-by-click mode, or only the start anchor during freehand drags.
            verticesGroup.replaceChildren();
            const showAll = !isDraggingFreehand && points.length <= 40;
            const countToShow = showAll ? points.length : 1;
            for (let i = 0; i < countToShow; i++) {
                const p = points[i];
                const isFirst = i === 0;
                // Enlarge the start vertex when the cursor hovers within snap-to-close distance.
                const nearFirst = isFirst && points.length >= 3 && cursor && dist(cursor, p) <= closeSnapDist;
                const circle = document.createElementNS(SVG_NS, 'circle');
                circle.setAttribute('cx', p.x.toFixed(1));
                circle.setAttribute('cy', p.y.toFixed(1));
                circle.setAttribute('r', (nearFirst ? ptRadius * 1.7 : isFirst ? ptRadius * 1.25 : ptRadius).toFixed(2));
                circle.setAttribute('class', isFirst ? 'draft-vertex draft-vertex-start' : 'draft-vertex');
                verticesGroup.appendChild(circle);
            }
        };

        /**
         * Reduces dense freehand strokes to a clean, compact polygon using the
         * Ramer-Douglas-Peucker (RDP) algorithm while preserving tooth silhouette fidelity.
         * @param {{ x: number, y: number }[]} pts Raw sampled contour points.
         * @param {number} eps Maximum perpendicular deviation tolerance in image pixels.
         * @returns {{ x: number, y: number }[]}
         */
        const simplifyPolygon = (pts, eps) => {
            if (pts.length <= 4) return pts;

            /** Perpendicular distance from point `p` to the infinite line through `a` and `b`. */
            const perpDist = (p, a, b) => {
                const dx = b.x - a.x;
                const dy = b.y - a.y;
                if (dx === 0 && dy === 0) return dist(p, a);
                const t = ((p.x - a.x) * dx + (p.y - a.y) * dy) / (dx * dx + dy * dy);
                const projX = a.x + t * dx;
                const projY = a.y + t * dy;
                return Math.hypot(p.x - projX, p.y - projY);
            };

            /** Recursive RDP polyline decimation. */
            const rdp = (arr, epsilon) => {
                if (arr.length <= 2) return arr;
                let maxD = 0;
                let maxIdx = 0;
                const first = arr[0];
                const last = arr[arr.length - 1];
                for (let i = 1; i < arr.length - 1; i++) {
                    const d = perpDist(arr[i], first, last);
                    if (d > maxD) {
                        maxD = d;
                        maxIdx = i;
                    }
                }
                if (maxD > epsilon) {
                    const left = rdp(arr.slice(0, maxIdx + 1), epsilon);
                    const right = rdp(arr.slice(maxIdx), epsilon);
                    return left.slice(0, -1).concat(right);
                }
                return [first, last];
            };

            // Temporarily close the loop so the start/end seam simplifies cleanly, then drop the duplicate.
            const closed = pts.concat([pts[0]]);
            const reduced = rdp(closed, eps);
            if (reduced.length > 3) {
                reduced.pop();
            }
            return reduced.length >= 3 ? reduced : pts;
        };

        /**
         * Finalizes the current draft contour, clears the overlay, and sends the finalized
         * polygon vertices to Blazor (`OnContourCompleted`).
         * @param {boolean} shouldSimplify True for freehand strokes; false for explicit clicked vertices.
         * @returns {boolean} True if a valid >=3-vertex polygon was emitted.
         */
        const finish = (shouldSimplify) => {
            if (points.length < 3) return false;
            const simplifyEps = baseSimplifyEps / getZoomScale();
            const finalPts = shouldSimplify ? simplifyPolygon(points, simplifyEps) : points.slice();
            points = [];
            cursor = null;
            isDraggingFreehand = false;
            render();
            dotNetRef.invokeMethodAsync('OnContourCompleted', finalPts).catch(() => {});
            return true;
        };

        /** Begins a potential click or freehand stroke on primary button press. */
        const onPointerDown = (e) => {
            if (e.button !== 0) return;
            e.preventDefault();
            const pt = toImagePoint(e);
            if (!pt) return;

            pointerDown = true;
            activePointerId = e.pointerId;
            downPoint = pt;
            dragTravel = 0;
            isDraggingFreehand = false;
            try {
                svgElement.setPointerCapture(e.pointerId);
            } catch {
                // Ignore pointer capture errors on synthetic/unsupported pointers.
            }
        };

        /** Tracks cursor movement for rubber-band preview and samples points during freehand drags. */
        const onPointerMove = (e) => {
            const pt = toImagePoint(e);
            if (!pt) return;
            cursor = pt;

            if (pointerDown && e.pointerId === activePointerId && downPoint) {
                const zoom = getZoomScale();
                const dragStartDist = baseDragStartDist / zoom;
                const minSampleDist = baseMinSampleDist / zoom;
                const moved = dist(downPoint, pt);
                if (!isDraggingFreehand && moved >= dragStartDist) {
                    // Transition from click candidate into freehand tracing from the initial press point.
                    isDraggingFreehand = true;
                    if (points.length === 0) {
                        points.push(downPoint);
                    }
                    points.push(pt);
                    dragTravel += moved;
                    notifyCount();
                } else if (isDraggingFreehand) {
                    const last = points[points.length - 1];
                    const step = dist(last, pt);
                    if (step >= minSampleDist) {
                        points.push(pt);
                        dragTravel += step;
                    }
                }
            }

            render();
        };

        /** Completes a freehand stroke on release or appends/closes a polygon vertex on click. */
        const onPointerUp = (e) => {
            if (!pointerDown || e.pointerId !== activePointerId) return;
            pointerDown = false;
            try {
                svgElement.releasePointerCapture(e.pointerId);
            } catch {
                // Ignore release errors.
            }

            const pt = toImagePoint(e) || downPoint;
            downPoint = null;
            activePointerId = null;

            const zoom = getZoomScale();
            const closeSnapDist = baseCloseSnapDist / zoom;

            if (isDraggingFreehand) {
                isDraggingFreehand = false;
                // Auto-close and simplify substantial freehand traces immediately on pointer release.
                if (points.length >= 5 && dragTravel >= closeSnapDist * 1.5) {
                    finish(true);
                    return;
                }
                // Short accidental drag: keep points editable so the user can continue clicking or undo.
                notifyCount();
                render();
                return;
            }

            if (!pt) return;

            // Click-by-click polygon mode: clicking within snap distance of vertex 0 closes the contour.
            if (points.length >= 3 && dist(pt, points[0]) <= closeSnapDist) {
                finish(false);
                return;
            }

            points.push(pt);
            notifyCount();
            render();
        };

        /** Double-clicking finishes a click-by-click polygon once at least 3 vertices exist. */
        const onDoubleClick = (e) => {
            e.preventDefault();
            if (points.length >= 3) {
                finish(false);
            }
        };

        /** Keyboard shortcuts during drawing: Escape cancels, Enter finishes, Backspace/Ctrl+Z undoes a point. */
        const onKeyDown = (e) => {
            if (e.key === 'Escape') {
                e.preventDefault();
                dotNetRef.invokeMethodAsync('OnContourCancelled').catch(() => {});
            } else if (e.key === 'Enter' && points.length >= 3) {
                e.preventDefault();
                finish(false);
            } else if ((e.key === 'Backspace' || (e.ctrlKey && e.key.toLowerCase() === 'z')) && points.length > 0) {
                e.preventDefault();
                points.pop();
                notifyCount();
                render();
            }
        };

        svgElement.addEventListener('pointerdown', onPointerDown);
        svgElement.addEventListener('pointermove', onPointerMove);
        svgElement.addEventListener('pointerup', onPointerUp);
        svgElement.addEventListener('dblclick', onDoubleClick);
        window.addEventListener('keydown', onKeyDown);

        return {
            /** Removes the most recently added vertex from the draft polygon. */
            undoPoint() {
                if (points.length === 0) return;
                points.pop();
                notifyCount();
                render();
            },
            /** Programmatically closes and commits the current draft contour (triggered by the Finish button). */
            finish() {
                return finish(false);
            },
            /** Removes all DOM/window listeners and clears draft SVG children. */
            dispose() {
                svgElement.removeEventListener('pointerdown', onPointerDown);
                svgElement.removeEventListener('pointermove', onPointerMove);
                svgElement.removeEventListener('pointerup', onPointerUp);
                svgElement.removeEventListener('dblclick', onDoubleClick);
                window.removeEventListener('keydown', onKeyDown);
                svgElement.replaceChildren();
            }
        };
    }
};
