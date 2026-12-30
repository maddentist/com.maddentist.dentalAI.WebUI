/**
 * @file yoloInterop.js
 * Client-side YOLO11-seg ONNX Runtime Web inference engine & radiograph canvas loader.
 *
 * Responsibilities:
 *  1. Lazily loads ONNX Runtime Web (`ort.webgpu.min.js`) after initial page render so page boot is never blocked.
 *  2. Caches named ONNX InferenceSessions (`"fdi"` and `"disease"`), preferring WebGPU with automatic WASM fallback.
 *  3. Draws user-selected radiographs onto an HTML `<canvas>` at full natural resolution and computes SHA-256 hashes.
 *  4. Runs Ultralytics-compatible preprocessing (letterbox padding with RGB 114), CHW tensor inference,
 *     Non-Maximum Suppression (class-agnostic for FDI teeth, class-aware for pathologies), prototype mask
 *     decoding, and Moore-neighbor outer contour tracing into native image-space polygons.
 */

/** CDN script URL for ONNX Runtime Web with WebGPU + WASM execution providers. */
const ORT_SCRIPT_URL = 'https://cdn.jsdelivr.net/npm/onnxruntime-web/dist/ort.webgpu.min.js';

/** Map of model key (`"fdi"`, `"disease"`) -> initialized `ort.InferenceSession`. */
const sessions = {};

/** Shared in-flight promise preventing duplicate `<script>` injections if loadModel is called concurrently. */
let ortLoadPromise = null;

/**
 * Ensures the global `window.ort` runtime is loaded, dynamically injecting the CDN script on first use.
 * @returns {Promise<void>}
 */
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
     * Fetches a static UTF-8 text asset (such as synced model metadata or evaluation report JSON)
     * from the app's `wwwroot` origin, returning `null` cleanly if the optional file is not present.
     * Works identically in both Blazor WebAssembly and MAUI/WinUI BlazorWebView hosts.
     *
     * @param {string} url Relative URL of the static asset (e.g., `"models/fdi_eval_report.json"`).
     * @returns {Promise<string|null>}
     */
    async fetchTextOrNull(url) {
        try {
            const response = await fetch(url, { cache: 'no-cache' });
            if (!response.ok) return null;
            return await response.text();
        } catch {
            return null;
        }
    },

    /**
     * Loads and caches a named ONNX Runtime Web session (e.g. `"fdi"` or `"disease"`).
     * Automatically selects WebGPU when `navigator.gpu` is available, falling back seamlessly to WASM.
     * @param {string} modelKey Cache identifier (`"fdi"` or `"disease"`).
     * @param {string} modelUrl Relative URL to the `.onnx` model asset.
     * @returns {Promise<boolean>}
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

    /**
     * Reads the selected file from an HTML `<input type="file">`, computes its SHA-256 content hash,
     * caches the File reference for IndexedDB study persistence, and draws it onto the target canvas
     * at full natural resolution.
     * @param {HTMLInputElement} inputFileElement Source file input element.
     * @param {HTMLCanvasElement} canvasElement Target radiograph display canvas.
     * @returns {Promise<{width: number, height: number, contentHash: string|null, fileName: string|null}|null>}
     */
    async drawFileToCanvas(inputFileElement, canvasElement) {
        const file = inputFileElement.files?.[0];
        if (!file) return null;

        // Compute SHA-256 digest matching C#'s SHA256.HashData() so studies share identical keys across pickers.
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
            // Best-effort content hash (e.g., if running in a non-secure context without crypto.subtle).
        }

        // Retain a lightweight reference so appInterop.saveAnnotationRecord can cache the Blob on first edit.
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

    /**
     * Decodes raw image bytes passed from C# (folder browser, WinUI native picker, or pending study reopen)
     * and draws the radiograph onto the target canvas at full natural resolution.
     * @param {HTMLCanvasElement} canvasElement Target radiograph display canvas.
     * @param {Uint8Array} bytes Raw encoded image bytes.
     * @param {string} mimeType MIME type (e.g., `"image/png"`).
     * @returns {Promise<{width: number, height: number}|null>}
     */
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
     * Runs a cached YOLO11-seg ONNX model against the radiograph currently drawn on `canvasElement`.
     * Performs Ultralytics letterbox preprocessing, tensor execution, NMS filtering, prototype mask
     * linear combination + sigmoid thresholding, and outer polygon contour tracing.
     *
     * @param {string} modelKey Cached model key (`"fdi"` or `"disease"`).
     * @param {HTMLCanvasElement} canvasElement Source canvas containing the panoramic radiograph.
     * @param {number} inputSize Fixed square ONNX input dimension (`640` for FDI, `1024` for disease).
     * @param {number} numClasses Number of classes in the model output head (`32` for FDI, `4` for disease).
     * @param {number} confThreshold Fallback minimum class probability threshold.
     * @param {number} iouThreshold IoU threshold for Non-Maximum Suppression.
     * @param {number} maskThreshold Sigmoid probability cutoff for binarizing segmentation masks.
     * @param {Array<number>|null} [perClassConfThresholds=null] Optional per-class confidence cutoffs
     *   indexed `0..numClasses-1` (e.g., optimal F1 cutoffs loaded from `disease_eval_report.json`).
     * @returns {Promise<Array<{classId: number, score: number, x1: number, y1: number, x2: number, y2: number, polygon: Array<{x: number, y: number}>}>>}
     */
    async detectAndSegmentFromCanvas(
        modelKey,
        canvasElement,
        inputSize = 416,
        numClasses = 4,
        confThreshold = 0.25,
        iouThreshold = 0.45,
        maskThreshold = 0.5,
        perClassConfThresholds = null
    ) {
        const session = sessions[modelKey];
        if (!session) {
            throw new Error(`Model '${modelKey}' is not loaded. Call loadModel('${modelKey}', url) first.`);
        }

        const origW = canvasElement.width;
        const origH = canvasElement.height;
        if (origW === 0 || origH === 0) return [];

        // Step 1: Letterbox-resize preserving aspect ratio with Ultralytics gray pad value (114, 114, 114).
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

        // Step 2: Convert interleaved RGBA pixels into planar CHW float32 tensor [1, 3, H, W] normalized to [0, 1].
        const { data: rgba } = octx.getImageData(0, 0, inputSize, inputSize);
        const area = inputSize * inputSize;
        const chw = new Float32Array(3 * area);
        for (let i = 0; i < area; i++) {
            const p = i * 4;
            chw[i] = rgba[p] / 255.0;
            chw[i + area] = rgba[p + 1] / 255.0;
            chw[i + 2 * area] = rgba[p + 2] / 255.0;
        }

        // Step 3: Execute ONNX inference -> output0 [1, 4+C+32, numAnchors], output1 [1, 32, maskH, maskW].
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

            // Step 4: Decode candidate boxes, class scores (honoring per-class cutoffs when supplied),
            // mask-space bounds, and 32 mask coefficients.
            // Class-agnostic ("fdi") keeps at most one winning tooth class per anchor;
            // class-aware ("disease") evaluates each pathology class against its own threshold so
            // a low-scoring high-threshold class (e.g. Impacted < 0.61) never masks a qualifying
            // co-occurring class (e.g. Caries >= 0.16) on the same anchor.
            const classAgnostic = modelKey === 'fdi';
            const classThresholds = new Float32Array(numClasses);
            for (let c = 0; c < numClasses; c++) {
                const custom = Array.isArray(perClassConfThresholds) && c < perClassConfThresholds.length
                    ? Number(perClassConfThresholds[c])
                    : NaN;
                classThresholds[c] = Number.isFinite(custom) ? custom : confThreshold;
            }

            const raw = [];
            for (let i = 0; i < numAnchors; i++) {
                let matchedClasses = null;

                if (classAgnostic) {
                    let bestClass = -1;
                    let bestScore = -1;
                    for (let c = 0; c < numClasses; c++) {
                        const score = outData[(4 + c) * numAnchors + i];
                        if (score >= classThresholds[c] && score > bestScore) {
                            bestScore = score;
                            bestClass = c;
                        }
                    }
                    if (bestClass < 0) continue;
                    matchedClasses = [{ classId: bestClass, score: bestScore }];
                } else {
                    for (let c = 0; c < numClasses; c++) {
                        const score = outData[(4 + c) * numAnchors + i];
                        if (score >= classThresholds[c]) {
                            if (!matchedClasses) matchedClasses = [];
                            matchedClasses.push({ classId: c, score });
                        }
                    }
                    if (!matchedClasses) continue;
                }

                const cx = outData[0 * numAnchors + i];
                const cy = outData[1 * numAnchors + i];
                const bw = outData[2 * numAnchors + i];
                const bh = outData[3 * numAnchors + i];

                // Un-pad and un-scale box coordinates back into native radiograph pixels.
                const x1 = Math.max(0, Math.min(origW, (cx - bw / 2 - padX) / scale));
                const y1 = Math.max(0, Math.min(origH, (cy - bh / 2 - padY) / scale));
                const x2 = Math.max(0, Math.min(origW, (cx + bw / 2 - padX) / scale));
                const y2 = Math.max(0, Math.min(origH, (cy + bh / 2 - padY) / scale));
                if (x2 <= x1 || y2 <= y1) continue;

                const coeffs = new Float32Array(numMasks);
                for (let m = 0; m < numMasks; m++) {
                    coeffs[m] = outData[(4 + numClasses + m) * numAnchors + i];
                }

                // Precompute integer crop bounds inside prototype mask resolution once per anchor.
                const mx1 = Math.max(0, Math.floor((cx - bw / 2) * (maskW / inputSize)));
                const my1 = Math.max(0, Math.floor((cy - bh / 2) * (maskH / inputSize)));
                const mx2 = Math.min(maskW - 1, Math.ceil((cx + bw / 2) * (maskW / inputSize)));
                const my2 = Math.min(maskH - 1, Math.ceil((cy + bh / 2) * (maskH / inputSize)));

                for (const match of matchedClasses) {
                    raw.push({
                        classId: match.classId,
                        score: match.score,
                        x1, y1, x2, y2,
                        mx1, my1, mx2, my2,
                        coeffs
                    });
                }
            }

            // Step 5: Non-Maximum Suppression.
            // Class-agnostic for "fdi" (one physical tooth can only have one FDI number);
            // class-aware for "disease" (one tooth may have both Caries and Periapical Lesion).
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

            // Step 6: Reconstruct each kept detection's binary mask within its cropped box and trace its contour.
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

                // Linear combination of 32 mask prototypes followed by sigmoid binarization.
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

                // Trace ordered boundary pixels and project from mask space -> letterbox space -> native image space.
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
            // Explicitly dispose ONNX tensors to prevent WebGPU / WASM heap growth across repeated runs.
            tensor.dispose?.();
            output0?.dispose?.();
            output1?.dispose?.();
        }
    }
};

/**
 * Computes axis-aligned bounding-box Intersection-over-Union (IoU) in `[0..1]`.
 * @param {{x1: number, y1: number, x2: number, y2: number}} a
 * @param {{x1: number, y1: number, x2: number, y2: number}} b
 * @returns {number}
 */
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

/**
 * Traces the outer boundary of a binary segmentation mask using 8-connected Moore-neighbor
 * contour following, then subsamples every second point to keep SVG polygon counts compact.
 * @param {Uint8Array} mask Flattened row-major binary mask (`1` = foreground, `0` = background).
 * @param {number} w Mask crop width in pixels.
 * @param {number} h Mask crop height in pixels.
 * @returns {Array<{x: number, y: number}>}
 */
function traceContour(mask, w, h) {
    const isOn = (x, y) => x >= 0 && y >= 0 && x < w && y < h && mask[y * w + x] === 1;

    // Step 1: Locate the top-leftmost foreground pixel as the starting boundary vertex.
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

    // Clockwise 8-neighbor direction offsets (E, SE, S, SW, W, NW, N, NE).
    const dx = [1, 1, 0, -1, -1, -1, 0, 1];
    const dy = [0, 1, 1, 1, 0, -1, -1, -1];

    // Step 2: Walk clockwise around the mask perimeter until returning to (startX, startY).
    const contour = [];
    let cx = startX, cy = startY;
    let dir = 0;
    const maxSteps = w * h * 2;

    for (let step = 0; step < maxSteps; step++) {
        contour.push({ x: cx, y: cy });
        let found = false;
        // Backtrack 3 directions counterclockwise from previous heading to hug the outer edge.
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

    // Step 3: Thin points by 2x to keep rendered SVG polygons lightweight without losing tooth shape.
    return contour.filter((_, i) => i % 2 === 0);
}
