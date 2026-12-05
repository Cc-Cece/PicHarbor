// IndexedDB metadata cache for default "all" gallery view (instant refresh).
// Stores lightweight item metadata only (never image/video binaries).
// All errors degrade silently so gallery usage is never interrupted.

const DB_NAME = "picharbor-gallery-cache";
const DB_VERSION = 1;
const STORE_NAME = "catalogs";
const CACHE_SCHEMA_VERSION = 1;

let dbPromise = null;

function buildCacheKey(libraryId, sort, desc) {
  return `${String(libraryId || "")}::${String(sort || "captured")}::${desc ? "desc" : "asc"}`;
}

function openDb() {
  if (typeof indexedDB === "undefined") return Promise.resolve(null);
  if (dbPromise) return dbPromise;

  dbPromise = new Promise((resolve) => {
    try {
      const req = indexedDB.open(DB_NAME, DB_VERSION);
      req.onupgradeneeded = () => {
        const db = req.result;
        if (!db.objectStoreNames.contains(STORE_NAME)) {
          const os = db.createObjectStore(STORE_NAME, { keyPath: "cacheKey" });
          os.createIndex("byLibrary", "libraryId", { unique: false });
        }
      };
      req.onsuccess = () => {
        const db = req.result;
        db.onversionchange = () => {
          try { db.close(); } catch (_) {}
          dbPromise = null;
        };
        resolve(db);
      };
      req.onerror = () => {
        dbPromise = null;
        resolve(null);
      };
      req.onblocked = () => {
        dbPromise = null;
        resolve(null);
      };
    } catch (_) {
      dbPromise = null;
      resolve(null);
    }
  });
  return dbPromise;
}

function projectItem(it) {
  return {
    id: it.id,
    rootId: it.rootId,
    archiveRoot: it.archiveRoot || "",
    selectionKey: it.selectionKey,
    relativePath: it.relativePath,
    fileName: it.fileName,
    mediaType: it.mediaType,
    capturedAt: it.capturedAt || null,
    takenAt: it.takenAt || "1970-01-01T00:00:00Z",
    sizeBytes: it.sizeBytes || 0,
    sizeText: it.sizeText || "",
    cameraModel: it.cameraModel || "",
    deviceName: it.deviceName || "",
    gpsCoordinates: it.gpsCoordinates || "",
    isLivePhoto: Boolean(it.isLivePhoto),
    liveVideo: it.liveVideo || null,
    isVideo: Boolean(it.isVideo),
    isOffline: Boolean(it.isOffline),
    availability: it.availability || (it.isOffline ? "offline" : "available"),
    format: it.format || "",
    width: it.width || 4032,
    height: it.height || 3024,
    thumbUrl: it.thumbUrl || "",
    url: it.url || ""
  };
}

function isValidRecord(rec, expectedKey) {
  if (!rec || typeof rec !== "object") return false;
  if (rec.cacheKey !== expectedKey) return false;
  if (rec.schemaVersion !== CACHE_SCHEMA_VERSION) return false;
  if (typeof rec.catalogVersion !== "string" || !rec.catalogVersion) return false;
  if (!Array.isArray(rec.items)) return false;
  if (typeof rec.totalCount !== "number" || !Number.isFinite(rec.totalCount)) return false;
  return true;
}

export async function getGalleryCache(libraryId, sort, desc) {
  if (!libraryId) return null;
  const cacheKey = buildCacheKey(libraryId, sort, desc);
  try {
    const db = await openDb();
    if (!db) return null;
    return await new Promise((resolve) => {
      try {
        const tx = db.transaction(STORE_NAME, "readonly");
        const req = tx.objectStore(STORE_NAME).get(cacheKey);
        req.onsuccess = () => {
          const rec = req.result;
          if (!isValidRecord(rec, cacheKey)) {
            if (rec) {
              // Corrupted or incompatible schema: drop silently
              deleteGalleryCacheKey(db, cacheKey);
            }
            resolve(null);
            return;
          }
          resolve(rec);
        };
        req.onerror = () => resolve(null);
      } catch (_) {
        resolve(null);
      }
    });
  } catch (_) {
    return null;
  }
}

function deleteGalleryCacheKey(db, cacheKey) {
  try {
    const tx = db.transaction(STORE_NAME, "readwrite");
    tx.objectStore(STORE_NAME).delete(cacheKey);
  } catch (_) {}
}

export async function putGalleryCache(libraryId, sort, desc, payload) {
  if (!libraryId || !payload?.catalogVersion || !Array.isArray(payload.items)) return false;
  const cacheKey = buildCacheKey(libraryId, sort, desc);
  try {
    const db = await openDb();
    if (!db) return false;
    const record = {
      cacheKey,
      schemaVersion: CACHE_SCHEMA_VERSION,
      libraryId: String(libraryId),
      sort: String(sort || "captured"),
      desc: Boolean(desc),
      catalogVersion: String(payload.catalogVersion),
      totalCount: Number(payload.totalCount ?? payload.items.length),
      cameraModels: Array.isArray(payload.cameraModels) ? payload.cameraModels : [],
      offlineRoots: Array.isArray(payload.offlineRoots) ? payload.offlineRoots : [],
      archiveInaccessible: Boolean(payload.archiveInaccessible),
      fromCachedCatalog: Boolean(payload.fromCachedCatalog),
      savedAt: Date.now(),
      items: payload.items.map(projectItem)
    };
    return await new Promise((resolve) => {
      try {
        const tx = db.transaction(STORE_NAME, "readwrite");
        tx.objectStore(STORE_NAME).put(record);
        tx.oncomplete = () => resolve(true);
        tx.onerror = () => resolve(false);
        tx.onabort = () => resolve(false);
      } catch (_) {
        resolve(false);
      }
    });
  } catch (_) {
    return false;
  }
}

export async function clearGalleryCacheForRoot(libraryId) {
  if (!libraryId) return;
  try {
    const db = await openDb();
    if (!db) return;
    await new Promise((resolve) => {
      try {
        const tx = db.transaction(STORE_NAME, "readwrite");
        const os = tx.objectStore(STORE_NAME);
        const idx = os.index("byLibrary");
        const range = IDBKeyRange.only(String(libraryId));
        const req = idx.openCursor(range);
        req.onsuccess = () => {
          const cursor = req.result;
          if (cursor) {
            cursor.delete();
            cursor.continue();
          }
        };
        tx.oncomplete = () => resolve();
        tx.onerror = () => resolve();
        tx.onabort = () => resolve();
      } catch (_) {
        resolve();
      }
    });
  } catch (_) {}
}

export async function clearAllGalleryCache() {
  try {
    const db = await openDb();
    if (!db) return;
    await new Promise((resolve) => {
      try {
        const tx = db.transaction(STORE_NAME, "readwrite");
        tx.objectStore(STORE_NAME).clear();
        tx.oncomplete = () => resolve();
        tx.onerror = () => resolve();
        tx.onabort = () => resolve();
      } catch (_) {
        resolve();
      }
    });
  } catch (_) {}
}
