/**
 * @file fileBrowserInterop.js
 * WebAssembly folder browser engine built on the File System Access API (`window.showDirectoryPicker`),
 * IndexedDB handle persistence, LRU object-URL thumbnail caching, and viewport IntersectionObserver
 * tracking (used on both WebAssembly and WinUI to mount/unmount thumbnail `<img>` tags on scroll).
 */

/** IndexedDB database name storing the user's authorized FileSystemDirectoryHandle. */
const FS_DB_NAME = 'dentalai-fs-db';

/** Object store name holding directory handles. */
const FS_STORE_NAME = 'handles';

/** Primary key for the remembered root radiograph folder handle. */
const FS_ROOT_KEY = 'radiographs-root';

/** localStorage key remembering the last subfolder navigated to inside the authorized root. */
const LAST_SUBPATH_KEY = 'dentalai-last-subpath';

/** Upper bound on cached compressed JPEG blob URLs (~8 KB each) before oldest URLs are revoked. */
const MAX_CACHED_BLOBS = 600;

/** Lowercase file extensions recognized as panoramic radiograph images. */
const IMAGE_EXTENSIONS = new Set(['.png', '.jpg', '.jpeg', '.webp', '.bmp']);

/**
 * Persists the current relative subfolder path inside localStorage so reopening the dialog
 * returns directly to the last folder visited.
 * @param {string} path Root-relative slash-delimited subfolder path.
 */
function saveLastSubpath(path) {
    try {
        localStorage.setItem(LAST_SUBPATH_KEY, path || '');
    } catch {
        // Ignore storage errors.
    }
}

/**
 * Reads the previously saved relative subfolder path from localStorage.
 * @returns {string}
 */
function loadLastSubpath() {
    try {
        return localStorage.getItem(LAST_SUBPATH_KEY) || '';
    } catch {
        return '';
    }
}

/** Currently active FileSystemDirectoryHandle chosen by the user. */
let rootDirHandle = null;

/** LRU cache mapping relative image path -> `blob:` object URL (insertion order tracks recency). */
const thumbnailCache = new Map();

/**
 * Revokes all cached `blob:` URLs to free native browser memory when switching root folders.
 */
function clearThumbnailBlobCache() {
    for (const url of thumbnailCache.values()) {
        if (url) URL.revokeObjectURL(url);
    }
    thumbnailCache.clear();
}

/**
 * Inserts or promotes a thumbnail `blob:` URL in the LRU cache and revokes evicted entries.
 * @param {string} path Relative image path.
 * @param {string} url Object URL created via `URL.createObjectURL`.
 */
function putThumbnailBlob(path, url) {
    if (thumbnailCache.has(path)) {
        thumbnailCache.delete(path);
    }
    thumbnailCache.set(path, url);

    while (thumbnailCache.size > MAX_CACHED_BLOBS) {
        const oldestKey = thumbnailCache.keys().next().value;
        const oldestUrl = thumbnailCache.get(oldestKey);
        thumbnailCache.delete(oldestKey);
        if (oldestUrl) URL.revokeObjectURL(oldestUrl);
    }
}

/** Cached open IndexedDB connection promise for File System Access directory handles. */
let fsDbPromise = null;

/**
 * Opens (and caches) the IndexedDB database storing File System Access API directory handles.
 * Resets automatically on close or cross-tab versionchange to avoid leaking handles.
 * @returns {Promise<IDBDatabase>}
 */
function openFsDb() {
    if (fsDbPromise) return fsDbPromise;

    fsDbPromise = new Promise((resolve, reject) => {
        const req = indexedDB.open(FS_DB_NAME, 1);
        req.onupgradeneeded = () => {
            if (!req.result.objectStoreNames.contains(FS_STORE_NAME)) {
                req.result.createObjectStore(FS_STORE_NAME);
            }
        };
        req.onsuccess = () => {
            const db = req.result;
            db.onversionchange = () => {
                db.close();
                fsDbPromise = null;
            };
            db.onclose = () => {
                fsDbPromise = null;
            };
            resolve(db);
        };
        req.onerror = () => {
            fsDbPromise = null;
            reject(req.error);
        };
    });

    return fsDbPromise;
}

/**
 * Persists a FileSystemDirectoryHandle in IndexedDB so the user only picks their root folder once.
 * @param {FileSystemDirectoryHandle} handle
 */
async function saveRootHandle(handle) {
    try {
        const db = await openFsDb();
        await new Promise((resolve, reject) => {
            const tx = db.transaction(FS_STORE_NAME, 'readwrite');
            tx.objectStore(FS_STORE_NAME).put(handle, FS_ROOT_KEY);
            tx.oncomplete = () => resolve();
            tx.onerror = () => reject(tx.error);
        });
    } catch {
        // IndexedDB persistence is best-effort.
    }
}

/**
 * Loads the previously persisted FileSystemDirectoryHandle from IndexedDB, or null if none exists.
 * @returns {Promise<FileSystemDirectoryHandle|null>}
 */
async function loadSavedRootHandle() {
    try {
        const db = await openFsDb();
        return await new Promise((resolve, reject) => {
            const tx = db.transaction(FS_STORE_NAME, 'readonly');
            const req = tx.objectStore(FS_STORE_NAME).get(FS_ROOT_KEY);
            req.onsuccess = () => resolve(req.result || null);
            req.onerror = () => reject(req.error);
        });
    } catch {
        return null;
    }
}

/**
 * Checks whether a filename has a supported radiograph image extension.
 * @param {string} name File name with extension.
 * @returns {boolean}
 */
function isImageName(name) {
    const dot = name.lastIndexOf('.');
    if (dot < 0) return false;
    return IMAGE_EXTENSIONS.has(name.slice(dot).toLowerCase());
}

/**
 * Walks down `rootDirHandle` along a slash-separated relative path to resolve a directory handle.
 * @param {string} relativePath Relative subfolder path (empty string for root).
 * @returns {Promise<{ dir: FileSystemDirectoryHandle, parts: string[] }>}
 */
async function resolveDirectory(relativePath) {
    if (!rootDirHandle) throw new Error('No folder selected.');
    let dir = rootDirHandle;
    const parts = relativePath ? relativePath.split('/').filter(Boolean) : [];
    for (const part of parts) {
        dir = await dir.getDirectoryHandle(part);
    }
    return { dir, parts };
}

/**
 * Walks down `rootDirHandle` to resolve a specific FileSystemFileHandle by relative path.
 * @param {string} relativePath Relative path ending with the filename.
 * @returns {Promise<FileSystemFileHandle>}
 */
async function resolveFile(relativePath) {
    if (!rootDirHandle) throw new Error('No folder selected.');
    const parts = relativePath.split('/').filter(Boolean);
    const fileName = parts.pop();
    let dir = rootDirHandle;
    for (const part of parts) {
        dir = await dir.getDirectoryHandle(part);
    }
    return await dir.getFileHandle(fileName);
}

/**
 * Enumerates subfolders and supported radiograph images in a directory, sorts them naturally
 * (directories first, then numeric-aware filename order), and constructs breadcrumb navigation data.
 * @param {string} relativePath Root-relative subfolder path.
 * @returns {Promise<object>} Snapshot matching C# `BrowserLocation`.
 */
async function listDirectory(relativePath) {
    const { dir, parts } = await resolveDirectory(relativePath);
    const entries = [];

    for await (const [name, handle] of dir.entries()) {
        // Skip hidden dotfiles and system metadata entries.
        if (name.startsWith('.')) continue;
        const entryPath = parts.length > 0 ? `${parts.join('/')}/${name}` : name;

        if (handle.kind === 'directory') {
            entries.push({
                name,
                path: entryPath,
                isDirectory: true,
                sizeBytes: null,
                lastModified: null
            });
        } else if (handle.kind === 'file' && isImageName(name)) {
            let sizeBytes = null;
            let lastModified = null;
            try {
                const file = await handle.getFile();
                sizeBytes = file.size;
                lastModified = new Date(file.lastModified).toISOString();
            } catch {
                // Skip metadata if unreadable.
            }
            entries.push({
                name,
                path: entryPath,
                isDirectory: false,
                sizeBytes,
                lastModified
            });
        }
    }

    // Sort directories before files, using natural numeric collation (e.g., train_2 before train_10).
    entries.sort((a, b) => {
        if (a.isDirectory !== b.isDirectory) return a.isDirectory ? -1 : 1;
        return a.name.localeCompare(b.name, undefined, { numeric: true, sensitivity: 'base' });
    });

    // Build clickable breadcrumb trail starting from the root folder name.
    const breadcrumbs = [{ label: rootDirHandle.name, path: '' }];
    let acc = '';
    for (const part of parts) {
        acc = acc ? `${acc}/${part}` : part;
        breadcrumbs.push({ label: part, path: acc });
    }

    const parentPath = parts.length > 0 ? parts.slice(0, -1).join('/') : null;

    return {
        displayName: parts.length > 0 ? parts[parts.length - 1] : rootDirHandle.name,
        path: parts.join('/'),
        breadcrumbs,
        entries,
        canGoUp: parts.length > 0,
        parentPath
    };
}

window.fileBrowserInterop = {
    /**
     * Returns true if the browser implements the File System Access API (`showDirectoryPicker`).
     * @returns {boolean}
     */
    isSupported() {
        return typeof window.showDirectoryPicker === 'function';
    },

    /**
     * Restores the previously authorized root folder handle from IndexedDB, verifies read
     * permission, and reopens the last visited subfolder (falling back to root if moved).
     * @returns {Promise<object|null>}
     */
    async tryRestoreRoot() {
        if (!this.isSupported()) return null;

        if (!rootDirHandle) {
            rootDirHandle = await loadSavedRootHandle();
        }
        if (!rootDirHandle) return null;

        try {
            let perm = await rootDirHandle.queryPermission({ mode: 'read' });
            if (perm !== 'granted') {
                perm = await rootDirHandle.requestPermission({ mode: 'read' });
            }
            if (perm !== 'granted') return null;

            const savedSubpath = loadLastSubpath();
            if (savedSubpath) {
                try {
                    return await listDirectory(savedSubpath);
                } catch {
                    // Subfolder was moved or deleted; fall back cleanly to the root folder.
                    saveLastSubpath('');
                }
            }
            return await listDirectory('');
        } catch {
            return null;
        }
    },

    /**
     * Opens the browser's native directory picker to authorize a new root radiograph folder,
     * persists the handle, clears stale thumbnail blobs, and returns the root listing.
     * @returns {Promise<object|null>}
     */
    async chooseRootFolder() {
        if (!this.isSupported()) return null;

        try {
            rootDirHandle = await window.showDirectoryPicker({ mode: 'read' });
            clearThumbnailBlobCache();
            await saveRootHandle(rootDirHandle);
            saveLastSubpath('');
            return await listDirectory('');
        } catch (err) {
            if (err && err.name === 'AbortError') return null;
            throw err;
        }
    },

    /**
     * Navigates to a relative folder path within the authorized root and saves it as the last location.
     * @param {string} relativePath Target subfolder path.
     * @returns {Promise<object>}
     */
    async navigate(relativePath) {
        const target = relativePath || '';
        const result = await listDirectory(target);
        saveLastSubpath(result.path);
        return result;
    },

    /**
     * Generates (or returns from LRU cache) a compact 240px JPEG thumbnail `blob:` URL for a
     * radiograph file, immediately closing the decoded ImageBitmap to keep memory low.
     * @param {string} relativePath Root-relative image path.
     * @returns {Promise<string|null>}
     */
    async getThumbnailDataUrl(relativePath) {
        if (thumbnailCache.has(relativePath)) {
            const cached = thumbnailCache.get(relativePath);
            // Promote entry to most-recently-used position.
            thumbnailCache.delete(relativePath);
            thumbnailCache.set(relativePath, cached);
            return cached;
        }

        try {
            const fileHandle = await resolveFile(relativePath);
            const file = await fileHandle.getFile();
            const bitmap = await createImageBitmap(file);

            // Downscale proportionally so the longest side is at most 240px.
            const maxDim = 240;
            const scale = Math.min(1, maxDim / Math.max(bitmap.width, bitmap.height));
            const w = Math.max(1, Math.round(bitmap.width * scale));
            const h = Math.max(1, Math.round(bitmap.height * scale));

            const canvas = document.createElement('canvas');
            canvas.width = w;
            canvas.height = h;
            canvas.getContext('2d').drawImage(bitmap, 0, 0, w, h);
            bitmap.close();

            const blob = await new Promise((resolve) => canvas.toBlob(resolve, 'image/jpeg', 0.78));
            if (!blob) return null;

            const url = URL.createObjectURL(blob);
            putThumbnailBlob(relativePath, url);
            return url;
        } catch {
            return null;
        }
    },

    /**
     * Reads the full raw bytes of a radiograph file from the authorized folder handle.
     * @param {string} relativePath Root-relative image path.
     * @returns {Promise<{fileName: string, contentType: string, bytes: Uint8Array, sourcePath: string}>}
     */
    async readImage(relativePath) {
        const fileHandle = await resolveFile(relativePath);
        const file = await fileHandle.getFile();
        const bytes = new Uint8Array(await file.arrayBuffer());
        return {
            fileName: file.name,
            contentType: file.type || 'image/png',
            bytes,
            sourcePath: relativePath
        };
    },

    /**
     * Attaches an IntersectionObserver + MutationObserver to the scrollable browser grid so Blazor
     * receives batched `OnThumbnailsVisibilityChanged(entered, left)` notifications.
     * This lets Blazor decode only visible thumbnails (with a 320px preload margin) and unmount
     * off-screen `<img>` tags to reclaim GPU bitmap memory in large folders (500+ X-rays).
     * @param {HTMLElement} container Scrollable `.browser-body` element.
     * @param {object} dotNetRef Blazor reference to `RadiographBrowserDialog`.
     * @returns {{ dispose: () => void }|null}
     */
    observeThumbnails(container, dotNetRef) {
        if (!container) return null;

        /** Tracks DOM cards already registered with the IntersectionObserver. */
        const observed = new WeakSet();

        const io = new IntersectionObserver((entries) => {
            const entered = [];
            const left = [];

            for (const entry of entries) {
                const path = entry.target.getAttribute('data-thumb-path');
                if (!path) continue;
                if (entry.isIntersecting) {
                    entered.push(path);
                } else {
                    left.push(path);
                }
            }

            if (entered.length > 0 || left.length > 0) {
                dotNetRef.invokeMethodAsync('OnThumbnailsVisibilityChanged', entered, left).catch(() => {});
            }
        }, {
            root: container,
            rootMargin: '320px 0px',
            threshold: 0.01
        });

        /** Scans the grid for newly rendered `[data-thumb-path]` cards and starts observing them. */
        const scan = () => {
            const nodes = container.querySelectorAll('[data-thumb-path]');
            for (const node of nodes) {
                if (!observed.has(node)) {
                    observed.add(node);
                    io.observe(node);
                }
            }
        };

        // Re-scan automatically whenever Blazor navigates folders or filters the grid.
        const mo = new MutationObserver(scan);
        mo.observe(container, { childList: true, subtree: true });
        scan();

        return {
            dispose() {
                mo.disconnect();
                io.disconnect();
            }
        };
    }
};
