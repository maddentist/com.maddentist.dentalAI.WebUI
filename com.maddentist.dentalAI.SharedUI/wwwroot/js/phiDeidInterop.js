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
const MIN_OCR_CONFIDENCE = 45;

/**
 * Maximum allowed height of a single OCR text line as a fraction of total radiograph height
 * (high enough for large bold 75pt+ Photoshop/PACS headers while still rejecting huge anatomical blobs).
 */
const MAX_LINE_HEIGHT_FRACTION = 0.22;

/** Pure-white margin (in prepared-canvas pixels) added around each strip so corner text reads cleanly. */
const OCR_CANVAS_PADDING = 24;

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
            workerBlobURL: false,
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
 * Builds a 2D summed-area table (integral image) over a grayscale buffer so arbitrary wide
 * local-background averages can be queried in O(1) time without hollowing out bold text strokes.
 *
 * @param {Uint8Array} gray Grayscale luminance array of length `w * h`.
 * @param {number} w Buffer width.
 * @param {number} h Buffer height.
 * @returns {Float64Array} Integral image of size `(w + 1) * (h + 1)`.
 */
function buildIntegralImage(gray, w, h) {
    const stride = w + 1;
    const sat = new Float64Array(stride * (h + 1));
    for (let y = 0; y < h; y++) {
        let rowSum = 0;
        const srcRow = y * w;
        const curRow = (y + 1) * stride;
        const prevRow = y * stride;
        for (let x = 0; x < w; x++) {
            rowSum += gray[srcRow + x];
            sat[curRow + x + 1] = sat[prevRow + x + 1] + rowSum;
        }
    }
    return sat;
}

/**
 * Returns the exact mean luminance inside the clamped square window `[x-r..x+r, y-r..y+r]` in O(1).
 *
 * @param {Float64Array} sat Integral image built by `buildIntegralImage`.
 * @param {number} stride Row stride (`w + 1`).
 * @param {number} w Image width.
 * @param {number} h Image height.
 * @param {number} x Center X.
 * @param {number} y Center Y.
 * @param {number} r Window half-size radius in pixels.
 * @returns {number} Mean luminance in `0..255`.
 */
function queryBoxMean(sat, stride, w, h, x, y, r) {
    const x0 = x - r > 0 ? x - r : 0;
    const y0 = y - r > 0 ? y - r : 0;
    const x1 = x + r + 1 < w ? x + r + 1 : w;
    const y1 = y + r + 1 < h ? y + r + 1 : h;
    const area = (x1 - x0) * (y1 - y0);
    if (area <= 0) return 0;
    const sum = sat[y1 * stride + x1] - sat[y0 * stride + x1] - sat[y1 * stride + x0] + sat[y0 * stride + x0];
    return sum / area;
}

/**
 * Renders a binary mask (`1` = ink -> solid black, `0` = background -> pure white) onto a padded
 * offscreen canvas ready for Tesseract LSTM recognition.
 *
 * @param {Uint8Array} mask Binary mask of length `outW * outH`.
 * @param {number} outW Unpadded mask width.
 * @param {number} outH Unpadded mask height.
 * @returns {HTMLCanvasElement} Padded black-on-white canvas with `OCR_CANVAS_PADDING` white border.
 */
function renderBinaryMaskToCanvas(mask, outW, outH) {
    const pad = OCR_CANVAS_PADDING;
    const cw = outW + pad * 2;
    const ch = outH + pad * 2;
    const off = document.createElement('canvas');
    off.width = cw;
    off.height = ch;
    const ctx = off.getContext('2d', { willReadFrequently: true });
    const outImg = ctx.createImageData(cw, ch);
    const od = outImg.data;
    od.fill(255); // Pure white background + white margin border.

    for (let y = 0; y < outH; y++) {
        const srcRow = y * outW;
        const dstRow = (y + pad) * cw + pad;
        for (let x = 0; x < outW; x++) {
            if (mask[srcRow + x]) {
                const di = (dstRow + x) * 4;
                od[di] = 0;
                od[di + 1] = 0;
                od[di + 2] = 0;
            }
        }
    }

    ctx.putImageData(outImg, 0, 0);
    return off;
}

/**
 * Filters a binary pixel mask using iterative 8-connected component analysis to retain only
 * glyph-like shapes forming aligned text lines (plus nearby diacritics/punctuation such as
 * i-dots, colons, and carets), stripping isolated bright bone speckle and large anatomical blobs.
 *
 * @param {Uint8Array} mask Binary mask of length `w * h` (`1` = foreground ink, `0` = background).
 * @param {number} w Mask width in pixels.
 * @param {number} h Mask height in pixels.
 * @param {number} minGlyphH Minimum candidate glyph height in mask pixels.
 * @param {number} maxGlyphH Maximum candidate glyph height in mask pixels.
 * @returns {{ mask: Uint8Array, keptPixels: number }} Filtered binary mask and total kept pixel count.
 */
function filterMaskToTextGlyphs(mask, w, h, minGlyphH, maxGlyphH) {
    const pixelCount = w * h;
    const labels = new Int32Array(pixelCount);
    const stack = new Int32Array(pixelCount);
    const comps = [null]; // 1-indexed component metadata array.
    let nextLabel = 0;

    // Step 1: 8-connectivity iterative flood-fill labeling (no recursion).
    for (let y = 0; y < h; y++) {
        const row = y * w;
        for (let x = 0; x < w; x++) {
            const start = row + x;
            if (!mask[start] || labels[start] !== 0) continue;

            nextLabel++;
            labels[start] = nextLabel;
            let top = 0;
            stack[top++] = start;

            let x0 = x;
            let y0 = y;
            let x1 = x;
            let y1 = y;
            let area = 0;

            while (top > 0) {
                const p = stack[--top];
                const px = p % w;
                const py = (p - px) / w;
                area++;
                if (px < x0) x0 = px;
                if (px > x1) x1 = px;
                if (py < y0) y0 = py;
                if (py > y1) y1 = py;

                const nyStart = py > 0 ? py - 1 : 0;
                const nyEnd = py + 1 < h ? py + 1 : h - 1;
                const nxStart = px > 0 ? px - 1 : 0;
                const nxEnd = px + 1 < w ? px + 1 : w - 1;

                for (let ny = nyStart; ny <= nyEnd; ny++) {
                    const nRow = ny * w;
                    for (let nx = nxStart; nx <= nxEnd; nx++) {
                        const np = nRow + nx;
                        if (mask[np] && labels[np] === 0) {
                            labels[np] = nextLabel;
                            stack[top++] = np;
                        }
                    }
                }
            }

            const gw = x1 - x0 + 1;
            const gh = y1 - y0 + 1;
            comps.push({
                label: nextLabel,
                x0,
                y0,
                x1,
                y1,
                gw,
                gh,
                area,
                fill: area / (gw * gh),
                cx: (x0 + x1) * 0.5,
                cy: (y0 + y1) * 0.5
            });
        }
    }

    // Step 2: Stage 1 — select glyph-like candidates (height, aspect ratio, area, fill density).
    const candidates = [];
    const bucketSize = Math.max(1, maxGlyphH);
    const buckets = new Map();

    for (let id = 1; id <= nextLabel; id++) {
        const c = comps[id];
        if (c.gh < minGlyphH || c.gh > maxGlyphH) continue;
        if (c.gw > c.gh * 14) continue;
        if (c.area < 10) continue;
        if (c.fill < 0.10 || c.fill > 0.90) continue;

        const bucket = Math.floor(c.cy / bucketSize);
        c.bucket = bucket;
        candidates.push(c);
        let list = buckets.get(bucket);
        if (!list) {
            list = [];
            buckets.set(bucket, list);
        }
        list.push(c);
    }

    // Step 3: Stage 2 — keep candidates horizontally aligned with compatible neighbours (or wide merged words).
    const kept = new Uint8Array(nextLabel + 1);
    const keptGlyphs = [];

    for (let i = 0; i < candidates.length; i++) {
        const a = candidates[i];
        let neighbourCount = 0;
        let hasWideNeighbour = false;

        for (let db = -1; db <= 1; db++) {
            const list = buckets.get(a.bucket + db);
            if (!list) continue;
            for (let j = 0; j < list.length; j++) {
                const b = list[j];
                if (b.label === a.label) continue;

                const maxH = a.gh >= b.gh ? a.gh : b.gh;
                if (Math.abs(a.cy - b.cy) > 0.6 * maxH) continue;

                const hRatio = a.gh / b.gh;
                if (hRatio < 0.45 || hRatio > 2.2) continue;

                const hGap = Math.max(0, Math.max(a.x0, b.x0) - Math.min(a.x1, b.x1));
                if (hGap > 2.0 * maxH) continue;

                neighbourCount++;
                if (b.gw >= 1.6 * b.gh) {
                    hasWideNeighbour = true;
                }
            }
        }

        const isSelfWide = a.gw >= 1.6 * a.gh;
        const isLoneMergedWord = a.gw >= 3.0 * a.gh && a.fill >= 0.20 && a.fill <= 0.70;
        if (neighbourCount >= 2 || (neighbourCount >= 1 && (isSelfWide || hasWideNeighbour)) || isLoneMergedWord) {
            kept[a.label] = 1;
            keptGlyphs.push(a);
        }
    }

    // Step 4: Stage 3 — re-add small diacritics/punctuation (i-dots, colons, carets) near kept glyphs.
    if (keptGlyphs.length > 0) {
        for (let id = 1; id <= nextLabel; id++) {
            if (kept[id]) continue;
            const c = comps[id];
            if (c.area < 3) continue;

            for (let k = 0; k < keptGlyphs.length; k++) {
                const g = keptGlyphs[k];
                const padX = 1.0 * g.gh;
                const padTop = 0.6 * g.gh;
                const padBot = 0.3 * g.gh;
                if (c.cx >= g.x0 - padX && c.cx <= g.x1 + padX &&
                    c.cy >= g.y0 - padTop && c.cy <= g.y1 + padBot) {
                    kept[id] = 1;
                    break;
                }
            }
        }
    }

    // Step 5: Emit filtered binary mask containing only pixels belonging to kept components.
    const outMask = new Uint8Array(pixelCount);
    let keptPixels = 0;
    for (let p = 0; p < pixelCount; p++) {
        const lbl = labels[p];
        if (lbl !== 0 && kept[lbl]) {
            outMask[p] = 1;
            keptPixels++;
        }
    }

    return { mask: outMask, keptPixels };
}

/**
 * Isolates burned-in digital overlays on a cropped perimeter strip of a panoramic radiograph using
 * OPG physics: radiographs are strictly grayscale (`R ≈ G ≈ B`) with smooth anatomical gradients,
 * whereas radiology software burn-ins are either crisp **pure/near-white text**, **colored digital
 * text** (high RGB chroma, popping cleanly even over bright bone), or **dark text inside a bright
 * label banner**. Uses a wide-window integral-image background contrast so thick bold fonts (e.g.
 * 75pt+ Photoshop/PACS headers) remain 100% solid without hollowing out letter interiors.
 *
 * @param {HTMLCanvasElement} srcCanvas Full-resolution source radiograph canvas.
 * @param {number} sx Source X origin.
 * @param {number} sy Source Y origin.
 * @param {number} sw Source width.
 * @param {number} sh Source height.
 * @returns {Array<{ canvas: HTMLCanvasElement, scale: number, mode: string }>} Zero, one, or two prepared OCR passes.
 */
function prepareStripPassesForOcr(srcCanvas, sx, sy, sw, sh) {
    // Clamp max strip dimension so OCR stays fast while preserving crisp small & bold fonts.
    const maxDim = 1600;
    const minHeight = 220;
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

    // Step 1: Extract grayscale luminance and RGB chroma (`max - min`) per pixel.
    const imgData = ctx.getImageData(0, 0, outW, outH);
    const d = imgData.data;
    const pixelCount = outW * outH;
    const gray = new Uint8Array(pixelCount);
    const chroma = new Uint8Array(pixelCount);
    const maxRgb = new Uint8Array(pixelCount);
    let chromaSum = 0;

    for (let p = 0, i = 0; p < pixelCount; p++, i += 4) {
        const r = d[i];
        const g = d[i + 1];
        const b = d[i + 2];
        const mx = r >= g ? (r >= b ? r : b) : (g >= b ? g : b);
        const mn = r <= g ? (r <= b ? r : b) : (g <= b ? g : b);
        gray[p] = (r * 77 + g * 150 + b * 29) >> 8;
        const c = mx - mn;
        chroma[p] = c;
        maxRgb[p] = mx;
        chromaSum += c;
    }

    // Raise chroma threshold automatically if the whole image has a slight non-neutral color cast.
    const meanChroma = chromaSum / Math.max(1, pixelCount);
    const chromaThreshold = Math.max(26, Math.round(meanChroma + 22));

    // Step 2: Build integral image for O(1) wide-window local background estimation (radius ~24% of strip height, 28..64 px).
    const sat = buildIntegralImage(gray, outW, outH);
    const stride = outW + 1;
    const bgRadius = Math.max(28, Math.min(64, Math.round(outH * 0.24)));

    // Step 3: Build Pass 1 (pure/bright white + colored digital text) and Pass 2 (dark text on bright white banners).
    const brightMask = new Uint8Array(pixelCount);
    const darkMask = new Uint8Array(pixelCount);
    let brightInkCount = 0;
    let brightCrispCount = 0;
    let darkInkCount = 0;
    let darkCrispCount = 0;

    for (let y = 0; y < outH; y++) {
        const row = y * outW;
        for (let x = 0; x < outW; x++) {
            const p = row + x;
            const g = gray[p];
            const c = chroma[p];
            const bgMean = queryBoxMean(sat, stride, outW, outH, x, y, bgRadius);

            // Compute a 2-pixel local edge step used ONLY for the fast-path crispness gate (never to hollow strokes).
            const gL = x >= 2 ? gray[p - 2] : g;
            const gR = x + 2 < outW ? gray[p + 2] : g;
            const gU = y >= 2 ? gray[p - 2 * outW] : g;
            const gD = y + 2 < outH ? gray[p + 2 * outW] : g;
            const edgeStep = Math.max(
                Math.abs(g - gL),
                Math.abs(g - gR),
                Math.abs(g - gU),
                Math.abs(g - gD)
            );

            // Pass 1: Colored overlay OR pure/bright white digital text contrasting against its wide neighborhood.
            const isColoredOverlay = c >= chromaThreshold && maxRgb[p] >= 55;
            const isPureWhiteOverlay =
                (g >= 236 && bgMean <= 226) ||
                (g >= 220 && g - bgMean >= 32) ||
                (g >= 188 && g - bgMean >= 55);

            if (isColoredOverlay || isPureWhiteOverlay) {
                brightMask[p] = 1;
                brightInkCount++;
                if (isColoredOverlay || edgeStep >= 45) {
                    brightCrispCount++;
                }
            }

            // Pass 2: Dark burned-in text inside a bright white banner/box (independent of overall strip darkness).
            if (g <= 72 && bgMean >= 150 && bgMean - g >= 60) {
                darkMask[p] = 1;
                darkInkCount++;
                if (edgeStep >= 45) {
                    darkCrispCount++;
                }
            }
        }
    }

    const passes = [];
    const minGlyphH = Math.max(5, Math.round(srcCanvas.height * scale * 0.006));
    const maxGlyphH = Math.max(minGlyphH + 4, Math.round(srcCanvas.height * scale * 0.16));

    const brightFrac = brightInkCount / Math.max(1, pixelCount);
    if (brightInkCount >= 30 && brightCrispCount >= 18 && brightFrac <= 0.55) {
        const filteredBright = filterMaskToTextGlyphs(brightMask, outW, outH, minGlyphH, maxGlyphH);
        if (filteredBright.keptPixels >= 80) {
            passes.push({
                canvas: renderBinaryMaskToCanvas(filteredBright.mask, outW, outH),
                scale,
                mode: 'bright-or-color'
            });
        }
    }

    const darkFrac = darkInkCount / Math.max(1, pixelCount);
    if (darkInkCount >= 30 && darkCrispCount >= 18 && darkFrac <= 0.45) {
        const filteredDark = filterMaskToTextGlyphs(darkMask, outW, outH, minGlyphH, maxGlyphH);
        if (filteredDark.keptPixels >= 80) {
            passes.push({
                canvas: renderBinaryMaskToCanvas(filteredDark.mask, outW, outH),
                scale,
                mode: 'dark-on-white'
            });
        }
    }

    return passes;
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
        // Remove the pure-white OCR canvas padding before unscaling back into full radiograph coordinates.
        const x1 = Math.max(0, Math.floor(offsetX + Math.max(0, bbox.x0 - OCR_CANVAS_PADDING) / scale) - pad);
        const y1 = Math.max(0, Math.floor(offsetY + Math.max(0, bbox.y0 - OCR_CANVAS_PADDING) / scale) - pad);
        const x2 = Math.min(fullW, Math.ceil(offsetX + Math.max(0, bbox.x1 - OCR_CANVAS_PADDING) / scale) + pad);
        const y2 = Math.min(fullH, Math.ceil(offsetY + Math.max(0, bbox.y1 - OCR_CANVAS_PADDING) / scale) + pad);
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
     * Scans the outer perimeter strips (top 28%, bottom 26%, middle-left 18%, middle-right 18%)
     * of a panoramic radiograph canvas using vendored offline Tesseract.js (EN+FR) to detect
     * burned-in white, colored, or banner patient identification text and return native-pixel boxes.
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
            const topH = Math.max(60, Math.round(fullH * 0.32));
            const botH = Math.max(60, Math.round(fullH * 0.26));
            const sideW = Math.max(48, Math.round(fullW * 0.18));
            const midY = Math.round(fullH * 0.22);
            const midH = Math.max(0, fullH - midY - Math.round(fullH * 0.22));

            // Define 4 slightly overlapping perimeter bands generous enough for multi-line 75pt+ headers
            // while avoiding the central dental arch.
            const strips = [
                { x: 0, y: 0, w: fullW, h: topH },
                { x: 0, y: fullH - botH, w: fullW, h: botH }
            ];
            if (midH >= 48) {
                strips.push({ x: 0, y: midY, w: sideW, h: midH });
                strips.push({ x: fullW - sideW, y: midY, w: sideW, h: midH });
            }

            // Prepare isolated white/colored/dark-on-white passes first; if NO strip contains digital
            // overlay ink, skip loading Tesseract completely (zero-cost fast path for clean X-rays).
            const candidatePasses = [];
            for (const strip of strips) {
                const passes = prepareStripPassesForOcr(canvasElement, strip.x, strip.y, strip.w, strip.h);
                for (const pass of passes) {
                    candidatePasses.push({ strip, canvas: pass.canvas, scale: pass.scale, mode: pass.mode });
                }
            }

            if (candidatePasses.length === 0) {
                console.info('[DentalAI PHI] Perimeter scan: 0 candidate digital overlay passes.');
                return { available: true, lines: [], error: null };
            }

            const worker = await getOfflineTesseractWorker();
            const collected = [];
            for (const item of candidatePasses) {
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

            console.info(`[DentalAI PHI] Perimeter scan: ${candidatePasses.length} pass(es) -> ${collected.length} candidate line(s).`);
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
     * Renders a live, pixel-accurate de-identification preview onto `previewCanvas` directly from
     * the active radiograph canvas (`canvas.radiograph-canvas`) — avoiding base64 data-URL round-trips
     * and keeping the preview faithful to `applyDeidentificationToCanvas`.
     *
     * @param {HTMLCanvasElement} previewCanvas Target dialog preview `<canvas>` element.
     * @param {Array<{ x1: number, y1: number, x2: number, y2: number }>} redactBoxes Selected boxes in pre-crop pixel coordinates.
     * @param {{ left: number, top: number, right: number, bottom: number }|null} cropBounds Optional margin crop rectangle.
     * @returns {boolean} `true` when the preview was rendered; `false` when no source radiograph canvas was found.
     */
    renderResultPreview(previewCanvas, redactBoxes, cropBounds) {
        if (!previewCanvas) return false;
        const source = document.querySelector('canvas.radiograph-canvas');
        if (!source || !source.width || !source.height) return false;

        const origW = source.width;
        const origH = source.height;

        let left = 0;
        let top = 0;
        let cw = origW;
        let ch = origH;

        if (cropBounds &&
            typeof cropBounds.left === 'number' &&
            typeof cropBounds.top === 'number' &&
            typeof cropBounds.right === 'number' &&
            typeof cropBounds.bottom === 'number') {
            left = Math.max(0, Math.min(origW - 1, Math.round(cropBounds.left)));
            top = Math.max(0, Math.min(origH - 1, Math.round(cropBounds.top)));
            const right = Math.max(left + 1, Math.min(origW, Math.round(cropBounds.right)));
            const bottom = Math.max(top + 1, Math.min(origH, Math.round(cropBounds.bottom)));
            cw = Math.max(1, right - left);
            ch = Math.max(1, bottom - top);
        }

        const maxPreviewWidth = 1000;
        const scale = cw > maxPreviewWidth ? maxPreviewWidth / cw : 1;
        const outW = Math.max(1, Math.round(cw * scale));
        const outH = Math.max(1, Math.round(ch * scale));

        if (previewCanvas.width !== outW) previewCanvas.width = outW;
        if (previewCanvas.height !== outH) previewCanvas.height = outH;

        const ctx = previewCanvas.getContext('2d');
        if (!ctx) return false;

        // Step 1: Paint dark background and draw the cropped/full radiograph slice from the live canvas.
        ctx.fillStyle = '#000000';
        ctx.fillRect(0, 0, outW, outH);
        ctx.drawImage(source, left, top, cw, ch, 0, 0, outW, outH);

        // Step 2: Paint opaque solid black over every selected redaction box (in pre-crop coordinates).
        if (Array.isArray(redactBoxes) && redactBoxes.length > 0) {
            ctx.fillStyle = '#000000';
            for (const box of redactBoxes) {
                const bx1 = Math.min(box.x1, box.x2) - left;
                const by1 = Math.min(box.y1, box.y2) - top;
                const bx2 = Math.max(box.x1, box.x2) - left;
                const by2 = Math.max(box.y1, box.y2) - top;
                const rx = Math.max(0, Math.floor(bx1 * scale));
                const ry = Math.max(0, Math.floor(by1 * scale));
                const rx2 = Math.min(outW, Math.ceil(bx2 * scale));
                const ry2 = Math.min(outH, Math.ceil(by2 * scale));
                if (rx2 > rx && ry2 > ry) {
                    ctx.fillRect(rx, ry, rx2 - rx, ry2 - ry);
                }
            }
        }

        return true;
    },

    /**
     * Re-encodes raw image bytes (PNG/JPEG/WebP/BMP) through an offscreen Canvas 2D surface
     * to produce a metadata-free PNG byte array returned as Base64.
     * Used when submitting existing pending studies whose cached source bytes have no EXIF/text stripping yet.
     *
     * @param {string} base64Bytes Base64-encoded source radiograph bytes.
     * @param {string} mimeType MIME type hint (e.g., `image/png` or `image/jpeg`).
     * @returns {Promise<string|null>} Base64-encoded clean PNG bytes, or null if decoding fails.
     */
    async stripBytesToCleanPng(base64Bytes, mimeType) {
        if (!base64Bytes) return null;

        const binaryStr = atob(base64Bytes);
        const len = binaryStr.length;
        const raw = new Uint8Array(len);
        for (let i = 0; i < len; i++) {
            raw[i] = binaryStr.charCodeAt(i);
        }

        const srcBlob = new Blob([raw], { type: mimeType || 'image/png' });
        const bitmap = await createImageBitmap(srcBlob);
        try {
            const offscreen = document.createElement('canvas');
            offscreen.width = bitmap.width;
            offscreen.height = bitmap.height;
            const ctx = offscreen.getContext('2d');
            if (!ctx) return null;
            ctx.drawImage(bitmap, 0, 0);

            const cleanBlob = await new Promise((resolve, reject) => {
                offscreen.toBlob((b) => (b ? resolve(b) : reject(new Error('PNG strip failed.'))), 'image/png');
            });

            const buf = await cleanBlob.arrayBuffer();
            const outBytes = new Uint8Array(buf);
            let binary = '';
            const chunkSize = 0x8000;
            for (let i = 0; i < outBytes.length; i += chunkSize) {
                binary += String.fromCharCode.apply(null, outBytes.subarray(i, i + chunkSize));
            }
            return btoa(binary);
        } finally {
            bitmap.close();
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
