window.contourDrawInterop = {
    /**
     * Attaches an interactive hybrid freehand + point-by-point SVG contour drawing
     * session to an overlay <svg> element mapped 1:1 to (imageWidth x imageHeight).
     */
    startSession(svgElement, imageWidth, imageHeight, dotNetRef) {
        if (!svgElement || imageWidth <= 0 || imageHeight <= 0) return null;

        const SVG_NS = 'http://www.w3.org/2000/svg';
        const baseMinSampleDist = Math.max(4, imageWidth * 0.004);
        const baseDragStartDist = Math.max(6, imageWidth * 0.006);
        const baseCloseSnapDist = Math.max(12, imageWidth * 0.012);
        const baseSimplifyEps = Math.max(2, imageWidth * 0.0018);

        // Live CSS zoom factor so stroke width, handles, and drag thresholds stay constant in screen pixels
        const getZoomScale = () => {
            const clientW = svgElement.clientWidth;
            if (!clientW || clientW <= 0) return 1;
            const rectW = svgElement.getBoundingClientRect().width;
            return rectW > 0 ? Math.max(1, rectW / clientW) : 1;
        };

        let points = [];
        let cursor = null;
        let pointerDown = false;
        let activePointerId = null;
        let isDraggingFreehand = false;
        let downPoint = null;
        let dragTravel = 0;

        const pathEl = document.createElementNS(SVG_NS, 'polygon');
        pathEl.setAttribute('class', 'draft-contour-fill');

        const lineEl = document.createElementNS(SVG_NS, 'polyline');
        lineEl.setAttribute('class', 'draft-contour-stroke');

        const rubberEl = document.createElementNS(SVG_NS, 'line');
        rubberEl.setAttribute('class', 'draft-contour-rubber');
        rubberEl.style.display = 'none';

        const verticesGroup = document.createElementNS(SVG_NS, 'g');

        svgElement.replaceChildren(pathEl, lineEl, rubberEl, verticesGroup);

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

        const dist = (a, b) => Math.hypot(a.x - b.x, a.y - b.y);

        const notifyCount = () => {
            dotNetRef.invokeMethodAsync('OnDraftPointCountChanged', points.length).catch(() => {});
        };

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

            if (points.length >= 3) {
                pathEl.setAttribute('points', ptsStr);
            } else {
                pathEl.setAttribute('points', '');
            }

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

            // Show clickable vertex handles in click-by-click mode (or start marker during freehand)
            verticesGroup.replaceChildren();
            const showAll = !isDraggingFreehand && points.length <= 40;
            const countToShow = showAll ? points.length : 1;
            for (let i = 0; i < countToShow; i++) {
                const p = points[i];
                const isFirst = i === 0;
                const nearFirst = isFirst && points.length >= 3 && cursor && dist(cursor, p) <= closeSnapDist;
                const circle = document.createElementNS(SVG_NS, 'circle');
                circle.setAttribute('cx', p.x.toFixed(1));
                circle.setAttribute('cy', p.y.toFixed(1));
                circle.setAttribute('r', (nearFirst ? ptRadius * 1.7 : isFirst ? ptRadius * 1.25 : ptRadius).toFixed(2));
                circle.setAttribute('class', isFirst ? 'draft-vertex draft-vertex-start' : 'draft-vertex');
                verticesGroup.appendChild(circle);
            }
        };

        const simplifyPolygon = (pts, eps) => {
            if (pts.length <= 4) return pts;

            const perpDist = (p, a, b) => {
                const dx = b.x - a.x;
                const dy = b.y - a.y;
                if (dx === 0 && dy === 0) return dist(p, a);
                const t = ((p.x - a.x) * dx + (p.y - a.y) * dy) / (dx * dx + dy * dy);
                const projX = a.x + t * dx;
                const projY = a.y + t * dy;
                return Math.hypot(p.x - projX, p.y - projY);
            };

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

            // Close loop for simplification, then drop duplicated closing vertex
            const closed = pts.concat([pts[0]]);
            const reduced = rdp(closed, eps);
            if (reduced.length > 3) {
                reduced.pop();
            }
            return reduced.length >= 3 ? reduced : pts;
        };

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
                // Ignore pointer capture errors
            }
        };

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
                    // Transition into freehand trace from the initial press point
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

        const onPointerUp = (e) => {
            if (!pointerDown || e.pointerId !== activePointerId) return;
            pointerDown = false;
            try {
                svgElement.releasePointerCapture(e.pointerId);
            } catch {
                // Ignore
            }

            const pt = toImagePoint(e) || downPoint;
            downPoint = null;
            activePointerId = null;

            const zoom = getZoomScale();
            const closeSnapDist = baseCloseSnapDist / zoom;

            if (isDraggingFreehand) {
                isDraggingFreehand = false;
                if (points.length >= 5 && dragTravel >= closeSnapDist * 1.5) {
                    finish(true);
                    return;
                }
                // Short accidental drag: keep points editable
                notifyCount();
                render();
                return;
            }

            if (!pt) return;

            // Click-by-click polygon mode: clicking near start point closes the contour
            if (points.length >= 3 && dist(pt, points[0]) <= closeSnapDist) {
                finish(false);
                return;
            }

            points.push(pt);
            notifyCount();
            render();
        };

        const onDoubleClick = (e) => {
            e.preventDefault();
            if (points.length >= 3) {
                finish(false);
            }
        };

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
            undoPoint() {
                if (points.length === 0) return;
                points.pop();
                notifyCount();
                render();
            },
            finish() {
                return finish(false);
            },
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
