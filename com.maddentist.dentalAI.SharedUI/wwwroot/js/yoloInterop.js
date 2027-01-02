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

/** Local vendored base directory for ONNX Runtime Web (kept up to date at build time by sync-offline-assets.ps1). */
const ORT_LOCAL_BASE_PATH = '_content/com.maddentist.dentalAI.SharedUI/lib/onnxruntime-web/';

/**
 * Reads the static square spatial input size (`H === W`) from an ONNX Runtime Web session's
 * input metadata (`[1, 3, H, W]`), falling back to `fallbackInputSize` for dynamic shapes
 * or runtimes that omit tensor dimensions.
 *
 * @param {object} session Loaded ONNX Runtime Web InferenceSession.
 * @param {number} fallbackInputSize Default square dimension passed by the caller.
 * @returns {number} Effective square input dimension to feed into the ONNX model.
 */
function resolveStaticSquareInputSize(session, fallbackInputSize) {
    try {
        const inputName = session?.inputNames?.[0];
        const metadata = session?.inputMetadata;
        // ORT Web exposes `inputMetadata` as a ValueMetadata[] array (index-aligned with `inputNames`),
        // not a name-keyed dictionary like C# Microsoft.ML.OnnxRuntime; support both forms defensively.
        const meta = Array.isArray(metadata)
            ? (metadata.find((m) => m?.name === inputName) ?? metadata[0])
            : (inputName ? metadata?.[inputName] : null);
        // ORT Web exposes tensor dimensions as `shape` (newer versions) or `dimensions` (older versions).
        const dims = meta?.shape ?? meta?.dimensions;
        if (Array.isArray(dims) && dims.length === 4) {
            const h = Number(dims[2]);
            const w = Number(dims[3]);
            if (Number.isInteger(h) && h >= 64 && h === w) {
                return h;
            }
        }
    } catch {
        // Ignore metadata inspection errors and fall back to caller-supplied dimension.
    }
    return fallbackInputSize;
}

/** Local vendored script URL for 100% offline ONNX Runtime Web execution (WebGPU + WASM). */
const ORT_LOCAL_SCRIPT_URL = `${ORT_LOCAL_BASE_PATH}ort.webgpu.min.js`;

/** Emergency CDN fallback used only if local vendored assets were explicitly skipped at build time. */
const ORT_CDN_FALLBACK_URL = 'https://cdn.jsdelivr.net/npm/onnxruntime-web/dist/ort.webgpu.min.js';

/** Map of model key (`"fdi"`, `"disease"`) -> initialized `ort.InferenceSession`. */
const sessions = {};

/** Shared in-flight promise preventing duplicate `<script>` injections if loadModel is called concurrently. */
let ortLoadPromise = null;

/**
 * Injects a `<script>` tag and resolves once loaded.
 * @param {string} src Script URL to inject.
 * @returns {Promise<void>}
 */
function injectScript(src) {
    return new Promise((resolve, reject) => {
        const script = document.createElement('script');
        script.src = src;
        script.async = true;
        script.onload = () => resolve();
        script.onerror = () => {
            script.remove();
            reject(new Error(`Failed to load script from ${src}`));
        };
        document.head.appendChild(script);
    });
}

/**
 * Ensures the global `window.ort` runtime is loaded from local vendored assets first (100% offline),
 * pinning `ort.env.wasm.wasmPaths` to the local RCL directory so companion `.mjs` / `.wasm` binaries
 * never reach out to external CDNs. Falls back to jsDelivr CDN only if local files are absent.
 * @returns {Promise<void>}
 */
function ensureOrtLoaded() {
    if (window.ort) return Promise.resolve();
    if (ortLoadPromise) return ortLoadPromise;

    ortLoadPromise = (async () => {
        try {
            await injectScript(ORT_LOCAL_SCRIPT_URL);
            // Point ONNX Runtime Web's dynamic WASM/glue loader strictly at the local vendored folder.
            // Pass explicit { mjs, wasm } URLs from manifest.json where mjsFile uses a `.js` extension
            // so Windows MAUI BlazorWebView always serves it as `text/javascript` (never octet-stream).
            if (window.ort && window.ort.env && window.ort.env.wasm) {
                const baseHref = new URL(ORT_LOCAL_BASE_PATH, document.baseURI).href;
                let configuredExplicit = false;
                try {
                    const manifestResp = await fetch(`${baseHref}manifest.json`, { cache: 'no-cache' });
                    if (manifestResp.ok) {
                        const manifest = await manifestResp.json();
                        if (manifest && manifest.mjsFile && manifest.wasmFile) {
                            window.ort.env.wasm.wasmPaths = {
                                mjs: new URL(manifest.mjsFile, baseHref).href,
                                wasm: new URL(manifest.wasmFile, baseHref).href
                            };
                            configuredExplicit = true;
                        }
                    }
                } catch {
                    // Fall back to base directory path if manifest.json cannot be read.
                }
                if (!configuredExplicit) {
                    window.ort.env.wasm.wasmPaths = baseHref;
                }
            }
        } catch (localErr) {
            console.warn(
                `[DentalAI] Local ONNX Runtime Web (${ORT_LOCAL_SCRIPT_URL}) unavailable; falling back to CDN.`,
                localErr
            );
            try {
                await injectScript(ORT_CDN_FALLBACK_URL);
            } catch (cdnErr) {
                ortLoadPromise = null;
                throw new Error(
                    `Failed to load ONNX Runtime Web locally (${ORT_LOCAL_SCRIPT_URL}) and from CDN (${ORT_CDN_FALLBACK_URL}).`
                );
            }
        }
    })();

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
     * Attempts to load an optional ONNX model (such as Tier 2 `disease_crop_cls.onnx`).
     * Returns `true` when present and loaded, or `false` cleanly if the asset is not synced yet.
     * @param {string} modelKey Cache identifier (e.g., `"disease_crop"`).
     * @param {string} modelUrl Relative URL to the optional `.onnx` model asset.
     * @returns {Promise<boolean>}
     */
    async tryLoadModel(modelKey, modelUrl) {
        if (sessions[modelKey]) return true;

        try {
            const response = await fetch(modelUrl, { cache: 'no-cache' });
            if (!response.ok) return false;
            const buffer = await response.arrayBuffer();
            if (!buffer || buffer.byteLength === 0) return false;

            await ensureOrtLoaded();
            const providers = navigator.gpu ? ['webgpu', 'wasm'] : ['wasm'];
            sessions[modelKey] = await ort.InferenceSession.create(new Uint8Array(buffer), {
                executionProviders: providers,
                graphOptimizationLevel: 'all'
            });
            console.log(`Optional ONNX model '${modelKey}' ready. Providers:`, providers);
            return true;
        } catch {
            return false;
        }
    },

    /**
     * Runs the Tier 2 native-resolution tooth-crop pathology classifier (`disease_crop_cls.onnx`)
     * over every detected tooth box on `canvasElement`.
     *
     * Preprocessing contract (matched identically to Python `extract_square_clahe_tooth_crop`):
     *   1. Expand native tooth box by +25% horizontal / +30% vertical margin, clamped to image bounds.
     *   2. Letterbox-resize onto a black `cropSize x cropSize` square preserving aspect ratio.
     *   3. Convert to 8-bit grayscale luminance and apply 8x8 tiled CLAHE (`clipLimit=2.0`).
     *   4. Normalize RGB channels with ImageNet mean/std into planar CHW float32 `[1, 3, cropSize, cropSize]`.
     *   5. Run ONNX session outputting post-sigmoid probabilities `[P(Impacted), P(Caries), P(Periapical), P(Deep Caries)]`.
     *
     * @param {string} modelKey Cached model key (`"disease_crop"`).
     * @param {HTMLCanvasElement} canvasElement Source canvas holding the full-resolution panoramic radiograph.
     * @param {Array<{fdi: string, x1: number, y1: number, x2: number, y2: number}>} toothBoxes Detected tooth boxes.
     * @param {number} [cropSize=224] Square classifier input resolution in pixels.
     * @param {number} [padX=0.25] Fractional horizontal padding around each tooth box.
     * @param {number} [padY=0.30] Fractional vertical padding around each tooth box.
     * @param {number} [claheClip=2.0] CLAHE contrast clip limit.
     * @param {boolean} [enableFlipTta=true] When true, runs 2x horizontal-flip Test-Time Augmentation
     *   (averaging probabilities of original and horizontally mirrored crops) to boost recall/precision
     *   on subtle interproximal caries and periapical lesions.
     * @param {boolean} [directionalApical=false] When true (Tier 2.5), expands vertically asymmetrically
     *   toward each tooth's root apex (`+padApical` top for upper Q1/Q2 teeth, `+padApical` bottom for
     *   lower Q3/Q4 teeth, and `+padOcclusal` on the crown side).
     * @param {number} [padApical=0.50] Fractional root-apex margin when `directionalApical=true`.
     * @param {number} [padOcclusal=0.15] Fractional occlusal/crown margin when `directionalApical=true`.
     * @param {Array<number>|null} [perClassThresholds=null] Optional per-class probability cutoffs
     *   used to render Grad-CAM lesion heatmaps ONLY for pathologies that exceed their active cutoff.
     * @returns {Promise<Array<{fdi: string, probabilities: number[], heatmaps: Array<{classId: number, x1: number, y1: number, x2: number, y2: number, dataUrl: string}>}>>}
     */
    async classifyToothCropsFromCanvas(
        modelKey,
        canvasElement,
        toothBoxes,
        cropSize = 224,
        padX = 0.25,
        padY = 0.30,
        claheClip = 2.0,
        enableFlipTta = true,
        directionalApical = false,
        padApical = 0.50,
        padOcclusal = 0.15,
        perClassThresholds = null
    ) {
        const session = sessions[modelKey];
        if (!session) {
            throw new Error(`Model '${modelKey}' is not loaded.`);
        }
        if (!Array.isArray(toothBoxes) || toothBoxes.length === 0) return [];

        const origW = canvasElement.width;
        const origH = canvasElement.height;
        if (origW === 0 || origH === 0) return [];

        // Auto-detect Tier 3 FDI-conditioning input (`fdi_pos`) and Grad-CAM output (`cams`)
        // so legacy Tier 2 / 2.5 ONNX models continue working with zero breaking changes.
        const imgInputName = session.inputNames[0];
        const fdiInputName = session.inputNames.length >= 2 ? session.inputNames[1] : null;
        const probsOutputName = session.outputNames[0];
        const camsOutputName = session.outputNames.length >= 2 ? session.outputNames[1] : null;

        // Reuse one offscreen canvas and typed buffers across all teeth to minimize GC pressure.
        const offscreen = document.createElement('canvas');
        offscreen.width = cropSize;
        offscreen.height = cropSize;
        const octx = offscreen.getContext('2d', { willReadFrequently: true });

        const area = cropSize * cropSize;
        const gray = new Uint8Array(area);
        const chw = new Float32Array(3 * area);
        const chwMirror = enableFlipTta ? new Float32Array(3 * area) : null;
        const meanR = 0.485, meanG = 0.456, meanB = 0.406;
        const stdR = 0.229, stdG = 0.224, stdB = 0.225;
        const predictions = [];

        for (const box of toothBoxes) {
            const bw = Math.max(1, box.x2 - box.x1);
            const bh = Math.max(1, box.y2 - box.y1);
            const mx = bw * padX;

            // Step 1: Compute clamped native-resolution padded crop coordinates.
            // Tier 2.5/3 directional mode puts +50% margin on the root-apex side (UP for Q1/Q2, DOWN for Q3/Q4).
            let myTop = bh * padY;
            let myBottom = bh * padY;
            if (directionalApical && typeof box.fdi === 'string' && box.fdi.length >= 1) {
                const isUpper = box.fdi[0] === '1' || box.fdi[0] === '2';
                myTop = bh * (isUpper ? padApical : padOcclusal);
                myBottom = bh * (isUpper ? padOcclusal : padApical);
            }

            const cx1 = Math.max(0, Math.min(origW - 1, Math.floor(box.x1 - mx)));
            const cy1 = Math.max(0, Math.min(origH - 1, Math.floor(box.y1 - myTop)));
            const cx2 = Math.max(cx1 + 1, Math.min(origW, Math.ceil(box.x2 + mx)));
            const cy2 = Math.max(cy1 + 1, Math.min(origH, Math.ceil(box.y2 + myBottom)));
            const cw = cx2 - cx1;
            const ch = cy2 - cy1;

            // Step 2: Aspect-preserving letterbox resize into black square canvas.
            const scale = cropSize / Math.max(cw, ch);
            const newW = Math.max(1, Math.min(cropSize, Math.round(cw * scale)));
            const newH = Math.max(1, Math.min(cropSize, Math.round(ch * scale)));
            const offsetX = Math.floor((cropSize - newW) / 2);
            const offsetY = Math.floor((cropSize - newH) / 2);

            octx.fillStyle = '#000000';
            octx.fillRect(0, 0, cropSize, cropSize);
            octx.drawImage(canvasElement, cx1, cy1, cw, ch, offsetX, offsetY, newW, newH);

            // Step 3: Extract 8-bit grayscale luminance and enhance with 8x8 CLAHE.
            const { data: rgba } = octx.getImageData(0, 0, cropSize, cropSize);
            for (let i = 0; i < area; i++) {
                const p = i * 4;
                gray[i] = Math.round(0.299 * rgba[p] + 0.587 * rgba[p + 1] + 0.114 * rgba[p + 2]);
            }
            const enhanced = applyClahe8x8(gray, cropSize, cropSize, claheClip, 8, 8);

            // Step 4: Normalize enhanced luminance into planar CHW float32 tensor (and mirrored copy if TTA enabled).
            if (chwMirror) {
                for (let y = 0; y < cropSize; y++) {
                    const row = y * cropSize;
                    for (let x = 0; x < cropSize; x++) {
                        const i = row + x;
                        const m = row + (cropSize - 1 - x);
                        const v = enhanced[i] / 255.0;
                        const nr = (v - meanR) / stdR;
                        const ng = (v - meanG) / stdG;
                        const nb = (v - meanB) / stdB;
                        chw[i] = nr;
                        chw[i + area] = ng;
                        chw[i + 2 * area] = nb;
                        chwMirror[m] = nr;
                        chwMirror[m + area] = ng;
                        chwMirror[m + 2 * area] = nb;
                    }
                }
            } else {
                for (let i = 0; i < area; i++) {
                    const v = enhanced[i] / 255.0;
                    chw[i] = (v - meanR) / stdR;
                    chw[i + area] = (v - meanG) / stdG;
                    chw[i + 2 * area] = (v - meanB) / stdB;
                }
            }

            // Step 5: Execute static [1, 3, H, W] (+ optional [1, 9] FDI position) inference with
            // optional 2x Flip TTA, averaging both probabilities AND spatially unflipped Grad-CAM maps.
            const tensorOrig = new ort.Tensor('float32', chw, [1, 3, cropSize, cropSize]);
            const tensorFdi = fdiInputName
                ? new ort.Tensor('float32', encodeFdiPositionFeatures(box.fdi), [1, 9])
                : null;
            let outputOrig = null;
            let camOrig = null;
            let tensorFlip = null;
            let outputFlip = null;
            let camFlip = null;

            try {
                const feedsOrig = { [imgInputName]: tensorOrig };
                if (fdiInputName && tensorFdi) feedsOrig[fdiInputName] = tensorFdi;

                const resultsOrig = await session.run(feedsOrig);
                outputOrig = resultsOrig[probsOutputName];
                camOrig = camsOutputName ? resultsOrig[camsOutputName] : null;
                const probs = Array.from(outputOrig.data);

                let camH = 0, camW = 0;
                let mergedCams = null;
                if (camOrig && camOrig.dims?.length === 4) {
                    camH = camOrig.dims[2];
                    camW = camOrig.dims[3];
                    mergedCams = Float32Array.from(camOrig.data);
                }

                if (chwMirror) {
                    tensorFlip = new ort.Tensor('float32', chwMirror, [1, 3, cropSize, cropSize]);
                    const feedsFlip = { [imgInputName]: tensorFlip };
                    // Flip-invariant FDI position features [is_upper, rank_1..8] are identical under mirroring!
                    if (fdiInputName && tensorFdi) feedsFlip[fdiInputName] = tensorFdi;

                    const resultsFlip = await session.run(feedsFlip);
                    outputFlip = resultsFlip[probsOutputName];
                    camFlip = camsOutputName ? resultsFlip[camsOutputName] : null;

                    const flipData = outputFlip.data;
                    const len = Math.min(probs.length, flipData.length);
                    for (let c = 0; c < len; c++) {
                        probs[c] = 0.5 * (probs[c] + flipData[c]);
                    }

                    // Average horizontally unflipped mirror CAM with original CAM for smoother lesion localization.
                    if (mergedCams && camFlip && camH > 0 && camW > 0) {
                        const flipCamData = camFlip.data;
                        const camArea = camH * camW;
                        const numClasses = camOrig.dims[1];
                        for (let c = 0; c < numClasses; c++) {
                            const cOff = c * camArea;
                            for (let y = 0; y < camH; y++) {
                                const rOff = cOff + y * camW;
                                for (let x = 0; x < camW; x++) {
                                    mergedCams[rOff + x] = 0.5 * (
                                        mergedCams[rOff + x] + flipCamData[rOff + (camW - 1 - x)]
                                    );
                                }
                            }
                        }
                    }
                }

                // Step 6: Render lightweight Grad-CAM PNG heatmaps ONLY for triggered pathologies on this tooth.
                const heatmaps = [];
                if (mergedCams && camH > 0 && camW > 0) {
                    const camArea = camH * camW;
                    for (let c = 0; c < probs.length; c++) {
                        const cutoff = Array.isArray(perClassThresholds) && c < perClassThresholds.length
                            ? Number(perClassThresholds[c])
                            : 0.25;
                        if (probs[c] < cutoff) continue;

                        const slice = mergedCams.subarray(c * camArea, (c + 1) * camArea);
                        const dataUrl = renderGradCamHeatmapDataUrl(
                            slice, camH, camW, cropSize, offsetX, offsetY, newW, newH
                        );
                        if (dataUrl) {
                            heatmaps.push({
                                classId: c,
                                x1: cx1,
                                y1: cy1,
                                x2: cx2,
                                y2: cy2,
                                dataUrl
                            });
                        }
                    }
                }

                predictions.push({
                    fdi: box.fdi,
                    probabilities: probs,
                    heatmaps
                });
            } finally {
                tensorOrig.dispose?.();
                tensorFdi?.dispose?.();
                outputOrig?.dispose?.();
                camOrig?.dispose?.();
                tensorFlip?.dispose?.();
                outputFlip?.dispose?.();
                camFlip?.dispose?.();
            }
        }

        return predictions;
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
     * @param {number} inputSize Fixed square ONNX input dimension (`1024` default for FDI & disease; read from eval report when present).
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

        // Adapt automatically to the static [1, 3, H, W] shape embedded in the ONNX model
        // so any square export (640, 800, 1024, 1280, ...) runs without code changes.
        const detectedSize = resolveStaticSquareInputSize(session, inputSize);
        if (detectedSize !== inputSize) {
            console.debug(`[yoloInterop] '${modelKey}' ONNX input shape is ${detectedSize}px (overriding caller fallback ${inputSize}px).`);
            inputSize = detectedSize;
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
 * Encodes a two-digit FDI code (e.g., `"46"`, `"18"`) into the 9-float flip-invariant
 * anatomical feature vector `[is_upper, rank_1, rank_2, ..., rank_8]` matching Python
 * `encode_fdi_position_features()`.
 *
 * @param {string} fdi Two-digit FDI tooth code.
 * @returns {Float32Array} Length-9 float32 vector.
 */
function encodeFdiPositionFeatures(fdi) {
    const vec = new Float32Array(9);
    if (typeof fdi !== 'string' || fdi.length < 2) return vec;
    const quadrant = parseInt(fdi[0], 10);
    const rank = parseInt(fdi[1], 10);
    if (quadrant >= 1 && quadrant <= 4 && rank >= 1 && rank <= 8) {
        vec[0] = (quadrant === 1 || quadrant === 2) ? 1.0 : 0.0;
        vec[rank] = 1.0;
    }
    return vec;
}

/**
 * Upsamples a low-resolution ReLU Grad-CAM grid (`camH x camW`, e.g., `9x9`) strictly over the
 * active (non-letterboxed) tooth crop region into a smooth semi-transparent RGBA thermal PNG
 * data URL aligned 1:1 with the tooth's native radiograph crop box `(cx1, cy1, cx2, cy2)`.
 *
 * @param {Float32Array} camGrid Flattened row-major `camH * camW` non-negative activation map.
 * @param {number} camH Activation grid height.
 * @param {number} camW Activation grid width.
 * @param {number} cropSize Letterboxed square crop size in pixels (e.g., `260`).
 * @param {number} offsetX Active crop horizontal offset inside the letterboxed square.
 * @param {number} offsetY Active crop vertical offset inside the letterboxed square.
 * @param {number} newW Active crop width inside the letterboxed square.
 * @param {number} newH Active crop height inside the letterboxed square.
 * @returns {string|null} Compact PNG data URL, or `null` if the activation map is empty.
 */
function renderGradCamHeatmapDataUrl(camGrid, camH, camW, cropSize, offsetX, offsetY, newW, newH) {
    const outW = 96;
    const outH = 96;
    const sampled = new Float32Array(outW * outH);
    let maxVal = 0;

    // Step 1: Bilinearly sample the CAM strictly within the active un-letterboxed crop region.
    for (let oy = 0; oy < outH; oy++) {
        const ly = offsetY + ((oy + 0.5) / outH) * newH;
        const gy = (ly / cropSize) * camH - 0.5;
        const y0 = Math.max(0, Math.min(camH - 1, Math.floor(gy)));
        const y1 = Math.max(0, Math.min(camH - 1, y0 + 1));
        const wy = Math.max(0, Math.min(1, gy - y0));

        for (let ox = 0; ox < outW; ox++) {
            const lx = offsetX + ((ox + 0.5) / outW) * newW;
            const gx = (lx / cropSize) * camW - 0.5;
            const x0 = Math.max(0, Math.min(camW - 1, Math.floor(gx)));
            const x1 = Math.max(0, Math.min(camW - 1, x0 + 1));
            const wx = Math.max(0, Math.min(1, gx - x0));

            const c00 = camGrid[y0 * camW + x0];
            const c10 = camGrid[y0 * camW + x1];
            const c01 = camGrid[y1 * camW + x0];
            const c11 = camGrid[y1 * camW + x1];
            const val = (c00 + (c10 - c00) * wx) * (1 - wy) + (c01 + (c11 - c01) * wx) * wy;
            sampled[oy * outW + ox] = val;
            if (val > maxVal) maxVal = val;
        }
    }

    if (maxVal <= 1e-6) return null;

    // Step 2: Paint a clean clinical thermal colormap (transparent <0.30 -> amber -> orange -> crimson)
    // capped at ~64% alpha so enamel, dentin, and periapical bone remain clearly visible underneath.
    const canvas = document.createElement('canvas');
    canvas.width = outW;
    canvas.height = outH;
    const ctx = canvas.getContext('2d');
    const imgData = ctx.createImageData(outW, outH);
    const data = imgData.data;
    const threshold = 0.30;

    for (let i = 0; i < sampled.length; i++) {
        const norm = sampled[i] / maxVal;
        const p = i * 4;
        if (norm <= threshold) {
            data[p + 3] = 0;
            continue;
        }

        const t = Math.min(1, (norm - threshold) / (1 - threshold));
        // Smooth thermal ramp: golden amber (255, 200, 30) -> bright orange (255, 110, 15) -> hot red (239, 35, 60)
        let r, g, b;
        if (t < 0.5) {
            const u = t * 2;
            r = 255;
            g = Math.round(200 - 90 * u);
            b = Math.round(30 - 15 * u);
        } else {
            const u = (t - 0.5) * 2;
            r = Math.round(255 - 16 * u);
            g = Math.round(110 - 75 * u);
            b = Math.round(15 + 45 * u);
        }
        const alpha = Math.round(164 * Math.pow(t, 1.15));

        data[p] = r;
        data[p + 1] = g;
        data[p + 2] = b;
        data[p + 3] = alpha;
    }

    ctx.putImageData(imgData, 0, 0);
    return canvas.toDataURL('image/png');
}

/**
 * Applies 2D tiled Contrast Limited Adaptive Histogram Equalization (CLAHE) with bilinear
 * interpolation across tile centers, matching OpenCV's `cv2.createCLAHE(clipLimit, (tilesX, tilesY))`.
 *
 * @param {Uint8Array} gray Flattened 8-bit grayscale pixel buffer (`width * height`).
 * @param {number} width Image width in pixels (e.g., `224`).
 * @param {number} height Image height in pixels (e.g., `224`).
 * @param {number} [clipLimit=2.0] Relative histogram clip multiplier.
 * @param {number} [tilesX=8] Number of horizontal histogram tiles.
 * @param {number} [tilesY=8] Number of vertical histogram tiles.
 * @returns {Uint8Array} Enhanced 8-bit grayscale pixel buffer of identical length.
 */
function applyClahe8x8(gray, width, height, clipLimit = 2.0, tilesX = 8, tilesY = 8) {
    const tileW = width / tilesX;
    const tileH = height / tilesY;
    const numTiles = tilesX * tilesY;
    // Precompute one 256-entry uint8 lookup table (CDF) per tile.
    const luts = new Array(numTiles);
    const hist = new Int32Array(256);

    for (let ty = 0; ty < tilesY; ty++) {
        const y0 = Math.floor(ty * tileH);
        const y1 = Math.min(height, Math.floor((ty + 1) * tileH));
        for (let tx = 0; tx < tilesX; tx++) {
            const x0 = Math.floor(tx * tileW);
            const x1 = Math.min(width, Math.floor((tx + 1) * tileW));

            hist.fill(0);
            let tileCount = 0;
            for (let y = y0; y < y1; y++) {
                const row = y * width;
                for (let x = x0; x < x1; x++) {
                    hist[gray[row + x]]++;
                    tileCount++;
                }
            }

            // Clip bins above threshold and redistribute excess uniformly across all 256 bins.
            const limit = Math.max(1, Math.floor((clipLimit * tileCount) / 256));
            let excess = 0;
            for (let b = 0; b < 256; b++) {
                if (hist[b] > limit) {
                    excess += hist[b] - limit;
                    hist[b] = limit;
                }
            }
            const baseAdd = Math.floor(excess / 256);
            const remainder = excess - baseAdd * 256;
            for (let b = 0; b < 256; b++) {
                hist[b] += baseAdd;
            }
            if (remainder > 0) {
                const step = Math.max(1, Math.floor(256 / remainder));
                let remLeft = remainder;
                for (let b = 0; b < 256 && remLeft > 0; b += step) {
                    hist[b]++;
                    remLeft--;
                }
            }

            // Build cumulative distribution lookup table scaled to [0, 255].
            const lut = new Uint8Array(256);
            const scale = tileCount > 0 ? 255.0 / tileCount : 0;
            let cdf = 0;
            for (let b = 0; b < 256; b++) {
                cdf += hist[b];
                lut[b] = Math.min(255, Math.round(cdf * scale));
            }
            luts[ty * tilesX + tx] = lut;
        }
    }

    // Bilinearly interpolate each pixel's mapped intensity across its 4 surrounding tile centers.
    const out = new Uint8Array(width * height);
    for (let y = 0; y < height; y++) {
        const fy = (y + 0.5) / tileH - 0.5;
        const ty0 = Math.max(0, Math.min(tilesY - 1, Math.floor(fy)));
        const ty1 = Math.max(0, Math.min(tilesY - 1, ty0 + 1));
        const wy = Math.max(0, Math.min(1, fy - ty0));
        const row = y * width;

        for (let x = 0; x < width; x++) {
            const fx = (x + 0.5) / tileW - 0.5;
            const tx0 = Math.max(0, Math.min(tilesX - 1, Math.floor(fx)));
            const tx1 = Math.max(0, Math.min(tilesX - 1, tx0 + 1));
            const wx = Math.max(0, Math.min(1, fx - tx0));

            const v = gray[row + x];
            const c00 = luts[ty0 * tilesX + tx0][v];
            const c10 = luts[ty0 * tilesX + tx1][v];
            const c01 = luts[ty1 * tilesX + tx0][v];
            const c11 = luts[ty1 * tilesX + tx1][v];

            const top = c00 + (c10 - c00) * wx;
            const bot = c01 + (c11 - c01) * wx;
            out[row + x] = Math.round(top + (bot - top) * wy);
        }
    }

    return out;
}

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
