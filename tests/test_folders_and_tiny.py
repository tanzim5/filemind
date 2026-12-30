"""The Folders page's idea of what is being worked on, and the tiny pictures behind the gallery."""
import os
import tempfile
import time
import unittest
from unittest.mock import patch

os.environ.setdefault("FILEMIND_DATA", tempfile.mkdtemp())

import numpy as np  # noqa: E402
from PIL import Image  # noqa: E402

from app import db, extract, folders, tiny  # noqa: E402

DAY = 86400


@unittest.skipUnless("tmp" in str(db.DATA_DIR).lower() or "temp" in str(db.DATA_DIR).lower(), "needs its own empty data folder")
class FolderTests(unittest.TestCase):
    def setUp(self):
        db.init()
        db.conn().execute("DELETE FROM files")
        db.conn().commit()
        folders._state.update(key=None, cards=[])

    def cards(self, *rows, opened=None):
        scan = lambda: [{"path": p, "files": len(w), "covers": [], "latest": max(w), "_when": w} for p, w in rows]  # noqa: E731
        with patch.object(folders.opened, "times", return_value=opened or {}), patch.object(folders.leftout, "overview", return_value={"suggested": []}):
            return {os.path.basename(g["path"]): g for g in folders.cards(None, "", scan)}

    def test_work_over_several_days_counts_and_a_big_download_does_not(self):
        now = time.time()
        got = self.cards((r"C:\w\film", [now - d * DAY - 60 * n for d in (0, 1, 2, 4) for n in range(5)]), (r"C:\w\pack", [now - 30 * DAY + n for n in range(900)]))
        self.assertTrue(got["film"]["now"])
        self.assertFalse(got["pack"]["now"])
        self.assertGreater(got["film"]["lately"], got["pack"]["lately"])
        self.assertNotIn("_when", got["film"])

    def test_folders_of_programs_are_told_apart(self):
        now = time.time()
        when = [now - d * DAY for d in (0, 1, 2, 3)]
        got = self.cards((r"C:\w\Comfy\custom_nodes\one", when), (r"C:\w\Comfy\output", when), (r"C:\w\.cache\icons", when))
        self.assertTrue(got["one"]["program"] and got["icons"]["program"])
        self.assertFalse(got["one"]["now"])
        self.assertFalse(got["output"]["program"])

    def test_opening_a_file_brings_its_folder_up(self):
        path = r"C:\w\old\a.png"
        db.conn().execute("INSERT INTO files(id,root_id,path,name,ext,kind,size,mtime,status) VALUES(7,1,?,'a.png','.png','image',1,1,'done')", (path,))
        db.conn().commit()
        seen = time.time() - 600
        got = self.cards((r"C:\w\old", [time.time() - 400 * DAY]), opened={7: seen})
        self.assertAlmostEqual(got["old"]["opened"], seen)


@unittest.skipUnless("tmp" in str(db.DATA_DIR).lower() or "temp" in str(db.DATA_DIR).lower(), "needs its own empty data folder")
class TinyTests(unittest.TestCase):
    def setUp(self):
        db.init()
        self.c = db.conn()
        self.c.execute("DELETE FROM files")
        self.c.commit()
        tiny.path().unlink(missing_ok=True)
        extract.THUMB_DIR.mkdir(parents=True, exist_ok=True)

    def add(self, fid, thumb, colour, size=(400, 200)):
        Image.new("RGB", size, colour).save(extract.THUMB_DIR / thumb)
        self.c.execute("INSERT INTO files(id,root_id,path,name,ext,kind,size,mtime,status,thumb) VALUES(?,1,?,?,'.jpg','image',1,1,'done',?)", (fid, f"C:/x/{fid}.jpg", str(fid), thumb))
        self.c.commit()

    def slot(self, fid):
        data = tiny.path().read_bytes()[fid * tiny.SLOT:(fid + 1) * tiny.SLOT]
        w, h = data[4], data[5]
        return int.from_bytes(data[:4], "little"), w, h, np.frombuffer(data[8:8 + 2 * w * h], "<u2")

    def test_every_preview_gets_its_own_slot_once(self):
        self.add(3, "0000abcd11.jpg", (255, 0, 0)); self.add(40, "ffffffff22.jpg", (0, 0, 255), (100, 900))
        self.assertEqual(tiny.backfill(wait=lambda: None), 2)
        stamp, w, h, px = self.slot(3)
        self.assertEqual(stamp, 0xABCD)
        self.assertAlmostEqual(w / h, 2, delta=0.1)
        self.assertGreater(px.mean() / 2048, 29)                    # red, in the top five bits
        stamp, w, h, px = self.slot(40)
        self.assertEqual(stamp, 0xFFFFFFFF)
        self.assertLess(w, h)
        self.assertLessEqual(w * h, tiny.PIXELS)
        self.assertEqual(tiny.backfill(wait=lambda: None), 0)

    def test_a_new_preview_is_made_again_and_a_broken_one_is_left_alone(self):
        self.add(3, "0000abcd11.jpg", (255, 0, 0))
        tiny.backfill(wait=lambda: None)
        Image.new("RGB", (50, 50), (0, 255, 0)).save(extract.THUMB_DIR / "1234567899.jpg")
        self.c.execute("UPDATE files SET thumb='1234567899.jpg' WHERE id=3"); self.c.commit()
        self.assertEqual(tiny.missing(self.c), [(3, "1234567899.jpg")])
        self.assertEqual(tiny.backfill(wait=lambda: None), 1)
        self.assertEqual(self.slot(3)[0], 0x12345678)
        (extract.THUMB_DIR / "aaaaaaaa.jpg").write_bytes(b"no picture")
        self.c.execute("UPDATE files SET thumb='aaaaaaaa.jpg' WHERE id=3"); self.c.commit()
        self.assertEqual(tiny.backfill(wait=lambda: None), 0)


if __name__ == "__main__":
    unittest.main()
