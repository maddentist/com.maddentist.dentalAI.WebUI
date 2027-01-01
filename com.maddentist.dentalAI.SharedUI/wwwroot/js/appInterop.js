/**
 * @file appInterop.js
 * Browser-side interop layer for Blazor WebAssembly:
 *  1. IndexedDB persistence of clinician-edited radiograph annotations and cached study image Blobs.
 *  2. localStorage persistence of lightweight UI settings (such as language selection).
 *  3. Browser Fullscreen API integration with automatic fullscreen restoration after OS file pickers.
 */

/** IndexedDB database name for persisted clinician edits and cached study radiographs. */
const ANNOTATIONS_DB_NAME = 'dentalai-annotations-db';

/** Object store holding serialized RadiographRecord JSON strings keyed by image SHA-256 hash. */
const ANNOTATIONS_STORE_NAME = 'records';

/** Object store holding binary radiograph Blob payloads keyed by image SHA-256 hash for reopening studies. */
const ANNOTATIONS_IMAGE_STORE_NAME = 'images';

/** Cached open IndexedDB connection promise to avoid leaking handles across repeated edits. */
let annotationsDbPromise = null;

/** Active cleanup callback for an in-flight `printClinicalSummary` call, if any. */
let activePrintCleanup = null;

/**
 * Minimal 31-byte valid WebAssembly 128-bit SIMD module (`v128.const`) used by
 * `probeBrowserCapabilities` to verify live WASM SIMD support required by ONNX Runtime Web.
 */
const WASM_SIMD_PROBE_BYTES = new Uint8Array([
    0, 97, 115, 109, 1, 0, 0, 0, 1, 5, 1, 96, 0, 1, 123,
    3, 2, 1, 0, 10, 10, 1, 8, 0, 65, 0, 253, 15, 253, 98, 11
]);

/**
 * Opens (and caches) the IndexedDB database storing edited study records and images.
 * Version 2 introduces the separate `images` store so listing summaries never touches large image Blobs.
 * Resets the cached handle automatically on close or cross-tab versionchange.
 * @returns {Promise<IDBDatabase>}
 */
function openAnnotationsDb() {
    if (annotationsDbPromise) return annotationsDbPromise;

    annotationsDbPromise = new Promise((resolve, reject) => {
        const req = indexedDB.open(ANNOTATIONS_DB_NAME, 2);
        req.onupgradeneeded = () => {
            if (!req.result.objectStoreNames.contains(ANNOTATIONS_STORE_NAME)) {
                req.result.createObjectStore(ANNOTATIONS_STORE_NAME);
            }
            if (!req.result.objectStoreNames.contains(ANNOTATIONS_IMAGE_STORE_NAME)) {
                req.result.createObjectStore(ANNOTATIONS_IMAGE_STORE_NAME);
            }
        };
        req.onsuccess = () => {
            const db = req.result;
            db.onversionchange = () => {
                db.close();
                annotationsDbPromise = null;
            };
            db.onclose = () => {
                annotationsDbPromise = null;
            };
            resolve(db);
        };
        req.onerror = () => {
            annotationsDbPromise = null;
            reject(req.error);
        };
    });

    return annotationsDbPromise;
}

window.appInterop = {
    /**
     * Reads a serialized RadiographRecord JSON string for the given image SHA-256 hash.
     * @param {string} imageHash Lowercase SHA-256 hex digest of the radiograph bytes.
     * @returns {Promise<string|null>}
     */
    async getAnnotationRecord(imageHash) {
        try {
            const db = await openAnnotationsDb();
            return await new Promise((resolve, reject) => {
                const tx = db.transaction(ANNOTATIONS_STORE_NAME, 'readonly');
                const req = tx.objectStore(ANNOTATIONS_STORE_NAME).get(imageHash);
                req.onsuccess = () => resolve(req.result || null);
                req.onerror = () => reject(req.error);
            });
        } catch {
            return null;
        }
    },

    /**
     * Saves a serialized RadiographRecord JSON string and, on first save for this hash,
     * caches the currently loaded radiograph Blob from `window.__dentalAiLastImage`
     * so the study can be reopened from the Pending Modifications dialog across sessions.
     * @param {string} imageHash Lowercase SHA-256 hex digest of the radiograph bytes.
     * @param {string} json Serialized RadiographRecord JSON payload.
     * @param {string|null} fileName Original display filename of the radiograph.
     * @returns {Promise<void>}
     */
    async saveAnnotationRecord(imageHash, json, fileName) {
        const db = await openAnnotationsDb();
        await new Promise((resolve, reject) => {
            const tx = db.transaction([ANNOTATIONS_STORE_NAME, ANNOTATIONS_IMAGE_STORE_NAME], 'readwrite');

            // Step 1: Always update the compact JSON annotation record.
            tx.objectStore(ANNOTATIONS_STORE_NAME).put(json, imageHash);

            // Step 2: Cache the binary image Blob once (skip re-writing if already stored for this hash).
            const imgStore = tx.objectStore(ANNOTATIONS_IMAGE_STORE_NAME);
            const lastImg = window.__dentalAiLastImage;
            if (lastImg && lastImg.blob) {
                const checkReq = imgStore.getKey(imageHash);
                checkReq.onsuccess = () => {
                    if (checkReq.result === undefined) {
                        imgStore.put({
                            blob: lastImg.blob,
                            contentType: lastImg.contentType || 'image/png',
                            fileName: fileName || lastImg.fileName || 'radiograph.png'
                        }, imageHash);
                    }
                };
            }

            tx.oncomplete = () => resolve();
            tx.onerror = () => reject(tx.error);
        });
    },

    /**
     * Reloads a cached radiograph image Blob from IndexedDB as a byte array matching C# `PickedRadiograph`.
     * @param {string} imageHash Lowercase SHA-256 hex digest of the study to reopen.
     * @returns {Promise<{fileName: string, contentType: string, bytes: Uint8Array, sourcePath: null}|null>}
     */
    async getAnnotationImage(imageHash) {
        try {
            const db = await openAnnotationsDb();
            const entry = await new Promise((resolve, reject) => {
                const tx = db.transaction(ANNOTATIONS_IMAGE_STORE_NAME, 'readonly');
                const req = tx.objectStore(ANNOTATIONS_IMAGE_STORE_NAME).get(imageHash);
                req.onsuccess = () => resolve(req.result || null);
                req.onerror = () => reject(req.error);
            });
            if (!entry || !entry.blob) return null;

            const bytes = new Uint8Array(await entry.blob.arrayBuffer());
            return {
                fileName: entry.fileName || 'radiograph.png',
                contentType: entry.contentType || 'image/png',
                bytes,
                sourcePath: null
            };
        } catch {
            return null;
        }
    },

    /**
     * Deletes both the annotation JSON record and any cached image Blob for a single study.
     * @param {string} imageHash Lowercase SHA-256 hex digest of the study to remove.
     * @returns {Promise<void>}
     */
    async deleteAnnotationRecord(imageHash) {
        const db = await openAnnotationsDb();
        await new Promise((resolve, reject) => {
            const tx = db.transaction([ANNOTATIONS_STORE_NAME, ANNOTATIONS_IMAGE_STORE_NAME], 'readwrite');
            tx.objectStore(ANNOTATIONS_STORE_NAME).delete(imageHash);
            tx.objectStore(ANNOTATIONS_IMAGE_STORE_NAME).delete(imageHash);
            tx.oncomplete = () => resolve();
            tx.onerror = () => reject(tx.error);
        });
    },

    /**
     * Returns all stored RadiographRecord JSON strings (without reading the binary `images` store).
     * @returns {Promise<string[]>}
     */
    async listAnnotationRecords() {
        try {
            const db = await openAnnotationsDb();
            return await new Promise((resolve, reject) => {
                const tx = db.transaction(ANNOTATIONS_STORE_NAME, 'readonly');
                const req = tx.objectStore(ANNOTATIONS_STORE_NAME).getAll();
                req.onsuccess = () => resolve(req.result || []);
                req.onerror = () => reject(req.error);
            });
        } catch {
            return [];
        }
    },

    /**
     * Removes every persisted annotation record and cached image Blob from IndexedDB.
     * @returns {Promise<void>}
     */
    async clearAnnotationRecords() {
        const db = await openAnnotationsDb();
        await new Promise((resolve, reject) => {
            const tx = db.transaction([ANNOTATIONS_STORE_NAME, ANNOTATIONS_IMAGE_STORE_NAME], 'readwrite');
            tx.objectStore(ANNOTATIONS_STORE_NAME).clear();
            tx.objectStore(ANNOTATIONS_IMAGE_STORE_NAME).clear();
            tx.oncomplete = () => resolve();
            tx.onerror = () => reject(tx.error);
        });
    },

    /**
     * Reads a string preference from browser localStorage.
     * @param {string} key Preference key.
     * @returns {string|null}
     */
    getSetting(key) {
        try {
            return localStorage.getItem(key);
        } catch {
            return null;
        }
    },

    /**
     * Writes a string preference to browser localStorage.
     * @param {string} key Preference key.
     * @param {string} value Preference value.
     */
    setSetting(key, value) {
        try {
            localStorage.setItem(key, value);
        } catch {
            // Ignore storage errors (e.g., private browsing quota restrictions).
        }
    },

    /**
     * Copies UTF-8 text to the browser clipboard, falling back to a temporary off-screen
     * textarea when the async Clipboard API is unavailable in the current context.
     * @param {string} text Text payload to copy.
     * @returns {Promise<boolean>} True if the copy succeeded.
     */
    async copyTextToClipboard(text) {
        try {
            if (navigator.clipboard && typeof navigator.clipboard.writeText === 'function') {
                await navigator.clipboard.writeText(text);
                return true;
            }
        } catch {
            // Fall through to legacy execCommand fallback below.
        }

        try {
            const area = document.createElement('textarea');
            area.value = text;
            area.setAttribute('readonly', '');
            area.style.position = 'fixed';
            area.style.top = '-9999px';
            area.style.left = '-9999px';
            document.body.appendChild(area);
            area.select();
            const ok = document.execCommand('copy');
            document.body.removeChild(area);
            return ok;
        } catch {
            return false;
        }
    },

    /**
     * Returns true when the browser exposes the Web Share API (`navigator.share`).
     * @returns {boolean}
     */
    canNativeShare() {
        return typeof navigator !== 'undefined' && typeof navigator.share === 'function';
    },

    /**
     * Invokes the browser's Web Share API, preferring a `.fhir.json` File attachment when
     * `navigator.canShare({ files })` is supported, and falling back to sharing plain text.
     * @param {string} text UTF-8 HL7 FHIR JSON payload.
     * @param {string} fileName Suggested filename (e.g., `radiograph_odontogram.fhir.json`).
     * @param {string} title Localized share sheet title.
     * @returns {Promise<{succeeded: boolean, cancelled: boolean, detail: string|null}>}
     */
    async shareNative(text, fileName, title) {
        if (typeof navigator === 'undefined' || typeof navigator.share !== 'function') {
            return { succeeded: false, cancelled: false, detail: 'Web Share API unavailable' };
        }

        try {
            const file = new File([text], fileName || 'dentalai_odontogram.fhir.json', { type: 'application/json' });
            if (typeof navigator.canShare === 'function' && navigator.canShare({ files: [file] })) {
                await navigator.share({ title: title || 'DentalAI HL7 FHIR', files: [file] });
                return { succeeded: true, cancelled: false, detail: null };
            }

            await navigator.share({ title: title || 'DentalAI HL7 FHIR', text });
            return { succeeded: true, cancelled: false, detail: null };
        } catch (err) {
            if (err && err.name === 'AbortError') {
                return { succeeded: false, cancelled: true, detail: null };
            }
            return { succeeded: false, cancelled: false, detail: err?.message || String(err) };
        }
    },

    /**
     * Measures the viewport-safe fixed screen position for a dropdown menu anchored to `triggerEl`,
     * preventing horizontal overflow on either the left or right edge of narrow/wrapped toolbars
     * and escaping ancestor `overflow: hidden` containers.
     * @param {HTMLElement|null} triggerEl Anchor button element that opened the dropdown.
     * @param {number} [preferredWidth=330] Desired menu panel width in CSS pixels.
     * @returns {{left: number, top: number, width: number}|null}
     */
    measureDropdownPosition(triggerEl, preferredWidth = 330) {
        try {
            if (!triggerEl || typeof triggerEl.getBoundingClientRect !== 'function') return null;

            const margin = 12;
            const vw = window.innerWidth || document.documentElement.clientWidth || 1024;
            const vh = window.innerHeight || document.documentElement.clientHeight || 768;
            const rect = triggerEl.getBoundingClientRect();
            const width = Math.min(Math.max(220, Number(preferredWidth) || 330), Math.max(220, vw - margin * 2));

            // Prefer aligning the panel's right edge with the trigger button, then clamp strictly inside viewport bounds.
            const idealLeft = rect.right - width;
            const clampedLeft = Math.max(margin, Math.min(idealLeft, vw - width - margin));

            // Open below the button unless too close to the bottom edge of the viewport.
            const estimatedHeight = 165;
            const openBelowTop = rect.bottom + 6;
            const openAboveTop = Math.max(margin, rect.top - estimatedHeight - 6);
            const top = (openBelowTop + estimatedHeight <= vh - margin) ? openBelowTop : openAboveTop;

            return {
                left: Math.round(clampedLeft),
                top: Math.round(top),
                width: Math.round(width)
            };
        } catch {
            return null;
        }
    },

    /**
     * Captures the currently rendered panoramic radiograph canvas as a compact JPEG data URL
     * suitable for embedding in the printable / PDF Clinical Summary Sheet.
     * Scales down large images proportionally so the exported PDF stays fast and lightweight.
     * @param {HTMLCanvasElement|null} canvas Source radiograph canvas element.
     * @param {number} [maxWidth=1400] Maximum output pixel width (aspect ratio preserved).
     * @param {number} [quality=0.88] JPEG encoder quality between 0 and 1.
     * @returns {string|null} Base64 `data:image/jpeg;base64,...` string, or null if unavailable.
     */
    captureCanvasDataUrl(canvas, maxWidth = 1400, quality = 0.88) {
        try {
            const source = (canvas && canvas.width && canvas.height)
                ? canvas
                : document.querySelector('canvas.radiograph-canvas');
            if (!source || !source.width || !source.height) return null;

            const targetMax = Math.max(320, Number(maxWidth) || 1400);
            const scale = source.width > targetMax ? targetMax / source.width : 1;
            const outW = Math.max(1, Math.round(source.width * scale));
            const outH = Math.max(1, Math.round(source.height * scale));

            // Step 1: Paint onto an off-screen canvas with a dark radiograph background.
            const offscreen = document.createElement('canvas');
            offscreen.width = outW;
            offscreen.height = outH;
            const ctx = offscreen.getContext('2d');
            if (!ctx) return null;

            ctx.fillStyle = '#080c0c';
            ctx.fillRect(0, 0, outW, outH);
            ctx.drawImage(source, 0, 0, outW, outH);

            // Step 2: Encode as compact JPEG data URL.
            return offscreen.toDataURL('image/jpeg', Math.min(1, Math.max(0.5, Number(quality) || 0.88)));
        } catch {
            return null;
        }
    },

    /**
     * Mounts the printable Clinical Summary HTML fragment inside `#dentalai-print-root`
     * and activates `body.dentalai-printing` so `@media print` (used by both `window.print()`
     * and WinUI `CoreWebView2.PrintToPdfAsync`) renders exclusively the white A4 summary sheet.
     * Waits for embedded images to decode and two animation frames before resolving.
     * Security contract: callers must HTML-encode all untrusted or user-supplied values
     * (such as ephemeral patient fields) before constructing `htmlFragment`.
     * @param {string} htmlFragment Self-contained, pre-escaped HTML/CSS/SVG summary markup.
     * @returns {Promise<void>}
     */
    async mountPrintSheet(htmlFragment) {
        // Step 1: Replace or create the dedicated print-only root element on document.body.
        let root = document.getElementById('dentalai-print-root');
        if (!root) {
            root = document.createElement('div');
            root.id = 'dentalai-print-root';
            document.body.appendChild(root);
        }

        root.innerHTML = htmlFragment || '';
        document.body.classList.add('dentalai-printing');

        // Step 2: Ensure any embedded radiograph <img> has decoded before print/PDF capture.
        const imgs = Array.from(root.querySelectorAll('img'));
        await Promise.all(imgs.map((img) => {
            if (img.complete) return Promise.resolve();
            if (typeof img.decode === 'function') {
                return img.decode().catch(() => { /* proceed even if decode rejects */ });
            }
            return new Promise((resolve) => {
                img.addEventListener('load', resolve, { once: true });
                img.addEventListener('error', resolve, { once: true });
            });
        }));

        // Step 3: Wait two animation frames so Chromium/WebView2 finishes style & layout calculation.
        await new Promise((resolve) => requestAnimationFrame(() => requestAnimationFrame(resolve)));
    },

    /**
     * Removes the temporary `#dentalai-print-root` element and restores normal screen-only DOM state,
     * also detaching any pending `afterprint` or `matchMedia('print')` listeners.
     */
    unmountPrintSheet() {
        if (typeof activePrintCleanup === 'function') {
            const fn = activePrintCleanup;
            activePrintCleanup = null;
            fn();
            return;
        }

        document.body.classList.remove('dentalai-printing');
        const root = document.getElementById('dentalai-print-root');
        if (root && root.parentNode) {
            root.parentNode.removeChild(root);
        }
    },

    /**
     * Mounts the Clinical Summary Sheet into `#dentalai-print-root`, triggers the native browser or
     * WebView2 print preview (`window.print()`), and cleans up safely across Chromium, Firefox (Linux/Windows),
     * and WebKit (iOS Safari) using `afterprint` and `matchMedia('print')` transitions instead of a
     * fixed short timeout that could clear the sheet prematurely while an async print sheet is open.
     * @param {string} htmlFragment Self-contained HTML/CSS/SVG summary markup.
     * @returns {Promise<boolean>} True once the print dialog was triggered.
     */
    async printClinicalSummary(htmlFragment) {
        try {
            // Detach any prior print listeners before mounting fresh markup.
            this.unmountPrintSheet();
            await this.mountPrintSheet(htmlFragment);

            let cleanedUp = false;
            const printMedia = typeof window.matchMedia === 'function'
                ? window.matchMedia('print')
                : null;
            let sawPrintMedia = !!(printMedia && printMedia.matches);

            const removeDom = () => {
                document.body.classList.remove('dentalai-printing');
                const root = document.getElementById('dentalai-print-root');
                if (root && root.parentNode) {
                    root.parentNode.removeChild(root);
                }
            };

            const onMediaChange = (e) => {
                if (e.matches) {
                    sawPrintMedia = true;
                } else if (sawPrintMedia) {
                    cleanup();
                }
            };

            const cleanup = () => {
                if (cleanedUp) return;
                cleanedUp = true;
                if (activePrintCleanup === cleanup) {
                    activePrintCleanup = null;
                }
                window.removeEventListener('afterprint', cleanup);
                if (printMedia) {
                    if (typeof printMedia.removeEventListener === 'function') {
                        printMedia.removeEventListener('change', onMediaChange);
                    } else if (typeof printMedia.removeListener === 'function') {
                        printMedia.removeListener(onMediaChange);
                    }
                }
                removeDom();
            };

            activePrintCleanup = cleanup;
            window.addEventListener('afterprint', cleanup, { once: true });
            if (printMedia) {
                if (typeof printMedia.addEventListener === 'function') {
                    printMedia.addEventListener('change', onMediaChange);
                } else if (typeof printMedia.addListener === 'function') {
                    printMedia.addListener(onMediaChange);
                }
            }

            window.print();
            return true;
        } catch {
            this.unmountPrintSheet();
            return false;
        }
    },

    /**
     * Probes real browser runtime capabilities required by DentalAI (WebAssembly, 128-bit WASM SIMD,
     * Canvas 2D, IndexedDB, optional WebGPU, and optional File System Access API) alongside the
     * browser User-Agent string for minimum-version diagnostics.
     * @returns {{userAgent: string, supportsWebAssembly: boolean, supportsWasmSimd: boolean, supportsCanvas2D: boolean, supportsIndexedDb: boolean, supportsWebGpu: boolean, supportsDirectoryPicker: boolean}}
     */
    probeBrowserCapabilities() {
        const supportsWebAssembly = typeof WebAssembly === 'object'
            && typeof WebAssembly.validate === 'function';

        let supportsWasmSimd = false;
        if (supportsWebAssembly) {
            try {
                supportsWasmSimd = WebAssembly.validate(WASM_SIMD_PROBE_BYTES);
            } catch {
                supportsWasmSimd = false;
            }
        }

        let supportsCanvas2D = false;
        try {
            const c = document.createElement('canvas');
            c.width = 1;
            c.height = 1;
            supportsCanvas2D = !!c.getContext('2d');
        } catch {
            supportsCanvas2D = false;
        }

        return {
            userAgent: typeof navigator !== 'undefined' ? (navigator.userAgent || '') : '',
            supportsWebAssembly,
            supportsWasmSimd,
            supportsCanvas2D,
            supportsIndexedDb: typeof indexedDB !== 'undefined',
            supportsWebGpu: typeof navigator !== 'undefined' && !!navigator.gpu,
            supportsDirectoryPicker: typeof window !== 'undefined' && typeof window.showDirectoryPicker === 'function'
        };
    },

    /** Cached hardware diagnostics snapshot (zero-PHI, computed once per session). */
    _cachedHardwareDiagnostics: null,

    /**
     * Collects zero-PHI hardware & runtime capabilities for inference performance telemetry
     * (CPU logical cores, deviceMemory RAM estimate, WebGPU/WASM SIMD, WebGL GPU renderer/vendor,
     * OS platform/version and architecture hints when available).
     * @returns {Promise<{cpuCores: number|null, ramGb: number|null, supportsWebGpu: boolean, supportsWasmSimd: boolean, gpuVendor: string|null, gpuRenderer: string|null, userAgent: string, platform: string|null, osVersion: string|null, architecture: string|null}>}
     */
    async getHardwareDiagnostics() {
        if (this._cachedHardwareDiagnostics) {
            return this._cachedHardwareDiagnostics;
        }

        const base = this.probeBrowserCapabilities();
        let gpuVendor = null;
        let gpuRenderer = null;
        try {
            const canvas = document.createElement('canvas');
            const gl = canvas.getContext('webgl') || canvas.getContext('experimental-webgl');
            if (gl) {
                const dbg = gl.getExtension('WEBGL_debug_renderer_info');
                if (dbg) {
                    gpuVendor = gl.getParameter(dbg.UNMASKED_VENDOR_WEBGL) || null;
                    gpuRenderer = gl.getParameter(dbg.UNMASKED_RENDERER_WEBGL) || null;
                }
            }
        } catch {
            // Ignore blocked or disabled WebGL contexts.
        }

        let platform = typeof navigator !== 'undefined' ? (navigator.platform || null) : null;
        let osVersion = null;
        let architecture = null;
        try {
            if (typeof navigator !== 'undefined' && navigator.userAgentData) {
                platform = navigator.userAgentData.platform || platform;
                if (typeof navigator.userAgentData.getHighEntropyValues === 'function') {
                    const hints = await navigator.userAgentData.getHighEntropyValues(['architecture', 'platformVersion']);
                    architecture = hints.architecture || null;
                    osVersion = hints.platformVersion || null;
                }
            }
        } catch {
            // Client Hints are optional and unsupported in some browsers.
        }

        this._cachedHardwareDiagnostics = {
            cpuCores: typeof navigator !== 'undefined' && Number.isFinite(navigator.hardwareConcurrency)
                ? navigator.hardwareConcurrency
                : null,
            ramGb: typeof navigator !== 'undefined' && Number.isFinite(navigator.deviceMemory)
                ? navigator.deviceMemory
                : null,
            supportsWebGpu: base.supportsWebGpu,
            supportsWasmSimd: base.supportsWasmSimd,
            gpuVendor: typeof gpuVendor === 'string' ? gpuVendor : null,
            gpuRenderer: typeof gpuRenderer === 'string' ? gpuRenderer : null,
            userAgent: base.userAgent,
            platform: typeof platform === 'string' ? platform : null,
            osVersion: typeof osVersion === 'string' ? osVersion : null,
            architecture: typeof architecture === 'string' ? architecture : null
        };
        return this._cachedHardwareDiagnostics;
    },

    /**
     * Returns true if the browser document currently has an active fullscreen element.
     * @returns {boolean}
     */
    isFullscreen() {
        return !!document.fullscreenElement;
    },

    /**
     * Toggles browser fullscreen mode on the root HTML document element.
     * @returns {Promise<boolean>} New fullscreen state.
     */
    async toggleFullscreen() {
        if (!document.fullscreenElement) {
            await document.documentElement.requestFullscreen();
            return true;
        }
        await document.exitFullscreen();
        return false;
    },

    /**
     * Subscribes to DOM fullscreen events and handles a browser quirk where opening an OS
     * `<input type="file">` dialog exits fullscreen: remembers the prior state and re-enters
     * fullscreen automatically (or on the next user gesture if the browser revoked activation).
     * @param {object} dotNetRef Blazor DotNetObjectReference implementing `OnFullscreenChanged(bool)`.
     * @returns {{ dispose: () => void }} Cleanup handle invoked when the Blazor service disposes.
     */
    registerFullscreenListener(dotNetRef) {
        /** Tracks whether fullscreen was active at pointerdown before a file input click fired. */
        let wasFullscreenOnPointerDown = false;
        /** True while an OS file dialog opened from fullscreen is still in flight. */
        let restoreAfterFilePicker = false;
        /** True when immediate requestFullscreen() was blocked and awaits the next user click/key. */
        let pendingGestureRestore = false;

        /** Forwards fullscreen state updates to the managed WebFullscreenService instance. */
        const notifyState = (isFullscreen) => {
            dotNetRef.invokeMethodAsync('OnFullscreenChanged', isFullscreen);
        };

        /** Reacts to browser fullscreenchange events while suppressing flicker during file-picker restore. */
        const onFullscreenChange = () => {
            const active = !!document.fullscreenElement;
            if (active) {
                pendingGestureRestore = false;
                restoreAfterFilePicker = false;
            }
            // While waiting to restore fullscreen after the OS file picker closed,
            // keep the app in its zero-overflow fullscreen layout so it doesn't flash.
            if (!active && (restoreAfterFilePicker || pendingGestureRestore)) {
                return;
            }
            notifyState(active);
        };

        /** Captures fullscreen state before clicks and executes deferred gesture-based restore if armed. */
        const onPointerDown = (e) => {
            // If Edge/Chrome blocked automatic fullscreen restore after the file picker,
            // restore it immediately on the user's very next click (unless clicking the exit button).
            if (pendingGestureRestore) {
                pendingGestureRestore = false;
                const toggleBtn = e.target instanceof Element
                    ? e.target.closest('[data-fullscreen-toggle]')
                    : null;
                if (toggleBtn) {
                    notifyState(false);
                    return;
                }
                if (!document.fullscreenElement) {
                    document.documentElement.requestFullscreen()
                        .then(() => notifyState(true))
                        .catch(() => notifyState(false));
                }
                return;
            }

            wasFullscreenOnPointerDown = !!document.fullscreenElement;
        };

        /** Completes deferred fullscreen restore on any non-Escape keypress. */
        const onKeyDown = (e) => {
            if (!pendingGestureRestore) return;
            pendingGestureRestore = false;

            if (e.key === 'Escape') {
                notifyState(false);
                return;
            }
            if (!document.fullscreenElement) {
                document.documentElement.requestFullscreen()
                    .then(() => notifyState(true))
                    .catch(() => notifyState(false));
            }
        };

        /** Detects clicks on HTML file inputs so we know to restore fullscreen when the OS dialog closes. */
        const onClick = (e) => {
            const target = e.target;
            if (target instanceof HTMLInputElement && target.type === 'file') {
                restoreAfterFilePicker = !!document.fullscreenElement || wasFullscreenOnPointerDown;
            }
        };

        /** Attempts immediate fullscreen re-entry; arms gesture-based restore if blocked by browser policy. */
        const tryRestoreFullscreen = () => {
            if (!restoreAfterFilePicker) return;
            restoreAfterFilePicker = false;
            wasFullscreenOnPointerDown = false;

            if (document.fullscreenElement) return;

            document.documentElement.requestFullscreen()
                .then(() => notifyState(true))
                .catch(() => {
                    // Edge/Chromium often revokes user activation after an OS file dialog;
                    // arm restore on the very next click/keypress while keeping fullscreen layout.
                    pendingGestureRestore = true;
                });
        };

        /** Restores fullscreen once the OS file picker finishes (file chosen or dialog cancelled). */
        const onFileInputDone = (e) => {
            const target = e.target;
            if (target instanceof HTMLInputElement && target.type === 'file') {
                tryRestoreFullscreen();
            }
        };

        document.addEventListener('fullscreenchange', onFullscreenChange);
        document.addEventListener('pointerdown', onPointerDown, true);
        document.addEventListener('keydown', onKeyDown, true);
        document.addEventListener('click', onClick, true);
        document.addEventListener('change', onFileInputDone, true);
        document.addEventListener('cancel', onFileInputDone, true);

        return {
            dispose() {
                document.removeEventListener('fullscreenchange', onFullscreenChange);
                document.removeEventListener('pointerdown', onPointerDown, true);
                document.removeEventListener('keydown', onKeyDown, true);
                document.removeEventListener('click', onClick, true);
                document.removeEventListener('change', onFileInputDone, true);
                document.removeEventListener('cancel', onFileInputDone, true);
            }
        };
    },

    /**
     * Enables or disables the browser `beforeunload` warning when unsent pending reviews exist.
     * @param {boolean} enabled True to prompt the user before closing or refreshing the tab.
     */
    setBeforeUnloadWarning(enabled) {
        if (enabled && !this._beforeUnloadHandler) {
            this._beforeUnloadHandler = (e) => {
                e.preventDefault();
                e.returnValue = '';
            };
            window.addEventListener('beforeunload', this._beforeUnloadHandler);
        } else if (!enabled && this._beforeUnloadHandler) {
            window.removeEventListener('beforeunload', this._beforeUnloadHandler);
            this._beforeUnloadHandler = null;
        }
    }
};
