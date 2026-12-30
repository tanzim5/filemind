import sqlite3
import tempfile
import unittest
from contextlib import closing
from pathlib import Path

from app import catalogue


class CatalogueTests(unittest.TestCase):
    def test_online_snapshot_and_retention(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "index.db"
            with closing(sqlite3.connect(path)) as c:
                c.executescript("PRAGMA journal_mode=WAL;CREATE TABLE t(x);INSERT INTO t VALUES(1);")
                catalogue.before_upgrade(path)
                catalogue.before_upgrade(path)
                self.assertFalse(catalogue.backup(path))
                saved, = path.parent.glob("backups/*.sqlite")
                c.executescript("DELETE FROM t;")
                with closing(sqlite3.connect(saved)) as other:
                    self.assertEqual(other.execute("SELECT x FROM t").fetchone(), (1,))
                    self.assertEqual(other.execute("PRAGMA integrity_check").fetchone(), ("ok",))
                for _ in range(4):
                    catalogue.backup(path, force=True)
                self.assertEqual(len(list(path.parent.glob("backups/*.sqlite"))), 3)

    def test_relink_is_atomic(self):
        with closing(sqlite3.connect(":memory:")) as c:
            c.executescript(r"""CREATE TABLE roots(id,path);CREATE TABLE files(id,path,parent,seq_json);
                CREATE TABLE dup_cache(x);CREATE TABLE discover_cache(x);
                INSERT INTO roots VALUES(1,'F:\media');
                INSERT INTO files VALUES(7,'F:\media\a.jpg','','{"dir":"F:\\media"}');
                INSERT INTO files VALUES(8,'F:\..\bad','','');""")
            with self.assertRaises(ValueError):
                catalogue.relink(c, "E:")
            self.assertEqual(c.execute("SELECT path FROM roots").fetchone()[0], r"F:\media")
            c.executescript("DELETE FROM files WHERE id=8;")
            catalogue.relink(c, "E:")
            self.assertEqual(c.execute("SELECT id,path,parent FROM files").fetchone(), (7, r"E:\media\a.jpg", r"e:\media"))
            self.assertIn("E:", c.execute("SELECT seq_json FROM files").fetchone()[0])
