const ORT_SCRIPT_URL = 'https://cdn.jsdelivr.net/npm/onnxruntime-web/dist/ort.webgpu.min.js';
const sessions = {};
let ortLoadPromise = null;

function ensureOrtLoaded() {
    if (window.ort) return Promise.resolve();
    if (ortLoadPromise) return ortLoadPromise;

    ortLoadPromise = new Promise((resolve, reject) => {
        const script = document.createElement('script');
        script.src = ORT_SCRIPT_URL;
        script.async = true;
        script.onload = () => resolve();
        script.onerror = () => {
            ortLoadPromise = null;
            reject(new Error(`Failed to load ONNX Runtime Web from ${ORT_SCRIPT_URL}`));
        };
        document.head.appendChild(script);
    });

    return ortLoadPromise;
}

window.yoloInterop = {
    /**
     * Loads and caches a named ONNX Runtime Web session (e.g. "fdi" or "disease").
     */
    async loadModel(modelKey, modelUrl) {
        if (sessions[modelKey]) return true;

        await ensureOrtLoaded();

        const providers = navigator.gpu ? ['webgpu', 'wasm'] : ['wasm'];
        sessions[modelKey] = await ort.InferenceSession.create(modelUrl, {
            executionProviders: providers,
            graphOptimizationLevel: 'all'
        });
        console.log(`ONNX model '${modelKey}' ready. Providers:`, providers);
        return true;
    },

    async drawFileToCanvas(inputFileElement, canvasElement) {
        const file = inputFileElement.files?.[0];
        if (!file) return null;

        let contentHash = null;
        try {
            const buffer = await file.arrayBuffer();
            if (crypto?.subtle) {
                const digest = await crypto.subtle.digest('SHA-256', buffer);
                contentHash = Array.from(new Uint8Array(digest))
                    .map(b => b.toString(16).padStart(2, '0'))
                    .join('');
            }
        } catch {
            // Best-effort content hash
        }

        window.__dentalAiLastImage = {
            blob: file,
            contentType: file.type || 'image/png',
            fileName: file.name || null
        };

        const bitmap = await createImageBitmap(file);
        const width = bitmap.width;
        const height = bitmap.height;

        canvasElement.width = width;
        canvasElement.height = height;

        const ctx = canvasElement.getContext('2d');
        ctx.drawImage(bitmap, 0, 0);
        bitmap.close();
        return { width, height, contentHash, fileName: file.name || null };
    },

    async drawBytesToCanvas(canvasElement, bytes, mimeType) {
        if (!bytes || bytes.length === 0) return null;

        const blob = new Blob([bytes], { type: mimeType || 'image/png' });
        window.__dentalAiLastImage = {
            blob,
            contentType: mimeType || 'image/png',
            fileName: null
        };
        const bitmap = await createImageBitmap(blob);
        const width = bitmap.width;
        const height = bitmap.height;

        canvasElement.width = width;
        canvasElement.height = height;

        const ctx = canvasElement.getContext('2d');
        ctx.drawImage(bitmap, 0, 0);
        bitmap.close();
        return { width, height };
    },

    /**
     * Runs a specific cached YOLO11-seg model against an HTMLCanvasElement.
     * Returns [{ classId, score, x1, y1, x2, y2, polygon: [{ x, y }, ...] }]
     */
    async detectAndSegmentFromCanvas(
        modelKey,
        canvasElement,
        inputSize = 416,
        numClasses = 4,
        confThreshold = 0.25,
        iouThreshold = 0.45,
        maskThreshold = 0.5
    ) {
        const session = sessions[modelKey];
        if (!session) {
            throw new Error(`Model '${modelKey}' is not loaded. Call loadModel('${modelKey}', url) first.`);
        }

        const origW = canvasElement.width;
        const origH = canvasElement.height;
        if (origW === 0 || origH === 0) return [];

        // 1. Letterbox-resize to inputSize x inputSize (matching Ultralytics pad value 114)
        const scale = Math.min(inputSize / origW, inputSize / origH);
        const newW = Math.round(origW * scale);
        const newH = Math.round(origH * scale);
        const padX = Math.floor((inputSize - newW) / 2);
        const padY = Math.floor((inputSize - newH) / 2);

        const offscreen = document.createElement('canvas');
        offscreen.width = inputSize;
        offscreen.height = inputSize;
        const octx = offscreen.getContext('2d');
        octx.fillStyle = 'rgb(114, 114, 114)';
        octx.fillRect(0, 0, inputSize, inputSize);
        octx.drawImage(canvasElement, padX, padY, newW, newH);

        // 2. Build CHW float32 tensor [1, 3, inputSize, inputSize] normalized to [0, 1]
        const { data: rgba } = octx.getImageData(0, 0, inputSize, inputSize);
        const area = inputSize * inputSize;
        const chw = new Float32Array(3 * area);
        for (let i = 0; i < area; i++) {
            const p = i * 4;
            chw[i] = rgba[p] / 255.0;
            chw[i + area] = rgba[p + 1] / 255.0;
            chw[i + 2 * area] = rgba[p + 2] / 255.0;
        }

        // 3. Run ONNX inference -> output0 (boxes+cls+32 mask coeffs), output1 (32 prototypes)
        const inputName = session.inputNames[0];
        const tensor = new ort.Tensor('float32', chw, [1, 3, inputSize, inputSize]);
        let output0 = null;
        let output1 = null;

        try {
            const results = await session.run({ [inputName]: tensor });

            output0 = results[session.outputNames[0]];
            output1 = results[session.outputNames[1]];

            const outData = output0.data;
            const numAnchors = output0.dims[2];
            const protoData = output1.data;
            const numMasks = output1.dims[1];
            const maskH = output1.dims[2];
            const maskW = output1.dims[3];
            const maskArea = maskH * maskW;

            // 4. Decode boxes + mask coefficients
            const raw = [];
            for (let i = 0; i < numAnchors; i++) {
                let bestClass = -1;
                let bestScore = confThreshold;

                for (let c = 0; c < numClasses; c++) {
                    const score = outData[(4 + c) * numAnchors + i];
                    if (score > bestScore) {
                        bestScore = score;
                        bestClass = c;
                    }
                }
                if (bestClass < 0) continue;

                const cx = outData[0 * numAnchors + i];
                const cy = outData[1 * numAnchors + i];
                const bw = outData[2 * numAnchors + i];
                const bh = outData[3 * numAnchors + i];

                const x1 = Math.max(0, Math.min(origW, (cx - bw / 2 - padX) / scale));
                const y1 = Math.max(0, Math.min(origH, (cy - bh / 2 - padY) / scale));
                const x2 = Math.max(0, Math.min(origW, (cx + bw / 2 - padX) / scale));
                const y2 = Math.max(0, Math.min(origH, (cy + bh / 2 - padY) / scale));
                if (x2 <= x1 || y2 <= y1) continue;

                const coeffs = new Float32Array(numMasks);
                for (let m = 0; m < numMasks; m++) {
                    coeffs[m] = outData[(4 + numClasses + m) * numAnchors + i];
                }

                raw.push({
                    classId: bestClass,
                    score: bestScore,
                    x1, y1, x2, y2,
                    mx1: Math.max(0, Math.floor((cx - bw / 2) * (maskW / inputSize))),
                    my1: Math.max(0, Math.floor((cy - bh / 2) * (maskH / inputSize))),
                    mx2: Math.min(maskW - 1, Math.ceil((cx + bw / 2) * (maskW / inputSize))),
                    my2: Math.min(maskH - 1, Math.ceil((cy + bh / 2) * (maskH / inputSize))),
                    coeffs
                });
            }

            // 5. NMS: class-agnostic for "fdi" (one physical tooth = one box), class-aware for "disease"
            const classAgnostic = modelKey === 'fdi';
            raw.sort((a, b) => b.score - a.score);
            const kept = [];
            for (const d of raw) {
                const overlaps = kept.some(k =>
                    (classAgnostic || k.classId === d.classId) && computeIoU(k, d) > iouThreshold
                );
                if (!overlaps) {
                    kept.push(d);
                }
            }

            // 6. Decode prototype masks -> ordered outer polygon contours
            const scaleX = inputSize / maskW;
            const scaleY = inputSize / maskH;

            return kept.map(d => {
                const w = d.mx2 - d.mx1 + 1;
                const h = d.my2 - d.my1 + 1;
                if (w <= 0 || h <= 0) {
                    return {
                        classId: d.classId,
                        score: d.score,
                        x1: d.x1,
                        y1: d.y1,
                        x2: d.x2,
                        y2: d.y2,
                        polygon: []
                    };
                }

                const mask = new Uint8Array(w * h);

                for (let my = d.my1; my <= d.my2; my++) {
                    for (let mx = d.mx1; mx <= d.mx2; mx++) {
                        let sum = 0;
                        const idx = my * maskW + mx;
                        for (let m = 0; m < numMasks; m++) {
                            sum += d.coeffs[m] * protoData[m * maskArea + idx];
                        }
                        const prob = 1 / (1 + Math.exp(-sum));
                        if (prob > maskThreshold) {
                            mask[(my - d.my1) * w + (mx - d.mx1)] = 1;
                        }
                    }
                }

                const localContour = traceContour(mask, w, h);
                const polygon = localContour.map(pt => {
                    const ix = (d.mx1 + pt.x) * scaleX;
                    const iy = (d.my1 + pt.y) * scaleY;
                    return {
                        x: Math.max(0, Math.min(origW, (ix - padX) / scale)),
                        y: Math.max(0, Math.min(origH, (iy - padY) / scale))
                    };
                });

                return {
                    classId: d.classId,
                    score: d.score,
                    x1: d.x1,
                    y1: d.y1,
                    x2: d.x2,
                    y2: d.y2,
                    polygon
                };
            });
        } finally {
            tensor.dispose?.();
            output0?.dispose?.();
            output1?.dispose?.();
        }
    }
};

function computeIoU(a, b) {
    const ix1 = Math.max(a.x1, b.x1);
    const iy1 = Math.max(a.y1, b.y1);
    const ix2 = Math.min(a.x2, b.x2);
    const iy2 = Math.min(a.y2, b.y2);

    const inter = Math.max(0, ix2 - ix1) * Math.max(0, iy2 - iy1);
    const areaA = (a.x2 - a.x1) * (a.y2 - a.y1);
    const areaB = (b.x2 - b.x1) * (b.y2 - b.y1);
    const union = areaA + areaB - inter;
    return union > 0 ? inter / union : 0;
}

function traceContour(mask, w, h) {
    const isOn = (x, y) => x >= 0 && y >= 0 && x < w && y < h && mask[y * w + x] === 1;

    let startX = -1, startY = -1;
    outer:
    for (let y = 0; y < h; y++) {
        for (let x = 0; x < w; x++) {
            if (isOn(x, y)) {
                startX = x;
                startY = y;
                break outer;
            }
        }
    }
    if (startX < 0) return [];

    const dx = [1, 1, 0, -1, -1, -1, 0, 1];
    const dy = [0, 1, 1, 1, 0, -1, -1, -1];

    const contour = [];
    let cx = startX, cy = startY;
    let dir = 0;
    const maxSteps = w * h * 2;

    for (let step = 0; step < maxSteps; step++) {
        contour.push({ x: cx, y: cy });
        let found = false;
        const startDir = (dir + 5) % 8;
        for (let i = 0; i < 8; i++) {
            const nd = (startDir + i) % 8;
            const nx = cx + dx[nd];
            const ny = cy + dy[nd];
            if (isOn(nx, ny)) {
                cx = nx;
                cy = ny;
                dir = nd;
                found = true;
                break;
            }
        }
        if (!found || (cx === startX && cy === startY)) break;
    }

    return contour.filter((_, i) => i % 2 === 0);
}