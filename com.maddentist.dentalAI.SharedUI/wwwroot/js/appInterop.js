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
    }
};
