/**
 * @file phiDeidInterop.js
 * 100% offline client-side panoramic radiograph PHI (Protected Health Information) scanner,
 * black-box redactor, margin cropper, and metadata-stripped PNG exporter.
 *
 * Uses vendored offline Tesseract.js (`_content/com.maddentist.dentalAI.SharedUI/lib/tesseract/`)
 * synced at build time by `sync-offline-assets.ps1` with EN + FR traineddata — zero external
 * network requests at runtime.
 */

/** Local vendored base directory for offline Tesseract.js runtime, WASM core, and EN+FR models. */
const TESSERACT_LOCAL_BASE_PATH = '_content/com.maddentist.dentalAI.SharedUI/lib/tesseract/';

/** Local vendored Tesseract.js entry script URL. */
const TESSERACT_LOCAL_SCRIPT_URL = `${TESSERACT_LOCAL_BASE_PATH}tesseract.min.js`;

/** Cached script-load promise preventing concurrent script tag injections. */
let tesseractScriptPromise = null;

/** Cached reusable Tesseract.js worker instance (loaded lazily on first scan). */
let tesseractWorkerPromise = null;

/** Minimum OCR confidence (0..100) required before passing a line to C# plausibility filtering. */
const MIN_OCR_CONFIDENCE = 58;

/** Maximum allowed height of a single OCR text line as a fraction of total radiograph height. */
const MAX_LINE_HEIGHT_FRACTION = 0.10;

/**
 * Dynamically injects the local vendored `tesseract.min.js` script once.
 * @returns {Promise<void>}
 */
function ensureTesseractScriptLoaded() {
    if (window.Tesseract) return Promise.resolve();
    if (tesseractScriptPromise) return tesseractScriptPromise;

    tesseractScriptPromise = new Promise((resolve, reject) => {
        const script = document.createElement('script');
        script.src = TESSERACT_LOCAL_SCRIPT_URL;
        script.async = true;
        script.onload = () => resolve();
        script.onerror = () => {
            script.remove();
            tesseractScriptPromise = null;
            reject(new Error(`Offline Tesseract.js script missing at ${TESSERACT_LOCAL_SCRIPT_URL}`));
        };
        document.head.appendChild(script);
    });

    return tesseractScriptPromise;
}

/**
 * Lazily initializes and caches an offline EN+FR Tesseract.js Web Worker strictly pinned to
 * DentalAI's local vendored assets (never reaches out to CDN).
 * @returns {Promise<any>} Initialized Tesseract worker.
 */
async function getOfflineTesseractWorker() {
    if (tesseractWorkerPromise) return tesseractWorkerPromise;

    tesseractWorkerPromise = (async () => {
        await ensureTesseractScriptLoaded();
        const baseHref = new URL(TESSERACT_LOCAL_BASE_PATH, document.baseURI).href;
        const worker = await window.Tesseract.createWorker('eng+fra', 1, {
            workerPath: new URL('worker.min.js', baseHref).href,
            corePath: new URL('tesseract-core-simd-lstm.wasm.js', baseHref).href,
            langPath: baseHref,
            gzip: true,
            cacheMethod: 'none'
        });
        // Use PSM 11 (Sparse Text) so Tesseract detects isolated corner/banner burn-ins without
        // forcing document-page text blocks onto smooth anatomical X-ray bone gradients.
        await worker.setParameters({
            tessedit_pageseg_mode: '11'
        });
        return worker;
    })().catch((err) => {
        tesseractWorkerPromise = null;
        throw err;
    });

    return tesseractWorkerPromise;
}

/**
 * Renders a cropped perimeter strip of `srcCanvas` onto an offscreen canvas while isolating ONLY
 * crisp, high-contrast digital burned-in ink (pure white text on dark border OR dark text on white
 * border). Smooth midtone X-ray bone/sinus/vertebra gradients are flattened to pure white so
 * Tesseract does not hallucinate noise on clean radiographs that have no burned-in text.
 *
 * @param {HTMLCanvasElement} srcCanvas Full-resolution source radiograph canvas.
 * @param {number} sx Source X origin.
 * @param {number} sy Source Y origin.
 * @param {number} sw Source width.
 * @param {number} sh Source height.
 * @returns {{ canvas: HTMLCanvasElement, scale: number, hasCrispInk: boolean }} Prepared OCR canvas, scale factor, and ink-presence flag.
 */
function prepareStripForOcr(srcCanvas, sx, sy, sw, sh) {
    // Clamp max strip dimension so OCR remains fast while keeping small burned-in fonts crisp.
    const maxDim = 1400;
    const minHeight = 180;
    let scale = 1.0;
    if (sh < minHeight) {
        scale = Math.min(2.0, minHeight / Math.max(1, sh));
    }
    if (sw * scale > maxDim) {
        scale = maxDim / Math.max(1, sw);
    }

    const outW = Math.max(1, Math.round(sw * scale));
    const outH = Math.max(1, Math.round(sh * scale));

    const off = document.createElement('canvas');
    off.width = outW;
    off.height = outH;
    const ctx = off.getContext('2d', { willReadFrequently: true });
    ctx.drawImage(srcCanvas, sx, sy, sw, sh, 0, 0, outW, outH);

    // Step 1: Compute grayscale luminance buffer and strip mean luminance.
    const imgData = ctx.getImageData(0, 0, outW, outH);
    const d = imgData.data;
    const pixelCount = outW * outH;
    const gray = new Uint8Array(pixelCount);
    let lumSum = 0;
    for (let p = 0, i = 0; p < pixelCount; p++, i += 4) {
        const g = (d[i] * 77 + d[i + 1] * 150 + d[i + 2] * 29) >> 8;
        gray[p] = g;
        lumSum += g;
    }
    const meanLum = lumSum / Math.max(1, pixelCount);
    const darkBackground = meanLum < 128;

    // Step 2: Detect razor-sharp digital text strokes vs. smooth anatomical X-ray gradients.
    // Burned-in fonts have extreme ink intensity (>= 205 on dark background, <= 50 on light background)
    // paired with sharp local step transitions (|g(x) - g(x-2)| >= 70) across 2 pixels.
    let crispEdgeCount = 0;
    let inkCount = 0;

    for (let y = 0; y < outH; y++) {
        const row = y * outW;
        for (let x = 0; x < outW; x++) {
            const p = row + x;
            const g = gray[p];

            // Compute a local 2-pixel horizontal/vertical step contrast to reject broad bone brightness.
            const gLeft = x >= 2 ? gray[p - 2] : g;
            const gRight = x + 2 < outW ? gray[p + 2] : g;
            const gUp = y >= 2 ? gray[p - 2 * outW] : g;
            const gDown = y + 2 < outH ? gray[p + 2 * outW] : g;
            const maxStep = Math.max(
                Math.abs(g - gLeft),
                Math.abs(g - gRight),
                Math.abs(g - gUp),
                Math.abs(g - gDown)
            );

            // Check a slightly wider 5-pixel neighborhood background contrast so solid bright bone
            // regions (which are bright everywhere nearby) are NOT mistaken for bright text strokes.
            const gFarL = x >= 5 ? gray[p - 5] : g;
            const gFarR = x + 5 < outW ? gray[p + 5] : g;
            const gFarU = y >= 5 ? gray[p - 5 * outW] : g;
            const gFarD = y + 5 < outH ? gray[p + 5 * outW] : g;
            const localSpan = Math.max(
                Math.abs(g - gFarL),
                Math.abs(g - gFarR),
                Math.abs(g - gFarU),
                Math.abs(g - gFarD)
            );

            let isInk = false;
            if (darkBackground) {
                // Bright burned-in white/light-gray text standing out crisply above a darker neighborhood.
                isInk = g >= 190 && localSpan >= 55;
            } else {
                // Dark burned-in text standing out crisply against a bright white banner.
                isInk = g <= 65 && localSpan >= 55;
            }

            if (isInk) {
                inkCount++;
                if (maxStep >= 65) {
                    crispEdgeCount++;
                }
            }

            // Render strictly black text (0) on pure white background (255) — eliminates grey bone fog!
            const outVal = isInk ? 0 : 255;
            const di = p * 4;
            d[di] = outVal;
            d[di + 1] = outVal;
            d[di + 2] = outVal;
            d[di + 3] = 255;
        }
    }

    ctx.putImageData(imgData, 0, 0);

    // Require enough sharp ink strokes to form at least a short word (and cap excessive noise > 30%).
    const inkFraction = inkCount / Math.max(1, pixelCount);
    const hasCrispInk = crispEdgeCount >= 28 && inkCount >= 40 && inkFraction <= 0.30;

    return { canvas: off, scale, hasCrispInk };
}

/**
 * Extracts readable text lines and bounding boxes from a Tesseract.js v5/v6/v7 recognition result
 * and maps coordinates back into full-resolution radiograph space.
 *
 * @param {any} result Tesseract.js recognize() response.
 * @param {number} offsetX Strip origin X in full radiograph pixels.
 * @param {number} offsetY Strip origin Y in full radiograph pixels.
 * @param {number} scale Scale factor applied to strip before OCR.
 * @param {number} fullW Full radiograph width.
 * @param {number} fullH Full radiograph height.
 * @returns {Array<{ x1: number, y1: number, x2: number, y2: number, text: string, confidence: number }>}
 */
function extractLinesFromResult(result, offsetX, offsetY, scale, fullW, fullH) {
    const out = [];
    const data = result && result.data ? result.data : null;
    if (!data) return out;

    // Tesseract.js v6/v7 may place lines directly in `data.lines` or nested under `data.blocks[].paragraphs[].lines[]`.
    const rawLines = [];
    if (Array.isArray(data.lines) && data.lines.length > 0) {
        rawLines.push(...data.lines);
    } else if (Array.isArray(data.blocks)) {
        for (const block of data.blocks) {
            if (!Array.isArray(block.paragraphs)) continue;
            for (const para of block.paragraphs) {
                if (Array.isArray(para.lines)) {
                    rawLines.push(...para.lines);
                }
            }
        }
    }

    for (const line of rawLines) {
        const text = (line && typeof line.text === 'string' ? line.text : '').replace(/\s+/g, ' ').trim();
        const conf = typeof line?.confidence === 'number' ? line.confidence : 0;
        const bbox = line?.bbox;
        if (!text || !bbox || conf < MIN_OCR_CONFIDENCE) continue;

        // Ignore single/two-character orientation markers (`R`, `L`) or punctuation-only noise.
        const alnum = text.replace(/[^A-Za-zÀ-ÖØ-öø-ÿ0-9]/g, '');
        if (alnum.length < 3) continue;

        const pad = 6;
        const x1 = Math.max(0, Math.floor(offsetX + bbox.x0 / scale) - pad);
        const y1 = Math.max(0, Math.floor(offsetY + bbox.y0 / scale) - pad);
        const x2 = Math.min(fullW, Math.ceil(offsetX + bbox.x1 / scale) + pad);
        const y2 = Math.min(fullH, Math.ceil(offsetY + bbox.y1 / scale) + pad);
        const bw = x2 - x1;
        const bh = y2 - y1;
        if (bw < 12 || bh < 8 || bh > fullH * MAX_LINE_HEIGHT_FRACTION) continue;

        out.push({ x1, y1, x2, y2, text, confidence: Math.round(conf * 10) / 10 });
    }

    return out;
}

/**
 * Computes Intersection-over-Union (IoU) between two axis-aligned pixel boxes for strip deduplication.
 * @param {{ x1: number, y1: number, x2: number, y2: number }} a
 * @param {{ x1: number, y1: number, x2: number, y2: number }} b
 * @returns {number}
 */
function boxIoU(a, b) {
    const ix1 = Math.max(a.x1, b.x1);
    const iy1 = Math.max(a.y1, b.y1);
    const ix2 = Math.min(a.x2, b.x2);
    const iy2 = Math.min(a.y2, b.y2);
    const iw = Math.max(0, ix2 - ix1);
    const ih = Math.max(0, iy2 - iy1);
    const inter = iw * ih;
    if (inter <= 0) return 0;
    const areaA = Math.max(1, (a.x2 - a.x1) * (a.y2 - a.y1));
    const areaB = Math.max(1, (b.x2 - b.x1) * (b.y2 - b.y1));
    return inter / (areaA + areaB - inter);
}

/**
 * Converts an ArrayBuffer to lowercase hexadecimal string.
 * @param {ArrayBuffer} buffer
 * @returns {string}
 */
function toLowerHex(buffer) {
    const bytes = new Uint8Array(buffer);
    let hex = '';
    for (let i = 0; i < bytes.length; i++) {
        hex += bytes[i].toString(16).padStart(2, '0');
    }
    return hex;
}

window.phiDeidInterop = {
    /**
     * Scans the outer perimeter strips (top 20%, bottom 20%, middle-left 16%, middle-right 16%)
     * of a panoramic radiograph canvas using vendored offline Tesseract.js (EN+FR) to detect
     * burned-in patient identification text and return native-pixel bounding boxes.
     *
     * @param {HTMLCanvasElement} canvasElement Full-resolution radiograph canvas.
     * @returns {Promise<{ available: boolean, lines: Array<{ x1: number, y1: number, x2: number, y2: number, text: string, confidence: number }>, error: string|null }>}
     */
    async scanPerimeterText(canvasElement) {
        if (!canvasElement || canvasElement.width < 64 || canvasElement.height < 64) {
            return { available: true, lines: [], error: null };
        }

        try {
            const fullW = canvasElement.width;
            const fullH = canvasElement.height;
            const topH = Math.max(40, Math.round(fullH * 0.16));
            const botH = Math.max(40, Math.round(fullH * 0.16));
            const sideW = Math.max(36, Math.round(fullW * 0.10));
            const midY = topH;
            const midH = Math.max(0, fullH - topH - botH);

            // Define 4 tight perimeter bands avoiding the central dental arch & condyles.
            const strips = [
                { x: 0, y: 0, w: fullW, h: topH },
                { x: 0, y: fullH - botH, w: fullW, h: botH }
            ];
            if (midH >= 48) {
                strips.push({ x: 0, y: midY, w: sideW, h: midH });
                strips.push({ x: fullW - sideW, y: midY, w: sideW, h: midH });
            }

            // Prepare strips first; if NO strip contains crisp high-contrast digital ink, skip loading
            // Tesseract entirely (instant zero-false-positive fast path for clean training X-rays!).
            const candidateStrips = [];
            for (const strip of strips) {
                const prepared = prepareStripForOcr(canvasElement, strip.x, strip.y, strip.w, strip.h);
                if (prepared.hasCrispInk) {
                    candidateStrips.push({ strip, canvas: prepared.canvas, scale: prepared.scale });
                }
            }

            if (candidateStrips.length === 0) {
                return { available: true, lines: [], error: null };
            }

            const worker = await getOfflineTesseractWorker();
            const collected = [];
            for (const item of candidateStrips) {
                const result = await worker.recognize(item.canvas, {}, { blocks: true, text: true });
                const lines = extractLinesFromResult(result, item.strip.x, item.strip.y, item.scale, fullW, fullH);
                for (const ln of lines) {
                    // Deduplicate any overlapping detections keeping the higher-confidence entry.
                    const dupIdx = collected.findIndex((c) => boxIoU(c, ln) > 0.45);
                    if (dupIdx >= 0) {
                        if (ln.confidence > collected[dupIdx].confidence) {
                            collected[dupIdx] = ln;
                        }
                    } else {
                        collected.push(ln);
                    }
                }
            }

            return { available: true, lines: collected, error: null };
        } catch (err) {
            console.warn('[DentalAI] Offline PHI OCR scan unavailable:', err);
            return {
                available: false,
                lines: [],
                error: err instanceof Error ? err.message : String(err)
            };
        }
    },

    /**
     * Permanently applies de-identification (optional margin cropping + solid black `#000000`
     * redaction boxes) to `canvasElement` and re-encodes via PNG blob so all EXIF/XMP/PNG text
     * metadata is 100% stripped. Computes and returns the new dimensions and SHA-256 hash.
     *
     * @param {HTMLCanvasElement} canvasElement Active radiograph canvas.
     * @param {Array<{ x1: number, y1: number, x2: number, y2: number }>} redactBoxes Boxes to black out in pre-crop coordinates.
     * @param {{ left: number, top: number, right: number, bottom: number }|null} cropBounds Optional margin crop rectangle.
     * @returns {Promise<{ width: number, height: number, contentHash: string }>}
     */
    async applyDeidentificationToCanvas(canvasElement, redactBoxes, cropBounds) {
        if (!canvasElement || canvasElement.width === 0 || canvasElement.height === 0) {
            throw new Error('No radiograph canvas available to de-identify.');
        }

        const origW = canvasElement.width;
        const origH = canvasElement.height;
        const ctx = canvasElement.getContext('2d', { willReadFrequently: true });

        // Step 1: Paint opaque solid black over every selected redaction box (always in pre-crop coordinates).
        if (Array.isArray(redactBoxes) && redactBoxes.length > 0) {
            ctx.save();
            ctx.fillStyle = '#000000';
            for (const box of redactBoxes) {
                const x = Math.max(0, Math.floor(Math.min(box.x1, box.x2)));
                const y = Math.max(0, Math.floor(Math.min(box.y1, box.y2)));
                const w = Math.min(origW - x, Math.ceil(Math.abs(box.x2 - box.x1)));
                const h = Math.min(origH - y, Math.ceil(Math.abs(box.y2 - box.y1)));
                if (w > 0 && h > 0) {
                    ctx.fillRect(x, y, w, h);
                }
            }
            ctx.restore();
        }

        // Step 2: If Crop Margins mode was chosen, copy only the clean anatomical sub-rectangle onto the resized canvas.
        if (cropBounds &&
            typeof cropBounds.left === 'number' &&
            typeof cropBounds.top === 'number' &&
            typeof cropBounds.right === 'number' &&
            typeof cropBounds.bottom === 'number') {
            const left = Math.max(0, Math.min(origW - 1, Math.round(cropBounds.left)));
            const top = Math.max(0, Math.min(origH - 1, Math.round(cropBounds.top)));
            const right = Math.max(left + 1, Math.min(origW, Math.round(cropBounds.right)));
            const bottom = Math.max(top + 1, Math.min(origH, Math.round(cropBounds.bottom)));
            const cw = right - left;
            const ch = bottom - top;

            if (cw > 0 && ch > 0 && (cw !== origW || ch !== origH)) {
                const temp = document.createElement('canvas');
                temp.width = cw;
                temp.height = ch;
                const tctx = temp.getContext('2d');
                tctx.drawImage(canvasElement, left, top, cw, ch, 0, 0, cw, ch);

                canvasElement.width = cw;
                canvasElement.height = ch;
                const nextCtx = canvasElement.getContext('2d', { willReadFrequently: true });
                nextCtx.drawImage(temp, 0, 0);
            }
        }

        // Step 3: Re-encode as metadata-free PNG and compute its new SHA-256 content hash.
        const blob = await new Promise((resolve, reject) => {
            canvasElement.toBlob((b) => (b ? resolve(b) : reject(new Error('PNG re-encoding failed.'))), 'image/png');
        });
        const arrayBuf = await blob.arrayBuffer();
        const digest = await crypto.subtle.digest('SHA-256', arrayBuf);

        return {
            width: canvasElement.width,
            height: canvasElement.height,
            contentHash: toLowerHex(digest)
        };
    },

    /**
     * Exports the current radiograph canvas as a metadata-free PNG byte array (returned as Base64
     * for native WinUI `FileSavePicker` saving) or triggers a browser download on WebAssembly.
     *
     * @param {HTMLCanvasElement} canvasElement Source radiograph canvas.
     * @param {string} fileName Suggested anonymized filename (e.g., `opg_deidentified_a1b2c3d4.png`).
     * @param {boolean} triggerBrowserDownload When true, downloads directly in browser without returning bytes.
     * @returns {Promise<string|null>} Base64 PNG payload when `triggerBrowserDownload` is false; otherwise null.
     */
    async exportCleanPng(canvasElement, fileName, triggerBrowserDownload) {
        if (!canvasElement || canvasElement.width === 0 || canvasElement.height === 0) {
            return null;
        }

        const blob = await new Promise((resolve, reject) => {
            canvasElement.toBlob((b) => (b ? resolve(b) : reject(new Error('PNG export failed.'))), 'image/png');
        });

        if (triggerBrowserDownload) {
            const url = URL.createObjectURL(blob);
            try {
                const a = document.createElement('a');
                a.href = url;
                a.download = fileName || 'opg_deidentified.png';
                document.body.appendChild(a);
                a.click();
                a.remove();
            } finally {
                setTimeout(() => URL.revokeObjectURL(url), 1000);
            }
            return null;
        }

        const buf = await blob.arrayBuffer();
        const bytes = new Uint8Array(buf);
        let binary = '';
        const chunkSize = 0x8000;
        for (let i = 0; i < bytes.length; i += chunkSize) {
            binary += String.fromCharCode.apply(null, bytes.subarray(i, i + chunkSize));
        }
        return btoa(binary);
    },

    /**
     * Reads raw bytes from an HTML `<input type="file">` element's currently selected file (first 128 KB)
     * so C# can inspect PNG/JPEG metadata headers before de-identification.
     *
     * @param {HTMLInputElement} fileInputElement Hidden `<input type="file">` reference.
     * @returns {Promise<string|null>} Base64-encoded header slice (up to 128 KB) or null.
     */
    async readSelectedFileHeaderBase64(fileInputElement) {
        try {
            const file = fileInputElement?.files?.[0];
            if (!file) return null;
            const slice = file.slice(0, 131072);
            const buf = await slice.arrayBuffer();
            const bytes = new Uint8Array(buf);
            let binary = '';
            const chunkSize = 0x8000;
            for (let i = 0; i < bytes.length; i += chunkSize) {
                binary += String.fromCharCode.apply(null, bytes.subarray(i, i + chunkSize));
            }
            return btoa(binary);
        } catch {
            return null;
        }
    },

    /**
     * Returns the bounding client rectangle of a preview image/SVG element so Blazor pointer
     * handlers can convert viewport coordinates into native radiograph pixel coordinates accurately.
     *
     * @param {Element} el Preview container element reference.
     * @returns {{ left: number, top: number, width: number, height: number }|null}
     */
    getElementRect(el) {
        if (!el || typeof el.getBoundingClientRect !== 'function') return null;
        const r = el.getBoundingClientRect();
        return { left: r.left, top: r.top, width: r.width, height: r.height };
    }
};
