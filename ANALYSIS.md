# File Mind: code analysis (2026-12-16, main @ v0.97.0)

Measured on this PC against the live index: 16,542 files (12,605 images, 3,127 videos, 263 audio,
196 docs, 351 text), 16,538 embeddings of 768 float32 each, `data/index.db` 110 MB, thumbnails 377 MB.
Every number below with "ms" or "s" was measured, not estimated; estimates say so.

---

## 1. The launch rescan is the biggest cost in the product

`_settle()` in `app/main.py` runs `indexer.start()` for **every root on every launch**, which runs
`scan()` → a full `os.walk` of each root plus an `os.stat()` per file.

Measured on your roots:

| | |
|---|---|
| `os.walk` of `C:\Users\Tanzim\Desktop`, cold | **31.8 s**, 454,013 files, 53,233 dirs |
| the same with the current `SKIP_DIRS`, warm cache | 2.3 s, 211,840 files |
| with build/cache folders also skipped | 1.1 s, 88,074 files |
| `os.stat()` per file (what `scan()` adds on top) | 3.9 s per 40,000 → **~20 s for 212k files** |

So the first launch after a reboot spends roughly **40–50 s of background disk work** before it
settles, every time, to find almost nothing new. The top folders being walked are
`Comfyui Nunchaku` (94,723 files) and `Google Embedding` itself (56,805).

Four fixes, in order of value:

1. **Skip directory mtimes that have not changed.** Store `dir → mtime` in a table; if a directory's
   mtime is unchanged, skip its file loop entirely. Most of a library is untouched between launches,
   so a rescan becomes near-instant. This is the big one.
2. **Widen `SKIP_DIRS`** (`indexer.py:17`) with build and cache output: `bin`, `obj`, `dist`, `build`,
   `target`, `.next`, `.cache`, `.gradle`, `.vs`, `.idea`, `site-packages`, `.tox`, `.mypy_cache`,
   `.pytest_cache`, `.nuget`, `.cargo`, `.rustup`, `AppData`, `Pods`, `vendor`. Measured: 212k → 88k
   files, a **58% cut** with no behaviour change anyone would want.
3. **Use `os.scandir` and `entry.stat()`** instead of `os.walk` + `os.stat(p)`. The directory entry
   already carries the stat on Windows, so the second syscall is free. Measured ~2× (97 µs → 35 µs per file).
4. **Don't rescan at launch at all** — see §7, which is why the rescan is currently load-bearing.

Also in `_run()` (`indexer.py:327`): every index run re-checks the thumbnail name of every done
image and video — 15,725 rows, 127 ms of path hashing plus an `exists()` per mismatch. Harmless on
its own, but it runs on every launch too, and it found 0 mismatches here.

---

## 2. The vector cache is rebuilt from scratch far too often

`indexer.matrix()` reads every embedding out of SQLite and rebuilds a 48 MB matrix.

- **Measured: 169 ms per rebuild**, holding `_cache_lock` the whole time, so every concurrent search waits.
- `invalidate()` is called **every 4 seconds while indexing** (`COMMIT_SECONDS`), on every
  `drop_files()`, and after every scan.

So while a folder is being read, each search pays an extra 169 ms and they serialise behind one lock.

Fix: make the cache incremental. The indexer already holds the new vectors in memory when it writes
them, so append them to the matrix (grow by doubling) instead of dropping it. Keep the full rebuild
only for deletes, or handle deletes with a tombstone mask. Expected: 169 ms → ~0 on the common path.

For comparison, the ranking maths itself is **not** a problem at this size: matmul + median + full
argsort over 16.5k vectors is 3.3 ms. `argpartition` would make it 2.6 ms — not worth the change yet.
It becomes worth it past ~100k files.

---

## 3. `/api/files` has a fast path and a slow path, 20–40× apart

| request | measured |
|---|---|
| first page, no filters (fast path) | **6.6 ms** |
| page 10, offset 3000 | 6.8 ms |
| `kind=image` | 5.4 ms |
| `color=green` | **108.7 ms** |
| `source=whatsapp` | **195.0 ms** |
| `directory=…` | **260.5 ms** |
| `ids_only` over the whole library | 70.7 ms |

Two separate causes:

**`directory=` (260 ms)** registers a Python function `parent_dir()` and puts it in the `WHERE`
clause (`main.py:339`). SQLite then calls into Python once per row — 16.5k times for the `COUNT`,
again for the page. Fix: store a `dir` column (normcased `dirname`) with an index, set at insert.
That turns this into an index seek and also makes `/api/directories` a plain `GROUP BY`.

**`color` / `source` / `pattern` / smart spaces (109–195 ms)** fall into the branch at `main.py:397`,
which loads **every matching row** into Python, filters in a list comprehension, then re-queries the
page. It also reads the entire `proposed_names` table on each call (`main.py:426`). For `source` and
`pattern` the answer is derivable from the name alone, so a `source` column computed at index time
(invalidated by the existing `index_gen`) would move it into the fast path. For `color`, store the
dominant swatches as a short text column (`"green,forest"`) and match with `LIKE`, or precompute a
`file_colors(file_id, swatch)` table — then colour filtering is an index seek too.

---

## 4. Three endpoints recompute the whole library on every call

| endpoint | measured | why |
|---|---|---|
| `/api/facets` | **223 ms** | fetches all 16.5k rows in 19 chunks, then runs **14 separate full passes** in Python, one per predicate (`main.py:658`) |
| `/api/colors` | **246 ms** | `json.loads` of every `pal` blob, every call, no cache |
| `/api/name_groups` | **618 ms** | name signature of every row, no cache |

`/api/directories` and `/api/sources` already cache on `index_gen` and are **0.1 ms**. The pattern is
right there — apply it to colours and name groups. For facets, either count in one pass with 14
counters (14× fewer passes) or push the predicates into SQL as `COUNT(*) FILTER (WHERE …)`, which
SQLite does in one scan.

`RefreshFacetsAsync` fires seven of these at once; they run on threads but the GIL serialises the
Python work, so the sidebar refresh costs roughly their sum.

---

## 5. Thumbnail dimensions are read by opening every thumbnail

`_thumb_dims()` (`main.py:107`) opens each thumbnail with PIL to get its size.

- Measured: `_file_dict` × 300 rows = **77.9 ms cold vs 6.9 ms warm**. First page of a new view pays 10×.
- The `_dims` cache is an unbounded module-level dict, cleared only when `removal_epoch` changes.

Fix: store `tw`/`th` as columns when the thumbnail is made (`make_thumb` already has the image open).
Then the JSON comes straight from the row and the PIL open disappears entirely. The columns can be
backfilled by the existing `backfill_colors` pass.

---

## 6. UI thread work in WinUI

- **`TileVm.Thumb` calls `File.Exists` on the UI thread for every tile** (`TileVm.cs:117`). During a
  scroll burst that is 100+ synchronous stats on the thread that has to draw. Since the engine now
  reports `thumb` with each file, trust the row and let `BitmapImage` fail quietly instead, or cache
  the directory listing once (`os.scandir` of 16,264 thumbs takes 14 ms).
- **`DocumentText` reads a `.docx` off disk from a property getter** (`TileVm.cs:39`). A folder of Word
  files starts one unbounded read per realized tile with no cache and no cancellation.
- **The poll timer runs every 1.2 s forever** (`LibraryPage.xaml.cs:97`) even when nothing is indexing
  and the window is hidden in the tray — about 3,000 requests an hour, each waking the Python process.
  Back off to 5–10 s when `s.Running` is false and stop entirely when the window is not visible.
- `TileLayout.Compute` reallocates `Rect[_count]` and recomputes every tile on any item change. At
  16.5k tiles that is fine today (sub-millisecond), but it is O(n) per page append; masonry can
  continue from the stored column heights when items are only appended.
- 47 `async void` handlers and 50 silently-swallowed `catch` blocks. Most are deliberate UI handlers,
  but `async void` means an exception that escapes one of them lands in the app-level handler rather
  than where it happened.

---

## 7. Real bugs

1. **New files are never noticed while the app runs.** `WatchRoots` subscribes only to `Deleted` and
   `Renamed` (`LibraryPage.xaml.cs`), and `_checkMissing` only triggers `/api/reconcile`, which only
   prunes. Drop a photo into a watched folder and it does not appear until the app is restarted or
   the folder is re-indexed by hand. This is also the reason the expensive launch rescan exists —
   fix this and §1.4 becomes possible.
2. **`/api/reconcile` stats every file in every root** (`prune_missing`) — ~16.5k stats, roughly 1.6 s
   — and it is triggered by *any* delete or rename anywhere under a watched tree. A build running on
   the Desktop will fire it over and over.
3. **`FileSystemWatcher` on a 53k-directory tree will overflow its 8 KB buffer**, raise `Error`, and
   be torn down; the code then rebuilds it every 30 s. Set `InternalBufferSize` to 64 KB.
4. **The WAL is 63 MB against a 110 MB database.** Checkpoints are not completing, and every read has
   to consult that WAL. There is a reader in nearly every thread (`threading.local` connections that
   are never closed, plus a request every 1.2 s), so the passive auto-checkpoint rarely gets a clean
   window. Run `PRAGMA wal_checkpoint(TRUNCATE)` when the indexer goes idle.
5. **160 stale `desktop-session-*` token files** are sitting in `data/`, one per engine launch, each
   holding a valid-looking API token. `StorageInfo.Leftovers` only looks for *directories* with that
   name, so its cleanup never catches them. They are files.
6. `_label_cache` / `_tag_cache` are cleared by `_refresh_metadata()` from one thread while
   `_file_labels()` reads them on another. Under the GIL this will not corrupt anything, but a cache
   can be rebuilt mid-request and return a mix. Cheap to make atomic.

---

## 8. SQLite settings

`PRAGMA synchronous` is at the default `FULL`. In WAL mode `NORMAL` is the standard setting and is
durable against crashes (only a power loss can lose the last commits). Measured: **204 ms → 138 ms**
for 600 vector writes with 30 commits, a **33% faster write path** during indexing.

Also worth adding in `db.conn()`: `PRAGMA cache_size=-32000` (32 MB instead of 2 MB) and
`PRAGMA mmap_size=268435456`. Neither was measured here.

The `files_gen_*` triggers cost less than they look: 2,000 row updates take 59.6 ms with them and
30.6 ms without. Real, but not where the time goes — leave them alone.

---

## 9. What was done, and what it measured

All figures are the same machine, the same 17,000-file library, warm cache, best of three.

| change | before | after |
|---|---|---|
| `scan()`: `os.scandir` with the stat already in hand, one preload query, wider `SKIP_DIRS` | 10.8–14.5 s | **2.3 s** |
| Vector matrix after a few files are read | 169 ms, every 4 s | **6 ms** |
| `/api/files` with a folder filter (indexed `parent` column) | 260.5 ms | **11.2 ms** |
| `/api/facets` counted by SQLite instead of fourteen passes in Python | 223.4 ms | **34.4 ms** |
| `/api/colors` cached on the index generation | 246.3 ms | **0 ms** |
| `/api/name_groups` cached on the index generation | 617.9 ms | **0 ms** |
| A page of 300 tiles (`tw`/`th` columns, no thumbnails opened) | 77.9 ms | **6.7 ms** |
| Write-ahead log after indexing (checkpoint on idle) | 63 MB | **5 MB** |
| Launch to first tiles | 4,993 ms | **1,668 ms** |

Two one-off background passes fill the new columns on an existing library: preview sizes
(≈19 s for 16,000 files) and parent folders (≈3 s). They run after the first screen is up.

Also fixed: new files are now noticed while the app is running (the watcher only listened for
deletes and renames), its buffer was raised from 8 KB to 64 KB so a busy folder no longer
overruns it, the idle poll backed off from 1.2 s to 6 s, the per-tile `File.Exists` is gone,
and stale `desktop-session-*` files are counted and cleared by Storage (160 of them here).

### Still open

- The `source=` and colour filters still take the slow path (109–195 ms). Both want stored
  columns, which is a bigger change than the rest of this work.
- `/api/reconcile` stats every file in the library (~1.6 s) whenever one is deleted or renamed.
- `SKIP_DIRS` deliberately leaves out `build`, `dist`, `out`, `bin` and `target`: skipping them
  would save another half second but would hide a real render-output folder.
