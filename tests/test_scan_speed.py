"""The folder scanner: what it registers, what it skips, and the columns the gallery reads."""
import os
import tempfile
import time
import unittest
from pathlib import Path

os.environ.setdefault("FILEMIND_DATA", tempfile.mkdtemp())

from app import db, indexer  # noqa: E402


def write(path: Path, size: int = 8192):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(b"x" * size)
    return path


class ScanTests(unittest.TestCase):
    def setUp(self):
        db.init()
        self.c = db.conn()
        self.root = Path(tempfile.mkdtemp())
        self.c.execute("INSERT INTO roots(path, added) VALUES(?,?)", (str(self.root), time.time()))
        self.c.commit()
        self.rid = self.c.execute("SELECT id FROM roots WHERE path=?", (str(self.root),)).fetchone()["id"]

    def tearDown(self):
        indexer.drop_files(self.c, "root_id=?", (self.rid,))
        self.c.execute("DELETE FROM roots WHERE id=?", (self.rid,))
        self.c.commit()

    def paths(self):
        return {r["path"] for r in self.c.execute("SELECT path FROM files WHERE root_id=?", (self.rid,))}

    def test_registers_media_and_skips_build_output(self):
        write(self.root / "holiday.jpg")
        write(self.root / "trip" / "clip.mp4")
        write(self.root / "node_modules" / "pkg" / "logo.jpg")
        write(self.root / "env" / "Lib" / "site-packages" / "icon.png")
        write(self.root / ".cache" / "icon.png")
        write(self.root / "renders" / "out" / "frame.png")       # a person's own output folder stays
        write(self.root / "app" / "_internal" / "logo.png")      # what a packaged app ships with
        write(self.root / "lib" / "numpy-2.5.3.dist-info" / "sample.png")
        write(self.root / "proj" / "obj" / "Release" / "icon.png")
        write(self.root / "notes.zip")
        write(self.root / "tiny.jpg", 10)
        indexer.scan(self.rid, str(self.root))
        found = {Path(p).name for p in self.paths()}
        self.assertEqual(found, {"holiday.jpg", "clip.mp4", "frame.png"})

    def test_parent_folder_is_stored_for_the_folder_filter(self):
        write(self.root / "trip" / "clip.mp4")
        indexer.scan(self.rid, str(self.root))
        row = self.c.execute("SELECT path, parent FROM files WHERE root_id=?", (self.rid,)).fetchone()
        self.assertEqual(row["parent"], os.path.normcase(str(self.root / "trip")))
        self.assertEqual(row["parent"], os.path.normcase(os.path.dirname(row["path"])))

    def test_a_changed_file_is_read_again_and_a_removed_one_is_dropped(self):
        a, b = write(self.root / "a.jpg"), write(self.root / "b.jpg")
        indexer.scan(self.rid, str(self.root))
        self.c.execute("UPDATE files SET status='done', vec=X'00', tw=100, th=50 WHERE root_id=?", (self.rid,))
        self.c.commit()
        write(a, 9000)                                   # same name, different size
        os.utime(a, (time.time(), time.time()))
        b.unlink()
        indexer.scan(self.rid, str(self.root))
        rows = {Path(r["path"]).name: r for r in
                self.c.execute("SELECT path, status, vec, tw FROM files WHERE root_id=?", (self.rid,))}
        self.assertEqual(set(rows), {"a.jpg"})
        self.assertEqual(rows["a.jpg"]["status"], "pending")
        self.assertIsNone(rows["a.jpg"]["vec"])
        self.assertIsNone(rows["a.jpg"]["tw"])           # the old preview size must not be reused

    def test_an_unreadable_folder_does_not_drop_its_files(self):
        write(self.root / "keep" / "a.jpg")
        indexer.scan(self.rid, str(self.root))
        self.assertEqual(len(self.paths()), 1)
        skipped = []
        original = indexer.os.scandir

        def refuse(path):
            if Path(path).name == "keep":
                raise PermissionError(13, "denied", str(path))
            return original(path)

        indexer.os.scandir = refuse
        try:
            indexer.scan(self.rid, str(self.root))
        finally:
            indexer.os.scandir = original
        self.assertEqual(len(self.paths()), 1, "files under a folder we could not open must be kept")


if __name__ == "__main__":
    unittest.main()
