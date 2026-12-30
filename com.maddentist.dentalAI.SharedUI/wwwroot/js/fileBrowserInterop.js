const FS_DB_NAME = 'dentalai-fs-db';
const FS_STORE_NAME = 'handles';
const FS_ROOT_KEY = 'radiographs-root';
const LAST_SUBPATH_KEY = 'dentalai-last-subpath';
const MAX_CACHED_BLOBS = 600;
const IMAGE_EXTENSIONS = new Set(['.png', '.jpg', '.jpeg', '.webp', '.bmp']);

function saveLastSubpath(path) {
    try {
        localStorage.setItem(LAST_SUBPATH_KEY, path || '');
    } catch {
        // Ignore storage errors
    }
}

function loadLastSubpath() {
    try {
        return localStorage.getItem(LAST_SUBPATH_KEY) || '';
    } catch {
        return '';
    }
}

let rootDirHandle = null;
const thumbnailCache = new Map(); // LRU Map<path, blobUrl>

function clearThumbnailBlobCache() {
    for (const url of thumbnailCache.values()) {
        if (url) URL.revokeObjectURL(url);
    }
    thumbnailCache.clear();
}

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

function openFsDb() {
    return new Promise((resolve, reject) => {
        const req = indexedDB.open(FS_DB_NAME, 1);
        req.onupgradeneeded = () => {
            if (!req.result.objectStoreNames.contains(FS_STORE_NAME)) {
                req.result.createObjectStore(FS_STORE_NAME);
            }
        };
        req.onsuccess = () => resolve(req.result);
        req.onerror = () => reject(req.error);
    });
}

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
        // IndexedDB persistence is best-effort
    }
}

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

function isImageName(name) {
    const dot = name.lastIndexOf('.');
    if (dot < 0) return false;
    return IMAGE_EXTENSIONS.has(name.slice(dot).toLowerCase());
}

async function resolveDirectory(relativePath) {
    if (!rootDirHandle) throw new Error('No folder selected.');
    let dir = rootDirHandle;
    const parts = relativePath ? relativePath.split('/').filter(Boolean) : [];
    for (const part of parts) {
        dir = await dir.getDirectoryHandle(part);
    }
    return { dir, parts };
}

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

async function listDirectory(relativePath) {
    const { dir, parts } = await resolveDirectory(relativePath);
    const entries = [];

    for await (const [name, handle] of dir.entries()) {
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
                // Skip metadata if unreadable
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

    entries.sort((a, b) => {
        if (a.isDirectory !== b.isDirectory) return a.isDirectory ? -1 : 1;
        return a.name.localeCompare(b.name, undefined, { numeric: true, sensitivity: 'base' });
    });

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
    isSupported() {
        return typeof window.showDirectoryPicker === 'function';
    },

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
                    // Subfolder was moved or deleted; fall back to root
                    saveLastSubpath('');
                }
            }
            return await listDirectory('');
        } catch {
            return null;
        }
    },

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

    async navigate(relativePath) {
        const target = relativePath || '';
        const result = await listDirectory(target);
        saveLastSubpath(result.path);
        return result;
    },

    async getThumbnailDataUrl(relativePath) {
        if (thumbnailCache.has(relativePath)) {
            const cached = thumbnailCache.get(relativePath);
            // Refresh LRU recency
            thumbnailCache.delete(relativePath);
            thumbnailCache.set(relativePath, cached);
            return cached;
        }

        try {
            const fileHandle = await resolveFile(relativePath);
            const file = await fileHandle.getFile();
            const bitmap = await createImageBitmap(file);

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

    observeThumbnails(container, dotNetRef) {
        if (!container) return null;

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

        const scan = () => {
            const nodes = container.querySelectorAll('[data-thumb-path]');
            for (const node of nodes) {
                if (!observed.has(node)) {
                    observed.add(node);
                    io.observe(node);
                }
            }
        };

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
