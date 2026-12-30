const ANNOTATIONS_DB_NAME = 'dentalai-annotations-db';
const ANNOTATIONS_STORE_NAME = 'records';
const ANNOTATIONS_IMAGE_STORE_NAME = 'images';

function openAnnotationsDb() {
    return new Promise((resolve, reject) => {
        const req = indexedDB.open(ANNOTATIONS_DB_NAME, 2);
        req.onupgradeneeded = () => {
            if (!req.result.objectStoreNames.contains(ANNOTATIONS_STORE_NAME)) {
                req.result.createObjectStore(ANNOTATIONS_STORE_NAME);
            }
            if (!req.result.objectStoreNames.contains(ANNOTATIONS_IMAGE_STORE_NAME)) {
                req.result.createObjectStore(ANNOTATIONS_IMAGE_STORE_NAME);
            }
        };
        req.onsuccess = () => resolve(req.result);
        req.onerror = () => reject(req.error);
    });
}

window.appInterop = {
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

    async saveAnnotationRecord(imageHash, json, fileName) {
        const db = await openAnnotationsDb();
        await new Promise((resolve, reject) => {
            const tx = db.transaction([ANNOTATIONS_STORE_NAME, ANNOTATIONS_IMAGE_STORE_NAME], 'readwrite');
            tx.objectStore(ANNOTATIONS_STORE_NAME).put(json, imageHash);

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

    getSetting(key) {
        try {
            return localStorage.getItem(key);
        } catch {
            return null;
        }
    },

    setSetting(key, value) {
        try {
            localStorage.setItem(key, value);
        } catch {
            // Ignore storage errors
        }
    },

    isFullscreen() {
        return !!document.fullscreenElement;
    },

    async toggleFullscreen() {
        if (!document.fullscreenElement) {
            await document.documentElement.requestFullscreen();
            return true;
        }
        await document.exitFullscreen();
        return false;
    },

    registerFullscreenListener(dotNetRef) {
        let wasFullscreenOnPointerDown = false;
        let restoreAfterFilePicker = false;
        let pendingGestureRestore = false;

        const notifyState = (isFullscreen) => {
            dotNetRef.invokeMethodAsync('OnFullscreenChanged', isFullscreen);
        };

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

        const onPointerDown = (e) => {
            // If Edge blocked automatic fullscreen restore after the file picker,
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

        const onClick = (e) => {
            const target = e.target;
            if (target instanceof HTMLInputElement && target.type === 'file') {
                restoreAfterFilePicker = !!document.fullscreenElement || wasFullscreenOnPointerDown;
            }
        };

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
