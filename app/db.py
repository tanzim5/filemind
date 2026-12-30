import sqlite3
import threading
from pathlib import Path

import os

# FILEMIND_DATA lets a dev/test instance use its own index without touching the user's.
DATA_DIR = Path(os.environ.get("FILEMIND_DATA") or Path(__file__).resolve().parent.parent / "data")
DATA_DIR.mkdir(parents=True, exist_ok=True)
DB_PATH = DATA_DIR / "index.db"

_local = threading.local()

SCHEMA = """
CREATE TABLE IF NOT EXISTS roots (
    id INTEGER PRIMARY KEY,
    path TEXT UNIQUE NOT NULL,
    added REAL
);
CREATE TABLE IF NOT EXISTS files (
    id INTEGER PRIMARY KEY,
    root_id INTEGER NOT NULL,
    path TEXT UNIQUE NOT NULL,
    name TEXT NOT NULL,
    ext TEXT,
    kind TEXT,                -- image | video | audio | text | code | doc | other
    size INTEGER,
    mtime REAL,
    status TEXT DEFAULT 'pending',   -- pending | done | error | skipped
    error TEXT,
    embed_mode TEXT,          -- content | filename
    vec BLOB,                 -- float32, normalized
    thumb TEXT,
    cluster INTEGER,
    width INTEGER,
    height INTEGER,
    duration REAL,
    fps REAL,
    codec TEXT
);
CREATE INDEX IF NOT EXISTS idx_files_gallery ON files(status,mtime DESC,id,kind);
CREATE INDEX IF NOT EXISTS idx_files_root ON files(root_id);
CREATE INDEX IF NOT EXISTS idx_files_kind ON files(kind);

-- Staging layer: nothing here touches the real file system.
CREATE TABLE IF NOT EXISTS projects (
    id INTEGER PRIMARY KEY,
    name TEXT NOT NULL,
    created REAL
);
CREATE TABLE IF NOT EXISTS project_files (
    project_id INTEGER NOT NULL,
    file_id INTEGER NOT NULL,
    PRIMARY KEY (project_id, file_id)
);
CREATE TABLE IF NOT EXISTS proposed_names (
    file_id INTEGER PRIMARY KEY,
    new_name TEXT NOT NULL
);

-- Journal of real changes, used for undo.
CREATE TABLE IF NOT EXISTS commits (
    id INTEGER PRIMARY KEY,
    ts REAL,
    summary TEXT,
    undone INTEGER DEFAULT 0
);
CREATE TABLE IF NOT EXISTS commit_ops (
    id INTEGER PRIMARY KEY,
    commit_id INTEGER NOT NULL,
    file_id INTEGER,
    old_path TEXT NOT NULL,
    new_path TEXT NOT NULL
);
"""


def conn() -> sqlite3.Connection:
    c = getattr(_local, "c", None)
    if c is None:
        c = sqlite3.connect(DB_PATH, timeout=30)
        c.row_factory = sqlite3.Row
        c.execute("PRAGMA journal_mode=WAL")
        # NORMAL is the usual setting under WAL: a crash cannot corrupt the index, only a power
        # cut can lose the last few seconds of indexing, and writes are about a third faster.
        c.execute("PRAGMA synchronous=NORMAL")
        # Pages are read straight from the memory-mapped file, which every connection shares. The private
        # cache is per connection and there is one for each worker thread, so it stays small.
        c.execute("PRAGMA cache_size=-6000")
        c.execute("PRAGMA mmap_size=536870912")
        c.execute("PRAGMA temp_store=MEMORY")
        c.execute("PRAGMA foreign_keys=ON")
        _local.c = c
    return c


def init():
    conn().executescript(SCHEMA)
    cols = {r["name"] for r in conn().execute("PRAGMA table_info(files)")}
    if "snippet" not in cols:
        conn().execute("ALTER TABLE files ADD COLUMN snippet TEXT")
    if "dom" not in cols:
        conn().execute("ALTER TABLE files ADD COLUMN dom TEXT")      # dominant colour '#rrggbb'
    if "look" not in cols:
        conn().execute("ALTER TABLE files ADD COLUMN look TEXT")     # JSON: how pastel, dark, vivid... the picture is
    if "pal" not in cols:
        conn().execute("ALTER TABLE files ADD COLUMN pal TEXT")      # JSON {swatch: share of picture}
    for name, sql_type in (("width", "INTEGER"), ("height", "INTEGER"), ("duration", "REAL"),
                           ("fps", "REAL"), ("codec", "TEXT"), ("taken", "REAL")):
        if name not in cols:
            conn().execute(f"ALTER TABLE files ADD COLUMN {name} {sql_type}")
    conn().executescript("""
        CREATE TABLE IF NOT EXISTS smart_spaces (
            project_id INTEGER PRIMARY KEY,
            spec TEXT NOT NULL,
            query_vec BLOB
        );
        CREATE TABLE IF NOT EXISTS moments (
            file_id INTEGER NOT NULL,
            start REAL NOT NULL,
            end REAL NOT NULL,
            vec BLOB NOT NULL,
            size INTEGER NOT NULL,
            mtime REAL NOT NULL,
            PRIMARY KEY(file_id, start)
        );
        CREATE INDEX IF NOT EXISTS idx_moments_file ON moments(file_id);
        CREATE TABLE IF NOT EXISTS tags (
            name TEXT PRIMARY KEY COLLATE NOCASE,
            color TEXT NOT NULL DEFAULT '#8B5CF6',
            created REAL NOT NULL DEFAULT (strftime('%s','now'))
        );
        CREATE TABLE IF NOT EXISTS file_tags (
            file_id INTEGER NOT NULL,
            tag TEXT NOT NULL COLLATE NOCASE,
            PRIMARY KEY(file_id, tag)
        );
        CREATE INDEX IF NOT EXISTS idx_file_tags_tag ON file_tags(tag);
        CREATE TABLE IF NOT EXISTS file_keywords (          -- tags written into the file itself: the last ones, and which of them File Mind put there
            file_id INTEGER PRIMARY KEY,
            tags TEXT NOT NULL,
            mine TEXT NOT NULL,
            skipped TEXT
        );
        CREATE TABLE IF NOT EXISTS space_dismissals (
            project_id INTEGER NOT NULL,
            file_id INTEGER NOT NULL,
            PRIMARY KEY(project_id, file_id)
        );
        CREATE TABLE IF NOT EXISTS moment_runs (
            file_id INTEGER PRIMARY KEY,
            size INTEGER NOT NULL,
            mtime REAL NOT NULL,
            status TEXT NOT NULL,
            error TEXT
        );
        CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value TEXT);
        CREATE TABLE IF NOT EXISTS file_labels (
            file_id INTEGER PRIMARY KEY,
            label TEXT NOT NULL CHECK (label IN ('red','orange','yellow','green','blue','purple','grey'))
        );
        CREATE INDEX IF NOT EXISTS idx_file_labels_label ON file_labels(label);
        INSERT OR IGNORE INTO meta(key, value) VALUES ('index_gen', '0');
        CREATE TABLE IF NOT EXISTS discover_cache (id INTEGER PRIMARY KEY CHECK (id = 1), gen INTEGER, model_ready INTEGER, created REAL, groups TEXT, ids TEXT);
        CREATE TABLE IF NOT EXISTS dup_cache (id INTEGER PRIMARY KEY CHECK (id = 1), gen INTEGER, created REAL, result TEXT);
        CREATE INDEX IF NOT EXISTS idx_files_status_mtime ON files(status, mtime);
        CREATE INDEX IF NOT EXISTS idx_files_root_status ON files(root_id, status);
        CREATE INDEX IF NOT EXISTS idx_files_kind_status ON files(kind, status);
        -- Any change to what is indexed bumps a counter, so cached results (duplicates) know when they are out of date.
        CREATE TRIGGER IF NOT EXISTS files_gen_ins AFTER INSERT ON files
            BEGIN UPDATE meta SET value = value + 1 WHERE key = 'index_gen'; END;
        CREATE TRIGGER IF NOT EXISTS files_gen_del AFTER DELETE ON files
            BEGIN UPDATE meta SET value = value + 1 WHERE key = 'index_gen'; END;
        CREATE TRIGGER IF NOT EXISTS files_gen_display AFTER UPDATE OF name, kind, width, height ON files
            WHEN OLD.name IS NOT NEW.name OR OLD.kind IS NOT NEW.kind
                OR OLD.width IS NOT NEW.width OR OLD.height IS NOT NEW.height
            BEGIN UPDATE meta SET value = value + 1 WHERE key = 'index_gen'; END;
        CREATE TRIGGER IF NOT EXISTS files_gen_upd AFTER UPDATE OF path, size, mtime, thumb, status ON files
            BEGIN UPDATE meta SET value = value + 1 WHERE key = 'index_gen'; END;
    """)
    # Cached fingerprints, reused while the file is unchanged (hash_key = "size:mtime").
    for name, sql_type in (("sha256", "BLOB"), ("hash_key", "TEXT"), ("dh", "TEXT"), ("seq_json", "TEXT"), ("camera", "TEXT"), ("camera_key", "TEXT"), ("sharp", "REAL"), ("sharp_key", "TEXT"), ("ocr", "TEXT"), ("ocr_key", "TEXT"), ("prompt", "TEXT"), ("stack", "INTEGER"), ("wave", "TEXT")):
        if name not in cols:
            conn().execute(f"ALTER TABLE files ADD COLUMN {name} {sql_type}")
    for name, sql_type in (("tw", "INTEGER"), ("th", "INTEGER"), ("parent", "TEXT")):
        if name not in cols:
            conn().execute(f"ALTER TABLE files ADD COLUMN {name} {sql_type}")
    if "shown" not in {r["name"] for r in conn().execute("PRAGMA table_info(discover_cache)")}:
        conn().execute("ALTER TABLE discover_cache ADD COLUMN shown TEXT")       # the hide rules it was made under
    if "person" not in {r["name"] for r in conn().execute("PRAGMA table_info(projects)")}:
        conn().execute("ALTER TABLE projects ADD COLUMN person INTEGER NOT NULL DEFAULT 0")       # a space for the pictures of someone
    # What the user said about a project File Mind found by itself: another name, or not to show it.
    conn().execute("CREATE TABLE IF NOT EXISTS found_projects (key TEXT PRIMARY KEY, name TEXT, hidden INTEGER NOT NULL DEFAULT 0)")
    if "texture" not in cols:                       # 1 = a map of a 3D material, 0 = not, NULL = not looked at yet
        conn().execute("ALTER TABLE files ADD COLUMN texture INTEGER")
    conn().execute("CREATE INDEX IF NOT EXISTS idx_files_texture_new ON files(id) WHERE texture IS NULL AND kind='image'")
    conn().execute("""CREATE TRIGGER IF NOT EXISTS files_texture_moved AFTER UPDATE OF path ON files WHEN OLD.path IS NOT NEW.path
                      BEGIN UPDATE files SET texture=NULL WHERE id=NEW.id; END""")
    # Size order otherwise reads and sorts the full table, including pages containing vectors.
    conn().execute("CREATE INDEX IF NOT EXISTS idx_files_gallery_size ON files(status,size DESC,id,kind)")
    conn().execute("CREATE INDEX IF NOT EXISTS idx_files_gallery_name ON files(status,name COLLATE NOCASE,id)")
    conn().execute("CREATE INDEX IF NOT EXISTS idx_files_parent ON files(parent)")
    # Listing which files carry an embedding must not read the embeddings themselves (50 MB of them).
    conn().execute("CREATE INDEX IF NOT EXISTS idx_files_vec_present ON files(id) WHERE status='done' AND vec IS NOT NULL")
    # Avoid scanning every embedding-bearing row when few files have OCR text.
    conn().execute("CREATE INDEX IF NOT EXISTS idx_files_ocr_present ON files(id) WHERE status='done' AND ocr IS NOT NULL AND ocr != ''")
    conn().execute("CREATE INDEX IF NOT EXISTS idx_files_prompt_present ON files(id) WHERE status='done' AND prompt IS NOT NULL AND prompt != ''")
    conn().execute("CREATE INDEX IF NOT EXISTS idx_files_wave_new ON files(id) WHERE wave IS NULL AND kind='audio'")
    conn().execute("CREATE INDEX IF NOT EXISTS idx_files_stack ON files(id, stack) WHERE stack IS NOT NULL")
    conn().commit()


def checkpoint() -> None:
    """Folds the write-ahead log back into the database. Without this it grows without limit while
    the app keeps a reader open, and every read then has to consult it."""
    try:
        conn().execute("PRAGMA wal_checkpoint(TRUNCATE)")
    except sqlite3.Error:
        pass
